---
name: sereinwhile-cognitive-lab
description: Use for Sereinwhile tasks involving controlled experiments. Follow repository constraints and verify the relevant evidence.
---
# Controlled experiments

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0018-cognitive-evaluation.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Fix model, budget, corpus and random seed; log all trials and uncertainty.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No unsupported performance claims. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
