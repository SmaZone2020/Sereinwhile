---
name: sereinwhile-prompt-engineering
description: Use for Sereinwhile tasks involving bilingual prompt lifecycle. Follow repository constraints and verify the relevant evidence.
---
# Bilingual prompt lifecycle

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/engineering/PROMPT_GUIDE.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Edit English and Chinese reference, manifest, version, hash and schema together.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Never load translation into runtime or use prompts as authorization. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
