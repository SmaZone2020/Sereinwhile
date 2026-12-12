-- SW-0008 scenario 04: a consumer commits a durable receipt and its projection
-- effect, crashes before acking, then redelivers the same event. Each delivery
-- is one transaction: the receipt insert gates the effect insert, so delivery
-- and identical redelivery apply the effect exactly once. The receipt primary
-- key includes consumer_id, and the tenant-scoped event FK rejects receipts
-- that borrow another tenant's event.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000004', 'tenant-04'),
       ('00000000-0000-4000-8000-000000000041', 'tenant-04-foreign');

INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
VALUES ('00000000-0000-4000-8000-000000000004',
        '20000000-0000-4000-8000-000000000004',
        'knowledge.discovery.created', '{"discoveryId":"d4"}'),
       ('00000000-0000-4000-8000-000000000041',
        '20000000-0000-4000-8000-000000000041',
        'knowledge.discovery.created', '{"discoveryId":"d4-foreign"}');

-- First delivery commits the receipt and one projection effect, but the
-- consumer dies before acking the outbox row.
BEGIN;
WITH receipt AS (
    INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
    VALUES ('00000000-0000-4000-8000-000000000004',
            '20000000-0000-4000-8000-000000000004', 'consumer-04')
    ON CONFLICT (tenant_id, event_id, consumer_id) DO NOTHING
    RETURNING tenant_id, event_id, consumer_id
), effect AS (
    INSERT INTO sereinwhile.projection_effect
        (tenant_id, event_id, consumer_id, effect_key)
    SELECT tenant_id, event_id, consumer_id, 'discovery:d4'
      FROM receipt
    ON CONFLICT (tenant_id, event_id, consumer_id, effect_key) DO NOTHING
    RETURNING 1 AS inserted
)
SELECT (SELECT count(*) FROM receipt) AS receipt_rows,
       (SELECT count(*) FROM effect) AS effect_rows;
COMMIT;

DO $$
DECLARE
    receipts bigint;
    effects  bigint;
    pending  bigint;
BEGIN
    SELECT count(*) INTO receipts FROM sereinwhile.consumer_receipt
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND consumer_id = 'consumer-04';
    SELECT count(*) INTO effects FROM sereinwhile.projection_effect
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND consumer_id = 'consumer-04';
    SELECT count(*) INTO pending FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND NOT processed;

    IF receipts <> 1 OR effects <> 1 THEN
        RAISE EXCEPTION 'SW-0008-04: first delivery committed receipt=% effect=%',
            receipts, effects;
    END IF;
    IF pending <> 1 THEN
        RAISE EXCEPTION 'SW-0008-04: expected 1 pending event before ack, got %', pending;
    END IF;

    RAISE NOTICE 'SW-0008-04 first delivery: receipt=1 effect=1 pending=1';
END $$;

-- Identical redelivery in a new transaction: the receipt conflict returns no
-- row, so the effect insert has no source row and the committed effect count
-- stays exactly one.
BEGIN;
WITH receipt AS (
    INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
    VALUES ('00000000-0000-4000-8000-000000000004',
            '20000000-0000-4000-8000-000000000004', 'consumer-04')
    ON CONFLICT (tenant_id, event_id, consumer_id) DO NOTHING
    RETURNING tenant_id, event_id, consumer_id
), effect AS (
    INSERT INTO sereinwhile.projection_effect
        (tenant_id, event_id, consumer_id, effect_key)
    SELECT tenant_id, event_id, consumer_id, 'discovery:d4'
      FROM receipt
    ON CONFLICT (tenant_id, event_id, consumer_id, effect_key) DO NOTHING
    RETURNING 1 AS inserted
)
SELECT (SELECT count(*) FROM receipt) AS receipt_rows,
       (SELECT count(*) FROM effect) AS effect_rows;
COMMIT;

DO $$
DECLARE
    receipts bigint;
    effects  bigint;
    pending  bigint;
BEGIN
    SELECT count(*) INTO receipts FROM sereinwhile.consumer_receipt
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    SELECT count(*) INTO effects FROM sereinwhile.projection_effect
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    SELECT count(*) INTO pending FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND NOT processed;

    IF receipts <> 1 OR effects <> 1 THEN
        RAISE EXCEPTION 'SW-0008-04: redelivery changed receipt=% effect=%, expected 1 and 1',
            receipts, effects;
    END IF;
    IF pending <> 1 THEN
        RAISE EXCEPTION 'SW-0008-04: redelivery changed pending count to %', pending;
    END IF;

    RAISE NOTICE 'SW-0008-04 redelivery: receipt=1 effect=1 pending=1';
END $$;

-- A different consumer is a separate receipt. This fails if the primary key
-- is (tenant_id, event_id) instead of (tenant_id, event_id, consumer_id).
BEGIN;
WITH receipt AS (
    INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
    VALUES ('00000000-0000-4000-8000-000000000004',
            '20000000-0000-4000-8000-000000000004', 'consumer-04b')
    ON CONFLICT (tenant_id, event_id, consumer_id) DO NOTHING
    RETURNING tenant_id, event_id, consumer_id
), effect AS (
    INSERT INTO sereinwhile.projection_effect
        (tenant_id, event_id, consumer_id, effect_key)
    SELECT tenant_id, event_id, consumer_id, 'discovery:d4b'
      FROM receipt
    ON CONFLICT (tenant_id, event_id, consumer_id, effect_key) DO NOTHING
    RETURNING 1 AS inserted
)
SELECT (SELECT count(*) FROM receipt) AS receipt_rows,
       (SELECT count(*) FROM effect) AS effect_rows;
