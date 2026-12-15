# Database Schema

Status: current for software release candidate `0.1.0-rc.1` (2026-12-15) on local `main`. Tracked SQL migration catalog has 18 forward-only versions: `18:communication-workspace-radar` (`communication_policy`, `communication_evaluation`, `communication_receipt`, `local_notification`, `workspace_root`, `workspace_grant`, `radar_topic` source/search/version additions and `communication`/`workspace` audit categories), after `17:plugins-studios`, `16:tool-memory-autonomy`, `15:cognitive-motivation`, `14:autonomy-settings`, `13:chat-images`, `12:host-audit`, and versions 1–11; EF migrations and merged SW-0037 completion-draft table are preserved. SW-0073 added no schema migration.

Owner: `Sereinwhile.Persistence`, through `AgentControlDbContext`. Source of truth:

- `src/Sereinwhile.Persistence/AgentControlDbContext.cs` (mapping, constraints, indexes)
- `src/Sereinwhile.Persistence/Rows.cs` (CLR types and nullability)
- `src/Sereinwhile.Persistence/Migrations/*.cs`, including `AgentControlDbContextModelSnapshot.cs`
- `src/Sereinwhile.Persistence/AgentControlStore.cs` and `AgentControlDbContextFactory.cs` (migration-history pinning)

This document describes the schema the migrations actually create. If this document and the code disagree, the code wins.

## 1. Scope and ownership

- One PostgreSQL database per Host deployment. The control plane, the budget ledger and chat share that database and one EF Core model.
- All application tables live in schema `sereinwhile`. EF Core migrations create the schema (`InitialAgentControlPlane` calls `EnsureSchema`).
- EF migration history is pinned to `public."__EFMigrationsHistory"` by `MigrationsHistoryTable("__EFMigrationsHistory", "public")` in `AgentControlStore` and `AgentControlDbContextFactory`. It is the only object the context expects outside `sereinwhile`.
- `AgentControlDbContext` is the only relational writer (ADR-0006). No other adapter writes these tables.
- Thirteen EF-managed tables exist (including `chat_completion_draft` from SW-0037) and are tracked in `public."__EFMigrationsHistory"` as before. SW-0056 adds a tracked ordered SQL migration runner (`Sereinwhile.Schema`) that records SQL-managed schemas in `sereinwhile.schema_migration`: owner auth (SW-0055 `0002-owner-auth.sql`), memory, profile, world, tasks, evolution, Radar, cognition, outbox, inbox and scheduler (SW-0012 `0001-scheduler.sql`); SW-0057 appends version 12 `host-audit` (`0003-host-audit.sql`), SW-0061 appends version 13 `chat-images` (`0004-chat-images.sql`), SW-0070 appends version 14 `autonomy-settings` (`0005-autonomy-settings.sql`) and version 15 `cognitive-motivation` (`0006-cognitive-motivation.sql`), SW-0075 appends version 16 `tool-memory-autonomy` (`0007-tool-memory.sql`), SW-0071 appends version 17 `plugins-studios` (`0008-studios-plugins.sql`), and SW-0072 appends version 18 `communication-workspace-radar` (`0009-communication-workspace-radar.sql`). The Host startup and Admin migration commands apply EF migrations first and then this ordered catalog. The individual embedded schema `ApplyAsync` methods remain usable by existing fixtures/tests; they are not the Host startup path. No outbox, projection, event, scheduler, owner-auth, host-audit, chat-image, tool-run or memory-extraction table is part of the EF model.
- The ownership/tenant key is `owner_user_id` (text) on every table except `budget_usage_receipt`, which is scoped only through its `reservation_id`. There is no separate `tenant` table. Agent scope is the pair `(owner_user_id, agent_id)`; conversation scope is `(owner_user_id, agent_id, conversation_id)`.
- Enum-like values are stored as text and constrained by `CHECK` constraints. Timestamps are `timestamp with time zone` (`timestamptz`) and are written as UTC.
- Column type shorthand below: `text`, `uuid`, `bigint`, `integer`, `boolean`, `timestamptz`, `varchar(n)`.

## 2. Table catalogue

### Summary

| Purpose | Tables | Primary key |
| --- | --- | --- |
| Migration metadata (SW-0056) | `schema_migration` | version |
| Owner auth (SW-0055, SQL-managed) | `owner_credential`, `owner_session` | owner user id; session token hash |
| Host audit (SW-0057, SQL-managed) | `host_audit_event` | audit id |
| Per-Agent autonomy (SW-0070/0075, SQL-managed) | `agent_autonomy_setting` | owner/Agent |
| Cognitive motivation (SW-0070, SQL-managed) | `cognitive_motivation` | owner/Agent |
| Tool-call runs (SW-0075, SQL-managed) | `tool_call_run` | owner/Agent/run |
| Memory extraction cycles (SW-0075, SQL-managed) | `memory_extraction_cycle` | owner/Agent/cycle |
| Memory extraction candidates (SW-0075, SQL-managed) | `memory_extraction_candidate` | owner/Agent/candidate |
| Plugin manifests (SW-0071, SQL-managed) | `plugin_record` | owner/plugin id/version |
| Mind state (SW-0071, SQL-managed) | `mind_snapshot` | owner/Agent |
| Journal (SW-0071, SQL-managed) | `mind_journal_entry` | owner/Agent/entry |
| Prompt Studio (SW-0071, SQL-managed) | `prompt_version` | owner/Agent/name/version |
| Skill Studio (SW-0071, SQL-managed) | `skill_record` | owner/Agent/name/version |
| Lab evaluations (SW-0071, SQL-managed) | `lab_evaluation_run` | owner/Agent/run |
| Communication policy (SW-0072, SQL-managed) | `communication_policy` | owner/Agent |
| Communication evaluations (SW-0072, SQL-managed) | `communication_evaluation` | owner/Agent/evaluation |
| Communication receipts (SW-0072, SQL-managed) | `communication_receipt` | owner/Agent/receipt |
| Local notifications (SW-0072, SQL-managed) | `local_notification` | owner/Agent/notification; unique message/dedupe per owner/Agent |
| Workspace roots (SW-0072, SQL-managed) | `workspace_root` | owner/workspace id |
| Workspace grants (SW-0072, SQL-managed) | `workspace_grant` | owner/Agent/grant |
| Control plane | `agent_instance`, `agent_grant`, `agent_budget_allocation`, `agent_command_receipt`, `agent_audit_event` | composite keys, except audit |
| Budget ledger | `budget_partition`, `budget_reservation`, `budget_usage_receipt` | partition composite, reservation id, receipt = reservation id |
| Chat | `conversation`, `chat_message`, `chat_message_source`, `chat_turn` | composite, except turn |
| Chat images (SW-0061, SQL-managed) | `chat_message_image` | owner/Agent/conversation/message/image id |
| Completion recovery (SW-0037) | `chat_completion_draft` | turn id |
| Scheduler | `scheduler_agent`, `scheduler_wake`, `scheduler_checkpoint` | composite; checkpoint and budget use owner/Agent keys |
| Memory adapter | `memory_fact`, `memory_derived_from` | fact composite; derived composite with FK |
| Task adapter | `task`, `task_step`, `task_checkpoint`, `task_approval` | task id; children composite with FK |
| World adapter | `world_claim`, `world_derived_from` | scope+claim composite; derived composite with FK |
| Profile adapter | `profile_persona`, `profile_fact`, `profile_plugin` | owner/Agent keys |
| Radar adapter | `radar_topic`, `radar_discovery` | owner/Agent/topic (and discovery) |
| Evolution adapter | `evolution_proposal`, `evolution_experiment` | owner/Agent keys; experiment FK to proposal |

Dependency order: `agent_instance` -> `agent_budget_allocation` -> `budget_partition` -> `budget_reservation` -> `budget_usage_receipt`; `agent_instance` -> `conversation` -> `chat_message` -> `chat_message_source` and `chat_message_image`; `conversation` -> `chat_turn`. The completion draft cascades from `chat_turn`.

Every table except `budget_usage_receipt` carries `owner_user_id`. Where it is part of the primary key it is shown as the first key column. `budget_reservation`, `budget_usage_receipt` and `chat_turn` have single-column primary keys; `budget_reservation` and `chat_turn` still carry `owner_user_id` and are scoped by their composite foreign key, while `budget_usage_receipt` is reachable only through `reservation_id`.

### 2.0 Tracked SQL migration metadata (SW-0056)

#### `sereinwhile.schema_migration`

Purpose: ordered tracking record for every SQL-managed Host schema migration. EF migrations stay in `public."__EFMigrationsHistory"`.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `version` | integer | no | primary key; catalog order 1-18 |
| `name` | text | no | unique, bounded migration name |
| `checksum` | text | no | 64-hex SHA-256 of the embedded SQL normalized to LF |
| `applied_at` | timestamptz | no | UTC time the migration was recorded |

