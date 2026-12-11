---
name: sereinwhile-architecture
description: Use for Sereinwhile tasks involving architecture boundaries. Follow repository constraints and verify the relevant evidence.
---
# Architecture boundaries

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/03-system-architecture.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Identify the aggregate owner and dependency direction; map command, event, and projection.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Reject cyclic dependencies and client-owned runtime state. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
