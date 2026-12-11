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
