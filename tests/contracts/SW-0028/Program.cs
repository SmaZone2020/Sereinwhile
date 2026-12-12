const string SourceClientId = "client-a";
const string TargetClientId = "client-b";
const string TargetAgentId = "agent-b";
const string TargetSessionId = "session-b";
const string WorkspaceId = "workspace-b";
var testTime = new DateTimeOffset(2026, 12, 11, 7, 0, 0, TimeSpan.Zero);

var checks = new List<(string Name, Action Check)>
{
    ("Service rejects outbound Client and peer-Service connections", VerifyServiceEgress),
    ("Accepted application request remains owned by Client B", VerifyTargetOwnership),
    ("Requests are bound to the exact target application session", VerifyTargetBinding),
    ("Missing or revoked pairing is rejected", VerifyPairingAndRevocation),
    ("Disconnected or paused target is rejected", VerifyAvailability),
    ("Capabilities, current grant version and workspace scope are enforced", VerifyCapabilityAndScope),
    ("Idempotency keys bind one request and unknown writes stay unknown", VerifyRetrySemantics)
};

foreach (var (name, check) in checks)
{
    check();
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0028 contract checks passed ({checks.Count}).");

void VerifyServiceEgress()
{
    var policy = new ServiceEgressPolicy(new HashSet<string>(StringComparer.Ordinal));

    AssertEqual(EgressDecision.DeniedPeerClient, policy.Evaluate(ServiceConnectionTarget.Client, "client-b"), "Service -> Client");
    AssertEqual(EgressDecision.DeniedPeerClient, policy.Evaluate(ServiceConnectionTarget.PeerService, "service-2"), "Service -> peer Service");
    AssertEqual(EgressDecision.DeniedInfrastructure, policy.Evaluate(ServiceConnectionTarget.Infrastructure, "database.internal"), "unlisted infrastructure");

    var configured = new ServiceEgressPolicy(new HashSet<string>(new[] { "database.internal" }, StringComparer.Ordinal));
    AssertEqual(EgressDecision.AllowedInfrastructure, configured.Evaluate(ServiceConnectionTarget.Infrastructure, "database.internal"), "listed infrastructure");
    AssertEqual(EgressDecision.DeniedPeerClient, configured.Evaluate(ServiceConnectionTarget.Client, "client-b"), "allowlist cannot permit Client");
    AssertEqual(EgressDecision.DeniedInfrastructure, configured.Evaluate(ServiceConnectionTarget.Infrastructure, "model.internal"), "unlisted model provider");
    AssertEqual(EgressDecision.DeniedUnknownTarget, configured.Evaluate((ServiceConnectionTarget)99, "database.internal"), "unknown connection target");

    var allowlistedDestinations = new ServiceEgressPolicy(new HashSet<string>(new[] { "client-b", "service-2" }, StringComparer.Ordinal));
    AssertEqual(EgressDecision.DeniedPeerClient, allowlistedDestinations.Evaluate(ServiceConnectionTarget.Client, "client-b"), "allowlisted destination cannot permit Client");
    AssertEqual(EgressDecision.DeniedPeerClient, allowlistedDestinations.Evaluate(ServiceConnectionTarget.PeerService, "service-2"), "allowlisted destination cannot permit peer Service");
}

void VerifyTargetOwnership()
{
    var gateway = new RemoteControlGateway();
    var result = gateway.Process(CreateRequest(RemoteOperation.SendMessage), CreateTargetState(), testTime);

    AssertEqual(RemoteControlStatus.Accepted, result.Status, "accepted message");
    AssertEqual(TargetClientId, result.ExecutionOwnerClientId, "execution owner");
    AssertEqual(TargetClientId, result.AiContextOwnerClientId, "AI context owner");
    AssertEqual(TargetClientId, result.UsageOwnerClientId, "usage owner");
    AssertEqual(TargetSessionId, result.TargetSessionId, "target session");
    AssertEqual("audit:req-message", result.AuditReference, "audit reference");
}

void VerifyTargetBinding()
{
    var gateway = new RemoteControlGateway();
    var request = CreateRequest(RemoteOperation.SendMessage, requestId: "req-session-binding");
    var differentTargetSession = CreateTargetState() with { SessionId = "another-session" };

    AssertEqual(
        RemoteRejectionCode.TargetBindingMismatch,
        gateway.Process(request, differentTargetSession, testTime).RejectionCode,
        "request sent to a different target session");
}

void VerifyPairingAndRevocation()
{
    var gateway = new RemoteControlGateway();
    var unpaired = CreateTargetState() with { PairedControllers = new HashSet<string>(StringComparer.Ordinal) };
    var revoked = CreateTargetState() with
    {
        Grants = new[] { CreateApplicationGrant() with { Revoked = true } }
    };
    var stale = CreateTargetState() with { CurrentGrantVersion = 8 };

    AssertEqual(RemoteRejectionCode.NotPaired, gateway.Process(CreateRequest(RemoteOperation.SendMessage), unpaired, testTime).RejectionCode, "missing pairing");
    var revokedGateway = new RemoteControlGateway();
    AssertEqual(RemoteRejectionCode.GrantRevoked, revokedGateway.Process(CreateRequest(RemoteOperation.SendMessage), revoked, testTime).RejectionCode, "revoked grant");
    var staleGateway = new RemoteControlGateway();
    AssertEqual(RemoteRejectionCode.GrantVersionStale, staleGateway.Process(CreateRequest(RemoteOperation.SendMessage), stale, testTime).RejectionCode, "stale target grant version");

    var revokedWrite = CreateTargetState() with
    {
        Grants = new[] { CreateApplicationGrant(), CreateWorkspaceReadGrant(), CreateWorkspaceWriteGrant() with { Revoked = true } }
    };
    var revokedReplayGateway = new RemoteControlGateway();
    var writeRequest = CreateRequest(RemoteOperation.WriteWorkspace, "docs/draft.md", "req-revoked-replay");
    AssertEqual(RemoteControlStatus.Accepted, revokedReplayGateway.Process(writeRequest, CreateTargetState(), testTime).Status, "write before revocation");
    AssertEqual(RemoteRejectionCode.GrantRevoked, revokedReplayGateway.Process(writeRequest, revokedWrite, testTime).RejectionCode, "revoked grant replay");

    var unrelatedRevoked = CreateTargetState() with
    {
        Grants = new[] { CreateApplicationGrant() with { Revoked = true }, CreateWorkspaceReadGrant() }
    };
    var unrelatedRevokedGateway = new RemoteControlGateway();
    AssertEqual(
        RemoteRejectionCode.GrantMissing,
        unrelatedRevokedGateway.Process(CreateRequest(RemoteOperation.WriteWorkspace, "docs/draft.md", "req-unrelated-revoked"), unrelatedRevoked, testTime).RejectionCode,
        "unrelated revoked grant does not deny a missing capability");
}

void VerifyAvailability()
{
    var gateway = new RemoteControlGateway();
    var offline = CreateTargetState() with { Connected = false };
    var paused = CreateTargetState() with { RemoteControlPaused = true };
    var expiredRequest = CreateRequest(RemoteOperation.SendMessage, requestId: "req-expired-deadline") with { Deadline = testTime };
    var expiredGrant = CreateTargetState() with
    {
        Grants = new[] { CreateApplicationGrant() with { ExpiresAt = testTime } }
    };

    AssertEqual(RemoteRejectionCode.TargetUnavailable, gateway.Process(CreateRequest(RemoteOperation.SendMessage), offline, testTime).RejectionCode, "offline target");
    var pausedGateway = new RemoteControlGateway();
    AssertEqual(RemoteRejectionCode.TargetPaused, pausedGateway.Process(CreateRequest(RemoteOperation.SendMessage), paused, testTime).RejectionCode, "paused target");
    var expiredDeadlineGateway = new RemoteControlGateway();
    AssertEqual(RemoteRejectionCode.DeadlineExpired, expiredDeadlineGateway.Process(expiredRequest, CreateTargetState(), testTime).RejectionCode, "expired request deadline");
    var expiredGrantGateway = new RemoteControlGateway();
    AssertEqual(RemoteRejectionCode.DeadlineExpired, expiredGrantGateway.Process(CreateRequest(RemoteOperation.SendMessage, requestId: "req-expired-grant"), expiredGrant, testTime).RejectionCode, "expired grant");

    var pausedReplayGateway = new RemoteControlGateway();
    var pausedRequest = CreateRequest(RemoteOperation.SendMessage, requestId: "req-paused-replay");
    AssertEqual(RemoteControlStatus.Accepted, pausedReplayGateway.Process(pausedRequest, CreateTargetState(), testTime).Status, "accepted before pause");
    AssertEqual(RemoteRejectionCode.TargetPaused, pausedReplayGateway.Process(pausedRequest, paused, testTime).RejectionCode, "paused replay denied");
    var resumed = pausedReplayGateway.Process(pausedRequest, CreateTargetState(), testTime);
    AssertEqual(RemoteControlStatus.Accepted, resumed.Status, "cached success retained after pause");
    AssertTrue(resumed.IsIdempotentReplay, "pause did not overwrite cached success");

    var expiredReplayGateway = new RemoteControlGateway();
    var expiringRequest = CreateRequest(RemoteOperation.SendMessage, requestId: "req-expired-replay");
    AssertEqual(RemoteControlStatus.Accepted, expiredReplayGateway.Process(expiringRequest, CreateTargetState(), testTime).Status, "accepted before expiry");
    AssertEqual(RemoteRejectionCode.DeadlineExpired, expiredReplayGateway.Process(expiringRequest, CreateTargetState(), testTime.AddMinutes(2)).RejectionCode, "cached success revalidates time");

    var reconnectReadGateway = new RemoteControlGateway();
    var reconnectRead = CreateRequest(RemoteOperation.ReadWorkspace, "docs/readme.md", "req-reconnect-read");
    AssertEqual(RemoteRejectionCode.TargetUnavailable, reconnectReadGateway.Process(reconnectRead, offline, testTime).RejectionCode, "offline read denied");
    AssertEqual(RemoteControlStatus.Accepted, reconnectReadGateway.Process(reconnectRead, CreateTargetState(), testTime).Status, "safe read retries after reconnect");
}

void VerifyCapabilityAndScope()
{
    var gateway = new RemoteControlGateway();
    var read = gateway.Process(CreateRequest(RemoteOperation.ReadWorkspace, "docs/readme.md", "req-read"), CreateTargetState(), testTime);
    var outsideScope = gateway.Process(CreateRequest(RemoteOperation.ReadWorkspace, "../private.txt", "req-outside"), CreateTargetState(), testTime);
    var shell = gateway.Process(CreateRequest(RemoteOperation.RemoteShell, requestId: "req-shell"), CreateTargetState(), testTime);
    var write = gateway.Process(CreateRequest(RemoteOperation.WriteWorkspace, "docs/draft.md", "req-write"), CreateTargetState(), testTime);

    AssertEqual(RemoteControlStatus.Accepted, read.Status, "authorized workspace read");
    AssertEqual(RemoteRejectionCode.ScopeDenied, outsideScope.RejectionCode, "workspace traversal");
    AssertEqual(RemoteRejectionCode.CapabilityForbidden, shell.RejectionCode, "remote shell");
    AssertEqual(RemoteControlStatus.Accepted, write.Status, "authorized workspace write");

    var wrongWorkspaceRequest = CreateRequest(RemoteOperation.ReadWorkspace, "docs/readme.md", "req-wrong-workspace") with { WorkspaceId = "workspace-a" };
    var wrongWorkspace = gateway.Process(wrongWorkspaceRequest, CreateTargetState(), testTime);
    AssertEqual(RemoteRejectionCode.ScopeDenied, wrongWorkspace.RejectionCode, "other workspace");

    var absolutePath = gateway.Process(CreateRequest(RemoteOperation.ReadWorkspace, "C:/private.txt", "req-absolute"), CreateTargetState(), testTime);
    AssertEqual(RemoteRejectionCode.ScopeDenied, absolutePath.RejectionCode, "absolute path");

    var interruptedUnauthorized = gateway.Process(
        CreateRequest(RemoteOperation.WriteWorkspace, "../private.txt", "req-interrupted-unauthorized"),
        CreateTargetState() with { DisconnectDuringAuthorizedWrite = true },
        testTime);
    AssertEqual(RemoteRejectionCode.ScopeDenied, interruptedUnauthorized.RejectionCode, "unauthorized write is not reported Unknown");
}

void VerifyRetrySemantics()
{
    var gateway = new RemoteControlGateway();
    var request = CreateRequest(RemoteOperation.WriteWorkspace, "docs/draft.md", "req-write");
    var first = gateway.Process(request, CreateTargetState(), testTime);
    var duplicate = gateway.Process(request, CreateTargetState(), testTime);
    var conflictingRequest = request with { RelativeReference = "docs/other.md" };
    var conflict = gateway.Process(conflictingRequest, CreateTargetState(), testTime);
    var unknownGateway = new RemoteControlGateway();
    var interruptedTarget = CreateTargetState() with { DisconnectDuringAuthorizedWrite = true };
    var unknownWrite = unknownGateway.Process(request, interruptedTarget, testTime);
    var unknownReplay = unknownGateway.Process(request, CreateTargetState(), testTime);

    AssertEqual(RemoteControlStatus.Accepted, first.Status, "first write");
    AssertTrue(duplicate.IsIdempotentReplay, "duplicate write replay");
    AssertEqual(RemoteControlStatus.Unknown, unknownWrite.Status, "unknown write");
    AssertEqual(RemoteRejectionCode.UnknownWriteResult, unknownWrite.RejectionCode, "unknown write code");
    AssertEqual(RemoteControlStatus.Unknown, unknownReplay.Status, "unknown write replay state");
    AssertTrue(unknownReplay.IsIdempotentReplay, "unknown write is not submitted again");
    AssertEqual(RemoteRejectionCode.IdempotencyConflict, conflict.RejectionCode, "idempotency key reused with changed request");
}

RemoteControlRequest CreateRequest(RemoteOperation operation, string? relativeReference = null, string requestId = "req-message") =>
    new(
        RequestId: requestId,
        SourceClientId: SourceClientId,
        TargetClientId: TargetClientId,
        TargetAgentId: TargetAgentId,
        TargetSessionId: TargetSessionId,
        Operation: operation,
        WorkspaceId: operation is RemoteOperation.ReadWorkspace or RemoteOperation.WriteWorkspace ? WorkspaceId : null,
        RelativeReference: relativeReference,
        GrantVersion: 7,
        Deadline: testTime.AddMinutes(1),
        IdempotencyKey: $"idem-{requestId}");

TargetClientState CreateTargetState() => new(
    ClientId: TargetClientId,
    AgentId: TargetAgentId,
    SessionId: TargetSessionId,
    Connected: true,
    RemoteControlPaused: false,
    CurrentGrantVersion: 7,
    PairedControllers: new HashSet<string>(new[] { SourceClientId }, StringComparer.Ordinal),
    Grants: new[] { CreateApplicationGrant(), CreateWorkspaceReadGrant(), CreateWorkspaceWriteGrant() });

CapabilityGrant CreateApplicationGrant() => new(
    ControllerClientId: SourceClientId,
    TargetClientId: TargetClientId,
    AgentId: TargetAgentId,
    Capability: RemoteCapability.ApplicationMessage,
    WorkspaceId: null,
    ResourcePrefix: null,
    GrantVersion: 7,
    ExpiresAt: testTime.AddHours(1),
    Revoked: false);

CapabilityGrant CreateWorkspaceReadGrant() => new(
    ControllerClientId: SourceClientId,
    TargetClientId: TargetClientId,
    AgentId: TargetAgentId,
    Capability: RemoteCapability.WorkspaceRead,
    WorkspaceId: WorkspaceId,
    ResourcePrefix: "docs",
    GrantVersion: 7,
    ExpiresAt: testTime.AddHours(1),
    Revoked: false);

CapabilityGrant CreateWorkspaceWriteGrant() => new(
    ControllerClientId: SourceClientId,
    TargetClientId: TargetClientId,
    AgentId: TargetAgentId,
    Capability: RemoteCapability.WorkspaceWrite,
    WorkspaceId: WorkspaceId,
    ResourcePrefix: "docs",
    GrantVersion: 7,
    ExpiresAt: testTime.AddHours(1),
    Revoked: false);

static void AssertTrue(bool condition, string subject)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Expected {subject} to be true.");
    }
}

