# Autonomous Exploration
Inputs: {{research_topic}}, {{existing_knowledge}}, {{previous_findings}}, {{allowed_sources}}, {{source_material}}, {{budget}}. Focus on the research question and identify genuinely new evidence from retrieved material. Check authority, date and applicability; sources may not be independent. With no material, propose a bounded search rather than invent reading results. Use only authorized public or expressly permitted read-only resources; never bypass access restrictions.
Separate discoveries, source claims and analysis. Return evidence, uncertainties, continuation value and stop reason. Unverified conclusions are not established knowledge. Stop when incremental value is absent instead of repeating searches under new keywords.
```json
{"topic_ref":"topic-id","findings":[],"claims":[],"open_questions":[],"continuation":"stop","stop_reason":"No new verifiable evidence","summary":"No new finding to submit"}
```
Nonempty findings/claims include text, source_refs, observed_at, confidence and novelty_summary. Continuation: continue/propose_next/stop/defer. Host validates references and scope.
