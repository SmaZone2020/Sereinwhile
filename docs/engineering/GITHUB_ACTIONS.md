# GitHub Actions standard

The [quality workflow](../../.github/workflows/quality.yml) checks pull requests targeting `main`. Use manual dispatch to check a selected ref without a PR range. The hosted job runs on Ubuntu 24.04 with a 15-minute limit. A newer run supersedes stale checks on the same PR.

## Required checks and evidence

1. Check out the complete history without persisting credentials. On PRs, validate every non-merge commit in `base..head` against the [commit policy](GIT_CONVENTIONS.md). Use the event SHAs, excluding the synthetic merge commit. Missing history, invalid ranges and invalid messages fail the job.
2. Restore the locked web probe without lifecycle scripts, then run `node scripts/quality.mjs` as documented in the [local gates](GIT_CONVENTIONS.md#run-the-local-gates). It includes the offline SW-0058 contract checks (no PostgreSQL). A clean checkout has no staged changes. Local whitespace checks still require staging new files before committing.
3. Run `node scripts/backend-contracts.mjs --allow-missing-postgres` to execute the selected deterministic backend contract runners (SW-0058, SW-0057, SW-0056, SW-0055) against disposable PostgreSQL clusters. The script discovers `PG_BIN` or standard PostgreSQL tool directories; if the hosted image lacks PostgreSQL binaries it prints explicit `NOT RUN` lines for the PG-dependent runners and exits 0 while the offline unit contract checks remain required in the quality gate. When PostgreSQL tools are present, the full selected suite must pass.
4. Investigate failures and rerun on the corrected revision. Do not mask failures with continue-on-error. Record the revision, run URL and result in the review. Apply [task-specific acceptance](DEFINITION_OF_DONE.md) separately, including native, UI and database evidence where relevant.

Hosted runner PostgreSQL availability and the updated workflow run were Not Run locally (no remote). The workflow installs no packages and uses only preinstalled PostgreSQL tools when present; `--allow-missing-postgres` keeps the failure explicit if the image lacks them. Local `node scripts/backend-contracts.mjs` requires and validates `PG_BIN` or a discovered installation.

Before treating the job as enforced, verify a hosted PR with valid commits and a disposable PR with an invalid message. Confirm the latter fails at commit validation. Only a repository administrator can confirm the required status check in the branch rules. Local runs and manual dispatch alone do not provide that evidence.

## Workflow changes

- Use hosted runners with read-only contents access. No secrets, privileged PR context, persistent credentials, private datasets or external writes. Pass event values through environment variables and validate before use. Do not interpolate PR text into shell commands.
- Pin actions to reviewed full commit hashes with version comments. Review upstream ownership, action inputs and changes before updating pins. Keep SDK and Node versions aligned with [the compatibility probe](../../tests/spikes/SW-0001/README.md).
- Keep build logs free of private records and message bodies. This job publishes no artifacts, packages, tags or releases. Follow the [release rules](GIT_CONVENTIONS.md) and obtain separate authorization for publication.
- Revert a faulty workflow through a reviewed change. Preserve existing branch protections.

References: [GitHub secure use](https://docs.github.com/en/actions/reference/security/secure-use) and [workflow syntax](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax).
