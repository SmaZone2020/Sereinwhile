# TODO — Sereinwhile
Task status is tracked below. Status: Open / In Progress / Blocked / Review / Done. IDs never reused; update dependencies, acceptance evidence, review status and commit hash only after actual checks. Unplanned discoveries go to Backlog, not the current scope. Document package creation is not a software milestone.

## SW-0001 — Verify technology versions
- Milestone: Phase 0
- Priority: P0
- Status: Done
- Dependencies: None
- [x] Implementation
- [x] Acceptance: Record .NET/MAUI/React/provider versions, licenses and platform build evidence.
- Evidence: [Versions, licenses, reproduction commands and results](tests/spikes/SW-0001/README.md). Docker and browser smoke checks passed. Both target MAUI template builds passed.
- Commit: `git log --diff-filter=A --format=%h -- tests/spikes/SW-0001/Dockerfile`

## SW-0002 — Establish repository quality gates
- Milestone: Phase 0
- Priority: P0
- Status: Done (local gates)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Configure build/lint/test/commit validation; verify rejected invalid commit in test repo.
- Evidence: 2026-12-12, Windows, Git 2.49.0, Node 24.13.0, npm 11.6.2, .NET SDK 10.0.300. `npm --prefix tests/spikes/SW-0001/web ci --offline --ignore-scripts --no-fund --no-audit` and `node scripts/quality.mjs` passed. Four hook tests include invalid commits rejected without changing HEAD. The first format check caught CRLF. Applied LF checkout rules and ran `dotnet format whitespace tests/spikes/SW-0001/runtime/RuntimeProbe.csproj --no-restore` before repeating the gate.
- CI: [Workflow scope](docs/engineering/GITHUB_ACTIONS.md). Local YAML parse and pin checks passed. `node scripts/check-pr-commits.mjs` with BASE_SHA and HEAD_SHA from main and a543b72 validated two commits. Equal and malformed SHAs exited 2. Hosted checks and branch protection Not Run (no remote). No persistent hooks configured.
- Commit: `git log --diff-filter=A --format=%h -- scripts/quality.mjs`

## SW-0003 — BeUI and Gravity compatibility spike
- Milestone: Phase 0
- Priority: P0
- Status: Done (base button web compatibility)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Inspect official registry, icon slots, license and screenshot; missing components remain approval-blocked.
- Evidence: 2026-12-12 Windows, Chrome 158.0.8127.108. [Reproduction](tests/spikes/SW-0003/README.md) and [screenshots](tests/spikes/SW-0003/screenshots). All eight hashes matched. After pinning csstype, strict TypeScript and Vite passed, npm audit reported zero vulnerabilities. Playwright passed 40 cases after fixing the test to check keyboard focus before pointer activation. English, light/dark, normal/long/empty/error/loading, desktop 1440×900 and 1024×768, touch emulation 320×640 and 390×844. No native coverage or permission for other controls.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Web/main.tsx`

## SW-0004 — Font and avatar license review
- Milestone: Phase 0
- Priority: P0
- Status: Open
- Dependencies: None
- [ ] Implementation
- [ ] Acceptance: Document embedding and distribution rights; no public avatar/font without clearance.
- Evidence: Not Run
- Commit: None

## SW-0005 — MAUI desktop window spike
- Milestone: Phase 0
- Priority: P0
- Status: Open
- Dependencies: SW-0001, SW-0003
- [ ] Implementation
- [ ] Acceptance: Verify native fallback, drag/no-drag, DPI and controls; user approves any custom visible control before design.
- Evidence: Not Run
- Commit: None

## SW-0006 — Mobile UX and WebView spike
- Milestone: Phase 0
- Priority: P0
- Status: Open
- Dependencies: SW-0003
- [ ] Implementation
- [ ] Acceptance: Independent mobile shell, keyboard, safe area, touch, light/dark screenshots.
- Evidence: Not Run
- Commit: None

## SW-0007 — Mock model and prompt loader
- Milestone: Phase 0
- Priority: P0
- Status: Done (local loader and mock model)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Load English only, validate hash/variables/schema, reject missing or malicious input.
- Evidence: 2026-12-12, Windows, .NET SDK 10.0.300. [Commands and limits](tests/spikes/SW-0007/README.md). Release build had zero warnings or errors. Both format checks passed. The probe reported 107 passed, 0 failed across 13 modules and 9 schemas, including candidate ID validation and isolated rollback. A missing argument exited 2 and a root without prompts exited 1. No live model or production activation.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Prompts/PromptFileLoader.cs`

