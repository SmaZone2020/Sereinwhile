-- SW-0008 scenario 06 session B: commits the winning update first, bumping
-- version 1 -> 2.

BEGIN;

UPDATE sereinwhile.agent_state
   SET status = 'Running', version = version + 1, updated_at = now()
 WHERE tenant_id = '00000000-0000-4000-8000-000000000007'
   AND agent_id  = '10000000-0000-4000-8000-000000000007'
   AND version   = 1;

COMMIT;
