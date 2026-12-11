# Definition of Done
A task is Done only after its declared acceptance criteria are evidenced. For each task record command, environment, result, date, artifact path or commit hash (if available), and reviewer/approval references when applicable.

1. Scope and dependencies confirmed; API/ADR changes documented.
2. Real implementation (no fabricated data or silent stubs); failure/cancel paths covered.
3. Relevant build, formatting, static analysis and tests pass.
4. Permission, isolation, budget, privacy and external side effects checked.
5. UI changes have actual screenshots and interaction results for relevant desktop/mobile surfaces, no unauthorized components; native tests recorded separately.
6. Prompt changes have paired locale files, schema/fixture checks, version and hash update; behavioral evaluations before production activation.
7. Docs, changelog, TODO and migration/rollback updated where applicable.
8. Diff reviewed and atomic local commit made when authorized and all required gates pass. If blocked, record why; no invented hash.

Unavailable checks are Not Run, not Pass. Required missing gates prevent Done. A documentation task may mark runtime-only gates Not Applicable with rationale, but must validate links, syntax, and document consistency. Review is not release authorization.
