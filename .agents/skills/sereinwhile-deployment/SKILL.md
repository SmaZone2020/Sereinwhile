---
name: sereinwhile-deployment
description: Use for Sereinwhile tasks involving self-hosted deployment. Follow repository constraints and verify the relevant evidence.
---
# Self-hosted deployment

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/platform/DEPLOYMENT.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Verify independent runtime, least privilege, secrets, health and restore.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No default public management endpoint. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
