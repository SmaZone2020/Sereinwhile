---
name: sereinwhile-context-engine
description: Use for Sereinwhile tasks involving session and context isolation. Follow repository constraints and verify the relevant evidence.
---
# Session and context isolation

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/05-context-sessions.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Select typed refs, preserve constraints while trimming, label untrusted material.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never load deleted or temporary memories. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
