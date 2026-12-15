# HTTP and Streaming Contract

Status: current for software release candidate `0.1.0-rc.1` (2026-12-15) on local `main`, including SW-0072 communication policy/local notification endpoints, richer reviewed Radar source/search + versioned per-topic controls, and authorization-backed workspace root/grant/file/execute operations; SW-0073 web accessibility/localization/performance hardening (no API route changes); and prior SW-0071 plugin/studios, SW-0075 tool-calling/memory extraction and SW-0070 autonomy. Independent of the v0.3.0 design archive; no formal API versioning guarantee beyond this release candidate.

Owner: `Sereinwhile.Host` (`Program.cs`, `HostContracts.cs`, `HostAuthContracts.cs`)
and `Sereinwhile.Chat` (`ChatContracts.cs`, `ChatService.cs`). Source of truth is
the code; this document describes the wire contract the Web client actually uses.

## 1. Scope and trust boundary

- The Host is a single-owner service. The product default requires owner setup
  and an owner session/token: `/api/health`, `GET /api/readiness`,
  `/api/setup/status`, `POST /api/auth/login` and `POST /api/setup/complete`
  stay public; every other API route requires the owner session cookie or the
  optional decision-B access token. Requests without credentials get 401,
  cross-origin mutations get 403, failed auth is rate-limited (429 with
  `Retry-After`), and an unauthenticated setup mutation fails closed.
- There is no unauthenticated admin route. Owner-authenticated management API
  routes live under `/api/management/*`, and the per-Agent autonomy routes
  `/api/agents/{agentId}/autonomy` use the same owner-auth boundary and
  dev-no-auth fail-closed check (403 `ManagementRequiresOwnerAuth`). In explicit
  `SEREINWHILE_DEV_NO_AUTH=1` mode chat remains open, but management and
  autonomy reads/mutations fail closed with 403 `ManagementRequiresOwnerAuth`
  unless a valid owner session cookie is present.
  Sensitive route classes have bounded in-process per-minute limits with typed
  429 `TooManyRequests` and `Retry-After` (defaults/config in section 2.9).
- On startup in owner auth mode with no owner credential, the Host prints one
  one-time setup code once to its console. The code is single-use, expires after
  15 minutes, locks after 5 failed attempts, and is not persisted or logged
  again. `POST /api/setup/complete` exchanges it for the owner credential and an
  HttpOnly, SameSite=Strict session cookie (`Secure` when HTTPS is enabled).
  Sessions are random 32-byte tokens stored only as SHA-256 hashes with a
  7-day lifetime; the owner credential is stored only as a PBKDF2-SHA256 hash.
- `SEREINWHILE_DEV_NO_AUTH=1` is an explicit local dev/test-only opt-in that
  disables owner auth and is used by `compose.dev.yaml` and test runners. It
  cannot be combined with `SEREINWHILE_ALLOW_REMOTE=1` or
  `SEREINWHILE_ACCESS_TOKEN`, and it is never the clean-install default.
- The optional remote profile requires a 32+ character access token, a TLS
  certificate and `SEREINWHILE_ALLOW_REMOTE=1`; owner session cookies are
  Secure, the decision-B Bearer/Basic token remains compatible, and
  `/api/health` stays open for the container probe.
- The owner identity is `SEREINWHILE_OWNER_USER_ID`, read only by the Host. No
  request field, query parameter or browser control selects the owner.
- The provider route, endpoint, price, model and secret-key name are Host
  configuration. The browser cannot select or read them. `secret_key_name` is a
  reference, never the secret value. Provider keys are configured only through
  host env or the Admin CLI; diagnostics never reveal the endpoint, key name or
  secret and perform no paid test call.
- Request DTOs use `JsonUnmappedMemberHandling.Disallow`: an unknown field is a
  400 before the handler runs. In particular, sending `ownerUserId`,
  `endpoint`, `price`, provider credentials or autonomy fields is rejected.
- The default bind is loopback. The explicit remote profile requires the access
  token and TLS certificate above and `SEREINWHILE_ALLOW_REMOTE=1`; a
  container-only opt-in permits the wildcard bind inside Compose. The published
  host port defaults to loopback.
- This is not a public multi-user API. The remote profile is single-owner; do
  not expose it to multiple users without the identity/authorization work in the
  backlog. The browser setup/login/control-center UI (SW-0062) consumes these
  contracts same-origin; provider route/secret configuration stays host-side.

Base URL in the local Compose stack: `http://127.0.0.1:5217/`. The Host also
serves the built Web client from the same origin; API calls are relative.

## 2. Endpoints

All responses are JSON unless marked as an event stream. JSON property names are
camelCase; null optional fields are omitted.

