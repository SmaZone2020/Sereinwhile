# Architecture boundaries — 中文参考
英文 SKILL.md 是规范。先读 AGENTS 和 [领域规范](../../../docs/03-system-architecture.md)，定位 TODO 任务。

核对聚合所有权、依赖、命令与事件；禁止循环依赖和客户端持有认知权威状态。 使用授权本地或合成夹具验证正反例，记录命令、结果与未运行项。禁止绕过项目硬约束，不得将 Skill 当作授权。更新文档、TODO，满足 Git 门禁后本地提交；缺少证据时报告阻塞。
