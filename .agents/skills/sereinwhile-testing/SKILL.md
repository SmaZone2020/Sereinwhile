---
name: sereinwhile-testing
description: Use for Sereinwhile tasks involving deterministic tests. Follow repository constraints and verify the relevant evidence.
---
# Deterministic tests

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/TESTING.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Choose unit/integration/contract/E2E cases; record actual commands and failures.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No default paid or private live calls. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
