# Deployment and client verification

本地 Docker 组合的启动、环境变量、持久化、安全边界和清理命令见 [SW-0032 local Docker composition](../../tests/contracts/SW-0032/README.md)。该组合默认仅把 Host 端口发布到 `127.0.0.1`，数据库和合成 provider 不发布宿主端口。自 SW-0055 起干净安装默认要求所有者初始化与会话/令牌认证（首次启动控制台打印一次性初始化码），显式开发覆盖文件 `compose.dev.yaml` 保留无认证演示栈；远程访问要求 TLS 与 32+ 字符访问令牌。该组合仍为单所有者，不构成多用户公网部署方案。

## Tool calling and memory extraction opt-in (SW-0075)

- 工具调用与自动记忆提取默认全部关闭，需要同时满足 Host 环境开关、逐 Agent 开关（`GET/PUT /api/agents/{agentId}/autonomy` 或 Cognition UI）与 Agent `Available`：`SEREINWHILE_TOOL_CALLING=1` 开启所有者触发的有界模型工具调用运行；`SEREINWHILE_MEMORY_EXTRACTION_INTERVAL_SECONDS`（1-3600，未设置即关闭）开启聊天后的待审核记忆候选提取循环。工具调用还需 `modelCognition` 开启、provider/活动模型授权/正数硬性 `UserInteraction` 预算、自有运行中任务及匹配的活动工具授权；只有已授权 `ReadOnly` 工具自动执行，变更/外部调用只创建审批卡，所有者批准后仍通过现有任务工具执行端点执行。记忆候选绝不自动写入记忆/画像事实，所有者在 Memory UI/API 审核接受、忽略或删除。升级后既有 Agent 两个新开关均为 false。详见 [API_CONTRACT.md](../architecture/API_CONTRACT.md) 与 [DATABASE_SCHEMA.md](../architecture/DATABASE_SCHEMA.md)。

## Per-Agent autonomy upgrade note (SW-0070)

- Host 环境变量（`SEREINWHILE_DREAMING_INTERVAL_SECONDS`、`SEREINWHILE_COGNITIVE_INTERVAL_SECONDS`、`SEREINWHILE_RADAR_INTERVAL_SECONDS`、`SEREINWHILE_WORLD_WATCH_CONFIG_FILE`）仍是循环的总开关，但自 SW-0070 起还要求每个 Agent 的独立开关开启（默认全部关闭）且 Agent 为 `Available`。升级后既有环境变量不会自动为旧 Agent 启用循环；owner 需要通过 `GET/PUT /api/agents/{agentId}/autonomy` 或 Cognition UI 显式选择加入。`modelCognition` 还会在启用前要求 provider 路由就绪、匹配的活动授权与正数硬性 `UserInteraction` 预算。详见 [API_CONTRACT.md](../architecture/API_CONTRACT.md) 与 [DATABASE_SCHEMA.md](../architecture/DATABASE_SCHEMA.md)。

## Schema migrations, backup and retention (SW-0056)

