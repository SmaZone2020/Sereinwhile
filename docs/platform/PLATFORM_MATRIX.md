# Platform matrix — capability-driven support
MAUI HybridWebView 是候选宿主，React/Vite 构建共享 UI；服务端 .NET 独立运行。Web/Windows/Android 优先，Mac Catalyst/iOS/iPadOS 后续，Linux 先 Web。具体 MAUI 版本、最低 OS、Windows App SDK/WebView2 版本需按实际支持政策验证，不锁定未实测版本。

| Capability | Windows | macOS | Android | iOS | Web |
|---|---|---|---|---|---|
| UI host | WinUI/WebView2 | Catalyst/WebKit | Android WebView | WKWebView | Browser |
| Workspace | OS ACL + user grant | scoped URL/bookmark as applicable | SAF URI grant | document provider scoped URL | browser permission / upload |
| Persistent runtime | independent service/process | independent process subject to OS | constrained | constrained | server only |
| Custom window | candidate native + HTML | platform-specific | N/A | N/A | N/A |
| File watch | candidate FileSystemWatcher | platform test | provider dependent | limited | not guaranteed |

Windows normal full-trust desktop process can access paths available to its account; not administrator. Local policy further restricts agent scope. Mobile cannot promise indefinite background work; device offline means queued/blocked authorized operations, no false result. OS grants can be revoked, providers offline. All capabilities negotiated, not inferred by platform name. References: https://dotnet.microsoft.com/en-us/platform/support/policy/maui ; https://learn.microsoft.com/en-us/windows/apps/develop/files/ ; https://developer.android.com/training/data-storage/shared/documents-files ; https://developer.apple.com/documentation/uikit/providing-access-to-directories . Recheck before implementation.

## v0.1 platform support matrix — SW-0073 (2026-12-15)

The only supported and validated v0.1 UI surface is the **Web browser** loading the Host-served production web build over same-origin loopback/configured TLS. Native MAUI/WebView shells and native bridges are **not implemented** in this web-first v0.1 slice and are **Not Run**; no release claim is made for them. The SW-0005 Windows probe remains a historical OS-titlebar window spike only, not a product shell or WebView host.

| Surface | v0.1 status | Actually verified | Not Run / boundary |
|---|---|---|---|
| Web browser (Chromium/Chrome automation; Playwright) | **Supported / validated** | Python Playwright browser checks against real Host + disposable PostgreSQL + loopback synthetic provider: browser-language detection and `?lang=en`/`?lang=zh-CN` override with `html lang`; landmarks/heading/accessible names/alert/status/`aria-busy` semantics and accessibility-tree snapshot; keyboard focus-visible, keyboard navigation and Escape-cancelled confirmations; `prefers-reduced-motion`; forced-colors emulation + CSS contract; 200% viewport-derived zoom (640×512) and 400%/320px reflow; 44px touch nav/action targets; initial load/API/DOM/listener budgets and bounded view-switch soak; bounded API soak | Real OS screen readers, real OS IME/keyboard events, OS high-contrast settings beyond browser emulation, native browser-zoom UI/chrome, physical touch devices/safe areas/rotation, multi-tab/multi-user, Firefox/WebKit/Safari, live provider calls |
| Windows native shell (WinUI/WebView2, MAUI) | **Not implemented / Not Run** | None in v0.1 | Native window lifecycle, WebView2, OS IME/keyboard, screen reader (Narrator), Windows high contrast, DPI 100–200%, packaging/signing; SW-0005 spike only |
| macOS native shell (Mac Catalyst/WebKit) | **Not implemented / Not Run** | None | Native shell, WebKit, VoiceOver, zoom, safe areas, signing |
| Android native shell (Android WebView, MAUI) | **Not implemented / Not Run** | None | Native shell, soft keyboard/IME, TalkBack, safe areas, rotation, background limits, APK packaging |
| iOS native shell (WKWebView, MAUI) | **Not implemented / Not Run** | None | Native shell, keyboard/IME, VoiceOver, safe areas, rotation, background limits, IPA packaging |
| Native PlatformAdapter/Device Runtime bridge | **Not implemented / Not Run** | Browser adapter is unsupported by contract | File/system dialogs, notifications, tray, global shortcuts, trusted window chrome; no native bridge validation |

Browser automation validation is not native validation. Browser-emulated reduced motion, forced colors, viewport reflow/zoom, synthetic keyboard events and accessibility-tree queries do not replace real OS/device testing. See `tests/contracts/SW-0073/README.md`, `docs/design-system/VISUAL_TESTING.md` and `USER_ATTENTION.md`. SW-0074 prepared the local `v0.1.0-rc.1` release candidate (version/OCI/compose identity, bilingual README/quickstart, release notes, license/notice alignment, full local gate/browser verification and baseline refresh); no native shell claim is made, and Git tag, push, image publishing and public release remain pending explicit owner authorization. See `docs/releases/v0.1.0-rc.1.md`.
