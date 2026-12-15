# 04 · 认知决策与调度规范

状态：算法 v0.1 提案。核心思想已确认：数值驱动力 + 语义评价 + 确定性约束。参数必须可配置和回放。

## 周期契约

WakeRequest → 合并/去重 → 预算预留 → Context Engine → 候选生成 → 语义评分 → 策略筛选 → 选择/休眠 → 任务或提案 → 持久化反馈 → 下次唤醒。用户消息优先于背景活动；用户显式指定的任务不受好奇心分数压制。权限和预算是硬门槛，不参与可被高效用抵消的评分。

## 驱动力

| 驱动力 | 有价值的活动 | 初始权重（示意） |
|---|---|---:|
| Curiosity | 识别并研究未知问题 | .7 |
| Learning | 得到可验证的新增知识 | .8 |
| Relevance | 与明确兴趣/项目相关 | .9 |
| GoalProgress | 推进已授权目标 | .8 |
| Novelty | 补充新证据而非重复 | .6 |
| Uncertainty | 澄清事实冲突 | .5 |
| Maintenance | 维护认知状态 | .4 |

每项配置包括 id、描述、weight、baseline、growth、decay、saturation、event triggers、冷却及独立预算。自定义驱动力只能生成有限类型的候选，不得定义新的工具权限。

设强度 m ∈ [0,1]，经过 Δt 小时后：

```
m_pre = clamp(b + (m-b)*exp(-lambda*dt) + g*dt + bounded_event_boost, 0, 1)
m_next = clamp(m_pre - k*verified_satisfaction, 0, 1)
```

b 为基线，g 为单位时间增长，lambda 为回归系数，k 为满足后的下降系数。verified_satisfaction 基于已验证成果，不基于调用数量；失败不视为满足，并触发冷却避免反复重试。具体参数由 Lab 校准。时间过长应限制单次增长，离线不补发大量探索活动。

## 候选行为与选择

候选类型：Observe、Explore、Learn、Continue、Reflect、Propose、ExecuteAuthorized、Communicate、Wait、Rest。每轮生成 1–4 个有界候选，并始终包含 Rest；来源可包括已授权目标、未完成研究、外部事件和知识缺口。候选须有明确 scope、expectedOutcome、evidenceRefs、估计成本、结束条件。

归一化效用：

```
benefit(a) = sum(w_i*m_i*s_i(a)) / max(epsilon, sum(w_i))
U(a) = benefit(a) - alpha*cost(a) - beta*residualRisk(a) - gamma*redundancy(a)
```

s_i 是模型在 [0,1] 内依据证据的语义分数；cost 为相对可用预算的保守估计；residualRisk 仅针对已经允许的低风险行为。证据不充分应降低置信度；校验拒绝 NaN、非法枚举和缺失引用。先过滤禁止项，再排序；同分优先成本更低且延续有效研究者。无合法候选或 U 未达阈值时选择 Rest/Wait。初始阈值建议 0.15，需实验；Rest 不发消息。

## 唤醒与注意力

- 事件去重键为来源+稳定事件 ID；对相近事件按主题窗口合并。
- 心跳只检查是否有到期任务、事件或状态变化；无变化时不调用 LLM。
- 建议后台唤醒窗口 5–60 分钟，空闲指数退避，最大间隔可配置；用户消息和明确到期事项可提前唤醒。梦境可按时间、待处理数量与可用预算触发。
- 使用独立用户交互预算、背景预算、维护预算、已授权任务预算；并发预留后才发起调用。用户任务抢占只发生在安全检查点；不强行重试不确定的外部操作。
- 每轮限制候选数、模型调用数、连续活动时间和可产生的子任务；无新增证据时降低优先级。

## 目标与反馈

Goal 类型：User / Derived / Exploration / Maintenance；状态 Draft → Approved/Active → Paused / Completed / Abandoned / Rejected。自主目标仅在用户启用相应策略时创建，长期或需新增数据访问的目标以提案呈现。目标含来源、scope、成功条件、预算、有效期及停止条件。

反馈更新提案、主题、重复惩罚和可选的非核心偏好；不以回复次数或使用时长优化。自适应参数必须在用户授权范围内，有版本与回滚，默认不自动修改核心参数。

## 失败路径

