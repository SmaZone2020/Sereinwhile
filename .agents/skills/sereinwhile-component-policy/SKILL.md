---
name: sereinwhile-component-policy
description: Use for Sereinwhile tasks involving beui only and exceptions. Follow repository constraints and verify the relevant evidence.
---
# BeUI only and exceptions

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/design-system/COMPONENT_POLICY.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Check llms.txt and official component docs; record slug and license; ask before any missing custom component.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
No HTML/CSS/Tailwind/SVG substitutes or other libraries. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
