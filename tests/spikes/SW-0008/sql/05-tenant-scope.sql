-- SW-0008 scenario 05: two tenants own state for the SAME agent_id. The
-- composite key and tenant-scoped reads keep them isolated.

INSERT INTO sereinwhile.tenant (tenant_id, name)
VALUES ('00000000-0000-4000-8000-000000000005', 'tenant-05'),
       ('00000000-0000-4000-8000-000000000006', 'tenant-06');

-- Same agent_id under two tenants: no collision, independent rows.
INSERT INTO sereinwhile.agent_state (tenant_id, agent_id, status, version)
VALUES ('00000000-0000-4000-8000-000000000005',
        '10000000-0000-4000-8000-000000000005', 'Running', 1),
       ('00000000-0000-4000-8000-000000000006',
        '10000000-0000-4000-8000-000000000005', 'Paused', 1);

DO $$
DECLARE
    t5_rows  bigint;
    t6_rows  bigint;
    unscoped bigint;
BEGIN
    SELECT count(*) INTO t5_rows FROM sereinwhile.agent_state
     WHERE tenant_id = '00000000-0000-4000-8000-000000000005';
    SELECT count(*) INTO t6_rows FROM sereinwhile.agent_state
     WHERE tenant_id = '00000000-0000-4000-8000-000000000006';

    IF t5_rows <> 1 OR t6_rows <> 1 THEN
        RAISE EXCEPTION 'SW-0008-05: tenant isolation wrong (t5=% t6=%)', t5_rows, t6_rows;
    END IF;

    -- A tenant-scoped read returns only the tenant's own row.
    IF (SELECT count(*) FROM sereinwhile.agent_state
        WHERE tenant_id = '00000000-0000-4000-8000-000000000005'
          AND agent_id  = '10000000-0000-4000-8000-000000000005') <> 1 THEN
        RAISE EXCEPTION 'SW-0008-05: scoped read did not return exactly one row';
    END IF;

    -- Without a tenant filter the same agent_id maps to two rows, which is
    -- why every access path must be tenant-scoped.
    SELECT count(*) INTO unscoped FROM sereinwhile.agent_state
     WHERE agent_id = '10000000-0000-4000-8000-000000000005';
    IF unscoped <> 2 THEN
        RAISE EXCEPTION 'SW-0008-05: expected 2 rows without tenant filter, got %', unscoped;
    END IF;

    RAISE NOTICE 'SW-0008-05 PASS: tenant scope isolates identical agent_id';
END $$;