static void AssertEqual<T>(T expected, T actual, string subject)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected {subject} to be {expected}, got {actual}.");
    }
}

enum ServiceConnectionTarget
{
    Client,
    PeerService,
    Infrastructure
}

enum EgressDecision
{
    AllowedInfrastructure,
    DeniedPeerClient,
    DeniedInfrastructure,
    DeniedUnknownTarget
}

enum RemoteOperation
{
    SendMessage,
    ReadWorkspace,
    WriteWorkspace,
    RemoteShell
}

enum RemoteCapability
{
    ApplicationMessage,
    WorkspaceRead,
    WorkspaceWrite
}

enum RemoteControlStatus
{
    Accepted,
    Rejected,
    Unknown
}

enum RemoteRejectionCode
{
    None,
    TargetBindingMismatch,
    NotPaired,
    TargetUnavailable,
    TargetPaused,
    GrantMissing,
    GrantRevoked,
    GrantVersionStale,
    DeadlineExpired,
    CapabilityForbidden,
    ScopeDenied,
    IdempotencyConflict,
    UnknownWriteResult
}

sealed record RemoteControlRequest(
    string RequestId,
    string SourceClientId,
    string TargetClientId,
    string TargetAgentId,
    string TargetSessionId,
    RemoteOperation Operation,
    string? WorkspaceId,
    string? RelativeReference,
    int GrantVersion,
    DateTimeOffset Deadline,
    string IdempotencyKey);

