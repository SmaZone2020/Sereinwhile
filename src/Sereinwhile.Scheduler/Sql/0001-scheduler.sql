-- SW-0012 durable cognitive scheduler and checkpoint.
-- PostgreSQL 18. Forward-only; apply as one transaction.
-- The scheduler-local agent row holds pause and hard budget state. A later
-- control-plane adapter must synchronize pause and budget limits from SW-0013.

BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.scheduler_agent (
    owner_user_id  text        NOT NULL,
    agent_id       uuid        NOT NULL,
    available      boolean     NOT NULL DEFAULT true,
    budget_limit   bigint      NOT NULL CHECK (budget_limit >= 0),
    reserved_units bigint      NOT NULL DEFAULT 0 CHECK (reserved_units >= 0),
    used_units     bigint      NOT NULL DEFAULT 0 CHECK (used_units >= 0),
    version        bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    updated_at     timestamptz NOT NULL,
    CONSTRAINT scheduler_agent_pkey PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT scheduler_agent_budget_chk
        CHECK (reserved_units + used_units <= budget_limit)
);

CREATE TABLE IF NOT EXISTS sereinwhile.scheduler_wake (
    owner_user_id  text        NOT NULL,
    agent_id       uuid        NOT NULL,
    task_id        uuid        NOT NULL,
    task_key       text        NOT NULL,
    due_at         timestamptz NOT NULL,
    reason         text        NOT NULL,
    state          text        NOT NULL
        CHECK (state IN ('Pending', 'Leased', 'Completed', 'Failed')),
    lease_owner    text,
    lease_until    timestamptz,
    attempt        integer     NOT NULL DEFAULT 0 CHECK (attempt >= 0),
    cost_units     bigint      NOT NULL CHECK (cost_units >= 0),
    reserved_units bigint      NOT NULL DEFAULT 0 CHECK (reserved_units >= 0),
    version        bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at     timestamptz NOT NULL,
    updated_at     timestamptz NOT NULL,
    CONSTRAINT scheduler_wake_pkey PRIMARY KEY (owner_user_id, agent_id, task_id),
    CONSTRAINT scheduler_wake_key_uk UNIQUE (owner_user_id, agent_id, task_key),
    CONSTRAINT scheduler_wake_lease_chk
        CHECK ((state = 'Leased') = (lease_owner IS NOT NULL AND lease_until IS NOT NULL)),
    CONSTRAINT scheduler_wake_reserved_chk CHECK (reserved_units <= cost_units),
    CONSTRAINT scheduler_wake_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.scheduler_agent (owner_user_id, agent_id)
);

CREATE INDEX IF NOT EXISTS sereinwhile_scheduler_due_idx
    ON sereinwhile.scheduler_wake (owner_user_id, agent_id, due_at, task_id)
    WHERE state IN ('Pending', 'Leased');

CREATE TABLE IF NOT EXISTS sereinwhile.scheduler_checkpoint (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    task_id       uuid        NOT NULL,
    payload       text        NOT NULL,
    version       bigint      NOT NULL CHECK (version >= 1),
    updated_at    timestamptz NOT NULL,
    CONSTRAINT scheduler_checkpoint_pkey
        PRIMARY KEY (owner_user_id, agent_id, task_id),
    CONSTRAINT scheduler_checkpoint_wake_fk
        FOREIGN KEY (owner_user_id, agent_id, task_id)
        REFERENCES sereinwhile.scheduler_wake (owner_user_id, agent_id, task_id)
        ON DELETE CASCADE
);

COMMIT;
