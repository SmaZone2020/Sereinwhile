-- SW-0055 persisted owner credential and hashed owner sessions. PostgreSQL 18.
-- Forward-only; apply as one transaction. No plaintext credential or session
-- token is stored; the setup code remains ephemeral in Host memory only.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.owner_credential (
    owner_user_id   text        NOT NULL,
    credential_hash text        NOT NULL,
    created_at      timestamptz NOT NULL,
    updated_at      timestamptz NOT NULL,
    CONSTRAINT owner_credential_pkey PRIMARY KEY (owner_user_id),
    CONSTRAINT owner_credential_hash_nonempty CHECK (char_length(credential_hash) > 0)
);

CREATE TABLE IF NOT EXISTS sereinwhile.owner_session (
    token_hash    text        NOT NULL,
    owner_user_id text        NOT NULL,
    created_at    timestamptz NOT NULL,
    expires_at    timestamptz NOT NULL,
    CONSTRAINT owner_session_pkey PRIMARY KEY (token_hash),
    CONSTRAINT owner_session_hash_nonempty CHECK (char_length(token_hash) > 0),
    CONSTRAINT owner_session_time CHECK (expires_at > created_at),
    CONSTRAINT owner_session_credential_fk FOREIGN KEY (owner_user_id)
        REFERENCES sereinwhile.owner_credential (owner_user_id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS owner_session_owner_idx
    ON sereinwhile.owner_session (owner_user_id);

CREATE INDEX IF NOT EXISTS owner_session_expires_idx
    ON sereinwhile.owner_session (expires_at);

COMMIT;