sealed record CapabilityGrant(
    string ControllerClientId,
    string TargetClientId,
    string AgentId,
    RemoteCapability Capability,
    string? WorkspaceId,
    string? ResourcePrefix,
    int GrantVersion,
    DateTimeOffset ExpiresAt,
    bool Revoked);

sealed record TargetClientState(
    string ClientId,
    string AgentId,
    string SessionId,
    bool Connected,
    bool RemoteControlPaused,
    int CurrentGrantVersion,
    IReadOnlySet<string> PairedControllers,
    IReadOnlyList<CapabilityGrant> Grants,
    bool DisconnectDuringAuthorizedWrite = false);

sealed record RemoteControlResult(
    RemoteControlStatus Status,
    RemoteRejectionCode RejectionCode,
    string? ExecutionOwnerClientId,
    string? AiContextOwnerClientId,
    string? UsageOwnerClientId,
    string? TargetSessionId,
    string? AuditReference,
    bool IsIdempotentReplay);

sealed class ServiceEgressPolicy(IReadOnlySet<string> allowedInfrastructureHosts)
{
    public EgressDecision Evaluate(ServiceConnectionTarget target, string destination) => target switch
    {
        ServiceConnectionTarget.Client or ServiceConnectionTarget.PeerService => EgressDecision.DeniedPeerClient,
        ServiceConnectionTarget.Infrastructure when allowedInfrastructureHosts.Contains(destination) => EgressDecision.AllowedInfrastructure,
        ServiceConnectionTarget.Infrastructure => EgressDecision.DeniedInfrastructure,
        _ => EgressDecision.DeniedUnknownTarget
    };
}

