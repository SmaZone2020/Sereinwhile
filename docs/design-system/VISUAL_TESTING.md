# Visual acceptance
UI 任务交付真实截图和交互记录，不得以 mockup 或编译代替。Playwright Web 端测试候选，MAUI 原生测试分开；对比截图须固定字体、数据、主题、视口、动画状态和版本。截图中不能出现私人数据。图像差异是提示，人工仍审查对齐、层次、密度、冗余副标题和组件来源。

| Profile | CSS viewport |
|---|---|
| Small mobile | 320×640 |
| Standard mobile | 390×844 |
| Large mobile | 430×932 |
| Tablet | 768×1024 |
| Compact desktop | 1024×768 |
| Laptop | 1366×768 |
| Desktop | 1440×900, 1920×1080 |
| Wide | 2560×1440, 3440×1440 |

每个改动至少覆盖相关标准与窄尺寸、明暗、长/空/错误/loading、真实交互；发布前全矩阵。Native Windows DPI 100/125/150/200%，多显示器、拖动、Snap、最大化/还原；Android/iOS 键盘、安全区、旋转、返回；WebView2/Android WebView/WKWebView 分别记录。WCAG 2.2 AA 为目标（对比、焦点、可访问名称、reflow、减少动画）；专业二维内容可局部滚动。未经实测记 Not Run，不能 Done。验收报告记录 screenshots、viewport、locale、theme、browser/runtime、checks、failures。

## SW-0060 baseline — Digital Humanism beUI foundation (2026-12-15)

### SW-0061 baseline — chat images and reasoning effort (2026-12-15)

Real-Host browser evidence in `tests/contracts/SW-0061/screenshots/` (17 captures:
desktop 1440×900 light/dark persisted image turns, mobile 390×844 light/dark
persisted image turns, effort menu, attachment preview/previews validation,
image error fallback, reduced-motion, narrow 320×640 attachments, 390×430
keyboard viewport, safe-area, disabled controls, zh-CN, and desktop/mobile resume
after Host restart). `npm --prefix src/Sereinwhile.MobileWeb run build` + `node
tests/contracts/SW-0061/runner.mjs` reproduced them with headless Chrome against
the real Host, disposable PostgreSQL and loopback synthetic provider. Native OS
file-picker dialogs, real IME, screen reader/high-contrast/200% zoom were Not
Run; the hidden native file input was driven programmatically through the
browser engine.

### SW-0062 baseline — setup wizard, login and control center (2026-12-15)

Real-Host browser evidence in `tests/contracts/SW-0062/screenshots/` (34
captures): desktop 1440×900 light/dark and 1024×768 light setup access,
provider pending/ready, first-Agent step, pending/existing workspace guidance,
login error/session-expired/focus/rate-limit, control center list/detail/create/
revoke confirmation/version conflict/zh-CN/loading/error/offline, owner chat,
skipped setup, control empty, dev no-auth direct chat; mobile 390×844 light/dark
setup access reduced-motion, pending workspace, control pending/list/detail/
create/reduced-motion and 320×640 control center. `node
tests/contracts/SW-0062/runner.mjs` reproduced them against real Host processes,
disposable PostgreSQL, a loopback synthetic provider and owner-auth/dev-no-auth
phases. Native OS IME/keyboard, physical safe areas, screen reader/high-contrast/
200% zoom and Docker UI smoke were Not Run.

### SW-0063 baseline — memory, profile and cognition (2026-12-15)

Real-Host browser evidence in `tests/contracts/SW-0063/screenshots/` (27
captures): desktop 1440×900 light Memory/confirm/Profile/Cognition, dark
Memory/Profile/Cognition and zh-CN Memory/Profile/Cognition; desktop 1024×768
loading/error states for Memory/Profile/Cognition; desktop 1440×900 cognitive
loop On with real committed action; mobile 390×844 light Memory/confirm/Profile/
Cognition and dark Memory/Profile/Cognition; mobile 390×844 dark reduced-motion
Memory; mobile 320×640 light Memory/Profile/Cognition. `node
tests/contracts/SW-0063/runner.mjs` reproduced them against real Host processes,
disposable PostgreSQL, a loopback synthetic provider and main/loops phases.
Native OS IME/keyboard, physical safe areas, screen reader/high-contrast/200%
zoom and Docker UI smoke were Not Run.

### SW-0060 baseline — Digital Humanism beUI foundation (2026-12-15)

实际渲染证据和命令见 [tests/spikes/SW-0060/README.md](../../tests/spikes/SW-0060/README.md)。基线截图在 `tests/spikes/SW-0060/screenshots/`：desktop 1440×900 / mobile 390×844 的 light/dark chat、reduced-motion、zh-CN（浏览器自动与 `?lang=zh-CN` override）、键盘焦点（桌面导航与移动端 composer）、以及模拟 `corner-shape: round` 降级。SW-0006 fixture 64-case 矩阵（显式 `locale="en-US"` 以保持英文断言确定性）会更新 `tests/spikes/SW-0006/screenshots/` 基线。浏览器检查记录：Chrome 158.0.8127.108 headless、superellipse 计算值、`@supports` 规则、token 对比、light/dark 切换、焦点 `:focus-visible` outline、composer focus-within、无水平溢出/外部请求、reduced-motion 禁用 CSS 动画与过渡、locale 自动检测与 query 覆盖。Native、真实 OS IME、屏幕阅读器、200% zoom/high-contrast 与真实主机 SW-0017 全矩阵未在本轮通过，详见 SW-0060 README。
