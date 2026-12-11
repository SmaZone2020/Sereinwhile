# RFC-0012 · 实例生命周期
Status: design baseline / implementation pending. This RFC records a narrow normative contract; the detailed referenced specification is part of this RFC. No production implementation is asserted.

## Normative contract
Default one instance, optional isolated instances; delegated subtask is not a new identity.

## Detailed design
[Domain specification](../15-evolution-time-radar.md). Changes to the contract require an ADR, updated dependent schemas/tests and compatibility review. The host rejects invalid proposals and records a minimal audit summary; failures must not be reported as success.

## Verification
Cross-instance rejection, stop/resume, deleted instance cleanup. Record environment, fixture, expected result and actual evidence in the associated TODO task. Required checks not run remain open.

## Open implementation work
Confirm concrete package/API versions, implementation boundaries and failure behavior in Phase 0 or the assigned milestone; do not interpret this RFC as approval for unreviewed dependencies, external actions or UI exceptions.
