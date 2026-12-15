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

### SW-0073 baseline — browser accessibility, localization and performance/soak (2026-12-15)

v0.1 唯一受支持/验证的 UI 面是 **Web 浏览器**；原生 MAUI/WebView 壳、原生桥与打包不在本轮实现（**Not Implemented / Not Run**），不作原生发布声明。

真实渲染证据在 `tests/contracts/SW-0073/screenshots/`（11 张有界截图，无 DEBUG 捕获）：desktop 1440×900 light 确认框键盘焦点/Escape、forced-colors 仿真、reduced-motion、zh-CN Workspace、zh-CN Setup，desktop dark Control center，mobile 390×844 light Workspace、dark Control center、zh-CN Workspace，mobile 320×640 400% reflow，以及 desktop 640×512（视口折算 200% zoom）自动切换到独立移动布局。复现：`$env:PG_BIN='C:\Program Files\PostgreSQL\18\bin'; node tests/contracts/SW-0073/runner.mjs`（真实 Host + 一次性 PostgreSQL + 回环 synthetic provider + Playwright/Chromium 系统 Chrome 回退；仅回环请求）。

实际通过浏览器验证：浏览器语言自动检测、`?lang=en`/`?lang=zh-CN` override 与 `html[lang]`/`data-locale` 同步；`main`/`nav`/`h1` 语义与无名称控件检查；`aria_snapshot()` 可访问性树语义；登录/引导错误 `role=alert`/`aria-invalid`/焦点回退；owner 桌面键盘 Tab 导航与 Enter 激活、焦点 `:focus-visible` 2px ring；Control center 撤销确认与 Workspace 写入确认的焦点移动到 Cancel、Escape 取消；reduced-motion 仿真下 reveal 动画/按钮过渡禁用；forced-colors 仿真下环境渐变禁用、焦点仍为 2px 系统高亮、token 边界保留；320×640（约 1280px 宽度 400%）与 640×512（约 1280×1024 的 200% 视口折算）无水平溢出、主导航/主要动作不裁剪、移动导航 6 个目标 >=44px 且可见应用按钮 >=44px（官方 Prompt Input 内部发送/停止 32px 与 Switch 轨道高度 28px 记为未修改组件缺口）；初始加载/API 请求/DOM 节点/视图切换请求数/重复循环 DOM 增长/受跟踪 window/document 监听器与 interval 增长均在 `config/performance-budgets.json` 预算内（观测值记录于 `tests/contracts/SW-0073/README.md`）；本地 API soak 验证重复读写后 `profile_fact` 行数稳定且 p95 延迟低于预算上限。

模拟与真实边界：Keyboard 事件、reduced-motion、forced-colors、200%/400% 视口折算、触摸尺寸与可访问性树均通过 Playwright Chromium 仿真/自动化执行，**不是**真实 OS 键盘/IME、真实屏幕阅读器（VoiceOver/Narrator/TalkBack）、OS 高对比度主题、原生 WebView 200% zoom、物理触摸设备/安全区/旋转或 native shell 验证。按组件政策未新增 skip-to-main 可见链接：beUI 官方索引未提供 Skip Link 组件，自定义 focus-visible anchor 会违反官方组件唯一来源政策，已记录为缺口。所有原生平台相关项均为 **Not Run**（详见 `USER_ATTENTION.md` 与 `TODO.md`）。

### SW-0074 baseline refresh — release candidate v0.1.0-rc.1 (2026-12-15)

发布候选版本的完整本地浏览器矩阵已重新运行并刷新/核验所有已跟踪基线（无 DEBUG 捕获；`git status` 无未跟踪 DEBUG 文件）：SW-0017 browser（40 matrix + interaction + Host restart resume，45 张，8 个文件字节变化）、SW-0061（17）、SW-0062（34）、SW-0063（27）、SW-0064（37）、SW-0065（31）、SW-0070（16）、SW-0071（36）、SW-0072（19 张/15 变化）、SW-0073（11 张/10 变化；API soak p95 572.4 ms/max 690.0 ms，初始加载 241.3 ms/7 API 请求/125 初始-275 峰值 DOM/0 增长，profile_fact 行数 1）、SW-0075（22）；fixture 基线 SW-0060 11 张（0 failures）与 SW-0006 67 张（64 cases/0 failures）重新核验（字节未变）。SW-0017 与 SW-0061 出现已记录的时序型重试，SW-0065 verify 断言更新为 SW-0072 版本化 Radar payload；完整记录见 `docs/releases/v0.1.0-rc.1.md` 与 `TODO.md` SW-0074。Docker 镜像构建与 SW-0032 Docker 运行时 smoke 因本机 Docker daemon 不可用为 **Not Run**；原生/真实设备项仍为 **Not Implemented / Not Run**。