- Catalog order: `1:owner-auth`, `2:memory`, `3:profile`, `4:world`, `5:tasks`, `6:evolution`, `7:radar`, `8:cognition`, `9:outbox`, `10:inbox`, `11:scheduler`, `12:host-audit`, `13:chat-images`, `14:autonomy-settings`, `15:cognitive-motivation`, `16:tool-memory-autonomy`, `17:plugins-studios`, `18:communication-workspace-radar`.
- The runner serializes concurrent starters with a PostgreSQL session advisory lock. Existing rows are verified by version, name and checksum; unknown/newer rows, name/checksum mismatches, missing lower versions before a recorded later version, duplicate/out-of-order plans and failed scripts all fail closed. A failed script writes no record and its own `BEGIN/COMMIT` rolls back its DDL.
- An already-populated volume without `schema_migration` (previous Host/Admin startup) is adopted safely: each idempotent embedded script runs once, existing tables/data are left intact (`IF NOT EXISTS` only), then the rows are recorded. Existing EF chat migrations are not rewritten and their history is not modified.

### 2.0a Owner auth tables (SW-0055)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0002-owner-auth.sql` through `OwnerAuthSchema.ApplyAsync` and tracked as migration `1:owner-auth` in the Host/Admin catalog. It does not alter any EF-managed table, so existing volumes keep all Agent/chat data.

#### `sereinwhile.owner_credential`

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | primary key |
| `credential_hash` | text | no | `pbkdf2-sha256$600000$<salt>$<hash>`; never the plaintext |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

#### `sereinwhile.owner_session`

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `token_hash` | text | no | primary key; SHA-256 hex of the random session token |
| `owner_user_id` | text | no | FK to `owner_credential` with cascade delete |
| `created_at` | timestamptz | no | |
| `expires_at` | timestamptz | no | must be after `created_at`; default lifetime 7 days |

The one-time setup code is never persisted; it exists only in Host memory until consumed/expired/locked. No table stores the plaintext owner credential, session token or setup code.

### 2.0b Host audit table (SW-0057)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0003-host-audit.sql` through `HostAuditSchema.ApplyAsync` and tracked as migration `12:host-audit` in the Host/Admin catalog. It does not alter any EF-managed table.

#### `sereinwhile.host_audit_event`

Purpose: durable owner-scoped host audit for management mutations, tool executions, Radar topic changes and auth setup/login/logout outcomes. Bounded identifiers/labels only; never stores credentials, tokens, cookies, provider secrets/endpoints/key names, prompts, reasoning, tool arguments or results.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `audit_id` | text | no | primary key; opaque `audit-<guid>` |
| `owner_user_id` | text | no | owner scope |
| `agent_id` | uuid | yes | optional Agent scope |
| `occurred_at` | timestamptz | no | UTC |
| `category` | text | no | `management`, `tool`, `radar`, `auth` |
| `action` | text | no | bounded 1-128 action name |
| `target_kind` | text | yes | bounded 1-64 target kind |
| `target_id` | text | yes | bounded 1-256 target id (Agent/topic/tool/session id) |
| `resource_prefix` | text | yes | bounded 1-512 grant resource prefix, never full resource |
| `tool_class` | text | yes | `ReadOnly`, `Mutating`, `External` |
| `outcome` | text | no | bounded 1-128 (`Pending`, `Succeeded`, `Replayed`, `Failed`, `ToolError`) |
| `error_code` | text | yes | bounded 1-128 typed error code |

- Primary key: `audit_id`. Index: `(owner_user_id, occurred_at DESC, audit_id DESC)` for owner-scoped pagination.
- Management mutations pre-insert a `Pending` row before the control-plane write and update its outcome afterward; an unavailable audit store fails closed with 503 `AuditUnavailable`. Auth/tool/radar audit rows are append-only best effort.
- `SW-0056` retention does not delete `host_audit_event`; future retention/export policy must keep audit metadata bounded and owner-scoped.

### 2.0c Chat image table (SW-0061)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0004-chat-images.sql` through `ChatImageSchema.ApplyAsync` and tracked as migration `13:chat-images` in the Host/Admin catalog. It does not alter any EF-managed table, so existing volumes keep all chat data.

#### `sereinwhile.chat_message_image`

Purpose: durable decoded user-message image bytes ordered within one persisted user message, scoped by owner, Agent, conversation and message. Bounded to validated PNG/JPEG/WebP/GIF inputs with a hard decoded byte cap.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | owner scope |
| `agent_id` | uuid | no | Agent scope |
| `conversation_id` | uuid | no | conversation scope |
| `message_id` | uuid | no | user message id |
| `image_id` | uuid | no | opaque persisted image id |
| `ordinal` | integer | no | 0-3 display/provider order |
| `media_type` | text | no | `image/png`, `image/jpeg`, `image/webp`, `image/gif` |
| `byte_length` | integer | no | 1-1,500,000; must equal `octet_length(data)` |
| `sha256` | text | no | 64-hex SHA-256 used for idempotency payload binding; not exposed by API |
| `data` | bytea | no | decoded image bytes |

- Primary key: `(owner_user_id, agent_id, conversation_id, message_id, image_id)`.
- Unique: `(owner_user_id, agent_id, conversation_id, message_id, ordinal)` for stable order.
- Foreign key: `(owner_user_id, agent_id, conversation_id, message_id)` -> `chat_message` (`ON DELETE CASCADE`).
- Checks: ordinal 0-3, media type allowlist, byte length/octet length equality and 1-1,500,000 bound, 64-char hash.
- Conversation reads return only metadata (`imageId`, `mediaType`, `byteLength`) from this table; bytes are fetched through the owner/Agent-scoped image endpoint. Raw base64 is never stored.

### 2.0d Per-Agent autonomy settings table (SW-0070)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0005-autonomy-settings.sql` and tracked as migration `14:autonomy-settings`. It alters no EF table; an absent row means all autonomy is off (version 0), and every boolean defaults to false.

#### `sereinwhile.agent_autonomy_setting`

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | owner scope |
| `agent_id` | uuid | no | Agent scope; composite PK `(owner_user_id, agent_id)` |
| `dreaming` | boolean | no | default false |
| `cognitive` | boolean | no | default false; deterministic rule-based loop |
| `model_cognition` | boolean | no | default false; opt-in model-driven cycle |
| `radar` | boolean | no | default false |
| `world_watch` | boolean | no | default false |
| `tool_calling` | boolean | no | added by migration 16; default false; requires model cognition and Host `SEREINWHILE_TOOL_CALLING=1` |
| `memory_extraction` | boolean | no | added by migration 16; default false; requires Host memory extraction interval env |
| `version` | bigint | no | optimistic version, starts at 1 for a persisted row (`>= 1`) |
| `created_at` | timestamptz | no | first save time |
| `updated_at` | timestamptz | no | latest save time (`updated_at >= created_at`) |

- FK: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Rows are written only by the owner-authenticated autonomy PUT path after required audit begins; paused/revoked Agents may still store settings. All loops additionally require Host env opt-in and Agent `Available`.

### 2.0e Cognitive motivation table (SW-0070)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0006-cognitive-motivation.sql` and tracked as migration `15:cognitive-motivation`. Stores only bounded drive parameters/counters for the opt-in model cognition cycle; no prompt, response, private reasoning or credential content is stored.

#### `sereinwhile.cognitive_motivation`

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | owner scope |
| `agent_id` | uuid | no | Agent scope; composite PK `(owner_user_id, agent_id)` |
| `version` | bigint | no | snapshot version (`>= 0`); incremented by load/advance/save |
| `updated_at` | timestamptz | no | last evaluation time |
| `drives` | jsonb | no | validated seven-drive `MotivationDriveState` array; checked `jsonb_typeof(drives) = 'array'` |
| `pending_reflections` | integer | no | durable pending reflection state, 0-64 |

- FK: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Verified satisfaction is applied only after a non-Rest action is committed by the cognitive kernel; Rest/malformed/failed cycles never fabricate satisfaction. `GET /api/agents/{agentId}/cognition` returns this pending count when a row exists.

### 2.0f Tool-calling and memory extraction tables (SW-0075)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0007-tool-memory.sql` and tracked as migration `16:tool-memory-autonomy`. Migration 16 also adds `tool_calling` and `memory_extraction` boolean columns (default false) to `agent_autonomy_setting`; old migrations are untouched.

#### `sereinwhile.tool_call_run`

Bounded tool-call run metadata for owner-triggered model tool runs. Stores no prompt, response, model reasoning, tool arguments or tool result content.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` / `agent_id` | text / uuid | no | owner/Agent composite scope |
| `run_id` | uuid | no | deterministic per owner/Agent/commandId; PK part |
| `command_id` | text | no | idempotency key, 1-128 chars, unique per owner/Agent |
| `task_id` | uuid | no | owned task bound to the run |
| `state` | text | no | `Running`, `Completed`, `AwaitingApproval`, `Failed` |
| `stop_reason` | text | yes | `Finished`, `MaxSteps`, `ApprovalRequired` |
| `error_code` | text | yes | typed failure code, 1-128 chars |
| `approval_id` | uuid | yes | created/attached approval for non-read-only proposals |
| `steps` | jsonb | no | bounded metadata array (<= 8 typed step records; no args/results) |
| `version` / `created_at` / `updated_at` | bigint / timestamptz | no | optimistic version and UTC times |

#### `sereinwhile.memory_extraction_cycle`

One bounded extraction attempt per completed assistant message, also recording zero-candidate/failure outcomes for dedupe. Stores provenance identifiers and model provider/model only.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` / `agent_id` | text / uuid | no | owner/Agent scope |
| `cycle_id` | uuid | no | PK part |
| `conversation_id` / `turn_id` / `user_message_id` / `assistant_message_id` | uuid | no | chat provenance; unique per owner/Agent/assistant message |
| `model_provider` / `model_id` | text | no | 1-128 chars; no secret key name or endpoint |
| `status` / `error_code` / `candidate_count` | text / text / integer | no / yes / no | `Succeeded`/`Failed`, typed code, 0-5 candidates |
| `created_at` | timestamptz | no | UTC time |

