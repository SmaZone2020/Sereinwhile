# SW-0074 public release candidate v0.1.0-rc.1

Local release-candidate preparation for the web-first v0.1.0-rc.1 product:
version/OCI/compose identity, bilingual README/quickstart, release notes,
changelog/workflow/attention docs, community security/contribution/issue/PR
files, licensing/notice alignment with the 2026-12-15 owner confirmations,
API/schema/Web client doc sync, Docker artifact hygiene and full gate/browser
baseline refresh.

No Git tag, push, image publish or public release is performed in this task;
each requires explicit owner authorization.

## Deterministic check

```powershell
node tests/contracts/SW-0074/release-check.mjs
```

Checks required release files, `VERSION` = `0.1.0-rc.1`, Dockerfile OCI labels
and non-root/prompts/Web copy markers, compose image tag/version defaults and
read-only dev override, CHANGELOG release-candidate section (no Unreleased
placeholder), bilingual README version/design-spec distinction/stale-claim
removal/web-only boundary, release-notes required sections and pending owner
authorization statement, migration 18 catalog/SQL presence, architecture doc
status sync, relative Markdown links, owner licensing confirmations, tracked
artifact/secret hygiene (no `.env`/certs/bin/obj/`__pycache__`/`.pyc`/DEBUG),
51 beUI pins and `git diff --check`.

## Verification evidence

Local verification on 2026-12-15: `node tests/contracts/SW-0074/release-check.mjs`
passed all 32 checks. `node scripts/quality.mjs`, `node scripts/backend-contracts.mjs`
(SW-0058/0057/0056/0055) and the full browser/fixture matrix passed with the
documented SW-0017/SW-0061 timing retries and SW-0065 assertion updates. Docker
daemon was unavailable, so the local image build and SW-0032 Docker runtime
smoke are Not Run (Compose config + non-Docker SW-0032 checks passed). Existing
suite screenshot baselines were intentionally refreshed/verified with no DEBUG
captures or build artifacts tracked.

Supervisor verification after local commit `9d3f421`: `node scripts/quality.mjs`
and `node tests/contracts/SW-0074/release-check.mjs` passed both in the working
repository and in a clean detached worktree at `9d3f421` after `npm ci` for both
web projects. See `TODO.md` SW-0074, `USER_ATTENTION.md` and
`docs/releases/v0.1.0-rc.1.md` for exact commands, results and remaining
owner-approval actions.
