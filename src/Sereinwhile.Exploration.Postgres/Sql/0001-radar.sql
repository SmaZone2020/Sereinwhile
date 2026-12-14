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

CREATE TABLE IF NOT EXISTS sereinwhile.radar_topic (
    owner_user_id          text        NOT NULL,
    agent_id               uuid        NOT NULL,
    topic_id               uuid        NOT NULL,
    question               text        NOT NULL,
    allowed_source_classes jsonb       NOT NULL,
    max_sources            integer     NOT NULL CHECK (max_sources > 0),
    max_discoveries        integer     NOT NULL CHECK (max_discoveries > 0),
    deadline               timestamptz NOT NULL,
    min_confidence         double precision NOT NULL
        CHECK (min_confidence >= 0 AND min_confidence <= 1),
    opted_in               boolean     NOT NULL,
    expires_at             timestamptz NULL,
    last_explored_at       timestamptz NULL,
    created_at             timestamptz NOT NULL,
    updated_at             timestamptz NOT NULL,
    CONSTRAINT radar_topic_pkey PRIMARY KEY (owner_user_id, agent_id, topic_id),
    CONSTRAINT radar_topic_question_len CHECK (char_length(question) BETWEEN 1 AND 2000)
);

CREATE INDEX IF NOT EXISTS radar_topic_opted_in_idx
    ON sereinwhile.radar_topic (owner_user_id, opted_in, deadline);

COMMIT;
