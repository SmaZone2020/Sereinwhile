# Sereinwhile · Design Specification v0.3.0
Knowledge gathers quietly. An open, persistent, human-governed cognitive agent platform. This repository is primarily a design archive. It also contains bounded executable vertical slices; it is not a complete product or software release.

Start with [AGENTS.md](AGENTS.md), [TODO](TODO.md), [Architecture](ARCHITECTURE.md), [Design](DESIGN.md), [Decisions](DECISIONS.md), and [Roadmap](ROADMAP.md). See [中文 README](README.zh-CN.md).

Current executable slice: the [SW-0017 local chat](tests/contracts/SW-0017/README.md) runs a loopback-only Host/API, owner-scoped PostgreSQL conversations and the real Web client through the SW-0013 control plane and SW-0031 model execution. It uses only deterministic synthetic HTTP and a disposable database fixture; it does not claim the full MVP, Docker composition or a live provider.

## Sections
- [Product vision](docs/01-product-vision.md) and [requirements](docs/02-product-requirements.md).
- [Architecture and implementation index](ARCHITECTURE.md); [RFC index](docs/rfc/README.md).
- [English/Chinese prompt library](prompts/README.md), [Lvy Ma](profiles/lvy-ma/README.md).
- [Development skills](SKILLS.md), [engineering gates](docs/engineering/DEFINITION_OF_DONE.md).
- [Research references](research/README.md) and [experiments](research/experiment-plan.md).
- [License](LICENSE) and [third-party asset notice](NOTICE.md).

Confirmed decisions are distinguished from proposed implementation parameters. Bounded vertical slices have reproducible builds, tests and screenshots recorded in TODO and tests/contracts; the broader product, Docker composition, native platforms and live model operation remain unimplemented or unverified. Review unresolved tasks before starting new implementation. Avatar rights and font redistribution require clearance.
