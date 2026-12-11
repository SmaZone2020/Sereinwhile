---
name: sereinwhile-layout-engineering
description: Use for Sereinwhile tasks involving css structural layout. Follow repository constraints and verify the relevant evidence.
---
# CSS structural layout

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/LAYOUT_AND_SCROLLING.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Assign width/height and scroll ownership; test intrinsic sizing and narrow windows.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No absolute-positioned layout hacks or overflow masking. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
