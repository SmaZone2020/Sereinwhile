-- SW-0070 durable per-Agent autonomy opt-in settings. PostgreSQL 18.
-- Forward-only; apply as one transaction. Every flag defaults to false and an
-- absent row means all autonomy is off for that Agent.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.agent_autonomy_setting (
    owner_user_id   text        NOT NULL,
    agent_id        uuid        NOT NULL,
    dreaming        boolean     NOT NULL DEFAULT false,
    cognitive       boolean     NOT NULL DEFAULT false,
    model_cognition boolean     NOT NULL DEFAULT false,
    radar           boolean     NOT NULL DEFAULT false,
    world_watch     boolean     NOT NULL DEFAULT false,
    version         bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at      timestamptz NOT NULL,
    updated_at      timestamptz NOT NULL,
    CONSTRAINT agent_autonomy_setting_pkey PRIMARY KEY (owner_user_id, agent_id),
    CONSTRAINT agent_autonomy_setting_agent_fk FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT agent_autonomy_setting_time_ck CHECK (updated_at >= created_at)
);

COMMIT;
