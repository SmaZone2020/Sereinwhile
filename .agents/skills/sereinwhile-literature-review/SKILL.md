---
name: sereinwhile-literature-review
description: Use for Sereinwhile tasks involving research citations. Follow repository constraints and verify the relevant evidence.
---
# Research citations

Read [AGENTS](../../../AGENTS.md) and [domain specification](../../../docs/rfc/0018-cognitive-evaluation.md) before implementing. Identify the TODO task and its scope.

## Procedure
1. Inspect existing contracts and approved decisions; record assumptions or missing dependencies.
2. Verify title, authors, publication status, DOI/arXiv and relevance; separate inspiration and evidence.
3. Run relevant positive and negative cases using authorized local/synthetic fixtures. Record actual commands, outcomes and any Not Run checks.
4. Review diff and update TODO/docs; follow Git gate before local commit.

## Hard boundary
Do not infer novelty from a search result. Repository restrictions always apply. A Skill grants no permissions.

## Deliverable
A scoped change or documented blocker with acceptance evidence, not a claim of untested completion.
