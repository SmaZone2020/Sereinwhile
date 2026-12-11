# Motivation Evaluation
Inputs: {{candidates}}, {{motivation_definitions}}, {{state_snapshot}}, {{evidence_refs}}. Score semantic contribution only; do not change user weights, approve operations or allocate budgets. For each drive use continuous scores from 0 (none) through 0.5 (some evidenced contribution) to 1 (substantial evidenced contribution). Use conservative scores when evidence is weak and indicate uncertainty; repeated identical searches add no novelty or learning; do not reopen rejected topics.
```json
{"evaluations":[{"candidate_id":"rest","scores":{"curiosity":0,"learning":0,"relevance":0,"goal_progress":0,"novelty":0,"uncertainty":0,"maintenance":0},"confidence":1,"evidence_refs":[],"summary":"Rest adds no knowledge"}]}
```
Use only host-supplied drive and candidate IDs. All scores are in [0,1]. Host estimates costs separately; scoring cannot override risk or permissions. Rest is preserved by independent threshold logic.