#### `sereinwhile.memory_extraction_candidate`

Pending/reviewed candidate facts with chat provenance; never auto-committed to `memory_fact`/`profile_fact`.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` / `agent_id` / `candidate_id` | text / uuid / uuid | no | composite PK |
| `cycle_id` | uuid | no | FK to `memory_extraction_cycle` (cascade) |
| `subject` / `predicate` / `value` | text | no | bounded 1-256 / 1-256 / 1-2000 chars |
| `confidence` | double precision | no | 0-1 |
| `status` | text | no | `Pending`, `Accepted`, `Rejected` |
| `source_conversation_id` / `source_user_message_id` / `source_assistant_message_id` | uuid | no | provenance |
| `model_provider` / `model_id` | text | no | 1-128 chars |
| `created_at` / `reviewed_at` / `reviewed_by` | timestamptz / timestamptz / text | no / yes / yes | review provenance |
| `committed_memory_id` | uuid | yes | memory fact id written only by owner accept |

- All three tables cascade from `agent_instance`; `memory_extraction_candidate` also cascades from its cycle. Owner review accept commits through the existing memory store; conflict/duplicate returns 409 and leaves candidate `Pending`; reject marks `Rejected`; delete removes the candidate row. Host logs/audit/run/cycle storage exclude secrets and private reasoning.

### 2.0g Plugin, Mind/Journal, Prompt Studio, Skill Studio and Lab tables (SW-0071)

Created by the idempotent embedded SQL `src/Sereinwhile.Persistence/Sql/0008-studios-plugins.sql` and tracked as migration `17:plugins-studios`. Old migrations are untouched. Plugin records are owner-scoped; Mind/Journal, Prompt Studio, Skill Studio and Lab runs are owner/Agent-scoped with `ON DELETE CASCADE` to `agent_instance` where applicable. No plugin code or executable is loaded; no raw inline Lab fixture content is stored.

#### `sereinwhile.plugin_record`

Owner-scoped metadata-only plugin manifest versions and lifecycle state.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `plugin_id`, `plugin_version` | text | no | composite PK; plugin id slug <=64, version <=64 |
| `name`, `description`, `publisher`, `protocol_version`, `license` | text | no | bounded 1-128 / 1-2000 / 1-128 / 1-64 / 1-64 chars |
| `capabilities`, `permissions` | jsonb | no | arrays <=16 entries; metadata only, never grants or code execution |
| `entrypoint` | text | yes | 1-256 safe relative metadata label; no executable extensions; never resolved or run |
| `manifest`, `manifest_hash` | jsonb / text | no | canonical manifest object <=16 KB and 64-hex SHA-256 |
| `status` | text | no | `Quarantined`, `Reviewed`, `Rejected`, `Enabled`, `Disabled`, `Revoked` |
| `revision`, `created_at`, `updated_at` | bigint / timestamptz | no | optimistic revision starts 1; `updated_at >= created_at` |
| `reviewed_at`, `reviewed_by` | timestamptz / text | yes | owner review provenance |

- Unique partial index `(owner_user_id, plugin_id) WHERE status = 'Enabled'` allows at most one enabled version per plugin id; enabling a newer version disables the older enabled version in the same transaction. Revoked is terminal for that version; a new version may be registered/reviewed.

#### `sereinwhile.mind_snapshot`

Owner/Agent current working-state snapshot (single row per scope).

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `agent_id` | text / uuid | no | composite PK; FK to `agent_instance` cascade |
| `version` | bigint | no | >=1 optimistic version |
| `values` | jsonb | no | object <=32 KB; app bounds <=32 entries, keys <=128, values <=4096 |
| `updated_at` | timestamptz | no | UTC |

#### `sereinwhile.mind_journal_entry`

Owner/Agent private/shared journal entries.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `agent_id`, `entry_id` | text / uuid / uuid | no | composite PK; FK to `agent_instance` cascade |
| `kind` | text | no | `Note`, `Reflection`, `Observation`, `Decision` |
| `source` | text | no | safe label 1-64 chars |
| `content` | text | no | 1-8000 chars |
| `tags`, `evidence_refs` | jsonb | no | arrays <=16 / <=8 string entries |
| `visibility` | text | no | `Private`, `Shared` |
| `created_at` | timestamptz | no | UTC; index `(owner, agent, created_at DESC, entry_id DESC)` |

#### `sereinwhile.prompt_version`

Owner/Agent Prompt Studio versions (English runtime prompts only).

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `agent_id`, `prompt_name`, `version` | text / uuid / text / integer | no | composite PK; FK to `agent_instance` cascade; version 1-10000 |
| `prompt_id` | uuid | no | stable prompt family id |
| `content`, `content_hash` | text | no | 1-4000 chars; 64-hex SHA-256 |
| `status` | text | no | `Draft`, `Reviewed`, `Active`, `Superseded` |
| `created_by`, `reviewed_by` | text | no / yes | bounded owner ids |
| `created_at`, `reviewed_at`, `activated_at` | timestamptz | no / yes / yes | UTC |

- Unique partial index `(owner_user_id, agent_id, prompt_name) WHERE status = 'Active'` enforces at most one active version per prompt name. Rollback inserts a new active version; history is preserved.

#### `sereinwhile.skill_record`

Owner/Agent text-only skill versions.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `agent_id`, `skill_name`, `skill_version` | text / uuid / text / integer | no | composite PK; FK to `agent_instance` cascade; version 1-10000 |
| `description`, `content`, `content_hash` | text | no | 1-500 / 1-8000 chars; 64-hex SHA-256 |
| `declared_capabilities` | jsonb | no | array <=16; metadata only, never grants capabilities |
| `license`, `source_label` | text | no | 1-64 / 1-128 chars |
| `status` | text | no | `Quarantined`, `Reviewed`, `Rejected`, `Active`, `Disabled`, `Revoked` |
| `created_by`, `reviewed_by` | text | no / yes | bounded owner ids |
| `created_at`, `reviewed_at`, `activated_at`, `updated_at` | timestamptz | no / yes / yes / no | UTC; `updated_at >= created_at` |

- Unique partial index `(owner_user_id, agent_id, skill_name) WHERE status = 'Active'` enforces one active version per skill name; activation disables an older active version. Revoked is terminal for that version.

#### `sereinwhile.lab_evaluation_run`

Durable deterministic Lab evaluation results. Stores only hashes, checks and typed outcome, never raw target/inline content.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id`, `agent_id`, `run_id` | text / uuid / uuid | no | composite PK; FK to `agent_instance` cascade |
| `target_type` | text | no | `Prompt`, `Skill`, `Proposal`, `Inline` |
| `target_name`, `target_version`, `target_id` | text / integer / uuid | yes | optional target reference bounded by type |
| `content_hash`, `input_hash`, `result_hash` | text | no | 64-hex SHA-256; result hash deterministic across repeats |
| `checks` | jsonb | no | array <=16 `{id, passed, detail}` checks (currently six) |
| `passed`, `status` | boolean / text | no | `Passed`/`Failed` consistent with `passed` |
| `evaluator_version`, `created_at` | text / timestamptz | no | `deterministic-lab-v1`; UTC; index owner/Agent/time |

### 2.0h Communication, Radar additions and workspace tables (SW-0072)

Created by the forward-only embedded SQL `src/Sereinwhile.Persistence/Sql/0009-communication-workspace-radar.sql` and tracked as migration `18:communication-workspace-radar`. Old migrations are untouched. Audit category check adds `communication` and `workspace`. No OS popup, external channel, secret, prompt, private reasoning or absolute workspace root path is stored by these tables.

#### `sereinwhile.communication_policy`

Owner/Agent proactive policy; absent row means default off (`version 0`). Columns: `owner_user_id`/`agent_id` composite PK with FK to `agent_instance` cascade; `proactive_enabled` default false; `time_zone` (1-128); nullable paired `quiet_start`/`quiet_end` `HH:mm` (must both be present and differ); `daily_limit` 0-100 default 3; `minimum_interval_minutes` 0-10080 default 60; `minimum_value` 0-1 default 0.55; `allowed_channels` jsonb 1-16 entries default `["local-inbox"]`; `muted_topics` jsonb <=64; optimistic `version` >=1; `created_at`/`updated_at` with `updated_at >= created_at`.

#### `sereinwhile.communication_evaluation`

Durable bounded evaluation log: owner/Agent/evaluation id PK, `message_id`, `dedupe_key` (1-256), `decision` `Send|Defer|Digest|Inbox|Suppress`, `value` 0-1, `reason` 1-128, nullable `defer_until` (required only for Defer), `policy_version` >=0, bounded `message_json` object <=32 KB, `evaluated_at`; owner/Agent indexes by time/message/dedupe; FK to `agent_instance` cascade. Messages include bounded title/body/evidence metadata only (owner-scoped); no external delivery side effect.

