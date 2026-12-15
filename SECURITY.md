# Security policy

## Supported versions

| Version | Status | Supported |
| --- | --- | --- |
| `0.1.0-rc.1` | Local release candidate (not yet tagged/published) | Yes for evaluation and private reports |
| Earlier vertical slices / design archive | Historical | No |

`0.1.0-rc.1` is a pre-release candidate for self-hosted, single-owner use. No
long-term support, security SLA or production support commitment is implied. A
public release requires threat review and an agreed private reporting channel
before publishing; tag, push, image publishing and release are pending explicit
owner authorization.

## Reporting a vulnerability

No public security email address or external reporting channel exists yet. Do
**not** disclose secrets, credentials, private data or exploit details in a
public issue, pull request, discussion, screenshot or log.

- When the repository is published on GitHub, use **GitHub private vulnerability
  reporting** (the repository Security tab) if it is enabled.
- Otherwise, use a private channel provided directly by the project maintainer.
  Do not invent or guess a contact address.
- If no private channel is available yet, report only the existence of the
  issue through the maintainer's provided private route without exploit details
  or private data.

Please include the affected version/commit, environment, observed impact and
safe reproduction context using owned or synthetic local environments only. Do
not test third-party systems, accounts or infrastructure, and do not attach real
credentials, personal data, `.env` files, certificates or private records.

## Scope and security model

The security model is documented in [control and security](docs/08-control-security.md),
[deployment](docs/platform/DEPLOYMENT.md) and [API contract](docs/architecture/API_CONTRACT.md).

- Single-owner self-hosted deployment; multi-user identities, OIDC, role-based
  access and paired-device runtime are not implemented in v0.1.
- Runtime denies by default; owner grants are explicit, scoped, expiring and
  revocable; budgets, permissions and scope are enforced outside prompts and
  persisted in PostgreSQL.
- Owner authentication uses PBKDF2-SHA256 credentials, hashed HttpOnly
  SameSite=Strict session cookies, CSRF/origin checks and rate limits. Explicit
  `SEREINWHILE_DEV_NO_AUTH=1` is local dev/test only and must never be exposed.
- Autonomous loops, model cognition, tool calling and memory extraction are
  default off and require Host opt-in plus per-Agent opt-in. External inputs are
  untrusted; model output is validated and schema-checked; private reasoning,
  prompts, secrets and tool arguments/results are not logged.
- Plugins are metadata-only in v0.1; no plugin code is loaded or executed.
- Workspace access rechecks resolved paths before open/rename and rejects
  escapes, links/reparse points and secret-like files, but is not an OS
  handle-relative race-free primitive; see known residual TOCTOU risk in the
  release notes.
- Never expose unrestricted remote execution, broad filesystem access, the dev
  no-auth stack or unauthenticated management routes. Keep Compose on loopback
  unless using the documented token+TLS single-owner remote profile.

## Out of scope

Unsupported configurations (dev no-auth exposed publicly, multi-user exposure,
modified containers/third-party providers, native shells not implemented in
v0.1) and vulnerabilities requiring a compromised host or browser extension are
outside the supported threat model. Browser-level mouse gestures remain outside
the web sandbox.
