-- SW-0021 durable profile, persona and plugin installation. PostgreSQL 18.
-- Forward-only; apply as one transaction.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.profile_persona (
    owner_user_id         text        NOT NULL,
    agent_id              uuid        NOT NULL,
    persona_id            uuid        NOT NULL,
    name                  text        NOT NULL,
    tone                  text        NOT NULL,
    instructions          text[]      NOT NULL,
    requested_permissions text[]      NOT NULL,
    approved_by           text        NOT NULL,
    activated_at          timestamptz NOT NULL,
    version               bigint      NOT NULL CHECK (version >= 1),
    CONSTRAINT profile_persona_pkey PRIMARY KEY (owner_user_id, agent_id)
);

CREATE TABLE IF NOT EXISTS sereinwhile.profile_fact (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    fact_key      text        NOT NULL,
    value         text        NOT NULL,
    source        text        NOT NULL,
    updated_at    timestamptz NOT NULL,
    version       bigint      NOT NULL CHECK (version >= 1),
    CONSTRAINT profile_fact_pkey PRIMARY KEY (owner_user_id, agent_id, fact_key)
);

CREATE TABLE IF NOT EXISTS sereinwhile.profile_plugin (
    owner_user_id  text        NOT NULL,
    agent_id       uuid        NOT NULL,
    plugin_id      uuid        NOT NULL,
    plugin_version text        NOT NULL,
    content_hash   text        NOT NULL,
    protocol_version text      NOT NULL,
    capabilities   text[]      NOT NULL,
    state          text        NOT NULL
        CHECK (state IN ('Installed', 'Enabled', 'Disabled', 'Revoked')),
    updated_at     timestamptz NOT NULL,
    revision       bigint      NOT NULL CHECK (revision >= 1),
    CONSTRAINT profile_plugin_pkey PRIMARY KEY (owner_user_id, agent_id, plugin_id)
);

COMMIT;
