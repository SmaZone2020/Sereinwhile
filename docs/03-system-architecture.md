# 03 · 系统架构

采用模块化单体 + 独立插件隔离 + 可替换客户端。首版一个 .NET Host；运行时无需任何界面在线。四层是逻辑 Worker，不是四个独立人格。

```mermaid
flowchart TD
 UI[Web / MAUI] <--> API[API / SignalR]
 API --> CP[Control Plane]
 CP --> K[Cognitive Kernel]
 K --> S[Subconscious]
 K --> C[Consciousness]
 K --> D[Dreaming]
 K --> E[Execution]
 S <--> B[Cognitive State / Blackboard]
 C <--> B
 D <--> B
 E <--> B
 K --> R[Runtime: Sessions / Context / Scheduler / Models]
 R --> P[Policy-enforced Plugin Gateway]
 P --> X[Isolated capability providers]
 B --> DB[(PostgreSQL)]
 R --> DB
```

## 边界与模块所有权

| 模块 | 独占写入责任 | 对外契约 |
|---|---|---|
| ControlPlane | 配置版本、授权、预算政策、审批 | PolicyDecision、ConfigurationChanged |
| Cognition | 认知周期、候选行为、驱动力与注意力 | CycleCompleted、GoalProposal |
| State | Blackboard 投影、世界状态引用 | StateSnapshot、StatePatchRequest |
| Memory | 记忆事实、索引、删除、变更审核 | MemoryQuery、MemoryPatch |
| Knowledge | 来源、知识条目、关系、研究问题 | Discovery、KnowledgeClaim |
| Runtime | 唤醒、会话、任务与检查点、模型用量 | WakeRequest、TaskState |
| Communication | 消息草稿、投递、反馈、收件箱 | MessageProposal、DeliveryReceipt |
| Plugins | 注册、隔离、能力描述及事件接入 | CapabilityDescriptor、ToolResult |
| Workspace | 文件与成果元数据、版本 | ArtifactRef、FileAccessDecision |
| Lab | 实验、回放、评分数据 | ExperimentRun、EvaluationResult |

所有跨模块修改通过应用服务/领域事件，禁止共享可变内存对象作为事实来源。模块内部可同步调用；跨认知活动使用持久化事件与结果引用，进程内 Channels 仅用于唤醒/传递提示。

## 四层 Worker

| 层 | 输入 | 输出 | 不负责 |
|---|---|---|---|
| 潜意识 | 事件、近期状态、预算 | 分类、合并、唤醒建议 | 对外执行或直接发消息 |
| 意识 | 相关记忆、目标、事件、驱动力 | 候选行动、计划、提案、回复草稿 | 绕过审批或直接写事实 |
| 梦境 | 记忆、事件、旧结论、反馈批次 | 带来源的变更提案、冲突 | 外部副作用或修改权限 |
| 执行 | 已核准任务、步骤、工具权限 | 工具结果、成果、进度 | 扩大范围或自主改变系统策略 |

## 一致性与并发（提案）

每 Agent 一个意识层决策写入者；潜意识可并行预处理，梦境用固定读快照批处理，执行任务可有限并行。结果提交带 expectedVersion，冲突时重新读取并重新评价；不得盲目覆盖。工作队列记录 lease、leaseUntil、attempt，恢复后只领取过期且允许重试的任务。网络模型调用不占用长数据库事务。

领域变更与 outbox 同一事务提交，消费者记录 eventId 去重。对外副作用采用稳定操作标识与结果核对；提供方不支持幂等且结果未知时，标记 Unknown，等待人工确认。不能承诺分布式 exactly-once。

## 状态机

Agent 总体：Paused / Available / Stopping；Worker 独立为 Sleeping / Observing / Thinking / Exploring / Working / Reflecting / Waiting / AwaitingApproval / Failed。总体状态由真实 Worker 状态投影得出，不用一条枚举覆盖并行活动。

服务关停时停止领取任务、提交已完成结果、标记未知外部结果，下一次启动从持久化检查点恢复。时间使用 UTC 存储，调度按用户 IANA 时区解释；使用可注入时钟处理夏令时、离线补偿及回放。

