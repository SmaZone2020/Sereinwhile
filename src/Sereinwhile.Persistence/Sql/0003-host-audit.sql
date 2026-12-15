-- SW-0057 durable owner-scoped host audit for management, tool, radar and auth events.
-- PostgreSQL 18. Forward-only; apply as one transaction. No secret, prompt,
-- reasoning or tool argument/result may be written here.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.host_audit_event (
    audit_id         text        NOT NULL,
    owner_user_id    text        NOT NULL,
    agent_id         uuid        NULL,
    occurred_at      timestamptz NOT NULL,
    category         text        NOT NULL,
    action           text        NOT NULL,
    target_kind      text        NULL,
    target_id        text        NULL,
    resource_prefix  text        NULL,
    tool_class       text        NULL,
    outcome          text        NOT NULL,
    error_code       text        NULL,
    CONSTRAINT host_audit_event_pkey PRIMARY KEY (audit_id),
    CONSTRAINT host_audit_event_category_ck
        CHECK (category IN ('management', 'tool', 'radar', 'auth')),
    CONSTRAINT host_audit_event_action_ck CHECK (char_length(action) BETWEEN 1 AND 128),
    CONSTRAINT host_audit_event_outcome_ck CHECK (char_length(outcome) BETWEEN 1 AND 128),
    CONSTRAINT host_audit_event_target_kind_ck
        CHECK (target_kind IS NULL OR char_length(target_kind) BETWEEN 1 AND 64),
    CONSTRAINT host_audit_event_target_id_ck
        CHECK (target_id IS NULL OR char_length(target_id) BETWEEN 1 AND 256),
    CONSTRAINT host_audit_event_resource_prefix_ck
        CHECK (resource_prefix IS NULL OR char_length(resource_prefix) BETWEEN 1 AND 512),
    CONSTRAINT host_audit_event_tool_class_ck
        CHECK (tool_class IS NULL OR tool_class IN ('ReadOnly', 'Mutating', 'External')),
    CONSTRAINT host_audit_event_error_code_ck
        CHECK (error_code IS NULL OR char_length(error_code) BETWEEN 1 AND 128)
);

CREATE INDEX IF NOT EXISTS host_audit_event_owner_time_idx
    ON sereinwhile.host_audit_event (owner_user_id, occurred_at DESC, audit_id DESC);

COMMIT;
