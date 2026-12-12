-- SW-0008 scenario 02 assert: after the holder's session died before commit,
-- neither the state write nor the outbox write may be visible.

DO $$
DECLARE
    state_rows  bigint;
    outbox_rows bigint;
BEGIN
    SELECT count(*) INTO state_rows FROM sereinwhile.agent_state
     WHERE agent_id = '10000000-0000-4000-8000-000000000002';
    SELECT count(*) INTO outbox_rows FROM sereinwhile.outbox
     WHERE event_id = '20000000-0000-4000-8000-000000000002';

    IF state_rows <> 0 THEN
        RAISE EXCEPTION 'SW-0008-02: agent_state survived session death (rows=%)', state_rows;
    END IF;
    IF outbox_rows <> 0 THEN
        RAISE EXCEPTION 'SW-0008-02: outbox survived session death (rows=%)', outbox_rows;
    END IF;

    RAISE NOTICE 'SW-0008-02 PASS: uncommitted transaction rolled back on session death';
END $$;
