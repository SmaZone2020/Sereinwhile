# SW-0014 exploration and Radar

This slice adds a deterministic Radar library at
[Sereinwhile.Exploration](../../../src/Sereinwhile.Exploration/Sereinwhile.Exploration.csproj)
and a console contract fixture here. It reads only explicitly opted-in,
allowlisted read-only sources, deduplicates evidence and stops on the budget,
the deadline, an empty result or a failing source. It performs no network I/O
itself; a source adapter is injected.

## What is enforced

- **Opt-in and allowlists.** A topic must set `OptedIn`, name at least one
  source class, and stay within its own `AllowedSourceClasses`. The `RadarPolicy`
  must additionally list the source id, class and HTTPS host suffix. A source
  outside either list is skipped; if none remain the stop reason is
  `SourceNotAllowed`.
- **Verifiable discoveries.** Every accepted candidate carries an HTTPS URL
  without credentials or a fragment, a bounded title, a hexadecimal content
  hash, a publication time not in the future and a confidence in `[0,1]`. The
  fixture hashes content with `RadarEvidence.HashContent` (SHA-256). Invalid
  evidence fails the run with `SourceFailed` instead of being stored.
- **Dedupe.** Known content hashes and URLs, including duplicates inside one
  run, are skipped. An empty or fully duplicate result is `NoNewEvidence`.
- **Budgets and stops.** The source count, discovery count and deadline are hard
  stops (`BudgetExhausted`); an expired topic is `Expired`; a missing opt-in is
  `NotOptedIn`; cancellation is `Cancelled`.
- **Deterministic identity.** Discovery ids derive from the topic and content
  hash; repeated runs produce the same id and observed time uses the injected
  clock.
- **No model, tool or UI.** The library never calls a provider, tool, database,
  scheduler or UI.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Exploration/Sereinwhile.Exploration.csproj -c Release
dotnet format src/Sereinwhile.Exploration/Sereinwhile.Exploration.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0014/RadarChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0014/RadarChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0014/RadarChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0014 exploration checks passed (5 groups).`

## Known limits

- Source adapters and their HTTP/robots/terms policy are not included. The
  caller owns authorization, rate limits and access restrictions.
- There is no durable research topic, discovery store, scheduler wake-up,
  relevance ranker, embedding index or Radar UI yet.
- The stop-on-no-value rule is per run; there is no multi-round consecutive
  no-evidence policy.
- No model, tool, network, Host/API or UI is claimed.
