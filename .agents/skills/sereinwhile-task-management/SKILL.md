---
name: sereinwhile-task-management
description: Use for Sereinwhile tasks involving todo workflow. Follow repository constraints and verify the relevant evidence.
---
# TODO workflow

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/DEFINITION_OF_DONE.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Resolve task dependencies, maintain status and acceptance evidence, update changelog.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never mark untested required gates done or expand scope. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
