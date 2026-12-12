using Sereinwhile.Policy;

namespace SW0009.PolicyChecks;

internal sealed class ManualClock(DateTimeOffset now) : IPolicyClock
{
    public DateTimeOffset Now { get; private set; } = now;

    public DateTimeOffset UtcNow => Now;

    public void Advance(TimeSpan delta) => Now = Now.Add(delta);
}

internal sealed class SequenceIds : IPolicyIdGenerator
{
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Queue<string>> _queued = new(StringComparer.Ordinal);

    public string? ThrowOnPrefix { get; set; }

    public void Enqueue(string prefix, string id)
    {
        if (!_queued.TryGetValue(prefix, out Queue<string>? queue))
        {
            queue = new Queue<string>();
            _queued[prefix] = queue;
        }

        queue.Enqueue(id);
    }

    public string NextId(string prefix)
    {
        if (string.Equals(prefix, ThrowOnPrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Injected identifier failure for '{prefix}'.");
        }

        if (_queued.TryGetValue(prefix, out Queue<string>? queue) && queue.Count > 0)
        {
            return queue.Dequeue();
        }

        _counters.TryGetValue(prefix, out int value);
        value++;
        _counters[prefix] = value;
        return $"{prefix}-{value}";
    }
}

internal sealed record TestApproval(
    string Reference,
    string RequestId,
    string GrantId,
    string Owner,
    string Agent,
    string Capability,
    string Operation,
    string Purpose,
    ResourceScope Scope,
    ApprovalMode ApprovalMode,
    BudgetCategory Category,
    int PolicyVersion,
    DateTimeOffset ExpiresAt);

internal sealed class TestApprovalVerifier : IPolicyApprovalVerifier
{
    private readonly Dictionary<string, TestApproval> _approvals = new(StringComparer.Ordinal);

    public bool ThrowOnVerify { get; set; }

    public void Add(TestApproval approval) => _approvals[approval.Reference] = approval;

    public ApprovalVerification Verify(ApprovalVerificationContext context)
    {
        if (ThrowOnVerify)
        {
            throw new InvalidOperationException("Injected approval verifier failure.");
        }

        if (!_approvals.TryGetValue(context.ApprovalReference, out TestApproval? approval)
            || approval.ExpiresAt <= context.Now
            || !string.Equals(approval.RequestId, context.RequestId, StringComparison.Ordinal)
            || !string.Equals(approval.GrantId, context.GrantId, StringComparison.Ordinal)
            || !string.Equals(approval.Owner, context.OwnerUserId, StringComparison.Ordinal)
            || !string.Equals(approval.Agent, context.AgentId, StringComparison.Ordinal)
            || !string.Equals(approval.Capability, context.Capability, StringComparison.Ordinal)
            || !string.Equals(approval.Operation, context.Operation, StringComparison.Ordinal)
            || !string.Equals(approval.Purpose, context.Purpose, StringComparison.Ordinal)
            || approval.Scope != context.Scope
            || approval.ApprovalMode != context.ApprovalMode
            || approval.Category != context.BudgetCategory
            || approval.PolicyVersion != context.PolicyVersion)
        {
            return ApprovalVerification.Rejected;
        }

        return ApprovalVerification.Verified;
    }
}

internal static class Assertions
{
    public static void Equal<T>(T expected, T actual, string subject)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected {subject} to be {expected}, got {actual}.");
        }
    }

    public static void True(bool condition, string subject)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Expected {subject} to be true.");
        }
    }

    public static void False(bool condition, string subject)
    {
        if (condition)
        {
            throw new InvalidOperationException($"Expected {subject} to be false.");
        }
    }

    public static T NotNull<T>(T? value, string subject)
        where T : class =>
        value ?? throw new InvalidOperationException($"Expected {subject} to be non-null.");

    public static void Contains(string expected, string actual, string subject)
    {
        if (!actual.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected {subject} to contain '{expected}'.");
        }
    }

    public static void DoesNotContain(string unexpected, string actual, string subject)
    {
        if (actual.Contains(unexpected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected {subject} not to contain '{unexpected}'.");
        }
    }

    public static TException Throws<TException>(Action action, string subject)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }

        throw new InvalidOperationException($"Expected {subject} to throw {typeof(TException).Name}.");
    }
}

internal sealed record PolicyContext(
    CapabilityBudgetPolicy Policy,
    ManualClock Clock,
    CapabilityGrant Grant);

internal static class Fixtures
{
    public const string Owner = "user-1";
    public const string Agent = "agent-1";
    public const string Capability = "workspace.read";
    public const string Operation = "read";
    public const string Purpose = "support";
    public const string GrantId = "grant-1";

    public static readonly DateTimeOffset Start = new(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);

    public static ResourceScope Scope() => ResourceScope.Prefix("workspace-1", "docs");

    public static CapabilityGrant CreateGrant(
        string? grantId = null,
        string? owner = null,
        string? agent = null,
        string? capability = null,
        string? operation = null,
        string? purpose = null,
        ResourceScope? scope = null,
        DateTimeOffset? expiresAt = null,
        ApprovalMode? approvalMode = null,
        int? policyVersion = null,
        bool revoked = false) => new(
            grantId ?? GrantId,
            owner ?? Owner,
            agent ?? Agent,
            capability ?? Capability,
            operation ?? Operation,
            purpose ?? Purpose,
            scope ?? Scope(),
            expiresAt ?? Start.AddHours(1),
            approvalMode ?? ApprovalMode.None,
            policyVersion ?? 3,
            revoked);

