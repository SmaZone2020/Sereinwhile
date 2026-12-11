---
name: sereinwhile-git
description: Use for Sereinwhile tasks involving atomic git workflow. Follow repository constraints and verify the relevant evidence.
---
# Atomic Git workflow

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/GIT_CONVENTIONS.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Inspect status, scope diff, run gates, use English scope and task reference.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No unapproved push, tag, release or destructive history rewrite. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
