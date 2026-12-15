# Git conventions
Status: accepted policy. SW-0002 provides local checks and a [GitHub Actions workflow](../../.github/workflows/quality.yml). See the [CI standard](GITHUB_ACTIONS.md) for scope and hosted verification.

## Run the local gates

Use the [SW-0001 toolchain](../../tests/spikes/SW-0001/README.md) and Git. From a fresh checkout at the repository root, restore the reviewed lockfile and run the checks before committing.

```powershell
npm --prefix tests/spikes/SW-0001/web ci --ignore-scripts --no-fund --no-audit
node scripts/quality.mjs
```

The runner stops on the first failure. It checks the commit hook in a temporary Git repository, validator syntax, staged and unstaged whitespace, the locked .NET probe (Release build, warnings as errors, format and execution), the SW-0058 offline contract checks, the backend Release builds/format checks, the strict TypeScript build and asset check, the 51 pinned beUI files, locale/contrast checks and asset budgets. Stage new files before the final run so whitespace checks include them. PostgreSQL-backed contract runners (SW-0058, SW-0057, SW-0056, SW-0055) run separately with `node scripts/backend-contracts.mjs` and `PG_BIN` or a detected PostgreSQL tool directory; Docker, native builds and live providers are outside these gates. Release-file/version consistency and tracked-artifact/secret hygiene checks run with `node tests/contracts/SW-0074/release-check.mjs`.

For a single commit in a checkout without existing hooks, use `git -c core.hooksPath=.githooks commit` with your usual message options. This leaves no persistent setting. If hooks are already configured, preserve them and integrate the validator into the existing commit-msg chain. Run `node scripts/validate-commit.mjs <message-file>` for a standalone check.

The hook validates message structure. Reviewers check imperative English, task relevance, migrations and ADR approval. The 72-character target remains advisory.

## Message and branch policy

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

Release: confirm clean tree, approved version bump, changelog, license review, test report, migration/rollback, signed artifacts where available; confirm target commit and explicit tag approval. Verify annotated tag points at intended commit. Publishing is a separate authorized action. Documentation-only archive v0.3.0-design does not imply product release. The local software release candidate version is tracked in `VERSION` and `docs/releases/v0.1.0-rc.1.md` (release notes); `docker build --build-arg VERSION=0.1.0-rc.1 -t sereinwhile-host:0.1.0-rc.1 .` builds the local labeled host image. Release notes, changelog, clean-checkout gates, license/notice alignment and image build records are prepared locally; creating the annotated tag `v0.1.0-rc.1`, pushing, publishing images or issuing a public release each require separate explicit owner authorization and MUST NOT occur during the preparation round. `node tests/contracts/SW-0074/release-check.mjs` performs deterministic release-file/version/cleanliness checks.

References: https://www.conventionalcommits.org/en/v1.0.0/ ; https://semver.org/ (reference links, not live-verified this revision).