#### `sereinwhile.communication_receipt`

Delivery receipt: owner/Agent/receipt id PK, `message_id`, `channel` 1-64, `policy_version`, `status` `Delivered|Failed|Suppressed`, `attempts` 0-16, nullable `reason` 1-128, `at`; FK cascade to `agent_instance`. Only the explicit local channel records `Delivered` here.

#### `sereinwhile.local_notification`

Explicit `local-inbox` in-app notification: owner/Agent/notification id PK, unique `(owner, agent, message_id)` and `(owner, agent, dedupe_key)`, `receipt_id` FK to `communication_receipt` cascade, `channel='local-inbox'`, `policy_version`, `kind` (InboxItemKind names), bounded `title`/`body`/`evidence_refs`/`topic`, `status` `Delivered|Read`, `created_at`, nullable `read_at`; owner/Agent cascade. No OS notification or focus operation exists.

#### `sereinwhile.radar_topic` additions

Migration 18 adds `allowed_source_ids` jsonb array <=32 default `[]`, `search_terms` jsonb array <=16 default `[]` and optimistic `version` bigint >=1 default 1; existing topics remain valid.

#### `sereinwhile.workspace_root`

Owner-registered workspace root: `(owner_user_id, workspace_id)` PK (`workspace_id` safe slug 1-64), `root_path` 1-1024 absolute path, `allowed_prefixes` jsonb 1-32, `allowed_operations` jsonb 1-3 (`Read|Write|Execute` values), `state` `Active|Locked|Offline` default Active, optimistic `version` >=1, `created_at`/`updated_at`, nullable `revoked_at`; `updated_at >= created_at`.

#### `sereinwhile.workspace_grant`

Owner/Agent revocable grant narrowing a root: `(owner_user_id, agent_id, grant_id)` PK, `workspace_id` FK to `workspace_root` (restrict delete), `relative_prefixes` jsonb 1-32, `operations` jsonb 1-3, `issued_at`, nullable `expires_at` (`expires_at > issued_at`), nullable `revoked_at`, optimistic `version` >=1; FK to `agent_instance` cascade; owner/Agent/workspace index. Paths are relative; no absolute root path is stored on grants.

### 2.1 Control plane

#### `sereinwhile.agent_instance`

Purpose: one registered Agent under one owner. Holds model routing names and the state/version guard.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | ownership key |
| `agent_id` | uuid | no | |
| `name` | text | no | |
| `status` | text | no | `Paused`, `Available`, `Revoked` |
| `version` | bigint | no | optimistic guard |
| `policy_version` | integer | no | |
| `model_provider` | text | no | provider name, not a credential |
| `model_id` | text | no | |
| `secret_key_name` | text | no | name/reference only, never the secret |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id)`.
- Foreign keys: none.
- Checks: `status IN ('Paused','Available','Revoked')`; `version >= 1`; `policy_version >= 1`.
- Indexes: primary key only.

#### `sereinwhile.agent_grant`

Purpose: capability/operation grant with scope, expiry, approval mode and revocation flag.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `grant_id` | text | no | |
| `capability` | text | no | |
| `operation` | text | no | |
| `purpose` | text | no | |
| `scope_kind` | text | no | `global`, `scope`, `exact`, `prefix` |
| `scope_id` | text | yes | |
| `scope_path` | text | yes | |
| `expires_at` | timestamptz | no | |
| `approval_mode` | text | no | `None`, `PerOperation`, `PreApproved` |
| `policy_version` | integer | no | |
| `revoked` | boolean | no | |
| `registered_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, grant_id)`.
- Foreign key: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Checks: `scope_kind` set above; `approval_mode` set above; `policy_version >= 1`.
- Indexes: primary key only. No uniqueness on `(owner, agent, capability, operation)`; the grant id is the identity.

#### `sereinwhile.agent_budget_allocation`

Purpose: configured per-category budget limit. The durable counters live in `budget_partition`, not here.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `category` | text | no | `UserInteraction`, `Background`, `Maintenance`, `AuthorizedTask` |
| `limit_units` | bigint | no | |

- Primary key: `(owner_user_id, agent_id, category)`.
- Foreign key: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Checks: category set above; `limit_units >= 0`.
- Indexes: primary key only.

#### `sereinwhile.agent_command_receipt`

Purpose: durable idempotency receipt for a control-plane command.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `command_id` | text | no | |
| `command_type` | text | no | |
| `payload_hash` | text | no | |
| `result_version` | bigint | no | |
| `recorded_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, command_id)`. This composite is the receipt key: a command id can repeat across owners and Agents but not within one Agent.
- Foreign key: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Checks: none.
- Indexes: primary key only.

#### `sereinwhile.agent_audit_event`

Purpose: append-only audit of control-plane actions and outcomes. No update/delete path is modelled.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `audit_id` | text | no | |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `occurred_at` | timestamptz | no | |
| `action` | text | no | |
| `outcome` | text | no | |
| `policy_error` | text | no | empty text when none |
| `version` | bigint | no | |
| `capability` | text | yes | |
| `operation` | text | yes | |
| `grant_id` | text | yes | |
| `request_id` | text | yes | |
| `amount_units` | bigint | no | |

- Primary key: `audit_id`. The id is an opaque string, not a database default.
- Foreign key: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Checks: none.
- Indexes: `(owner_user_id, agent_id, occurred_at)` for owner/Agent time queries.

### 2.2 Budget ledger

#### `sereinwhile.budget_partition`

Purpose: authoritative hard-budget partition counters. Counters survive restart and are not rebuilt from allocation.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `category` | text | no | same four categories |
| `limit_units` | bigint | no | |
| `settled_actual_units` | bigint | no | |
| `reserved_units` | bigint | no | |
| `version` | bigint | no | optimistic guard |

- Primary key: `(owner_user_id, agent_id, category)`.
- Foreign key: `(owner_user_id, agent_id, category)` -> `agent_budget_allocation` (`ON DELETE CASCADE`). One partition per allocation.
- Checks: category set above; `limit_units >= 0`; `settled_actual_units >= 0`; `reserved_units >= 0`; `settled_actual_units + reserved_units <= limit_units`; `version >= 1`.
- Indexes: primary key only.

#### `sereinwhile.budget_reservation`

Purpose: durable reservation that allows settlement after restart. Stores identifiers, usage, prices and state; never a prompt body, credential or approval secret.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `reservation_id` | text | no | |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `category` | text | no | |
| `authorization_ticket_id` | text | no | reference only |
| `grant_id` | text | no | reference only, not an FK |
| `request_id` | text | no | |
| `capability` | text | no | |
| `operation` | text | no | |
| `purpose` | text | no | |
| `scope_kind` | text | no | `global`, `scope`, `exact`, `prefix` |
| `scope_id` | text | yes | |
| `scope_path` | text | yes | |
| `approval_mode` | text | no | `None`, `PerOperation`, `PreApproved` |
| `policy_version` | integer | no | |
| `reserved_units` | bigint | no | upper bound |
| `actual_units` | bigint | yes | set only when settled |
| `state` | text | no | `Active`, `Settled`, `Released`, `Expired` |
| `execution_started` | boolean | no | |
| `execution_started_at` | timestamptz | yes | |
| `permit_id` | text | yes | |
| `created_at` | timestamptz | no | |
| `expires_at` | timestamptz | no | |
| `settled_at` | timestamptz | yes | |
| `idempotency_key` | text | no | |
| `input_price_units_per_million_tokens` | bigint | yes | price snapshot |
| `output_price_units_per_million_tokens` | bigint | yes | price snapshot |

- Primary key: `reservation_id`.
- Foreign key: `(owner_user_id, agent_id, category)` -> `budget_partition` (`ON DELETE CASCADE`).
- Checks:
  - `category` and `scope_kind` and `approval_mode` value sets above; `policy_version >= 1`.
  - `reserved_units > 0`.
  - `actual_units IS NULL OR actual_units >= 0`.
  - `expires_at >= created_at`.
  - Started consistency: `execution_started` iff both `execution_started_at` and `permit_id` are non-null.
  - Settlement consistency: `state = 'Settled'` iff `actual_units` and `settled_at` are non-null. Non-settled rows must keep both null.
  - `state IN ('Active','Settled') OR NOT execution_started`: `Released` and `Expired` are allowed only before execution starts.
  - Price snapshot: both price columns are null, or both non-null, non-negative, and at least one is greater than zero.
- Indexes:
  - Unique `(owner_user_id, agent_id, category, idempotency_key)`: one reservation per key per partition.
  - Non-unique `(owner_user_id, agent_id, category)` for the partition/FK lookup.

#### `sereinwhile.budget_usage_receipt`

Purpose: provider-validated usage for a reservation, written before settlement. One row per reservation.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `reservation_id` | text | no | |
| `input_tokens` | integer | no | |
| `output_tokens` | integer | no | |
| `actual_units` | bigint | no | |
| `recorded_at` | timestamptz | no | |

- Primary key: `reservation_id`, which is also the foreign key. This enforces at most one receipt per reservation.
- Foreign key: `reservation_id` -> `budget_reservation` (`ON DELETE CASCADE`).
- Ownership: no `owner_user_id` column; owner/Agent scope comes from the reservation.
- Checks: `input_tokens >= 0`; `output_tokens >= 0`; `actual_units >= 0`.
- Indexes: primary key only.

### 2.3 Chat

#### `sereinwhile.conversation`

Purpose: one owner- and Agent-scoped conversation.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `conversation_id` | uuid | no | |
| `title` | varchar(120) | no | non-empty |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, conversation_id)`.
- Foreign key: `(owner_user_id, agent_id)` -> `agent_instance` (`ON DELETE CASCADE`).
- Checks: `char_length(title) > 0`. Maximum length is the column type, not a check.
- Indexes:
  - Unique `(owner_user_id, conversation_id)`: a conversation id resolves within one owner across Agents.
  - `(owner_user_id, agent_id, updated_at)` for the conversation list.

