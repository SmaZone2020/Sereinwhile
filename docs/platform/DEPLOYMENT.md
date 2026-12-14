# Deployment and client verification

本地 Docker 组合的启动、环境变量、持久化、安全边界和清理命令见 [SW-0032 local Docker composition](../../tests/contracts/SW-0032/README.md)。该组合默认仅把 Host 端口发布到 `127.0.0.1`，数据库和合成 provider 不发布宿主端口。自 SW-0055 起干净安装默认要求所有者初始化与会话/令牌认证（首次启动控制台打印一次性初始化码），显式开发覆盖文件 `compose.dev.yaml` 保留无认证演示栈；远程访问要求 TLS 与 32+ 字符访问令牌。该组合仍为单所有者，不构成多用户公网部署方案。

Service 以 Docker 部署 .NET 后端与 React Web 前端。Web 和 MAUI（Windows、Android）客户端主动连接 Service。客户端之间可以通过内网穿透远程操作目标应用，连接方向与 AI 归属见 [ADR-0004](../adr/0004-client-remote-control.md)。Service 到 Client 和对等 Service 的出站连接禁止，基础设施出站按 [ADR-0005](../adr/0005-service-egress-and-client-control-boundary.md) 单独登记和白名单控制。

Server 首选 Docker Compose + PostgreSQL/pgvector；本地同账户非管理员运行，远程 TLS + 认证，默认本地监听；密钥安全注入，健康检查、日志脱敏、备份/恢复演练和升级回退。MAUI Windows 开发期 unpackaged 候选，正式 MSIX/安装器均需验证签名、通知、应用身份、自动更新、卸载数据策略；macOS/iOS 需签名和对应构建机；Android 测试 SAF 与后台约束。Windows/Linux 服务方式独立于 UI；移动客户端不承诺常驻。禁止默认打开公网管理端口或自动暴露工作区。

Phase 0 分别构建 Web/Vite、Windows HybridWebView、Android；验证 beUI 组件、Gravity 图标、字体授权/加载、超椭圆降级、WebView 兼容、桥安全、标题栏与工作区权限。Mac/iOS 发布前单独矩阵。记录 SDK、设备、版本、截图和未通过项。先批准专业 UI 例外再引入 Monaco/图谱等。MAUI 失败可回退 Web 或另一个宿主，核心保持不变。