    public static AuthorizationRequest CreateRequest(
        string? requestId = null,
        string? owner = null,
        string? agent = null,
        string? capability = null,
        string? operation = null,
        string? purpose = null,
        ResourceScope? scope = null,
        ApprovalMode? approvalMode = null,
        int? policyVersion = null,
        BudgetCategory? budgetCategory = null,
        string? approvalReference = null,
        string? grantId = GrantId) => new(
            requestId ?? "request-1",
            owner ?? Owner,
            agent ?? Agent,
            capability ?? Capability,
            operation ?? Operation,
            purpose ?? Purpose,
            scope ?? Scope(),
            approvalMode ?? ApprovalMode.None,
            policyVersion ?? 3,
            budgetCategory ?? BudgetCategory.Background,
            approvalReference,
            grantId);

    public static TestApproval CreateApproval(
        string reference = "approval-1",
        string requestId = "request-approved",
        string grantId = "grant-approval",
        string? owner = null,
        string? agent = null,
        string? capability = null,
        string? operation = null,
        string? purpose = null,
        ResourceScope? scope = null,
        ApprovalMode? approvalMode = null,
        BudgetCategory? category = null,
        int? policyVersion = null,
        DateTimeOffset? expiresAt = null) => new(
            reference,
            requestId,
            grantId,
            owner ?? Owner,
            agent ?? Agent,
            capability ?? Capability,
            operation ?? Operation,
            purpose ?? Purpose,
            scope ?? Scope(),
            approvalMode ?? ApprovalMode.PerOperation,
            category ?? BudgetCategory.Background,
            policyVersion ?? 3,
            expiresAt ?? Start.AddMinutes(30));

    public static CapabilityBudgetPolicy CreatePolicy(
        ManualClock clock,
        long limit = 1000,
        BudgetCategory category = BudgetCategory.Background,
        int policyVersion = 3,
        TimeSpan? authorizationLifetime = null,
        TimeSpan? reservationLifetime = null,
        IPolicyIdGenerator? idGenerator = null,
        IPolicyApprovalVerifier? approvalVerifier = null) => new(
            policyVersion,
            new[]
            {
                new BudgetAllocation(Owner, Agent, category, BudgetAmount.FromUnits(limit)),
            },
            clock,
            idGenerator ?? new SequenceIds(),
            authorizationLifetime,
            reservationLifetime,
            approvalVerifier);

    public static PolicyContext CreateContext(
        long limit = 1000,
        BudgetCategory category = BudgetCategory.Background,
        int policyVersion = 3,
        CapabilityGrant? grant = null,
        TimeSpan? authorizationLifetime = null,
        TimeSpan? reservationLifetime = null,
        IPolicyIdGenerator? idGenerator = null,
        IPolicyApprovalVerifier? approvalVerifier = null)
    {
        var clock = new ManualClock(Start);
        CapabilityBudgetPolicy policy = CreatePolicy(
            clock,
            limit,
            category,
            policyVersion,
            authorizationLifetime,
            reservationLifetime,
            idGenerator,
            approvalVerifier);
        CapabilityGrant actualGrant = grant ?? CreateGrant(policyVersion: policyVersion);
        GrantRegistrationResult registration = policy.RegisterGrant(actualGrant);
        Assertions.True(registration.Succeeded, $"grant registration for {actualGrant.GrantId}");
        return new PolicyContext(policy, clock, actualGrant);
    }

    public static AuthorizationTicket AuthorizeTicket(
        CapabilityBudgetPolicy policy,
        AuthorizationRequest request)
    {
        AuthorizationResult result = policy.Authorize(request);
        Assertions.True(result.Allowed, $"authorization of {request.RequestId} ({result.ErrorCode})");
        return Assertions.NotNull(result.Ticket, "authorization ticket");
    }

    public static BudgetReservation Reserve(
        CapabilityBudgetPolicy policy,
        AuthorizationTicket ticket,
        long amount,
        string idempotencyKey,
        TimeSpan? lifetime = null)
    {
        ReservationResult result = policy.Reserve(
            ticket,
            BudgetAmount.FromUnits(amount),
            idempotencyKey,
            lifetime);
        Assertions.True(result.Succeeded, $"reservation {idempotencyKey} ({result.ErrorCode})");
        return Assertions.NotNull(result.Reservation, "reservation");
    }

    public static ExecutionPermit Begin(CapabilityBudgetPolicy policy, BudgetReservation reservation)
    {
        ExecutionPermitResult result = policy.BeginExecution(reservation.ReservationId);
        Assertions.True(result.Succeeded, $"begin execution for {reservation.ReservationId} ({result.ErrorCode})");
        return Assertions.NotNull(result.Permit, "execution permit");
    }

    public static BudgetSnapshot Snapshot(
        CapabilityBudgetPolicy policy,
        BudgetCategory category = BudgetCategory.Background,
        string owner = Owner,
        string agent = Agent)
    {
        Assertions.True(
            policy.TryGetBudgetSnapshot(owner, agent, category, out BudgetSnapshot? snapshot),
            "budget snapshot");
        return Assertions.NotNull(snapshot, "budget snapshot");
    }
}
