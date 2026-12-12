-- SW-0008 scenario 06 setup: an agent_state row at version 1.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000007', 'tenant-07');

INSERT INTO sereinwhile.agent_state (tenant_id, agent_id, status, version)
VALUES ('00000000-0000-4000-8000-000000000007',
        '10000000-0000-4000-8000-000000000007', 'Paused', 1);
