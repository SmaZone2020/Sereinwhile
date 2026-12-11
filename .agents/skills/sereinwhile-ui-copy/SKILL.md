---
name: sereinwhile-ui-copy
description: Use for Sereinwhile tasks involving functional interface copy. Follow repository constraints and verify the relevant evidence.
---
# Functional interface copy

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/UI_COPY.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Remove subtitles, eyebrow labels and duplicate descriptions; retain necessary warnings.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No marketing copy in operational UI. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
