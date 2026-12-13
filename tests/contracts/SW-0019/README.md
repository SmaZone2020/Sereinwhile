# SW-0019 Tasks, MCP and reviewed skills

This slice adds a bounded task and tool-approval runtime at
[Sereinwhile.Tasks](../../../src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj) with a
durable PostgreSQL adapter at
[Sereinwhile.Tasks.Postgres](../../../src/Sereinwhile.Tasks.Postgres/Sereinwhile.Tasks.Postgres.csproj),
a bounded MCP stdio client and reviewed-skill loader at
[Sereinwhile.Tools](../../../src/Sereinwhile.Tools/Sereinwhile.Tools.csproj),
and a console contract fixture here. It proves bounded checkpoints, explicit tool
grants, exact-scope approval cards, expiry/revocation, the MCP initialize/list/
call boundary, environment isolation, transport limits, hash-pinned skill
loading and a durable service round trip. It does not execute a local tool or
grant a permission.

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
- **MCP stdio boundary.** The client starts a configured executable with an
  argument list, never a shell, clears the inherited child environment and adds
  only explicit variables. It bounds the command, arguments, message bytes,
  tool count, pages, schema and argument payload; rejects malformed JSON-RPC,
  mismatched ids, duplicate tools, unsupported protocol versions, oversized
  responses and timeouts; drains stderr without logging it; and kills the
  process tree on dispose if it does not exit.
- **Reviewed tools only.** `AllowedTools` is required. The client can call only a
  tool that both the caller listed and the server returned; a tool outside that
  set is `ToolNotListed`. A server-reported tool failure (`isError`) is separate
  from a protocol or transport error.
- **Reviewed skills.** `ReviewedSkillLoader` reads only explicitly catalogued
  directories under a trusted root. A skill loads only when its exact `SKILL.md`
  bytes match the pinned SHA-256, its frontmatter name matches the catalog and
  its size/description/body stay within bounds. Skill text grants no permission;
  bundled scripts are flagged but never read or executed.
- **No hidden execution.** `AuthorizeTool` returns a typed decision only; the MCP
  client exposes a protocol boundary, not an approval bypass. There is no local
  tool invocation, model call, network request, file write or UI surface.
- **Durable adapter.** `DurableTaskService` runs every mutation inside an
  `ITaskStore` transaction. The PostgreSQL adapter takes a per-task advisory
  lock, writes the aggregate with a version guard and replaces child rows in the
  same transaction. The in-memory fixture round-trips a fresh service; the
  separate [PostgreSQL fixture](../SW-0019-postgres/README.md) proves restart
  recovery, durable approvals, concurrent writers and guards.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj -c Release
dotnet format src/Sereinwhile.Tasks/Sereinwhile.Tasks.csproj --verify-no-changes --no-restore
dotnet build src/Sereinwhile.Tools/Sereinwhile.Tools.csproj -c Release
dotnet format src/Sereinwhile.Tools/Sereinwhile.Tools.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0019/TaskChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0019/TaskChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0019/TaskChecks.csproj --verify-no-changes --no-restore
node tests/contracts/SW-0019-postgres/runner.mjs
git diff --check
```

The fixture spawns its own executable as a deterministic stdio MCP server for
the transport groups. It prints eight `PASS` groups followed by
`SW-0019 task checks passed (8 groups).` The PostgreSQL runner needs `PG_BIN`
and prints four `PASS` groups.

## Known limits

- Task and approval state is durable only through the explicit
  `Sereinwhile.Tasks.Postgres` adapter. There is no task list/search, retention
  or archiving, and no multi-process ownership beyond the per-task advisory lock.
- MCP is stdio-only. There is no HTTP/SSE transport, OAuth, server-initiated
  sampling/roots, reconnect/resume, or a supervisor that restarts a crashed
  server. Transport timeouts fault the client and require a new connection.
- The MCP client enforces the reviewed allowlist but does not itself check a
  `ToolGrant` or approval card. The caller must authorize the call through the
  task runtime or an equivalent policy boundary before invoking it.
- Skill loading is text-only and catalog-driven. There is no discovery of
  arbitrary directories, signature service, sandbox, script review or execution,
  persistence or approval UI.
- No model evaluation, task planner, scheduler integration, Host/API surface or
  inline UI card rendering is claimed.
