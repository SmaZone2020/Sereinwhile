---
name: sereinwhile-scheduler
description: Use for Sereinwhile tasks involving durable wake and leases. Follow repository constraints and verify the relevant evidence.
---
# Durable wake and leases

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0004-cognitive-scheduler.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Verify due-time, lease, idempotency, budget reservation and restart behavior.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No catch-up storms or unbounded wake loops. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
