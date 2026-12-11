# 02 · 产品需求与功能地图

优先级：P0 核心自主纵切；P1 日用正式版；P2 增强与生态。优先级不改变安全约束，涉及的控制功能必须与能力同时上线。

## 通用 Agent 基线

| ID | 能力 | 要求 | 阶段 |
|---|---|---|---|
| G01 | Chat | 流式回复、停止、重新生成、消息编辑/分支、主会话、项目会话 | P0/P1 |
| G02 | 多模态 | 图片、文件、可用模型支持的媒体；显示不支持原因 | P1 |
| G03 | Model | 多 Provider、模型能力探测、会话级配置、用量记录 | P0 |
| G04 | Workspace | 文件上传/预览/搜索、授权目录、版本、成果下载 | P1 |
| G05 | Artifacts | 独立预览、Markdown/代码/文档/表格等生成成果 | P1 |
| G06 | Tools | 结构化调用、校验、可取消、失败说明、审批 | P0 |
| G07 | Research | 公共资料搜索、多来源引用与报告 | P0/P1 |
| G08 | Task | 持久化任务、有限重试、检查点、进度及并行 | P0/P1 |
| G09 | Automation | Cron、条件、事件、手动启动；用户与自主计划分区 | P1 |
| G10 | Workflow | 声明式流程、可视化编辑、人工审批节点 | P1/P2 |
| G11 | Integration | MCP Client/Server、Skills、SDK、API、CLI | P1 |
| G12 | Execution | 受限隔离任务环境、授权网页操作及办公成果 | P1/P2 |
| G13 | Subagents | 有限委派、继承更窄权限/预算、任务结果回传 | P1/P2 |
| G14 | Voice | 语音输入/播放；实时语音另行评估 | P2 |
| G15 | Device | 同步、设备撤销、原生通知、离线收件箱 | P1 |

## 特色认知功能

| ID | 功能 | 用户可见效果 | 阶段 |
|---|---|---|---|
| C01 | Mind Studio | 四层真实状态、驱动力、模型、预算与配置 | P0/P1 |
| C02 | Discovery | 经过来源验证的自主发现与研究成果 | P0 |
| C03 | Agent Journal | 可筛选的活动、证据、资源消耗与结果 | P0 |
| C04 | Knowledge Evolution | 新旧知识关联、过期与冲突修正 | P1 |
| C05 | Living Projects | 项目目标、决策、资料、当前状态和待解决问题 | P1 |
| C06 | Initiative | 可接受、修改、拒绝的研究与行动提案 | P1 |
| C07 | Attention | 资源分配、优先级、抢占及冷却 | P0/P1 |
| C08 | Cognitive Inbox | 发现、待确认、冲突、进度、审批 | P0/P1 |
| C09 | Dream Archive | 记忆变更前后差异和撤销建议 | P1 |
| C10 | Cognitive Lab | 隔离回放、模型与参数对照、评价导出 | P2 |
| C11 | Teach Mode | 从明确反馈生成可审阅的 Skill/Workflow 草稿 | P2 |
| C12 | Cognitive Snapshots | 可控快照、差异和实验分支 | P2 |
| C13 | Adaptive Depth | 按复杂度和预算选择认知深度 | P0/P1 |
| C14 | Dual Review | 重要结论由可选独立模型复核 | P1 |
| C15 | Shadow Mode | 新策略仅产出建议、不改变外部状态 | P1 |

Personal Radar、Research Notebook、Opportunity Engine 等归入 Discovery 或 Living Projects；Time Machine、Cognitive Diff 归入 Snapshots；不增加独立运行内核。

## 关键用户故事

| 场景 | 验收 |
|---|---|
| 用户订阅某技术方向后离开 | 后台可在限额内自主学习；信息有来源；重复发现合并；无价值时休眠 |
| 用户否决某主题 | 停止该主题后续自主探索，保留用户允许的历史；禁止自动重开 |
| 用户重新打开应用 | 显示真实运行状态、未读发现、任务进度；无需重述项目背景 |
| 用户关闭主动通知 | 不再生成主动推送；可保留独立发现流（取决于设置） |
| 用户要求临时会话 | 内容不进入长期记忆、项目画像或后台探索；可清除临时上下文 |
| 用户修改驱动力 | 新配置经版本验证并影响后续决策；可恢复默认、先做影子实验 |
| 服务中断 | 认知与任务状态恢复；不可确认是否完成的副作用不自动重复执行 |

所有页面应提供空状态、权限不足、失败、暂停、离线和预算耗尽状态。系统从未做过的工作不得显示为已完成。

## v0.2 方向增补

新增实例隔离、自由好奇心、Temporal Engine、Personal Radar、Evolution Engine 及远期 Commons，见 [增补设计](15-evolution-time-radar.md)。官方默认 [Lvy Ma](../profiles/lvy-ma/README.md) 支持头像、人设编辑、更换与恢复默认；不预置用户私人记忆。
