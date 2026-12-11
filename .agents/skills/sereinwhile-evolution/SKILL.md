---
name: sereinwhile-evolution
description: Use for Sereinwhile tasks involving reviewed improvements. Follow repository constraints and verify the relevant evidence.
---
# Reviewed improvements

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/15-evolution-time-radar.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Draft improvement, evaluate in shadow mode, request approval, monitor and rollback.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No self-modification of permissions or automatic installation. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
