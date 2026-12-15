# SW-0072 communication policy/local channel, richer Radar and workspace operations

This slice adds deterministic `CommunicationPolicy` evaluation with durable policy,
evaluation/receipt records and an explicit local-only in-app notification channel;
richer reviewed Radar topic source/search controls with optimistic versioning and a
loopback fixture source; and owner-authenticated workspace root/grant management
with real filesystem read/write/list/stat and authorization-backed allowlisted
execution with path rechecks and audit. No OS popups, external channels, browser
auto-fetch, arbitrary shell, native shells or release packaging are included.

## Scope and decisions

- **Migration 18 (`communication-workspace-radar`, `src/Sereinwhile.Persistence/Sql/0009-communication-workspace-radar.sql`)**
  is forward-only after migration 17 and adds `communication_policy`,
  `communication_evaluation`, `communication_receipt`, `local_notification`,
  `workspace_root` and `workspace_grant`; extends `radar_topic` with
  `allowed_source_ids`, `search_terms` and optimistic `version`; and extends the
  `host_audit_event` category check with `communication` and `workspace`.
  Existing migrations are untouched; SW-0056/SW-0057 expected catalog counts are
  now 18. Absent communication policy rows mean default-off (`version 0`) with
  UTC, no quiet hours, daily limit 3, minimum interval 60 minutes, minimum
  value 0.55, allowed channel `local-inbox` and no muted topics.
- **Communication policy/local channel:** owner-authenticated
  `GET/PUT /api/agents/{agentId}/communication/policy` validates timezone
  (`TimeZoneInfo`), paired `HH:mm` quiet hours, daily limit 0-100, minimum
  interval 0-10080 minutes, minimum value 0-1, allowed channel allowlist limited
  to explicitly supported `local-inbox` and bounded muted topics; optimistic
  `expectedVersion` returns 409 `VersionConflict`; required audit
  (`management/communication.policy.update`) fails closed 503 `AuditUnavailable`.
  `POST .../communication/evaluate` uses `InboxService.Evaluate`/the documented
  value formula with durable receipts history, enforces expiry, mute, proactive
  default-off (Inbox decision, no delivery), quiet hours (cross-midnight and
  configured timezone with deferral), daily limit (owner/Agent local day),
  minimum interval, value threshold, duplicate message/dedupe-key suppression,
  Agent Available status (paused/revoked suppress) and channel authorization.
  Only the explicit `local-inbox` channel records a durable in-app
  `local_notification` plus `Delivered` receipt in one transaction; it performs
  no OS notification, focus steal or network call. Duplicate notifications are
  suppressed by message/dedupe keys. No background communication loop is added;
  evaluation is explicitly owner-triggered and default-off/policy-gated.
  Notification list/read, evaluations and receipts are owner-authenticated and
  bounded; evaluation/read mutations are audited (503 fail-closed when audit is
  unavailable).
- **Richer reviewed Radar:** `GET .../radar/sources` lists host-configured
  reviewed feed sources (`feed-N`, class `web-feed`, host only, no credentials).
  `ResearchTopic`/`RadarEngine`/`RadarHttpSource` add optional bounded
  `AllowedSourceIds` (engine/source selection) and `SearchTerms` (up to 16 terms,
  matched case-insensitively against title/summary instead of question tokens);
  explicit policy source-id/class and host-suffix allowlists still apply. All
  Radar routes now use owner management auth (401 unauth, dev no-auth 403).
  `POST .../radar/topics` accepts the richer fields; new
  `PUT .../radar/topics/{topicId}` requires `expectedVersion` and 409
  `VersionConflict` on stale updates; `POST .../opted-in` accepts optional
  `expectedVersion` (legacy omitted version still bumps). Updates audit
  `radar.topic.update`. `SEREINWHILE_RADAR_ALLOW_LOOPBACK=1` is an explicit
  dev/test opt-in permitting HTTP feeds only on loopback hosts; HTTPS remains
  required by default. The existing Host Radar loop still requires
  `SEREINWHILE_RADAR_INTERVAL_SECONDS` + `SEREINWHILE_RADAR_FEEDS`, per-Agent
  `radar` autonomy, Available Agent and opted-in unexpired topics; no browser
  fetch or arbitrary crawl is added.
- **Workspace operations:** durable owner-scoped roots
  (`GET/POST /api/workspace/roots`, `GET/PUT /api/workspace/roots/{id}`,
  `POST .../revoke`) and owner/Agent-scoped grants
  (`GET/POST /api/agents/{agentId}/workspace/grants`, `POST .../{grantId}/revoke`)
  reuse management owner auth (dev no-auth 403), management rate limits,
  optimistic `expectedVersion` and required audit. Root paths must be absolute
  existing non-reparse directories that are not filesystem roots; grants must
  narrow registered root prefixes and operations and have bounded optional
  expiry. `POST /api/agents/{agentId}/workspace/operations` accepts
  Read/List/Stat (grant operation Read), Write and Execute with `grantId` and
  relative path; `WorkspaceRuntime` authorization enforces owner/Agent/grant/
  workspace/prefix/operation/expiry/revocation/root state/lexical path rules
  (absolute/traversal/backslash/NUL/control chars rejected). Real path rechecks
  reject symlinks/junctions/reparse points in any segment before open and before
  atomic rename; secret-like names (`.env*`, keys/certificates, `.git`, `.ssh`,
  `id_rsa` etc.) are denied/omitted. Reads are bounded UTF-8 text (64 KiB, NUL/
  invalid UTF-8 rejected); writes are bounded UTF-8 text with same-directory
  temp file + `File.Move` atomic replace and require `expectedSha256` matching
  current SHA-256 to overwrite (conflict/hash-required typed errors); list is
  bounded/deterministic and stat returns kind/size/SHA-256. Every operation
  begins a required workspace audit row (category `workspace`, relative path
  only, no absolute root/content) and fails closed 503 `AuditUnavailable` before
  filesystem side effects when audit is unavailable. Execute is real but safe:
  `SEREINWHILE_WORKSPACE_COMMANDS_FILE` is a strict host-owned catalog of named
  commands (absolute executable, fixed arguments, exact allowed request
  arguments, `maxExecutionSeconds` 1-30, `maxOutputBytes` 256-65536); no shell,
  cleared minimal environment, cwd resolved/rechecked inside the granted root,
  process-tree timeout/output caps. With no catalog configured Execute passes
  the real authorization decision path and then fails closed 409
  `WorkspaceExecutionUnavailable`; unknown commands/arguments/cwd links fail
  closed with typed errors.
