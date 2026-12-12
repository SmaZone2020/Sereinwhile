-- SW-0008 scenario 07: event_id is globally unique, not merely unique within
-- one tenant. A duplicate event in the same tenant and in a different tenant
-- must both be rejected by the outbox key.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000008', 'tenant-08'),
       ('00000000-0000-4000-8000-000000000009', 'tenant-09');

INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
VALUES ('00000000-0000-4000-8000-000000000008',
        '20000000-0000-4000-8000-000000000008',
        'task.changed', '{"taskId":"t8"}');

DO $$
DECLARE
    rejected_same  boolean := false;
    rejected_cross boolean := false;
    total          bigint;
BEGIN
    -- Same tenant and event_id.
    BEGIN
        INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
        VALUES ('00000000-0000-4000-8000-000000000008',
                '20000000-0000-4000-8000-000000000008',
                'task.changed', '{"dup":true}');
    EXCEPTION WHEN unique_violation THEN
        rejected_same := true;
    END;

    -- Different tenant, same event_id: event IDs are global.
    BEGIN
        INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
        VALUES ('00000000-0000-4000-8000-000000000009',
                '20000000-0000-4000-8000-000000000008',
                'task.changed', '{"dup":true}');
    EXCEPTION WHEN unique_violation THEN
        rejected_cross := true;
    END;

    IF NOT rejected_same THEN
        RAISE EXCEPTION 'SW-0008-07: duplicate event_id in the same tenant was accepted';
    END IF;
    IF NOT rejected_cross THEN
        RAISE EXCEPTION 'SW-0008-07: duplicate event_id across tenants was accepted';
    END IF;

    SELECT count(*) INTO total FROM sereinwhile.outbox
     WHERE event_id = '20000000-0000-4000-8000-000000000008';
    IF total <> 1 THEN
        RAISE EXCEPTION 'SW-0008-07: expected 1 event, got %', total;
    END IF;

    RAISE NOTICE 'SW-0008-07 PASS: event_id is globally unique across tenants';
END $$;
