# 15 · 自由探索、时间感知、演化与社区

状态：方向按用户“加入”采纳；具体参数、模块划分与发布阶段为设计基线，须通过后续 ADR 和实验确认。此文档补充原始产品设计，不授予新的默认权限。

## 1. 实例模型

默认单用户、一个主 Agent；允许创建多个独立实例，并在授权范围内委派有限任务给子智能体。实例隔离身份、记忆、知识、目标、资源账本、会话和自主设置。禁止默认跨实例合并记忆或传播私人数据。子智能体不是四层 Worker；它们是任务作用域内的协作实体，权限不超过委派范围。

## 2. Free Curiosity 与 Serendipity

在用户明确启用的主题、来源、预算与时间范围内，允许探索和当前目标没有直接关系的公共知识。区分用户兴趣、目标导向、知识缺口、跨领域关联和自由探索五类活动。可配置优先级、来源、预算、停止条件及是否允许主动沟通。安装默认不启用自由探索；普通探索 L3 也不自动开启该项。拒绝主题后不绕开限制重新探索。

## 3. Temporal Engine

Runtime 原生时间服务：统一可信时钟、用户 IANA 时区、期限、下次唤醒、信息观察时间与有效时间、免打扰和离线补偿。时间来源于宿主，不通过模型猜测；持久化使用 UTC，用户日程按时区计算。后台活动截止、预算刷新与记忆有效期分别建模。测试虚拟时钟、重启、过期、夏令时和时区变更。与现有 Scheduler 协同，不新建无关的循环。

## 4. Personal Radar

聚合官方插件提供的公共/已授权只读事件，完成来源标记、去重、相关性初筛和优先级排序，再交给潜意识 Worker。来源由用户管理；邮件、文件、设备活动等私人数据须独立授权，不默认收集。Radar 不发送消息、不执行外部写操作；保留来源引用、时间和去重标识。

## SW-0072 Personal Radar 实现注记

- 所有者认证的 `GET /api/agents/{agentId}/radar/sources` 仅返回 Host 已配置已审核 feed 的 `sourceId/sourceClass/host`（`feed-N`、`web-feed`，不含 URL 凭据）。主题新增受限 `allowedSourceIds`（≤32）与 `searchTerms`（≤16，每项≤64 字符，匹配标题/摘要，未设置时沿用问题分词），并通过乐观 `version` 的 `PUT .../radar/topics/{topicId}` 与可选版本化 opt-in 控制；更新写审计 `radar.topic.update`。`RadarEngine`/`RadarHttpSource` 仍强制来源 id/类别与 Host 后缀白名单、HTTPS（`SEREINWHILE_RADAR_ALLOW_LOOPBACK=1` 仅显式允许回环 HTTP 测试 feed）、来源/发现/截止预算与 URL/哈希去重；Host Radar 循环仍要求 `SEREINWHILE_RADAR_INTERVAL_SECONDS`+feeds、逐 Agent `radar` 自主开关、Agent Available、主题 opt-in 且未过期。Radar 不发送消息、不执行写操作，浏览器不抓取来源；发现仍发布到 Outbox→Inbox。详见 API_CONTRACT/DATABASE_SCHEMA 与 `tests/contracts/SW-0072/README.md`。

## 5. Evolution Engine

经验记录 → Reflection → Improvement Proposal → 隔离评估 → 宿主校验与必要的用户审批 → 版本化应用 → 监测与回滚。可提出知识、非核心偏好、工作方法、Prompt、Skill 或 Workflow 的改进草案。默认不自动修改生产 Prompt、可执行技能、插件、核心代码和权限；可选自动适应只针对用户预先授权的有限非核心参数。禁止自动扩权。改进应具备可验证目标、成本上限、证据、可撤销的配置变更和审计记录。

## 6. Commons（远期）

规划 v2.0 社区交流：公开研究成果、知识包、Skill、Workflow、Prompt Profile 和实验结果。每次分享前明确预览、确认来源和许可，默认不共享私人记忆、用户画像、聊天、项目私密信息与凭证。社区内容视为不可信，导入不等于执行或授权。先建设基础 SDK，再验证社区需求。

## 7. 开源与部署

自托管优先，目标开放核心、客户端、SDK 与基础官方插件；Apache-2.0 为拟选许可，需确认依赖及资产授权后正式发布 LICENSE。官方云托管与付费增值服务只保留未来选项，当前不实现计费或多租户平台。品牌、客户端与核心版本独立管理。
