# SW-0071 plugin lifecycle, Mind/Journal/Prompt Studio and Skill Studio/Lab

This slice adds owner-authenticated metadata-only plugin manifest lifecycle, durable
owner/Agent Mind state and journal, Prompt Studio with reviewed versioned prompt
activation/rollback into Host chat system prompts, text-only Skill Studio and a
deterministic local Lab evaluator with no auto-apply, plus desktop/mobile owner UI.
No plugin runtime/code loading, no communication/Radar/workspace depth (SW-0072),
no native shell and no release packaging are included.

## Scope and decisions

- **Migration 17 (`plugins-studios`, `src/Sereinwhile.Persistence/Sql/0008-studios-plugins.sql`)**
  is forward-only after migration 16 and adds `plugin_record` (owner-scoped
  metadata-only manifest versions), `mind_snapshot`, `mind_journal_entry`,
  `prompt_version`, `skill_record` and `lab_evaluation_run` with bounded checks,
  composite scopes, agent FKs/cascades and partial unique active indexes. No old
  migration was edited; SW-0056/SW-0057 expected catalog counts are now 17.
  Plugins are owner-scoped; Mind/Journal, Prompt Studio, Skill Studio and Lab runs
  are owner/Agent-scoped (documented in DATABASE_SCHEMA).
- **Plugin lifecycle/manifest review:** `GET/POST /api/plugins`,
  `GET /api/plugins/{pluginId}/{version}`, `POST .../review`,
  `POST .../enable|disable|revoke` require owner management auth (401
  unauthenticated, dev no-auth 403 `ManagementRequiresOwnerAuth`), management rate
  limiting and required fail-closed audit (`503 AuditUnavailable` writes no row).
  Structured manifests are strict DTOs (`[JsonUnmappedMemberHandling(Disallow)]`;
  unknown fields 400), validate id/version/name/bounds, protocol `plugin-v1`,
  capability allowlist, bounded permission metadata and safe relative entrypoint
  metadata (rejects traversal/absolute/drive paths and executable/script
  extensions). Default `Quarantined`; review approves to `Reviewed` or rejects to
  `Rejected`; enable requires `Reviewed`/`Disabled` (`409 NotReviewed` otherwise)
  and disables older enabled versions of the same plugin id; disable is
  `Enabled -> Disabled`; revoke is terminal (`409 Revoked` on re-enable) and only a
  new registered/reviewed version can be enabled. DTOs expose
  `runtimeExecution: "metadata-only"` and `codeLoaded: false`; the Host never
  resolves/reads/loads/executes plugin code or entrypoints in this slice.
- **Mind/Journal:** `GET/PUT /api/agents/{agentId}/mind` persists bounded
  owner/Agent values with optimistic `expectedVersion` (409 `VersionConflict`);
  `GET/POST /api/agents/{agentId}/mind/journal` persists bounded entries
  (`Note`/`Reflection`/`Observation`/`Decision`, source, content, tags, evidence
  refs, visibility) with kind/source/evidence/visibility/from/to filters, limit
  1-100 and keyset cursor. `Sereinwhile.Mind` contracts/runtime retain SW-0022
  in-memory compatibility while adding journal metadata; mutations audit.
- **Prompt Studio:** lists reviewed `HostPrompts` templates; owner/Agent prompt
  versions use bounded safe English content (1-4000 chars, <=200 lines; control
  characters, credential-like patterns, permission/host-rule override claims and
  unsafe script/path directives rejected 400 `UnsafeContent`/`InvalidRequest`);
  create draft -> review -> explicit activate (supersedes prior active) -> diff ->
  rollback as a new active version. Active prompts are appended by
  `HostChatSystemPromptSource` as a bounded lower-priority supplemental block
  (max 4 prompts/4400 chars) after Constitution/persona/facts and never override
  Constitution/host policy/permissions/budgets; no active prompt or store outage
  leaves chat defaults unchanged.
- **Skill Studio/Lab:** durable text-only skill versions (slug name, description,
  content, license/source, declared-capabilities metadata only, hash) with
  quarantine/review/reject/active/disabled/revoked lifecycle, confirmation and
  denial paths (unreviewed/revoked/disabled/rejected, unsafe content/paths/
  scripts). Skills never grant capabilities or execute scripts. Deterministic Lab
  evaluates a Prompt/Skill version, existing Evolution proposal, or bounded inline
  fixture (<=8000 + optional fixture <=4000) with six fixed local checks (`format`,
  `length`, `control-characters`, `secret-patterns`, `permission-claims`,
  `unsafe-execution`), content/input/result SHA-256 hashes, persisted durable run
  and repeatable result hash; denied targets return typed 409; no model/network
  call, no raw inline content stored, no auto-apply/activation.
