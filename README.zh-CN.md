# Sereinwhile — v0.1.0-rc.1

Sereinwhile 是自托管、单所有者的认知智能体平台：具备长期记忆、可编辑人格/画像、受限工作区访问和需显式开启的后台认知循环的持续运行助手。本仓库是面向 Web 优先 v0.1 产品的 **v0.1.0-rc.1 发布候选版本**。原始 [v0.3.0 设计规范档案](DESIGN.md) 描述更长期的愿景，与软件发布版本独立编号。

[English README](README.md) · [发布说明](docs/releases/v0.1.0-rc.1.md) · [变更日志](CHANGELOG.md) · [安全策略](SECURITY.md) · [贡献指南](CONTRIBUTING.md) · [许可](LICENSE) · [第三方声明](NOTICE.md)

**发布状态：** 本地发布候选版本。Git 标签、推送、镜像发布与公开发布均待所有者明确授权。

## v0.1 包含的能力

- **所有者初始化、登录与控制中心：** 全新安装时 Host 仅在控制台打印一次一次性初始化码；浏览器向导设置所有者凭据（PBKDF2-SHA256）并建立 HttpOnly、SameSite=Strict 会话；之后通过登录/退出使用。所有者控制中心管理 Agent、模型路由重置、预算、授权、审计与运行统计。Provider 地址/密钥只通过主机侧配置，浏览器永不收集或保存。
- **对话：** 带引用/来源的流式回复，持久化用户图片（PNG/JPEG/WebP/GIF，最多 4 张、每张 1.5 MB），基于宿主能力列表的推理强度选择，停止/重试，用量与预算可见。
- **记忆、画像与认知：** 词法召回、记住/排除/取代/删除、画像事实、仅风格人格编辑、认知状态与每 Agent 自主开关。
- **任务、审批、工具、MCP 与 Skills：** 有界任务计划/检查点、精确范围审批卡、白名单 MCP 工具目录、已审核 Skill 目录、带过期时间的工具授权与显式工具执行。
- **收件箱、Radar、World、Evolution/Lab：** 持久化收件箱、仅 local-inbox 站内通知的沟通策略、带已审核来源/搜索控制的 Radar 主题与发现、World 项目主张/召回、Evolution 提案与 Lab 实验。
- **Mind、Journal、Prompt Studio、Skill Studio/Lab 与 Plugins：** 持久 Mind/Journal、已审核版本化补充 Prompt 及启用/对比/回滚、纯文本 Skill Studio 与确定性 Lab（不自动应用）、仅元数据的插件清单（不加载/执行插件代码）。
- **工作区：** 所有者注册根目录与所有者/Agent 授权；有界 UTF-8 读/列目录/属性/写（原子写入、SHA-256 校验、64 KiB）以及通过主机配置白名单命令执行（不经过 shell）。
- **需显式开启的自主能力：** Dreaming、确定性 Cognitive、ModelCognition、Radar、WorldWatch、ToolCalling、MemoryExtraction 全部**默认关闭**。启用需同时满足 Host 环境变量、每 Agent 开关与 Agent `Available`。工具调用只对白名单、有效授权且范围内的 `ReadOnly` 工具自动执行；`Mutating`/`External` 只创建精确范围审批卡，须所有者批准。记忆提取只产生带来源的 `Pending` 候选供所有者审核，绝不自动提交。
- **Web 客户端：** 英文/简体中文、明/暗主题、独立桌面与移动布局、reduced-motion 与 forced-colors 支持、键盘/重排/触控目标检查以及有界资源/性能预算。

## 受支持的 UI 面

v0.1 唯一受支持且实际验证的 UI 面是通过同源 HTTP/HTTPS 加载 Host 托管生产构建的 **Web 浏览器**，使用 Playwright/Chromium 或系统 Chrome 自动化验证。Windows/macOS/Android/iOS 原生 MAUI/WebView 壳与原生桥在本 Web 优先切片中**未实现 / 未运行（Not Implemented / Not Run）**；真实 OS 键盘/输入法、读屏器、系统高对比度、原生 200% 缩放以及物理设备触控/安全区/旋转同样**未运行**。详见 [平台矩阵](docs/platform/PLATFORM_MATRIX.md) 与 [视觉测试](docs/design-system/VISUAL_TESTING.md)。

