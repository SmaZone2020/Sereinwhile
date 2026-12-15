# 测试与质量门禁
测试以可重复的本地夹具为默认，外部 API、私人账户、付费模型与写操作不作为默认依赖。虚拟时间控制 Scheduler，模拟 Provider/工具控制结果，数据库使用临时隔离实例。

| 层 | 重点 | 失败处理 |
|---|---|---|
| Unit | 驱动力边界、预算、权限、状态机、删除、时间 | 确定性断言，不降低标准 |
| Integration | PostgreSQL、outbox、崩溃恢复、并发授权 | 隔离 DB；重放去重 |
| Contract | Provider、JSON Schema、API、设备与插件 | 未知字段/版本拒绝或显式协商 |
| E2E | 引导、聊天、发现、审批、暂停、恢复 | 合成用户；无真实副作用 |
| Visual | Desktop/Mobile、明暗、极端数据、实际截图 | 审查溢出、滚动、文案、组件来源 |
| Native | 标题栏、文件授权、系统通知、后台生命周期 | 在对应设备实测；Web 不能替代 |
| Cognitive | 同预算基线、消融、反事实、独立人工评审 | 记录模型/Prompt/数据与置信区间 |
| Soak | 断网、模型超时、DB 重启、长期运行 | 记录恢复耗时、重复/丢失、资源 |

覆盖率按模块设定而非全局单一数字：Phase 0 提案核心策略/预算/删除/调度 90% 行覆盖，普通域逻辑 80%；由实际基线校准。关键拒绝、撤销、预算并发、删除传播、重复事件、未知操作结果均需行为测试，不能靠行覆盖率替代。CI 建议分 PR 快速门禁与授权的独立长跑/模型评测。未执行的命令明确 Not Run。

## SW-0073 性能、本地化与浸泡预算（2026-12-15）

- **Web 资源预算**：`config/performance-budgets.json` 固定生产构建体积上限（index.html/JS raw+gzip/CSS raw+gzip/total raw），由 `tests/spikes/SW-0060/check-foundation.mjs` 在实际 `npm run build` 之后测量并有界报告；同一脚本检查 `config/locales.json`、en/zh-CN 键/占位符/空值/重复键、源码 `locale.*` 静态引用与对比度 token。
- **浏览器预算**：同一 config 定义初始加载时长、初始 API 请求数、初始/峰值 DOM 节点、单次视图切换 API 请求、视图循环后 DOM 增长、受跟踪 window/document 监听器增长与 active interval 增长（均为宽松确定性阈值）；`tests/contracts/SW-0073/verify.py` 在真实 Host/一次性 PostgreSQL/回环 synthetic provider 的浏览器阶段断言并打印观测指标。
- **本地浸泡**：`tests/contracts/SW-0073/runner.mjs` 在有界 API 循环（默认 30 轮，读取 management/agents、profile facts、写入同一 profile fact、读取 stats）中断言响应时间上限/p95、状态码与 `profile_fact` 行数稳定；浏览器阶段做有界视图切换循环（8 轮）验证 DOM/监听器/interval 不增长且无 console error/pageerror/外部请求。未执行真实多小时浸泡、Docker/SW-0032 或原生设备浸泡（Not Run）。
- **仿真边界**：Playwright reduced-motion/forced-colors/键盘/触摸尺寸/可访问性树/视口折算 zoom/reflow 是浏览器自动化证据，不等同于真实 OS/设备/屏幕阅读器原生验证；原生 MAUI/WebView 与原生桥在 v0.1 未实现，全部记 Not Run。详见 `tests/contracts/SW-0073/README.md` 与 `docs/platform/PLATFORM_MATRIX.md`。
