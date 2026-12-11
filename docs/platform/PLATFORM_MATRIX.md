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