## SW-0008 — Database ownership spike
- Milestone: Phase 0
- Priority: P0
- Status: Done (database spike)
- Dependencies: SW-0001
- [x] Implementation
- [x] Acceptance: Prove transaction and outbox recovery, decide EF/Marten and document ADR.
- Evidence: 2026-12-12 Windows, PostgreSQL 18.6 and Node 24.13.0. [Reproduction](tests/spikes/SW-0008/README.md), [ADR-0006](docs/adr/0006-relational-state-and-outbox.md). From the spike directory with PG_BIN set, `node --check runner.mjs`, `node --check lib/cluster.mjs` and `node runner.mjs` passed. Migration, rollback, connection loss, restart, logical restore, dedupe, tenant scope, concurrent version and event uniqueness verified. EF Core and Marten integration not run.
- Commit: `git log --diff-filter=A --format=%h -- src/Sereinwhile.Persistence/Sql/0001-state-and-outbox.sql`

## SW-0009 — Capability and budget policy
- Milestone: Phase 0
- Priority: P0
- Status: Open
- Dependencies: SW-0007
- [ ] Implementation
- [ ] Acceptance: Deny by default, revoke races, budget reserve/settle, no side effects in synthetic tests.
- Evidence: Not Run
- Commit: None

## SW-0010 — Cognitive kernel vertical slice
- Milestone: v0.1
- Priority: P0
- Status: Open
- Dependencies: SW-0007, SW-0009
- [ ] Implementation
- [ ] Acceptance: Synthetic event -> proposal -> commit/rest; no fake activity, four worker boundaries.
- Evidence: Not Run
- Commit: None

## SW-0011 — Motivation engine
- Milestone: v0.1
- Priority: P0
- Status: Open
- Dependencies: SW-0010
- [ ] Implementation
- [ ] Acceptance: Virtual clock, decay/saturation, deterministic scoring and rest; calibrated parameters pending.
- Evidence: Not Run
- Commit: None

## SW-0012 — Durable scheduler and checkpoint
- Milestone: v0.2
- Priority: P0
- Status: Open
- Dependencies: SW-0008, SW-0011
- [ ] Implementation
- [ ] Acceptance: Lease, duplicate wake, restart, pause, budget concurrency tests.
- Evidence: Not Run
- Commit: None

## SW-0013 — Agent instance and control plane
- Milestone: v0.2
- Priority: P0
- Status: Open
- Dependencies: SW-0012
- [ ] Implementation
- [ ] Acceptance: Isolated state, configure models and grants, pause/revoke, audit, export.
- Evidence: Not Run
- Commit: None

## SW-0014 — Exploration and Radar
- Milestone: v0.3
- Priority: P0
- Status: Open
- Dependencies: SW-0013
- [ ] Implementation
- [ ] Acceptance: Opt-in allowed public sources, stop on no value/budget; verifiable discoveries.
- Evidence: Not Run
- Commit: None

## SW-0015 — Proactive communication and Inbox
- Milestone: v0.3
- Priority: P0
- Status: Open
- Dependencies: SW-0014
- [ ] Implementation
- [ ] Acceptance: Quiet hours, suppress, dedupe and actual delivery, no focus theft.
- Evidence: Not Run
- Commit: None

## SW-0016 — Memory and Dreaming
- Milestone: v0.3
- Priority: P0
- Status: Open
- Dependencies: SW-0013
- [ ] Implementation
- [ ] Acceptance: Source/time/conflict, temporary exclusion, deletion propagation.
- Evidence: Not Run
- Commit: None

## SW-0017 — Chat and context
- Milestone: v0.4
- Priority: P0
- Status: Open
- Dependencies: SW-0013, SW-0003, SW-0006
- [ ] Implementation
- [ ] Acceptance: Independent views, streaming, IME, citations, context isolation.
- Evidence: Not Run
- Commit: None

## SW-0018 — Device Runtime and workspace
- Milestone: v0.4
- Priority: P0
- Status: Open
- Dependencies: SW-0009, SW-0005
- [ ] Implementation
- [ ] Acceptance: Local ACL + scoped grant, revoke/lock/offline, no directory escape.
- Evidence: Not Run
- Commit: None

## SW-0019 — Tasks, MCP and reviewed skills
- Milestone: v0.4
- Priority: P1
- Status: Open
- Dependencies: SW-0013
- [ ] Implementation
- [ ] Acceptance: Bounded task checkpoints, explicit tool grants, invalid output/revocation tests.
- Evidence: Not Run
- Commit: None

