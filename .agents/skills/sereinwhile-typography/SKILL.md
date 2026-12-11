---
name: sereinwhile-typography
description: Use for Sereinwhile tasks involving font and icon policy. Follow repository constraints and verify the relevant evidence.
---
# Font and icon policy

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/TYPOGRAPHY.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Use Source Han Serif SC headings, vivo Sans body, approved fallback and Gravity icons.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not bundle uncleared fonts or use arbitrary fonts/icons. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
