# User attention and pending decisions

Last updated: 2026-12-13 01:15 Beijing (UTC+8)
Operator: autonomous OpenCode session

This file is the human handoff for the unattended shift. It lists what has been
decided automatically under the instruction "all approvals follow your
recommendation", what still needs your attention, and what must not be treated
as released or production-ready.

## Current integration state

- Integration branch: `feature/SW-0034-integration`
- Base: `feature/SW-0032-docker-composition` at `9ec4f47`
- Included:
  - SW-0032 Docker composition and Host changes: `0954b77`
  - SW-0004 font/avatar licensing decision: `3dfa0e3`
  - SW-0005 MAUI native-window probe: `d20d500`
  - SW-0030 service status screen: `cff0183` on its own archived branch
- Not merged:
  - SW-0029 one-button Docker preview
  - SW-0030 service status screen
  - `main` (local `main` is still `cc838e9`; nothing is pushed)
- Canonical local run path is the SW-0032 Compose stack at
  `http://127.0.0.1:5217/`, not the old `8080` preview.

## Decisions taken automatically

1. **Agent setup surface: host-side admin CLI (option A).** No unauthenticated
   HTTP admin endpoints. This keeps the current loopback single-owner boundary.
2. **SW-0029 and SW-0030 are archived, not merged.** They describe an older
   preview/status path and conflict with the real Host. The old paths remain on
   their branches for history.
3. **No push, no merge into `main`, no tags, no release.** Only local atomic
   commits are being made.
4. **No live provider or paid call.** All model-path evidence remains synthetic
   and local.
5. **Docker runtime smoke is currently Not Run** because Docker Desktop is not
   running. The non-Docker bind and Compose checks do pass.

## Things you need to do or decide

1. **Start Docker Desktop** if you want the full SW-0032 runtime smoke and the
   real Web chat at `127.0.0.1:5217`. The agent cannot reliably start the Docker
   Desktop daemon for you.
2. **Later, explicitly authorize or reject** pushing branches or merging into
   `main`. This has not been done.
3. **Review the backend P0 risks** listed below before treating the chat MVP as
   complete.
4. **Real provider**: if you want a live model call, provide the host-side
   endpoint, model, secret-key name and integer price through a safe host
   configuration channel. Do not paste credentials into the browser, a prompt,
   a database row or a chat message.
5. **Font/avatar release gates**: Source Han Serif is conditionally usable under
   OFL 1.1; vivo Sans package-level redistribution terms and the Lvy Ma avatar
   rights remain unresolved. Do not publish those assets yet.
6. **Native coverage**: Android WebView, iOS WKWebView, real OS IME/keyboard,
   rotation, device safe areas, screen reader, high-contrast and 200% zoom are
   Not Run. SW-0006 is a Web shell, not native validation.
7. **Network exposure**: the Host has no authentication, TLS, CSRF/Origin
   protection, rate limiting or multi-user authorization. Keep it loopback-only.
8. **Docker daemon test gap**: the SW-0032 runtime runner has recorded evidence
   from 2026-12-13, but the latest recheck could not reproduce it because the
   daemon was unavailable. The result remains Not Run in this session.

## Backend risks found by review

These are the highest-priority correctness issues, not UI polish:

1. **Settlement and chat completion are not atomic.** Budget can be settled and
   then the assistant message can fail to persist, charging the user without a
   saved reply.
2. **Stale-turn `ReservationRetained` is inferred, not verified.** Host startup
   marks all pending turns interrupted and reports retained budget based on a
   non-null reservation id, without checking the durable ledger state.
3. **No per-conversation turn serialization.** Two different idempotency keys
   can start concurrent provider calls on one conversation and double-spend.
4. **Chat idempotency is not payload-bound.** Reusing a key with different text
   can silently replay the old answer instead of returning a conflict.
5. **No host-side Agent setup/control CLI yet.** This is the selected next
   backend slice; the demo bootstrap is still the only setup path.
6. **Outbox, scheduler, cognitive workers, memory, exploration and tools remain
   design-only.** No autonomous cognitive loop is implemented.

## Telegram bridge

- Bot: `@opencode_smazone_bot`
- `/start` has been received; `/status` and `/help` are available.
- The bridge daemon polls Telegram, handles inline buttons and text replies,
  and writes state outside the repository.
- The bridge support directory on this machine:
  `C:\Users\SmaZo\AppData\Local\Temp\opencode\sereinwhile-autopilot`
- If the daemon stops, a 5-minute watchdog automation restarts it.
- If no answer arrives for a question, the agent uses the stated conservative
  default after the timeout and continues.

## Safety notes

- No bot token is stored in the repository.
- No private data, credential, or secret is written into product tables, logs,
  exports or Telegram messages.
- The SW-0032 demo database password and provider key are declared local,
  non-secret demo values. Do not reuse them for a real deployment.