## SW-0020 — World Model and Living Projects
- Milestone: v0.5
- Priority: P1
- Status: Open
- Dependencies: SW-0016, SW-0018
- [ ] Implementation
- [ ] Acceptance: Temporal claims, conflicts, scoped retrieval and file event provenance.
- Evidence: Not Run
- Commit: None

## SW-0021 — Profile and plugin lifecycle
- Milestone: v0.6
- Priority: P1
- Status: Open
- Dependencies: SW-0019
- [ ] Implementation
- [ ] Acceptance: Replace persona without permissions; reviewed plugin protocol and isolation gate.
- Evidence: Not Run
- Commit: None

## SW-0022 — Mind, Journal and Prompt Studio
- Milestone: v0.7
- Priority: P1
- Status: Open
- Dependencies: SW-0016, SW-0017
- [ ] Implementation
- [ ] Acceptance: Real state, version diff, controlled editing and rollback.
- Evidence: Not Run
- Commit: None

## SW-0023 — Evolution, Skill Studio and Lab
- Milestone: v0.8
- Priority: P1
- Status: Open
- Dependencies: SW-0020, SW-0022
- [ ] Implementation
- [ ] Acceptance: Isolated evaluation, reviewed drafts, no automatic install or rule change.
- Evidence: Not Run
- Commit: None

## SW-0024 — Platform packaging and soak
- Milestone: v0.9
- Priority: P0
- Status: Open
- Dependencies: SW-0018, SW-0023
- [ ] Implementation
- [ ] Acceptance: Native matrix, recovery, long-run tests, privacy and license review.
- Evidence: Not Run
- Commit: None

## SW-0025 — Release readiness
- Milestone: v1.0
- Priority: P0
- Status: Open
- Dependencies: SW-0024
- [ ] Implementation
- [ ] Acceptance: Document gates, accessibility and benchmark evidence; tag/release explicitly approved.
- Evidence: Not Run
- Commit: None

## SW-0026 — Commons and optional cloud
- Milestone: v2.0
- Priority: P2
- Status: Open
- Dependencies: SW-0025
- [ ] Implementation
- [ ] Acceptance: Explicit sharing, public-only assets and privacy review; separate product approval.
- Evidence: Not Run
- Commit: None

## SW-0027 — Specify client-to-client application control
- Milestone: Phase 0 architecture decision
- Status: Done (specification)
- Dependencies: None
- Acceptance: Record connection direction, target AI ownership, local grants and verification scenarios.
- Evidence: ADR-0004; Node.js relative-link check over seven changed documents (22 links resolved); `git diff --cached --check`. Runtime scenarios are specified for future implementation.

## SW-0028 — Verify Service egress and target-client control boundary
- Milestone: Phase 0 architecture decision
- Priority: P0
- Status: Done (contract fixture)
- Dependencies: SW-0027
- [x] Implementation
- [x] Acceptance: Encode Service-to-Client/peer-Service rejection and target-client ownership in a deterministic contract fixture. Cover pairing, revocation, pause, disconnect, scope, idempotency and unknown writes.
- Evidence: 2026-12-11, .NET SDK 10.0.300: `dotnet run --project RemoteControlBoundary.csproj -c Release` passed all 7 contract groups; `dotnet format RemoteControlBoundary.csproj --verify-no-changes --no-restore` passed; `git diff --check` passed; local Markdown links passed across 9 changed documents. OpenCode review was Not Run because the automatic permission review did not finish before launch on two attempts. No production network, tunnel, Service or Client integration was exercised.
- Recheck: 2026-12-12, Windows, .NET SDK 10.0.300. OpenCode Yuxi-AVIC Pro review completed. Flash revised replay validation and interrupted-write handling. From [the fixture](tests/contracts/SW-0028/README.md), `dotnet run --project RemoteControlBoundary.csproj -c Release --no-restore` passed 7 groups including the new cases. `dotnet format RemoteControlBoundary.csproj --verify-no-changes --no-restore` passed. No live integration.
- Commit: `git log --diff-filter=A --format=%h -- tests/contracts/SW-0028/Program.cs`

## Backlog
- Evaluate embedding/reranking providers; decide exact model/versions.
- Decide plugin IPC and sandbox after threat review.
- Determine product logo and Chinese name; verify trademarks.
- Request explicit professional UI component exceptions only when needed.