| Method | Path | Request | Success response | Purpose |
| --- | --- | --- | --- | --- |
| GET | `/api/health` | none | `{ "status": "ok" }` | Public liveness only; does not check the database or provider. |
| GET | `/api/readiness` | none | `ReadinessDto` (200 or 503) | Public dependency-aware readiness: DB/migration/provider/outbox/loop booleans, no secrets. |
| GET | `/api/setup/status` | none | `SetupStatusDto` | Public read-only setup state, existing workspace flags and secret-free provider readiness/guidance. |
| POST | `/api/setup/complete` | `CompleteSetupRequest` | `AuthSessionDto` + session cookie | Public same-origin exchange of the one-time setup code for owner credential/session; closes after setup. |
| POST | `/api/setup/agent` | `CreateFirstAgentRequest` | `FirstAgentDto` | Owner-authenticated first-Agent creation; only when zero Agents exist and provider is ready; default Lvy Ma/budget/grant; all autonomy off. |
| POST | `/api/auth/login` | `LoginRequest` | `AuthSessionDto` + session cookie | Public same-origin owner login; failed attempts are rate-limited. |
| POST | `/api/auth/logout` | none | 204 + cleared cookie | Owner-authenticated logout; revokes the presented session cookie. |
| GET | `/api/auth/me` | none | `AuthSessionDto` | Owner-authenticated session summary (`access-token`, `session` or explicit `dev-no-auth`). |
| GET | `/api/host` | none | `HostDto` | Static host mode/boundary description (auth mode may be `owner-session`, token/TLS variants or `dev-no-auth`). |
| GET | `/api/chat/capabilities` | none | `ChatCapabilitiesDto` | Owner-authenticated read-only chat capability limits/defaults; no secrets or endpoints. |
| GET | `/api/roster` | none | `{ "agents": AgentDto[] }` | Owner-scoped Agent roster with grant summaries. |
| GET | `/api/agents/{agentId}/conversations` | none | `ConversationSummaryDto[]` | Owner/Agent-scoped conversation list. |
| POST | `/api/agents/{agentId}/conversations` | `CreateConversationRequest` | `ConversationDto` | Idempotent create/resume by supplied conversation id. |
| GET | `/api/conversations/{conversationId}` | none | `ConversationDto` | Conversation, messages, bounded image metadata, sources and last turn. |
| GET | `/api/conversations/{conversationId}/messages/{messageId}/images/{imageId}` | none | image bytes (`Content-Type` from stored media type) | Owner/Agent/conversation/message-scoped persisted user image bytes; `X-Content-Type-Options: nosniff`, `Cache-Control: no-store`. |
| GET | `/api/agents/{agentId}/budget` | none | `{ "budget": BudgetDto \| null }` | User-interaction budget partition. |
| GET | `/api/agents/{agentId}/memory` | query parameters | `MemoryRecallDto` | Lexical memory recall with subject/predicate filters and bounds. |
| POST | `/api/agents/{agentId}/memory` | `RememberMemoryRequest` | `MemoryWriteDto` | Store a fact; duplicate or overlapping conflict returns 409. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/exclude` | `ExcludeMemoryRequest` | 204 | Hide the fact until a future time. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/delete` | none | 204 | Permanently delete the fact and propagate to derived facts. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/supersede` | none | 204 | Mark the fact superseded without deleting its history. |
| GET | `/api/agents/{agentId}/profile/persona` | none | `{ "persona": PersonaDto \| null }` | Owner/Agent-scoped active persona. |
| PUT | `/api/agents/{agentId}/profile/persona` | `SetPersonaRequest` | `PersonaDto` | Replace style-only persona; requested permissions must be a subset of active Agent grant capabilities. |
| GET | `/api/agents/{agentId}/profile/facts` | none | `{ "facts": ProfileFactDto[] }` | Owner/Agent-scoped profile facts (up to 64, ordered by key). |
| GET | `/api/agents/{agentId}/profile/facts/{key}` | none | `{ "fact": ProfileFactDto \| null }` | Read one owner/Agent-scoped profile fact. |
| PUT | `/api/agents/{agentId}/profile/facts/{key}` | `SetProfileFactRequest` | `ProfileFactDto` | Upsert an owner/Agent-scoped profile fact with version increment. |
| GET | `/api/agents/{agentId}/cognition` | none | `CognitiveStatusDto` | Owner/Agent-scoped durable cognition blackboard and committed action status (`pendingReflections` reflects durable motivation state when present). |
| GET | `/api/agents/{agentId}/autonomy` | none | `AutonomyStateDto` | Owner-authenticated per-Agent autonomy flags (all seven false default, including `toolCalling`/`memoryExtraction`), optimistic version, timestamps and model prerequisite booleans. |
| PUT | `/api/agents/{agentId}/autonomy` | `UpdateAutonomyRequest` | `AutonomyStateDto` | Owner-authenticated optimistic update of the per-Agent autonomy flags; audit `management/autonomy.update`; ModelCognition/ToolCalling/MemoryExtraction enable require provider route ready, active matching model grant and positive hard UserInteraction budget; ToolCalling also requires ModelCognition. |
| GET | `/api/agents/{agentId}/memory/candidates` | none (`status` Pending/Accepted/Rejected/All, `limit` 1-100) | `MemoryExtractionCandidateListDto` | Owner-authenticated pending/reviewed memory extraction candidates with provenance; default Pending. |
| POST | `/api/agents/{agentId}/memory/candidates/{candidateId}/accept` | none | `MemoryExtractionCandidateDto` | Owner-authenticated review accept; commits through existing memory store with chat provenance; audit `management/memory_candidate.accept`; 409 Conflict/Duplicate/AlreadyReviewed; never auto-commits. |
| POST | `/api/agents/{agentId}/memory/candidates/{candidateId}/reject` | none | `MemoryExtractionCandidateDto` | Owner-authenticated dismiss/reject candidate (status Rejected); audit `management/memory_candidate.reject`. |
| DELETE | `/api/agents/{agentId}/memory/candidates/{candidateId}` | none | 204 | Owner-authenticated permanent candidate row deletion; audit `management/memory_candidate.delete`. |
| POST | `/api/agents/{agentId}/tasks/{taskId}/tool-runs` | `RunToolCallingRequest` `{ commandId }` | `ToolCallRunDto` | Owner-triggered bounded model tool-calling run; requires Host `SEREINWHILE_TOOL_CALLING=1`, per-Agent `modelCognition`+`toolCalling`, Available Agent, owned running task, active model prerequisites and idempotent `commandId`; audit `tool/tool.model_run` with 503 `AuditUnavailable` fail-closed. |
| GET | `/api/agents/{agentId}/tool-runs/{runId}` | none | `ToolCallRunDto` | Owner-authenticated retrieval of persisted bounded tool-call run state/metadata (no arguments, results, model output or reasoning). |
| GET | `/api/agents/{agentId}/tasks` | none | `TaskListDto` | Owner/Agent-scoped bounded task list (up to 50 newest) with plan, checkpoints, exact-scope approvals, version and server `expired`. |
| POST | `/api/agents/{agentId}/tasks` | `CreateTaskRequest` (taskId optional) | `TaskResponseDto` | Create a durable bounded task plan (1–16 steps, future deadline, maxCheckpoints bounds). |
| GET | `/api/agents/{agentId}/tasks/{taskId}` | none | `TaskDetailResponseDto` | Owner/Agent-scoped task detail including plan steps, checkpoints, approval cards/state, version and `expired`. |
| POST | `/api/agents/{agentId}/tasks/{taskId}/start` | none | `TaskResponseDto` | Start a Created task (deadline guarded). |
| POST | `/api/agents/{agentId}/tasks/{taskId}/checkpoint` | `CheckpointTaskRequest` | `TaskResponseDto` | Record the next sequential step checkpoint (output 1–4096; Completes after last step). |
| POST | `/api/agents/{agentId}/tasks/{taskId}/cancel` | none | `TaskResponseDto` | Cancel a Created/Running task. |
| POST | `/api/agents/{agentId}/tasks/{taskId}/approvals` | `RequestToolApprovalRequest` | `TaskResponseDto` | Request an exact-scope tool approval card (Running task; class ReadOnly/Mutating/External; lifetime 1–3600s; publishes Outbox event). |
| POST | `/api/agents/{agentId}/tasks/{taskId}/approvals/{approvalId}/decision` | `DecideToolApprovalRequest` | `TaskResponseDto` | Approve/Reject/Revoke a Pending non-expired approval card (idempotency/expiry fail closed). |
| GET | `/api/tools` | none | `ToolCatalogDto` | Owner-authenticated read-only configured MCP tool descriptors and reviewed-skill metadata (no config paths/secrets). |
| GET | `/api/skills` / `/api/skills/{name}` | none | `SkillListDto` / `SkillDetailDto` | Reviewed skill metadata and read-only SKILL.md body; scripts flagged, never executed. |
| GET | `/api/agents/{agentId}/tool-grants` | none | `ToolGrantListDto` | Owner/Agent-scoped expiring/revocable tool grants (bounded up to 200). |
| POST | `/api/agents/{agentId}/tool-grants` | `IssueToolGrantRequest` | `ToolGrantResponseDto` | Issue a grant for a configured tool, safe relative resource prefix, class and bounded expiry (>=60s/<=365d). |
| POST | `/api/agents/{agentId}/tool-grants/{grantId}/revoke` | none | `ToolGrantResponseDto` | Idempotent versioned revoke of a tool grant. |
| POST | `/api/agents/{agentId}/tasks/{taskId}/tools/execute` | `ExecuteToolRequest` | `ToolExecutionDto` | Audited tool execution requiring available Agent, host-allowlisted tool, active scoped grant, task ownership/running/not-expired and (External) approved exact-scope card; returns content + `isError` or typed error. |
| GET | `/api/agents/{agentId}/inbox` | none | `InboxListDto` | Owner/Agent-scoped durable Inbox items (bounded up to 200) with kind/title/body/evidence/topic/status/receipt/time. |
| POST | `/api/agents/{agentId}/inbox/{messageId}/read` | none | `InboxItemDto` | Mark a Delivered Inbox item Read; preserves receipt; typed NotFound/NotDelivered otherwise. |
| POST | `/api/conversations/{conversationId}/messages` | `SendMessageRequest` | `text/event-stream` | Persist the user turn and stream the assistant result. |
| GET | `/api/management/agents` | none | `ManagementAgentListDto` | Owner-authenticated Agent snapshots/grants/budget allocations. |
| GET | `/api/management/agents/{agentId}` | none | `ManagementAgentDto` | Owner-authenticated Agent snapshot plus optional ledger budget state. |
| POST | `/api/management/agents` | `CreateManagementAgentRequest` | `ManagementAgentDto` | Idempotent Agent creation on the host trusted route; default Lvy Ma; explicit budget/grant; autonomy off. |
| PUT | `/api/management/agents/{agentId}/model` | `ConfigureManagementAgentModelRequest` | `ManagementAgentDto` | Configure model within the trusted route with version guard. |
| POST | `/api/management/agents/{agentId}/pause` | `ChangeManagementAgentStatusRequest` | `ManagementAgentDto` | Version-guarded pause. |
| POST | `/api/management/agents/{agentId}/resume` | `ChangeManagementAgentStatusRequest` | `ManagementAgentDto` | Version-guarded resume. |
| POST | `/api/management/agents/{agentId}/revoke` | `ChangeManagementAgentStatusRequest` | `ManagementAgentDto` | Version-guarded terminal revoke (revokes grants). |
| GET | `/api/management/audit` | query `category`, `cursor`, `limit` | `ManagementAuditListDto` | Owner-scoped bounded host audit trail; limit 1-200 (default 50). |
| GET | `/api/management/stats` | none | `OperationsStatsDto` | Owner-authenticated secret-free outbox/inbox/cognition/loop stats. |
| GET/POST | `/api/plugins` | manifest JSON on POST | `PluginListDto` / `PluginResponseDto` | Owner-authenticated owner-scoped plugin manifest list (limit 1-100) and register-into-quarantine; metadata only, no code loaded. |
| GET | `/api/plugins/{pluginId}/{version}` | none | `PluginResponseDto` | Owner-authenticated plugin record read. |
| POST | `/api/plugins/{pluginId}/{version}/review` | `{ approve: boolean }` | `PluginResponseDto` | Owner-authenticated manifest review (`Reviewed`/`Rejected`); audit required. |
| POST | `/api/plugins/{pluginId}/{version}/enable` (also `/disable`, `/revoke`) | none | `PluginResponseDto` | Owner-authenticated lifecycle transitions; enable requires approved `Reviewed`/`Disabled` version and disables older enabled versions; revoked is terminal; audit required. |
| GET/PUT | `/api/agents/{agentId}/mind` | `{ expectedVersion, values }` on PUT | `MindStateDto` | Owner-authenticated owner/Agent-scoped durable working-state snapshot with optimistic version. |
| GET/POST | `/api/agents/{agentId}/mind/journal` | query filters + entry JSON on POST | `JournalListDto` / `JournalEntryDto` | Owner-authenticated durable journal with kind/source/evidence/visibility/time filters, limit 1-100 and keyset cursor. |
| GET | `/api/agents/{agentId}/prompts/templates` | none | `PromptTemplateListDto` | Reviewed English prompt catalog templates (id/version/text/variables). |
| GET | `/api/agents/{agentId}/prompts` | optional `name` | `PromptVersionListDto` | Owner/Agent-scoped bounded prompt version summaries (max 200). |
| GET | `/api/agents/{agentId}/prompts/{name}/versions/{version}` | none | `PromptVersionResponseDto` | Prompt version detail with content/hash/status/times. |
| POST | `/api/agents/{agentId}/prompts/{name}/versions` | `{ content }` | `PromptVersionResponseDto` | Creates a bounded safe English runtime draft version (1-4000 chars, <=200 lines); audit required. |
| POST | `/api/agents/{agentId}/prompts/{name}/versions/{version}/review` | none | `PromptVersionResponseDto` | Draft -> Reviewed; audit required. |
| POST | `/api/agents/{agentId}/prompts/{name}/versions/{version}/activate` | none | `PromptVersionResponseDto` | Reviewed -> Active, superseding prior active; audit required. |
| POST | `/api/agents/{agentId}/prompts/{name}/rollback` | `{ targetVersion }` | `PromptVersionResponseDto` | Creates a new Active version from a non-draft target and supersedes current active; audit required. |
| GET | `/api/agents/{agentId}/prompts/{name}/diff?fromVersion=&toVersion=` | none | `PromptDiffDto` | Bounded line-level diff of two prompt versions. |
| GET | `/api/agents/{agentId}/skills` | optional `name` | `StudioSkillListDto` | Owner/Agent-scoped bounded skill version summaries (max 200); text-only, metadata capabilities never grant permissions. |
| GET | `/api/agents/{agentId}/skills/{name}/versions/{version}` | none | `StudioSkillResponseDto` | Skill version detail with content/hash/status/times. |
| POST | `/api/agents/{agentId}/skills` | `{ name, description, content, license?, source?, declaredCapabilities? }` | `StudioSkillResponseDto` | Register bounded safe text-only skill into `Quarantined`; audit required. |
| POST | `/api/agents/{agentId}/skills/{name}/versions/{version}/review` | `{ approve: boolean }` | `StudioSkillResponseDto` | Quarantined -> Reviewed/Rejected; audit required. |
| POST | `/api/agents/{agentId}/skills/{name}/versions/{version}/activate` (also `/disable`, `/revoke`) | none | `StudioSkillResponseDto` | Lifecycle transitions (reviewed/disabled -> Active; Active -> Disabled; Revoked terminal and unrecoverable without a new version); audit required. |
| GET/POST | `/api/agents/{agentId}/lab/evaluations` | target JSON on POST | `LabEvaluationListDto` / `LabEvaluationResponseDto` | Durable deterministic local evaluation over Prompt/Skill version, Evolution proposal or bounded inline fixture; six fixed checks; no model/network call and no auto-apply; audit required on POST. |
| GET | `/api/agents/{agentId}/lab/evaluations/{runId}` | none | `LabEvaluationResponseDto` | Retrieve a persisted Lab evaluation. |
| GET/PUT | `/api/agents/{agentId}/communication/policy` | policy JSON on PUT | `CommunicationPolicyDto` | Owner-authenticated/audited default-off communication policy with optimistic version. |
| POST | `/api/agents/{agentId}/communication/evaluate` | message/score JSON | `CommunicationEvaluationDto` | Owner-triggered deterministic policy evaluation; only explicit `local-inbox` creates a local notification + receipt (no OS popup/network). |
| GET | `/api/agents/{agentId}/communication/notifications` (plus `/{notificationId}/read`), `/evaluations`, `/receipts` | optional `limit` 1-100 | list DTOs | Owner-authenticated local notification/evaluation/receipt reads; read mutation audited. |
| GET | `/api/agents/{agentId}/radar/sources` | none | reviewed source catalog | Host-configured reviewed Radar sources (no URLs/credentials). |
| PUT | `/api/agents/{agentId}/radar/topics/{topicId}` | topic JSON + `expectedVersion` | `RadarTopicDto` | Versioned richer topic update (source ids/search terms); 409 on conflict; audit required. |
| GET/POST/PUT | `/api/workspace/roots` (plus `/api/workspace/roots/{workspaceId}`, `/revoke`) | root JSON + `expectedVersion` on update/revoke | workspace root DTOs | Owner-scoped registered absolute workspace roots, prefixes/operations/state, optimistic version, required audit. |
| GET/POST | `/api/agents/{agentId}/workspace/grants` (plus `/{grantId}/revoke`) | grant JSON | workspace grant DTOs | Owner/Agent-scoped narrowing grants with optional expiry, revoke and required audit. |
| GET | `/api/workspace/commands` | none | configured command names/catalog | Host-configured allowlisted workspace command metadata (no secrets). |
| POST | `/api/agents/{agentId}/workspace/operations` | `{grantId, operation, relativePath, ...}` | bounded operation result / file content | Authorization-backed Read/List/Stat/Write/Execute with path rechecks, 64 KiB text bounds, SHA-256 write guard, no shell, fail-closed audit. |

`agentId` and `conversationId` are GUID path segments. An unknown or cross-owner
id is reported as not found; existence is not disclosed.

### `HostDto`

```json
{ "mode": "local", "authentication": "owner-session", "boundary": "single-owner" }
```

`authentication` reflects the active boundary (`owner-session`,
`owner-session+token-basic`, `owner-session-tls`,
`owner-session+token-basic-tls` or explicit `dev-no-auth`).

### `SetupStatusDto`, auth and first-Agent contracts

`GET /api/setup/status` returns only booleans, auth mode, provider/model names
and guidance (never endpoint, secret key name or secret value):

```json
{
  "setupRequired": true,
  "ownerConfigured": false,
  "existingWorkspace": false,
  "existingAgents": false,
  "authMode": "owner",
  "provider": {
    "configured": true,
    "routeValid": true,
    "secretAvailable": true,
    "ready": true,
    "provider": "synthetic",
    "model": "fixture-model",
    "guidanceKey": "provider_ready",
    "guidance": "The host-side provider route and credential are configured. Setup performs no paid provider test call."
  }
}
```

Guidance keys are `provider_ready`, `provider_not_configured`,
`provider_secret_missing` and `provider_route_invalid`. In explicit dev no-auth
mode `setupRequired` is false and `authMode` is `dev-no-auth`; setup/auth
mutations return 409 `SetupDisabled` or `AuthDisabled`.

`POST /api/setup/complete` accepts `{ "setupCode": "...", "credential": "..." }`
(credential 12-256 characters, no control characters, no leading/trailing
whitespace). Success returns `AuthSessionDto`, sets the HttpOnly SameSite=Strict
`sereinwhile_session` cookie (`Secure` over HTTPS), and closes setup. Replays
return 409 `SetupAlreadyCompleted`; invalid/expired/locked codes return 400
`InvalidSetupCode`; cross-origin mutations return 403 `OriginRejected`.

`POST /api/auth/login` accepts `{ "credential": "..." }` and returns
`AuthSessionDto` with a fresh session cookie; wrong credentials return 401
`InvalidCredentials`, unconfigured owners return 409 `SetupRequired`, and
repeated failures return 429 `TooManyRequests`. `POST /api/auth/logout` requires
auth, deletes the presented session row and clears the cookie. `GET
/api/auth/me` returns:

```json
{
  "authenticated": true,
  "authMode": "owner",
  "authMethod": "session",
  "ownerConfigured": true,
  "setupRequired": false
}
```

`authMethod` is `session`, `access-token` (decision-B compatibility) or
`dev-no-auth`. `POST /api/setup/agent` requires owner auth and an empty
workspace; it accepts `{ "name": "optional", "budgetLimitUnits": 10000 }` and
returns `FirstAgentDto` with `agentId`, `name`, `status`, `provider`, `model`,
`budgetLimitUnits` and the explicit `model.completion` grant summary. When the
workspace already has Agents it returns 409 `ExistingWorkspace`; when the
provider is not ready it returns 409 `ProviderNotReady` with the secret-free
guidance message and creates no Agent. Skipping first-Agent creation is simply
not calling the endpoint; setup completion already stands.

### `AgentDto` and grants

```json
{
  "agentId": "uuid",
  "name": "Analyst",
  "status": "Available",
  "provider": "synthetic",
  "model": "synthetic-chat",
  "grants": [
    {
      "capability": "model.completion",
      "operation": "invoke",
      "expiresAt": "2030-12-31T23:59:59+00:00",
      "revoked": false
    }
  ]
}
```

`status` is one of `Available`, `Paused`, `Revoked`. The roster never includes
an endpoint, price, secret-key name or credential value.

### `ConversationSummaryDto`

```json
{
  "conversationId": "uuid",
  "agentId": "uuid",
  "title": "New conversation",
  "createdAt": "2026-12-13T01:00:00+00:00",
  "updatedAt": "2026-12-13T01:01:00+00:00",
  "messageCount": 2,
  "lastTurnStatus": "Completed",
  "lastTurnError": "None"
}
```

`lastTurnStatus`/`lastTurnError` are omitted when no turn exists.

### `ConversationDto`

```json
{
  "conversationId": "uuid",
  "agentId": "uuid",
  "title": "New conversation",
  "createdAt": "2026-12-13T01:00:00+00:00",
  "updatedAt": "2026-12-13T01:01:00+00:00",
  "messages": [
    {
      "messageId": "uuid",
      "role": "user",
      "content": "Hello",
      "createdAt": "2026-12-13T01:00:30+00:00",
      "sources": []
    }
  ],
  "lastTurn": {
    "turnId": "uuid",
    "status": "Completed",
    "error": "None",
    "reservationRetained": false,
    "reservationId": "reservation-id",
    "inputTokens": 10,
    "outputTokens": 20,
    "actualUnits": 28
  }
}
```

`role` is `user` or `assistant`. `sources` are typed references attached to an
assistant message. `lastTurn` is omitted for an empty conversation.

### `CreateConversationRequest`

```json
{ "conversationId": "uuid", "title": "Optional title" }
```

- `conversationId` is required and non-empty. The client generates it.
- `title` is optional; blank/null becomes `New conversation`.
- The title is trimmed, must be at most 120 characters and must not contain
  control characters.
- Repeating the same id with the same Agent is idempotent. A different Agent for
  an existing id is a conflict.
- Creating under a revoked Agent is a conflict.

### `BudgetDto`

```json
{
  "category": "UserInteraction",
  "limitUnits": 10000,
  "settledActualUnits": 28,
  "reservedUnits": 0,
  "availableUnits": 9972,
  "version": 3
}
```

`budget` is null when the Agent has no UserInteraction allocation. The browser
sees units, not prices or provider credentials.

### Memory endpoints

The memory API is owner-scoped through `SEREINWHILE_OWNER_USER_ID`; the browser
cannot choose the owner. The Agent must exist for that owner. `agentId` and
`memoryId` are GUID path segments. The Host applies the idempotent memory schema
at startup.

`GET /api/agents/{agentId}/memory` accepts:

| Query | Default | Notes |
| --- | --- | --- |
| `query` | empty | Lexical terms; maximum 512 characters. |
| `subject`, `predicate` | null | Exact metadata filters; maximum 256 characters each. |
| `at` | now | ISO 8601 time used for the half-open validity window. |
| `limit` | 12 | 1-64 hits after ranking. |
| `maxCharacters` | 8000 | 256-32768 character budget for returned fact text. |

It returns `{ "hits": [ { "fact": MemoryFactDto, "score": number,
"matchedTerms": string[] } ], "considered": number }`. The retriever is lexical
only; it does not use an embedding or model.

`POST /api/agents/{agentId}/memory` accepts `RememberMemoryRequest`:

```json
{
  "memoryId": "optional client-generated uuid",
  "subject": "user.timezone",
  "predicate": "is",
  "value": "Asia/Shanghai",
  "validFrom": "optional ISO 8601",
  "validUntil": "optional ISO 8601",
  "sourceId": "conversation-1",
  "sourceKind": "conversation",
  "sourceReference": "turn-4",
  "confidence": 0.9,
  "derivedFrom": ["optional source memory ids"]
}
```

If `memoryId` is omitted the Host generates one; supply it for an idempotent
retry. `validFrom` defaults to now and source observation time is the Host's
current UTC time. A duplicate id returns 409 with the existing `fact`; an
overlapping different value returns 409 with the existing `conflict` fact. The
body never contains a credential. Exclude requires `{ "until": "ISO 8601" }` in
the future; delete and supersede take no body. These lifecycle calls return 204,
404 for an unknown id or 400 for an invalid request.

Memory conflicts and lifecycle errors use `{ "error": "...", "message": "..." }`
like the chat API. `InvalidRequest` is 400, `NotFound` is 404, `StoreFailure` is
503 and `AgentNotFound` is 404. The memory API uses the same Host access boundary
as chat: owner session/token by default, or explicit dev no-auth mode. It has no
multi-owner authorization.

### Profile and cognition endpoints

All profile and cognition routes are owner/Agent-scoped through
`HostAgentGuard` and the Host-resolved owner; the browser never sends an owner
id. Unknown or cross-owner Agents return 404 `AgentNotFound`; profile store
failures return 503 `StoreFailure`.

- `GET /api/agents/{agentId}/profile/persona` returns
  `{ "persona": { "personaId", "name", "tone", "instructions",
  "requestedPermissions", "activatedAt", "version" } | null }`. An unset persona
  means the reviewed default Lvy Ma persona applies to chat.
- `PUT /api/agents/{agentId}/profile/persona` accepts `personaId?`, `name`
  (1-128), `tone` (1-256), `instructions` (at most 32, each at most 8,000
  characters, total at most 24,000, no disallowed control characters) and
  `requestedPermissions?` (bounded non-control strings). The persona is
  style-only: requested permissions are accepted only when every capability is
  an active owner grant for that Agent, otherwise 403 `Denied`; the permission
  set is never widened. Unknown request fields are rejected 400 `InvalidRequest`.
  Success replaces the active persona style for that Agent and returns
  `PersonaDto`.
- `GET /api/agents/{agentId}/profile/facts` returns `{ "facts":
  ProfileFactDto[] }` using the bounded owner/Agent-scoped store list (ordered by
  key, at most 64). `GET .../facts/{key}` returns `{ "fact": ProfileFactDto |
  null }`; `PUT .../facts/{key}` accepts `{ "value": "1-2000 chars", "source":
  "1-128 chars" }`, upserts with a version increment and returns `ProfileFactDto`
  (`key`, `value`, `source`, `updatedAt`, `version`).
- `GET /api/agents/{agentId}/cognition` returns `{ "version", "focus"?,
  "pendingReflections", "updatedAt", "committed"?: { "proposalId", "action",
  "scope", "expectedOutcome", "version", "committedAt" } }` from the durable
  cognitive blackboard and latest committed action; `pendingReflections` reads
  the durable `cognitive_motivation` pending state when a model cycle has
  persisted one. It is read-only and exposes no private reasoning. Host loop
  opt-in configuration remains read-only through `GET /api/management/stats`
  (`loops.dreaming|cognitive|radar|worldWatch`); per-Agent opt-ins use the
  owner-auth autonomy routes in section 2.14.

### 2.9 Management, audit, readiness and operational stats (SW-0057)

`GET /api/readiness` is public and returns `{ "status": "ready" | "degraded" |
"unavailable", "checks": { "database", "migrations", "providerRouteConfigured",
"providerRouteValid", "providerSecretAvailable", "providerReady", "outbox",
"loops": { "dreamingEnabled", "cognitiveEnabled", "radarEnabled",
"worldWatchEnabled" } } }`. It returns 200 only for `ready`; `degraded` (core DB
and migrations ok, but provider route/secret/readiness or outbox unavailable) and
`unavailable` (database or migration catalog check failed) return 503 with the
same body. It never exposes endpoint, secret key name, secret value, prices or
database connection details, and makes no paid provider call.

Management routes accept only the host-resolved owner. Unknown request fields
such as `ownerUserId`, `endpoint`, `price` or credentials are rejected with 400.
`ManagementAgentDto` contains `agentId`, `name`, `status`, `version`,
`policyVersion`, `provider`, `model`, `createdAt`, `updatedAt`, `grants`
(`grantId`, `capability`, `operation`, `purpose`, `scope`, `approvalMode`,
`expiresAt`, `revoked`), `budgets` (allocation `category`/`limitUnits`), optional
ledger `budget` and mutation `wasIdempotent`; it never contains `secretKeyName`,
endpoint or credential values.

`POST /api/management/agents` accepts `{ "agentId"?: "guid", "commandId":
"bounded-id", "name"?: "Lvy Ma", "budgetLimitUnits": 10000, "provider"?: "...",
"model"?: "...", "secretKeyName"?: "..." }`. `commandId` and
`budgetLimitUnits` are required; when `agentId` is omitted a deterministic id is
derived from owner + `commandId` so replay is idempotent. The optional model
triple must be omitted (host trusted route defaults) or exactly match the host
route; a mismatch returns 400 `ModelRouteMismatch`, and a missing host route
returns 409 `ProviderNotReady`. Creation adds one explicit basic
`model.completion` grant on the host route without widening grants; all autonomy
loops remain default off; the Agent is resumed to `Available` (version 2).
Replays return the same snapshot with `wasIdempotent: true`; same command id
with a different payload returns 409 `IdempotencyConflict`.

`PUT /api/management/agents/{agentId}/model` accepts `commandId`,
`expectedVersion` and the optional route-matched model triple; when the triple
is omitted the model resolves to the host trusted route without exposing
`secretKeyName` to the browser.
`POST .../pause|resume|revoke` accepts `{ "commandId", "expectedVersion" }`.
Version mismatch returns 409 `VersionConflict`; paused/revoked/configure
transitions reuse the ControlPlane rules (`AgentRevoked` is terminal); unknown
Agent returns 404 `AgentNotFound`. Replayed identical commands are idempotent.

`GET /api/management/audit` returns `{ "events": [...], "nextCursor"?: "..." }`
ordered newest first; query `category` is `management`, `tool`, `radar` or
`auth`; `limit` is 1-200 (default 50); `cursor` is the opaque `nextCursor`.
Events contain only `auditId`, optional `agentId`, `occurredAt`, `category`,
`action`, optional `targetKind`/`targetId`/`resourcePrefix`/`toolClass`,
`outcome` and optional `errorCode`. Audit never stores credentials, tokens,
cookies, provider secrets/endpoints/key names, prompts, reasoning, tool arguments
or tool results. Management mutations pre-write an audit row; if audit storage is
unavailable the mutation fails closed with 503 `AuditUnavailable` before the
control-plane write (a final outcome-update failure also returns typed
`AuditUnavailable` while leaving the pending row). Auth/tool/radar audit is
best-effort and never breaks the primary safe path.

`GET /api/management/stats` returns `{ "outbox": { "pending", "processed",
"receipts", "effects" }, "inbox": { "total", "queued", "deferred", "delivered",
"read", "suppressed" }, "cognition": { "agents", "events", "commits" },
"loops": { "dreaming"|"cognitive"|"radar"|"worldWatch": { "enabled",
"intervalSeconds"?: number } } }`, owner-scoped and secret-free.

Rate limits are in-process fixed 60-second windows per route class and client
address; defaults per minute are chat send 60
(`SEREINWHILE_RATE_LIMIT_CHAT_PER_MINUTE`), tool execution 30
(`SEREINWHILE_RATE_LIMIT_TOOL_PER_MINUTE`), management mutations 60
(`SEREINWHILE_RATE_LIMIT_MANAGEMENT_PER_MINUTE`) and Radar topic writes 60
(`SEREINWHILE_RATE_LIMIT_RADAR_PER_MINUTE`), each validated 1-100000. Existing
auth failure limiters also return numeric `Retry-After`. Limits are cleared on
Host restart and do not affect single-turn default tests.

### 2.10 Browser onboarding, auth and control center client (SW-0062)

The real Web client (`src/Sereinwhile.MobileWeb`) gates all chat/management
reads behind `GET /api/setup/status` and `GET /api/auth/me` (same-origin
cookies) so no chat data is requested or rendered before auth resolves. An
explicit `dev-no-auth` Host opens the chat workstation directly; a fresh owner
Host opens the setup wizard; a configured but unauthenticated owner gets the
login screen; an authenticated owner with missing/unready provider or no Agents
gets read-only provider-pending/empty-workspace guidance with a control-center
path.

The wizard exchanges `POST /api/setup/complete` (one-time setup code plus
owner credential with confirm validation; the code/credential remain only in
component state and are cleared after success, never in web storage/logs),
shows secret-free provider diagnostics (`configured`, `routeValid`,
`secretAvailable`, `ready`, provider/model names) with exact host env guidance
and no paid test call, and offers `POST /api/setup/agent` with default Lvy Ma,
editable name and 100000 user-interaction budget, explicit `model.completion`
grant, all autonomy off, or skip. Existing workspaces skip Agent creation with
clear preservation copy; provider-pending setup finishes into read-only
guidance. Login uses `POST /api/auth/login` with show/hide credential, typed
`InvalidCredentials`/`TooManyRequests` (Retry-After) feedback, `POST
/api/auth/logout` from desktop sidebar and mobile account, and returns to login
with a session-expired notice on protected-route 401.

The control center lists `GET /api/management/agents` with status/version/
provider/model/budget ledger/allocations/grants, creates Agents with only
`commandId`, `name` and `budgetLimitUnits` (the omitted model triple defaults to
the host trusted route; explicit mismatches still fail `ModelRouteMismatch`),
resets the model route via `PUT .../model` with only `commandId` and
`expectedVersion`, and pauses/resumes/revokes with version guards and generated
command ids (idempotent network retry; revoke requires explicit confirmation
with consequences). It shows recent `GET /api/management/audit` events and
`GET /api/management/stats`; provider-pending disables create/model configure
while pause/resume/revoke remain available; management responses never expose
`secretKeyName`, endpoint or credential values. Explicit dev no-auth keeps
chat only and management returns 403 `ManagementRequiresOwnerAuth`.

### 2.11 Memory, profile and cognition owner views (SW-0063)

The authenticated owner workspace desktop sidebar and independent mobile bottom
navigation now include Memory, Profile and Cognition alongside Chat, Control
center and Account. Each view has an Agent scope selector backed by the owner
roster and keeps mutations owner-scoped through the existing Host routes; no
owner, provider, credential or endpoint fields are sent from the browser.

- Memory view recalls active facts with query/subject/predicate/limit controls
  (bounded results showing value, identity, status, source kind/reference/source
  id, confidence, observed time, validity, excluded-until and derived-from), and
  remembers facts with subject/predicate/value/source kind/reference/confidence/
  validity. Overlapping 409 conflicts render a typed warning with the existing
  fact. Exclude (future `until`), supersede and delete require explicit
  confirmation with consequence copy and refresh recall after mutation. Loading,
  empty, typed error, offline and long-content states are handled; fact writes
  never include credentials.
- Profile view loads/edits style-only persona name, tone and instructions while
  preserving `personaId` and existing requested permissions that are covered by
  active Agent grants; unsupported requested permissions are shown and omitted
  on save. Requested permissions are read-only and clearly explained as unable
  to exceed active Agent grants. Profile facts are listed via the new bounded
  `GET .../profile/facts` endpoint and set/updated via `PUT .../profile/facts/{key}`.
  Plugin UI is not included.
- Cognition view reads `GET .../cognition` (version, focus, pending reflections,
  updated time and committed action/scope/outcome/time) and read-only loop
  on/off/interval state from `GET /api/management/stats`. It clearly states that
  background/model-driven autonomy is off by default and Host-controlled; no
  toggle or autonomy mutation endpoint is added (per-Agent opt-in controls are
  SW-0070). Empty committed status, loading, typed error, offline and loop
  unavailable states are explicit.

### 2.12 Tasks, tools and Inbox owner views (SW-0064)

The authenticated owner workspace desktop sidebar and independent mobile bottom
navigation now include Tasks, Tools and Inbox. Mobile navigation keeps its six
primary bottom targets and exposes Tasks/Tools/Inbox through an official
Dropdown Menu overflow menu in the owner header. Views share the existing Agent
scope selector and send no owner, provider, credential or endpoint fields.

- `GET .../tasks` returns `{ "tasks": TaskDetailDto[] }` bounded to 50 newest
  updated tasks for the route Agent and configured owner. `TaskDetailDto`
  extends the snapshot fields with `title`, ordered `steps`, `deadline`,
  `maxCheckpoints`, `approvals` (full exact-scope cards), `version` and server
  `expired`. `GET .../tasks/{taskId}` returns `{ "task": TaskDetailDto | null,
  "approval": ... }`; unknown/cross-Agent ids return 404. Existing mutation
  endpoints keep `TaskResponseDto` (`task` snapshot + optional `approval`).
- Tasks UI validates plan/checkpoint/approval forms client-side within the
  documented server bounds, requires explicit confirmation for Cancel and
  Approve/Reject/Revoke decisions (with exact-scope/consequence copy), shows
  typed stale-state/version conflict and expired states, and never executes a
  tool automatically.
- Tools UI lists configured MCP tools (`GET /api/tools`) and reviewed skills/
  bodies (`GET /api/skills/{name}`) read-only, lists/issues/revokes grants with
  catalog-only tool selection and bounded prefix/class/expiry validation, and
  shows explicit empty/disabled states when no tools/skills exist. Tool
  execution in task detail requires a running/non-expired task, active matching
  grant and (External) approved exact-scope card preflight, then an explicit
  confirm; results show returned content or `isError` and typed errors without
  console logging results/secrets.
- Inbox UI lists durable items with all message fields and receipts, and marks
  Delivered items read without stealing focus; loading/empty/error/offline states
  are explicit.

### 2.13 Radar, World model and Evolution/Lab owner views (SW-0065)

The authenticated owner workspace desktop sidebar now includes Radar, World model
and Evolution, and the mobile overflow menu adds Radar, World model and Evolution
alongside Tasks/Tools/Inbox while keeping six bottom-nav touch targets. All three
views use the shared Agent scope selector, owner-authenticated routes and no
owner/provider/credential/endpoint body fields. No schema migration is added.

- **Radar:** uses the existing owner/Agent-scoped
  `GET/POST .../radar/topics`, `POST .../radar/topics/{topicId}/opted-in` and
  `GET .../radar/discoveries?topicId=...` routes. Topic create validates question
  (1–2000), 1–16 source classes (each ≤128), `maxSources` 1–32,
  `maxDiscoveries` 1–200, future deadline, confidence 0–1 and optional future
  expiry, sends only documented fields and defaults opt-in to off. Enable/pause
  sends `{ "optedIn": boolean }` with clear consequences; expired topics show
  Expired and cannot be newly opted in. Discoveries list URL/title/hash/
  confidence/source class/published/observed and render HTTPS links as
  `target="_blank" rel="noopener noreferrer nofollow"` without automatic fetch;
  loading/empty/error/offline/expired states are explicit.
- **World:** new bounded owner/Agent-scoped
  `GET /api/agents/{agentId}/world/projects` returns `{ "projects": string[] }`
  (up to 100 distinct project ids from existing claims, ordered by project id)
  without a migration. Existing claim remember/recall/get/supersede/delete
  routes are unchanged. UI supports project selection/list plus bounded project
  id input, recall filters (subject/predicate/at), claim list with status/value/
  validity/provenance/source hash/derived-from/version, remember form validating
  project id (1–128 no control chars), subject ≤512, predicate ≤128, value
  ≤4096, source kind ≤128, reference ≤512, source hash 32–128 hex, validity
  ordering, optional claimId UUID and up to 32 unique derived-from UUIDs. 409
  claim responses are presented as conflict (different overlapping value) or
  duplicate (same overlapping value); Get/Supersede/Delete confirmations show
  consequences (supersede ends validity now; delete propagates to derived claims).
- **Evolution/Lab:** new bounded owner/Agent-scoped
  `GET /api/agents/{agentId}/evolution/proposals` and
  `GET /api/agents/{agentId}/evolution/experiments` return
  `{ "proposals": EvolutionProposalDto[] }` and
  `{ "experiments": LabExperimentDto[] }`, `limit` 1–100 (default 50), newest
  `updated_at` first; invalid limits return 400. Existing proposal create/get/
  review/revoke and experiment start/get/complete/abort routes are unchanged. UI
  creates Skill/Prompt/Rule/Plugin drafts with title ≤256, rationale ≤4096 and
  exact 64-hex source hash (optional browser SHA-256 helper over source text),
  shows list/detail, approve/reject/revoke confirmations recording the owner as
  reviewer, starts experiments for Approved proposals with hypothesis ≤1024,
  lists/gets experiments, completes with metrics ≤4096 or aborts with
  confirmation, and always states that nothing is auto-applied or installed;
  typed state conflicts are displayed with refresh recovery.

### 2.14 Per-Agent autonomy settings and model cognitive cycle (SW-0070)

`GET /api/agents/{agentId}/autonomy` and `PUT
/api/agents/{agentId}/autonomy` are owner-authenticated (same session/token
middleware; dev no-auth fails closed 403 `ManagementRequiresOwnerAuth` like
management routes; PUT uses the management mutation rate limit). Unknown or
cross-owner Agents return 404 `AgentNotFound`.

`AutonomyStateDto` is:

```json
{
  "agentId": "uuid",
  "status": "Available",
  "version": 0,
  "settings": {
    "dreaming": false,
    "cognitive": false,
    "modelCognition": false,
    "radar": false,
    "worldWatch": false,
    "toolCalling": false,
    "memoryExtraction": false
  },
  "updatedAt": null,
  "modelCognitionPrerequisites": {
    "providerRouteReady": true,
    "modelGrantActive": true,
    "budgetAllocated": true,
    "ready": true
  }
}
```

An absent row means version `0` and all seven flags `false` with no `updatedAt`.
`PUT` accepts the strict DTO `{ "expectedVersion": 0, "settings": { "dreaming":
boolean, "cognitive": boolean, "modelCognition": boolean, "radar": boolean,
"worldWatch": boolean, "toolCalling": boolean, "memoryExtraction": boolean } }`
(original five required; the two SW-0075 flags are optional and default to
`false` when omitted for backward compatibility; unknown fields rejected 400).
Stale versions return 409 `VersionConflict`; each mutation starts/updates a
required `host_audit_event` row with category `management`, action
`autonomy.update`, target Agent id and outcome `Succeeded` or `Failed` with the
typed error code; audit storage failure fails closed 503 `AuditUnavailable`.
Paused and revoked Agents may store settings, but loops never run unless the
Agent is `Available`.

Enabling `modelCognition: true`, `toolCalling: true` or `memoryExtraction: true`
requires: (1) the Host provider route/credential ready and matching this Agent's
configured model (`ProviderNotReady`), (2) an active non-revoked, non-expired
matching pre-approved `model.completion` grant with the Host
operation/purpose/scope/policy version (`ModelGrantMissing`), and (3) a positive
hard `UserInteraction` budget allocation (`BudgetAllocationMissing`). Enabling
`toolCalling: true` also requires `modelCognition: true` in the same settings
(`ModelCognitionRequired`) because tool calling uses the same model-cognition
permission boundary. These prerequisite failures return 409 with the typed code
and do not mutate settings. `settings.modelCognition` executes
through the existing `ModelExecutionService` hard-budget/grant/ledger boundary
with Host capability/operation/purpose/scope and `BudgetCategory.UserInteraction`,
a bounded strict-JSON proposal request (256 max output tokens, bounded deadline,
stable per-cycle idempotency key), motivation-gated single kernel commit with
Rest always eligible, durable `cognitive_motivation` drives/version/updatedAt and
pending reflection state, and safe audit `management/cognition.model_cycle`
(typed outcome/error only). Malformed/oversized/unsupported-action output fails
closed to Rest (no fake satisfaction); no tool execution or external action is
performed in this round. Host logs/audit never contain prompts, responses or
private reasoning, only typed errors/counts/provider usage.

All existing loops (`Dreaming`, deterministic `Cognitive`, `Radar`,
`WorldWatch`) now require BOTH the existing Host env opt-in (`*_INTERVAL_SECONDS`
/ watch config) AND the per-Agent flag `true` AND Agent status `Available`;
turning the switch off or pausing/revoking always wins. ModelCognition takes
precedence over deterministic Cognitive when both flags are true.

**Upgrade note:** existing Hosts that enable loop env vars no longer run those
loops automatically for existing Agents; after upgrade, owners must explicitly
enable the relevant per-Agent switch through this API/Cognition UI (rows default
to all false). No ControlPlane budget schema change is added; migrations `14:
autonomy-settings`, `15:cognitive-motivation` and `16:tool-memory-autonomy` are
additive ordered SQL migrations.

### 2.15 Tool-calling runs and reviewed memory extraction (SW-0075)

- **Feature gates:** `SEREINWHILE_TOOL_CALLING=1` (Host opt-in, default false)
  is required for every tool-call run; `SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS`
  (1-3600, unset default) starts the memory extraction loop. Per-Agent
  `toolCalling`/`memoryExtraction` flags, model prerequisites and Agent
  `Available` are independently required; paused/revoked or disabled always
  wins. Settings may be stored on paused/revoked Agents but revoked Agents have
  revoked grants and therefore fail model prerequisites on enable.
- **Tool-call runs:** `POST /api/agents/{agentId}/tasks/{taskId}/tool-runs`
  takes `{ "commandId": "bounded identifier" }`, uses owner auth + management
  rate limit + required audit, and is idempotent per owner/Agent/commandId
  (same task replays the stored run; different task -> 409
  `IdempotencyConflict`; in-progress -> 409 `RunInProgress`). Preconditions
  fail closed with typed errors: `HostToolCallingDisabled` (409),
  `ToolCallingNotEnabled` (409), `ModelCognitionRequired` (409),
  `AgentUnavailable` (403), `ProviderNotReady`/`ModelGrantMissing`/
  `BudgetAllocationMissing` (409), `TaskNotFound` (404), `TaskNotRunning` (409)
  and `BudgetDenied`/`PolicyDenied` (from `ModelExecutionService`). Each run
  makes at most 2 bounded model calls (384 max output tokens, deadline clamped
  1-20s, stable per-run/model-step idempotency keys, strict JSON proposal with
  max 8192 chars/output and exact fields), through
  `BudgetCategory.UserInteraction` and the durable ledger. Only a proposed
  `ReadOnly` tool matching Host MCP allowlist, active grant (tool/resource/class/
  expiry/revocation), task ownership and running scope may execute automatically
  via the shared bounded MCP path; `Mutating` or `External` proposals (or any
  call needing approval) create/attach an explicit approval request and stop
  with state `AwaitingApproval` without executing. Subsequent execution must go
  through the existing `POST .../tasks/{taskId}/tools/execute` path after owner
  approval. Malformed/oversized output (`MalformedResponse`/`OutputTooLarge`
  502), `GrantDenied` (403), `ToolNotConfigured`/`InvalidArguments` (400) and
  other failures persist a `Failed` run and audit without tool execution.
  `ToolCallRunDto` has `runId`, `commandId`, `taskId`, `state`
  (`Running|Completed|AwaitingApproval|Failed`), `stopReason`
  (`Finished|MaxSteps|ApprovalRequired`), `errorCode`, `approvalId`, bounded
  typed `steps` metadata and `version`; no model output, reasoning, tool
  arguments or tool results are stored or logged. Audit actions are
  `tool/tool.model_run` (required) and `tool/tool.execute` (per proposed call).
- **Memory extraction:** when Host env and per-Agent `memoryExtraction` are on,
  the loop (interval 1-3600s) scans completed chat turns created after the
  settings update, uses one bounded model call per unprocessed turn
  (`BudgetCategory.UserInteraction`, 512 max output tokens, strict bounded JSON
  0-5 candidates, sensitive-material filter), and after re-checking Agent
  availability/flag stores only `Pending` candidates with chat/cycle/model
  provenance and a durable cycle outcome. Candidates are never auto-committed
  to memory or profile facts. Malformed output, paused/revoked/disabled,
  revoked model grant and budget denial fail closed without candidates (and
  without provider calls when denied before execution). Audit action
  `management/memory_extraction.cycle` stores only typed outcomes/errors.
  Candidate DTOs expose `candidateId`, `cycleId`, `subject`, `predicate`,
  `value`, `confidence`, `status`, `sourceConversationId`,
  `sourceUserMessageId`, `sourceAssistantMessageId`, `modelProvider`,
  `modelId`, `createdAt`, `reviewedAt`, `reviewedBy`, `committedMemoryId`.
  Review routes require owner auth/management guards (dev no-auth 403
  `ManagementRequiresOwnerAuth`) and required audit (`AuditUnavailable` 503);
  accept commits through existing `IMemoryStore.RememberAsync` with source kind
  `chat-extraction` and reference containing conversation/assistant message ids;
  conflicts return 409 and leave the candidate pending; reject marks
  `Rejected`; delete removes the candidate row permanently.
- **Tests:** `tests/contracts/SW-0075/runner.mjs` (disposable PostgreSQL,
  loopback synthetic provider, mock MCP stdio fixture and Playwright) covers all
  above, failure paths, restart persistence, secret/private-reasoning scans and
  22 tracked screenshots under `tests/contracts/SW-0075/screenshots/`.

### 2.16 Plugin lifecycle, Mind/Journal/Prompt Studio, Skill Studio and Lab (SW-0071)

- **Auth/audit:** every new route above requires owner management auth through
  the existing boundary (owner session/token, 401 unauthenticated, dev no-auth
  403 `ManagementRequiresOwnerAuth`), uses the management mutation rate limit on
  writes, and records required `host_audit_event` rows (`plugin.register/review/
  enable/disable/revoke`, `mind.update`, `mind.journal_create`, `prompt.create/
  review/activate/rollback`, `skill.create/review/activate/disable/revoke`,
  `lab.evaluate`) with 503 `AuditUnavailable` fail-closed on mutations. Reads
  never return provider endpoints, secret key names, credentials or plugin code.
- **Plugins (owner-scoped, metadata-only):** register accepts strict manifest
  fields `pluginId` (lowercase slug), `version` (semver-like), `name`,
  `description`, `publisher`, `protocolVersion` (`plugin-v1` only),
  `capabilities` (Tool/Sensor/EventProvider/Resource/Channel/UiExtension/
  BackgroundWorker), `permissions` (bounded lowercase metadata labels),
  optional `entrypoint` metadata (safe relative label only; path traversal,
  absolute/drive paths and executable/script extensions rejected) and `license`.
  Unknown fields, invalid bounds or unsafe paths return 400. Default state is
  `Quarantined`; review sets `Reviewed`/`Rejected`; enable requires a reviewed
  version (`409 NotReviewed` otherwise) and disables any previously enabled
  version of the same plugin id; disable is allowed from `Enabled`; revoke is
  terminal and a revoked version cannot be re-enabled (`409 Revoked`); a new
  version can be registered and reviewed. DTOs expose `runtimeExecution:
  "metadata-only"` and `codeLoaded: false`; no plugin code, path or executable is
  loaded or executed by the Host in this slice.
- **Mind/Journal (owner+Agent):** `GET/PUT .../mind` stores bounded working-state
  values (<=32 entries, keys <=128, values <=4096, optimistic `expectedVersion`
  with 409 `VersionConflict`). Journal accepts bounded entries (`Note`/
  `Reflection`/`Observation`/`Decision`, source 1-64 safe chars, content 1-8000,
  <=16 tags, <=8 evidence refs, `Private`/`Shared`) and lists newest-first with
  kind/source/evidence/visibility/from/to filters, limit 1-100 and opaque
  keyset cursor. `MindContracts`/`MindRuntime` retain compatibility with the
  SW-0022 in-memory API while adding these journal metadata fields.
- **Prompt Studio (owner+Agent):** bounded English runtime prompt versions
  (name slug <=64, content 1-4000 chars, <=200 lines) reject disallowed control
  characters, credential-like patterns, permission/host-rule override claims and
  unsafe script/path directives (`400 UnsafeContent`/`InvalidRequest`). Drafts
  must be reviewed before explicit activation (`409 NotReviewed`); activating a
  version supersedes the prior active version, and rollback creates a new active
  version from a non-draft target without rewriting history. Diff returns
  bounded line-level add/remove/same lines. Active prompts are appended to the
  Agent's chat system prompt by `HostChatSystemPromptSource` as a clearly framed
  lower-priority supplemental block (bounded total, at most 4 active prompts);
  the reviewed Constitution, Host policy, permissions, budgets and safety rules
  remain authoritative and are never replaced. With no active prompt, chat
  system prompts are unchanged. Reads are timeout-bounded and degrade to
  defaults on store outage.
- **Skill Studio and deterministic Lab (owner+Agent):** skills are text-only
  records (slug name, description <=500, content 1-8000, declared capabilities
  metadata only, license/source bounds); they never grant capabilities or run
  scripts. Lifecycle `Quarantined -> Reviewed/Rejected`, `Reviewed/Disabled ->
  Active`, `Active -> Disabled`, terminal `Revoked`; content validation rejects
  unsafe paths/scripts, credential patterns, permission overrides and control
  characters; new versions are allowed. Lab evaluation accepts `Prompt`/`Skill`
  version reference, `Proposal` id (existing evolution proposal; Draft/Approved
  allowed, Rejected/Revoked denied) or `Inline` bounded content (<=8000) with
  optional fixture <=4000. It runs six deterministic checks (`format`, `length`,
  `control-characters`, `secret-patterns`, `permission-claims`,
  `unsafe-execution`), computes content/input/deterministic result SHA-256 hashes,
  stores only hashes/checks/outcome (never raw inline content), persists the run
  and never activates/approves/modifies any target. Disabled/revoked/rejected
  skill evaluations return typed 409 (`SkillDisabled`/`SkillRevoked`/
  `SkillRejected`); rejected/revoked proposals (`ProposalRejected`/
  `ProposalRevoked`); invalid requests 400; missing targets 404.
- **Tests:** `tests/contracts/SW-0071/runner.mjs` (disposable PostgreSQL,
  loopback synthetic provider and Playwright) covers migration 17, lifecycle and
  denial paths, required audit fail-closed, prompt activation observable in a
  synthetic chat request and rollback, restart persistence, deterministic Lab
  repeatability/no-auto-apply and desktop/mobile UI matrix with 36 tracked
  screenshots under `tests/contracts/SW-0071/screenshots/`.

### 2.17 Communication policy/local channel, richer Radar and workspace operations (SW-0072)

All new routes require owner management auth (401 unauthenticated, dev no-auth
403 `ManagementRequiresOwnerAuth`), reject unknown request fields, use the
management/Radar write rate limits on mutations, and record required
`host_audit_event` rows for mutations/operations (`communication.*`,
`workspace.*`, `radar.topic.update`; audit category list now includes
`communication` and `workspace`; unavailable audit fails closed 503
`AuditUnavailable`). No route accepts owner/provider/credential fields.

- **Communication policy:** `GET/PUT /api/agents/{agentId}/communication/policy`
  returns/updates `{version, proactiveEnabled, timeZone, quietStart?, quietEnd?,
  dailyLimit, minimumIntervalMinutes, minimumValue, allowedChannels,
  mutedTopics, supportedChannels, updatedAt?}`. Absent row = default off
  (`version 0`, UTC, no quiet hours, daily 3, interval 60m, value 0.55,
  allowedChannels `["local-inbox"]`). PUT takes
  `{expectedVersion, ...policy}` with optimistic 409 `VersionConflict`; validates
  real timezone id, paired `HH:mm` quiet hours (start != end), daily 0-100,
  interval 0-10080, value 0-1, channels from supported `local-inbox` only and
  <=64 bounded muted topics. Audit `management/communication.policy.update`.
- **Evaluate/local delivery:** `POST /api/agents/{agentId}/communication/evaluate`
  takes `{messageId?, kind, title, body, evidenceRefs, topic?, dedupeKey,
  createdAt?, expiresAt?, score{relevance, novelty, importance, actionability,
  timeliness, confidence, interruption, redundancy}, channel?}` and returns
  `{evaluationId, messageId, dedupeKey, decision, value, reason, deferUntil?,
  policyVersion, evaluatedAt, notification?}`. Deterministic evaluation uses
  the documented value formula/deterministic `InboxService` rules with durable
  delivered-receipt history: expired/muted/duplicate suppress; proactive disabled
  -> Inbox (no delivery); quiet hours (cross-midnight/timezone) / daily limit /
  minimum interval defer with `deferUntil`; low value -> Inbox; paused/revoked
  Agent and unauthorized channel suppress; eligible `Send` only to explicit
  `local-inbox` records one durable `local_notification` + `Delivered` receipt
  in one transaction (no OS popup/focus/network). Duplicate message/dedupe keys
  suppress without another delivery. Audit `communication.evaluate`. No
  background communication loop is registered; policy is default-off and
  evaluation is owner-triggered.
- **Local notifications/receipts/read:**
  `GET /api/agents/{agentId}/communication/notifications?limit=1..100`,
  `POST .../notifications/{notificationId}/read` (audited
  `communication.notification.read`), `GET .../communication/evaluations?limit=1..100`
  and `GET .../communication/receipts?limit=1..100`. Notification DTOs include
  kind/title/body/evidence/topic/channel/status/createdAt/readAt and embedded
  receipt (channel, policyVersion, status, at, attempts, reason).
- **Radar reviewed sources/controls:** `GET /api/agents/{agentId}/radar/sources`
  lists host-configured reviewed feeds `{sources:[{sourceId, sourceClass, host}]}`
  (no URLs/credentials). `POST /api/agents/{agentId}/radar/topics` accepts
  optional `allowedSourceIds` (<=32 safe ids) and `searchTerms` (<=16 terms
  <=64 chars; match title/summary instead of question tokens); response
  `RadarTopicDto` adds `allowedSourceIds`, `searchTerms`, `version`.
  `PUT /api/agents/{agentId}/radar/topics/{topicId}` requires
  `expectedVersion` and updates question/source classes/source ids/search
  terms/budgets/deadline/confidence/opt-in/expiry with 409 `VersionConflict` and
  audit `radar.topic.update`. `POST .../opted-in` accepts optional
  `expectedVersion` (omitted legacy body still bumps version). Source id/class
  and host-suffix allowlists plus Host Radar loop env, per-Agent `radar`
  autonomy, Available Agent and opt-in remain enforced; no browser fetch.
  `SEREINWHILE_RADAR_ALLOW_LOOPBACK=1` explicitly allows HTTP feeds on loopback
  hosts for tests; HTTPS stays required by default.
- **Workspace roots/grants:** `GET/POST /api/workspace/roots`,
  `GET/PUT /api/workspace/roots/{workspaceId}`,
  `POST /api/workspace/roots/{workspaceId}/revoke`,
  `GET/POST /api/agents/{agentId}/workspace/grants`,
  `POST /api/agents/{agentId}/workspace/grants/{grantId}/revoke` and
  `GET /api/workspace/commands`. Roots hold an absolute existing non-reparse
  directory (filesystem root rejected), bounded relative prefixes, operations
  `Read|Write|Execute`, `state` `Active|Locked|Offline`, optimistic `version`
  and `revokedAt`. Grants narrow registered root prefixes/operations with
  optional future expiry <=365 days, optimistic revoke and `revokedAt`.
  Mutations require audit (`management/workspace.root.*`,
  `management/workspace.grant.*`).
- **Workspace operations:** `POST /api/agents/{agentId}/workspace/operations`
  takes `{grantId, operation: "Read"|"List"|"Stat"|"Write"|"Execute",
  relativePath, ...}`. Read/List/Stat require grant Read; Write requires Write
  with UTF-8 text <=64 KiB and `expectedSha256` matching the existing file to
  overwrite (`Created` vs replaced; atomic same-directory temp rename);
  Execute requires Execute, a host-configured named command from strict
  `SEREINWHILE_WORKSPACE_COMMANDS_FILE` (`executable`, `fixedArguments`,
  exact `allowedArguments`, `maxExecutionSeconds`, `maxOutputBytes`), no shell,
  cleared minimal env, cwd inside granted root, timeout/output caps, or fails
  closed `409 WorkspaceExecutionUnavailable` when no catalog is configured.
  `WorkspaceRuntime` enforces owner/Agent/workspace/prefix/operation/expiry/
  revocation/root state/lexical normalization (absolute/traversal/NUL/control
  rejected); real path rechecks reject symlink/junction/reparse in any segment
  before open/rename; secret-like names/keys/certificates are denied/omitted.
  Typed errors: `DeniedNoGrant|DeniedScope|DeniedExpired|DeniedRevoked|
  DeniedOperation|DeniedEscape|DeniedState|DeniedInvalid`, `DeniedSecretFile`,
  `WorkspaceNotFound|WorkspaceNotDirectory|WorkspaceNotFile|
  WorkspaceFileTooLarge|WorkspaceBinaryUnsupported|WorkspaceHashRequired|
  WorkspaceHashMismatch|WorkspaceAlreadyExists|WorkspaceUnavailable|
  WorkspaceExecutionUnavailable|WorkspaceCommandNotAllowed|
  WorkspaceInvalidArguments`, 409 `VersionConflict`/`Conflict`, 503
  `StoreFailure`/`AuditUnavailable`. Every operation begins a required
  `workspace` audit row (`workspace.file.read|list|stat|write`,
  `workspace.command.execute`; relative path only, no absolute root/content/
  output). Tests: `tests/contracts/SW-0072/runner.mjs`.

### Chat capabilities and message images

`GET /api/chat/capabilities` is owner-authenticated (session/token, or open only
in explicit dev no-auth) and exposes only bounded client configuration:

```json
{
  "imageInputEnabled": true,
  "maxImagesPerMessage": 4,
  "maxImageBytes": 1500000,
  "allowedImageMediaTypes": ["image/png", "image/jpeg", "image/webp", "image/gif"],
  "defaultReasoningEffort": "medium",
  "effortOptions": ["low", "medium", "high"]
}
```

`defaultReasoningEffort` is always present (`null` when no Host default is
configured). `effortOptions` reflects the validated Host `AI_EFFORT` /
`SEREINWHILE_EFFORT_OPTIONS` list (empty when not configured; a configured
default is included). `imageInputEnabled` reflects the Host image-input flag.
No endpoint, price, key name, credential or owner identity is exposed.

Every `MessageDto` includes `images`: an ordered array of bounded metadata
`{ "imageId": "uuid", "mediaType": "image/png", "byteLength": 8 }`. Conversation
GET responses never include image bytes or base64 data. The owner/Agent/
conversation/message-scoped image endpoint returns the exact stored decoded
bytes with the stored media type plus `X-Content-Type-Options: nosniff` and
`Cache-Control: no-store`; cross-owner, cross-Agent or mismatched ids return
404 `ImageNotFound` without revealing existence. Images are available only while
the owner-scoped message exists (message/conversation deletion cascades).

## 3. Sending a message

`POST /api/conversations/{conversationId}/messages` with
`Content-Type: application/json`:

```json
{
  "messageId": "uuid",
  "text": "Hello",
  "idempotencyKey": "client-generated-key",
  "images": [{ "mediaType": "image/png", "base64Data": "iVBORw0KGgo=" }],
  "reasoningEffort": "high"
}
```

- `images` is optional. When present, at most 4 PNG/JPEG/WebP/GIF inputs are
  accepted, each strict base64 within `ModelImage.MaximumBase64Length` (decoded
  bytes capped at 1,500,000). The Host validates media type, base64 and decode
  bounds before SSE start and returns 400 `InvalidRequest` when image input is
  disabled or any image is invalid. Validated decoded bytes are persisted with
  the user message and turn; only current-turn images are sent to the provider.
- `reasoningEffort` is optional. Omitted uses the Host-configured default (if
  any). Provided values are normalized to lowercase and must be one of
  `none`, `minimal`, `low`, `medium`, `high`, `max` and be listed in the Host
  effort options; unsupported/disabled values return 400 `InvalidRequest` before
  SSE start. The selected effort is passed to the provider request and is not
  persisted or logged; private reasoning is never exposed.

- `messageId` is required and non-empty; it is the persisted user message id.
- `text` is required, non-blank and at most 100,000 characters.
- `idempotencyKey` is required; it must be a bounded identifier: at most 128
  characters, no leading/trailing whitespace, no whitespace/control characters;
  allowed characters are letters/digits and `. _ - : / @`.
- The Host resolves the Agent from the persisted conversation; the browser never
  sends an Agent id here. A cross-Agent conversation is not found.
- The full transcript may not exceed 256 messages; the check includes the new
  user message.
- Before the provider call, the Host may prepend a bounded system message built
  from owner/Agent memory recall (local lexical retrieval). It is not persisted,
  grants no permission and is explicitly framed as data rather than instructions.
  A memory outage continues without context.

### Response and event stream

A successful preflight returns HTTP 200 with
`Content-Type: text/event-stream`. Each frame is:

```text
data: {"type":"..."}\n\n
```

There is no `event:` field, no SSE id and no retry hint. The `type` property
inside the JSON is the discriminator. Frames are newline-delimited; the client
should parse `data:` lines and JSON-decode the joined payload.

Event sequence:

1. `accepted` — the user message (including bounded `images` metadata) and
   Pending turn are durable.
   `{ "type": "accepted", "userMessage": MessageDto }`
2. `started` — the budget reservation/permit exists.
   `{ "type": "started", "reservationId": "...", "grantId": "...", "reservedUnits": 10 }`
3. Zero or more `delta` events with assistant text chunks.
   `{ "type": "delta", "text": "..." }`
4. Zero or more `source` events with validated typed sources.
   `{ "type": "source", "source": { "title": "...", "url": "...", "snippet": null } }`
5. Exactly one terminal event:
   - `completed`:
     ```json
     {
       "type": "completed",
       "message": { "messageId": "uuid", "role": "assistant", "content": "...", "createdAt": "...", "sources": [], "images": [] },
       "usage": { "inputTokens": 10, "outputTokens": 20, "totalTokens": 30 },
       "actualUnits": 28,
       "releasedUnits": 0
     }
     ```
   - `failed`:
     ```json
     {
       "type": "failed",
       "failure": {
         "code": "ProviderFailure",
         "message": "...",
         "userMessagePersisted": true,
         "reservationId": "..." ,
         "reservationRetained": true,
         "agentError": null,
         "policyError": null,
         "providerError": "MalformedResponse"
       }
     }
     ```

`accepted` can be absent when the preflight fails or a completed idempotent turn
is replayed; a replay returns `completed` without provider work. A `failed`
event can be the only event. The client must always stop on the first terminal
event and must not assume `started` or deltas exist.

Completion-draft staging is internal. If finalization fails after provider
settlement, the stream still ends with `failed` (with `reservationRetained` false)
and no partial assistant message; the Pending turn may be completed by Host
startup recovery from its durable draft, after which reloading the conversation
shows the stored assistant message.

### Cancellation and disconnect

- Closing the request aborts the server iterator. The user turn remains; the
  turn is finalized as `Cancelled` without assistant output. A reservation that
  already started is reported retained.
- The server disables response buffering and sets `Cache-Control: no-cache,
  no-store` and `X-Accel-Buffering: no`.
- The stream is not resumable. After a disconnect, reload the conversation and
  use idempotency to decide whether to retry.

## 4. Idempotency and concurrency

- At most one `Pending` turn may exist per owner/conversation. The database has a
  partial unique index and `BeginTurnAsync` takes a per-conversation advisory
  lock before the idempotency lookup.
- Same key, same text and same ordered image payloads (media type, byte length
  and content hash), completed turn: replay the stored user/assistant messages
  and usage; no provider call.
- Same key, different text or different images: `IdempotencyConflict` (HTTP 409)
  and no provider call.
- Same key, Pending turn: `TurnInProgress` (409), `userMessagePersisted=true`,
  with the held reservation id/retention where known.
- Same key, terminal non-completed turn: `TurnInProgress` (409); use a new key.
- Different key while a turn is Pending: `TurnInProgress` (409). Wait or use a
  different conversation; do not generate a new key for the same send.
- A client reconnect must not silently start a second provider call.

## 5. Errors

Non-stream endpoints return `{ "error": "Code", "message": "..." }` with the
mapped status. The message stream uses HTTP 200 once the stream starts; terminal
failures are `failed` events.

| Code | HTTP | Meaning |
| --- | --- | --- |
| `InvalidRequest` | 400 | Malformed/blank/oversized input, unknown request field, unsupported/disabled reasoning effort, disabled image input or invalid image. |
| `ContextTooLong` | 400 | Transcript over 256 messages. |
| `Cancelled` | 400 | Request cancelled before the stream started. |
| `AgentNotFound` | 404 | Unknown or cross-owner Agent. |
| `NotFound` | 404 | Unknown or cross-owner resource (memory fact, profile resource). |
| `Denied` | 403 | Persona requested a permission the owner did not grant. |
| `ConversationNotFound` | 404 | Unknown or cross-owner conversation. |
| `ImageNotFound` | 404 | Unknown, cross-owner or mismatched persisted message image. |
| `AgentPaused` | 409 | Agent is paused; no provider work. |
| `AgentRevoked` | 409 | Agent is revoked; no provider work. |
| `VersionConflict` | 409 | Management command `expectedVersion` does not match. |
| `IdempotencyConflict` | 409 | Management command id reused with a different payload. |
| `ModelRouteMismatch` | 400 | Management model selection does not match the host trusted route. |
| `ProviderNotReady` | 409 | Host trusted provider route is missing/unready for management create/configure or ModelCognition enable. |
| `ModelGrantMissing` | 409 | ModelCognition enable has no active matching model grant. |
| `BudgetAllocationMissing` | 409 | ModelCognition/ToolCalling/MemoryExtraction enable has no positive hard UserInteraction budget allocation. |
| `ModelCognitionRequired` | 409 | Tool calling was requested without enabling model cognition for the Agent. |
| `HostToolCallingDisabled` | 409 | Tool-call run requested while Host `SEREINWHILE_TOOL_CALLING` opt-in is off. |
| `ToolCallingNotEnabled` | 409 | Tool-call run requested while the per-Agent `toolCalling` flag is off. |
| `AgentUnavailable` | 403 | Tool-call run requested for a paused/revoked (not Available) Agent. |
| `TaskNotFound` / `TaskNotRunning` | 404 / 409 | Tool-call run task is missing/cross-owner or not Running/expired. |
| `RunInProgress` | 409 | Same tool-run commandId is already running. |
| `GrantDenied` | 403 | No active tool grant covers the proposed tool call, or model grant was revoked. |
| `ToolNotConfigured` / `InvalidArguments` | 400 | Proposed tool is not Host-allowlisted or its arguments exceed the configured bound. |
| `MalformedResponse` / `OutputTooLarge` | 502 | Model tool proposal or memory extraction output failed strict bounded JSON validation. |
| `AlreadyReviewed` | 409 | Memory candidate was already accepted or rejected. |
| `Conflict` / `Duplicate` | 409 | Accepting a memory candidate conflicts with an existing memory fact or duplicate id. |
| `ManagementRequiresOwnerAuth` | 403 | Management, autonomy, tool-run or memory-candidate route requested without owner auth (including dev no-auth mode). |
| `TooManyRequests` | 429 | Route class rate limit exceeded; includes `Retry-After` seconds. |
| `AuditUnavailable` | 503 | Management mutation could not record/complete required audit storage. |
| `StoreFailure` | 503 | A required store (Agent/auth/audit/stats) is unavailable. |
| `ConversationRevoked` | 409 | Conversation belongs to a revoked Agent. |
| `IdempotencyConflict` | 409 | Same key, different text. |
| `TurnInProgress` | 409 | Another turn is pending, or this key is not completed. |
| `StoreFailure` | 503 | Chat store unavailable. |
| `ConfigurationUnavailable` | 500 | Host provider route/price/credential unavailable. |
| `PolicyDenied` | 500 | Capability policy denied the request. |
| `BudgetDenied` | 500 | Hard budget denied the request. |
| `ProviderFailure` | 500 | Provider call failed or emitted invalid usage. |
| `EmptyResponse` | 500 | Provider completed without assistant text. |
| `Interrupted` | 500 | Stream ended before a validated completion. |
| `DeadlineExceeded` | 500 | Provider deadline elapsed. |
| `Unexpected` | 500 | Unclassified failure. |

`userMessagePersisted` tells the client whether to keep or restore the draft
bubble. `reservationRetained` means budget may still be held; it is not a refund
or a guarantee of a later reply. `reservationId` is an opaque diagnostic id.

## 6. Request examples

List the roster:

```sh
curl --fail --silent http://127.0.0.1:5217/api/roster
```

Create a conversation (client-generated UUID):

```sh
curl --fail --silent -X POST \
  -H 'content-type: application/json' \
  -d '{"conversationId":"11111111-1111-4111-8111-111111111111","title":"Local"}' \
  http://127.0.0.1:5217/api/agents/<agent-id>/conversations