COMMIT;

DO $$
DECLARE
    receipts bigint;
    effects  bigint;
BEGIN
    SELECT count(*) INTO receipts FROM sereinwhile.consumer_receipt
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    SELECT count(*) INTO effects FROM sereinwhile.projection_effect
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';

    IF receipts <> 2 OR effects <> 2 THEN
        RAISE EXCEPTION 'SW-0008-04: expected one receipt and effect per consumer, got receipt=% effect=%',
            receipts, effects;
    END IF;

    RAISE NOTICE 'SW-0008-04 second consumer: one receipt and effect each';
END $$;

-- Ack only after the deduped delivery: exactly one pending row transitions to
-- processed with a timestamp, and the receipt and effect stay unchanged.
DO $$
DECLARE
    affected  bigint;
    acked     boolean;
    acked_at  timestamptz;
    pending   bigint;
BEGIN
    UPDATE sereinwhile.outbox
       SET processed = true,
           processed_at = now()
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND NOT processed;
    GET DIAGNOSTICS affected = ROW_COUNT;

    IF affected <> 1 THEN
        RAISE EXCEPTION 'SW-0008-04: ack affected % rows, expected 1', affected;
    END IF;

    SELECT processed, processed_at INTO acked, acked_at
      FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    IF NOT acked OR acked_at IS NULL THEN
        RAISE EXCEPTION 'SW-0008-04: ack was not persisted (processed=% at=%)',
            acked, acked_at;
    END IF;

    SELECT count(*) INTO pending FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004'
       AND NOT processed;
    IF pending <> 0 THEN
        RAISE EXCEPTION 'SW-0008-04: event still pending after ack (rows=%)', pending;
    END IF;

    RAISE NOTICE 'SW-0008-04 ack: processed with timestamp';
END $$;

-- Redelivery after ack must remain a no-op and must not clear the ack.
BEGIN;
WITH receipt AS (
    INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
    VALUES ('00000000-0000-4000-8000-000000000004',
            '20000000-0000-4000-8000-000000000004', 'consumer-04')
    ON CONFLICT (tenant_id, event_id, consumer_id) DO NOTHING
    RETURNING tenant_id, event_id, consumer_id
), effect AS (
    INSERT INTO sereinwhile.projection_effect
        (tenant_id, event_id, consumer_id, effect_key)
    SELECT tenant_id, event_id, consumer_id, 'discovery:d4'
      FROM receipt
    ON CONFLICT (tenant_id, event_id, consumer_id, effect_key) DO NOTHING
    RETURNING 1 AS inserted
)
SELECT (SELECT count(*) FROM receipt) AS receipt_rows,
       (SELECT count(*) FROM effect) AS effect_rows;
COMMIT;

DO $$
DECLARE
    receipts bigint;
    effects  bigint;
    acked    boolean;
BEGIN
    SELECT count(*) INTO receipts FROM sereinwhile.consumer_receipt
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    SELECT count(*) INTO effects FROM sereinwhile.projection_effect
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';
    SELECT processed INTO acked FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000004'
       AND event_id = '20000000-0000-4000-8000-000000000004';

    IF receipts <> 2 OR effects <> 2 THEN
        RAISE EXCEPTION 'SW-0008-04: post-ack redelivery changed receipt=% effect=%',
            receipts, effects;
    END IF;
    IF NOT acked THEN
        RAISE EXCEPTION 'SW-0008-04: post-ack redelivery cleared the ack';
    END IF;

    RAISE NOTICE 'SW-0008-04 post-ack redelivery: no change, ack preserved';
END $$;

-- A receipt that pairs the local tenant with another tenant's event is
-- rejected by the composite event FK.
DO $$
DECLARE
    rejected boolean := false;
BEGIN
    BEGIN
        INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
        VALUES ('00000000-0000-4000-8000-000000000004',
                '20000000-0000-4000-8000-000000000041', 'consumer-04');
    EXCEPTION WHEN foreign_key_violation THEN
        rejected := true;
    END;
    IF NOT rejected THEN
        RAISE EXCEPTION 'SW-0008-04: foreign-tenant event receipt was accepted';
    END IF;

    -- The reverse pairing is also rejected: a foreign tenant cannot claim the
    -- local event, so the FK is tenant-scoped rather than event-only.
    rejected := false;
    BEGIN
        INSERT INTO sereinwhile.consumer_receipt (tenant_id, event_id, consumer_id)
        VALUES ('00000000-0000-4000-8000-000000000041',
                '20000000-0000-4000-8000-000000000004', 'consumer-04');
    EXCEPTION WHEN foreign_key_violation THEN
        rejected := true;
    END;
    IF NOT rejected THEN
        RAISE EXCEPTION 'SW-0008-04: foreign-tenant receipt was accepted';
    END IF;

    RAISE NOTICE 'SW-0008-04 PASS: receipt+effect applied once, ack persisted, foreign tenant rejected';
END $$;
