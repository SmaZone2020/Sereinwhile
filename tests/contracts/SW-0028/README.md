# SW-0028 service and client boundary contract fixture

This local .NET fixture turns ADR-0005 into deterministic checks. It does not implement the Service, Web client, MAUI client or Device Runtime. It does not open a socket, read a real workspace, call a model, or use credentials.

The checks cover the following behavior.

- Service egress to a Client or peer Service is denied even when an infrastructure allowlist exists.
- An accepted request from Client A is executed by Client B and uses B's AI context, session and usage owner.
- Pairing, target-session binding, connection, pause state, current grant version, expiry, capability and workspace scope are checked before acceptance.
- Desktop-style control and remote shell operations are denied.
- Before returning a cached success or `Unknown`, the target rechecks current permissions, availability and time. A changed request cannot reuse a recorded key. A temporary denial leaves an existing result intact.
- A safe read can retry after reconnect. The fixture simulates an interruption only after a workspace write is authorized. Its result remains `Unknown` on retry, without resubmission.

The fixture keeps the seven test groups and the in-memory policy together in one standalone file for review. Its lexical workspace checks do not verify filesystem links or OS permissions.

## Reproduce

Run from this directory with the installed .NET SDK.

```powershell
dotnet run --project RemoteControlBoundary.csproj -c Release
dotnet format RemoteControlBoundary.csproj --verify-no-changes --no-restore
```

The fixture uses a fixed UTC instant and only synthetic identifiers. The command output is recorded in TODO.md after the checks pass.