#### `sereinwhile.chat_message`

Purpose: user and assistant message content, plus display ordering.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `conversation_id` | uuid | no | |
| `message_id` | uuid | no | |
| `role` | text | no | `User`, `Assistant` |
| `content` | text | no | message body |
| `created_at` | timestamptz | no | |
| `sequence` | bigint | no | `GENERATED ALWAYS AS IDENTITY` |

- Primary key: `(owner_user_id, agent_id, conversation_id, message_id)`.
- Foreign key: `(owner_user_id, agent_id, conversation_id)` -> `conversation` (`ON DELETE CASCADE`).
- Checks: `role IN ('User','Assistant')`.
- Indexes: unique `(owner_user_id, conversation_id, sequence)`. The identity column gives a database-assigned order; the unique index makes it unambiguous per conversation.
- `content` has no database length limit.

#### `sereinwhile.chat_message_image`

Created by the SQL-managed migration `13:chat-images` (see section 2.0c). It stores decoded user image bytes and metadata keyed by the parent `chat_message` and cascades with it. It is not part of the EF model or EF migration history.

#### `sereinwhile.chat_message_source`

Purpose: optional source references attached to an assistant message, in ordinal order.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `conversation_id` | uuid | no | |
| `message_id` | uuid | no | |
| `ordinal` | integer | no | position |
| `title` | varchar(300) | no | |
| `url` | varchar(2048) | no | |
| `snippet` | varchar(500) | yes | |

- Primary key: `(owner_user_id, agent_id, conversation_id, message_id, ordinal)`.
- Foreign key: `(owner_user_id, agent_id, conversation_id, message_id)` -> `chat_message` (`ON DELETE CASCADE`).
- Checks: none. Length limits come from the column types.
- Indexes: primary key only (its prefix covers the FK).

#### `sereinwhile.chat_turn`

Purpose: one send attempt, its idempotency key, terminal status, durable budget linkage and final usage.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `turn_id` | uuid | no | |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `conversation_id` | uuid | no | |
| `idempotency_key` | varchar(128) | no | |
| `user_message_id` | uuid | no | application-checked, not an FK |
| `assistant_message_id` | uuid | yes | application-checked, not an FK |
| `status` | text | no | `Pending`, `Completed`, `Failed`, `Cancelled` |
| `error` | text | no | non-empty; `None` when no error |
| `reservation_id` | text | yes | application-checked, not an FK |
| `reservation_retained` | boolean | no | whether budget may still be held |
| `input_tokens` | integer | yes | |
| `output_tokens` | integer | yes | |
| `actual_units` | bigint | yes | |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

- Primary key: `turn_id`.
- Foreign key: `(owner_user_id, agent_id, conversation_id)` -> `conversation` (`ON DELETE CASCADE`).
- Checks:
  - `status` set above.
  - `char_length(error) > 0`; the column is never null and never empty.
  - Every non-null token/unit value is `>= 0`.
  - Completed consistency: `status = 'Completed'` iff `assistant_message_id`, `input_tokens`, `output_tokens` and `actual_units` are all non-null. Non-completed turns must keep `assistant_message_id` null; their token/unit columns may be null.
- Indexes:
  - Unique `(owner_user_id, conversation_id, idempotency_key)`.
  - `(owner_user_id, agent_id, conversation_id)` for the FK and Agent-scoped lookups.
  - `(owner_user_id, conversation_id, created_at)` for history and stale sweeps.
  - Partial unique `chat_turn_one_pending_uidx` on `(owner_user_id, conversation_id)` with `WHERE status = 'Pending'`: at most one Pending turn per owner and conversation. This is the durable serialization guard.

### 2.4 Scheduler (SW-0012, SQL-managed)

These three tables are created by `src/Sereinwhile.Scheduler/Sql/0001-scheduler.sql`
and tracked as migration `11:scheduler` by the Host/Admin catalog. They are not in
the EF model or its migration history.

#### `sereinwhile.scheduler_agent`

Purpose: scheduler-local pause flag and hard budget for one owner/Agent.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | ownership key |
| `agent_id` | uuid | no | |
| `available` | boolean | no | false blocks new leases |
| `budget_limit` | bigint | no | must be non-negative |
| `reserved_units` | bigint | no | held by active leases |
| `used_units` | bigint | no | settled scheduled work |
| `version` | bigint | no | optimistic guard |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id)`.
- Check: `reserved_units + used_units <= budget_limit`.
- This row is scheduler-local. A later adapter must synchronize pause and budget from SW-0013/SW-0031.

#### `sereinwhile.scheduler_wake`

Purpose: one due wake with an idempotent key, lease and reserved budget.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `task_id` | uuid | no | stable task/wake id |
| `task_key` | text | no | unique per owner/Agent |
| `due_at` | timestamptz | no | |
| `reason` | text | no | short reference |
| `state` | text | no | `Pending`, `Leased`, `Completed`, `Failed` |
| `lease_owner` | text | yes | required only while `Leased` |
| `lease_until` | timestamptz | yes | required only while `Leased` |
| `attempt` | integer | no | increments on each lease |
| `cost_units` | bigint | no | non-negative |
| `reserved_units` | bigint | no | at most `cost_units` |
| `version` | bigint | no | optimistic guard |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, task_id)`.
- Unique: `(owner_user_id, agent_id, task_key)`.
- Foreign key: `(owner_user_id, agent_id)` -> `scheduler_agent`.
- Checks: state enum; lease owner/until exactly present while `Leased`; `attempt >= 0`; `0 <= reserved_units <= cost_units`.
- Partial due index: `(owner_user_id, agent_id, due_at, task_id)` for `Pending`/`Leased`.

#### `sereinwhile.scheduler_checkpoint`

Purpose: opaque completed-work payload written in the completion transaction.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `task_id` | uuid | no | |
| `payload` | text | no | caller-owned; must not contain credentials |
| `version` | bigint | no | completion version |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, task_id)`.
- Foreign key to `scheduler_wake` with `ON DELETE CASCADE`.
- The scheduler never interprets or validates the payload beyond size.

### Memory adapter tables

These tables are created by
`src/Sereinwhile.Memory.Postgres/Sql/0001-memory.sql`; the Host applies the
embedded idempotent script at startup (`MemorySchema.ApplyAsync`) and the SW-0016
PostgreSQL runner applies the same file. They are not created by EF Core.

#### `sereinwhile.memory_fact`

Purpose: one durable memory fact with validity, provenance and lifecycle.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | first scope key |
| `agent_id` | uuid | no | second scope key |
| `memory_id` | uuid | no | caller-supplied deterministic id |
| `subject` | text | no | bounded by the adapter |
| `predicate` | text | no | bounded by the adapter |
| `value` | text | no | bounded by the adapter |
| `valid_from` | timestamptz | no | |
| `valid_until` | timestamptz | yes | must be after `valid_from` |
| `source_id` | text | no | provenance |
| `source_kind` | text | no | |
| `source_reference` | text | no | short reference, not a private body |
| `source_observed_at` | timestamptz | no | |
| `source_confidence` | double precision | no | `0..1` |
| `status` | text | no | `Active`, `Superseded`, `Deleted` |
| `excluded_until` | timestamptz | yes | temporary exclusion |
| `version` | bigint | no | optimistic version |
| `created_at` | timestamptz | no | |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, memory_id)`.
- Recall index: `(owner_user_id, agent_id, status, valid_from, valid_until)`.
- Conflict index: `(owner_user_id, agent_id, subject, predicate, status)`.
- The adapter serializes conflict checks per owner/Agent/subject/predicate with
  a transaction-scoped advisory lock.

#### `sereinwhile.memory_derived_from`

Purpose: provenance links from a derived fact to its source memory ids.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `memory_id` | uuid | no | derived fact |
| `derived_from` | uuid | no | source memory id |

- Primary key: `(owner_user_id, agent_id, memory_id, derived_from)`.
- Foreign key to `memory_fact` with `ON DELETE CASCADE`.
- Deletion uses a recursive CTE over this table to mark derived facts deleted.

### Task adapter tables

These tables are created by `src/Sereinwhile.Tasks.Postgres/Sql/0001-tasks.sql`.
The script is embedded and idempotent; the SW-0019 PostgreSQL runner applies it
and the fixture proves reapplication. They are not created by EF Core.

#### `sereinwhile.task`

