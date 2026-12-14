-- SW-0014 durable Radar discoveries. PostgreSQL 18. Forward-only.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.radar_discovery (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    topic_id      uuid        NOT NULL,
    discovery_id  uuid        NOT NULL,
    url           text        NOT NULL,
    title         text        NOT NULL,
    content_hash  text        NOT NULL,
    published_at  timestamptz NOT NULL,
    observed_at   timestamptz NOT NULL,
    confidence    double precision NOT NULL
        CHECK (confidence >= 0 AND confidence <= 1),
    source_class  text        NOT NULL,
    CONSTRAINT radar_discovery_pkey
        PRIMARY KEY (owner_user_id, agent_id, topic_id, discovery_id),
    CONSTRAINT radar_discovery_url_uidx
        UNIQUE (owner_user_id, agent_id, topic_id, url)
);

CREATE INDEX IF NOT EXISTS radar_discovery_topic_idx
    ON sereinwhile.radar_discovery (owner_user_id, agent_id, topic_id, published_at, discovery_id);

COMMIT;