- **UI:** `InboxView` adds a communication policy panel (official Switch,
  Input, Cards/Buttons; default-off/explicit local-inbox copy, validation,
  inline confirmation, optimistic version/conflict/error states) and local
  notifications list/read; `RadarView` adds reviewed source catalog, source-id
  and search-term create fields, per-topic edit/opt-in controls with optimistic
  version, explicit no-browser-fetch copy and loading/empty/error states;
  `WorkspaceView` registers/lists/revokes roots, issues/lists/revokes grants,
  lists/stats/reads files, writes with explicit confirmation/hash, and runs
  allowlisted commands with explicit confirmation/results/missing-command
  unavailable copy. Shared `OwnerScopedShell` Agent selector is used; desktop
  sidebar and mobile overflow add Workspace while keeping six >=44px mobile
  bottom-nav targets. Existing 51 pinned official beUI components only; no
  vendor/pin/exception changes; en/zh-CN parity; superellipse/focus/reduced-
  motion/safe-area/right-drag behavior retained.

## Verification

Working tree (2026-12-15):

- `node tests/contracts/SW-0072/runner.mjs` with
  `PG_BIN=C:\Program Files\PostgreSQL\18\bin`: **passed** all phases:
  deterministic C# checks (`checks/CommunicationChecks.csproj`: formula/weights,
  threshold, cross-midnight/timezone quiet hours, daily limit local day,
  interval, disabled/muted/expired/invalid fail-closed, explicit channel
  delivery/duplicate/unauthorized, Radar source selection/search terms/loopback
  opt-in guard, workspace lexical control/NUL/escape/operation checks); Host
  build and Web build; disposable PostgreSQL migration 18/tables/columns/audit
  categories; 401 auth and dev-no-auth 403 fail-closed routes; communication
  policy CRUD/validation/version/audit/default-off/quiet hours/limits/value/
  muted/dedupe/local delivery/receipt/read/paused+revoked suppression/audit-down
  no writes; workspace root/grant CRUD/version/subset/audit/lock/revoke/expiry/
  wrong Agent/real write/read/list/stat/hash guards/traversal/absolute/control/
  out-of-prefix/junction in+out/secret/binary/size/execute authorization/
  allowlist/timeout/output cap/audit-down no file; richer Radar source catalog/
  validation/create/update/version/stale opt-in/audit/loopback source selection
  and host/search filtering/autonomy/opt-in/paused gating; restart persistence
  and Host env opt-in gating (no Radar env/commands catalog); Host log/audit
  secret/body/absolute-path scans; Playwright UI desktop/mobile light/dark/
  reduced-motion/zh-CN/320/390 with 19 bounded screenshots under
  `tests/contracts/SW-0072/screenshots/` (no DEBUG captures).
- `node scripts/quality.mjs`: **passed** (`[quality] all checks passed`, 51
  pinned files, 37 locale sections, all backend builds/formats and Web builds).
- Existing runners with `PG_BIN=C:\Program Files\PostgreSQL\18\bin`:
  `node tests/contracts/SW-0056/runner.mjs`: **passed** (18-migration catalog,
  adoption/retention/reconcile);
  `node tests/contracts/SW-0057/runner.mjs`: **passed** (18-migration chain,
  management/audit/readiness/rate limits);
  `node tests/contracts/SW-0058/runner.mjs`: **passed** (offline checks and
  Host contract suite incl. Radar topics/discoveries/inbox projection);
  `node tests/contracts/SW-0017/runner.mjs`: **passed** (seed/restart);
  `node tests/contracts/SW-0014-postgres/runner.mjs`: **passed** (4 groups).

## Not Run / limitations

- Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
  reader/high-contrast/200% zoom, Docker/SW-0032, live/paid calls and release
  packaging (SW-0073/SW-0074) are Not Run.
- Symlink/junction checks are path rechecks immediately before open/rename, not
  an OS-level `openat`/handle-relative race-free primitive; hostile concurrent
  filesystem mutation by another local process remains a residual TOCTOU risk
  documented for a future native Device Runtime adapter.
- Execute is limited to host-configured named commands with exact argument
  allowlists; workspace writes are UTF-8 text up to 64 KiB (no binary files,
  delete/rename, directory creation or streaming uploads).
- The communication channel is explicit local-inbox only (no OS notifications,
  email/webhooks or background proactive generation loop); a future delivery
  scheduler must remain Host opt-in, policy/autonomy gated and budget-safe.
- Playwright UI verification used the installed system Chrome fallback because
  the Python Playwright browser binary was absent in this environment; Chromium
  automation is not native shell validation.
