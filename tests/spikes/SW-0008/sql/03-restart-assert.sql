-- SW-0008 scenario 03 assert: committed state and outbox must survive a real
-- restart, so a consumer can resume after commit.

DO $$
DECLARE
    state_rows  bigint;
    outbox_rows bigint;
    st          text;
BEGIN
    SELECT count(*), max(status) INTO state_rows, st FROM sereinwhile.agent_state
     WHERE tenant_id = '00000000-0000-4000-8000-000000000003'
       AND agent_id  = '10000000-0000-4000-8000-000000000003';
    SELECT count(*) INTO outbox_rows FROM sereinwhile.outbox
     WHERE tenant_id = '00000000-0000-4000-8000-000000000003'
       AND event_id  = '20000000-0000-4000-8000-000000000003'
       AND NOT processed;

    IF state_rows <> 1 OR st <> 'Running' THEN
        RAISE EXCEPTION 'SW-0008-03: state not durable (rows=% status=%)', state_rows, st;
    END IF;
    IF outbox_rows <> 1 THEN
        RAISE EXCEPTION 'SW-0008-03: outbox not durable (rows=%)', outbox_rows;
    END IF;

    RAISE NOTICE 'SW-0008-03 PASS: committed state and outbox durable';
END $$;
