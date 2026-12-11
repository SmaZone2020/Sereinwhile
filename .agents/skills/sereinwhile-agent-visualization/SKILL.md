---
name: sereinwhile-agent-visualization
description: Use for Sereinwhile tasks involving cognitive visualization. Follow repository constraints and verify the relevant evidence.
---
# Cognitive visualization

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/13-ui-ux.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Bind status and history to runtime events and distinguish offline/stale/unknown.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never display simulated activity as real. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
