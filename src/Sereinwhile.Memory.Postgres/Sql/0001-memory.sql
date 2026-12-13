-- SW-0016 durable memory facts. PostgreSQL 18. Forward-only; apply as one transaction.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.memory_fact (
    owner_user_id      text        NOT NULL,
    agent_id           uuid        NOT NULL,
    memory_id          uuid        NOT NULL,
    subject            text        NOT NULL,
    predicate          text        NOT NULL,
    value              text        NOT NULL,
    valid_from         timestamptz NOT NULL,
    valid_until        timestamptz,
    source_id          text        NOT NULL,
    source_kind        text        NOT NULL,
    source_reference   text        NOT NULL,
    source_observed_at timestamptz NOT NULL,
    source_confidence  double precision NOT NULL
        CHECK (source_confidence >= 0 AND source_confidence <= 1),
    status             text        NOT NULL
        CHECK (status IN ('Active', 'Superseded', 'Deleted')),
    excluded_until     timestamptz,
    version            bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at         timestamptz NOT NULL,
    updated_at         timestamptz NOT NULL,
    CONSTRAINT memory_fact_pkey PRIMARY KEY (owner_user_id, agent_id, memory_id),
    CONSTRAINT memory_fact_validity_chk
        CHECK (valid_until IS NULL OR valid_until > valid_from)
);

CREATE INDEX IF NOT EXISTS memory_fact_recall_idx
    ON sereinwhile.memory_fact (owner_user_id, agent_id, status, valid_from, valid_until);

CREATE INDEX IF NOT EXISTS memory_fact_conflict_idx
    ON sereinwhile.memory_fact (owner_user_id, agent_id, subject, predicate, status);

CREATE TABLE IF NOT EXISTS sereinwhile.memory_derived_from (
    owner_user_id text NOT NULL,
    agent_id      uuid NOT NULL,
    memory_id     uuid NOT NULL,
    derived_from  uuid NOT NULL,
    CONSTRAINT memory_derived_from_pkey
        PRIMARY KEY (owner_user_id, agent_id, memory_id, derived_from),
    CONSTRAINT memory_derived_from_fact_fk
        FOREIGN KEY (owner_user_id, agent_id, memory_id)
        REFERENCES sereinwhile.memory_fact (owner_user_id, agent_id, memory_id)
        ON DELETE CASCADE
);

COMMIT;
