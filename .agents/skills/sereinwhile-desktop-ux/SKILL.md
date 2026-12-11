---
name: sereinwhile-desktop-ux
description: Use for Sereinwhile tasks involving desktop workstation. Follow repository constraints and verify the relevant evidence.
---
# Desktop workstation

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/DESKTOP_UX.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Design shell, panel priority, scroll owner, focus and keyboard flow; capture rendered states.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No landing-page hero or compressed mobile shell. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