```

Read a conversation:

```sh
curl --fail --silent http://127.0.0.1:5217/api/conversations/<conversation-id>
```

Send a message and print frames:

```sh
curl --no-buffer -X POST \
  -H 'content-type: application/json' \
  -d '{"messageId":"22222222-2222-4222-8222-222222222222","text":"Hello","idempotencyKey":"local-1"}' \
  http://127.0.0.1:5217/api/conversations/<conversation-id>/messages
```

The Compose demo uses a clearly non-secret synthetic provider key and a
deterministic local provider. Do not put real credentials in a request.

## 7. Host-side operator CLI (no unauthenticated HTTP route)

SW-0057 adds the owner-authenticated management HTTP API described in section
2.9; there is still no unauthenticated HTTP admin route and secret creation
remains host env/Admin CLI only. The existing `Sereinwhile.Admin` CLI owns
operator commands: migration (`init` and other operational commands apply the
tracked ordered schema catalog) and:
- `reconcile [--apply] [--stale-minutes <1-10080>]` — owner-scoped Option A
  residual report (settled reservations without a completed chat turn,
  unfinalized turns, completion drafts including conflicts). Dry-run default;
  `--apply` only removes redundant drafts for matching Completed turns and marks
  stale Pending turns with Settled reservations and no draft as
  `Failed`/`Interrupted` (`reservation_retained=false`). Never mutates budget
  ledger rows; conflict drafts and settled ledger orphans remain report-only.
- `retention [--apply] [--days <1-3650>] [--batch-size <1-10000>]
  [--max-batches <1-1000>]` — bounded owner/tenant-scoped deletion of processed
  outbox rows (with their receipts/effects), old cognitive events, old Read
  inbox items and stale Radar discoveries/expired opted-out topics. Dry-run
  default; `--apply` does bounded transactional batches. Unprocessed outbox,
  budget ledger and Agent/chat/memory/profile/world/task/evolution domain rows
  are never deleted. Env defaults `SEREINWHILE_RETENTION_DAYS` and
  `SEREINWHILE_RETENTION_BATCH_SIZE` are validated (1-3650 / 1-10000). Back up
  the database before `--apply`. See [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) and
  [DEPLOYMENT.md](../platform/DEPLOYMENT.md).

## 8. Not implemented

- Multi-owner identity, OIDC/roles and per-route roles. Browser onboarding/login
  and the owner-authenticated control center are implemented in SW-0062;
  provider route/endpoint/key creation remains host env or Admin CLI only.
- Conversation rename/delete, message pagination, search, edit/regenerate
  branching, unrestricted autonomous tool execution, background jobs or
  scheduler/outbox operator UI. Persisted chat images (SW-0061) and
  reasoning-effort selection are implemented.
- Stream resume/replay from a cursor; the client reloads the conversation.
- Plugin runtime loading/execution/sandbox, plugin capability grants, external
  plugin process protocol and Skill runtime routing/execution. SW-0071 adds
  metadata-only plugin manifest lifecycle, Mind/Journal/Prompt Studio and
  deterministic Lab/Skill Studio only; plugin code is never loaded or executed
  and active prompts cannot override the Constitution/permissions/budgets.
  SW-0072 adds explicit local-only communication policy/notifications (no OS
  notification, external channel or autonomous generation loop), richer
  reviewed Radar source/search controls and authorization-backed workspace
  text/allowlisted-command operations; it does not add Device Runtime pairing,
  arbitrary shell, binary/delete/rename workspace operations or browser fetch.
  SW-0070/SW-0075 add per-Agent autonomy settings, opt-in loops, the
  bounded model-driven cognitive cycle, owner-triggered bounded tool-call runs
  with read-only/approval policy, and reviewed pending memory extraction
  candidates; there is no automatic external action or auto-committed memory and
  the browser never runs a loop or applies/installs an evolution proposal.
- A public/formal API versioning scheme or compatibility guarantee beyond the
  v0.1.0-rc.1 release candidate. Additive fields are preferred; clients must
  still tolerate the documented wire contract exactly.

See [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) for the persisted state and
[WEB_CLIENT.md](WEB_CLIENT.md) for the current React client and its gaps.
