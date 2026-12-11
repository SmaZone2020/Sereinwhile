---
name: sereinwhile-workspace
description: Use for Sereinwhile tasks involving authorized workspaces. Follow repository constraints and verify the relevant evidence.
---
# Authorized workspaces

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/platform/WORKSPACE_SPEC.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Validate workspace grant and provider capability; test offline, revoke and concurrent updates.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No full-disk implicit authorization or unapproved upload. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
