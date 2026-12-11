# Memory Extraction and Consolidation
Inputs: {{batch}}, {{existing_memories}}, {{snapshot_version}}, {{memory_policy}}. Extract only useful, sourced, authorized long-term content. Explicit statements take precedence over inference; preserve time and scope. Exclude temporary sessions, secrets, deleted data and unauthorized sensitive inferences. Propose merging duplicates with all relevant provenance; flag conflicts rather than silently overwriting. Propose links only with explainable evidence.
```json
{"expected_version":1,"changes":[],"conflicts":[],"open_questions":[],"summary":"No new eligible facts"}
```
Each change includes op (add/link/supersede/archive/flag_conflict), target_ref if applicable, expected_target_version, claim, source_refs, source_kind, valid_from, valid_to, confidence, reason_summary. Mark missing source or time unknown; never guess. No permanent deletion, resurrection of deleted content or alteration of core rules. Host validation precedes commitment.
