# SW-0019 Tasks, MCP and reviewed skills

This slice adds an in-memory task and tool-approval runtime at
[Sereinwhile.Tasks](../../../src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj) and
a console contract fixture here. It proves bounded checkpoints, explicit tool
grants, exact-scope approval cards, expiry/revocation and owner/Agent scoping.
It does not execute any tool.

## What is enforced

- **Bounded task checkpoints.** A plan has 1-16 uniquely named steps, a deadline,
  and a checkpoint bound between the step count and 64. Steps are checkpointed
  strictly in order; outputs are non-empty and at most 4 096 characters; the
  last checkpoint completes the task. Empty/oversized output, a wrong step, a
  late checkpoint, a duplicate task id or an invalid plan fail typed.
- **Explicit tool grants.** A grant names the owner, Agent, tool, resource
  prefix, tool class (read-only/mutating/external), issuance/expiry and version.
  A call must match the owner/Agent/tool/class, stay within the prefix, and use
  an unexpired, unrevoked grant.
- **Approval before external execution.** An external call without an approved
  card returns `ApprovalRequired`. `RequestApproval` returns a pending
  `ToolApproval` whose `Scope` is exactly the proposed tool/resource/class; the
  card expires and can be approved, rejected or revoked once. `AuthorizeTool`
  requires a matching approved, unexpired card and rejects a different scope.
- **No hidden execution.** `AuthorizeTool` returns a typed decision only; there
  is no tool invocation, model call, network request, file write or UI surface.
- **Owner/Agent scoping.** A grant for another owner/Agent is denied; a cancelled
  task denies tool authorization.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj -c Release
dotnet format src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0019/TaskChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0019/TaskChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0019/TaskChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints four `PASS` groups followed by
`SW-0019 task checks passed (4 groups).`

## Known limits

- State is in-memory and single-process; there is no PostgreSQL task/approval
  table, restart recovery or multi-process approval coordination.
- No MCP client/server transport, tool process, skill loader, sandbox, external
  effect or inline UI card rendering is included. The API exposes the typed card
  data a UI would render.
- Approval cards do not include a full argument payload, only the resource and
  class; the caller must bind the actual arguments at execution time.
- No model evaluation, task planner, scheduler integration or Host/API surface is
  claimed.
