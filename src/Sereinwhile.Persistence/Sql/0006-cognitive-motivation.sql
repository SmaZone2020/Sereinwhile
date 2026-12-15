-- SW-0070 durable motivation snapshot drives/version/update time and pending
-- reflection state for the opt-in model-driven cognitive cycle. PostgreSQL 18.
-- Forward-only; apply as one transaction. No prompt, response or private
-- reasoning content is stored here.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.cognitive_motivation (
    owner_user_id       text        NOT NULL,
    agent_id            uuid        NOT NULL,
    version             bigint      NOT NULL CHECK (version >= 0),
    updated_at          timestamptz NOT NULL,
    drives              jsonb       NOT NULL,
    pending_reflections integer     NOT NULL DEFAULT 0
        CHECK (pending_reflections >= 0 AND pending_reflections <= 64),
    CONSTRAINT cognitive_motivation_pkey PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT cognitive_motivation_agent_fk FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT cognitive_motivation_drives_ck CHECK (jsonb_typeof(drives) = 'array')
);

COMMIT;
