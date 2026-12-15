# SW-0075 opt-in model tool-calling and reviewed memory extraction

This slice adds two per-Agent autonomy flags (`toolCalling`,
`memoryExtraction`) default false through migration 16 and the existing
owner-authenticated autonomy API/Cognition UI, an owner-triggered bounded model
tool-calling run with structured preflight authorization and approval-only
mutating/external proposals, and a Host-env-gated memory extraction loop storing
only pending candidates with chat/cycle provenance plus owner review/dismiss/
delete APIs and Memory UI. No plugins/studios (SW-0071), communication/workspace
depth (SW-0072), native shell or release packaging is included.

## Scope and decisions

- **Migration 16 (`tool-memory-autonomy`, `src/Sereinwhile.Persistence/Sql/0007-tool-memory.sql`)**
  extends `agent_autonomy_setting` with `tool_calling`/`memory_extraction`
  default false, and adds `tool_call_run`, `memory_extraction_cycle`,
  `memory_extraction_candidate` with owner/Agent composite scope/cascades and
  bounded checks. Existing migrations are untouched. No prompt, model output,
  reasoning, tool arguments/results or secrets are stored in run/cycle tables;
  reviewed candidate text is stored for the owner to review.
- **Autonomy API/UI:** `GET/PUT /api/agents/{agentId}/autonomy` exposes the
  seven flags (legacy five-field PUT bodies remain accepted and default the new
  flags false; unknown/partial bodies 400). Enabling `toolCalling` requires
  `modelCognition` in the same settings (`409 ModelCognitionRequired`).
  `modelCognition`/`toolCalling`/`memoryExtraction` require ready provider
  route/credential, active matching model grant and positive hard
  `UserInteraction` budget (`409 ProviderNotReady`/`ModelGrantMissing`/
  `BudgetAllocationMissing`). Paused Agents may store settings; revoked Agents
  have revoked grants so model-backed new flags fail the grant prerequisite
  while non-model flags remain storable. Cognition UI adds the two official
  already-vendored Switch controls with descriptions, prerequisite/error/
  default-off/paused/revoked guidance; no vendor/pin/component exception changes
  (51 pins unchanged).
- **Tool-calling runs:** `POST /api/agents/{agentId}/tasks/{taskId}/tool-runs`
  (`{ commandId }`) and `GET /api/agents/{agentId}/tool-runs/{runId}` use
  owner-auth management guards (dev no-auth 403 `ManagementRequiresOwnerAuth`),
  management rate limit and required audit (`tool/tool.model_run`, 503
  `AuditUnavailable` fail-closed). Preconditions: Host
  `SEREINWHILE_TOOL_CALLING=1`, per-Agent `modelCognition`+`toolCalling`,
  Available Agent, owned running non-expired task, model prerequisites. Each
  idempotent run (owner/Agent/commandId) makes at most 2 bounded model calls
  (strict JSON `CallTool`/`Finish` proposal, exact fields, 384 max output
  tokens, deadline clamped 1-20s, max 8192 output chars, stable per-step keys)
  through existing `ModelExecutionService` hard-budget/grant/ledger
  (`BudgetCategory.UserInteraction`). Structured preflight checks Host MCP
  allowlist, active tool grant (tool/resource prefix/class/expiry/revocation),
  task ownership/state/scope/deadline and class policy:
  - `ReadOnly` with active grant executes automatically through the shared
    bounded MCP call path (same checks as existing tool endpoint) and records
    only typed step metadata; tool result content is fed only in-memory to the
    next bounded model step and never stored/logged.
  - `Mutating`/`External` (or any approval-required call) create/attach an
    exact-scope pending approval via `DurableTaskService.RequestApprovalAsync`
    and stop `AwaitingApproval` without executing. Owner approval + actual
    execution remain on the existing `POST .../tasks/{taskId}/tools/execute`
    path (rechecks task ownership/scope/grant/approval).
  - Typed failures: `HostToolCallingDisabled`, `ToolCallingNotEnabled`,
    `ModelCognitionRequired`, `AgentUnavailable`, `ProviderNotReady`,
    `ModelGrantMissing`, `BudgetAllocationMissing`, `TaskNotFound`,
    `TaskNotRunning`, `IdempotencyConflict`, `RunInProgress`, `BudgetDenied`,
    `PolicyDenied`, `GrantDenied`, `ToolNotConfigured`, `InvalidArguments`,
    `MalformedResponse`, `OutputTooLarge`, `StoreFailure`; malformed/denied
    paths persist `Failed` state and audit with no tool execution (preflight
    denials before model call make zero provider/tool calls).
