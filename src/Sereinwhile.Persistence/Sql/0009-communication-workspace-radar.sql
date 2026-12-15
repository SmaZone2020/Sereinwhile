-- SW-0072 durable communication policy/local notifications, richer Radar topic
-- source/search settings and workspace roots/grants. PostgreSQL 18. Forward-only;
-- no old migration is edited. No secret, prompt or private reasoning is stored.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

-- Host audit gains the communication and workspace categories.
ALTER TABLE sereinwhile.host_audit_event
    DROP CONSTRAINT IF EXISTS host_audit_event_category_ck;
ALTER TABLE sereinwhile.host_audit_event
    ADD CONSTRAINT host_audit_event_category_ck
    CHECK (category IN ('management', 'tool', 'radar', 'auth', 'communication', 'workspace'));

-- Richer reviewed Radar topic controls; defaults keep pre-existing topics valid.
ALTER TABLE sereinwhile.radar_topic
    ADD COLUMN IF NOT EXISTS allowed_source_ids jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS search_terms jsonb NOT NULL DEFAULT '[]'::jsonb,
    ADD COLUMN IF NOT EXISTS version bigint NOT NULL DEFAULT 1;
ALTER TABLE sereinwhile.radar_topic
    DROP CONSTRAINT IF EXISTS radar_topic_allowed_source_ids_ck;
ALTER TABLE sereinwhile.radar_topic
    ADD CONSTRAINT radar_topic_allowed_source_ids_ck
    CHECK (jsonb_typeof(allowed_source_ids) = 'array'
        AND jsonb_array_length(allowed_source_ids) <= 32);
ALTER TABLE sereinwhile.radar_topic
    DROP CONSTRAINT IF EXISTS radar_topic_search_terms_ck;
ALTER TABLE sereinwhile.radar_topic
    ADD CONSTRAINT radar_topic_search_terms_ck
    CHECK (jsonb_typeof(search_terms) = 'array'
        AND jsonb_array_length(search_terms) <= 16);
ALTER TABLE sereinwhile.radar_topic
    DROP CONSTRAINT IF EXISTS radar_topic_version_ck;
ALTER TABLE sereinwhile.radar_topic
    ADD CONSTRAINT radar_topic_version_ck CHECK (version >= 1);

