---
name: sereinwhile-visual-review
description: Use for Sereinwhile tasks involving rendered ui review. Follow repository constraints and verify the relevant evidence.
---
# Rendered UI review

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/VISUAL_TESTING.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Capture actual screenshots, review copy, alignment, density and component provenance.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not treat compilation or mockups as visual evidence. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