- **Memory extraction:** `SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS`
  (1-3600, unset default off) registers `MemoryExtractionHostedService`; each
  pass requires Available Agent + per-Agent `memoryExtraction`, scans completed
  chat turns created after the autonomy update that have no cycle row, and
  makes one bounded model call per unprocessed turn through
  `ModelExecutionService` (512 max output tokens, strict bounded JSON 0-5
  candidates, length/confidence checks, credential-material filter). After the
  call it rechecks Agent/flag; disabled/paused/revoked discards candidates.
  Only `Pending` candidates with conversation/user-message/assistant-message/
  cycle/model provider/model id provenance and a durable `memory_extraction_cycle`
  row are stored; nothing is auto-committed to `memory_fact`/`profile_fact`.
  Malformed output, revoked model grant, budget denial and unavailable Agents
  fail closed without candidates (revoked grant/budget before provider call
  produce zero provider requests).
- **Memory review API/UI:** owner-auth management guards/rate limit/required
  audit on `GET /api/agents/{agentId}/memory/candidates?status=Pending|Accepted|Rejected|All&limit=...`
  (default Pending 50, max 100), `POST .../candidates/{id}/accept`,
  `POST .../candidates/{id}/reject`, `DELETE .../candidates/{id}`. Accept checks
  candidate Pending, commits via existing `IMemoryStore.RememberAsync` with
  memory id = candidate id, source kind `chat-extraction`, source id candidate
  id and reference containing conversation/assistant message ids; memory
  conflict/duplicate returns 409 and leaves candidate Pending. Reject marks
  `Rejected` (kept for history); delete removes the row permanently. MemoryView
  adds a bounded review card (no new components) with provenance, confidence,
  long-value wrapping, refresh, accept/dismiss/delete confirmation, loading/
  empty/error/offline/conflict states and en/zh-CN copy.

## Verification

`node tests/contracts/SW-0075/runner.mjs` (with `PG_BIN`) builds Host/Web and
runs disposable PostgreSQL + loopback synthetic provider + local mock MCP stdio
fixture + real Host phases:

1. migration 16/columns/tables, autonomy defaults/prerequisites/auth/origin/
   version conflict/owner isolation/audit, Host env gating for both features,
   paused setting storage;
2. provider-not-ready prerequisites and dev-no-auth 403 denials for all new
   routes;
3. tool-calling API: per-Agent flag/ModelCognition/required grant, paused/
   revoked/revoked-grant/budget/malformed/task mismatch fail closed, read-only
   grant execution with two bounded model calls and 80 settled ledger units,
   idempotent replay/conflict, exact-scope external approval + owner approve +
   existing-path execution, mutating approval-only, revoked tool grant denial,
   audit and restart persistence with Host env still required;
4. memory extraction: default off/no extraction call; enable -> pending
   candidates with provenance and sensitive candidate dropped/no auto-commit;
   accept commits through memory path/recall; conflict accept 409; reject/delete
   removes; disable stops extraction; malformed/paused/revoked/grant-revoked/
   budget-denied fail closed; restart persistence and Host env still required;
5. Host logs/audit/run/cycle storage secret and private-reasoning scans;
6. Playwright UI: 7 autonomy switches/ModelCognitionRequired/save/provenance
   review accept/dismiss/delete confirmation/loading/empty/error/offline/
   conflict, desktop/mobile light/dark/reduced-motion/zh-CN, keyboard focus,
   request boundary and 22 screenshots under `screenshots/` (no DEBUG captures).

Also updated: SW-0056/SW-0057 migration counts (16), SW-0070 verify switch
count/keys (7) and refreshed screenshots, SW-0063 verify control keys (7) and
refreshed screenshots.

## Not Run / limitations

Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
reader/high-contrast/200% zoom, Docker UI smoke/SW-0032, SW-0062/0064/0065/
SW-0017 browser reruns, live/paid provider calls, release packaging, SW-0071+
scopes. Known residual: accept writes memory fact then candidate status in two
stores (a crash between them can leave a fact with a pending candidate; a retry
returns 409 Duplicate); extraction scans turns by `created_at >= autonomy.updatedAt`
so a turn created before opt-in but completed after it is not extracted.
