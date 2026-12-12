# MAUI native Windows window probe (SW-0005)

This spike verifies the default Windows-native window behavior of the installed .NET MAUI template. The app keeps the operating-system title bar and its minimize, maximize and close controls. Its content area is an empty `ContentPage`; there are no custom title-bar visuals, title-bar buttons, content controls, custom drag regions or WebView controls.

The probe is Windows-only. It does not exercise Android, iOS, Mac Catalyst, MSIX packaging or production application code.

## Environment observed on 2026-12-12

| Item | Observed value |
| --- | --- |
| Host | Windows 11 build 26300, x64, interactive desktop |
| SDK | .NET SDK 10.0.300, pinned by [global.json](global.json) |
| Workload set | 10.0.301.1 |
| MAUI workloads | `maui` and `maui-windows` 10.0.20/10.0.100 |
| MAUI Controls | 10.0.20 |
| Windows App SDK | 1.7.250909003 |
| WebView2 SDK | 1.0.3179.45 (restored by the template; no WebView control is used) |
| Windows SDK BuildTools | 10.0.22621.756 |
| .NET runtimes | Microsoft.NETCore.App 10.0.8, Microsoft.WindowsDesktop.App 10.0.8 |
| Display | 3072x1920; probe window reported 168 DPI (1.75x), PerMonitorV2 |
| Accessibility | SnapToDefaultButton enabled |

`global.json` pins SDK 10.0.300 with `rollForward: disable`. The pin is local to this spike: the repository default resolves SDK 11.0.101 and MAUI 11, while the installed 10.0.300 workload set provides the MAUI 10.0.20 packages exercised by the SW-0001 baseline. Run the commands below from this directory because the SDK resolver reads `global.json` from the current working directory, not from the project path. The pin does not change the repository-wide SDK policy.

Restore used the installed workload packs and local NuGet cache. No package was added beyond the template's `Microsoft.Maui.Controls` reference, and the test harness has no package references.

## Layout

- `NativeWindowProbe/` - the MAUI app. `App.CreateWindow` returns a `Window` containing an empty `ContentPage`; only `Window.Title` is set.
- `NativeWindowProbe.Tests/` - a console harness that launches the app and inspects its real top-level window through Win32 P/Invoke.
- `screenshots/` - actual captures of the running window.
- `global.json` - the local SDK pin.

## Reproduce

Run from `tests/spikes/SW-0005`:

```powershell
dotnet --version
dotnet workload list
dotnet restore NativeWindowProbe/NativeWindowProbe.csproj
dotnet build NativeWindowProbe/NativeWindowProbe.csproj -c Release
dotnet build NativeWindowProbe.Tests/NativeWindowProbe.Tests.csproj -c Release
dotnet run --project NativeWindowProbe.Tests/NativeWindowProbe.Tests.csproj -c Release --no-build -- NativeWindowProbe/bin/Release/net10.0-windows10.0.19041.0/win-x64/NativeWindowProbe.exe
dotnet format NativeWindowProbe/NativeWindowProbe.csproj --verify-no-changes --no-restore
dotnet format NativeWindowProbe.Tests/NativeWindowProbe.Tests.csproj --verify-no-changes --no-restore
```

The run command needs an interactive Windows desktop. The harness starts the app, waits for its visible main window, performs the checks, closes the app with `WM_CLOSE`, and exits with `0` when every executed check passes. Exit code `1` means a check failed, `2` is a usage error, and `3` means the harness could not enable PerMonitorV2 DPI awareness.

The harness makes no network requests. It saves and restores the cursor position, temporarily raises the probe window to the topmost z-order and activates it with `AttachThreadInput`/`SetForegroundWindow` so the pointer target is unambiguous, restores the normal z-order, and kills the app only if a graceful close does not complete within 10 seconds. These are local test-window operations only.

## What was actually tested

The harness checks the real window handle returned by the launched process:

- window identity, title, visibility and enabled state;
- `GWL_STYLE` flags: `WS_CAPTION`, `WS_THICKFRAME`, `WS_SYSMENU`, `WS_MINIMIZEBOX`, `WS_MAXIMIZEBOX`, `WS_VISIBLE`, and absence of `WS_POPUP`;
- `GetDpiForWindow`, scale factor and `GetWindowDpiAwarenessContext` equal to PerMonitorV2;
- `GetTitleBarInfo`, the native title-bar rectangle and the client rectangle;
- `WM_NCHITTEST` at the title bar (expects `HTCAPTION`) and at the client area (expects `HTCLIENT`);
- `GetSystemMenu`, its command inventory, and an enabled `SC_CLOSE`;
- `WM_NCHITTEST` across the OS caption buttons (expects `HTMINBUTTON`, `HTMAXBUTTON` and `HTCLOSE`);
- a real mouse drag on the title bar using `SendInput`/`SetCursorPos`, with the pointer target confirmed through `WindowFromPoint` and `GetAncestor`;
- a real mouse drag in the client area, which must not move the window;
- `WM_SYSCOMMAND` `SC_MINIMIZE`, `SC_RESTORE`, `SC_MAXIMIZE` and `SC_RESTORE` state transitions;
- caption and button style flags after those state changes.

