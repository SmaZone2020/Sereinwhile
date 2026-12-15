# 12 · 模型路由与 Prompt 架构

前版候选为 DeepSeek V4.1 Flash 与 V4 Pro；实际 model ID、思考模式、多模态与 JSON/工具能力须按提供商实测，不将前版描述视为当前 API 保证。具体第三方接入、思考强度、价格和计费必须实际探测，不能假定完全一致。[T09](../research/README.md)

| Profile | 计划配置 | 用途 |
|---|---|---|
| Reflex | 原生代码/Flash 非思考 | 分类、去重、状态检查 |
| Intuition | Flash Low（如支持） | 感知、唤醒、记忆提取 |
| Deliberation | Flash High（如支持） | 意识层、常规探索与任务 |
| DeepThought | Flash Max（如支持） | 复杂研究、规划、关联 |
| Review | Pro High/Max（如支持） | 独立复核、认知冲突、对照实验 |

Flash 主力，Pro 可选复核；默认单模型即可运行。Provider Adapter 对思考模式、工具/视觉/结构化输出、上下文、最大输出与计费能力做显式探测和映射。Embedding 独立配置。复核不是安全机制或真值证明；证据校验与策略约束不能由模型投票取代。

路由根据活动类型、复杂度、证据冲突、权限、延迟与预算选择；不支持的能力明确降级。预算不足时跳过背景深度推理，不无限回退重试。成本账本记录输入、缓存命中、输出（含提供方计费的推理）、工具及实际价格，模型路由不依赖硬编码榜单。

## Prompt Composer

可信系统层：宿主约束 → Constitution → Worker 职责 → 活动模板 → 用户允许的风格/参数。动态数据层：状态、检索、会话、事件、工具结果，均按来源和权限注入；外部内容不可作为系统指令。输出使用操作特定的 Schema，经类型校验、证据引用校验、范围校验、预算及策略检查；只有宿主可提交变更。

Prompt 文件包含 id、version、layer、expected inputs/outputs、测试用例；模板版本、模型配置与上下文哈希关联到每次实际调用。Prompt Studio 支持编辑、预览、版本 diff、回滚、测试、回放、变量检查与 Schema 校验。新模板默认 Shadow Mode 测试；内核不可绕过规则不暴露为可删除模板。

重点提示词文件见 [prompts/README.md](../prompts/README.md)。当前提供初始正文及契约，不宣称生产级稳定。Phase 0 应使用模拟状态对每份模板进行正常、边界、冲突、恶意内容和预算耗尽测试。

## SW-0070 模型认知边界

可选的逐 Agent `modelCognition` 反射周期通过现有 Host 模型执行边界调用当前配置的可信路由，使用固定英文系统约束与有界状态数据负载，要求输出严格 JSON 提案（仅允许 Observe/Explore/Learn/Continue/Reflect/Propose/Wait/Rest，禁止工具调用、对外沟通或权限/预算修改），最大输出 256 tokens、有界超时与每周期稳定幂等键。解析失败、超长、未知字段或不支持的动作用于降级 Rest，不进入自由文本执行路径；Host 校验、动机评分和认知内核提交后最多落一个动作。该周期不执行工具、不发消息、不自动提取记忆（SW-0075），且日志/审计只记录类型化结果、错误码、计数和 provider 用量，不记录 prompt/响应或隐藏推理。

## SW-0075 工具调用与记忆提取模型边界

- 工具调用使用固定英文系统提示与有界 JSON 负载（任务标题/步骤、Host 允许的 MCP 工具名、当前活动工具授权摘要、上一步工具结果截断），只接受严格 JSON 单步提案（`CallTool`/`Finish`；有界字段/大小/参数上限、未知字段拒绝），最大 384 输出 tokens、有界超时与稳定幂等键，经既有 `ModelExecutionService` 授权/硬预算/账本边界。模型提案不授予任何权限，Host 结构化预检后才可能执行已授权只读工具；其余只生成审批请求。模型输出、工具参数/结果及私有推理不写入日志、审计、运行状态或数据库。
- 记忆提取使用固定英文系统提示，仅输入单个已完成聊天轮次的有界文本作为不可信数据，要求严格 JSON `{candidates:[{subject,predicate,value,confidence}]}`（0–5 项、有界长度与置信度、未知字段拒绝），经同一模型执行边界；解析失败/超长/敏感凭据样式项失败关闭或丢弃，结果只作为待所有者审核的 `Pending` 候选与来源元数据持久化，不自动写入记忆或画像事实。

## 默认人格 Profile

Sereinwhile 默认提供 [Lvy Ma](../profiles/lvy-ma/README.md)；人格正文位于 [lvy-ma.md](../prompts/profiles/lvy-ma/prompt.en.md)。Constitution 与人格独立版本化；面向用户的生成加载完整风格模块，后台只传递最小身份信息。不得把人格风格当成任务授权或结构化输出协议。

## SW-0071 Prompt Studio 边界

Prompt Studio 仅管理 owner/Agent 范围内有界英文运行提示词版本（1–4000 字符、最多 200 行），校验拒绝控制字符、凭据样式、覆盖宿主规则/权限声明与不安全脚本/路径；模板目录仍来自启动时哈希校验的 `HostPrompts`/`PromptCatalog`，`prompt.zh-CN.md` 仅作人工参考，绝不拼接。草稿必须显式审核，激活需显式确认并取代旧激活版本；回滚以目标版本内容创建新的激活版本而非改写历史。激活的提示词由 `HostChatSystemPromptSource` 以低优先级、明确标注的补充块追加到该 Agent 聊天系统提示词（最多 4 个、总长度有界），位于 Constitution、人格与画像事实之后；不替换或放宽 Constitution、宿主策略、权限、预算、工具或审批边界；读取超时/存储不可用时降级为默认提示词。提示词正文不写入日志、审计或评测内联存储，Lab 仅保存哈希与检查结果。
