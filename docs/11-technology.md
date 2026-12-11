# 11 · 工程技术与依赖选型

架构基线：.NET 10 LTS + ASP.NET Core + React/Vite；用户明确指定 beUI，并希望尝试 MAUI。Next.js 不作为认知 Host 默认选型；若未来确有 SSR/公开站点需求，可作为独立展示层。技术选型不等于已经集成或版本锁定。

| 层 | 首选 | 后备/后期 |
|---|---|---|
| Host | .NET 10 LTS、BackgroundService | Orleans（多实例扩展） |
| API/Realtime | ASP.NET Core、SignalR | 独立网关按规模决定 |
| AI | Microsoft.Extensions.AI、Provider adapter | Microsoft Agent Framework 作为工作流候选 |
| 调度 | Quartz.NET、可注入 TimeProvider | 复杂持久化工作流框架待评估 |
| 队列 | Channels + DB durable queue/outbox | Wolverine |
| DB | PostgreSQL、Npgsql、EF Core | SQLite 轻量版候选，Marten 认知事件存储 |
| 检索 | pgvector、全文/标签、RRF | Qdrant、Neo4j、Redis 仅有瓶颈时引入 |
| Prompt | Scriban、YamlDotNet、JsonSchema.Net | System.Text.Json 基础序列化 |
| 扩展 | 官方 MCP C# SDK、受限插件接口 | WASM 等隔离方案待评估 |
| 观测 | OpenTelemetry、Serilog | Grafana/Prometheus/Seq 可选 |
| 测试 | xUnit、Testcontainers、BenchmarkDotNet | .NET Aspire 开发编排 |
| 前端 | React、Vite、TypeScript、beUI（唯一 UI 来源）、Tailwind v4（布局及授权 token）、Motion、Gravity UI Icons | 按组件实际依赖核验 |
| 前端状态 | Zustand、TanStack Query/Router、Zod、i18next | 简化模式按需引入 |
| 专业 UI | beUI 已有组件优先 | React Flow、Cytoscape.js、ECharts、Monaco、TipTap 等可见组件均待用户事前审批；非 UI 内容解析库单独评估 |
| 客户端 | .NET MAUI 11 HybridWebView（试验） | Tauri/Electron 可替换宿主 |
| 部署 | Docker Compose、独立后台服务 | Windows Service / Linux systemd |

.NET 与 MAUI 支持周期不同，MAUI 11 为前版候选，具体 SDK 与目标框架须在 Phase 0 重新核验；每次发布前核查补丁与平台 SDK。MAUI 客户端只承载 React UI 与授权平台桥，核心始终独立。Windows 优先验证 WebView2，macOS/iOS WebKit 和 Android System WebView 分别验证，Linux 先使用 Web 客户端。支持浏览器与 MAUI 两种 PlatformAdapter，平台特有能力必须探测，不能假设统一可用。

beUI 是组件源码分发，不是单一运行时包；从 https://beui.dev/llms.txt 查询实际组件文档、依赖与许可证，复制后的组件纳入项目版本控制。不要凭组件名称猜测 API；商业组件或其他素材需单独确认授权。Shiny.Maui.Controls.Desktop、CommunityToolkit.Maui 为桌面增强候选，尚未测试。

## 插件候选依赖

| 场景 | 候选 |
|---|---|
| RSS / HTML | System.ServiceModel.Syndication、AngleSharp |
| 公共网页只读 | Microsoft.Playwright（隔离环境，按许可范围） |
| GitHub / Git | Octokit.NET、LibGit2Sharp（能力范围单独控制） |
| PDF / Office | PdfPig、Open XML SDK、ClosedXML |
| Mail / Calendar | MailKit、MimeKit、Ical.Net |
| Embedding | ONNX Runtime 或独立云端 embedding Provider |
| 本地模型 | LLamaSharp（可选） |

## Phase 0 依赖验证

锁定目标框架和实际包版本、许可证清单、传递依赖、兼容性；测试流式模型输出/结构化响应/工具调用，PostgreSQL 重启与 pgvector 索引，Quartz 持久化触发，SignalR 断线恢复，MAUI 加载本地静态构建、双向桥、通知、托盘、Monaco Worker、动画、键盘与触控。记录构建体积和内存使用。不为首版同时引入多个等价库。

官方参考链接见 [T01–T13](../research/README.md)。
