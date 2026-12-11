---
name: sereinwhile-plugin-development
description: Use for Sereinwhile tasks involving plugin contracts. Follow repository constraints and verify the relevant evidence.
---
# Plugin contracts

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/09-execution-plugins.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Review manifest, capability scopes, version, isolation and typed error handling.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Process separation is not a complete sandbox. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
