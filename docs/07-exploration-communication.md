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

## SW-0072 实现注记

- 沟通策略默认关闭（缺席行 = 版本 0、UTC、无免打扰、每日 3、间隔 60 分钟、阈值 0.55、仅 `local-inbox`），所有者认证 `GET/PUT .../communication/policy` 校验时区、成对 `HH:mm` 免打扰、每日上限 0-100、最小间隔 0-10080 分钟、阈值 0-1、仅受支持渠道与有界静音主题，使用乐观版本与必需审计（不可用 503 失败关闭）。
- `POST .../communication/evaluate` 复用确定性 `InboxService` 评估与持久化送达回执历史，执行免打扰（跨午夜与时区并延后到结束）、每日上限（按策略时区本地日）、最小间隔、值阈值（低值 Inbox）、静音/过期/重复抑制、默认关闭（Inbox 决策不投递）、Agent 暂停/撤销抑制及未授权渠道抑制。显式 `local-inbox` 渠道仅在数据库中写入持久化本地通知与 `Delivered` 回执（单事务、消息/去重键唯一抑制重复），不弹系统通知、不抢焦点、不访问网络。通知列表/已读、评估/回执列表均所有者认证并有界；变更写必需审计。未新增后台主动生成循环；未来调度器必须继续 Host opt-in、策略/自主门控与预算安全。
- Radar 主题可配置受限 `allowedSourceIds` 与 `searchTerms`（≤16 项，匹配标题/摘要；未设置时沿用问题分词），Host 仅提供已配置的已审核 feed 目录；`PUT` 更新与 opt-in 使用乐观版本并审计。引擎仍强制显式来源 id/类别与 Host 后缀白名单，且会话加入、自主 `radar` 开关、Agent Available、Host loop env 与来源/发现/截止预算保持门控；浏览器不会抓取来源。测试回环 HTTP 需显式 `SEREINWHILE_RADAR_ALLOW_LOOPBACK=1`，默认仍要求 HTTPS。
