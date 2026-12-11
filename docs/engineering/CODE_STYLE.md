# Code style and maintainability

English-only source and technical identifiers; visible copy uses locale resources. UTF-8, LF, final newline. `.editorconfig` is a proposed starting configuration. Format C# via dotnet format, TS via repository formatter; CI rejects new violations.

| Area | Rules |
|---|---|
| C# | PascalCase types/public members, camelCase locals/parameters, `_camelCase` private fields, Async suffix, nullable enabled, records for immutable contracts, cancellation propagated |
| Async | No `.Result`/`.Wait()` in async paths, no async void except framework events, bounded queues, explicit timeouts, no unobserved fire-and-forget |
| Errors | Typed domain errors and ProblemDetails at API; preserve exception cause, avoid secret-bearing messages, no empty catch |
| Domain | Modular monolith, selective DDD for cognition; simple CRUD uses vertical slices, no cross-module internal tables or cyclic dependencies |
| TS | strict, no implicit any, use unknown + narrowing at boundaries; validate external JSON, no `@ts-ignore` as workaround |
| React | Composition over inheritance; stable keys, cleanup subscriptions, separate state and Desktop/Mobile views; no side effects in render; beUI-only controls |
| SQL | Parameterized queries, explicit transaction/ownership, UTC timestamps, pagination, tenant/instance scope |
| Comments | Explain why and invariants in English; public API XML/TSDoc where useful; no redundant restatement |

Soft thresholds: methods/functions 50 lines; class 300; React component 250; ordinary source file 500; cyclomatic complexity 10; parameters 5. Exceedance needs rationale in review, not mechanical fragmentation. Generated code/migrations are identified separately; no global suppressions. Use typed options instead of hardcoded model names, prompts, thresholds or budgets. No speculative framework abstractions, duplicated business logic, placeholder success, weakened assertions or hidden test skips.

Acceptance: formatting and analyzers pass; nullable/strict gates pass; unit tests verify failure and cancellation; review boundaries and English identifiers. Performance changes include measurements rather than claims.
