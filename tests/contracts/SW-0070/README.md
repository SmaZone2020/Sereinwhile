# SW-0070 per-Agent autonomy settings and model-driven cognition

This slice adds durable per-Agent autonomy opt-ins, owner-authenticated autonomy
API, opt-in-gated existing loops, an opt-in bounded model-driven cognitive cycle
with durable motivation/pending state, and owner Cognition UI controls using the
already-vendored official beUI Switch. No tool-calling loop, automatic memory
extraction (SW-0075), plugin/Skill Studio (SW-0071), proactive channel/workspace
depth (SW-0072), native shell or release packaging is included.

## Contrast refinement (2026-12-15, user feedback)

After the initial run the user reported the Switch component and surrounding
background were not distinct enough. The supervisor strengthened the Digital
Humanism surface/border/card-elevation tokens, added solid `switchOff` /
`switchOn` tokens (24 documented contrast checks, all >= 3:1 non-text /
>= 4.5:1 text) and recorded the scoped user-approved exception
`EX-0070-CONTRAST-001` applying only track color and inset boundary on rendered
`role=switch` elements via global tokens without editing vendored source. The
16 SW-0070 screenshots were refreshed and quality re-passed.

## Scope

- **Migration 14 `autonomy-settings`** (`src/Sereinwhile.Persistence/Sql/0005-autonomy-settings.sql`,
  tracked in `HostSchemaMigrations`) adds `sereinwhile.agent_autonomy_setting`
  with owner/Agent composite key, FK cascade to `agent_instance`, all five flags
  default false, optimistic `version`, `created_at`/`updated_at`. Absent row
  means version 0 and all autonomy off. Old migrations are unchanged.
- **Migration 15 `cognitive-motivation`** (`0006-cognitive-motivation.sql`) adds
  `sereinwhile.cognitive_motivation` (owner/Agent key, version, updated_at,
  validated `drives` jsonb array, `pending_reflections` 0-64). No prompt,
  response, private reasoning or credential is stored.
- **Autonomy API:** `GET/PUT /api/agents/{agentId}/autonomy` behind the existing
  owner auth middleware and management mutation rate limit; explicit dev
  no-auth fails closed 403 `ManagementRequiresOwnerAuth`; unknown/cross-owner
  Agent 404; strict request `{ expectedVersion, settings }`; 409
  `VersionConflict`; required `host_audit_event` `management/autonomy.update`
  (Succeeded/Failed with typed error code, 503 `AuditUnavailable` fail-closed);
  model prerequisites evaluated server-side with booleans only in GET response.
  Enabling `modelCognition` requires provider route/credential ready for the
  Agent model, active non-revoked/non-expired matching pre-approved model grant,
  and positive hard `UserInteraction` budget; typed 409 `ProviderNotReady`,
  `ModelGrantMissing` or `BudgetAllocationMissing` otherwise. Paused/revoked
  Agents may store settings; loops never run unless Available.
- **Loop gating:** `DreamingHostedService`, `CognitiveHostedService`,
  `RadarHostedService` and `HostWorldWatcher` now require BOTH their existing
  Host env opt-in AND the matching per-Agent flag AND Agent `Available`.
  **Upgrade note:** env-enabled loops stop for existing Agents until explicitly
  opted in through the API/UI.
- **Opt-in model cognitive cycle (`HostModelCognitionRunner`):** for Available
  Agents with `modelCognition` true (takes precedence over deterministic
  Cognitive), each `SEREINWHILE_COGNITIVE_INTERVAL_SECONDS` pass records a
  deduped cognitive event with stable cycle-derived idempotency key, loads/advances
  durable motivation, calls `ModelExecutionService.ExecuteAsync` with Host
  capability/operation/purpose/scope, `BudgetCategory.UserInteraction`, bounded
  strict-JSON request (256 max output tokens, deadline clamped 1-30s, two
  messages, bounded response accumulation), parses strict JSON proposals
  (bounded size/fields/actions/scores; malformed/oversized/unsupported actions
  fail closed to Rest), evaluates with `MotivationSelector`, and commits at most
  one action through `CognitiveKernel` with host Rest always eligible. Verified
  satisfaction is applied only after a committed non-Rest action; Rest/malformed/
  failed cycles never fabricate satisfaction; durable pending reflection is set
  for Rest/malformed and cleared on commit. Loop/outcome logs and audit
  (`management/cognition.model_cycle`) contain only typed outcomes/errors,
  counts and provider usage; no tool execution/external side effect.
