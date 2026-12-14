-- SW-0045 durable cognitive blackboard, events and committed action. PostgreSQL 18. Forward-only.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.cognitive_state (
    owner_user_id       text        NOT NULL,
    agent_id            uuid        NOT NULL,
    version             bigint      NOT NULL DEFAULT 0 CHECK (version >= 0),
    focus               text        NULL,
    pending_reflections integer     NOT NULL DEFAULT 0 CHECK (pending_reflections >= 0),
    updated_at          timestamptz NOT NULL,
    CONSTRAINT cognitive_state_pkey PRIMARY KEY (owner_user_id, agent_id)
);

CREATE TABLE IF NOT EXISTS sereinwhile.cognitive_event (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    event_id      text        NOT NULL,
    kind          text        NOT NULL,
    summary       text        NOT NULL,
    occurred_at   timestamptz NOT NULL,
    recorded_at   timestamptz NOT NULL,
    CONSTRAINT cognitive_event_pkey PRIMARY KEY (owner_user_id, agent_id, event_id),
    CONSTRAINT cognitive_event_state_fk FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.cognitive_state (owner_user_id, agent_id) ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS sereinwhile.cognitive_commit (
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    proposal_id     text        NOT NULL,
    action          text        NOT NULL,
    scope           text        NOT NULL,
    expected_outcome text       NOT NULL,
    version         bigint      NOT NULL CHECK (version >= 1),
    committed_at    timestamptz NOT NULL,
    CONSTRAINT cognitive_commit_pkey PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT cognitive_commit_state_fk FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.cognitive_state (owner_user_id, agent_id) ON DELETE CASCADE
);

COMMIT;
