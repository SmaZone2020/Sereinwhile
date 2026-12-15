# SW-0064 Tasks, tools and Inbox owner UI

This slice adds the owner-authenticated Tasks/approvals, Tools/tool grants/
reviewed skills and durable Inbox views on top of the SW-0060/0061/0062/0063
beUI + superellipse Digital Humanism foundation. It reuses the existing owner-
scoped Host task, tool-grant, MCP/skill, execution and Inbox routes, with one
minimal bounded task list/detail addition. No unauthorized admin route, direct
tool execution, hidden side effect or fake catalog item was added.

## Scope

- **Minimal Host task list/detail addition:** `ITaskStore`/`PostgresTaskStore`/
  `InMemoryTaskStore` gain a bounded owner/Agent-scoped `ListAsync` (limit 50,
  newest `updated_at` first) over the existing durable task tables. New
  `DurableTaskService.ListAsync`/`GetRecordAsync` reuse the existing store
  transactions and ownership guards. `GET /api/agents/{agentId}/tasks` returns
  `TaskListDto { tasks: TaskDetailDto[] }`; `GET /api/agents/{agentId}/tasks/
  {taskId}` keeps `body.task.taskId` and existing snapshot fields while adding
  `title`, ordered `steps`, `deadline`, `maxCheckpoints`, `approvals` (exact
  score/state/decided fields), `version` and server-computed `expired`.
  Create/start/checkpoint/cancel/approval/decision responses keep their existing
  shapes. All routes stay owner-authenticated (or explicit dev-no-auth), resolve
  owner from Host configuration and Agent from the route, and never accept
  owner/Agent fields in a request body. No schema migration was needed; the
  existing `task_owner_idx` serves the list query. Existing Inbox and tool-grant
  list stores/endpoints also cap responses at up to 200 rows for bounded UI
  consumption.
- **Tasks & approvals (`app/TasksView.tsx`):** Agent-scoped task list/detail with
  refresh, empty/loading/error/offline states and mobile list/detail back
  navigation. Create plan form validates title, 1–16 steps (unique step ids,
  descriptions), future deadline and max checkpoints (step count..64) matching
  the backend. Detail shows state, steps/current step, checkpoint history,
  deadline, version, next step and server expired state; Start, Cancel
  (explicit confirmation with consequences, focus in confirmation) and sequential
  checkpoint recording validate input and send only documented fields. Approval
  request form validates configured tool, relative resource path, class, reason
  and 1–3600 second lifetime; approval cards show the exact tool/resource/class/
  reason/timestamps/expiry/state/decided actor and require explicit confirmation
  with consequence copy for Approve, Reject and Revoke (including exact-scope
  restatement). Stale-state/version conflicts render a typed conflict state with
  refresh; expired tasks disable state changes and execution. No tool execution
  happens automatically.
- **Tools, grants and skills (`app/ToolsView.tsx`):** Read-only configured MCP
  tool catalog (`GET /api/tools`: effective tool name/server/raw name), reviewed
  skills catalog metadata and read-only skill body viewer (`GET /api/skills/
  {name}`), and durable tool grants list/issue/revoke (`GET/POST .../tool-grants`,
  `POST .../revoke`). Grant form selects only a configured catalog tool and
  ReadOnly/Mutating/External class, validates a relative resource prefix and
  bounded future expiry (<=365 days), and sends only `toolName`, `resourcePrefix`,
  `class`, `expiresAt`; revoke requires confirmation and consequence copy. Empty
  Host catalog shows explicit empty/disabled states. The task detail execution
  section requires a running, non-expired task, configured tool, active matching
  grant and (for External class) an approved exact-scope non-expired card before
  enabling `Execute tool…`. It then requires a second explicit confirmation,
  shows a preflight summary (task/grant/approval), displays returned content and
  `isError` (tool-reported error) without console logging secrets/results, and
  surfaces typed audit/rate-limit/scope errors. Tool execution stays on the
  existing audited `POST .../tasks/{taskId}/tools/execute` route.
- **Durable Inbox (`app/InboxView.tsx`):** Agent-scoped durable Inbox list from
  `GET /api/agents/{agentId}/inbox` with kind/title/body/evidence/topic/status/
  reason/created/expires/updated/receipt (channel, policy version, status,
  attempt count, time, reason), empty/loading/error/offline states, refresh and
  explicit Mark read (`POST .../inbox/{messageId}/read`) for Delivered items.
  Reading does not focus or open a window or steal focus; items become Read and
  the action disappears after success.
