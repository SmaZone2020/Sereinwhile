# Git conventions
Status: accepted policy; hooks/CI are not implemented.

| Concern | Rule |
|---|---|
| Branch | `feature/SW-0042-motivation-engine`; `fix/`, `docs/`, `refactor/`, `release/v0.1.0` |
| Subject | `feat(cognition): implement motivation decay` (imperative English, <=72 characters recommended) |
| Footer | `Refs: SW-0042` required; multiple task refs only when genuinely inseparable |
| Types | feat, fix, docs, refactor, perf, test, build, ci, chore, security, revert |
| Scope | cognition, memory, scheduler, context, runtime, api, device, workspace, desktop, mobile, ui, prompts, plugins, security, research, docs, build |
| Breaking change | `!` and `BREAKING CHANGE:` footer, migration and approved ADR |
| Tag | annotated, immutable `v0.1.0-alpha.1`, `v0.1.0-beta.1`, `v0.1.0-rc.1`, `v0.1.0` |

Preflight: inspect status, branch, and staged diff; do not stage unrelated user edits. Use a task branch; if branch creation is incompatible with current worktree ask/report rather than discarding changes. One atomic concern per commit; do not commit incomplete or failed checks as done. Revert via new reviewed commit. Do not rewrite shared history or change identity. Local commit after gates is allowed for approved tasks; push, main merge, tags and releases require explicit approval. Never push secrets or user avatar without distribution rights. Do not use `--no-verify` to evade gates.

Release: confirm clean tree, approved version bump, changelog, license review, test report, migration/rollback, signed artifacts where available; confirm target commit and explicit tag approval. Verify annotated tag points at intended commit. Publishing is a separate authorized action. Documentation-only archive v0.3.0-design does not imply product release.

References: https://www.conventionalcommits.org/en/v1.0.0/ ; https://semver.org/ (reference links, not live-verified this revision).
