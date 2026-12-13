# SW-0023 Evolution, Skill Studio and Lab

This slice adds an in-memory evolution/lab workflow at
[Sereinwhile.Evolution](../../../src/Sereinwhile.Evolution/Sereinwhile.Evolution.csproj)
and a console contract fixture here. It proves proposal review, isolated
experiment execution records and the absence of automatic install/apply. No
skill, prompt, plugin or rule is changed.

## What is enforced

- **Draft and review.** A proposal starts as a draft; only a draft can be
  approved or rejected by a named reviewer; a decided proposal cannot be
  re-reviewed.
- **Audited state.** Proposal state, reviewer, version and update time are
  retained. Revocation is one-way and idempotent.
- **Experiment gate.** An experiment can start only for an approved proposal; the
  proposal/experiment are owner/Agent scoped. Starting, completing and aborting
  have typed state errors.
- **Metrics records.** Completion records caller-supplied metrics; the metrics
  are data, not verified claims.
- **No automatic apply.** There is no install/apply method. Completing an
  experiment leaves the proposal `Approved`, not `Applied`; a later reviewed
  release process must perform any change.
- **No model or execution.** The library stores workflow records only.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Evolution/Sereinwhile.Evolution.csproj -c Release
dotnet format src/Sereinwhile.Evolution/Sereinwhile.Evolution.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0023/EvolutionChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0023/EvolutionChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0023/EvolutionChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints four `PASS` groups followed by
`SW-0023 evolution checks passed (4 groups).`

## Known limits

- State is in-memory and single-process; no PostgreSQL evolution/lab tables or
  restart recovery.
- No experiment runner, sandbox, metrics verifier, skill installer or rule
  engine is included.
- No model call, schedule, Host/API, Lab UI or automatic promotion is claimed.
