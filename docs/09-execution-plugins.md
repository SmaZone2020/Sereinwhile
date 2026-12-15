# 09 · 执行引擎、自动化与插件生态

## 通用执行

任务是持久化对象，不是对话消息：Objective、AcceptanceCriteria、Scope、Plan、Steps、Checkpoint、ArtifactRefs、Budget、ApprovalRefs、Status。状态：Draft → Ready → Running → Waiting/Approval → Completed/Failed/Cancelled/Unknown。步骤级记录实际结果与验收依据。计划有界、可暂停、可取消；未知结果不盲目重试。P0 采用自研简单计划+检查点，复杂工作流候选 Microsoft Agent Framework；不将认知内核绑定到框架。

用户自动化（Cron、条件、事件）与 Agent Initiative 分开管理，分别标明来源、权限、最大次数、过期时间。可视化 Workflow 仅编辑声明式步骤和依赖，审批节点不可由模型跳过。子智能体继承更窄的任务范围及共享预算，不拥有独立扩权能力。

## 插件能力

| 能力 | 接口职责 |
|---|---|
| Tool | 有输入输出契约的操作 |
| Sensor | 在明确订阅范围内产生观测 |
| Event Provider | 发送规范事件，宿主负责验证、去重 |
| Resource | 提供带权限和来源的上下文 |
| Channel | 经沟通策略管理的投递渠道 |
| UI Extension | 声明式、隔离的界面扩展 |
| Background Worker | 受宿主调度、限额控制的周期能力 |

插件清单草案字段：id、version、publisher、protocolVersion、capabilities、requestedScopes、resourceLimits、events、entrypoint、integrity、license、dependencies。安装不等于授权，升级若扩大权限需重新批准。签名、来源核验、隔离和卸载数据策略必须明确；运行时首版选择独立进程，具体安全隔离方案待验证。通信协议候选 JSON-RPC 与 gRPC，先用受控宿主模拟接口验证；不在文档阶段锁死 wire schema。

## 官方插件计划

| 插件包 | 能力 | 阶段 |
|---|---|---|
| Internet | 公共 Search、News、RSS、Web Reader | P0 |
| Developer | GitHub 公开资料及授权项目只读信息、版本动态 | P0/P1 |
| Research | arXiv、OpenAlex、Crossref、PDF 阅读 | P0/P1 |
| Communication | 站内通知、Push、授权外部渠道 | P0/P1 |
| AI Intelligence | 模型动态、Hugging Face、技术资讯 | P1 |
| Productivity | 日历、邮件、任务、办公文档（读取和写入独立授权） | P1 |
| Knowledge | 知识库、Obsidian、Notion | P1 |
| Integration | MCP、Skills、REST、Webhook | P1 |
| Data / Creative | 数据分析、文档、图片、音频 | P1/P2 |
| Computer / Environment | 明确授权的本地集成、设备状态、天气 | P2 |

首版六个插件：Search、RSS、News、GitHub、arXiv、Push（Push 首先实现站内收件箱）。通用浏览器、隔离分析及本地设备能力在权限和隔离测试通过后逐步启用；不把任意网络/命令操作作为后台默认权限。

## MCP 与 Skills

MCP 与内置插件不是同一层协议：MCP 提供标准化上下文/工具接口，适配到 Capability Gateway；所有远程服务仍受权限策略约束。Skills 是按需加载的工作方法，遵循 SKILL.md 元数据规范；技能文字不提供额外权限，附带脚本视为待审查组件。Profile 是配置组合，不包含凭证或私人记忆。协议参考 [T07/T08](../research/README.md)。

## SW-0071 实现注记

本切片实现插件清单的元数据级生命周期（owner 认证的 register/quarantine、review、enable、disable、revoke 与版本历史），严格校验结构化 manifest（协议仅 `plugin-v1`、能力白名单、权限标签、入口元数据拒绝路径穿越/可执行扩展名/未知字段）；启用要求已审核版本并自动禁用同插件旧启用版本，撤销为终态且不能重新启用。Host 在本切片不加载、解析或执行任何插件代码或入口路径，也不授予插件能力，DTO 明确 `runtimeExecution: "metadata-only"` 与 `codeLoaded: false`。插件运行时进程隔离/沙箱、签名与能力授权仍属于后续里程碑。Skill Studio 同样仅管理纯文本技能版本（不能授予能力、不能执行脚本）；确定性 Lab 评估器对 Prompt/Skill/Proposal 或内联夹具执行本地格式/长度/控制字符/凭据/越权声明/不安全执行检查，保存哈希与检查结果而不自动应用。
