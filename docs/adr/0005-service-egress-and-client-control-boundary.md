# ADR-0005 · Service 出站与 Client 远程控制边界

2026-12-11 · Accepted（架构决策） · SW-0028

## 背景

ADR-0004 已确定 Client A 可以在自己的 Sereinwhile 应用内操作 Client B 的应用，并且 B 保留 AI、会话、模型、预算与本地授权归属。本决策把 Service 的连接方向和 Client 远程操作范围写成可验证的协议边界，避免把 Service 误用为 Client 控制器或远程桌面。

## 决策

### Service 连接方向

| 连接 | 规则 |
| --- | --- |
| Client → Service | 允许。Web、Windows MAUI、Android MAUI 由 Client 主动建立认证 API/实时连接。 |
| Service → Client | 禁止。Service 不拨号 Client，不建立反向控制通道，也不因请求、事件或缓存状态发起 Client 连接。 |
| Service → 对等 Sereinwhile Service | 禁止。Service 不参与 Service 间的控制或数据转发。 |
| Service → 基础设施依赖 | 默认拒绝。未来的数据库、模型提供方、身份提供方或对象存储必须通过独立决策登记明确的目的、地址白名单、凭证范围、超时、审计和撤销策略。该类依赖不获得连接 Client 或对等 Service 的例外。 |
| Client A ↔ Client B | 允许在用户配对、双方在线和平台能力验证通过后建立应用级远控路径。内网穿透、配对和是否需要独立中继仍待威胁建模与原型验证，不能把云 Service 当作默认中继。 |

### 远程控制对象

Client A 是操作端，Client B 是目标端。远控请求必须绑定 `sourceClientId`、`targetClientId`、`targetAgentId`、`targetSessionId`、`capability`、`workspaceId`（需要时）、目标端相对引用（需要时）、`grantVersion`、`deadline` 和 `idempotencyKey`。

B 的应用和 Device Runtime 是唯一执行方。消息进入 B 选中的会话，使用 B 的 AI 上下文、模型配置和预算，结果只在 A 的远程视图呈现。A 的 AI、A 的预算和 A 已有的本地授权不能替代或扩大 B 的策略。B 的 broker 在执行前检查认证设备、配对关系、目标会话、当前连接状态、远控暂停标志、能力、资源范围、授权版本、过期时间、截止时间和幂等键。

远控只覆盖 B 的 Sereinwhile 应用 API 和 B 已获准的本地能力。系统桌面、全局键鼠、通用远程 shell、外部网页调用 native bridge 和未声明的能力均拒绝。相对引用必须保持在已授权 workspace 范围内，不能用绝对路径、符号链接或路径遍历扩大范围。

### 失败与重试

B 撤销授权、暂停远控、离线或发现授权版本变化后，后续请求拒绝。连接中断时安全读请求可以在重新验证后重试。写操作结果未知时返回 `Unknown` 并等待核对，不自动重放。

## 备选方案

- 让 Service 主动回拨 Client，便于统一转发。拒绝，因为这会让独立 Service 成为 Client 控制面并扩大攻击面。
- 让 A 的 AI 代替 B 的 AI 执行。拒绝，因为会改变 B 的会话、预算和授权归属。
- 把远控实现成桌面镜像或通用 shell。拒绝，因为本需求是应用级操作和获准本地能力。

## 验证与后续工作

`tests/contracts/SW-0028` 是本决策的合成合同夹具。它不打开网络、不访问真实文件、不连接模型或数据库，验证出站拒绝、B 归属、配对/暂停/撤销/范围拒绝、幂等键和未知写结果。实际配对、穿透、Service API、SignalR、Device Runtime、Web 和 MAUI 实现分别由 SW-0018、SW-0013、SW-0017 及后续平台任务承接。

更改 Service 是否能主动连接 Client/对等 Service，或更改 AI 与本地能力归属，必须新增 ADR 并更新合同夹具。
