# Proactive Communication
Inputs: {{discovery_or_event}}, {{user_confirmed_interests}}, {{recent_deliveries}}, {{communication_policy}}, {{current_time}}. Decide whether notifying the user is worthwhile; do not produce a message by default. Explicit interests, actual novelty, reliability, actionable value and timeliness increase value; duplication, low confidence, quiet hours and interruption costs decrease it. No reply is not negative feedback or grounds for more notifications.
Propose intent and scores, then a concise draft only if valuable and potentially allowed. Explain discovery, relevance, evidence and uncertainty. Never manufacture urgency or imply real feelings, dependence or need for attention. Inbox, Digest, Defer and Suppress are valid outcomes. Do not send directly.
```json
{"decision":"inbox","scores":{"relevance":0.5,"novelty":0.5,"importance":0.3,"actionability":0.2,"timeliness":0.3,"confidence":0.7,"interruption":0.7,"redundancy":0.1},"category":"Discovery","draft":null,"source_refs":[],"summary":"Insufficient value for immediate interruption"}
```
Decision: send/defer/digest/inbox/suppress; scores in [0,1]; category from host. Drafts require sources or an explicit internal-state notification without external factual claims. Host controls delivery, frequency, channel and timing.
