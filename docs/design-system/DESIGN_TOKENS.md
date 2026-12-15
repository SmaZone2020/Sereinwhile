## Contrast refinement (2026-12-15, SW-0070 user feedback)

The user reported the Cognition Switch and surrounding background were not
distinct enough. Token refinements: light background `#F1F3EB`, white cards,
stronger border alpha/control border and card elevation token; dark card
`#1F2B24` with stronger border/elevation; solid switch tokens (`switchOff`
`#5F7064` light / `#8B9C90` dark, `switchOn` `#4E744B` light / `#B6C9A5` dark)
with 24 documented contrast checks (all >= 3:1 non-text, >= 4.5:1 text).
Scoped user-approved exception `EX-0070-CONTRAST-001` applies the switch tokens
through global CSS on rendered `role=switch` without editing vendored beUI
source. The light primary semantic token is `#6F8C61` (brand palette moss
remains `#78966B`) to keep the primary boundary >= 3:1 on the light background.

# Design tokens and superellipse

状态：**approved-v1（2026-12-15）**。品牌基线 Digital Humanism：安静、自然、理性、克制；Lvy Ma 头像与产品 Logo 分离。机器可读值见 [config/design-tokens.json](../../config/design-tokens.json)；全局实现见 [src/Sereinwhile.MobileWeb/style.css](../../src/Sereinwhile.MobileWeb/style.css)，只覆盖 beUI 语义 token，不修改 vendored beUI 源文件。

## Palette and semantic roles

| Role | Base / light | Dark | 用途 |
|---|---|---|---|
| Brand moss | `#78966B` | — | Light primary fill、brand accent |
| Brand forest | `#151D19` | `#151D19` | Light foreground、dark background |
| Brand warm | `#F6F7F2` | `#F6F7F2` | Light background、dark foreground |
| Brand sage | `#B6C9A5` | `#B6C9A5` | Dark primary fill |
| Brand gold | `#C9A76C` | `#C9A76C` | Accent（与 forest 文本配对）；不可用作浅色背景上的小字/焦点环 |
| Background / foreground | `#F6F7F2` / `#151D19` | `#151D19` / `#F6F7F2` | beUI `--background` / `--foreground` |
| Card / composer | `#FCFCF8` | `#1D2822` | 次级表面、输入框 |
| Muted / muted-foreground | `#ECEFE6` / `#4F5E53` | `#212E27` / `#A9B7AC` | 次级表面、说明/占位文本 |
| Border / border-strong / control-border | `rgba(21,29,25,.10)` / `#7D8F83` | `rgba(246,247,242,.10)` / `#66766B` | 分隔线与控件边界 |
| Primary / primary-foreground | `#78966B` / `#101712` | `#B6C9A5` / `#151D19` | 主操作（对比度 ≥ 4.5） |
| Accent / accent-foreground | `#C9A76C` / `#151D19` | `#C9A76C` / `#151D19` | 金色强调 surface |
| Destructive / success / warning | `#A93F2D` / `#3E774C` / `#876114` | `#F2A48E` / `#8BC89A` / `#E5C17D` | 状态文本与真实状态点 |
| Ring | `#6B5120` | `#E2C88F` | 焦点环（2px + 2px offset） |
| Sidebar | `#F0F3EA` | `#121915` | 桌面侧栏/移动底栏表面 |

Light/dark 语义 token 全部通过 `:root` / `.dark` 覆盖映射到 beUI 的 `--background`、`--foreground`、`--card`、`--muted`、`--muted-foreground`、`--border`、`--primary`、`--primary-foreground`、`--accent`、`--destructive`、`--ring` 等变量；业务组件只使用语义 class 与已批准 token，不写死色值。Light/dark 主题跟随 `prefers-color-scheme`，也支持 `?theme=light|dark` 测试覆盖。

### Contrast checks（WCAG 2.2 AA 计算值）

`tests/spikes/SW-0060/check-foundation.mjs` 会从 `config/design-tokens.json` 重新计算并校验以下记录（文本 ≥ 4.5，非文本/控件/焦点 ≥ 3.0）。

| Pair | Theme | Ratio | Min | Result |
|---|---|---:|---:|---|
| foreground / background | light | 15.97 | 4.5 | pass |
| mutedForeground / muted | light | 5.90 | 4.5 | pass |
| primaryForeground / primary | light | 5.53 | 4.5 | pass |
| accentForeground / accent | light | 7.55 | 4.5 | pass |
| destructive / background | light | 5.68 | 4.5 | pass |
| success / background (status) | light | 4.94 | 3.0 | pass |
| warning / background (status) | light | 5.20 | 3.0 | pass |
| ring / background | light | 6.91 | 3.0 | pass |
| controlBorder / composer | light | 3.33 | 3.0 | pass |
| primary / background | light | 3.06 | 3.0 | pass |
| foreground / background | dark | 15.97 | 4.5 | pass |
| mutedForeground / muted | dark | 6.77 | 4.5 | pass |
| primaryForeground / primary | dark | 9.73 | 4.5 | pass |
| accentForeground / accent | dark | 7.55 | 4.5 | pass |
| destructive / background | dark | 8.58 | 4.5 | pass |
| success / background (status) | dark | 8.86 | 3.0 | pass |
| warning / background (status) | dark | 10.03 | 3.0 | pass |
| ring / background | dark | 10.55 | 3.0 | pass |
| controlBorder / composer | dark | 3.17 | 3.0 | pass |
| primary / background | dark | 9.73 | 3.0 | pass |