- **Cognition UI:** `CognitionView` adds five official beUI Switch controls
  (checked/onCheckedChange/disabled/label only; no vendor edits), default-off /
  Host-opt-in / pause-priority explanation, Agent paused/revoked notices while
  settings remain editable, ModelCognition readiness rows (provider route,
  matching grant, budget allocation) with provider-pending/missing guidance,
  explicit optimistic Save using returned version, conflict/error/loading/saving
  states, no fake success, en/zh-CN parity, superellipse Cards/Buttons and
  reduced-motion/focus behavior. Switch's official internal pill shape is
  recorded as a component gap because it exposes no track/shape slot; no
  internals were changed.

## Verification

`node tests/contracts/SW-0070/runner.mjs` (with `PG_BIN`) builds Host/Web and
runs disposable PostgreSQL + loopback synthetic provider + real Host phases:

1. autonomy API defaults all false, auth/dev-noauth deny, owner scope, strict
   body/origin checks, version conflict, audit success/failure and secret scan,
   provider/grant/budget prerequisites, paused/revoked setting storage;
2. provider route unready returns `ProviderNotReady` without mutating settings;
3. dev no-auth returns 403 `ManagementRequiresOwnerAuth`;
4. all four loops stay idle with env opt-in alone, start only after explicit
   per-Agent opt-in + Available, pause stops writes/Radar attempts/watcher, and
   settings persist while Host env opt-in remains required after restart;
5. model cognition opt-in commits validated `Learn` proposal, settles 40 ledger
   units via `BudgetCategory.UserInteraction` reservation/receipt/settlement,
   persists motivation drives/version with verified satisfaction, audits safely,
   opt-out stops calls/commits; malformed response fails to Rest with no
   satisfaction, pending reflection persisted across Host restart, then next
   restart loads/advances/commits and clears pending; Host logs/audit/DB contain
   no secrets or malformed private-reasoning sentinel;
6. paused/revoked/grant-missing/budget-denied fail closed with zero provider
   calls, no motivation/commit/reservation rows, typed audit failures;
7. Playwright UI verifies Switch keyboard focus/Space toggle, Save optimistic
   version/audit, external version conflict, real grant/budget prerequisite
   errors, paused/revoked storage/notices, intercepted provider-pending state,
   loading/saving/error/offline states, request boundary, desktop/mobile
   light/dark/reduced-motion/zh-CN layouts and 16 fresh screenshots under
   `screenshots/` (no `DEBUG-*` captures).

Also updated: SW-0058 offline strict-parser checks + explicit loop/watcher
opt-in, SW-0056/0057 migration counts (15), SW-0063 Cognition assertions and
intentional screenshot baseline refresh, SW-0032 Docker Dreaming loop opt-in SQL.

## Screenshots

Tracked under `screenshots/`: desktop 1440×900 light default/saved/conflict/
grant-missing/paused, dark, zh-CN; desktop 1024×768 light loading/error/saving/
provider-pending; mobile 390×844 light, dark, dark reduced-motion, zh-CN; mobile
320×640 light.

## Not Run / limitations

Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
reader/high-contrast/200% zoom, Docker UI smoke (SW-0032 requires Docker
daemon), live/paid provider calls, release packaging, SW-0075 tool-calling/
memory-extraction, SW-0071 plugin/studios, SW-0072 communication/workspace.
Switch internal pill shape cannot take the approved superellipse token without
vendor modification (recorded in `config/component-registry.json`); page Cards,
Buttons and tokens use approved shapes.