Purpose: the mutable task aggregate root.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `task_id` | uuid | no | caller-supplied deterministic id |
| `owner_user_id` | text | no | owner scope |
| `agent_id` | uuid | no | Agent scope |
| `title` | text | no | bounded by the runtime |
| `deadline` | timestamptz | no | |
| `max_checkpoints` | integer | no | `1..64` |
| `state` | text | no | `Created`, `Running`, `Completed`, `Cancelled` |
| `next_step_index` | integer | no | next step to checkpoint |
| `updated_at` | timestamptz | no | |
| `version` | bigint | no | optimistic write guard |

- Primary key: `task_id`; lookup index `(owner_user_id, agent_id)`.
- Every transaction takes `pg_advisory_xact_lock(hashtextextended(task_id::text, 0))`
  before loading, so load-modify-save is serialized across connections.

#### `sereinwhile.task_step`

Purpose: the immutable ordered plan steps.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `task_id` | uuid | no | FK to `task`, cascade |
| `ordinal` | integer | no | 0-based order |
| `step_id` | text | no | unique within the plan |
| `description` | text | no | bounded |

- Primary key: `(task_id, ordinal)`.

#### `sereinwhile.task_checkpoint`

Purpose: bounded step outputs.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `task_id` | uuid | no | FK to `task`, cascade |
| `ordinal` | integer | no | 0-based order |
| `step_id` | text | no | |
| `output` | text | no | at most 4,096 characters |
| `at` | timestamptz | no | |

- Primary key: `(task_id, ordinal)`.

#### `sereinwhile.task_approval`

Purpose: exact-scope approval cards and their one-way decision.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `approval_id` | uuid | no | |
| `task_id` | uuid | no | FK to `task`, cascade |
| `tool_name` | text | no | |
| `resource` | text | no | normalized relative resource |
| `tool_class` | text | no | `ReadOnly`, `Mutating`, `External` |
| `reason` | text | no | at most 512 characters |
| `created_at` | timestamptz | no | |
| `expires_at` | timestamptz | no | |
| `state` | text | no | `Pending`, `Approved`, `Rejected`, `Revoked` |
| `decided_by` | text | yes | actor, not a credential |
| `decided_at` | timestamptz | yes | |

- Primary key: `approval_id`; lookup index `(task_id, state)`.
- The adapter replaces the aggregate's child rows inside the same transaction as
  the task row, so checkpoint and approval writes cannot diverge from the state.
- SW-0064 adds no task schema migration: bounded owner/Agent list queries
  (`WHERE owner_user_id = @owner AND agent_id = @agent ORDER BY updated_at DESC,
  task_id LIMIT @limit`, max 50) use the existing `task_owner_idx`; detail/list
  responses assemble plans, checkpoints and approval cards from these tables.
- `ToolGrant` rows remain in `sereinwhile.tool_grant` (bounded owner/Agent
  scoped list/issue/revoke); Inbox read lifecycle remains in
  `sereinwhile.inbox_item` (`Queued`/`Deferred`/`Delivered`/`Read`/`Suppressed`),
  unchanged by SW-0064.
- SW-0065 adds no schema migration: bounded Radar topic/discovery reads use the
  existing `radar_topic`/`radar_discovery` tables; World project discovery lists
  distinct `project_id` from `world_claim` for the owner/Agent scope (up to 100,
  ordered by project id); Evolution proposal/experiment lists read
  `evolution_proposal`/`evolution_experiment` for the owner/Agent scope
  (`ORDER BY updated_at DESC, id DESC LIMIT @limit`, 1–100, default 50). All
  writes remain on the existing adapter transactions, locks and constraints.

### World adapter tables

These tables are created by
`src/Sereinwhile.WorldModel.Postgres/Sql/0001-world.sql`. The script is embedded
and idempotent; the SW-0020 PostgreSQL runner applies it and the fixture proves
reapplication. They are not created by EF Core.

#### `sereinwhile.world_claim`

Purpose: one temporal claim with provenance and lifecycle.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | first scope key |
| `agent_id` | uuid | no | second scope key |
| `project_id` | text | no | third scope key |
| `claim_id` | uuid | no | caller-supplied deterministic id |
| `subject` | text | no | bounded by the adapter |
| `predicate` | text | no | bounded by the adapter |
| `value` | text | no | bounded by the adapter |
| `valid_from` | timestamptz | no | |
| `valid_until` | timestamptz | yes | must be after `valid_from` |
| `source_kind` | text | no | provenance |
| `source_reference` | text | no | short reference, not a private body |
| `source_hash` | text | no | content evidence |
| `source_observed_at` | timestamptz | no | |
| `status` | text | no | `Active`, `Superseded`, `Deleted` |
| `version` | bigint | no | optimistic/version history |
| `created_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, project_id, claim_id)`.
- Recall index: `(owner_user_id, agent_id, project_id, status, valid_from, valid_until)`.
- Conflict index: `(owner_user_id, agent_id, project_id, subject, predicate, status)`.
- Remember, supersede and delete serialize per project scope with an advisory lock.
- Supersession and deletion lock the root row `FOR UPDATE`.

#### `sereinwhile.world_derived_from`

Purpose: provenance links from a derived claim to its source claims.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `project_id` | text | no | |
| `claim_id` | uuid | no | derived claim |
| `derived_from` | uuid | no | source claim id |

- Primary key: `(owner_user_id, agent_id, project_id, claim_id, derived_from)`.
- Foreign keys to `world_claim` for both the child and the `derived_from`
  parent, with `ON DELETE CASCADE`; the adapter also rejects a missing,
  out-of-scope or deleted parent before insertion.
- Deletion uses a recursive CTE over this table to mark derived claims deleted.

### Profile adapter tables

These tables are created by
`src/Sereinwhile.Profile.Postgres/Sql/0001-profile.sql`. The script is embedded
and idempotent; the SW-0021 PostgreSQL runner applies it and the fixture proves
reapplication. They are not created by EF Core.

#### `sereinwhile.profile_persona`

Purpose: the active style-only persona for one owner/Agent.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `persona_id` | uuid | no | |
| `name` | text | no | bounded by the adapter |
| `tone` | text | no | bounded by the adapter |
| `instructions` | text[] | no | at most 32 entries |
| `requested_permissions` | text[] | no | must be a subset of owner permissions |
| `approved_by` | text | no | actor reference, not a credential |
| `activated_at` | timestamptz | no | |
| `version` | bigint | no | matches the runtime and restarts at 1 on replacement |

- Primary key: `(owner_user_id, agent_id)`.

#### `sereinwhile.profile_fact`

Purpose: versioned scoped profile facts.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `fact_key` | text | no | bounded by the adapter |
| `value` | text | no | at most 2,000 characters |
| `source` | text | no | short source label |
| `updated_at` | timestamptz | no | |
| `version` | bigint | no | incremented by the atomic upsert |

- Primary key: `(owner_user_id, agent_id, fact_key)`.

#### `sereinwhile.profile_plugin`

Purpose: reviewed plugin installation and its one-way lifecycle.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `plugin_id` | uuid | no | |
| `plugin_version` | text | no | manifest version |
| `content_hash` | text | no | 64-hex approved artifact hash |
| `protocol_version` | text | no | allowed protocol version |
| `capabilities` | text[] | no | owner-approved and manifest-declared |
| `state` | text | no | `Installed`, `Enabled`, `Disabled`, `Revoked` |
| `updated_at` | timestamptz | no | |
| `revision` | bigint | no | incremented by each transition |

- Primary key: `(owner_user_id, agent_id, plugin_id)`.
- State transitions lock the row `FOR UPDATE`; revocation is one-way and
  idempotent.

### Radar adapter table

This table is created by
`src/Sereinwhile.Exploration.Postgres/Sql/0001-radar.sql`. The script is embedded
and idempotent; the SW-0014 PostgreSQL runner applies it and the fixture proves
reapplication. It is not created by EF Core.

#### `sereinwhile.radar_discovery`

Purpose: the durable discovery projection from a Radar run.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `topic_id` | uuid | no | |
| `discovery_id` | uuid | no | caller-supplied deterministic id |
| `url` | text | no | HTTPS public URL |
| `title` | text | no | bounded by the adapter |
| `content_hash` | text | no | 64-hex SHA-256 evidence |
| `published_at` | timestamptz | no | |
| `observed_at` | timestamptz | no | |
| `confidence` | double precision | no | `0..1` |
| `source_class` | text | no | source class from the run |

- Primary key: `(owner_user_id, agent_id, topic_id, discovery_id)`.
- Unique `(owner_user_id, agent_id, topic_id, url)` for URL dedupe.
- Listing index: `(owner_user_id, agent_id, topic_id, published_at, discovery_id)`.
- A run's rows are inserted in one transaction; a replayed id or URL is skipped.

### Evolution adapter tables

These tables are created by
`src/Sereinwhile.Evolution.Postgres/Sql/0001-evolution.sql`. The script is
embedded and idempotent; the SW-0023 PostgreSQL runner applies it and the
fixture proves reapplication. They are not created by EF Core.

#### `sereinwhile.evolution_proposal`

