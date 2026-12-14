-- SW-0019 durable bounded tasks and tool approvals. PostgreSQL 18.
-- Forward-only; apply as one transaction.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.task (
    task_id          uuid        NOT NULL,
    owner_user_id    text        NOT NULL,
    agent_id         uuid        NOT NULL,
    title            text        NOT NULL,
    deadline         timestamptz NOT NULL,
    max_checkpoints  integer     NOT NULL CHECK (max_checkpoints BETWEEN 1 AND 64),
    state            text        NOT NULL
        CHECK (state IN ('Created', 'Running', 'Completed', 'Cancelled')),
    next_step_index  integer     NOT NULL CHECK (next_step_index >= 0),
    updated_at       timestamptz NOT NULL,
    version          bigint      NOT NULL CHECK (version >= 1),
    CONSTRAINT task_pkey PRIMARY KEY (task_id)
);

CREATE INDEX IF NOT EXISTS task_owner_idx
    ON sereinwhile.task (owner_user_id, agent_id);

CREATE TABLE IF NOT EXISTS sereinwhile.task_step (
    task_id     uuid    NOT NULL,
    ordinal     integer NOT NULL,
    step_id     text    NOT NULL,
    description text    NOT NULL,
    CONSTRAINT task_step_pkey PRIMARY KEY (task_id, ordinal),
    CONSTRAINT task_step_task_fk
        FOREIGN KEY (task_id) REFERENCES sereinwhile.task (task_id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS task_step_id_uidx
    ON sereinwhile.task_step (task_id, step_id);

CREATE TABLE IF NOT EXISTS sereinwhile.task_checkpoint (
    task_id  uuid        NOT NULL,
    ordinal  integer     NOT NULL,
    step_id  text        NOT NULL,
    output   text        NOT NULL,
    at       timestamptz NOT NULL,
    CONSTRAINT task_checkpoint_pkey PRIMARY KEY (task_id, ordinal),
    CONSTRAINT task_checkpoint_task_fk
        FOREIGN KEY (task_id) REFERENCES sereinwhile.task (task_id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS sereinwhile.task_approval (
    approval_id uuid        NOT NULL,
    task_id     uuid        NOT NULL,
    tool_name   text        NOT NULL,
    resource    text        NOT NULL,
    tool_class  text        NOT NULL
        CHECK (tool_class IN ('ReadOnly', 'Mutating', 'External')),
    reason      text        NOT NULL,
    created_at  timestamptz NOT NULL,
    expires_at  timestamptz NOT NULL,
    state       text        NOT NULL
        CHECK (state IN ('Pending', 'Approved', 'Rejected', 'Revoked')),
    decided_by  text,
    decided_at  timestamptz,
    CONSTRAINT task_approval_pkey PRIMARY KEY (approval_id),
    CONSTRAINT task_approval_task_fk
        FOREIGN KEY (task_id) REFERENCES sereinwhile.task (task_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS task_approval_task_idx
    ON sereinwhile.task_approval (task_id, state);

CREATE TABLE IF NOT EXISTS sereinwhile.tool_grant (
    grant_id        uuid        NOT NULL,
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    tool_name       text        NOT NULL,
    resource_prefix text        NOT NULL,
    tool_class      text        NOT NULL
        CHECK (tool_class IN ('ReadOnly', 'Mutating', 'External')),
    issued_at       timestamptz NOT NULL,
    expires_at      timestamptz NOT NULL,
    revoked_at      timestamptz NULL,
    version         bigint      NOT NULL CHECK (version >= 1),
    CONSTRAINT tool_grant_pkey PRIMARY KEY (grant_id)
);

CREATE INDEX IF NOT EXISTS tool_grant_scope_idx
    ON sereinwhile.tool_grant (owner_user_id, agent_id, tool_name, tool_class, expires_at);

COMMIT;
