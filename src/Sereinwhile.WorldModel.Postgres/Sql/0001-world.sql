-- SW-0020 durable temporal world model. PostgreSQL 18. Forward-only.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.world_claim (
    owner_user_id      text        NOT NULL,
    agent_id           uuid        NOT NULL,
    project_id         text        NOT NULL,
    claim_id           uuid        NOT NULL,
    subject            text        NOT NULL,
    predicate          text        NOT NULL,
    value              text        NOT NULL,
    valid_from         timestamptz NOT NULL,
    valid_until        timestamptz,
    source_kind        text        NOT NULL,
    source_reference   text        NOT NULL,
    source_hash        text        NOT NULL,
    source_observed_at timestamptz NOT NULL,
    status             text        NOT NULL
        CHECK (status IN ('Active', 'Superseded', 'Deleted')),
    version            bigint      NOT NULL CHECK (version >= 1),
    created_at         timestamptz NOT NULL,
    CONSTRAINT world_claim_pkey
        PRIMARY KEY (owner_user_id, agent_id, project_id, claim_id),
    CONSTRAINT world_claim_validity_chk
        CHECK (valid_until IS NULL OR valid_until > valid_from)
);

CREATE INDEX IF NOT EXISTS world_claim_recall_idx
    ON sereinwhile.world_claim
        (owner_user_id, agent_id, project_id, status, valid_from, valid_until);

CREATE INDEX IF NOT EXISTS world_claim_conflict_idx
    ON sereinwhile.world_claim
        (owner_user_id, agent_id, project_id, subject, predicate, status);

CREATE TABLE IF NOT EXISTS sereinwhile.world_derived_from (
    owner_user_id text NOT NULL,
    agent_id      uuid NOT NULL,
    project_id    text NOT NULL,
    claim_id      uuid NOT NULL,
    derived_from  uuid NOT NULL,
    CONSTRAINT world_derived_from_pkey
        PRIMARY KEY (owner_user_id, agent_id, project_id, claim_id, derived_from),
    CONSTRAINT world_derived_from_claim_fk
        FOREIGN KEY (owner_user_id, agent_id, project_id, claim_id)
        REFERENCES sereinwhile.world_claim (owner_user_id, agent_id, project_id, claim_id)
        ON DELETE CASCADE,
    CONSTRAINT world_derived_from_parent_fk
        FOREIGN KEY (owner_user_id, agent_id, project_id, derived_from)
        REFERENCES sereinwhile.world_claim (owner_user_id, agent_id, project_id, claim_id)
        ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS world_derived_from_parent_idx
    ON sereinwhile.world_derived_from (owner_user_id, agent_id, project_id, derived_from);

COMMIT;
