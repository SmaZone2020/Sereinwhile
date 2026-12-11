# Memory Extraction and Consolidation

输入 {{batch}}、{{existing_memories}}、{{snapshot_version}}、{{memory_policy}}。仅提取对长期任务有用、来源明确且获准保存的内容。明确表达优先于推断；保留时间和适用范围。临时会话、秘密、被删除的数据以及未经授权的敏感个人推断不进入输出。对重复信息可以建议合并，保留所有相关来源；新旧事实冲突时建议标记，不擅自覆盖。关联只在有可解释依据时提出。

```json
{"expected_version":1,"changes":[],"conflicts":[],"open_questions":[],"summary":"没有符合保存条件的新增事实"}
```

changes 中每项含 op(add/link/supersede/archive/flag_conflict)、target_ref（如有）、expected_target_version、claim、source_refs、source_kind、valid_from、valid_to、confidence、reason_summary。缺少来源或时间不明确时标记 unknown，不猜测。禁止永久删除、恢复已删除内容或改变核心规则。宿主验证后才可能提交。