-- Per-owner/Agent proactive communication policy. Absent row = default off.
CREATE TABLE IF NOT EXISTS sereinwhile.communication_policy (
    owner_user_id              text        NOT NULL,
    agent_id                   uuid        NOT NULL,
    proactive_enabled          boolean     NOT NULL DEFAULT false,
    time_zone                  text        NOT NULL DEFAULT 'UTC'
        CHECK (char_length(time_zone) BETWEEN 1 AND 128),
    quiet_start                text        NULL
        CHECK (quiet_start IS NULL OR quiet_start ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$'),
    quiet_end                  text        NULL
        CHECK (quiet_end IS NULL OR quiet_end ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$'),
    daily_limit                integer     NOT NULL DEFAULT 3
        CHECK (daily_limit >= 0 AND daily_limit <= 100),
    minimum_interval_minutes   integer     NOT NULL DEFAULT 60
        CHECK (minimum_interval_minutes >= 0 AND minimum_interval_minutes <= 10080),
    minimum_value              double precision NOT NULL DEFAULT 0.55
        CHECK (minimum_value >= 0 AND minimum_value <= 1),
    allowed_channels           jsonb       NOT NULL DEFAULT '["local-inbox"]'::jsonb
        CHECK (jsonb_typeof(allowed_channels) = 'array'
            AND jsonb_array_length(allowed_channels) BETWEEN 1 AND 16),
    muted_topics               jsonb       NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(muted_topics) = 'array'
            AND jsonb_array_length(muted_topics) <= 64),
    version                    bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at                 timestamptz NOT NULL,
    updated_at                 timestamptz NOT NULL,
    CONSTRAINT communication_policy_pkey PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT communication_policy_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT communication_policy_quiet_ck
        CHECK ((quiet_start IS NULL AND quiet_end IS NULL)
            OR (quiet_start IS NOT NULL AND quiet_end IS NOT NULL AND quiet_start <> quiet_end)),
    CONSTRAINT communication_policy_time_ck CHECK (updated_at >= created_at)
);

-- Durable evaluation log (bounded decisions; message_json is bounded metadata).
CREATE TABLE IF NOT EXISTS sereinwhile.communication_evaluation (
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    evaluation_id   uuid        NOT NULL,
    message_id      uuid        NOT NULL,
    dedupe_key      text        NOT NULL CHECK (char_length(dedupe_key) BETWEEN 1 AND 256),
    decision        text        NOT NULL
        CHECK (decision IN ('Send', 'Defer', 'Digest', 'Inbox', 'Suppress')),
    value           double precision NOT NULL CHECK (value >= 0 AND value <= 1),
    reason          text        NOT NULL CHECK (char_length(reason) BETWEEN 1 AND 128),
    defer_until     timestamptz NULL,
    policy_version  bigint      NOT NULL CHECK (policy_version >= 0),
    message_json    jsonb       NOT NULL
        CHECK (jsonb_typeof(message_json) = 'object' AND pg_column_size(message_json) <= 32768),
    evaluated_at    timestamptz NOT NULL,
    CONSTRAINT communication_evaluation_pkey
        PRIMARY KEY (owner_user_id, agent_id, evaluation_id),
    CONSTRAINT communication_evaluation_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT communication_evaluation_defer_ck
        CHECK ((decision = 'Defer' AND defer_until IS NOT NULL)
            OR (decision <> 'Defer' AND defer_until IS NULL))
);

CREATE INDEX IF NOT EXISTS communication_evaluation_scope_idx
    ON sereinwhile.communication_evaluation (owner_user_id, agent_id, evaluated_at DESC, evaluation_id DESC);
CREATE INDEX IF NOT EXISTS communication_evaluation_message_idx
    ON sereinwhile.communication_evaluation (owner_user_id, agent_id, message_id);
CREATE INDEX IF NOT EXISTS communication_evaluation_dedupe_idx
    ON sereinwhile.communication_evaluation (owner_user_id, agent_id, dedupe_key);

-- Durable delivery receipts for explicit channels only.
CREATE TABLE IF NOT EXISTS sereinwhile.communication_receipt (
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    receipt_id      uuid        NOT NULL,
    message_id      uuid        NOT NULL,
    channel         text        NOT NULL CHECK (char_length(channel) BETWEEN 1 AND 64),
    policy_version  bigint      NOT NULL CHECK (policy_version >= 0),
    status          text        NOT NULL CHECK (status IN ('Delivered', 'Failed', 'Suppressed')),
    attempts        integer     NOT NULL CHECK (attempts >= 0 AND attempts <= 16),
    reason          text        NULL CHECK (reason IS NULL OR char_length(reason) BETWEEN 1 AND 128),
    at              timestamptz NOT NULL,
    CONSTRAINT communication_receipt_pkey
        PRIMARY KEY (owner_user_id, agent_id, receipt_id),
    CONSTRAINT communication_receipt_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS communication_receipt_scope_idx
    ON sereinwhile.communication_receipt (owner_user_id, agent_id, at DESC, receipt_id DESC);
CREATE INDEX IF NOT EXISTS communication_receipt_message_idx
    ON sereinwhile.communication_receipt (owner_user_id, agent_id, message_id);

-- Explicit local channel output: durable in-app notification only, never an OS
-- popup, window focus steal or external network side effect.
CREATE TABLE IF NOT EXISTS sereinwhile.local_notification (
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    notification_id uuid        NOT NULL,
    message_id      uuid        NOT NULL,
    dedupe_key      text        NOT NULL CHECK (char_length(dedupe_key) BETWEEN 1 AND 256),
    receipt_id      uuid        NOT NULL,
    channel         text        NOT NULL CHECK (channel = 'local-inbox'),
    policy_version  bigint      NOT NULL CHECK (policy_version >= 0),
    kind            text        NOT NULL
        CHECK (kind IN ('Discovery', 'Insight', 'Opportunity', 'Proposal',
                        'Approval', 'Conflict', 'Progress', 'Question')),
    title           text        NOT NULL CHECK (char_length(title) BETWEEN 1 AND 256),
    body            text        NOT NULL CHECK (char_length(body) BETWEEN 1 AND 4096),
    evidence_refs   jsonb       NOT NULL
        CHECK (jsonb_typeof(evidence_refs) = 'array'
            AND jsonb_array_length(evidence_refs) BETWEEN 1 AND 16),
    topic           text        NULL CHECK (topic IS NULL OR char_length(topic) <= 256),
    status          text        NOT NULL DEFAULT 'Delivered'
        CHECK (status IN ('Delivered', 'Read')),
    created_at      timestamptz NOT NULL,
    read_at         timestamptz NULL,
    CONSTRAINT local_notification_pkey
        PRIMARY KEY (owner_user_id, agent_id, notification_id),
    CONSTRAINT local_notification_message_uk
        UNIQUE (owner_user_id, agent_id, message_id),
    CONSTRAINT local_notification_dedupe_uk
        UNIQUE (owner_user_id, agent_id, dedupe_key),
    CONSTRAINT local_notification_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT local_notification_receipt_fk
        FOREIGN KEY (owner_user_id, agent_id, receipt_id)
        REFERENCES sereinwhile.communication_receipt (owner_user_id, agent_id, receipt_id)
        ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS local_notification_scope_idx
    ON sereinwhile.local_notification (owner_user_id, agent_id, created_at DESC, notification_id DESC);

-- Owner-registered workspace roots. Root paths are explicit owner configuration.
CREATE TABLE IF NOT EXISTS sereinwhile.workspace_root (
    owner_user_id      text        NOT NULL,
    workspace_id       text        NOT NULL
        CHECK (char_length(workspace_id) BETWEEN 1 AND 64
            AND workspace_id ~ '^[A-Za-z0-9][A-Za-z0-9._-]*$'),
    root_path          text        NOT NULL CHECK (char_length(root_path) BETWEEN 1 AND 1024),
    allowed_prefixes   jsonb       NOT NULL
        CHECK (jsonb_typeof(allowed_prefixes) = 'array'
            AND jsonb_array_length(allowed_prefixes) BETWEEN 1 AND 32),
    allowed_operations jsonb       NOT NULL
        CHECK (jsonb_typeof(allowed_operations) = 'array'
            AND jsonb_array_length(allowed_operations) BETWEEN 1 AND 3),
    state              text        NOT NULL DEFAULT 'Active'
        CHECK (state IN ('Active', 'Locked', 'Offline')),
    version            bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at         timestamptz NOT NULL,
    updated_at         timestamptz NOT NULL,
    revoked_at         timestamptz NULL,
    CONSTRAINT workspace_root_pkey PRIMARY KEY (owner_user_id, workspace_id),
    CONSTRAINT workspace_root_time_ck CHECK (updated_at >= created_at)
);

CREATE INDEX IF NOT EXISTS workspace_root_owner_idx
    ON sereinwhile.workspace_root (owner_user_id, workspace_id);

-- Owner/Agent-scoped revocable grants. Grants only narrow the registered root.
CREATE TABLE IF NOT EXISTS sereinwhile.workspace_grant (
    owner_user_id     text        NOT NULL,
    agent_id          uuid        NOT NULL,
    grant_id          uuid        NOT NULL,
    workspace_id      text        NOT NULL,
    relative_prefixes jsonb       NOT NULL
        CHECK (jsonb_typeof(relative_prefixes) = 'array'
            AND jsonb_array_length(relative_prefixes) BETWEEN 1 AND 32),
    operations        jsonb       NOT NULL
        CHECK (jsonb_typeof(operations) = 'array'
            AND jsonb_array_length(operations) BETWEEN 1 AND 3),
    issued_at         timestamptz NOT NULL,
    expires_at        timestamptz NULL,
    revoked_at        timestamptz NULL,
    version           bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    CONSTRAINT workspace_grant_pkey PRIMARY KEY (owner_user_id, agent_id, grant_id),
    CONSTRAINT workspace_grant_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT workspace_grant_root_fk
        FOREIGN KEY (owner_user_id, workspace_id)
        REFERENCES sereinwhile.workspace_root (owner_user_id, workspace_id) ON DELETE RESTRICT,
    CONSTRAINT workspace_grant_expiry_ck
        CHECK (expires_at IS NULL OR expires_at > issued_at)
);

CREATE INDEX IF NOT EXISTS workspace_grant_scope_idx
    ON sereinwhile.workspace_grant (owner_user_id, agent_id, workspace_id, issued_at, grant_id);

COMMIT;
