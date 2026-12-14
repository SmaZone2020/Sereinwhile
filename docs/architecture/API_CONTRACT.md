# HTTP and Streaming Contract

Status: current on local `main` after SW-0055/SW-0056 (owner onboarding/auth/session contract plus tracked migrations and host-side retention/reconcile operator commands; internal only).

Owner: `Sereinwhile.Host` (`Program.cs`, `HostContracts.cs`, `HostAuthContracts.cs`)
and `Sereinwhile.Chat` (`ChatContracts.cs`, `ChatService.cs`). Source of truth is
the code; this document describes the wire contract the Web client actually uses.

## 1. Scope and trust boundary

- The Host is a single-owner service. The product default requires owner setup
  and an owner session/token: `/api/health`, `/api/setup/status`, `POST
  /api/auth/login` and `POST /api/setup/complete` stay public; every other API
  route requires the owner session cookie or the optional decision-B access
  token. Requests without credentials get 401, cross-origin mutations get 403,
  login failures are rate-limited (429), and an unauthenticated setup mutation
  fails closed.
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
  backlog. The browser setup/login/control-center UI is SW-0062 and is not part
  of this backend slice.

Base URL in the local Compose stack: `http://127.0.0.1:5217/`. The Host also
serves the built Web client from the same origin; API calls are relative.

## 2. Endpoints

All responses are JSON unless marked as an event stream. JSON property names are
camelCase; null optional fields are omitted.

| Method | Path | Request | Success response | Purpose |
| --- | --- | --- | --- | --- |
| GET | `/api/health` | none | `{ "status": "ok" }` | Public liveness only; does not check the database or provider. |
| GET | `/api/setup/status` | none | `SetupStatusDto` | Public read-only setup state, existing workspace flags and secret-free provider readiness/guidance. |
| POST | `/api/setup/complete` | `CompleteSetupRequest` | `AuthSessionDto` + session cookie | Public same-origin exchange of the one-time setup code for owner credential/session; closes after setup. |
| POST | `/api/setup/agent` | `CreateFirstAgentRequest` | `FirstAgentDto` | Owner-authenticated first-Agent creation; only when zero Agents exist and provider is ready; default Lvy Ma/budget/grant; all autonomy off. |
| POST | `/api/auth/login` | `LoginRequest` | `AuthSessionDto` + session cookie | Public same-origin owner login; failed attempts are rate-limited. |
| POST | `/api/auth/logout` | none | 204 + cleared cookie | Owner-authenticated logout; revokes the presented session cookie. |
| GET | `/api/auth/me` | none | `AuthSessionDto` | Owner-authenticated session summary (`access-token`, `session` or explicit `dev-no-auth`). |
| GET | `/api/host` | none | `HostDto` | Static host mode/boundary description (auth mode may be `owner-session`, token/TLS variants or `dev-no-auth`). |
| GET | `/api/roster` | none | `{ "agents": AgentDto[] }` | Owner-scoped Agent roster with grant summaries. |
| GET | `/api/agents/{agentId}/conversations` | none | `ConversationSummaryDto[]` | Owner/Agent-scoped conversation list. |
| POST | `/api/agents/{agentId}/conversations` | `CreateConversationRequest` | `ConversationDto` | Idempotent create/resume by supplied conversation id. |
| GET | `/api/conversations/{conversationId}` | none | `ConversationDto` | Conversation, messages, sources and last turn. |
| GET | `/api/agents/{agentId}/budget` | none | `{ "budget": BudgetDto \| null }` | User-interaction budget partition. |
| GET | `/api/agents/{agentId}/memory` | query parameters | `MemoryRecallDto` | Lexical memory recall with subject/predicate filters and bounds. |
| POST | `/api/agents/{agentId}/memory` | `RememberMemoryRequest` | `MemoryWriteDto` | Store a fact; duplicate or overlapping conflict returns 409. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/exclude` | `ExcludeMemoryRequest` | 204 | Hide the fact until a future time. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/delete` | none | 204 | Permanently delete the fact and propagate to derived facts. |
| POST | `/api/agents/{agentId}/memory/{memoryId}/supersede` | none | 204 | Mark the fact superseded without deleting its history. |
| POST | `/api/conversations/{conversationId}/messages` | `SendMessageRequest` | `text/event-stream` | Persist the user turn and stream the assistant result. |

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

## 3. Sending a message

`POST /api/conversations/{conversationId}/messages` with
`Content-Type: application/json`:

```json
{
  "messageId": "uuid",
  "text": "Hello",
  "idempotencyKey": "client-generated-key"
}
```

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

1. `accepted` — the user message and Pending turn are durable.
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
       "message": { "messageId": "uuid", "role": "assistant", "content": "...", "createdAt": "...", "sources": [] },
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
- Same key, same text, completed turn: replay the stored user/assistant messages
  and usage; no provider call.
- Same key, different text: `IdempotencyConflict` (HTTP 409) and no provider call.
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
| `InvalidRequest` | 400 | Malformed/blank/oversized input, unknown request field. |
| `ContextTooLong` | 400 | Transcript over 256 messages. |
| `Cancelled` | 400 | Request cancelled before the stream started. |
| `AgentNotFound` | 404 | Unknown or cross-owner Agent. |
| `ConversationNotFound` | 404 | Unknown or cross-owner conversation. |
| `AgentPaused` | 409 | Agent is paused; no provider work. |
| `AgentRevoked` | 409 | Agent is revoked; no provider work. |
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

## 7. Host-side operator CLI (no HTTP route)

SW-0056 adds no HTTP admin route. The existing `Sereinwhile.Admin` CLI owns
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

- Multi-owner identity, OIDC/roles, per-route roles and a browser setup/login or
  admin surface. Single-owner setup/session auth is implemented; the browser
  wizard/login/control-center UI is SW-0062.
- HTTP admin/Agent management beyond the setup first-Agent endpoint. Agent
  lifecycle is the host-side `Sereinwhile.Admin` CLI; there is no general HTTP
  admin management surface.
- Conversation rename/delete, message pagination, search, attachments, tool
  calls, background jobs, scheduler or outbox delivery.
- Stream resume/replay from a cursor; the client reloads the conversation.
- A public versioning scheme. Treat this as an internal MVP contract; additive
  fields are preferred, but no compatibility guarantee is claimed.

See [DATABASE_SCHEMA.md](DATABASE_SCHEMA.md) for the persisted state and
[WEB_CLIENT.md](WEB_CLIENT.md) for the current React client and its gaps.
