---
name: sereinwhile-world-model
description: Use for Sereinwhile tasks involving temporal knowledge claims. Follow repository constraints and verify the relevant evidence.
---
# Temporal knowledge claims

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0008-world-model.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Distinguish claims from verified facts and validity from observation time.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No unsupported links or cross-instance retrieval. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
