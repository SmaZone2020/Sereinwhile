# Decisions

SW-0032 keeps the SW-0017 loopback-only default. `SEREINWHILE_ALLOW_CONTAINER_BIND=1` is a narrow container-only opt-in that permits only the unspecified bind addresses `0.0.0.0` or `::`; a specific non-loopback address is still rejected. Compose publishes only the Host port and defaults its host interface to `127.0.0.1`; PostgreSQL and the synthetic provider have no host port and stay on an internal network. This does not authorize broader exposure or replace the missing host authentication decision.

SW-0017 keeps the first real chat Host loopback-only and resolves one owner from host configuration; the browser cannot select owner identity, endpoint, price or credential values. Host authentication, TLS, origin/CSRF protection and multi-user authorization remain a required decision before any broader exposure.

[ADR-0007](docs/adr/0007-durable-budget-ledger.md) records the SW-0031 durable hard-budget ledger: the same PostgreSQL store, row-locked reservation/settlement transactions, a validated SW-0009 restore/checkpoint surface, a durable provider-validated usage receipt written only after a complete validated stream, receipt-only restart recovery with in-flight retention when no receipt exists, and original price snapshots.

[ADR-0006](docs/adr/0006-relational-state-and-outbox.md) selects single-store PostgreSQL transactions and EF Core ownership for the initial persistence slice. Marten is deferred. The SQL evidence does not certify a future ORM adapter.

[ADR-0004](docs/adr/0004-client-remote-control.md) defines Service and Client connection direction and assigns remote application operations, AI context and local capability checks to the target Client.

[ADR-0005](docs/adr/0005-service-egress-and-client-control-boundary.md) makes Service-to-Client and Service-to-peer-Service dialing forbidden, keeps infrastructure egress explicitly allowlisted, and binds Client A's application-level requests to Client B's AI context and local grants.

[ADR-0001](docs/adr/0001-baseline.md) and [ADR-0002](docs/adr/0002-sereinwhile-brand-profile.md) are historical; [ADR-0003](docs/adr/0003-engineering-and-ui.md) supersedes conflicts. Confirmed: Sereinwhile, Lvy Ma default, four workers, user control, English prompts/Chinese reference, strict Git, Apache-2.0 target, BeUI Only, Gravity Icons, superellipse, Source Han Serif SC/vivo Sans, distinct Desktop/Mobile and no default subtitles. Accepted engineering directions: independent Device Runtime, .NET/React/Vite, MAUI candidate, self-host, bounded free exploration, temporal/evolution/radar, skills. Pending: exact versions, embedding, EF/Marten transaction, plugin IPC/sandbox, licensing, visible component exceptions, technical validation and experimental parameters. Chinese brand not finalized. New ADRs record date, context, alternatives, decision/status, consequences, evidence and rollback. Decisions do not authorize live operations.
