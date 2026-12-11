# RFC-0001 · 智能体行为纲领
Status: design baseline / implementation pending. This RFC records a narrow normative contract; the detailed referenced specification is part of this RFC. No production implementation is asserted.

## Normative contract
User sovereignty and permission enforcement take precedence over persona and all model output.

## Detailed design
[Domain specification](../08-control-security.md). Changes to the contract require an ADR, updated dependent schemas/tests and compatibility review. The host rejects invalid proposals and records a minimal audit summary; failures must not be reported as success.

## Verification
Revoked permission, temporary session, malicious source and quiet-hours tests. Record environment, fixture, expected result and actual evidence in the associated TODO task. Required checks not run remain open.

## Open implementation work
Confirm concrete package/API versions, implementation boundaries and failure behavior in Phase 0 or the assigned milestone; do not interpret this RFC as approval for unreviewed dependencies, external actions or UI exceptions.
