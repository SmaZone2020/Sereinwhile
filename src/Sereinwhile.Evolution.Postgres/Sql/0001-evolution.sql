-- SW-0023 durable evolution proposals and lab experiments. PostgreSQL 18.
-- Forward-only; apply as one transaction.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.evolution_proposal (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    proposal_id   uuid        NOT NULL,
    kind          text        NOT NULL
        CHECK (kind IN ('Skill', 'Prompt', 'Rule', 'Plugin')),
    title         text        NOT NULL,
    rationale     text        NOT NULL,
    source_hash   text        NOT NULL,
    state         text        NOT NULL
        CHECK (state IN ('Draft', 'Approved', 'Rejected', 'Applied', 'Revoked')),
    reviewer      text,
    updated_at    timestamptz NOT NULL,
    version       bigint      NOT NULL CHECK (version >= 1),
    CONSTRAINT evolution_proposal_pkey
        PRIMARY KEY (owner_user_id, agent_id, proposal_id),
    CONSTRAINT evolution_proposal_source_hash_chk
        CHECK (length(source_hash) = 64)
);

CREATE TABLE IF NOT EXISTS sereinwhile.evolution_experiment (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    experiment_id uuid        NOT NULL,
    proposal_id   uuid        NOT NULL,
    hypothesis    text        NOT NULL,
    metrics       text        NOT NULL,
    state         text        NOT NULL
        CHECK (state IN ('Planned', 'Running', 'Completed', 'Aborted')),
    updated_at    timestamptz NOT NULL,
    CONSTRAINT evolution_experiment_pkey
        PRIMARY KEY (owner_user_id, agent_id, experiment_id),
    CONSTRAINT evolution_experiment_proposal_fk
        FOREIGN KEY (owner_user_id, agent_id, proposal_id)
        REFERENCES sereinwhile.evolution_proposal (owner_user_id, agent_id, proposal_id)
        ON DELETE RESTRICT
);

COMMIT;
