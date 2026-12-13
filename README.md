# Sereinwhile · Design Specification v0.3.0
Knowledge gathers quietly. An open, persistent, human-governed cognitive agent platform. This repository is primarily a design archive. It also contains bounded executable vertical slices; it is not a complete product or software release.

Start with [AGENTS.md](AGENTS.md), [TODO](TODO.md), [Architecture](ARCHITECTURE.md), [Design](DESIGN.md), [Decisions](DECISIONS.md), and [Roadmap](ROADMAP.md). See [中文 README](README.zh-CN.md).

Current executable slice: the [SW-0032 local Docker composition](tests/contracts/SW-0032/README.md) starts the real .NET Host, the built Web chat, PostgreSQL and a deterministic synthetic OpenAI-compatible provider together. A clean local start serves the real chat page at `http://127.0.0.1:5217/`. The optional remote single-owner profile serves the same product over HTTPS on a published interface using `SEREINWHILE_ALLOW_REMOTE=1`, `SEREINWHILE_ACCESS_TOKEN` and `SEREINWHILE_TLS_CERT_PATH`; the browser uses its native Basic-auth prompt (or a Bearer header) and `/api/health` stays open for probes. The [SW-0017 local chat](tests/contracts/SW-0017/README.md) remains the chat contract: owner-scoped PostgreSQL conversations and SW-0013/SW-0031 execution. Host-side Agent setup and lifecycle control use the [SW-0036 admin CLI](tests/contracts/SW-0036/README.md); there is no unauthenticated HTTP admin surface. Default runs and CI use only deterministic synthetic HTTP; an explicit opt-in live provider smoke (documented in the SW-0017 README) was run with user authorization. No multi-user or public exposure is claimed.

## Sections
- [Product vision](docs/01-product-vision.md) and [requirements](docs/02-product-requirements.md).
- [Architecture and implementation index](ARCHITECTURE.md); [RFC index](docs/rfc/README.md).
- Current executable contracts: [HTTP/SSE](docs/architecture/API_CONTRACT.md), [database schema](docs/architecture/DATABASE_SCHEMA.md), [Web client and UI baseline](docs/architecture/WEB_CLIENT.md).
- [English/Chinese prompt library](prompts/README.md), [Lvy Ma](profiles/lvy-ma/README.md).
- [Development skills](SKILLS.md), [engineering gates](docs/engineering/DEFINITION_OF_DONE.md).
- [Research references](research/README.md) and [experiments](research/experiment-plan.md).
- [License](LICENSE) and [third-party asset notice](NOTICE.md).

Confirmed decisions are distinguished from proposed implementation parameters. Bounded vertical slices have reproducible builds, tests and screenshots recorded in TODO and tests/contracts; the broader product, Docker composition, native platforms and live model operation remain unimplemented or unverified. Review unresolved tasks before starting new implementation. Avatar rights and font redistribution require clearance.
