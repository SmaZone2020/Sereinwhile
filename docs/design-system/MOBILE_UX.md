# Mobile — Personal Intelligence
独立页面栈与底部导航（Home, Chat, Discovery, More，最终映射需原型验证）；不把桌面侧栏简单压缩。优先快速交流、发现、审批、任务状态和暂停；完整控制仍可通过 Settings/More 到达。无平台能力时解释限制，不伪造操作。

| 功能 | 移动交互 |
|---|---|
| Home | 紧凑真实状态、待审批与近期发现 |
| Chat | 全屏对话，composer 位于可见键盘上方，中文 IME 安全 |
| Discovery | 单栏列表、详情页、返回保留位置 |
| Workspace | 文件选择器、列表与预览；设备能力探测 |
| Mind/Lab | 概览、暂停、查看结果；复杂编辑转桌面而非硬挤 |
| Approval | beUI 已有 Bottom Sheet/对话框或申请缺口，明确风险 |

安全区、软键盘、动态视口、屏幕旋转、离线缓存、系统返回、触控（主要目标建议 44x44 CSS px）实测。关键操作不可仅 Hover/长按/滑动触发，提供可发现替代。勿强制横屏，不默认多列统计卡片。共用 API、状态、主题、业务逻辑；Desktop/Mobile View、导航和交互独立。
