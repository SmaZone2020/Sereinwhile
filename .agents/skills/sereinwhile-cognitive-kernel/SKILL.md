---
name: sereinwhile-cognitive-kernel
description: Use for Sereinwhile tasks involving four-worker cognitive loop. Follow repository constraints and verify the relevant evidence.
---
# Four-worker cognitive loop

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/04-cognitive-engine.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Trace event to proposal to validated commit or rest; use a fake clock and mock provider.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never equate worker output with authorization. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
