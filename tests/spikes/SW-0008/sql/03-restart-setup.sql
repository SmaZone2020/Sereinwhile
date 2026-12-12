-- SW-0008 scenario 03 setup: commit state and outbox together. The runner
-- then performs a real PostgreSQL restart before re-asserting durability.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000003', 'tenant-03');

BEGIN;

INSERT INTO sereinwhile.agent_state (tenant_id, agent_id, status, version)
VALUES ('00000000-0000-4000-8000-000000000003',
        '10000000-0000-4000-8000-000000000003', 'Running', 1);

INSERT INTO sereinwhile.outbox (tenant_id, event_id, event_type, payload)
VALUES ('00000000-0000-4000-8000-000000000003',
        '20000000-0000-4000-8000-000000000003',
        'agent.status.changed', '{"to":"Running"}');

COMMIT;
