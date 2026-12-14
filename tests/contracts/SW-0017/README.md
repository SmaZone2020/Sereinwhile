# SW-0017 chat and context

This slice adds a real, single-user chat path over the existing SW-0013 control
plane and SW-0031 model execution. A loopback-only .NET Host serves a typed API
and the built Web client. The browser can select an owner-scoped Agent roster
entry, create or resume an isolated conversation, send a message, receive a
streamed provider response with visible activity, and see typed loading, error
and usage states. Every model call goes through the SW-0031 execution service:
one retained SW-0009 policy session covers authorization, durable budget
reservation, `BeginExecution`, provider streaming, the provider-validated usage
receipt and settlement.

The deterministic slice uses no live provider, paid endpoint, user account,
Docker composition, tool execution, desktop automation, background scheduler or
autonomous action. An explicit opt-in operator smoke
(`tests/contracts/SW-0017/live.mjs`) exists for a real endpoint; it is not part
of CI or the default verification. SW-0032 must be verified separately before
the full MVP exit is claimed.

## What is enforced

- **Owner identity is host configuration.** `SEREINWHILE_OWNER_USER_ID` is read
  only by the Host. No request body, query string or browser control selects the
  owner. The conversation and message tables are keyed by owner and Agent, and a
  cross-owner lookup is reported as not found. Request DTOs reject unmapped
  fields, so a browser attempt to send `ownerUserId`, `endpoint`, `price` or an
  API key is a 400 before any handler runs.
- **Trusted route and credential.** The provider, model, host-side secret-key
  name, endpoint and integer price are host environment configuration. The
  roster exposes only the configured provider and model, plus capability and
  operation grant summaries. The endpoint, price and secret-key name are not
  sent to the browser. The credential value is resolved only at call time and is
  never placed in a prompt, the database, a log, a typed failure or a provider
  request body.
- **Conversation selects the Agent.** The client never sends an Agent id when
  sending a message. The Host resolves the Agent from the persisted
  conversation, so a stale or cross-Agent conversation cannot redirect
  execution. A conversation id already owned by another Agent is a typed
  conflict.
- **User input is durable before provider work.** A send inserts the user
  message and a pending turn in one transaction, then starts the execution
  service. The reservation and provider call happen only after that commit.
- **One pending turn per conversation.** A transaction-scoped advisory lock and
  a partial unique index serialize turn starts. A second different idempotency
  key returns `TurnInProgress`; reusing a key with different user text returns
  `IdempotencyConflict` and makes no provider call.
- **Stale-turn retention follows the ledger.** Startup marks pending turns
  interrupted and reports `ReservationRetained` only when the durable
  `budget_reservation` is still `Active`; a settlement or a missing id is not
  reported as held.
- **Only validated assistant output is persisted.** The assistant message and
  its typed source references commit only after a complete stream with validated
  usage and a successful settlement. A provider error, malformed response,
  missing or invalid usage, deadline, caller cancellation or consumer disconnect
  leaves the user message and a typed terminal turn, never a partial assistant
  message. A started provider call keeps its reservation held for reconciliation.
- **Typed busy/activity state.** The UI reports only states it actually observed:
  sending, accepted/authorized, streaming, completion, cancellation or a typed
  failure. It does not animate a fake reasoning process or claim provider work
  that did not happen.
- **Bounded memory context.** The Host may prepend a system context block from
  owner/Agent memory recall for each user turn. It is local lexical retrieval,
  capped at 8 items, 2,000 characters per item and 6,000 total, with a 2-second
  timeout. It is not persisted as a chat message, grants no permission and is
  framed as data, not instructions. A memory outage continues without context.
- **Citations only from typed sources.** The OpenAI-compatible adapter maps
  provider source annotations or source arrays into a typed
  `ModelSourceReference` only when the title and absolute HTTP(S) URL pass
  validation. Invalid sources are ignored, duplicates are removed and no source
  is invented. The UI renders the stored source title, URL and optional snippet
  as text. Citations are not shown when the provider supplied none.
- **One policy session and durable budget.** The chat path delegates every model
  call to `ModelExecutionService`. The SW-0031 runner and this slice's contract
  runner both exercise the same authorization/reservation/receipt/settlement
  path. The Host does not reserve, settle or price model work itself.
- **Typed failures fail closed.** Paused and revoked Agents, a missing route,
  exhausted budget, an ownership mismatch, malformed provider output and caller
  cancellation each produce a typed failure and no assistant message. A pending
  turn left by a process stop is marked `Interrupted` on the next Host start and
  its reservation is not released.
- **Local-only boundary.** Kestrel binds only to a loopback address. A non-loopback
  `SEREINWHILE_BIND_ADDRESS` is rejected at startup. This is a deliberate
  single-user MVP boundary, not production authentication.

