# Native Bridge and window management
可信 React 本地应用通过 typed PlatformAdapter 访问有限本地能力；浏览器实现 unsupported；MAUI 实现按设备 capability。桥方法只允许明确列出的 schema，验证来源、请求、权限、状态；外部网页、生成 HTML、第三方不可信 frame/插件没有桥。文件选择走系统对话框；窗口操作仅可信 UI，不暴露给 Agent 自主执行。

Windows 标题栏 Spike：候选 MAUI/WinUI AppWindow 或 OverlappedPresenter 管理系统 chrome；WebView2 的 non-client region 支持候选可用 `app-region: drag/no-drag`，需验证 SDK 与导航生效时机、点击区、DPI、多屏、Snap、双击、系统菜单、边框。全 HTML 自绘控件不是自动批准；先查 beUI 组合，再申请缺失窗口按钮与视觉结构。默认保留原生标题栏回退；macOS 优先系统窗口按钮，WKWebView 单独验证；移动/Web 不显示桌面窗口控制。禁止 JS 定时修改窗口坐标模拟拖动。

WindowAdapter 候选：minimize/maximize/restore/toggleMaximize/close/getState/startDragging（仅可实现平台）、stateChanged；Tray/Notifications/GlobalShortcuts/Workspace/SecureStorage 各有 capability。close 不等于停止后台，用户可明确退出运行时。全屏、置顶按需审批设计；支持键盘和可访问名称。Native integration 测试独立于 Playwright。

参考 https://learn.microsoft.com/en-us/dotnet/maui/user-interface/controls/titlebar ; https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2settings.isnonclientregionsupportenabled ; https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.overlappedpresenter.setborderandtitlebar （候选 API，未编译验证）。
