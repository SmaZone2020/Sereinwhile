# Changelog
## Unreleased
- Added the SW-0013 Agent lifecycle and control-plane slice: typed create/configure/pause/resume/revoke commands, owner-scoped EF Core PostgreSQL persistence with an optimistic version guard and same-transaction idempotency receipts and minimal secret-free audit, a disposable-cluster fixture covering cross-owner denial, duplicate commands, concurrent/stale versions, pause/revoke fail-closed behavior, cancellation, store failure, secret-safe export/audit and real PostgreSQL restart recovery. Model work is exposed only as a read-only eligibility check that issues no ticket or reservation and performs no provider or network work; audit actions record eligibility outcomes, and the future SW-0031 execution path must own one policy session through reservation, execution and settlement. The command, replay, transition, export and eligibility responsibilities are split into cohesive classes, store-outage classification wraps only database failures and provider connection wrappers, and a repository-local `dotnet-ef` 10.0.16 tool manifest is pinned without changing the global tool. No UI, network listener, scheduler, model call, provider credential storage or external side effect is claimed; host identity and outbox delivery remain open decisions.
- Defined the first usable local chat MVP, its Agent/model/conversation/Docker delivery order, and post-MVP autonomy boundary (SW-0033).
- Added the SW-0009 in-memory capability authorization and hard budget policy library with fail-closed injectable per-operation approval verification, one-ticket-per-request binding with replay revalidation, ticket-first reservation idempotency, pre-mutation identifier generation with duplicate ticket/reservation/permit rejection, typed time-overflow denial, BeginExecution-gated settlement and deterministic contract checks. No persistence adapter, external operation, model call, real approval service or UI is claimed.
- Added local build, lint, test and commit-message checks for the Phase 0 probes and a read-only GitHub Actions workflow for pull requests to main (SW-0002).
- Added the SW-0028 Service egress and target-client control boundary ADR and deterministic contract fixture. No production Service, Client, tunnel or model integration is claimed.
- Verified the official beUI base button with a Gravity icon in a standalone React web probe (SW-0003).
- Added an English-only prompt library and deterministic validation probe for the reviewed prompt catalog (SW-0007).
- Added the PostgreSQL state and outbox migration with isolated restart, restore, concurrency and redelivery checks (SW-0008).
- Documented client-initiated Service connections and target-owned AI sessions and local permissions for remote application control (SW-0027).

- Verified the Docker-hosted .NET and React build, the local AI abstraction, and the Windows and Android MAUI template builds with reproducible Phase 0 fixtures (SW-0001).

## 0.3.0-design — 2026-12-11
- Accepted engineering governance, English source/prompt requirements, task IDs, Git/release rules and Apache-2.0 target.
- English prompt runtime and Chinese reference, manifests, schema fixtures.
- Device Runtime, workspace authorization, MAUI window and platform validation.
- BeUI Only, Gravity UI Icons, Source Han Serif SC/vivo Sans, superellipse, distinct Desktop/Mobile, no default subtitles and visual quality gate.
- Project Skills and candidate third-party registry, RFC index, TODO, design configs and research preservation.

## 0.2.0-design
Sereinwhile name, Lvy Ma persona, temporal/radar/evolution/Commons direction.
## 0.1.0-design
Initial product and cognitive architecture documentation.
