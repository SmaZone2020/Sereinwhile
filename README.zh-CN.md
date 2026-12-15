# Sereinwhile · 产品与工程设计规范 v0.3.0
持续运行、主动探索、长期记忆、用户掌握控制权的认知智能体平台。默认人格 Lvy Ma，可替换。此包为设计规范，非已实现软件。

先读 [AGENTS 中文对照](AGENTS.zh-CN.md)、[TODO](TODO.md)、[架构](ARCHITECTURE.md)、[设计](DESIGN.md)、[决策](DECISIONS.md) 和 [路线图](ROADMAP.md)。

- 产品愿景与需求：[愿景](docs/01-product-vision.md)、[需求](docs/02-product-requirements.md)。
- 认知/记忆/探索/执行等：[架构索引](ARCHITECTURE.md)、[RFC](docs/rfc/README.md)。
- 当前可执行契约：[HTTP/SSE](docs/architecture/API_CONTRACT.md)、[数据库结构](docs/architecture/DATABASE_SCHEMA.md)、[Web 客户端与 UI 基线](docs/architecture/WEB_CLIENT.md)。
- UI：beUI 唯一组件源、Gravity Icons、超椭圆、思源宋体/vivo Sans、独立 Desktop/Mobile、禁止默认副标题；缺失控件事前审批。
- [英文 Prompt/中文对照](prompts/README.md)、[Lvy Ma](profiles/lvy-ma/README.md)、[开发 Skills](SKILLS.md)。
- [研究文献](research/README.md)、[实验](research/experiment-plan.md)、[许可与资产限制](NOTICE.md)。

## 自托管快速开始与运维（SW-0055）

- **全新安装（产品默认：所有者初始化与认证）**：`docker compose up -d --build --wait`，打开 `http://127.0.0.1:5217/`。首次启动时 Host 只在控制台打印一次一次性初始化码（单次使用、15 分钟有效、最多 5 次尝试）；打开页面即可使用浏览器初始化向导（SW-0062）：粘贴一次性初始化码，设置所有者凭据（12-256 个字符），查看只读的 provider 诊断与主机侧环境变量指引，并创建默认 Lvy Ma 首个 Agent（名称/预算可编辑）或跳过；已有工作区会保留 Agent 并跳过首个 Agent 创建。向导同源调用 `POST /api/setup/complete` 并获得 HttpOnly、SameSite=Strict 会话 Cookie（HTTPS 时为 Secure）；之后访问使用所有者登录界面，支持显示/隐藏凭据、限流提示和退出登录。`GET /api/setup/status` 返回是否需初始化、是否已有工作区数据以及不含秘密的 provider 就绪状态（不发起付费探测调用）。Provider 地址/模型/密钥只通过宿主环境变量（`AI_*`/`SEREINWHILE_*`）或 Admin CLI 配置，浏览器永不收集或保存 provider 密钥。
- **首个 Agent 与 provider 待配置状态**：完成所有者认证后，`POST /api/setup/agent` 仅在工作区为空时创建首个 Agent，默认名称 Lvy Ma、100000 单位用户交互预算、Available 状态以及一条显式 `model.completion` 授权；所有自主循环保持默认关闭。已有工作区数据会被保留，初始化会跳过 Agent 创建但仍可设置所有者凭据和登录。Provider 缺失或未就绪时仍可完成初始化进入只读的 provider 待配置状态；创建首个 Agent 返回明确的 `ProviderNotReady`，聊天以 `ConfigurationUnavailable` 明确失败关闭。
- **显式开发/演示栈（无认证）**：`docker compose -f compose.yaml -f compose.dev.yaml up -d --build` 保留 SW-0055 之前纯 HTTP 无认证演示行为和命名卷 `sereinwhile-postgres-data`。`SEREINWHILE_DEV_NO_AUTH=1` 是明确标记的本地开发/测试开关，不可与远程暴露或 `SEREINWHILE_ACCESS_TOKEN` 组合，禁止对外暴露。当前正在运行的开发栈及其未跟踪 `.env` 不会被改动。
- **无界面初始化**：`dotnet /admin/Sereinwhile.Admin.dll init --check` 检查所有者和工作区状态；`init` 从 `SEREINWHILE_OWNER_CREDENTIAL` 或标准输入读取凭据，使用 PBKDF2-SHA256 哈希且从不回显。首个 Agent 使用现有 `create` 命令或已认证的 setup API。CLI 不接受命令行传递凭据。
- **升级与备份：** 保留命名 PostgreSQL 卷；不要在需要保留数据时执行 `docker compose down -v`。使用 `docker compose exec -T db pg_dump -U "${SEREINWHILE_DB_USER:-sereinwhile}" -d "${SEREINWHILE_DB_NAME:-sereinwhile}" > backup.sql` 备份；恢复到新卷/新库后再启动新镜像。数据结构变更保持追加式，保留既有 Agent 与数据；所有者凭据哈希和会话哈希保存在 PostgreSQL。
- **远程访问：** 设置 `SEREINWHILE_ALLOW_REMOTE=1`、32+ 字符的 `SEREINWHILE_ACCESS_TOKEN`、TLS PFX（`SEREINWHILE_TLS_CERT_PATH` 与 `SEREINWHILE_TLS_CERT_PASSWORD`）以及发布接口。远程必须启用 TLS 与 token；所有者会话 Cookie 为 `Secure`，同时兼容 decision-B 的 Bearer/Basic token；跨源写请求被拒绝，重复失败会限流。`/api/health` 保持开放用于探针。当前仍为单所有者模式，不包含多用户/OIDC。

保留 v0.2 基础文档，ADR-0003 覆盖冲突。精确版本、平台、字体许可、第三方 Skills、模型评测和专业 UI 例外尚待验证；未进行真实研发、Git 提交或发布。
