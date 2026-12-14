-- SW-0048 durable proactive Inbox. PostgreSQL 18. Forward-only.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.inbox_item (
    owner_user_id    text        NOT NULL,
    agent_id         uuid        NOT NULL,
    message_id       uuid        NOT NULL,
    dedupe_key       text        NOT NULL,
    kind             text        NOT NULL,
    created_at       timestamptz NOT NULL,
    status           text        NOT NULL,
    reason           text        NULL,
    updated_at       timestamptz NOT NULL,
    message_json     jsonb       NOT NULL,
    receipt_json     jsonb       NULL,
    CONSTRAINT inbox_item_pkey PRIMARY KEY (owner_user_id, agent_id, message_id),
    CONSTRAINT inbox_item_dedupe_uk UNIQUE (owner_user_id, agent_id, dedupe_key)
);

CREATE INDEX IF NOT EXISTS inbox_item_scope_idx
    ON sereinwhile.inbox_item (owner_user_id, agent_id, created_at, message_id);

COMMIT;