研究依据：[R01, R02, R03, R04](../research/README.md)。四层异步组合是本项目设计，不是论文直接给出的结论。

## v0.2 模块补充

Temporal Engine 归属 Runtime；Radar 归属感知/Discovery；Evolution Engine 协调 Reflection、Lab 与 Control Plane；Profile 归属 Control Plane。Commons 是远期可选生态，不是核心依赖。详见 [增补设计](15-evolution-time-radar.md)。

## SW-0075 边界注记

模型工具调用与自动记忆提取作为 Host 应用服务运行：工具调用运行复用现有任务/工具授权/审批与 MCP 执行边界，要求 owner 认证触发、Host 环境选择加入、逐 Agent 开关与 `Available` 状态；模型仅输出严格 JSON 提案，Host 预检后才可能自动执行已授权 `ReadOnly` 工具，外部/变更类调用只创建审批卡且必须经既有任务工具执行路径由所有者批准后执行。记忆提取为独立有界后台循环，通过现有模型执行授权/预算/账本边界产生仅待审核的 `Pending` 候选并带聊天/周期来源，绝不自动提交记忆或画像事实；所有者通过 owner 认证 API/UI 审核/忽略/删除或关闭逐 Agent 开关。两者均不记录私有推理、prompt/响应正文或密钥。

## SW-0072 边界注记

沟通策略/本地通知、更丰富的 Radar 来源与工作区操作作为 Host 应用服务运行于新增有序迁移 `18:communication-workspace-radar`：Communication 评估复用 `InboxService` 的确定性价值公式与规则，以持久化回执历史执行免打扰（跨午夜/时区）、每日上限、最小间隔、阈值、静音、过期、去重、默认关闭、Agent 暂停/撤销与渠道授权检查；唯一显式渠道 `local-inbox` 仅在 Sereinwhile 内写入持久化本地通知与投递回执，不弹系统通知、不抢焦点、不访问外部网络，未新增后台主动生成循环（评估由所有者显式触发且策略默认关闭）。Radar 增加 Host 已审核来源目录与每主题受限 source id/搜索词、乐观版本更新与审计，保持 HTTPS/Host 白名单/自主开关/Agent Available/opt-in/后台循环 env 门控；`SEREINWHILE_RADAR_ALLOW_LOOPBACK=1` 仅显式允许测试用回环 HTTP feed，浏览器绝不抓取。Workspace 注册所有者根目录并签发 owner/Agent 受限前缀、操作、过期与可撤销授权，实际读写/列表/状态/原子写入在打开与重命名前重新检查路径与符号链接/junction/重解析点并拒绝密钥类文件名/二进制/超限/穿越，全部操作要求审计；Execute 仅通过 Host 配置的命名白名单命令运行（无 shell、最小环境、授权根内 cwd、超时/输出上限），未配置时经真实授权路径后失败关闭 `WorkspaceExecutionUnavailable`。Device Runtime 配对/远程桥接仍不在本轮范围。详细契约见 API_CONTRACT 与 DATABASE_SCHEMA。

## SW-0071 边界注记

插件清单/生命周期、Mind/Journal、Prompt Studio、Skill Studio 与 Lab 评估作为 Host 应用服务运行于新增有序迁移 `17:plugins-studios`：插件仅保存/审核元数据并执行 quarantine/reviewed/rejected/enabled/disabled/revoked 生命周期，Host 不加载、解析或执行任何插件代码，也不因注册/审核授予能力；Mind/Journal、Prompt Studio、Skill Studio 与 Lab 运行均按 owner/Agent 隔离（插件按 owner 隔离），所有管理读写使用 owner 认证（dev no-auth 失败关闭 403）并对变更写必需审计（不可用则失败关闭）。Prompt Studio 激活仅将已审核英文提示词作为低优先级补充块附加到对应 Agent 的聊天系统提示词，不替换 Constitution/宿主策略/权限/预算；无可激活提示词时聊天默认行为不变。Lab 仅运行确定性本地检查并保存哈希/结果，不调用模型或网络，不自动激活/应用任何目标。详细契约见 API_CONTRACT 与 DATABASE_SCHEMA。
