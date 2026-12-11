# 07 · 自主探索、提案与主动沟通

## 探索对象

ResearchTopic：topicId、user/agent provenance、question、scope、allowedSourceClasses、budget、priority、status、successCriteria、stopConditions、lastExploredAt、knowledgeRefs、nextReviewAt。允许继续已有问题、探索明确兴趣或提出新主题；自由探索必须单独启用并设预算。

探索流程：选择问题 → 检查既有知识及近期发现 → 获准的公共/已授权只读信息检索 → 核对来源与时间 → 形成带证据的结论 → 更新 Discovery 和知识提案 → 判断下一轮或结束。重复文章不等于新增知识。遇到不可访问内容、可靠性不足或无增量时明确记录，不绕过访问限制。

停止条件至少包含：预算耗尽、范围不再获准、问题已经满足、连续无新证据、用户拒绝、到期或数据不可用。研究成果包含摘要、关键结论、来源链接/日期、置信度和未知问题，不伪造阅读或验证状态。

## Initiative 与 Inbox

Proposal 包含 type、title、expectedValue、evidenceRefs、estimatedCost、scope、requiredPermissions、expiry、status。接受、修改、拒绝、搁置后记录结果；接受目标不等于批准所有后续外部操作。认知收件箱统一显示 Discovery、Insight、Opportunity、Proposal、Approval、Conflict、Progress、Question。

## 主动沟通策略

先由模型评估有无沟通意图，再生成简短草稿；运行时统一检查用户选择、内容可信度、频率、时间、去重、权限与预算。主动推送默认关闭，用户明确开启后可采用 L3 模式。

消息价值评分提案（各维度 0–1）：

```
V = .25*relevance + .20*novelty + .20*importance
  + .15*actionability + .10*timeliness + .10*confidence
  - .30*interruption - .25*redundancy
```

阈值 .55 为实验初值；低可信高时效信息可进入 Inbox 并注明未证实，不强行通知。选择 Send / Defer / Digest / Inbox / Suppress；送达前再次检查权限与用户免打扰。用户可配置每日上限、最小间隔、时区、渠道、主题、最低阈值与例外；示例初始上限 3 条/日、最短间隔 60 分钟，必须可修改。非用户授权的例外不得突破免打扰。

消息内容清楚表明发现了什么、为什么相关、有什么证据以及必要的不确定性。不能制造情绪依赖、虚构内心状态、用紧迫感骗取点击或以互动次数作为价值指标。用户未回复不代表同意或希望更多推送。

交付记录 DeliveryReceipt 包含 messageId、channel、policyVersion、状态和时间；失败可有限重试，不重复通知；外部渠道必须显式授权。主会话与项目路由由用户策略决定；主动建新会话默认关闭。

研究依据 [R12–R15](../research/README.md)。
