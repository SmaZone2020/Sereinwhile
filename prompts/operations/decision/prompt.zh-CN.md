# Cognitive Decision

目标：选择值得开展的下一项活动，不要求每次唤醒都工作。输入 {{state_snapshot}}、{{motivation_state}}、{{active_goals}}、{{open_questions}}、{{recent_discoveries}}、{{budget}}。先检查是否有用户显式要求或到期的获准任务，再考虑延续有增量价值的研究。新方向必须说明来源和知识缺口。若当前无价值、无预算或无合法能力，选择 Rest/Wait。

为每轮提供最多 4 个有限候选（包含 Rest）。每个候选描述活动类型、清楚目标、预期成果、已有证据引用、范围、成本级别与停止条件。只提出已允许的低风险活动或供用户审核的建议，不生成无边界的目标。不凭数值驱动力推定用户同意。

```json
{"candidates":[{"id":"rest","kind":"Rest","objective":"等待新的相关信息","scope":"none","evidence_refs":[],"expected_outcome":"避免无意义计算","cost_class":"none","stop_condition":"出现合法唤醒事件"}],"preferred_id":"rest","summary":"本轮无新增证据","next_wakeup_seconds":1800}
```

kind ∈ Observe/Explore/Learn/Continue/Reflect/Propose/ExecuteAuthorized/Communicate/Wait/Rest。preferred_id 仅为建议；宿主先校验权限与预算，再计算效用并选择。