- Host 启动和 Admin 迁移命令（包括 `init`）会先执行已有 EF Core 迁移，再按版本顺序执行并记录 SQL 托管 schema（`sereinwhile.schema_migration`，版本 1-12：owner auth、memory、profile、world、tasks、evolution、radar、cognition、outbox、inbox、scheduler、SW-0057 host audit）。已有数据库会以幂等脚本安全接管且保留数据；校验和/名称/顺序不匹配会拒绝启动或执行（fail closed）。不要手工修改 `schema_migration` 或 `__EFMigrationsHistory`。
- **Management, audit, readiness and limits (SW-0057):** `/api/health` 保持 `{status:"ok"}` 探针契约；公开只读 `GET /api/readiness` 返回 DB/迁移/provider route/outbox/后台循环布尔摘要，依赖异常时返回 503 `degraded`/`unavailable` 且不含密钥、endpoint 或连接信息。`/api/management/*`（Agent 管理、审计分页、运行统计）始终要求 owner session/decision-B token；`SEREINWHILE_DEV_NO_AUTH=1` 仅保留无认证聊天，管理路由以 403 `ManagementRequiresOwnerAuth` 失败关闭。`host_audit_event` 只记录有界标识与结果码，不记录密码、token、cookie、provider 密钥/endpoint/key name、prompt、推理或工具参数/结果。默认 60 秒窗口限流（每分钟，可通过 `SEREINWHILE_RATE_LIMIT_*_PER_MINUTE` 配置 1-100000）：聊天发送 60、工具执行 30、管理写入 60、Radar 主题写入 60；超限返回 429 `TooManyRequests` + `Retry-After`，重启 Host 后清零。
- **任何 `--apply` 前必须先备份数据库**（例如 `pg_dump` 或停止组合后备份卷；恢复演练后再操作）。`retention` 和 `reconcile` 默认都是只读 dry-run，只有显式 `--apply` 才写入。
- **Retention**：`retention [--apply]` 按所属 owner/tenant 分批删除旧事件/投影数据：已处理且早于保留期的 outbox 行（先删对应 `projection_effect`、`consumer_receipt`）、早于保留期的 `cognitive_event`、已读且早于保留期的 `inbox_item`、旧的非活跃 Radar discovery 与已过期且取消订阅的 Radar topic。未处理 outbox、预算账本和 Agent/chat/memory/profile/world/task/evolution 等领域数据不会被删除。选项：`--days`（1-3650，默认 30）或环境变量 `SEREINWHILE_RETENTION_DAYS`；`--batch-size`（1-10000，默认 500）或 `SEREINWHILE_RETENTION_BATCH_SIZE`；`--max-batches`（1-1000，默认 20）。默认 dry-run 只输出各表 eligible/deleted/remaining 计数；重复执行幂等。
- **Option A reconciliation**：`reconcile [--apply] [--stale-minutes <1-10080>]` 输出 owner 作用域的已结算但未完成聊天的预留、未完成/中断 turn、completion draft（含冲突原因）。`--apply` 仅执行已批准的安全修复：删除匹配 Completed turn 的多余 draft；把超过阈值（默认 15 分钟）且关联 Settled 预留、无 draft 的卡住 Pending turn 标记为 `Failed`/`Interrupted`（`reservation_retained=false`）。绝不修改预算账本，不代替 Host 启动恢复完成 draft，冲突 draft 与无完成 turn 的已结算预留保持报告供人工处理。
- 在 Compose 中可执行：
  ```sh
  docker compose exec host dotnet /admin/Sereinwhile.Admin.dll retention
  docker compose exec host dotnet /admin/Sereinwhile.Admin.dll retention --apply
  docker compose exec host dotnet /admin/Sereinwhile.Admin.dll reconcile
  docker compose exec host dotnet /admin/Sereinwhile.Admin.dll reconcile --apply
  ```
  本地非容器运行时设置 `SEREINWHILE_DATABASE`、`SEREINWHILE_OWNER_USER_ID` 后使用 `dotnet run --project src/Sereinwhile.Admin -c Release -- <command>`。详见 [DATABASE_SCHEMA.md](../architecture/DATABASE_SCHEMA.md) 和 [API_CONTRACT.md](../architecture/API_CONTRACT.md)。

Service 以 Docker 部署 .NET 后端与 React Web 前端。Web 和 MAUI（Windows、Android）客户端主动连接 Service。客户端之间可以通过内网穿透远程操作目标应用，连接方向与 AI 归属见 [ADR-0004](../adr/0004-client-remote-control.md)。Service 到 Client 和对等 Service 的出站连接禁止，基础设施出站按 [ADR-0005](../adr/0005-service-egress-and-client-control-boundary.md) 单独登记和白名单控制。

Server 首选 Docker Compose + PostgreSQL/pgvector；本地同账户非管理员运行，远程 TLS + 认证，默认本地监听；密钥安全注入，健康检查、日志脱敏、备份/恢复演练和升级回退。MAUI Windows 开发期 unpackaged 候选，正式 MSIX/安装器均需验证签名、通知、应用身份、自动更新、卸载数据策略；macOS/iOS 需签名和对应构建机；Android 测试 SAF 与后台约束。Windows/Linux 服务方式独立于 UI；移动客户端不承诺常驻。禁止默认打开公网管理端口或自动暴露工作区。

Phase 0 分别构建 Web/Vite、Windows HybridWebView、Android；验证 beUI 组件、Gravity 图标、字体授权/加载、超椭圆降级、WebView 兼容、桥安全、标题栏与工作区权限。Mac/iOS 发布前单独矩阵。记录 SDK、设备、版本、截图和未通过项。先批准专业 UI 例外再引入 Monaco/图谱等。MAUI 失败可回退 Web 或另一个宿主，核心保持不变。