- **UI:** desktop sidebar and mobile overflow gain Mind/Journal, Prompt Studio,
  Skill Studio & Lab and Plugins; six mobile bottom-nav targets unchanged; shared
  Agent selector for Agent-scoped views (Plugins owner-scoped); confirmations for
  plugin enable/disable/revoke, prompt activate/rollback and skill
  activate/disable/revoke; en/zh-CN parity, superellipse tokens, focus/reduced-
  motion/safe-area/right-drag checks, loading/empty/error/offline/conflict/
  denied states. Reuses only existing 51 pinned official beUI components; no
  vendor/pin/exception changes.

## Verification

Commands run in the working tree (2026-12-15):

- `node tests/contracts/SW-0071/runner.mjs` with
  `PG_BIN=C:\Program Files\PostgreSQL\18\bin`: **passed** all backend and browser
  phases. Builds Host/Web, starts disposable PostgreSQL + loopback synthetic
  provider + real Host, verifies migration 17/tables, 401 and dev-no-auth 403
  denials, plugin validation/lifecycle/revoke/new version/audit fail-closed/owner
  isolation, Mind update/conflict/journal filters/cursor, Prompt Studio versions/
  review/activate/diff/rollback with sentinel presence in synthetic provider
  requests and restored behavior after rollback, Skill lifecycle/Lab
  pass/fail/repeatability/denials/no-auto-apply/no raw inline storage, Host
  restart persistence (session, mind, journal, active prompt still reaching chat,
  plugins/skills/lab), secret/prompt sentinel scans, and Playwright desktop
  (1440x900/1024x768) and mobile (390x844/320x640) light/dark/reduced-motion/
  zh-CN matrix with 36 screenshots under `tests/contracts/SW-0071/screenshots/`.
- `node scripts/quality.mjs`: **passed** (`[quality] all checks passed`, 51 pinned
  files, 35 locale sections).
- `node tests/contracts/SW-0056/runner.mjs` with `PG_BIN`: **passed** (17-migration
  catalog, adoption, retention, reconciliation).
- `node tests/contracts/SW-0057/runner.mjs` with `PG_BIN`: **passed** (unit
  checks plus integration phases incl. 17-migration count, management/audit/
  readiness/rate-limit checks).
- `node tests/contracts/SW-0017/runner.mjs` with `PG_BIN`: **passed** (migration
  upgrade/seed/restart phases; default chat/system prompt behavior unchanged).
- `node tests/contracts/SW-0075/runner.mjs` with `PG_BIN`: **passed** (all
  backend + UI phases; 15 SW-0075 desktop screenshots were intentionally refreshed
  for the owner sidebar nav additions, no mobile/other baseline touched).
- `dotnet run --project tests/contracts/SW-0022/MindChecks.csproj -c Release`:
  **passed** (5 groups; MindRuntime compatibility preserved).
- SW-0056/SW-0057 expected migration counts and strings updated from 16 to 17.
- A final `node scripts/quality.mjs` and `node tests/contracts/SW-0071/runner.mjs`
  were re-run after the last code cleanup and both **passed**.

### Not Run / limitations

- SW-0070/SW-0058/SW-0062/SW-0063/SW-0064/SW-0065 browser/backend reruns are
  **Not Run** by this subagent (assertions were inspected; owner-shell screenshot
  baselines may need intentional nav refresh when those runners are rerun because
  the desktop sidebar and mobile overflow menu gained entries; SW-0071 and
  SW-0075 baselines were refreshed for the intentional nav additions, existing
  SW-0062/0063/0064/0065 baseline files were not modified by this slice).
- Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
  reader/high-contrast/200% zoom, Docker/SW-0032, live/paid provider calls and
  release packaging are Not Run.
- Known limits by design: plugin runtime execution/sandbox/signatures/capability
  authorization remain unimplemented/gated (metadata-only); Prompt activation is
  supplemental and cannot replace Constitution/policy; Lab checks are deterministic
  pattern/bounds checks, not semantic safety certification; confirmation forms use
  inline alertdialog regions because no beUI Dialog/Textarea is vendored.