Purpose: a reviewed skill/prompt/rule/plugin proposal.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `proposal_id` | uuid | no | |
| `kind` | text | no | `Skill`, `Prompt`, `Rule`, `Plugin` |
| `title` | text | no | at most 256 characters |
| `rationale` | text | no | at most 4,096 characters |
| `source_hash` | text | no | 64-hex evidence hash |
| `state` | text | no | `Draft`, `Approved`, `Rejected`, `Applied`, `Revoked` |
| `reviewer` | text | yes | actor reference, not a credential |
| `updated_at` | timestamptz | no | |
| `version` | bigint | no | incremented by review/revoke |

- Primary key: `(owner_user_id, agent_id, proposal_id)`.
- Review and revocation lock the row `FOR UPDATE`.

#### `sereinwhile.evolution_experiment`

Purpose: an isolated lab experiment bound to an approved proposal.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `experiment_id` | uuid | no | |
| `proposal_id` | uuid | no | FK to the proposal |
| `hypothesis` | text | no | at most 1,024 characters |
| `metrics` | text | no | empty until completion |
| `state` | text | no | `Planned`, `Running`, `Completed`, `Aborted` |
| `updated_at` | timestamptz | no | |

- Primary key: `(owner_user_id, agent_id, experiment_id)`.
- Foreign key to `evolution_proposal` with `ON DELETE RESTRICT`.
- Start locks the proposal; completion/abort lock the experiment.

## 3. Invariants

- One Pending turn per `(owner_user_id, conversation_id)`. The partial unique index enforces it; the application additionally serializes turn starts with `pg_advisory_xact_lock(hashtextextended('<owner>:<conversation>', 0))` inside the begin transaction.
- A Completed turn always has an assistant message id and complete usage. A non-completed turn never has an assistant message id. Failure status never carries a partial completion.
- A reservation is Settled iff it has both `actual_units` and `settled_at`; other states keep both null. Released/Expired reservations cannot have started execution. `reserved_units` is a positive upper bound, and `expires_at` cannot precede creation.
- Partition counters cannot exceed the configured limit: `settled_actual_units + reserved_units <= limit_units`.
- All token counts and unit amounts that are present are non-negative.
- Content is split by role: message bodies are in `chat_message.content`, source metadata in `chat_message_source`, turn state and final usage in `chat_turn`. No table stores a prompt, credential or endpoint secret.
- Cascades:
  - `agent_instance` -> `agent_grant`, `agent_budget_allocation`, `agent_command_receipt`, `agent_audit_event`, `conversation`.
  - `agent_budget_allocation` -> `budget_partition` -> `budget_reservation` -> `budget_usage_receipt`.
  - `conversation` -> `chat_message` -> `chat_message_source`; `conversation` -> `chat_turn`.
  - Deleting an Agent therefore removes its grants, budgets, ledger rows, receipts, audit rows and chat history in one cascade.
- Application-checked links that are not foreign keys: `chat_turn.user_message_id`, `chat_turn.assistant_message_id`, `chat_turn.reservation_id`, `budget_reservation.grant_id` and `budget_reservation.authorization_ticket_id`. The store validates owner/Agent/conversation equality before writing; the database does not enforce these references.
- Idempotency keys:
  - Control plane: `(owner_user_id, agent_id, command_id)` primary key.
  - Ledger: unique `(owner_user_id, agent_id, category, idempotency_key)`.
  - Chat: unique `(owner_user_id, conversation_id, idempotency_key)`.

## 4. Migration order

SW-0072 appends ordered SQL migration `18:communication-workspace-radar` after `17:plugins-studios`; it adds the six communication/workspace tables, extends `radar_topic` with nullable-default new columns and extends the audit category constraint. Existing data is preserved; new tables cascade from `agent_instance` (workspace roots are owner-scoped and referenced by grants).

Migrations are additive and append-only in schema terms. Each EF migration has a `Down`, but the Host calls `MigrateAsync` (forward) at startup and the Admin CLI applies the same forward path; there is no automatic rollback. The one data-changing EF migration is `AddPendingTurnUniqueness`, described below. After the six EF migrations below, the tracked SQL catalog runs in the version order documented in section 2.0 (versions 1-18 including SW-0070 `autonomy-settings`/`cognitive-motivation`, SW-0075 `tool-memory-autonomy`, SW-0071 `plugins-studios` and SW-0072 `communication-workspace-radar`); new SQL-managed schemas must be appended as new catalog versions (never by editing an applied script, which fails the checksum check).

| Order | Migration id and name | Adds |
| --- | --- | --- |
| 1 | `20261212101455_InitialAgentControlPlane` | Schema `sereinwhile`; `agent_instance`, `agent_grant`, `agent_budget_allocation`, `agent_command_receipt`, `agent_audit_event`; audit time index; initial checks and cascades. |
| 2 | `20261212114001_AddExecutionLedger` | `budget_partition` and `budget_reservation`; partition -> allocation FK; reservation -> partition FK; reservation idempotency unique index and partition lookup index; ledger checks. |
| 3 | `20261212115626_AddProviderUsageReceipt` | `budget_usage_receipt`; one-to-one FK to `budget_reservation`; non-negative token/unit checks. |
| 4 | `20261212131119_AddChatConversations` | `conversation`, `chat_message`, `chat_message_source`, `chat_turn`; conversation/message/turn cascades; message sequence identity and unique order index; turn idempotency unique index; turn history index; conversation id unique index. |
| 5 | `20261212171820_AddPendingTurnUniqueness` | Data repair of duplicate Pending turns, then partial unique index `chat_turn_one_pending_uidx`. |
| 6 | `20261213013211_AddCompletionDrafts` | `chat_completion_draft`; turn FK with cascade; content and unit checks; created-at index. |

`AddPendingTurnUniqueness` is not a pure DDL migration. Before creating the index it ranks Pending turns per `(owner_user_id, conversation_id)` by `created_at DESC, turn_id DESC`, keeps the newest, and rewrites older rows to `status = 'Failed'`, `error = 'Interrupted'`, `reservation_retained` = whether the linked reservation is still `Active`, and `updated_at = CURRENT_TIMESTAMP`. The `UPDATE` re-checks `status = 'Pending'` so a concurrent terminal write cannot be overwritten. This is a one-way data repair: `Down` drops only the index and does not restore the rewritten rows.

## 5. Transaction and ownership notes

- Begin turn: `ChatStore.BeginTurnAsync` runs in one transaction and takes the per-conversation advisory transaction lock. It checks the idempotency key (binding text and ordered image payload identity), rejects a second Pending turn, inserts the user `chat_message`, inserts any validated `chat_message_image` rows, inserts the Pending `chat_turn`, updates `conversation.updated_at`, and commits. This commit happens before any provider call.
- Provider work is outside the database transaction. The model execution path owns its own ledger transactions.
- Usage receipt: after provider usage is validated, `SaveUsageReceiptAsync` writes `budget_usage_receipt` in its own transaction (it locks the reservation row and requires `execution_started`), then commits.
- Settlement: `SettleAsync` locks the partition and reservation, applies the counters, and commits in a separate transaction. Receipt and settlement are separate commits; a failure between them is recoverable from the receipt.
- Complete turn: after settlement succeeds, `CompleteTurnAsync` runs one transaction that inserts the assistant `chat_message` and its sources, conditionally updates the turn from Pending to Completed (the update must affect exactly one row), updates `conversation.updated_at`, and commits.
- Failure path: `FailTurnAsync` updates only rows still Pending. A concurrent terminal write wins; the fail becomes a no-op. A failed/cancelled turn records whether the reservation may still be held in `reservation_retained`.
- Settlement and chat completion are not one transaction. SW-0037 narrows the gap with a durable completion draft: after settlement, `ChatService` stages the settled assistant completion in `chat_completion_draft` before `CompleteTurnAsync` inserts the assistant message and completes the turn. If finalization fails, the Pending turn and draft remain for Host startup recovery before the stale-turn sweep; the sweep skips drafted turns. A crash after settlement but before the draft write still leaves a settled orphan with no draft. Residual windows are recorded in [P0-ATOMICITY.md](../../P0-ATOMICITY.md). SW-0056 adds the operator `reconcile` command: dry-run reports owner-scoped settled orphans, unfinalized turns and drafts (including conflicts); `--apply` only removes redundant drafts for matching Completed turns and marks stale Pending turns with Settled reservations and no draft as `Failed`/`Interrupted` (`reservation_retained=false`). It never mutates budget ledger rows, does not complete drafts (Host startup recovery owns that), and retains conflict drafts for review. The report-only settled ledger orphan still requires operator judgment.
- Control-plane commands use one transaction per session: Agent row, command receipt and audit row commit together. Those transactions are separate from chat and ledger transactions.
- Model-driven cognitive cycles record a durable cognitive event/commit through the existing `cognitive_state`/`cognitive_event`/`cognitive_commit` tables, reserve/settle provider usage through the existing hard-budget ledger (`BudgetCategory.UserInteraction`), and persist the validated motivation snapshot/pending count into `cognitive_motivation` with optimistic version checks. The HTTP autonomy update is audit-guarded in `host_audit_event` (`management/autonomy.update`); loop outcomes use best-effort `management/cognition.model_cycle` audit rows and logs only typed outcomes/error codes/counts/provider usage.
- Scoping: every read and write is filtered by `owner_user_id`; chat operations also bind `agent_id` and `conversation_id`, and turn updates include all three. The composite foreign keys prevent a conversation, message, turn or ledger row from referencing another owner's or Agent's parent. SW-0075 tool runs and memory cycles/candidates filter by owner/Agent and never store prompts, model output, private reasoning, secrets, tool arguments or tool results (candidate facts are explicitly reviewed memory text).
- SW-0075 adds no ControlPlane/EF schema change: migration `16:tool-memory-autonomy` extends `agent_autonomy_setting` and adds `tool_call_run`, `memory_extraction_cycle` and `memory_extraction_candidate`. Existing chat/memory/profile fact writes remain owned by their existing stores; candidate accept uses the existing memory write path; approval-gated tool execution uses existing task approvals and `tool_grant`.

