# Skill authoring
遵循 https://agentskills.io/specification：目录名与 `name` 一致、小写连字符、`description` 描述用途与触发条件。英文 SKILL.md 为执行说明，SKILL.zh-CN.md 是中文参考；每个 Skill 给出输入、步骤、禁止项及交付证据。复杂细节通过相对路径引用规范，避免复制整份文档。项目开发 Skill 与产品用户 Skill 分开存储，不能继承开发权限。版本变更需审查并通过触发与误触发测试；禁止在 Skill 中嵌入密钥、授权绕过或任意下载执行命令。
