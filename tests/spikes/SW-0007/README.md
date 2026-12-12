# Prompt loading and deterministic model checks

This console project references [Sereinwhile.Prompts](../../../src/Sereinwhile.Prompts/Sereinwhile.Prompts.csproj). The loader, binding validation and schema checks live in the library. The synthetic model, budget estimate, generated instances and assertions are test-only. Both projects target .NET 10 with nullable reference types, analyzers and warnings as errors. There are no external packages.

## Run from the repository root

```powershell
dotnet build tests/spikes/SW-0007/PromptProbe.csproj -c Release
dotnet run --project tests/spikes/SW-0007/PromptProbe.csproj -c Release --no-build -- .
dotnet format src/Sereinwhile.Prompts/Sereinwhile.Prompts.csproj --verify-no-changes --no-restore
dotnet format tests/spikes/SW-0007/PromptProbe.csproj --verify-no-changes --no-restore
```

The final argument names a trusted, stationary repository checkout. The probe must exit nonzero on a missing argument, invalid catalog or failed assertion. It makes no network requests. The [catalog](../../../src/Sereinwhile.Prompts/TrustedCatalog.cs) fixes the paths and output modes of 13 modules. New modules require review and a catalog change.

## Boundaries

- Only the flat manifest dialect used by this repository is supported. SHA-256 covers the English template after LF normalization. A trusted checkout supplies the manifest and schema. A matching digest alone cannot authenticate changes made to both manifest and body.
- Translation names are checked as metadata. No translated file is needed at runtime. Variable names must match the template exactly. String bindings stay in a separate serialized data object. The test marker remains data even if phrased as an instruction.
- The nine structured templates use a limited JSON Schema vocabulary covering types, properties, required fields, additional properties, enumerations, numeric bounds and array items and lengths. Unsupported keywords are rejected. Exact decimal range restrictions apply. The validator is not a general JSON Schema engine.
- Exercise positive and negative fixtures, cancellation, exhausted synthetic budget and data isolation. Counts include grouped assertions. The long probe test file keeps related manifest, placeholder and binding examples together. No live model behavior, pricing, runtime authorization, prompt activation or production rollback is certified.

The [decision contract](../../../src/Sereinwhile.Prompts/DecisionOutput.cs) additionally checks candidate ID uniqueness and exact preferred ID membership. The rollback test copies only English templates, manifests and schemas to a dedicated temporary catalog. It checks tampering, a missing schema and an unsafe runtime path before reloading the original versions and hashes. The longer decision checks file groups the catalog copying, fault injection, recovery and verified cleanup in one fixture.

No prompt text, version, schema or declared digest changed. Restore the prior reviewed repository revision as one unit when withdrawing a template change.
