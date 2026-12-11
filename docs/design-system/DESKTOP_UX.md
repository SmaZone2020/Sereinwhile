# Desktop — Cognitive Workstation
独立 App Shell：可信标题栏（自绘控件待审批，原生回退）、可折叠导航、主工作区、按需 Inspector、紧凑状态栏。标题栏/主导航/状态栏不随内容滚动；侧栏和 Inspector 各自滚动；主区明确 scroll owner。可调整面板仅在 beUI 支持或批准例外时使用。窗口收缩先隐藏低优先 Inspector，再折叠导航，最后主区重排；不可遮挡关闭、审批或暂停。

| 功能 | 桌面交互 |
|---|---|
| Chat | 主消息时间线、稳定 composer、可选来源/任务侧栏 |
| Discovery/Inbox | 筛选、列表、详情；阅读不抢焦点 |
| Workspace | 文件树、预览、任务上下文；编辑器待审批 |
| Mind/Journal | 真实状态、驱动力、事件、预算、可暂停 |
| Prompt/Lab | 专业面板、版本、实验；编辑器/图表例外审批 |
| Settings | 分组导航、权限变更预览与回退 |

键盘、焦点、右键（有替代入口）、Command Palette、快捷键冲突测试；主任务充分利用窗口宽度，不统一 max-width。窄桌面仍保留 Desktop 语义，不仅按像素切换成手机。应用模式可依设备能力和用户选择确定。标题栏 DPI、双击、缩放、最大化、系统菜单须原生测试。
