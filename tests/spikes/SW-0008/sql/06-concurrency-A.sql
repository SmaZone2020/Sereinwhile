-- SW-0008 scenario 06 session A: reads version 1, holds, then applies a stale
-- optimistic update that must match zero rows after session B commits first.
-- application_name lets the runner wait until this session is holding.

SELECT set_config('application_name', 'sw0008-06-A', false);

BEGIN;

-- A captures the current version (1) and will retry with that stale value.
SELECT version FROM sereinwhile.agent_state
 WHERE tenant_id = '00000000-0000-4000-8000-000000000007'
   AND agent_id  = '10000000-0000-4000-8000-000000000007';

-- Hold the transaction so B can commit first.
SELECT pg_sleep(15);

DO $$
DECLARE
    affected bigint;
    v        bigint;
    s        text;
BEGIN
    -- Stale write guarded by the expected version read above.
    UPDATE sereinwhile.agent_state
       SET status = 'Stopped', version = version + 1, updated_at = now()
     WHERE tenant_id = '00000000-0000-4000-8000-000000000007'
       AND agent_id  = '10000000-0000-4000-8000-000000000007'
       AND version   = 1;
    GET DIAGNOSTICS affected = ROW_COUNT;

    IF affected <> 0 THEN
        RAISE EXCEPTION 'SW-0008-06: stale update affected % rows (expected 0)', affected;
    END IF;

    SELECT version, status INTO v, s FROM sereinwhile.agent_state
     WHERE tenant_id = '00000000-0000-4000-8000-000000000007'
       AND agent_id  = '10000000-0000-4000-8000-000000000007';

    IF v <> 2 OR s <> 'Running' THEN
        RAISE EXCEPTION 'SW-0008-06: unexpected final state (version=% status=%)', v, s;
    END IF;

    RAISE NOTICE 'SW-0008-06 PASS: optimistic guard rejected stale write (version=% status=%)', v, s;
END $$;

COMMIT;