## 快速开始（全新安装，所有者认证）

前置条件：Docker Engine/Compose v2、首次构建需要网络访问、运行栈约需 1.5 GB 内存。

```sh
docker compose up -d --build --wait
docker compose logs host   # 首次启动时在此打印一次性初始化码（仅一次）
```

打开 `http://127.0.0.1:5217/`。在初始化向导中粘贴控制台打印的一次性初始化码（单次使用、15 分钟有效、最多 5 次尝试），设置所有者凭据（12–256 个字符），查看只读的 provider 诊断与主机侧配置指引，并创建默认 Lvy Ma 首个 Agent（名称/预算可编辑）或跳过。已有工作区数据会被保留并跳过首个 Agent 创建。之后访问使用所有者登录界面。未配置 provider 时仍可完成初始化进入只读的“provider 待配置”状态；配置主机侧 provider 前聊天明确失败关闭。

Host 镜像在 `/admin` 发布 Admin CLI，可无界面完成所有者初始化：

```sh
docker compose exec host dotnet /admin/Sereinwhile.Admin.dll init --check
docker compose exec host dotnet /admin/Sereinwhile.Admin.dll init
```

`init` 从 `SEREINWHILE_OWNER_CREDENTIAL` 或标准输入读取凭据且从不回显，不接受命令行参数传递凭据。

### 显式开发/演示栈（无认证 — 仅限本地测试）

```sh
docker compose -f compose.yaml -f compose.dev.yaml up -d --build --wait
```

此模式设置 `SEREINWHILE_DEV_NO_AUTH=1` 并写入确定性演示种子，仅用于受信任的本地开发/测试；不可与远程暴露或 `SEREINWHILE_ACCESS_TOKEN` 组合，禁止对外暴露。

### 本地构建容器镜像

```sh
docker build --build-arg VERSION=0.1.0-rc.1 -t sereinwhile-host:0.1.0-rc.1 .
```

Host 镜像包含真实 .NET Host、`/admin` 下的 Admin CLI、`/app/wwwroot` 下的 Web 构建产物以及 `prompts/` 目录；在 Compose 中以非 root 用户运行并使用只读根文件系统。`compose.yaml` 默认使用本地镜像标签 `sereinwhile-host:0.1.0-rc.1`（可通过 `SEREINWHILE_HOST_IMAGE` / `SEREINWHILE_VERSION` 覆盖）。

## 配置与安全模型

- Provider 地址、模型、密钥与价格仅通过 Host 环境变量或 Admin CLI 配置。Compose 映射 `AI_*`（`AI_BASEURL`、`AI_MODEL`、`AI_APIKEY`、`AI_MODEL_IMGINPUT`、`AI_EFFORT`），原生覆盖使用 `SEREINWHILE_*`，详见 [.env.example](.env.example)。切勿提交 `.env`、证书、密钥或真实凭据。浏览器不可读取或选择所有者身份、provider 地址、价格或凭据。
- 默认 Compose 仅发布回环地址 `127.0.0.1:5217`；PostgreSQL 与合成 provider 不发布宿主端口并位于内部网络。`/api/health` 与 `/api/readiness` 公开；其他 API 路由均需要所有者会话或可选访问令牌。在显式 dev no-auth 模式下，管理与自主设置路由失败关闭。
- 可选的远程单所有者配置要求 `SEREINWHILE_ALLOW_REMOTE=1`、32+ 字符 `SEREINWHILE_ACCESS_TOKEN` 与 TLS PFX（`SEREINWHILE_TLS_CERT_PATH` / `SEREINWHILE_TLS_CERT_PASSWORD`）。所有者会话 Cookie 变为 `Secure`，仍兼容 Bearer/Basic 令牌。该模式不是多用户、OIDC 或公网暴露解决方案。
- 自主循环/工具调用/记忆提取默认关闭并按 Agent 显式开启，具备可见预算、授权与暂停/撤销状态。工作区路径在打开/重命名前会重新校验解析路径，但不是操作系统句柄级无竞争原语（存在残余 TOCTOU 风险）；其余限制见发布说明。