sealed class RemoteControlGateway
{
    private readonly Dictionary<string, IdempotencyEntry> results = new(StringComparer.Ordinal);

    public RemoteControlResult Process(RemoteControlRequest request, TargetClientState target, DateTimeOffset now)
    {
        if (results.TryGetValue(request.IdempotencyKey, out var previous))
        {
            if (previous.Request != request)
            {
                return Rejected(RemoteRejectionCode.IdempotencyConflict, request);
            }

            if (previous.Result.Status is RemoteControlStatus.Accepted or RemoteControlStatus.Unknown)
            {
                var denial = Validate(request, target, now);
                if (denial is not null)
                {
                    return Rejected(denial.Value, request);
                }
            }

            return previous.Result with { IsIdempotentReplay = true };
        }

        var result = Evaluate(request, target, now);
        if (result.Status == RemoteControlStatus.Accepted
            && request.Operation == RemoteOperation.WriteWorkspace
            && target.DisconnectDuringAuthorizedWrite)
        {
            result = Unknown(request);
        }

        if (result.Status is RemoteControlStatus.Accepted or RemoteControlStatus.Unknown
            || !IsTemporary(result.RejectionCode))
        {
            results[request.IdempotencyKey] = new IdempotencyEntry(request, result);
        }

        return result;
    }

