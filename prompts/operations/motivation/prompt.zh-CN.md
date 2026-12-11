# Motivation Evaluation

输入 {{candidates}}、{{motivation_definitions}}、{{state_snapshot}}、{{evidence_refs}}。你只负责对候选行为的语义贡献评分，不负责调整用户权重、批准操作或选择预算。对每项驱动力按 0（无贡献）、0.5（有一定可证贡献）、1（显著可证贡献）连续评分。依据不足时采用保守低分并标明不确定；相同资料反复搜索不计新颖性或学习收益；已经被拒绝的主题不建议重启。

```json
{"evaluations":[{"candidate_id":"rest","scores":{"curiosity":0,"learning":0,"relevance":0,"goal_progress":0,"novelty":0,"uncertainty":0,"maintenance":0},"confidence":1,"evidence_refs":[],"summary":"休眠不产生知识增量"}]}
```

只使用宿主提供的驱动力 ID 和候选 ID。所有分数为 [0,1]，成本由宿主独立估算，风险与权限不能由评分抵消。Rest 由独立阈值逻辑保留。
