# 05 · 会话、上下文与认知黑板

## 会话模型

用户拥有永久主聊天；项目会话、多会话、分支和临时聊天独立存在。主动消息通过 Communication Router 写入目标会话；后台活动不追加到聊天。四层均可访问授权后的公共认知状态，不共享完整 messages 数组。

| 类型 | 生命周期 | 恢复内容 |
|---|---|---|
| Conversation | 长期或临时 | 可见消息、分支和引用 |
| Perception | 单轮 | 分类结果/事件引用 |
| Cognition | 单轮或连续活动 | 目标、候选、决策摘要 |
| Exploration | 多周期 | 研究问题、来源、未解问题、停止条件 |
| Dreaming | 一次批处理 | 输入水位、快照版本、变更提案 |
| Execution | 任务期间 | 计划、工具结果、检查点 |

会话字段：id、agentId、ownerId、type、layer、parentSessionId、relatedRefs、status、goalId、taskId、createdAt、lastActiveAt、policyVersion、contextSnapshotRef、checkpointRef、usage、retentionClass。临时会话不进入长期记忆、世界模型或后台认知。

## ContextRequest

输入：agentId、sessionId、layer、purpose、eventRefs、goalRefs、taskRef、tokenBudget、权限快照、当前时间与模型能力。输出：有序消息/数据块、sourceRefs、截断说明、tokenEstimate、promptVersion、contextHash。运行时上下文是临时投影，不是事实来源。

构建顺序：可信运行约束 → 核心身份 → Worker 指令 → 活动 Prompt → 用户允许的配置 → 相关状态/记忆/会话 → 当前事件及工具能力 → 输出契约。外部内容放在独立数据边界，保留来源，不得覆盖指令。先执行访问过滤再检索或拼接。

初始预算（提案，非模型窗口上限）：感知 2–4k；意识 12–24k；梦境按 16–48k 批次；执行 8–32k。输入预算须预留输出、工具结果、推理与安全余量。身份、当前任务、权限、必要引用不得静默截断；超限先淘汰重复与低相关历史，再用可追溯摘要替代；不足时分批或明确无法处理。

## Blackboard

仅保存当前投影及引用：stateVersion、activeGoals、motivationLevels、pendingEvents、openQuestions、runningTasks、discoveries、communicationCandidates、budget、nextWakeup。大型文件/原始消息/知识正文由所属模块保存。

Worker 提交 patch 时包含 expectedVersion、changedFields、sourceRefs、correlationId。内核验证所有权、权限和版本。梦境变更先进入待审核记忆队列，执行层只写任务结果。用户修正优先于模型推断。

## 检索策略

检索先按 Agent、授权、用途、时间有效性过滤，再结合全文、向量、实体关联与近期历史。采用 RRF（倒数排名融合）作为首版候选，随后去重和必要重排；无 embedding 时回退全文/标签/实体检索。文档与聊天引用保留原文定位。上下文压缩记录覆盖范围，不得用摘要覆盖原始事实或复活已删除信息。

研究参考 [R01, R03, R10, R11](../research/README.md)。
