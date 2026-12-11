# 06 · 记忆、世界模型与 Dreaming

记忆负责经历和已知信息，知识库存储带来源的事实/研究结论，世界模型是当前状态投影。三者关联但不能互相替代。

| 类别 | 内容 |
|---|---|
| Working | 当前周期和任务临时状态 |
| Episodic | 用户允许的历史事件与经历 |
| Semantic | 事实、概念及带证据的知识 |
| Procedural | 经验证的工作方法和已批准技能 |
| Prospective | 已授权未来事务 |
| User / Project | 明确偏好、项目目标与决策 |
| Reflection | 已验证经验总结 |

## 事实记录

每条记录包含 id、type、scope、subject、predicate、object/summary、sourceRefs、sourceKind、confidence、status、validFrom/validTo（现实有效期）、observedAt、recordedAt（系统记录时间）、version、supersedes、retentionClass。区分 user_explicit / observed / inferred / external_claim。推断不得覆盖用户明确事实；不确定结论标记待验证或有争议。置信度用于排序，不替代证据。

## 写入与遗忘

原始事件 → 候选提取 → 来源校验 → 权限/敏感信息筛选 → 查重/冲突检查 → 提案或提交 → 索引更新 → 投影更新。对健康、身份等敏感信息不默认推断或自动保存；秘密凭证只在安全凭证库内处理。用户可编辑、关闭自动记忆、归档、删除及导出。

删除必须覆盖源数据、衍生摘要、向量、图关系、缓存与可恢复快照；事件历史只保留不含被删内容的必要操作元数据。备份按明确保留策略到期清理；恢复时先应用删除清单，不能还原被撤销数据。外部已发送内容无法保证删除，需清楚告知。

## 世界模型

首版以 JSONB 状态 + 实体/关系表构建：UserPreferences、Interests、Projects、Goals、KnowledgeRefs、Events、Opportunities、Uncertainties。关系记录有效期及证据。可查询某一时间的状态，但过时结论不得当作当前事实。无需首版引入图数据库。

## Dreaming

Light Dream：提取、去重、分类、摘要，处理有限批次。Deep Dream：跨记录关联、时间冲突、研究缺口与经验复盘。触发源：用户设定计划、待处理批次阈值、意识层提议；暂停与预算优先。

处理水位避免重复扫描；固定输入版本；输出 MemoryPatchProposal，每项操作为 add/link/supersede/archive/flag_conflict 并包含证据 ID、目标版本、简短理由。Dreaming 无权直接永久删除、外部写入或修改核心配置；审核通过后由 Memory 服务提交。并发冲突重新校验。Dream Archive 展示真实差异及可用的回滚范围，回滚不恢复已删除数据。

## 检索评价

采用 LongMemEval 类测试：跨会话提取、时间推理、知识更新、拒绝无依据回答；追加用户纠错、删除、临时会话隔离与冲突测试。首版不承诺知识图谱自动正确。

参考 [R02, R03, R08–R11](../research/README.md)；Sleep-time Compute 支持空闲预计算思路，但不是本梦境维护流程的直接有效性证明。
