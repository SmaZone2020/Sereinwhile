## Summary

<!-- What problem does this change solve? Reference the scoped task (e.g. SW-####). -->

## Scope and affected surfaces

- [ ] Web browser client (supported/validated v0.1 UI surface)
- [ ] Host / API / schema migration (migration number and ordering if applicable)
- [ ] Backend contract / tests
- [ ] Documentation / release notes / TODO / CHANGELOG
- [ ] Not Run: native shells / real devices / other explicitly untested items (list below)

## Verification

<!-- Exact commands run and outcomes. Mark unavailable checks Not Run honestly. -->

- [ ] `node scripts/quality.mjs`
- [ ] `PG_BIN=... node scripts/backend-contracts.mjs`
- [ ] `node tests/contracts/SW-0074/release-check.mjs`
- [ ] Relevant browser/contract runners (list):
- [ ] `git diff --check`
- [ ] Screenshots captured for changed desktop/mobile light/dark/reduced-motion/error/loading states (if UI changed)
- Not Run:

## Policy and safety checklist

- [ ] No secrets, `.env` contents, certificates, tokens, private data, private records or exploit details are included.
- [ ] Security issues are reported privately per [SECURITY.md](SECURITY.md), not in this PR or public issues.
- [ ] UI changes use only documented/approved beUI components; no custom visible controls, no vendored internals edits, no new icon library; approved superellipse tokens and locale parity respected.
- [ ] Assets/dependencies have documented provenance and compatible licenses; `NOTICE.md` / `docs/design-system/ASSET_LICENSES.md` updated if needed.
- [ ] Default autonomous behavior remains off; permissions/budgets/audit/unknown-field validation fail closed.
- [ ] Docs, `TODO.md`, `CHANGELOG.md` and evidence updated; `git diff --check` passes.
- [ ] This PR does not push, tag, publish images or release without explicit owner authorization.

## Risks / follow-ups

<!-- Known limitations, residual risks or follow-up tasks. -->
