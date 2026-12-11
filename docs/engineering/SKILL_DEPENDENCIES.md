# Skill dependencies
`skills-lock.json` 是设计阶段候选登记，不是可直接执行的 lockfile。字段 source、skill、revision、sha256、license、reviewStatus。候选必须在引入前验证名称、路径、版本、许可证与内容，审查脚本及网络/文件访问；审核通过后填写 hash 和版本，再手工批准安装。仅 beUI、Agent Skills 格式等本轮查阅官方入口，其他第三方候选未逐项核验。无权限自动安装。项目 Skill 路由使用本地路径，第三方失效时回退官方文档，不绕过 beUI-only。