The 2026-12-12 run reported **33 passed, 0 failed, 1 skipped** and was repeated three times with the same result. Both Release builds completed with zero warnings and zero errors, and both `dotnet format --verify-no-changes` commands exited `0`. Selected output:

```text
PASS  current window DPI: dpi=168, scale=1.75x
PASS  window DPI awareness is PerMonitorV2: context=0x22
PASS  native caption style: style=0x14CF0000, WS_CAPTION required
PASS  OS minimize button hit-test is HTMINBUTTON
PASS  OS maximize button hit-test is HTMAXBUTTON
PASS  OS close button hit-test is HTCLOSE
PASS  actual titlebar drag moves the native window: from=(120,120) to=(184,168), window delta=(64,48), cursor delta=(64,48), requested delta=(64,48)
PASS  actual client-area drag does not move the window: from=(120,120) to=(120,120), delta=(0,0), dpi=168
PASS  OS minimize command minimizes the window: iconic=True, zoomed=False
PASS  OS restore command restores from minimize: iconic=False, zoomed=False
PASS  OS maximize command maximizes the window: iconic=False, zoomed=True
PASS  OS restore command restores from maximize: iconic=False, zoomed=False
SKIP  OS system menu icon hit-test is HTSYSMENU: this WinUI 3 native titlebar has no HTSYSMENU target; GetSystemMenu inventory is tested separately
```

The harness records both the requested and actual cursor deltas. In the final recorded run both drags had an actual cursor delta of `(64,48)`; the title-bar drag moved the window by exactly that delta and the client-area drag moved the window by `(0,0)`. This distinction matters because the host has SnapToDefaultButton enabled; the harness raises and activates the probe window, then confirms the pointer target through `WindowFromPoint`/`GetAncestor` immediately before each mouse-down, retrying the cursor placement if the pointer snapped away.

### System menu note

The WinUI 3 default non-client title bar does not expose a `HTSYSMENU` hit target for an app icon in this environment. That icon hit-test is therefore reported as **skipped**, not passed. The system menu itself is still verified through `GetSystemMenu`: it returned seven command IDs (`0xF120`, `0xF010`, `0xF000`, `0xF020`, `0xF030`, `0x0000`, `0xF060`) and `SC_CLOSE` was enabled. The popup menu was not opened, so the test does not claim that the popup's hit target or keyboard navigation was exercised.

### Title-bar state note

`TITLEBARINFO.rgstate[4]` reported `STATE_SYSTEM_INVISIBLE` for the maximize button even though `WS_MAXIMIZEBOX` was set, `WM_NCHITTEST` returned `HTMAXBUTTON`, `SC_MAXIMIZE` maximized the window, and the screenshot shows the button. The probe reports this state word as information and does not use it as a failure; button presence is established by the style, hit-test and state-command checks. The same state query reports the title bar, system menu and minimize button as present.

## Visual evidence

![Running native window with an empty client area](screenshots/native-window.png)

![Native title bar with OS minimize, maximize and close controls](screenshots/native-titlebar.png)

The screenshots were captured from the running probe with a local PowerShell `System.Drawing.Graphics.CopyFromScreen` call after temporarily raising the window to the topmost z-order. They show the default native title bar, the OS-owned caption buttons and the intentionally empty content area. No custom visible control appears in either capture.

## Boundaries and unavailable checks

- No custom title-bar visuals, custom buttons, WebView, content controls or custom drag/no-drag regions were added. A custom visible control was not needed.
- The current window DPI and PerMonitorV2 awareness were measured. Moving the window between monitors with different DPI settings was not exercised.
- Minimize, maximize and restore were driven through the OS `WM_SYSCOMMAND` path, not by clicking the rendered caption buttons. The buttons' presence and hit-test regions were verified separately.
- The system-menu popup, keyboard navigation and menu-item activation were not opened or tested. Only the menu handle and command inventory were inspected.
- The test does not cover packaged/MSIX startup, Windows 10, ARM64, other display scales, high-contrast themes, or other platforms.
- The host's SnapToDefaultButton setting can interfere with absolute cursor automation. The harness compensates by raising the probe window and confirming the pointer target before each drag; it does not change the system setting.
- No live model, cloud service or production runtime was used.

## Implementation notes

The project was generated with `dotnet new maui -n NativeWindowProbe --no-restore` using SDK 10.0.300. The template's Shell, sample page, sample fonts, images and platform folders other than Windows were removed. `MauiProgram` only registers the app, and `App.CreateWindow` returns an empty `ContentPage` with a window title. The default Windows app manifest keeps `PerMonitorV2, PerMonitor` DPI awareness. The test harness uses only Win32 P/Invoke and .NET base-class APIs.
