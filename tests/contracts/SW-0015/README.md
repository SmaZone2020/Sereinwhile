# SW-0015 proactive communication and Inbox

This slice adds an in-memory Inbox and delivery engine at
[Sereinwhile.Communication](../../../src/Sereinwhile.Communication/Sereinwhile.Communication.csproj)
and a console contract fixture here. It implements the documented value
formula, quiet hours, daily limit, minimum interval, topic mute, deduplication,
explicit channel authorization, delivery receipts and a read lifecycle. It
never focuses or opens a window.

## What is enforced

- **Opt-in push.** `ProactiveEnabled=false` keeps content in the Inbox and never
  calls a channel. A message below `MinimumValue` also stays in the Inbox.
- **Value score.** `V = .25*relevance + .20*novelty + .20*importance +
  .15*actionability + .10*timeliness + .10*confidence - .30*interruption -
  .25*redundancy`, clamped to `[0,1]`; all inputs must be finite and in `[0,1]`.
- **Time policy.** Quiet hours are evaluated in the policy's time zone, including
  windows that wrap midnight. Delivery defers to the local quiet end, the next
  local midnight when the daily limit is reached, or the last delivery plus the
  minimum interval. Multiple constraints defer to the latest bound.
- **Suppression.** Muted topics, expired messages, duplicate ids and duplicate
  dedupe keys are suppressed. Inbox listing is owner/Agent scoped.
- **Delivery and receipts.** A channel must be named in `AllowedChannels`.
  Channel failures are retried at most once (`MaxAttempts=2`), then a `Failed`
  receipt is recorded. A successful delivery records a receipt with message id,
  channel, policy version, status, time and attempts; repeated delivery returns
  `AlreadyDelivered` without calling the channel again.
- **No focus theft.** The API has no focus/open/activate operation. Delivery only
  changes the Inbox item status and emits a receipt; reading is an explicit user
  action and is only allowed from `Delivered`.
- **No model, tool, network or UI.** The fixture uses an injected recording
  channel; no external channel or provider is implemented.

## Reproduce from the repository root

```powershell
dotnet build src/Sereinwhile.Communication/Sereinwhile.Communication.csproj -c Release
dotnet format src/Sereinwhile.Communication/Sereinwhile.Communication.csproj --verify-no-changes --no-restore
dotnet build tests/contracts/SW-0015/CommunicationChecks.csproj -c Release
dotnet run --project tests/contracts/SW-0015/CommunicationChecks.csproj -c Release --no-build
dotnet format tests/contracts/SW-0015/CommunicationChecks.csproj --verify-no-changes --no-restore
git diff --check
```

The fixture prints five `PASS` groups followed by
`SW-0015 communication checks passed (5 groups).`

## Known limits

- State is in-memory and single-process; there is no PostgreSQL Inbox, durable
  receipt table, restart recovery or multi-process delivery serialization.
- External channel adapters, their authorization UX, retry backoff and operator
  observability are not included.
- `Digest` is defined in the decision enum but no digest batching policy is
  implemented. This is a shortcut for a later scheduler slice.
- No model evaluation/draft generation, background scheduler, Host/API or UI is
  claimed.
