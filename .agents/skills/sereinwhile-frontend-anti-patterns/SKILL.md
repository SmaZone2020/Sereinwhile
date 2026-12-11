---
name: sereinwhile-frontend-anti-patterns
description: Use for Sereinwhile tasks involving generated ui review. Follow repository constraints and verify the relevant evidence.
---
# Generated UI review

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/FRONTEND_ANTI_PATTERNS.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Review card nesting, padding, hierarchy, subtitles, responsive and chat failures.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not solve layout by adding decorative wrappers. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
