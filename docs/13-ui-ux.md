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