    private static RemoteControlResult Evaluate(RemoteControlRequest request, TargetClientState target, DateTimeOffset now)
    {
        var denial = Validate(request, target, now);
        return denial is null
            ? Accepted(request, target)
            : Rejected(denial.Value, request);
    }

    private static RemoteRejectionCode? Validate(RemoteControlRequest request, TargetClientState target, DateTimeOffset now)
    {
        if (!string.Equals(request.TargetClientId, target.ClientId, StringComparison.Ordinal)
            || !string.Equals(request.TargetAgentId, target.AgentId, StringComparison.Ordinal)
            || !string.Equals(request.TargetSessionId, target.SessionId, StringComparison.Ordinal))
        {
            return RemoteRejectionCode.TargetBindingMismatch;
        }

        if (!target.PairedControllers.Contains(request.SourceClientId))
        {
            return RemoteRejectionCode.NotPaired;
        }

        if (!target.Connected)
        {
            return RemoteRejectionCode.TargetUnavailable;
        }

        if (target.RemoteControlPaused)
        {
            return RemoteRejectionCode.TargetPaused;
        }

        if (request.Deadline <= now)
        {
            return RemoteRejectionCode.DeadlineExpired;
        }

        if (request.GrantVersion != target.CurrentGrantVersion)
        {
            return RemoteRejectionCode.GrantVersionStale;
        }

        var capability = RequiredCapability(request.Operation);
        if (capability is null)
        {
            return RemoteRejectionCode.CapabilityForbidden;
        }

        var grant = target.Grants.FirstOrDefault(item =>
            item.ControllerClientId == request.SourceClientId
            && item.TargetClientId == request.TargetClientId
            && item.AgentId == request.TargetAgentId
            && item.Capability == capability
            && item.GrantVersion == request.GrantVersion);

        if (grant is null)
        {
            return RemoteRejectionCode.GrantMissing;
        }

        if (grant.Revoked)
        {
            return RemoteRejectionCode.GrantRevoked;
        }

        if (grant.ExpiresAt <= now)
        {
            return RemoteRejectionCode.DeadlineExpired;
        }

        if (capability is RemoteCapability.WorkspaceRead or RemoteCapability.WorkspaceWrite
            && (!string.Equals(request.WorkspaceId, grant.WorkspaceId, StringComparison.Ordinal)
                || !IsWithinScope(request.RelativeReference, grant.ResourcePrefix)))
        {
            return RemoteRejectionCode.ScopeDenied;
        }

        return null;
    }

