# SW-0022 Mind, Journal and Prompt Studio

This slice adds an in-memory mind, journal and prompt-versioning boundary at
[Sereinwhile.Mind](../../../src/Sereinwhile.Mind/Sereinwhile.Mind.csproj) and a
console contract fixture here. It proves optimistic state versioning and
rollback, journal scope isolation with log redaction, controlled prompt editing,
review/activation, line diff and versioned rollback. No model is called.

## What is enforced

- **Versioned mind state.** `CreateState` stores version 1; `UpdateState`
  requires the expected version and creates the next immutable snapshot; a stale
  version is a typed `Conflict`; `RollbackState` restores a historical snapshot
  as a new version rather than rewriting history.
- **Journal isolation and redaction.** Entries carry an owner/Agent scope,
  visibility and tags. Listing is scope-bound; `RedactJournal` replaces supplied
  secrets in a log-safe view. Duplicate entry ids and empty content are rejected.
- **Prompt versioning.** `CreatePrompt` creates a draft with a version and
  SHA-256 content hash; only a reviewed draft can be activated; activation
  supersedes the previous active version; all versions remain.
- **Controlled rollback.** `RollbackPrompt` creates a new active version from a
  historical version, increments the version number and supersedes the current
  active prompt.
- **Diff.** `Diff` returns line-level `same`/`add`/`remove` entries between two
  versions.
- **No model, database or UI.** The library stores state and decisions only.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Mind/Sereinwhile.Mind.csproj -c Release
dotnet format src/Sereinwhile.Mind/Sereinwhile.Mind.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0022/MindChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0022/MindChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0022/MindChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0022 mind checks passed (5 groups).`

## Known limits

- State, journal and prompts live in memory; no PostgreSQL persistence, restart
  recovery or multi-process version guard exists.
- Visibility is scope-bound in memory; no Host authorization boundary is
  included. Redaction is a caller-supplied pattern replacement, not a full
  secret detector.
- No prompt editor UI, model call, token counting or prompt rendering is claimed.
