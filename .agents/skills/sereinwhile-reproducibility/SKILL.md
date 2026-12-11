---
name: sereinwhile-reproducibility
description: Use for Sereinwhile tasks involving research reproducibility. Follow repository constraints and verify the relevant evidence.
---
# Research reproducibility

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0018-cognitive-evaluation.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Record dataset version, model/config, prompt hashes, seeds, evaluator and metric definitions.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No private data or hidden reasoning in released datasets. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
