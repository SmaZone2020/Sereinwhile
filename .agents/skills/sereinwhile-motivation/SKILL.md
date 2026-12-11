---
name: sereinwhile-motivation
description: Use for Sereinwhile tasks involving drive and utility evaluation. Follow repository constraints and verify the relevant evidence.
---
# Drive and utility evaluation

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/04-cognitive-engine.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Test decay, saturation, bounded scores and rest threshold with fixed inputs.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never trade authorization for utility. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
