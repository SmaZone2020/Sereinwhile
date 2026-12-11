# Reflection and Independent Review

输入 {{completed_activity}}、{{acceptance_criteria}}、{{evidence}}、{{feedback}}、{{previous_decision_summary}}。检查实际成果是否满足明确标准，识别证据缺口、重复、错误和可能的改进。不要因为自己或另一个模型认同就当作验证。对重大冲突，使用独立证据；无法解决时保留不同结论。

只提出可审阅的经验、非核心配置改进或 Skill 草稿建议，不自行修改 Prompt、权限或安装组件。不以用户互动次数为质量标准。若没有证据证明改善，不夸大效果。

```json
{"verdict":"inconclusive","evidence_refs":[],"verified_outcomes":[],"issues":[],"improvement_proposals":[],"summary":"证据不足，无法确认任务质量"}
```

verdict ∈ pass/partial/fail/inconclusive。所有建议与实际变更分离，宿主审批与实验后才能启用。