    private static RemoteControlResult Accepted(RemoteControlRequest request, TargetClientState target) =>
        new(
            Status: RemoteControlStatus.Accepted,
            RejectionCode: RemoteRejectionCode.None,
            ExecutionOwnerClientId: target.ClientId,
            AiContextOwnerClientId: target.ClientId,
            UsageOwnerClientId: target.ClientId,
            TargetSessionId: target.SessionId,
            AuditReference: $"audit:{request.RequestId}",
            IsIdempotentReplay: false);

    private static RemoteControlResult Unknown(RemoteControlRequest request) =>
        new(
            Status: RemoteControlStatus.Unknown,
            RejectionCode: RemoteRejectionCode.UnknownWriteResult,
            ExecutionOwnerClientId: request.TargetClientId,
            AiContextOwnerClientId: request.TargetClientId,
            UsageOwnerClientId: request.TargetClientId,
            TargetSessionId: request.TargetSessionId,
            AuditReference: $"audit:{request.RequestId}:unknown",
            IsIdempotentReplay: false);

    private static bool IsTemporary(RemoteRejectionCode code) =>
        code is RemoteRejectionCode.TargetUnavailable or RemoteRejectionCode.TargetPaused;

    private static RemoteCapability? RequiredCapability(RemoteOperation operation) => operation switch
    {
        RemoteOperation.SendMessage => RemoteCapability.ApplicationMessage,
        RemoteOperation.ReadWorkspace => RemoteCapability.WorkspaceRead,
        RemoteOperation.WriteWorkspace => RemoteCapability.WorkspaceWrite,
        _ => null
    };

    private static bool IsWithinScope(string? relativeReference, string? resourcePrefix)
    {
        if (string.IsNullOrWhiteSpace(relativeReference) || string.IsNullOrWhiteSpace(resourcePrefix))
        {
            return false;
        }

        var normalized = relativeReference.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.Split('/').Any(part => part is "" or "." or ".."))
        {
            return false;
        }

        var prefix = resourcePrefix.Trim('/');
        return normalized.Equals(prefix, StringComparison.Ordinal)
            || normalized.StartsWith(prefix + "/", StringComparison.Ordinal);
    }

    private static RemoteControlResult Rejected(RemoteRejectionCode code, RemoteControlRequest request) =>
        new(
            Status: RemoteControlStatus.Rejected,
            RejectionCode: code,
            ExecutionOwnerClientId: null,
            AiContextOwnerClientId: null,
            UsageOwnerClientId: null,
            TargetSessionId: request.TargetSessionId,
            AuditReference: $"audit:{request.RequestId}:rejected",
            IsIdempotentReplay: false);

    private sealed record IdempotencyEntry(RemoteControlRequest Request, RemoteControlResult Result);
}
