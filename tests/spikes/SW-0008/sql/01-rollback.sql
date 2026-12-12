-- SW-0008 scenario 01: one transaction writes state and outbox, then fails.
-- Both writes must roll back together. The inner BEGIN/EXCEPTION block is a
-- subtransaction that models the application's unit-of-work transaction.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000001', 'tenant-01');

DO $$
DECLARE
    state_rows  bigint;
    outbox_rows bigint;
BEGIN
    BEGIN
        -- Authoritative state and its outbox event in one transaction.
        INSERT INTO sereinwhile.agent_state (tenant_id, agent_id, status, version)
        VALUES ('00000000-0000-4000-8000-000000000001',
                '10000000-0000-4000-8000-000000000001', 'Running', 1);

        INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
        VALUES ('00000000-0000-4000-8000-000000000001',
                '20000000-0000-4000-8000-000000000001',
                'agent.status.changed', '{"to":"Running"}');

        -- Injected failure: duplicate event_id aborts the subtransaction.
        INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
        VALUES ('00000000-0000-4000-8000-000000000001',
                '20000000-0000-4000-8000-000000000001',
                'agent.status.changed', '{"dup":true}');
    EXCEPTION WHEN unique_violation THEN
        NULL; -- expected; the whole subtransaction rolled back
    END;

    SELECT count(*) INTO state_rows FROM sereinwhile.agent_state
     WHERE agent_id = '10000000-0000-4000-8000-000000000001';
    SELECT count(*) INTO outbox_rows FROM sereinwhile.outbox
     WHERE event_id = '20000000-0000-4000-8000-000000000001';

    IF state_rows <> 0 THEN
        RAISE EXCEPTION 'SW-0008-01: agent_state survived the rollback (rows=%)', state_rows;
    END IF;
    IF outbox_rows <> 0 THEN
        RAISE EXCEPTION 'SW-0008-01: outbox survived the rollback (rows=%)', outbox_rows;
    END IF;

    RAISE NOTICE 'SW-0008-01 PASS: state and outbox rolled back together';
END $$;