Places/placeholder 通过 `.composer-surface textarea::placeholder` 使用 `--muted-foreground`（opacity 1），因为官方 Prompt Input 内置的 `placeholder:text-muted-foreground/55` 不满足 AA。状态不只靠颜色：Agent 状态同时有文字/aria，焦点有可见 outline，错误有 `role="alert"`。

## Shape and superellipse

超椭圆满足 `|x/a|^n + |y/b|^n = 1`（n=4 是常见 squircle 示例；CSS `corner-shape: squircle` 实际曲线不完全等同该等式）。实现遵循用户批准的全局 token 路线：

- `style.css` 定义 `--radius-small/control/input/message/card/surface/dialog/sheet` 对应 8/12/14/18/20/24/28/32 px。
- `.shape-*` utility 始终设置 `border-radius: var(--radius-*)` 作为兼容降级。
- `@supports (corner-shape: squircle)` 内为这些 utility 增加 `corner-shape: squircle`；不支持时整段忽略，普通圆角继续生效。Chromium 158 中计算值为 `superellipse(2)`；模拟降级 `corner-shape: round` 时为 `superellipse(1)` 且 border-radius 保持不变。
- 通过 beUI 文档化的 `className` 应用到官方组件：Base `Button` → `shape-control`（12px，含次级按钮 `control-outline`）；官方 `PromptInput` 表单 → `shape-input composer-surface`（14px）；聊天消息气泡 `shape-message`（18px）；头像等小容器 `shape-control`。语义容器/壳层使用 `.workstation-shell`、`.workstation-sidebar`、`.workstation-header`。`shape-dialog` / `shape-sheet` 已定义为后续 beUI overlay 预留，本轮聊天界面没有 dialog/sheet 实例。
- **Recorded gap:** 官方 Prompt Input 内部 send/stop Button 写死 `rounded-full` 且没有官方 className/slot 暴露内部按钮形状；不修改 internals，因此保留其官方形状和 32×32 触控目标（既有 SW-0006 限制）。等官方提供 slot/theme 或审批例外后再处理。
- 禁止 SVG 自绘、组件内部改造或强制所有表格/文件树/编辑器变卡片。

## Space, type, motion and effect budget

| Token | Approved v1 |
|---|---|
| space | 4, 8, 12, 16, 20, 24, 32 px |
| radius | small 8 / control 12 / input 14 / message 18 / card 20 / surface 24 / dialog 28 / sheet 32 px |
| motion | fast 120ms / normal 180ms / slow 280ms |
| easing | standard `cubic-bezier(0.2, 0, 0, 1)`; spring `cubic-bezier(0.22, 1.2, 0.36, 1)` |
| icons | 12 / 16 / 20 / 24 px（@gravity-ui/icons；Prompt Input 内置 lucide 例外不变） |

- 字体：标题 Source Han Serif SC，正文/UI vivo Sans，等宽系统 fallback；只引用字体族名与声明 fallback，不打包字体二进制（见 [TYPOGRAPHY.md](TYPOGRAPHY.md)）。
- 效果预算（`effectBudget`）：shell 一层低透明度 moss/gold radial 环境光；消息/视图进入单次 4px translate + opacity reveal（180/280ms）；真实流式忙碌时三点 calm opacity pulse；beUI Button 保留弹簧按压，无 hover scale/ripple；焦点环 2px + 2px offset；**无** blur/glass/neon/粒子/持续 shell 动画；不用 `backdrop-filter`。
- `prefers-reduced-motion: reduce` 关闭 reveal、status pulse 和 CSS transition；vendored Motion 组件使用 `useReducedMotion`。
- `@media (forced-colors: active)`（SW-0073）：关闭环境径向渐变与卡片阴影，焦点外框使用系统 `Highlight`、控件边界使用 `ButtonText`，保持原生高对比度可见性；不修改 vendored 组件内部。
- i18n：`locale.en.json` / `locale.zh-CN.json` 键/占位符/空值/重复键一致（`config/locales.json` 声明支持 locale，SW-0060 foundation 脚本同时校验源码 `locale.*` 静态引用与构建资源预算）；启动时根据 `?lang=` 覆盖（`en`、`zh-CN`、`zh*`、`en*`）否则跟随 `navigator.languages`，回退英文；`document.documentElement.lang` 与 `data-locale` 同步。聊天界面无硬编码 UI 文案。

参考 [MDN corner-shape](https://developer.mozilla.org/en-US/docs/Web/CSS/Reference/Properties/corner-shape) 与 [SW-0060 evidence](../../tests/spikes/SW-0060/README.md)。
