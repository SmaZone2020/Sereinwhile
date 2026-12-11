---
name: sereinwhile-model-routing
description: Use for Sereinwhile tasks involving model capability routing. Follow repository constraints and verify the relevant evidence.
---
# Model capability routing

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/12-model-prompt.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Probe actual model capabilities, budget, structured output and fallback.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never assume a provider supports a mode from its name. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
