-- Sereinwhile relational state and transactional outbox.
-- Target: PostgreSQL 18.
-- Forward-only migration: creates missing objects and never removes existing
-- ones. Safe to re-run for the same schema version. Apply as one transaction.
-- Identifiers are immutable UUIDs; every scoped row names exactly one tenant.

BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

-- Tenancy root. Every scoped row belongs to exactly one tenant.
CREATE TABLE IF NOT EXISTS sereinwhile.tenant (
    tenant_id uuid PRIMARY KEY,
    name      text NOT NULL UNIQUE
);

-- Authoritative state owned by one tenant. The composite primary key scopes
-- the same agent_id across tenants, and `version` is the optimistic guard.
CREATE TABLE IF NOT EXISTS sereinwhile.agent_state (
    tenant_id  uuid        NOT NULL REFERENCES sereinwhile.tenant (tenant_id),
    agent_id   uuid        NOT NULL,
    status     text        NOT NULL,
    version    bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    updated_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, agent_id)
);

-- Durable outbox written in the same transaction as the state change it
-- describes. `event_id` is globally unique; `processed` is set only after a
-- consumer commits its receipt, and `processed_at` records that ack.
CREATE TABLE IF NOT EXISTS sereinwhile.outbox (
    tenant_id    uuid        NOT NULL REFERENCES sereinwhile.tenant (tenant_id),
    event_id     uuid        NOT NULL PRIMARY KEY,
    event_type   text        NOT NULL,
    payload      jsonb       NOT NULL,
    occurred_at  timestamptz NOT NULL DEFAULT now(),
    processed    boolean     NOT NULL DEFAULT false,
    processed_at timestamptz,
    CONSTRAINT outbox_ack_state_chk
        CHECK (processed = (processed_at IS NOT NULL)),
    -- Tenant-scoped target for consumer FKs; event_id remains globally unique.
    CONSTRAINT outbox_tenant_event_uk
        UNIQUE (tenant_id, event_id)
);

-- Pending scan used by recovery: one tenant's unprocessed events in order.
CREATE INDEX IF NOT EXISTS sereinwhile_outbox_pending_idx
    ON sereinwhile.outbox (tenant_id, occurred_at)
    WHERE NOT processed;

-- Projection effects produced by consumers. The receipt insert below gates
-- this insert, so an event is applied at most once per consumer and effect.
CREATE TABLE IF NOT EXISTS sereinwhile.projection_effect (
    effect_id   bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tenant_id   uuid        NOT NULL,
    event_id    uuid        NOT NULL,
    consumer_id text        NOT NULL,
    effect_key  text        NOT NULL,
    applied_at  timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT projection_effect_event_fk
        FOREIGN KEY (tenant_id, event_id)
        REFERENCES sereinwhile.outbox (tenant_id, event_id),
    CONSTRAINT projection_effect_dedupe_uidx
        UNIQUE (tenant_id, event_id, consumer_id, effect_key)
);

-- Durable consumer receipt committed before the outbox row is acked. The
-- primary key makes (tenant, event, consumer) idempotent; the tenant-scoped
-- event FK rejects a receipt that pairs its tenant with another tenant's event.
CREATE TABLE IF NOT EXISTS sereinwhile.consumer_receipt (
    tenant_id   uuid        NOT NULL,
    event_id    uuid        NOT NULL,
    consumer_id text        NOT NULL,
    received_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT consumer_receipt_pkey
        PRIMARY KEY (tenant_id, event_id, consumer_id),
    CONSTRAINT consumer_receipt_event_fk
        FOREIGN KEY (tenant_id, event_id)
        REFERENCES sereinwhile.outbox (tenant_id, event_id)
);

COMMIT;
