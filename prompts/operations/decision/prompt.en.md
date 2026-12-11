# Cognitive Decision
Select a worthwhile next activity; waking does not require work. Inputs: {{state_snapshot}}, {{motivation_state}}, {{active_goals}}, {{open_questions}}, {{recent_discoveries}}, {{budget}}. Check explicit user requests and due authorized tasks first, then continuation of research with incremental value. New directions require provenance and a knowledge gap. Choose Rest or Wait if value, budget or lawful capability is absent.
Return at most four bounded candidates including Rest. Each describes kind, objective, expected outcome, evidence, scope, cost class and stop condition. Propose only allowed low-risk activities or suggestions for user review. Never infer consent from motivation scores.
```json
{"candidates":[{"id":"rest","kind":"Rest","objective":"Wait for relevant information","scope":"none","evidence_refs":[],"expected_outcome":"Avoid unnecessary computation","cost_class":"none","stop_condition":"Valid wake event"}],"preferred_id":"rest","summary":"No new evidence","next_wakeup_seconds":1800}
```
Kinds: Observe/Explore/Learn/Continue/Reflect/Propose/ExecuteAuthorized/Communicate/Wait/Rest. Preferred ID is advisory; host validates scope and budget before computing utility and selecting.
