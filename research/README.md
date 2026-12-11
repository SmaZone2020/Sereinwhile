# 研究依据与参考文献

检索日期：2026-12-11。以下论文以公开摘要页、出版记录为依据，未对全部全文、代码、数据及实验进行复现。arXiv 编号不代表同行评审；只在本次确认的出版信息处标注会议/期刊。文献编号用于其他文档的交叉引用。所列方法是启发，本项目公式和四层组合仍需独立验证。

## 一、认知、驱动力、长期运行

| ID | 论文/来源 | 借鉴点与边界 |
|---|---|---|
| R01 | Sumers et al. (2024). [Cognitive Architectures for Language Agents (CoALA)](https://arxiv.org/abs/2309.02427). TMLR. | 模块化记忆、内外行动空间及决策过程；不直接规定本项目四 Worker 并发机制。 |
| R02 | Park et al. (2023). [Generative Agents: Interactive Simulacra of Human Behavior](https://arxiv.org/abs/2304.03442). UIST 2023. | 经验、检索、反思和规划；实验为模拟环境，不能直接证明个人助理价值。 |
| R03 | Packer et al. (2023). [MemGPT: Towards LLMs as Operating Systems](https://arxiv.org/abs/2310.08560). | 借鉴分层记忆及有限上下文管理；长期记忆仍需来源、隐私及更新治理。 |
| R04 | Wang et al. (2023). [Voyager: An Open-Ended Embodied Agent with Large Language Models](https://arxiv.org/abs/2305.16291). | 自动课程、技能积累和反馈；Minecraft 的实验场景不同于开放个人事务。 |
| R05 | Yang et al. (2024). [SelfGoal: Your Language Agents Already Know How to Achieve High-level Goals](https://arxiv.org/abs/2406.04784). arXiv. | 高层目标分解为可执行子目标并更新；不意味着可以自行获得权限。 |
| R06 | Oudeyer & Kaplan (2007). [What is intrinsic motivation? A typology of computational approaches](https://doi.org/10.3389/neuro.12.006.2007). Frontiers in Neurorobotics. | 计算内在动机、信息增益与学习进步；数值驱动力不等于情感。 |
| R07 | Colas et al. (2022). [Autotelic Agents with Intrinsically Motivated Goal-Conditioned Reinforcement Learning: A Short Survey](https://mlanthology.org/jair/2022/colas2022jair-autotelic/). JAIR. | 自主目标生成与优先级的研究背景；强化学习结论不能直接套到 LLM Prompt。 |

## 二、记忆与梦境计算

| ID | 论文/来源 | 借鉴点与边界 |
|---|---|---|
| R08 | Lin et al. (2025). [Sleep-time Compute: Beyond Inference Scaling at Test-time](https://arxiv.org/abs/2504.13171). | 空闲预计算与多次查询摊销；论文所测推理任务不等于记忆整理。 |
| R09 | Xu et al. (2025). [A-MEM: Agentic Memory for LLM Agents](https://arxiv.org/abs/2502.12110). | 自组织记忆与动态关联；本项目需额外解决权限、用户删除与来源校验。 |
| R10 | Rasmussen et al. (2025). [Zep: A Temporal Knowledge Graph Architecture for Agent Memory](https://arxiv.org/abs/2501.13956). | 时间知识图谱及历史关系，借鉴有效期和观测时间；不直接接受报告的性能为本项目成绩。 |
| R11 | Wu et al. (2024). [LongMemEval: Benchmarking Chat Assistants on Long-Term Interactive Memory](https://arxiv.org/abs/2410.10813). | 信息提取、多会话、时间推理、更新与拒答；可扩充删除与跨项目隔离测试。 |

## 三、主动智能体与主动沟通

| ID | 论文/来源 | 借鉴点与边界 |
|---|---|---|
| R12 | Lu et al. (2024). [Proactive Agent: Shifting LLM Agents from Reactive Responses to Active Assistance](https://arxiv.org/abs/2410.12361). | 主动任务预测与人类标签评价；需要独立衡量消息价值。 |
| R13 | [Foundations of Proactive Agents: Principles, Technical Layers, and Proactivity-Gym](https://arxiv.org/abs/2609.37267) (2026). arXiv. | 任务能力、时间分配、信任三个维度及评测思路；近期预印本，未复现。 |
| R14 | [ContextAgent: Context-Aware Proactive LLM Agents with Open-World Sensory Perceptions](https://arxiv.org/abs/2505.14668) (2025). [NeurIPS 2025](https://papers.nips.cc/paper_files/paper/2025/hash/f4e5cd2079f5a6cf5176818add841531-Abstract-Conference.html). | 环境感知与主动评测；不将个人感官持续采集作为默认产品能力。 |
| R15 | Tang et al. (2026). [Proactive Service Agents: A Unified Decision Framework, Methods, and Evaluation](https://arxiv.org/abs/2609.03727). arXiv. | 等待、询问、协助和行动的决策，以及打扰、越权和隐私成本；近期预印本。 |

工程参考：[Letta](https://docs.letta.com/)、[Graphiti](https://github.com/getzep/graphiti)、[Sleep-time Compute 代码](https://github.com/letta-ai/sleep-time-compute)。这些项目为进一步阅读入口，本次未完成源码和许可证审计。

## 四、官方技术文档

| ID | 入口 | 用途 |
|---|---|---|
| T01 | [.NET 支持政策](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) | 服务端生命周期 |
| T02 | [MAUI 支持政策](https://dotnet.microsoft.com/en-us/platform/support/policy/maui) | 客户端生命周期 |
| T03 | [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai) | 模型抽象 |
| T04 | [pgvector](https://github.com/pgvector/pgvector) | 向量索引 |
| T05 | [Marten](https://martendb.io/introduction) | 文档与事件存储候选 |
| T06 | [Quartz.NET](https://www.quartz-scheduler.net/documentation/) | 调度 |
| T07 | [MCP](https://modelcontextprotocol.io/specification/latest) | 互操作规范 |
| T08 | [Agent Skills](https://agentskills.io/specification) | 技能格式 |
| T09 | [DeepSeek 模型与价格](https://api-docs.deepseek.com/zh-cn/quick_start/pricing/) | 能力和费用，随时变化 |
| T10 | [beUI LLM 文档](https://beui.dev/llms.txt) | 组件安装、属性、源码入口 |
| T11 | [MAUI HybridWebView](https://learn.microsoft.com/en-us/dotnet/maui/user-interface/controls/hybridwebview) | 原生宿主候选；具体版本页面仍需验证 |
| T12 | [Microsoft Agent Framework](https://github.com/microsoft/agent-framework) | 通用执行/工作流候选 |
| T13 | [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/) | 可观测性候选 |

T01–T10 本次查阅官方页面；T11–T13 为后续实现参考入口，未在本次完成所有版本和接口核验。所有库的许可证、平台支持、依赖版本和安全性必须在引入前单独验证。

## 五、科研问题与实验

详见 [实验设计](experiment-plan.md)。不要将架构名称、模块数量、已有研究的组合直接作为原创性声明。

## v0.3 引用状态补充
R01–R15 和 T01–T13 保留自 v0.2；本轮未重新逐项核实论文作者、出版信息或全文，特别是近期预印本 R13/R15 必须复核。`references.bib` 是待补完整作者/venue 的引用索引，不是投稿就绪参考文献。新增本轮实际打开的官方入口： https://beui.dev/llms.txt （组件索引和安装工作流）； https://gravity-ui.com/libraries/icons （图标包、MIT）； https://developer.mozilla.org/en-US/docs/Web/CSS/Reference/Properties/corner-shape （形状属性）； https://agentskills.io/specification （技能格式）。MAUI HybridWebView 链接本轮未成功打开，保留候选入口并在 Phase 0 复核。