- **Navigation/responsive:** Desktop sidebar now includes Tasks, Tools and Inbox
  after Cognition (keeping Chat, Control center, Memory, Profile, Cognition and
  sign out reachable). Independent mobile bottom nav keeps its six primary touch
  targets (Chat/Control/Memory/Profile/Cognition/Account, >=44px, safe-area
  padding) and adds an official Base Button + Dropdown Menu overflow menu
  (`More sections`) for Tasks/Tools/Inbox in every owner mobile header. Desktop
  and mobile both use the shared `OwnerScopedShell` Agent selector/gate. en +
  zh-CN copy, approved superellipse tokens, focus rings, reduced-motion checks,
  no overflow at 320/390 and keyboard navigation are covered.

## Component provenance (rechecked 2026-12-15)

Official [beUI index](https://beui.dev/llms.txt) and already-reviewed docs for
Base Button, Card, Input and Dropdown Menu were checked. No new component, pin,
vendor file or exception was added; the 51 pinned files are unchanged. The beUI
index has no generic Textarea or Dialog component, so tool JSON arguments use
the official single-line Input and confirmations are inline groups rather than
custom visible controls/dialogs.

| Component | Slug | Used for | Source | License |
| --- | --- | --- | --- | --- |
| Base Button | `button-base` | navigation, actions, confirmations, retry/refresh, mobile overflow trigger | `https://beui.dev/components/motion/button/base.md` | MIT |
| Card | `card` | task/tools/Inbox panels | `https://beui.dev/components/motion/card.md` | MIT |
| Input | `input` | plan/checkpoint/approval/grant/execution/arguments fields | `https://beui.dev/components/motion/input.md` | MIT |
| Dropdown Menu | `dropdown-menu` | Agent selector, mobile section overflow, tool/class selectors | `https://beui.dev/components/motion/dropdown-menu.md` | MIT |

## Verification commands and outcomes (2026-12-15, working tree)

From the repository root with PostgreSQL 18 tools (`PG_BIN` set):

```powershell
$env:PG_BIN = 'C:\Program Files\PostgreSQL\18\bin'
node tests/contracts/SW-0064/runner.mjs
node scripts/quality.mjs
node tests/contracts/SW-0058/runner.mjs
node tests/contracts/SW-0057/runner.mjs
node tests/contracts/SW-0062/runner.mjs
node tests/contracts/SW-0063/runner.mjs
node tests/contracts/SW-0061/runner.mjs
node tests/contracts/SW-0017/browser.mjs
```

- `node tests/contracts/SW-0064/runner.mjs` — passed both phases (`main` and
  `empty`); disposable cluster stopped and removed; 37 screenshots under
  `screenshots/`; no live/paid call, real secret, Docker volume or `.env`/TLS
  file touched. No `DEBUG-*` captures are kept.
- `node scripts/quality.mjs` — `[quality] all checks passed` (backend
  builds/formats including Tasks/Host/Admin, Web + MobileWeb strict builds,
  51 pinned vendor files verified, SW-0060 foundation: 20 contrast checks,
  27 locale sections/parity and built superellipse/focus/reduced-motion rules).
- `node tests/contracts/SW-0058/runner.mjs` — passed offline contract checks and
  real-Host phases including updated task list/detail assertions (plan,
  approvals, version, expired, Agent scope isolation, pending/decided approval
  reflection).
- `node tests/contracts/SW-0057/runner.mjs` — passed all unit and disposable-
  PostgreSQL phases (management/audit/tool execution/rate limits/health).
- `node tests/contracts/SW-0062/runner.mjs` — passed pending/ready/skip/existing/
  dev-no-auth phases; 20 owner-shell screenshots were intentionally refreshed for
  the new desktop/mobile navigation items (login-focus baseline restored).
- `node tests/contracts/SW-0063/runner.mjs` — passed main + loops phases; its
  owner-shell screenshots were intentionally refreshed for the new navigation
  items (no assertion changes; mobile nav count remains 6).
- `node tests/contracts/SW-0061/runner.mjs` — passed matrix + provider + restart
  resume on rerun (first run hit the documented pre-existing flaky effort-keyboard
  menu timeout; screenshots restored unchanged).
- `node tests/contracts/SW-0017/browser.mjs` — passed 40 matrix cases +
  interaction/boundary/restart-resume on rerun (two earlier runs hit
  nondeterministic chat-load/resume timing timeouts unrelated to this slice;
  screenshots restored unchanged).

## Browser coverage and screenshots

`verify.py` runs in `runner.mjs` with fresh Host processes and disposable
PostgreSQL databases for two phases, blocking non-local requests and printing no
setup code/credential/secret. The `main` Host is configured with a local mock MCP
stdio server (`mock-mcp-server.mjs`, tools `mock:echo`/`mock:fail`) and a
reviewed-skill fixture (`reviewed-check`) whose hash is computed at fixture
creation; the `empty` Host has neither.

- **main:** local setup + Agent creation, keyboard navigation/focus ring to
  Tasks, empty tasks, read-only MCP/skill catalog + skill body viewer, grant
  validation/issue (ReadOnly mock:echo/mock:fail and External mock:echo),
  temporary grant revoke confirmation/cancel/confirm, task plan form validation/
  create, start/checkpoint validation/advance, approval request validation and
  exact-scope pending cards, Approve/Reject/Revoke confirmations and decided
  state, ReadOnly execution, External approval-gated execution (auto-matched
  exact approved card id), tool-reported `isError: true` display, preflight
  blocking missing grant/approval, cancel confirmation/state, completed task via
  second checkpoint, stale-state/version conflict with out-of-band start and
  refresh recovery, expired task state, durable outbox→Inbox projection/list/
  fields/receipt, Mark read lifecycle + persistence + no focus theft, request
  body/field/secret/console-log boundary checks.
- **main secondary contexts:** desktop dark Tasks/Tools/Inbox; desktop zh-CN
  Tasks/Tools/Inbox; mobile 390 light overflow-menu navigation to Tasks (list/
  detail/back)/Tools/Inbox, six bottom-nav touch targets >=44px, overflow trigger
  >=44px, active checked menu item, safe-area bottom inset and Account reach;
  mobile 320 narrow all three views; mobile 390 dark all three views; mobile 390
  dark reduced-motion Tasks; desktop 1024 loading/error/offline states for Tasks,
  Tools (catalog, grants, skill error) and Inbox with retry/recovery.
- **empty:** Host without MCP config or skill catalog/root; verifies explicit
  empty Tasks, empty/disabled Tools catalog/grants/skill states, no fake tools/
  skills, and empty Inbox with no fake items.

Screenshots (37, tracked under `screenshots/`): desktop 1440×900 light Tasks
empty/detail/approvals/execution/conflict/expired, Tools with skill viewer, Tools
empty, Inbox/read/empty, zh-CN Tasks/Tools/Inbox, dark Tasks/Tools/Inbox; desktop
1024×768 loading/error/offline for Tasks, Tools and Inbox; mobile 390×844 light
Tasks/list-detail/Tools/Inbox; mobile 320×640 light Tasks/Tools/Inbox; mobile
390×844 dark Tasks/Tools/Inbox and dark reduced-motion Tasks. No `DEBUG-*`
captures are kept.

## Not Run / limitations

Native MAUI/WebView, real OS keyboard/IME, physical safe-area/rotation, screen
reader/high-contrast/200% zoom, Docker UI smoke, live/paid provider calls,
release packaging, 2FA/multi-user, Radar/World/Evolution/Lab UI (SW-0065),
model-driven autonomy/tool-calling loops and per-Agent autonomy controls
(SW-0070), plugin/Skill Studio UI (SW-0071) are not part of this round. Tool
execution is explicit/manual only; no automatic tool calling, background
external side effect, provider config in browser, or native shell is claimed.
`TaskDetailDto.expired` is computed at request time; an open detail view refreshes
on mutation/refresh, and the Host still enforces its deadline on every action.

## Withdrawal

Stop any Host/browser/provider processes. Remove `tests/contracts/SW-0064`, the
SW-0064 MobileWeb files (`TasksView`, `ToolsView`, `InboxView`,
`scopeValidation`, nav/shell/API/locale wiring), the bounded task list/detail
store/DTO/endpoint additions, SW-0058 task list/detail assertions, intentional
SW-0062/SW-0063 nav screenshot baseline updates, and revert documentation/registry
usedBy changes. Existing SW-0006/SW-0017/SW-0060/SW-0061/SW-0062/SW-0063 vendor
pins and behavior remain intact.
