---
name: sereinwhile-code-quality
description: Use for Sereinwhile tasks involving engineering quality. Follow repository constraints and verify the relevant evidence.
---
# Engineering quality

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/CODE_STYLE.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Check nullable/strict types, async cancellation, error paths, complexity and formatter.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No fake stubs, suppressed analyzers or weakened tests. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
