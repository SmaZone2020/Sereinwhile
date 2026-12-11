---
name: sereinwhile-release
description: Use for Sereinwhile tasks involving release gates. Follow repository constraints and verify the relevant evidence.
---
# Release gates

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/GIT_CONVENTIONS.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Check changelog, license, clean tree, migration, tests and explicit release authorization.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not create or move tags without approval. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
