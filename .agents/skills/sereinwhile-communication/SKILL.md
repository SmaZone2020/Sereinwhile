---
name: sereinwhile-communication
description: Use for Sereinwhile tasks involving proactive delivery. Follow repository constraints and verify the relevant evidence.
---
# Proactive delivery

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0009-proactive-communication.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Evaluate novelty, confidence, quiet hours, duplicate history and channel policy.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never send directly from a model proposal. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