## 6. Operational notes

- Backup/restore is not a substitute for an outbox. No outbox or consumer is part of the EF model, so restoring a backup can lose commits made after the backup and cannot replay them. Do not describe restore as event delivery. The SW-0038 library provides an outbox producer/consumer over separate test SQL, not over these EF tables.
- Schema changes are additive. Apply them by starting the Host or by running an Admin command that migrates (including `init`); the Host/Admin path runs `AgentControlStore.MigrateAsync` and then `HostSchemaMigrations.ApplyAsync` (the ordered SQL catalog). Do not hand-edit `public."__EFMigrationsHistory"` or `sereinwhile.schema_migration`. Downgrades are not automated, and the `AddPendingTurnUniqueness` row repair is one-way. The owner-auth tables contain only hashes; `chat_message_image` stores decoded user image bytes. Back up the database to keep owner access settings and image history.
- SW-0056 adds bounded, explicitly opt-in retention via Admin `retention [--apply]` (dry-run default; `--days` 1-3650 default 30, `SEREINWHILE_RETENTION_DAYS`; `--batch-size` 1-10000 default 500, `SEREINWHILE_RETENTION_BATCH_SIZE`; `--max-batches` 1-1000 default 20). Back up the database before `--apply`. All criteria are owner/tenant-scoped and delete in bounded batches:
  - `outbox`: processed rows for the owner tenant with `processed_at` older than the cutoff; their `projection_effect` and `consumer_receipt` rows are deleted first in the same transaction. Unprocessed outbox rows are never deleted.
  - `cognitive_event`: rows for the owner with `recorded_at` older than the cutoff; `cognitive_state` and `cognitive_commit` are never deleted.
  - `inbox_item`: rows for the owner with `status = 'Read'` and `updated_at` older than the cutoff; unread/Queued/Delivered/Deferred/Suppressed items remain.
  - `radar_discovery`: rows for the owner with `observed_at` older than the cutoff unless the topic exists and is opted in or unexpired; `radar_topic`: rows for the owner with `opted_in = false` and `expires_at` older than the cutoff. Active/opted-in or unexpired topics and their discoveries remain.
  - Domain and ledger tables are never touched: `agent_*`, `conversation`, `chat_message*`, `chat_turn`, `chat_completion_draft`, `budget_*`, `memory_*`, `profile_*`, `world_*`, `task*`, `evolution_*`, `scheduler_*`, `owner_*`, `host_audit_event`, `tool_call_run`, `memory_extraction_*`, `schema_migration`, `tenant` and other tables not listed above. Retention logs only row counts and typed criteria through JSON output; it never logs message/payload content.
- The ledger tables hold identifiers, scope descriptors, counters, prices and usage only. They must not receive prompts, completions, credentials, connection strings or provider responses.
- `agent_instance.secret_key_name` is a name/reference, not the secret value. The schema has no secret column.
- User and assistant text lives in `chat_message.content`; source metadata lives in `chat_message_source`; persisted user image bytes and metadata live in `chat_message_image`; `chat_turn` holds turn state, error, reservation linkage and usage, not message bodies. Backup, retention and access review must cover the chat tables, because they contain user and assistant text plus user-provided image bytes. Retention does not delete these tables.
- Audit (`agent_audit_event`, `host_audit_event`), control-plane receipt and ledger tables remain append-only by convention and have no cleanup job. SW-0056 retention covers only the five event/projection targets listed above; no partitioning is implemented.
- Counter updates depend on row locks and the `version` columns. Direct SQL edits can violate the check constraints or skew the ledger; use the application paths.

## Appendix: SW-0037 completion-draft details

This section documents `sereinwhile.chat_completion_draft`, which is part of the EF model and migration history on this branch (migration `20261213013211_AddCompletionDrafts`). It is internal; it is not exposed by the Host HTTP API and adds no chat request or response field.

### `sereinwhile.chat_completion_draft`

Purpose: stage a settled assistant completion before the chat turn is finalized, so Host startup can recover a finalize failure without losing the settled response.

| Column | Type | Null | Notes |
| --- | --- | --- | --- |
| `turn_id` | uuid | no | one draft per turn |
| `owner_user_id` | text | no | |
| `agent_id` | uuid | no | |
| `conversation_id` | uuid | no | |
| `assistant_message_id` | uuid | no | id to use when completing |
| `reservation_id` | text | yes | settled reservation id, when known |
| `content` | text | no | assistant text |
| `sources_json` | text | no | serialized source list |
| `input_tokens` | integer | no | |
| `output_tokens` | integer | no | |
| `actual_units` | bigint | no | settled cost |
| `created_at` | timestamptz | no | |
| `recovered_at` | timestamptz | yes | set when recovery reports a conflict |

- Primary key: `turn_id`. The one-row-per-turn key is also the foreign key.
- Foreign key: `turn_id` -> `sereinwhile.chat_turn(turn_id)` (`ON DELETE CASCADE`).
- Checks: `char_length(content) > 0`; `input_tokens >= 0 AND output_tokens >= 0 AND actual_units >= 0`.
- Index: `IX_chat_completion_draft_created_at` on `created_at` for startup scanning.
- The owner, Agent and conversation columns are duplicated for scoped recovery checks; the turn foreign key is the authoritative link. There is no foreign key to `chat_message`.
- Internal only: the table is not exposed by the Host HTTP API and adds no chat request/response field. The Admin CLI `recovery` report includes an owner-scoped draft group for operators; that is an operator command, not the HTTP API.
- Recovery semantics: a Pending turn is completed from the draft and the draft removed; a matching Completed turn only loses the draft; Failed/Cancelled or mismatched turns keep the draft, set `recovered_at`, and are reported without overwriting terminal state. If `reservation_id` is present, recovery requires the ledger reservation to be `Settled` or `Released`; otherwise it reports a conflict.
- The stale-turn sweep is draft-aware: it does not mark a Pending turn Failed while a draft exists, so a transient recovery failure can be retried at the next startup. Draft save is Pending-only and owner/Agent/conversation-scoped.
- Residual risks: a crash after settlement commit but before the draft write still leaves a settled orphan with no draft; recovery only runs at startup, so a long-running Host cannot self-heal until restarted; and conflict drafts are retained for operator review. A draft-save failure is recorded and surfaced when direct finalization also fails. Settlement and chat completion remain separate transactions; the draft narrows the window but is not full atomicity. See [P0-ATOMICITY.md](../../P0-ATOMICITY.md).

## How to verify

These commands are for a disposable local database or the local compose stack only. Do not run them against production or authorized data. They read catalog metadata; no Docker or paid service is required to read this document.

With the local compose stack (`compose.yaml`, service `db`, compose-default credentials), from the repository root:

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c '\dt sereinwhile.*'
```

If `SEREINWHILE_DB_USER`, `SEREINWHILE_DB_NAME` or `SEREINWHILE_DB_PASSWORD` are overridden, use those values. The `db` service publishes no host port, so use `docker compose exec` rather than connecting from the host.

For a disposable local PostgreSQL with a TCP port, the equivalent is:

```sh
psql -h 127.0.0.1 -U sereinwhile -d sereinwhile -c '\dt sereinwhile.*'
```

Authenticate with your local `pgpass` or `PGPASSWORD`; no credential is embedded in this document. The compose `db` service publishes no host port, so this form only applies to a separately started instance.

List columns with types and nullability:

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c "
SELECT table_name, column_name, data_type, is_nullable, column_default
FROM information_schema.columns
WHERE table_schema = 'sereinwhile'
ORDER BY table_name, ordinal_position;"
```

List checks, primary keys, foreign keys and unique constraints:

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c "
SELECT conrelid::regclass AS table_name, conname, pg_get_constraintdef(oid) AS definition
FROM pg_constraint
WHERE connamespace = 'sereinwhile'::regnamespace
ORDER BY 1, 2;"
```

List indexes, including the partial Pending-turn index:

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c "
SELECT tablename, indexname, indexdef
FROM pg_indexes
WHERE schemaname = 'sereinwhile'
ORDER BY tablename, indexname;"
```

Check the pinned EF migration history and tracked SQL migrations:

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c 'TABLE public."__EFMigrationsHistory";'
docker compose exec db psql -U sereinwhile -d sereinwhile -c 'TABLE sereinwhile.schema_migration;'
```

Check the Pending-turn invariant (expect zero rows):

```sh
docker compose exec db psql -U sereinwhile -d sereinwhile -c "
SELECT owner_user_id, conversation_id, count(*)
FROM sereinwhile.chat_turn
WHERE status = 'Pending'
GROUP BY 1, 2
HAVING count(*) > 1;"
```
