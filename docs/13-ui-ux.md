# 13 · UI/UX 与客户端设计

方向：克制、现代、具有持续运行感；避免仪表盘堆满指标。beUI 为唯一默认授权组件来源；Gravity UI Icons 为唯一默认图标库，Motion 表达真实状态变化，支持减少动画。所有展示数据来自运行时，不虚构内心独白。

## 信息架构

| 分组 | 页面 |
|---|---|
| Personal | Home、Chat、Discovery、Inbox |
| Workspace | Projects、Files/Artifacts、Goals、Tasks |
| Knowledge | Knowledge、Memory |
| Cognition | Mind Studio、Journal、Dreams、Lab |
| Automation | Workflows、Schedules、Skills |
| System | Plugins、Models、Resources、Settings |

简洁模式默认显示 Home/Chat/Discovery/Inbox/Workspace/Settings；高级模式展开专业页面。导航可配置。Home 显示当前实际活动、重要发现、待审批、预算及快速输入。Chat 保留主时间线，支持项目分流、引用、流式状态与任务卡。Discovery 采用带证据的卡片，不把每次后台活动强推到 Chat。

Mind Studio 显示四层 Worker、当前目标、驱动力数值、注意力分布与下次唤醒；配置修改提供预览、解释、默认值、恢复和影响范围。Journal 支持按类型和时间筛选、来源与决策摘要展开。Memory 展示来源、状态、时间与编辑/删除。Dream Archive 展示实际变更；Lab 显示隔离实验结果，不与真实活动混淆。

## Onboarding

1. 连接本地/远程服务并验证身份。
2. 配置模型与硬预算，进行最小连通性测试。
3. 选择身份、兴趣与自主等级；默认不启用背景探索/主动通知。
4. 独立授权信息源、记忆、插件与通知，解释数据流向。
5. 显示快速启动和立即暂停入口；高级配置可延后。

## 原生客户端

Vite 生成静态构建，MAUI HybridWebView 加载本地 UI。PlatformAdapter 提供固定能力：平台信息、主题、通知、文件选择、外部链接等；生成内容与原生桥隔离。系统托盘、全局快捷键、Quick Entry、Mini Mind、Quick Capture、离线收件箱、设备管理作为客户端特色；平台不支持时禁用并说明。后台持续运行不依赖 MAUI 生命周期。

响应式与无障碍：桌面支持多栏与键盘操作；手机采用独立导航与页面流程，单栏、底部导航、按需 Bottom Sheet；触控目标、焦点、对比度、减少动画和屏幕阅读器测试纳入验收。采用超椭圆、思源宋体标题、vivo Sans 正文、Gravity UI Icons；禁止默认副标题。具体主题 token 属于提案。详见 [设计系统](design-system/README.md)。

## 默认 Agent 与品牌

Sereinwhile 为产品品牌，Lvy Ma 为可替换的默认人格；头像使用 [用户提供的设计资产](../profiles/lvy-ma/README.md)。产品图标与人格头像分离。用户可更换头像、名称、风格及自主设置；头像不映射虚构情绪状态。

## SW-0071 视图边界

桌面侧栏与移动端溢出菜单新增 Mind（状态+Journal）、Prompt Studio、Skill Studio & Lab、Plugins 视图（共享 Agent 选择器，Plugins 为 owner 级）；移动端底部导航保持 6 个 ≥44px 目标且不压缩为桌面布局。所有新视图仅复用既有已固定官方 beUI Base Button/Card/Input/Dropdown Menu（无新组件/固定项/例外变更），沿用超椭圆 token、焦点可见、减少动画、安全区与 en/zh-CN 文案一致性。插件页明确仅元数据、不加载代码；Prompt 激活/回滚、Skill 激活/禁用/撤销与插件启用/禁用/撤销均有内联确认及后果说明；Lab 明确仅确定性本地检查且不自动应用。空/加载/错误/离线/冲突/拒绝状态均来自真实 API 错误。

## SW-0073 v0.1 Web 无障碍、本地化与性能/浸泡预算

v0.1 的受支持且已验证 UI 面仅为 **Host 同源 Web 浏览器**；Windows/macOS/Android/iOS 原生 MAUI/WebView 壳、原生桥、真实 OS IME/键盘、物理安全区、真实屏幕阅读器、OS 高对比度与原生 200% zoom 均 **Not Run / Not Implemented**，不作任何未测平台发布声明（详见 [平台矩阵](platform/PLATFORM_MATRIX.md) 与 `USER_ATTENTION.md`）。

Web 端当前硬化：中文/英文 locale 资源完整性与静态引用检查（`config/locales.json`、`tests/spikes/SW-0060/check-foundation.mjs` 检查重复键/空值/占位符/缺失引用并报告计数）；`html[lang]` 跟随语言检测/`?lang=` override；引导/登录/错误态补齐 `main`/`h1`、`aria-busy`、`aria-invalid` 与 error `role=alert`；owner 桌面/移动导航与关键动作触控目标 ≥44px；官方 Base Button/Card/Input/Dropdown Menu/Switch 未改动（51 pinned files 不变），无新图标/例外；内联确认框焦点移到 Cancel 且 Escape 取消（`app/useConfirmationKeys.ts`）；`prefers-reduced-motion` 禁用 reveal/过渡；全局 `@media (forced-colors: active)` 禁用装饰渐变并保留系统焦点/边界；无显式 `layout` 参数时按 767px 视口/缩放动态切换独立移动/桌面布局，避免 200%/320px 横向溢出；`config/performance-budgets.json` 记录资源体积/初始加载/API 请求/DOM/监听器/浸泡预算，`tests/contracts/SW-0073/runner.mjs` 在真实 Host + 一次性 PostgreSQL + 回环 synthetic provider 上验证。真实 OS/原生/屏幕阅读器验证仍为 Not Run，浏览器仿真不替代原生测试。按 beUI Only 政策未新增自绘 skip-to-main 可见链接（官方无 Skip Link 组件），记录为缺口；Prompt Input 内部发送/停止 32px 与 Switch 28px 轨道高度属于既有官方组件缺口，未修改内部。
