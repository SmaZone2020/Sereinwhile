-- SW-0071 plugin registry, durable Mind/Journal/Prompt Studio and Skill/Lab records.
-- PostgreSQL 18. Forward-only; apply as one transaction. No plugin code,
-- credential, model prompt copy or private reasoning is executed or stored by
-- this migration.
BEGIN;

CREATE TABLE IF NOT EXISTS sereinwhile.plugin_record (
    owner_user_id    text        NOT NULL,
    plugin_id        text        NOT NULL,
    plugin_version   text        NOT NULL,
    name             text        NOT NULL,
    description      text        NOT NULL,
    publisher        text        NOT NULL,
    protocol_version text        NOT NULL,
    capabilities     jsonb       NOT NULL DEFAULT '[]'::jsonb,
    permissions      jsonb       NOT NULL DEFAULT '[]'::jsonb,
    entrypoint       text        NULL,
    license          text        NOT NULL,
    manifest         jsonb       NOT NULL,
    manifest_hash    text        NOT NULL,
    status           text        NOT NULL DEFAULT 'Quarantined'
        CHECK (status IN ('Quarantined', 'Reviewed', 'Rejected', 'Enabled', 'Disabled', 'Revoked')),
    revision         bigint      NOT NULL DEFAULT 1 CHECK (revision >= 1),
    reviewed_at      timestamptz NULL,
    reviewed_by      text        NULL,
    created_at       timestamptz NOT NULL,
    updated_at       timestamptz NOT NULL,
    CONSTRAINT plugin_record_pkey
        PRIMARY KEY (owner_user_id, plugin_id, plugin_version),
    CONSTRAINT plugin_record_id_ck
        CHECK (char_length(plugin_id) BETWEEN 1 AND 64),
    CONSTRAINT plugin_record_version_ck
        CHECK (char_length(plugin_version) BETWEEN 1 AND 64),
    CONSTRAINT plugin_record_text_ck
        CHECK (char_length(name) BETWEEN 1 AND 128
            AND char_length(description) BETWEEN 1 AND 2000
            AND char_length(publisher) BETWEEN 1 AND 128
            AND char_length(protocol_version) BETWEEN 1 AND 64
            AND char_length(license) BETWEEN 1 AND 64),
    CONSTRAINT plugin_record_entrypoint_ck
        CHECK (entrypoint IS NULL OR char_length(entrypoint) BETWEEN 1 AND 256),
    CONSTRAINT plugin_record_capabilities_ck
        CHECK (jsonb_typeof(capabilities) = 'array' AND jsonb_array_length(capabilities) <= 16),
    CONSTRAINT plugin_record_permissions_ck
        CHECK (jsonb_typeof(permissions) = 'array' AND jsonb_array_length(permissions) <= 16),
    CONSTRAINT plugin_record_manifest_ck
        CHECK (jsonb_typeof(manifest) = 'object' AND pg_column_size(manifest) <= 16384),
    CONSTRAINT plugin_record_hash_ck
        CHECK (manifest_hash ~ '^[0-9a-f]{64}$'),
    CONSTRAINT plugin_record_reviewer_ck
        CHECK (reviewed_by IS NULL OR char_length(reviewed_by) BETWEEN 1 AND 128),
    CONSTRAINT plugin_record_time_ck
        CHECK (updated_at >= created_at)
);

CREATE INDEX IF NOT EXISTS plugin_record_owner_time_idx
    ON sereinwhile.plugin_record (owner_user_id, updated_at DESC, plugin_id, plugin_version);

CREATE UNIQUE INDEX IF NOT EXISTS plugin_record_enabled_uidx
    ON sereinwhile.plugin_record (owner_user_id, plugin_id)
    WHERE status = 'Enabled';

CREATE TABLE IF NOT EXISTS sereinwhile.mind_snapshot (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    version       bigint      NOT NULL CHECK (version >= 1),
    values        jsonb       NOT NULL
        CHECK (jsonb_typeof(values) = 'object' AND pg_column_size(values) <= 32768),
    updated_at    timestamptz NOT NULL,
    CONSTRAINT mind_snapshot_pkey
        PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT mind_snapshot_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS sereinwhile.mind_journal_entry (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    entry_id      uuid        NOT NULL,
    kind          text        NOT NULL
        CHECK (kind IN ('Note', 'Reflection', 'Observation', 'Decision')),
    source        text        NOT NULL CHECK (char_length(source) BETWEEN 1 AND 64),
    content       text        NOT NULL CHECK (char_length(content) BETWEEN 1 AND 8000),
    tags          jsonb       NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(tags) = 'array' AND jsonb_array_length(tags) <= 16),
    evidence_refs jsonb       NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(evidence_refs) = 'array' AND jsonb_array_length(evidence_refs) <= 8),
    visibility    text        NOT NULL DEFAULT 'Private'
        CHECK (visibility IN ('Private', 'Shared')),
    created_at    timestamptz NOT NULL,
    CONSTRAINT mind_journal_entry_pkey
        PRIMARY KEY (owner_user_id, agent_id, entry_id),
    CONSTRAINT mind_journal_entry_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS mind_journal_entry_owner_time_idx
    ON sereinwhile.mind_journal_entry (owner_user_id, agent_id, created_at DESC, entry_id DESC);

