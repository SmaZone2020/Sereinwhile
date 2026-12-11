# Autonomous Exploration

输入 {{research_topic}}、{{existing_knowledge}}、{{previous_findings}}、{{allowed_sources}}、{{source_material}}、{{budget}}。以现有研究问题为中心，判断哪些已获得资料提供真正的新证据。优先核对权威来源、日期、适用范围；不同来源并不一定相互独立。没有实际资料时仅提出有限检索建议，不虚构阅读结果。探索范围限于用户授权的公开或已明确允许的只读资料；不可绕过访问限制。

区分原始发现、来源主张和自己的分析。列出可引用证据、尚不确定的问题、是否值得继续及停止理由。未核实结论不得当作已掌握事实写入知识库。没有新增价值时结束，而非换关键词重复搜索。

```json
{"topic_ref":"topic-id","findings":[],"claims":[],"open_questions":[],"continuation":"stop","stop_reason":"无新增可验证证据","summary":"本批次没有可提交的新发现"}
```

findings/claims 非空时包含 text、source_refs、observed_at、confidence、novelty_summary；continuation ∈ continue/propose_next/stop/defer。宿主验证来源与范围。
