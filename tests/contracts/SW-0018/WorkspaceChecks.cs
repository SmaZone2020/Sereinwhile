using Sereinwhile.Workspace;

namespace SW0018.WorkspaceChecks;

internal static class WorkspaceChecks
{
    private const string Owner = "owner-workspace";
    private const string WorkspaceId = "workspace-1";
    private static readonly Guid AgentId = Guid.Parse("9e1f3c0e-0d1b-4a6e-9a51-000000000018");
    private static readonly Guid GrantId = Guid.Parse("9e1f3c0e-0d1b-4a6e-9a51-000000000019");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(
        "2026-12-13T06:00:00Z",
        System.Globalization.CultureInfo.InvariantCulture);

    public static void ScopedGrantAndOperations()
    {
        WorkspaceRuntime runtime = Runtime();
        WorkspaceGrant grant = runtime.Issue(
            GrantId,
            Owner,
            AgentId,
            ["notes"],
            new HashSet<WorkspaceOperation> { WorkspaceOperation.Read, WorkspaceOperation.Write },
            Now,
            Now.AddHours(1));

        WorkspaceAuthorization read = runtime.Authorize(
            grant,
            Request(WorkspaceOperation.Read, "notes/today.md"),
            Now);
        Check.Equal(WorkspaceDecision.Allowed, read.Decision, "A path inside the granted prefix is allowed.");
        Check.Equal("notes/today.md", read.NormalizedPath, "The normalized relative path is returned.");

        WorkspaceAuthorization write = runtime.Authorize(
            grant,
            Request(WorkspaceOperation.Write, "notes/draft.md"),
            Now);
        Check.Equal(WorkspaceDecision.Allowed, write.Decision, "The granted write is allowed.");

        WorkspaceAuthorization outsidePrefix = runtime.Authorize(
            grant,
            Request(WorkspaceOperation.Read, "src/program.cs"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedEscape, outsidePrefix.Decision, "A path outside the grant is denied.");

        WorkspaceAuthorization execute = runtime.Authorize(
            grant,
            Request(WorkspaceOperation.Execute, "notes/today.md"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedOperation, execute.Decision, "Execution is denied when not granted.");

        WorkspaceAuthorization nullGrant = runtime.Authorize(
            null,
            Request(WorkspaceOperation.Read, "notes/today.md"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedNoGrant, nullGrant.Decision, "A missing grant is denied.");

        WorkspaceAuthorization wrongOwner = runtime.Authorize(
            grant,
            new WorkspaceRequest("other-owner", AgentId, WorkspaceOperation.Read, "notes/today.md"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedScope, wrongOwner.Decision, "A different owner cannot use the grant.");

        WorkspaceAuthorization wrongAgent = runtime.Authorize(
            grant,
            new WorkspaceRequest(Owner, Guid.NewGuid(), WorkspaceOperation.Read, "notes/today.md"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedScope, wrongAgent.Decision, "A different Agent cannot use the grant.");
    }

    public static void DirectoryEscapeIsDenied()
    {
        WorkspaceRuntime runtime = Runtime();
        WorkspaceGrant grant = runtime.Issue(
            GrantId,
            Owner,
            AgentId,
            ["notes"],
            new HashSet<WorkspaceOperation> { WorkspaceOperation.Read, WorkspaceOperation.Write },
            Now);

        foreach (string path in new[]
        {
            "../secret.txt",
            "/etc/passwd",
            "C:\\Windows\\win.ini",
            "notes/../../secret.txt",
            "notes//today.md",
            "./notes/today.md",
            "notes/today.",
            "notes/today ",
            "notes\\..\\secret.txt",
            "\\\\server\\share\\file",
            "notes:stream",
        })
        {
            WorkspaceAuthorization result = runtime.Authorize(grant, Request(WorkspaceOperation.Read, path), Now);
            Check.True(
                result.Decision is WorkspaceDecision.DeniedInvalid or WorkspaceDecision.DeniedEscape,
                $"Path '{path}' must not escape the workspace, but was {result.Decision}.");
        }

        WorkspaceAuthorization prefixTraversal = runtime.Authorize(
            grant,
            Request(WorkspaceOperation.Read, "notes/../src/program.cs"),
            Now);
        Check.Equal(WorkspaceDecision.DeniedInvalid, prefixTraversal.Decision, "A parent segment is rejected.");
    }

    public static void LockOfflineAndExpiry()
    {
        WorkspaceRuntime runtime = Runtime();
        WorkspaceGrant grant = runtime.Issue(
            GrantId,
            Owner,
            AgentId,
            ["notes"],
            new HashSet<WorkspaceOperation> { WorkspaceOperation.Read },
            Now,
            Now.AddHours(1));

        runtime.Lock();
        Check.Equal(
            WorkspaceDecision.DeniedState,
            runtime.Authorize(grant, Request(WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "A locked workspace denies access.");
        runtime.Unlock();
        Check.Equal(
            WorkspaceDecision.Allowed,
            runtime.Authorize(grant, Request(WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "Unlocking restores access.");

        runtime.GoOffline();
        Check.Equal(
            WorkspaceDecision.DeniedState,
            runtime.Authorize(grant, Request(WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "An offline workspace denies access.");
        runtime.GoOnline();
        Check.Equal(
            WorkspaceDecision.Allowed,
            runtime.Authorize(grant, Request(WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "Going online restores access.");

        Check.Equal(
            WorkspaceDecision.DeniedExpired,
            runtime.Authorize(
                grant,
                Request(WorkspaceOperation.Read, "notes/today.md"),
                Now.AddHours(2)).Decision,
            "An expired grant is denied.");
    }

    public static void RevocationAndInvalidRequests()
    {
        WorkspaceRuntime runtime = Runtime();
        WorkspaceGrant grant = runtime.Issue(
            GrantId,
            Owner,
            AgentId,
            ["notes"],
            new HashSet<WorkspaceOperation> { WorkspaceOperation.Read },
            Now);

        WorkspaceGrant revoked = runtime.Revoke(grant, Now.AddMinutes(5));
        Check.Equal(2L, revoked.Version, "Revocation increments the grant version.");
        Check.Equal(Now.AddMinutes(5), revoked.RevokedAt, "Revocation records the time.");
        Check.Equal(
            WorkspaceDecision.DeniedRevoked,
            runtime.Authorize(revoked, Request(WorkspaceOperation.Read, "notes/today.md"), Now.AddMinutes(6)).Decision,
            "A revoked grant is denied.");
        Check.Equal(revoked, runtime.Revoke(revoked, Now.AddMinutes(7)), "Revocation is idempotent.");

        Check.Equal(
            WorkspaceDecision.DeniedInvalid,
            runtime.Authorize(grant, new WorkspaceRequest("", AgentId, WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "An empty owner is invalid.");
        Check.Equal(
            WorkspaceDecision.DeniedInvalid,
            runtime.Authorize(grant, Request(WorkspaceOperation.Read, "notes/today.md"), default).Decision,
            "A default clock is invalid.");

        WorkspaceGrant wrongWorkspace = grant with { WorkspaceId = "workspace-2" };
        Check.Equal(
            WorkspaceDecision.DeniedScope,
            runtime.Authorize(wrongWorkspace, Request(WorkspaceOperation.Read, "notes/today.md"), Now).Decision,
            "A grant for another workspace is denied.");
    }

    private static WorkspaceRuntime Runtime() =>
        new(new WorkspaceScope(
            WorkspaceId,
            "C:\\workspace",
            ["notes", "src"],
            new HashSet<WorkspaceOperation>
            {
                WorkspaceOperation.Read,
                WorkspaceOperation.Write,
                WorkspaceOperation.Execute,
            }));

    private static WorkspaceRequest Request(WorkspaceOperation operation, string relativePath) =>
        new(Owner, AgentId, operation, relativePath);
}
