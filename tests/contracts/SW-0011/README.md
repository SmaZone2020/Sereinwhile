# SW-0011 motivation engine

This slice adds a deterministic .NET 10 motivation library at
[Sereinwhile.Motivation](../../../src/Sereinwhile.Motivation/Sereinwhile.Motivation.csproj)
and a console contract fixture here. It evolves the seven bounded drives and
ranks caller-supplied assessments. It does not call a model, persist to
PostgreSQL or execute a proposal.

## What is enforced

- **Bounded seven-drive state.** Every snapshot contains the seven distinct
  drives with weights, baseline, current level, growth, decay, saturation and
  satisfaction factor. Missing/duplicate drives, negative values, a level above
  saturation, an invalid weight total and non-finite values fail closed.
- **Virtual-clock evolution.** `Advance` applies the baseline/decay/growth +
  bounded event boost formula and then subtracts only verified satisfaction.
  Elapsed time is capped by `MaxElapsedHours`, so a long offline gap cannot
  create a catch-up storm. Time cannot move backwards.
- **Bounded inputs.** Verified satisfaction and event boosts are `[0,1]` per
  known drive. Satisfaction is not inferred from a failed action.
- **Deterministic scoring.** Utility is the weighted normalized benefit minus
  `alpha*cost`, `beta*risk` and `gamma*redundancy`. Missing semantic scores
  count as zero; hard-denied and malformed assessments are rejected.
- **Rest is always eligible.** Empty or all-denied input, a below-threshold best
  utility or an explicit Rest decision produces Rest with no selected action.
  A candidate at the threshold is eligible (`>=`).
- **Deterministic ties.** Equal utility prefers lower cost, then a continuing
  research line, then the ordinal proposal id. Repeated calls with identical
  input return the same decision.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Motivation/Sereinwhile.Motivation.csproj -c Release
dotnet format src/Sereinwhile.Motivation/Sereinwhile.Motivation.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0011/MotivationChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0011/MotivationChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0011/MotivationChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0011 motivation checks passed (5 groups).`

## Check groups

1. Virtual-clock decay, growth, saturation, verified satisfaction, event boost
   and the offline catch-up cap; input snapshots are immutable and backward
   time is rejected.
2. Weighted utility, cost/risk/redundancy penalties, hard filters, tie-breaks by
   cost, continuing research and proposal id.
3. Empty/all-denied input, below-threshold rest, explicit Rest and an inclusive
   threshold.
4. Invalid parameters, incomplete/duplicate snapshots, invalid levels, backward
   time, invalid boosts and invalid assessment values fail closed or are
   rejected.
5. Repeated evolution and selection produce identical results.

## Known limits

- The default weights, baselines, growth/decay rates, coefficients and threshold
  are illustrative. They are not calibrated product parameters; the later Lab
  and real evidence must tune them.
- The library is in-memory and stateless; it does not persist snapshots, run
  leases or recover after a restart. SW-0012 owns durable scheduling.
- The semantic scores are supplied by the caller; this slice does not call an
  LLM, a memory engine or the context engine to produce them.
- The selector is standalone; it is not yet wired into the SW-0010 kernel's
  fixed selector.
- No HTTP, UI, tool, external side effect, multi-node or production calibration
  is claimed.
