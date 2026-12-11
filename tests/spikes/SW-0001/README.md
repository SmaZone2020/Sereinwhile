# Phase 0 technology verification

SW-0001 exercises the proposed Service and Client toolchains with synthetic input. The console reads a chat message through the AI abstraction. In serving mode the same executable serves the built React fixture from its adjacent `wwwroot` directory. The web fixture mounts an empty React root and exposes its loaded version as the document's `data-react-version` attribute. It has no user controls.

## Versions verified on 2026-12-11

| Component | Observed version | License evidence and scope |
| --- | --- | --- |
| Windows x64 .NET SDK / ASP.NET Core | 10.0.300 / 10.0.8 | MIT upstream source. The installed Microsoft distribution also supplies its own `LICENSE.txt` and third-party notices. |
| ASP.NET Core inside Linux container | 10.0.16 | The Dockerfile pins the Microsoft ASP.NET image by registry digest. The executable reported the loaded assembly version at runtime. |
| Microsoft.Extensions.AI.Abstractions | 11.1.0 | MIT in the NuGet manifest. The locked net10.0 asset has no transitive packages. Only the local message API is exercised. |
| Docker CLI / Linux engine | 29.7.2 / 29.7.2 (amd64) | Docker Desktop is host tooling under the vendor's terms. Base image and OS components retain their own notices. |
| Node.js / npm | 24.13.0 / 11.6.2 | Build tools. Node.js includes MIT and third-party notices. npm CLI uses the Artistic License 2.0. |
| React / React DOM | 19.3.1 / 19.3.1 | MIT in npm package metadata. |
| Vite / TypeScript | 8.4.2 / 6.0.3 | MIT / Apache-2.0. The npm lock records versions, integrity and package licenses, including platform-specific optional dependencies. |
| MAUI Controls / Windows App SDK / WebView2 SDK | 10.0.20 / 1.7.250909003 / 1.0.3179.45 | MAUI Controls declares MIT. The other two versions come from the Windows template's restored assets and carry separate vendor terms. |
| Android | .NET Android workload 36.1.69, API 36 installed | Microsoft workload and Android SDK distribution terms apply. |
| OpenCode / engineering provider | 2.5.1 / `yuxi-avic/deepseek-v4-pro`, `yuxi-avic/deepseek-flash` | OpenCode CLI package declares MIT. The IDs identify hosted models used to author the fixtures. The provider's server revision and model licensing were not exposed by these calls. |

MAUI 10 was selected for this spike because that workload was installed. MAUI 11 remains an untested candidate. These versions describe a development build; choosing supported patch levels and reviewing redistributable notices remain release work. [MAUI support policy](https://dotnet.microsoft.com/en-us/platform/support/policy/maui)

## Reproduce the Service build

Run in PowerShell from this directory with the SDK, Node.js and npm versions above. Use a fresh staging directory so leftover assets cannot satisfy the checks.

```powershell
$stage = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
npm --prefix web ci --ignore-scripts --no-fund --no-audit
npm --prefix web run build
npm --prefix web run verify
dotnet restore runtime/RuntimeProbe.csproj --locked-mode
dotnet build runtime/RuntimeProbe.csproj -c Release --no-restore
dotnet run --project runtime/RuntimeProbe.csproj -c Release --no-build
dotnet format runtime/RuntimeProbe.csproj --verify-no-changes --no-restore
dotnet publish runtime/RuntimeProbe.csproj -c Release --no-restore --no-self-contained -p:UseAppHost=false -o $stage
Copy-Item -LiteralPath web/dist -Destination "$stage/wwwroot" -Recurse
docker build -f Dockerfile -t sereinwhile-sw0001:probe $stage
docker run --rm --read-only --cap-drop ALL -p 127.0.0.1::8080 sereinwhile-sw0001:probe
```

Use `docker port <container-id> 8080/tcp` to find the assigned loopback port. Open the root URL and inspect `document.documentElement.dataset.reactVersion`. The expected value is `19.3.1`.

### Observed Service results

- Locked restores, the Release build, strict TypeScript compilation, Vite bundling, asset verification and `dotnet format --verify-no-changes --no-restore` passed. The .NET build reported zero warnings and zero errors.
- `npm audit --audit-level=high` reported zero vulnerabilities. `dotnet list package --vulnerable --include-transitive --no-restore` reported no vulnerable packages for the runtime project with the configured sources.
- `dotnet run -c Release --no-build -- --invalid` exited with 2. Running with `--serve` before copying the web build exited with 1. The asset verifier also returned nonzero when a copy of the built HTML referenced a missing script.
- The Linux container ran the console check as UID 1654 with `--network none --read-only --cap-drop ALL`. The HTTP test used the same restrictions on user, filesystem and capabilities, with a loopback port mapping. In Edge 158.0.4370.61 the root and entry script returned 200, the live DOM reported React 19.3.1 and an unknown path returned 404. The test container was stopped afterwards.

## Reproduce the native builds

Run each template build in a fresh directory outside the repository. The Windows host had the MAUI workload set 10.0.301.1 and Android SDK Build Tools 36.0.0. Both Debug builds passed with zero warnings and zero errors. Windows produced a 287,744-byte unpackaged executable; Android produced a 16,265,645-byte debug-signed APK. Generated packages and template assets stay outside the repository.

```powershell
dotnet new maui -n NativeProbe -o WindowsProbe --no-restore
dotnet build WindowsProbe/NativeProbe.csproj -p:TargetFrameworks=net10.0-windows10.0.19041.0 -c Debug
dotnet new maui -n NativeProbe -o AndroidProbe --no-restore
$androidSdk = Join-Path ${env:ProgramFiles(x86)} 'Android/android-sdk'
dotnet build AndroidProbe/NativeProbe.csproj -p:TargetFrameworks=net10.0-android "-p:AndroidSdkDirectory=$androidSdk" -c Debug
```

Device launch, HybridWebView interaction, Windows window behavior and Android input remain for SW-0005 and SW-0006. No live product model, cloud deployment or client remote-control session was exercised.