模型输出非法 → 一次有限纠正 → Rest/失败记录；预算不足 → 暂停/延期；权限撤销 → 停止并丢弃待执行候选；模型不可用 → 降级或等待；重复事件 → 幂等确认；版本冲突 → 有限重新评价。每次决策保存候选及评分、配置/模型版本和简短依据，不保存隐藏推理轨迹。

理论参考 [R05, R06, R07, R13](../research/README.md)。算法公式为本项目假设，尚无实证。

## 实现注记（SW-0070）

Host 在既有规则型反思循环之外新增逐 Agent 显式选择加入的模型驱动认知周期（`modelCognition`）：使用现有 `ModelExecutionService` 的授权/硬预算/账本边界与 `BudgetCategory.UserInteraction`，请求有界（最大输出 256 tokens、有界超时、每周期稳定幂等键），只接受严格 JSON 提案 Schema；解析失败、超长或包含外部动作时降级为 Rest。提案经 Host 选项过滤、MotivationSelector 评分后由 CognitiveKernel 最多提交一个动作；Rest 始终存在且不产生外部副作用。`MotivationSnapshot` 的驱动力、版本、更新时间与待处理反思状态持久化于 `cognitive_motivation`，仅在内核提交非 Rest 动作后应用已验证满足，不在失败或 Rest 时伪造满足。所有后台循环（Dreaming/Cognitive/ModelCognition/Radar/WorldWatch）均要求 Host 环境选择加入、逐 Agent 开关开启且 Agent 为 Available；暂停/撤销优先。本轮不包含工具调用循环或自动记忆提取（SW-0075）。

## 实现注记（SW-0075）

- 逐 Agent 新增默认关闭的 `toolCalling` 与 `memoryExtraction` 开关，复用 `GET/PUT /api/agents/{agentId}/autonomy`（迁移 16 保留旧状态并新增列）。`toolCalling` 依赖同 Agent 的 `modelCognition` 以及 provider/活动模型授权/正数硬性 `UserInteraction` 预算前提；`memoryExtraction` 同样要求模型前提但不要求 `modelCognition` 开关。
- 模型工具调用为所有者触发的有界运行（`POST /api/agents/{agentId}/tasks/{taskId}/tool-runs`，幂等 `commandId`），还需 Host `SEREINWHILE_TOOL_CALLING=1`、Agent `Available`、自有且运行中的任务。每步经既有 `ModelExecutionService` 硬预算/授权/账本边界，严格 JSON 提案解析，最多 2 步模型调用；只有 Host MCP 白名单内、具有匹配活动工具授权且任务所有权/范围/状态通过预检的 `ReadOnly` 工具可自动执行。`Mutating`/`External` 或任何需审批的提案只创建/复用显式审批卡并停止为 `AwaitingApproval`，绝不自动执行；批准后仍须通过既有有界工具执行端点与任务授权路径执行。已暂停/撤销、授权撤销/过期、策略/预算拒绝、任务不匹配、格式错误均失败关闭并记录审计，不记录私有推理、模型输出、工具参数/结果。
- 自动记忆提取为独立后台循环（Host `SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS` + 逐 Agent 开关 + `Available`），仅处理开启后完成的聊天轮次：每个未处理轮次经既有模型执行边界有界调用一次，严格 JSON 0–5 个候选项并过滤敏感凭据样式内容，保存为 `Pending` 候选（来源会话/消息/轮次/模型/周期元数据），绝不自动写入 `memory_fact` 或 `profile_fact`。所有者通过 owner 认证 API/UI 审核接受（经既有 `IMemoryStore` 写入路径并保留来源，冲突则不写入并保持待审核）、忽略或删除；关闭开关、暂停/撤销、授权/预算拒绝或格式错误时不生成候选，限制条件下不发起 provider 调用。

## 实现注记（SW-0071）

`MindContracts`/`MindRuntime` 在保留 SW-0022 内存契约的同时扩展日志元数据（kind/source/evidenceRefs），Host 通过迁移 17 的 `mind_snapshot` 与 `mind_journal_entry` 提供 owner/Agent 范围的持久化心智状态与日志 API（乐观版本、kind/source/evidence/visibility/time 过滤与有界游标分页）。日志仅记录所有者/AI 写入的有界文本与来源元数据，不保存隐藏推理；所有写入要求 owner 认证并审计。Prompt Studio/Skill Studio/Lab 仅提供受审版本管理与确定性检查，不改变认知内核或自动触发后台活动。
