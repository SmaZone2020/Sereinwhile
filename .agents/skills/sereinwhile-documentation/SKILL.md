---
name: sereinwhile-documentation
description: Use for Sereinwhile tasks involving rfc and adr maintenance. Follow repository constraints and verify the relevant evidence.
---
# RFC and ADR maintenance

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/adr/0003-engineering-and-ui.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Record status, decision, alternatives, evidence and supersession; validate links.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not claim unverified technical assumptions are facts. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