## Authentication decision

The original SW-0017 MVP host had no network authentication and resolved exactly
one owner from host configuration on loopback. SW-0055 adds the product-default
owner setup/session boundary, while this fixture runner and the SW-0017 browser
runner explicitly opt into the bounded dev/test mode with
`SEREINWHILE_DEV_NO_AUTH=1` (and demo bootstrap). The browser still cannot select
owner identity, endpoint, price or credentials; the broader management API/auth
work is tracked separately in TODO.

## Persistence

The additive `20261212131119_AddChatConversations` migration creates:

- `sereinwhile.conversation` — owner/Agent/conversation key, title, timestamps,
  a unique owner/conversation index and a cascade to the Agent.
- `sereinwhile.chat_message` — owner/Agent/conversation/message key, user or
  assistant role, text, creation time and an identity sequence for stable order.
- `sereinwhile.chat_message_source` — typed title, absolute URL and optional
  snippet per assistant message, ordered by ordinal.
- `sereinwhile.chat_turn` — idempotency key, user and optional assistant message,
  terminal status, typed error, reservation id and retained flag, validated
  usage and actual units. The reservation id is recorded on the pending turn as
  soon as execution starts, so a process stop preserves the chat-to-budget
  linkage. A unique owner/conversation/idempotency-key index makes a completed
  replay idempotent and rejects a reused pending/failed key.

`ChatStore` uses one transaction per operation. The executed model path still
owns its own PostgreSQL ledger transactions in SW-0031. The chat tables never
store a credential, endpoint or price snapshot.

## Completion draft recovery (SW-0037 branch)

This branch adds an experimental, unmerged close for the settlement/chat
completion window. `chat_completion_draft` stores the settled assistant text,
sources JSON, message id, usage and actual units. `ChatService` writes the draft
with `CancellationToken.None` after `ModelExecutionCompleted` and before
`CompleteTurnAsync`. A finalize failure leaves the turn `Pending` and the draft
in place; the client receives a typed store failure. On startup the Host calls
`RecoverCompletionDraftsAsync` before the stale-turn sweep:

- Pending turn: complete it from the draft, then remove the draft.
- Matching Completed turn: remove only the draft.
- Failed/Cancelled or mismatched turn: leave the draft, mark `recovered_at`, and
  report a conflict; never overwrite terminal state.

The Admin `recovery` report lists owner-scoped pending drafts. The residual
window is the settlement commit before the draft write; a crash there still
leaves a settled orphan with no draft, which the existing settled-orphan report
detects but does not repair. Do not treat this branch as fully atomic.

## Key types

- `Sereinwhile.Chat.ChatService` — owner-scoped roster, conversation, budget and
  streaming send boundary.
- `Sereinwhile.Chat.IChatStore` / `Sereinwhile.Persistence.ChatStore` — durable
  conversation/message/turn contract and EF Core PostgreSQL adapter.
- `Sereinwhile.Host` — loopback Kestrel Host, typed JSON endpoints, SSE stream,
  host bootstrap and static Web client.
- `Sereinwhile.MobileWeb` — shared typed API client and workspace hook with
  independent Desktop and Mobile shells.
- `ModelExecutionSource` / `ModelSourceReported` — typed provider source path
  added to the existing SW-0031 execution and adapter contracts.

## Component provenance — rechecked 2026-12-12