CREATE TABLE IF NOT EXISTS sereinwhile.prompt_version (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    prompt_name   text        NOT NULL CHECK (char_length(prompt_name) BETWEEN 1 AND 128),
    version       integer     NOT NULL CHECK (version >= 1 AND version <= 10000),
    prompt_id     uuid        NOT NULL,
    content       text        NOT NULL CHECK (char_length(content) BETWEEN 1 AND 4000),
    content_hash  text        NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    status        text        NOT NULL
        CHECK (status IN ('Draft', 'Reviewed', 'Active', 'Superseded')),
    created_by    text        NOT NULL CHECK (char_length(created_by) BETWEEN 1 AND 128),
    reviewed_by   text        NULL CHECK (reviewed_by IS NULL OR char_length(reviewed_by) BETWEEN 1 AND 128),
    created_at    timestamptz NOT NULL,
    reviewed_at   timestamptz NULL,
    activated_at  timestamptz NULL,
    CONSTRAINT prompt_version_pkey
        PRIMARY KEY (owner_user_id, agent_id, prompt_name, version),
    CONSTRAINT prompt_version_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS prompt_version_active_uidx
    ON sereinwhile.prompt_version (owner_user_id, agent_id, prompt_name)
    WHERE status = 'Active';

CREATE INDEX IF NOT EXISTS prompt_version_owner_idx
    ON sereinwhile.prompt_version (owner_user_id, agent_id, prompt_name, version DESC);

CREATE TABLE IF NOT EXISTS sereinwhile.skill_record (
    owner_user_id         text        NOT NULL,
    agent_id              uuid        NOT NULL,
    skill_name            text        NOT NULL CHECK (char_length(skill_name) BETWEEN 1 AND 64),
    skill_version         integer     NOT NULL CHECK (skill_version >= 1 AND skill_version <= 10000),
    description           text        NOT NULL CHECK (char_length(description) BETWEEN 1 AND 500),
    content               text        NOT NULL CHECK (char_length(content) BETWEEN 1 AND 8000),
    content_hash          text        NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    declared_capabilities jsonb       NOT NULL DEFAULT '[]'::jsonb
        CHECK (jsonb_typeof(declared_capabilities) = 'array'
            AND jsonb_array_length(declared_capabilities) <= 16),
    license               text        NOT NULL CHECK (char_length(license) BETWEEN 1 AND 64),
    source_label          text        NOT NULL CHECK (char_length(source_label) BETWEEN 1 AND 128),
    status                text        NOT NULL DEFAULT 'Quarantined'
        CHECK (status IN ('Quarantined', 'Reviewed', 'Rejected', 'Active', 'Disabled', 'Revoked')),
    created_by            text        NOT NULL CHECK (char_length(created_by) BETWEEN 1 AND 128),
    reviewed_by           text        NULL CHECK (reviewed_by IS NULL OR char_length(reviewed_by) BETWEEN 1 AND 128),
    created_at            timestamptz NOT NULL,
    reviewed_at           timestamptz NULL,
    activated_at          timestamptz NULL,
    updated_at            timestamptz NOT NULL,
    CONSTRAINT skill_record_pkey
        PRIMARY KEY (owner_user_id, agent_id, skill_name, skill_version),
    CONSTRAINT skill_record_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT skill_record_time_ck
        CHECK (updated_at >= created_at)
);

CREATE UNIQUE INDEX IF NOT EXISTS skill_record_active_uidx
    ON sereinwhile.skill_record (owner_user_id, agent_id, skill_name)
    WHERE status = 'Active';

CREATE INDEX IF NOT EXISTS skill_record_owner_idx
    ON sereinwhile.skill_record (owner_user_id, agent_id, skill_name, skill_version DESC);

CREATE TABLE IF NOT EXISTS sereinwhile.lab_evaluation_run (
    owner_user_id     text        NOT NULL,
    agent_id          uuid        NOT NULL,
    run_id            uuid        NOT NULL,
    target_type       text        NOT NULL
        CHECK (target_type IN ('Prompt', 'Skill', 'Proposal', 'Inline')),
    target_name       text        NULL CHECK (target_name IS NULL OR char_length(target_name) BETWEEN 1 AND 128),
    target_version    integer     NULL CHECK (target_version IS NULL OR (target_version >= 1 AND target_version <= 10000)),
    target_id         uuid        NULL,
    content_hash      text        NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    input_hash        text        NOT NULL CHECK (input_hash ~ '^[0-9a-f]{64}$'),
    checks            jsonb       NOT NULL
        CHECK (jsonb_typeof(checks) = 'array' AND jsonb_array_length(checks) <= 16),
    passed            boolean     NOT NULL,
    status            text        NOT NULL CHECK (status IN ('Passed', 'Failed')),
    result_hash       text        NOT NULL CHECK (result_hash ~ '^[0-9a-f]{64}$'),
    evaluator_version text        NOT NULL CHECK (char_length(evaluator_version) BETWEEN 1 AND 32),
    created_at        timestamptz NOT NULL,
    CONSTRAINT lab_evaluation_run_pkey
        PRIMARY KEY (owner_user_id, agent_id, run_id),
    CONSTRAINT lab_evaluation_run_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT lab_evaluation_run_pass_ck
        CHECK ((passed AND status = 'Passed') OR (NOT passed AND status = 'Failed'))
);

CREATE INDEX IF NOT EXISTS lab_evaluation_run_owner_time_idx
    ON sereinwhile.lab_evaluation_run (owner_user_id, agent_id, created_at DESC, run_id DESC);

COMMIT;
