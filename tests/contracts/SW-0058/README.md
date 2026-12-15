# SW-0058 automated confidence: contract tests, CI and bounded loop restarts

This slice audits the new SW-0039–SW-0057 Host/backend surface, fills the
concrete contract-test gaps, wires deterministic checks into quality/CI, and adds
bounded background-loop/restart fixtures. No UI, release packaging, Docker
volume, live provider or external network call is included.

## Coverage audit and gaps filled

Already covered by existing deterministic runners (not duplicated here):

- SW-0055: owner setup/auth/session, first-Agent, dev no-auth, token compatibility, Admin `init`.
- SW-0056: tracked migrations, retention bounds/idempotence, Option A reconcile.
- SW-0057: management API create/configure/lifecycle/idempotency/version errors,
  audit pagination/owner scope/secret scans, readiness/stats, dev no-auth
  management denial, management rate limits, one tool execution success/prefix denial,
  Radar topic create/opt-in audit.
- SW-0031: OpenAI-compatible streaming, reasoning-only content, provider failure paths.

New checks added by SW-0058:

- **Offline C# contract checks (no PostgreSQL, no network):**
  - `RadarHttpSource`: RSS 2.0, Atom and JSON Feed parsing; markup stripping,
    question-term filtering, URL dedupe, future-date clamping, content hashes;
    source/class/host allowlist validation and item URL skips; non-success,
    redirect-host, oversized, empty, malformed XML/DTD-XXE, malformed JSON,
    transport-exception and timeout failures typed as `ExplorationSourceException`;
    caller cancellation propagation; inactive topics make no request.
  - Image input and reasoning effort: `ModelImage` media/base64/size bounds,
    reservation accounting per image and effort validation, `ModelReasoningEffort`
    values, and `OpenAiCompatibleModelProvider` request serialization
    (`reasoning_effort`, multimodal `content` array, data-URL images, plain string
    content, invalid inputs fail before HTTP, credential never in body).
  - Host configuration and MCP registry: reasoning/effort-options/image env validation,
    Radar feed/allowlist/interval validation, skills env pairing, valid/malformed
    MCP allowlist file validation and tool-name resolution.
- **Disposable-PostgreSQL real-Host runner (`runner.mjs`):**
  - Host endpoints not previously exercised: profile persona/facts validation,
    permission-subset denial, control-char/unknown-field rejection and Agent scope;
    world claim remember/recall/get/conflict/supersede/delete/idempotence and scope;
    task create/start/checkpoint/cancel state machine, approval request/decision
    validation and `ApprovalDecided`; evolution proposal review/revoke, lab
    experiment approval gating and complete/abort; Radar topic duplicate/validation,
    discovery listing/order and Agent scope; tool grant validation/revoke/list and
    MCP execution with external approval gating, approval scope mismatch, paused
    Agent denial, invalid arguments, missing task ownership, tool-reported
    `isError`, and ReadOnly fail path; image input disabled fail-closed branch.
  - **Outbox → Inbox projection:** real Host consumer projects task approval
    requested/decided and evolution approved/rejected events as delivered Inbox
    items with local receipts and dedupe keys; read lifecycle (`Read`, repeated-read
    `NotDelivered`, unknown `NotFound`) and Agent scope; malformed/unsupported
    outbox rows are acknowledged without blocking or creating Inbox rows.
  - **Filesystem watcher:** real temp directory `HostWorldWatcher` emits hashed
    `file.event` active claims for create/modify (superseding prior claim) and
    delete, stores relative-path references, and ignores paths outside the granted
    prefix or excluded extensions.
  - **Image/reasoning Host chat:** same database restarted with image input and
    reasoning effort enabled; owner session persists across restart; a real Host
    chat turn sends `reasoning_effort=medium` plus a validated image data URL to
    the loopback synthetic provider, streams a persisted answer, and never
    persists the image payload; invalid media/base64/count/unknown-field requests
    fail closed without provider calls.
  - **Bounded loops and restart:** Host with 1-second Dreaming and Cognitive
    intervals persists cognitive events/commit, a deterministic derived memory
    summary linked to two facts, and scheduler checkpoints after explicit
    per-Agent autonomy opt-in (SW-0070: Host env + per-Agent flag + Available);
    Host stops within the bounded kill timeout; restart with loops default-off
    keeps the persisted cognition state/memory/scheduler rows and produces no new
    writes. World watcher opt-in is now explicit via `PUT .../autonomy` before
    observing file claims; offline contract checks also cover strict model
    cognition proposal parsing (SW-0070).

All runner waits have explicit deadlines (outbox project ≤25s, watcher/wait
≤15s, loops ≤20s, host stop 5s, runner watchdog 300s). The loop fixture runs for
a few seconds, not a multi-minute soak.

## Run

Offline C# checks (also run by `node scripts/quality.mjs`):

```powershell
dotnet run --project tests/contracts/SW-0058/ContractChecks.csproj -c Release
```

Full deterministic Host contract runner (PostgreSQL 18 tools required):

```powershell
$env:PG_BIN = "C:\Program Files\PostgreSQL\18\bin"
node tests/contracts/SW-0058/runner.mjs
```

Aggregate selected backend-contract runners (SW-0058, SW-0057, SW-0056, SW-0055):

```powershell
node scripts/backend-contracts.mjs
```

`scripts/backend-contracts.mjs` discovers `PG_BIN` or standard Windows/Linux/
macOS PostgreSQL tool directories. Pass `--allow-missing-postgres` to report
PG-dependent runners as `NOT RUN` when PostgreSQL binaries are unavailable; the
offline contract checks still run through `node scripts/quality.mjs`. The
GitHub Actions workflow uses that flag so the hosted job stays green if its
image lacks PostgreSQL tools and runs the full selected suite when present.

## Evidence (2026-12-15, working tree; supervisor review/commit pending)

- `node scripts/quality.mjs` — passed all backend builds/formats (including
  SW-0058 `ContractChecks`), offline contract checks, probes and Web/MobileWeb
  checks (`[quality] all checks passed`).
- `node scripts/backend-contracts.mjs` — discovered
  `PG_BIN=C:\Program Files\PostgreSQL\18\bin` and passed all selected runners:
  SW-0058 contract suite (offline checks + endpoint/outbox/watcher/chat/loops
  phases), SW-0057 management/audit/rate-limit/health, SW-0056 migrations/
  retention/reconcile, SW-0055 onboarding/auth/session; 282.9s total; disposable
  cluster/temp dirs removed; no live/paid call or Docker volume touched.
- Not Run: hosted GitHub Actions execution (no remote), Docker/SW-0032 smoke,
  SW-0017/SW-0036 reruns, browser/UI matrix (SW-0062+), native platforms,
  multi-minute soaks, live provider calls, release packaging.
