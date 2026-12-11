# ADR-0003 · v0.3 工程治理、平台与界面约束
日期：2026-12-11。Accepted（方向）；具体实现待验证。本文覆盖旧 ADR 中同主题的旧选项。

用户接受 Q01–Q27 推荐方案：不限制文档数量、RFC/ADR/契约/实验并用；内部文档中文，公开 README 双语，Prompt 英文运行+中文对照；独立 Prompt 版本、哈希、测试、回滚；模块化单体+选择性 DDD/Vertical Slice；严格英文代码、质量门禁、软复杂度限制；Conventional Commits+Scope+任务编号、原子本地提交，推送/Tag/Release 额外授权；短分支；SemVer；TODO 任务依赖与验收证据；Desktop/Mobile 独立设计；全层测试和分模块覆盖；正式引用及 BibTeX；Apache-2.0；成熟跨平台认知平台，Web/Windows/Android 优先，macOS/iOS 后续。

后续明确要求：beUI 唯一组件源、未经用户事前批准不得自绘/引入可见组件，CSS/Tailwind 仅结构布局与授权 token；思源宋体标题、vivo Sans 主体、Gravity UI Icons 唯一图标源、超椭圆、禁止默认副标题。后续建议纳入基线：独立 Device Runtime、Workspace、Native Bridge、自绘标题栏技术 Spike、Skill Routing 与 Skill Studio。

审批规则：技术 Spike 许可不等于自绘控件许可；Monaco、React Flow、Cytoscape、ECharts、TipTap、自绘窗口按钮、SVG 形状、beUI 内部改造都不是已批准例外。使用官方组件仍需确认自带其他图标的替换能力。用户未确认具体例外时不实现该控件。

待验证：平台 API/SDK/包版本、字体与头像分发许可、专业组件例外、第三方 Skill 审核、数据库事务和模型能力、认知参数与实验。无实现或发布行为发生。
