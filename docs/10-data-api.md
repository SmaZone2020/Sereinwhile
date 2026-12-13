# 10 · 数据模型与接口草案

> 说明：本文是长期设计档案中的 API 草案，不是当前可执行契约。当前实现使用无版本前缀的 `/api`、SSE 和单 owner loopback 边界；请以 [API 契约](architecture/API_CONTRACT.md)、[数据库结构](architecture/DATABASE_SCHEMA.md) 和代码为准。本文中的 `/api/v1`、SignalR、分页、Marten/outbox 等尚未实现。

PostgreSQL 为唯一主要事实来源。以下为逻辑契约，非最终迁移脚本。数据库模式、EF Core 与 Marten 事务整合在 Phase 0 验证。

| 聚合/表 | 关键字段/约束 |
|---|---|
| Agents, AgentConfig | ownerId、agentId、configVersion、mode、stateVersion |
| Sessions, Messages | agentId、sessionId、parentId、role、sequence、retentionClass |
| Goals, ResearchTopics | scope、status、priority、budget、successCriteria、expiresAt |
| CognitiveCycles | triggerRefs、candidateRefs、decision、model/promptVersion、usage |
| MotivationStates | driveId、value、updatedAt、version |
| Events, Outbox, InboxReceipts | eventId 唯一、type、schemaVersion、correlationId、causationId、occurredAt |
| Tasks, Steps, Checkpoints | leaseUntil、attempt、operationId、status、resultRef |
| Memories, Sources | owner/agent、version、sourceRefs、validFrom/To、recordedAt、retention |
| Entities, Relations, Knowledge | scope、validity、sourceRefs、confidence、status |
| Embeddings | sourceId、modelId、dimension、contentHash、vector；按模型代际分索引 |
| Discoveries, Proposals, Deliveries | topicId、evidenceRefs、status、dedupeKey、deliveryTime |
| Permissions, Approvals, Devices | scope、expiry、revocation、policyVersion |
| BudgetLedger | reserved、actual、currency、provider、requestId 唯一 |
| Artifacts, WorkspaceFiles | version、contentHash、storageRef、scope |
| Snapshots, Experiments | configVersion、inputRefs、seed、datasetVersion、deletionPolicy |

推荐关系数据由 EF Core 管理，Marten 仅管理认知域文档/事件流（候选），不得同时拥有同一个聚合。首版可以 EF Core + 事务性事件/outbox 完成纵切，待有事件回放需求再决定是否引入 Marten/Wolverine。向量与索引是可重建衍生数据，文件正文保存在获准的文件存储中，数据库只存元数据。索引至少覆盖 agentId+status、agentId+time、topicId、sourceId、eventId、nextWakeup；中文全文检索需单独测评，不能假设 PostgreSQL 默认分词适合中文。

## API 草案

REST `/api/v1`；身份与所属 Agent 从可信认证会话确定。所有变更端点检查授权、版本及幂等键。列表使用 cursor pagination。SignalR 用于事件通知与流式片段，不作为事实来源。

| 路径 | 语义 |
|---|---|
| GET /agents/{id}/status | 真状态、各 Worker、预算、下次唤醒 |
| GET/PATCH /agents/{id}/config | 配置及 expectedVersion |
| POST /agents/{id}/control | pause/resume/mute/wake/stop 等受限命令 |
| GET/POST /conversations | 会话及新建 |
| GET/POST /conversations/{id}/messages | 消息列表与用户输入 |
| GET /discoveries ; GET /inbox | 自主发现与收件箱 |
| POST /proposals/{id}/decision | accept/reject/defer |
| GET/PATCH/DELETE /memories/{id} | 可审阅、纠正、删除 |
| GET /tasks ; POST /tasks/{id}/cancel | 任务查看与取消 |
| GET /journal ; GET /usage | 真实活动与费用 |
| GET /plugins ; POST /approvals/{id}/decision | 插件管理视图及审批 |

事件信封示意：

```json
{"eventId":"evt-001","type":"knowledge.discovery.created","schemaVersion":1,"agentId":"agent-example","occurredAt":"2026-12-11T00:00:00Z","correlationId":"cycle-example","causationId":"evt-parent","payloadRef":"discovery-example","sequence":42}
```

SignalR 推送 agent.status.changed、chat.delta、chat.completed、task.changed、inbox.changed、budget.changed。重连后按 sequence 拉取缺失事件或重新获取快照。授权改变时停止不再允许的订阅。API 不允许客户端直接声明某工具已执行或修改全局认知状态。
