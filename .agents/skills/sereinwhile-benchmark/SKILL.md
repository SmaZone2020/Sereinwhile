---
name: sereinwhile-benchmark
description: Use for Sereinwhile tasks involving benchmark design. Follow repository constraints and verify the relevant evidence.
---
# Benchmark design

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0018-cognitive-evaluation.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Compare equal-budget baselines and ablations with independent human ratings.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Report failures and confidence intervals, not cherry-picked examples. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