## 升级、备份与恢复

- 保留命名 PostgreSQL 卷；不要在需要保留数据时执行 `docker compose down -v`。
- 升级或执行破坏性 Admin 命令前先备份：

  ```sh
  docker compose exec -T db pg_dump -U "${SEREINWHILE_DB_USER:-sereinwhile}" -d "${SEREINWHILE_DB_NAME:-sereinwhile}" > backup.sql
  ```

  恢复到新的数据库/卷后再启动新 Host；请先演练恢复。
- Schema 迁移 1–18 为追加式有序迁移（保留 EF 历史，安全接管既有幂等脚本）；既有 Agent、对话、记忆等数据均被保留。
- **升级说明（SW-0070/SW-0075）：** 每 Agent 自主能力现默认关闭。仅设置 Host 环境变量不再启动后台循环；必须通过 `GET/PUT /api/agents/{agentId}/autonomy` 或 Cognition UI 为每个 Agent 显式开启，且 Agent 必须为 `Available`。模型相关能力还要求 provider 路由就绪、匹配的活动模型授权与正数硬 `UserInteraction` 预算。
- Admin CLI 的 `retention` 与 `reconcile` 默认只读 dry-run（需显式 `--apply`），`recovery` 报告 Option A 草稿；详见 [部署文档](docs/platform/DEPLOYMENT.md) 与 [数据库结构](docs/architecture/DATABASE_SCHEMA.md)。

## 文档

- [v0.1.0-rc.1 发布说明](docs/releases/v0.1.0-rc.1.md)、[变更日志](CHANGELOG.md)、[TODO](TODO.md)、[用户注意事项](USER_ATTENTION.md)。
- [架构索引](ARCHITECTURE.md)、[决策](DECISIONS.md)、[路线图](ROADMAP.md)。
- [HTTP/SSE API 契约](docs/architecture/API_CONTRACT.md)、[数据库结构](docs/architecture/DATABASE_SCHEMA.md)、[Web 客户端与 UI 基线](docs/architecture/WEB_CLIENT.md)。
- [安全策略](SECURITY.md)、[贡献指南](CONTRIBUTING.md)、[工程完成标准](docs/engineering/DEFINITION_OF_DONE.md)、[测试策略](docs/engineering/TESTING.md)。
- [英文/中文 Prompt 库](prompts/README.md)、[Lvy Ma 档案](profiles/lvy-ma/README.md)、[开发 Skills](SKILLS.md)。
- [许可](LICENSE) 与 [第三方声明](NOTICE.md)；[素材许可审查](docs/design-system/ASSET_LICENSES.md)。

## 许可与声明

原创项目材料以 Apache License 2.0 许可（`LICENSE`）。随仓库包含的第三方组件、图标、字体与头像遵循各自条款，摘要见 `NOTICE.md`：beUI 组件（MIT，51 个固定文件）、`@gravity-ui/icons`（MIT）、`lucide-react`（ISC，官方 Prompt Input/Dropdown Menu 内部图标的限定例外 `EX-0006-ICON-001`）、Source Han Serif SC（SIL OFL 1.1，未捆绑字体二进制）、vivo Sans（仅按字体族名引用、未捆绑二进制；所有者已于 2026-12-15 确认可用于仓库/公开发布）以及 `profiles/lvy-ma/avatar.jpg`（用户提供；所有者已于 2026-12-15 确认可用于开源仓库/发布，版权持有人仍为提供该头像的所有者/用户）。
