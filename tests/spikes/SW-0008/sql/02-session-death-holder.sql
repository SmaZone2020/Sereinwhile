-- SW-0008 scenario 02 holder: begins a transaction that writes state and
-- outbox, then sleeps before COMMIT. The runner terminates this backend to
-- simulate a session dying before commit. application_name lets the runner
-- locate and terminate this specific backend.

SELECT set_config('application_name', 'sw0008-02-holder', false);

BEGIN;

INSERT INTO sereinwhile.agent_state (tenant_id, agent_id, status, version)
VALUES ('00000000-0000-4000-8000-000000000002',
        '10000000-0000-4000-8000-000000000002', 'Running', 1);

INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
VALUES ('00000000-0000-4000-8000-000000000002',
        '20000000-0000-4000-8000-000000000002',
        'agent.status.changed', '{"to":"Running"}');

-- Hold the uncommitted transaction open until the runner terminates us.
SELECT pg_sleep(30);

COMMIT;
