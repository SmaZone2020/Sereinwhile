# Archive validation

The following checks describe the original design archive. Subsequent engineering results are recorded in the [SW-0001 technology verification](tests/spikes/SW-0001/README.md).

For the current software release candidate `0.1.0-rc.1` (web-first single-owner v0.1 slice, independent of the v0.3.0 design archive), actual local build/gate/browser verification and Not Run items are recorded in [docs/releases/v0.1.0-rc.1.md](docs/releases/v0.1.0-rc.1.md), [TODO.md](TODO.md) (SW-0074) and [USER_ATTENTION.md](USER_ATTENTION.md). Run `node tests/contracts/SW-0074/release-check.mjs` for deterministic release-file/version checks.

- Markdown relative links: passed for the original archive and rechecked for release/community docs by SW-0074.
- JSON/YAML parsing: passed.
- English runtime prompt language and SHA-256 checks: passed (13 modules).
- JSON Schema draft 2020-12 checks and valid/invalid fixture assertions: passed (18 fixtures).
- Runtime build, real model tests, UI screenshots, native platform tests, font/asset licensing, third-party dependency review, Git hooks/commits/tags: original archive checks Not Run; see SW-0074 evidence for the executed local software gates and explicitly Not Run native/Docker/live items. No Git tag, push or release has been performed.
- Research bibliography metadata: inherited, not fully reverified.
- Design proposals are not validated software.