The official [beUI index](https://beui.dev/llms.txt), the
[Base Button docs](https://beui.dev/components/motion/button/base.md) and the
[Prompt Input docs](https://beui.dev/components/agents/prompt-input.md) were
rechecked before implementation. The real chat adds no visible component and no
vendored file beyond the verified SW-0006 set:

| Component | Slug | Exports used | Source | License | Registry |
|---|---|---|---|---|---|
| Base Button | `button-base` | `Button` | `https://beui.dev/r/button-base` | MIT | `beui-button-base` |
| Prompt Input | `prompt-input` | `PromptInput` | `https://beui.dev/r/prompt-input` | MIT | `beui-prompt-input` |

`node prepare.mjs` re-verified all 44 pinned files. The Prompt Input keeps its
official built-in Lucide icons under `EX-0006-ICON-001`, extended to SW-0017.
App-owned icons remain `@gravity-ui/icons`; no other Lucide icon is imported.
Agent rows, conversation rows, New conversation, Back and Retry use the verified
Base Button. Messages, headings, status rows, source lists and the inspector use
semantic content HTML only. No custom HTML/CSS/Tailwind/SVG control, component
wrapper, vendor modification or superellipse override was added. Citations are
rendered as non-interactive text to avoid inventing a new visible link control.

## Reproduction

From the repository root, with PostgreSQL 18 tools installed and
`PG_BIN` pointing at their directory:

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
dotnet build src/Sereinwhile.Host/Sereinwhile.Host.csproj -c Release
dotnet build tests/contracts/SW-0017/ChatChecks.csproj -c Release
dotnet format src/Sereinwhile.Host/Sereinwhile.Host.csproj --verify-no-changes --no-restore
dotnet format tests/contracts/SW-0017/ChatChecks.csproj --verify-no-changes --no-restore
node tests/contracts/SW-0017/runner.mjs
node tests/contracts/SW-0017/browser.mjs
```

`runner.mjs` creates a disposable PostgreSQL cluster and two databases. The
migration database is migrated to the previous schema, seeded with three
duplicate Pending turns in one conversation, then upgraded to the latest
migration; the runner asserts the older duplicates are marked `Interrupted`, the
newest survives, and the partial unique index rejects another Pending turn. The
main database runs the chat authorization/persistence/isolation checks, restarts
the real cluster and runs restart verification in a new process. `browser.mjs` builds the Web client and
Host, starts a deterministic synthetic OpenAI-compatible provider on loopback,
starts the real Host with `SEREINWHILE_BOOTSTRAP_SCENARIO=demo`, runs the Chrome
matrix, checks the request boundary, restarts only the Host and verifies the
conversation resumes. Both runners stop every process and remove only the temp
cluster directory they created. They never contact an external service.

### Optional live provider smoke

`live.mjs` is an operator check for a real OpenAI-compatible endpoint. It is Not
Run unless explicitly enabled, and it makes one short paid request.

```powershell
$env:SEREINWHILE_LIVE_TEST = "1"
$env:SEREINWHILE_LIVE_API_KEY = "<credential>"
$env:SEREINWHILE_LIVE_ENDPOINT = "https://host/v1/chat/completions"
$env:SEREINWHILE_LIVE_MODEL = "<model>"
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0017/live.mjs
```

It starts a disposable PostgreSQL cluster and the real Host with the demo
bootstrap, sends one short message, and checks the streamed completion, usage,
persisted messages/turn and budget settlement. The credential is read only from
the process environment; it is not written to the repository, database or
output. HTTPS is required unless the endpoint is loopback.
`SEREINWHILE_LIVE_MAX_OUTPUT_TOKENS` defaults to 1024 because reasoning models
can consume output tokens before emitting visible content. The runner removes
only its own temp cluster. Do not run it in CI.

The SW-0006 fixture mode remains available with `?mode=fixture`. Its matrix was
rerun with the updated query:

```powershell
npm --prefix src/Sereinwhile.MobileWeb run preview -- --host 127.0.0.1 --port 4174 --strictPort
py -3 tests/spikes/SW-0006/verify.py
```

## Verification results — 2026-12-12

Environment: Windows, .NET SDK 11.0.101 targeting net10.0, PostgreSQL 18.6,
Node 24.13.0, npm 11.6.2, Chrome 158.0.8127.108, Python 3.14.5, Playwright 1.62.0.

| Command | Result |
|---|---|
| `node tests/contracts/SW-0017/runner.mjs` | Migration upgrade passed: duplicate Pending turns were cleaned and the unique index rejected a new duplicate. Row-lock interleavers proved completion loses a terminal race without storing assistant output and a losing fail does not overwrite a terminal status. All seed groups passed: roster/idempotent creation, completion + typed source + usage + budget + replay, per-conversation turn serialization + idempotency payload binding, cross-owner/cross-Agent isolation, paused Agent, missing route, budget denial, malformed/interrupted streams, empty/over-reservation/oversized output, cancellation with held reservation, credential scan, bounded memory context injection (including item/character caps), restart seed. Restart passed: completed conversation/list/messages/sources, held reservation, stale-turn `Interrupted` with and without a durable reservation (a fake reservation id is not reported as retained), idempotent replay and continued conversation. |
| `node tests/contracts/SW-0017/browser.mjs` | 40 matrix cases plus interaction checks, 0 failures. Host request boundary rejected owner/endpoint/price/credential fields with 400 and exposed none in roster/budget JSON. Host restart resume passed for desktop light and mobile dark. |
| `py -3 tests/spikes/SW-0006/verify.py` | 64 fixture matrix cases, 0 failures. |
| `node tests/contracts/SW-0013/runner.mjs` | SW-0013 control-plane checks and restart passed. |
| `node tests/contracts/SW-0031/runner.mjs` | SW-0031 provider/ledger checks and restart passed. |
| Release builds | ControlPlane, ModelProvider, Chat, Persistence, Host, SW-0017 fixture, SW-0013 fixture and SW-0031 fixture built with warnings as errors. |
| `dotnet format ... --verify-no-changes --no-restore` | Passed for Policy, ControlPlane, ModelProvider, Chat, Persistence, Host and the three fixtures. |
| `npm --prefix src/Sereinwhile.MobileWeb audit --audit-level=high` | `found 0 vulnerabilities`. |
| `npm --prefix src/Sereinwhile.MobileWeb run verify` | Verified 44 pinned files and the Vite entry. |
| NuGet `--vulnerable --include-transitive` | 0 vulnerable entries for ControlPlane, ModelProvider, Chat, Persistence, Host and the SW-0017 fixture. |
| `node scripts/quality.mjs` | All repository quality gates passed. |
| `git diff --check` | Passed; Git only advised that three LF JSON/TSX files will use CRLF on the next Windows checkout. |

Optional live smoke (2026-12-13): `node tests/contracts/SW-0017/live.mjs`
against `https://vite.sma.zone/v1/chat/completions` with `deepseek-flash`
passed the real Host path: roster, conversation, SSE
`accepted/started/delta/completed`, reply `LIVE_OK`, usage 38/41, actual cost 2
units, two persisted messages, turn `Completed`, budget settled=2/reserved=0,
and no credential in Host output or API responses. The credential was provided
only through the process environment and was not stored or printed. This smoke
is opt-in and not part of CI.

Browser coverage: desktop 1440×900 and 1024×768, mobile 390×844 and 320×640;
light and dark; normal, empty, error, long and streaming/cancelled states;
roster selection, new conversation, send, streamed text, typed source and usage,
paused-Agent failure, long unbroken content, Stop/cancel, desktop keyboard
activation, mobile touch targets, Shift+Enter, CJK input, IME composition guard,
safe-area simulation, 390×430 keyboard simulation, reduced motion and no external
requests. Screenshots are in [screenshots](screenshots); interaction captures
include `mobile-390x844-light-chat-ime-composition.png`,
`mobile-390x844-light-chat-safe-area.png`,
`mobile-390x430-light-chat-keyboard.png`, `desktop-1440x900-light-resume.png`
and `mobile-390x844-dark-resume.png`.

## Known limits and Not Run

- The deterministic matrix uses no live provider, paid request, production price
  or credential; its route, model, price and credential are local fixture
  configuration. The optional `live.mjs` smoke is the only live path and is
  documented above.
- This slice does not include the Docker composition. SW-0032 now supplies it
  separately in [the local Docker composition](../SW-0032/README.md). The full MVP
  exit is not claimed.
- No network authentication, TLS, origin/CSRF protection or multi-user
  authorization exists. The host is loopback-only and single-owner.
- No background scheduler, outbox consumer, tool execution, desktop automation,
  approval card or autonomous action is implemented. Local approval/tool
  activity belongs to the later authorized task flow.
- No native Android WebView, iOS WKWebView, Windows WebView2 or MAUI shell was
  available. Real OS keyboard resize/overlay, real IME candidate/commit, rotation,
  device safe-area insets, system back and native focus behavior are Not Run.
- The official Prompt Input send/stop controls retain their 32×32 CSS px
  measurement. App-owned navigation, Back, New conversation and Retry targets are
  at least 44×44. Changing the official target would require modifying vendor
  internals, which the component policy forbids; this remains a recorded
  limitation, not a pass.
- No screen-reader session, OS high-contrast run or 200% text-zoom run was
  performed. Focus, accessible names and reduced-motion behavior were checked in
  the DOM and the browser matrix.
- Multi-node budget coordination, provider retry/circuit breaking, streaming
  backpressure, tokenizer-accurate estimation and a production deletion/retention
  policy are not implemented.
- The demo bootstrap is a host-side local fixture. It creates four Agents (plus
  an opt-in revoked fifth Agent for the SW-0032 Docker composition) but no
  conversations, messages or citations; the browser cannot create Agents. Its
  grant expiry is a fixed, configurable synthetic value (default
  `9999-12-31T23:59:59Z`) so the create command is idempotent across restarts; it
  is not a real grant and a real host setup must issue its own grant and budget.
  It does not reconfigure an existing Agent, so a changed route requires the
  host-side model configuration command or a fresh disposable database.
- A conversation transcript over 256 messages is rejected with a typed
  `ContextTooLong` failure rather than silently truncated. An assistant response
  over 1,000,000 characters is rejected before the oversized delta is emitted,
  with no assistant row persisted and the started reservation retained.
- This slice does not claim that the route's synthetic source URL is a real web
  source; it is a deterministic provider citation used to prove the typed render
  path. No external request is made for it.

## Withdrawal

Stop any Host or preview process. Delete `src/Sereinwhile.Chat`,
`src/Sereinwhile.Host`, `tests/contracts/SW-0017`, the new Web `app` modules,
the `AddChatConversations` migration and its designer/snapshot changes, then
revert the additive provider source contracts, Host/API docs and registry
entries. The existing SW-0013/SW-0031 data and tests are unaffected.
