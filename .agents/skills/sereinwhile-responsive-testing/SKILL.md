---
name: sereinwhile-responsive-testing
description: Use for Sereinwhile tasks involving cross-platform ui tests. Follow repository constraints and verify the relevant evidence.
---
# Cross-platform UI tests

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/VISUAL_TESTING.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Run desktop/mobile matrix, long content, locale, themes, keyboard and native tests.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Record unsupported or untested platforms. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
