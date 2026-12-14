# ADR-0007 · 模型执行的持久预算账本

2026-12-12 · SW-0031 · MVP 纵切

## 问题

SW-0009 的能力授权与硬预算状态在进程内。SW-0031 要求同时满足：并发请求不能超额预留；进程或数据库重启后不能恢复成全额预算；只有已验证的 provider usage 才能结算；可能已到达 provider 但 usage 缺失或连接结果不明的操作必须保留在飞状态。若每次执行都新建内存策略，重启后预算会回到全额，无法满足。

## 选择

1. 保留 SW-0009 的授权、票据、`Reserve`、`BeginExecution` 与 `Settle` 语义。只增加可选的持久账本恢复/检查点数据（`BudgetLedgerState` 等）和受验证的恢复构造，不改变既有内存构造或测试行为。
2. 在 ADR-0006 的同一 PostgreSQL 库新增 `budget_partition` 与 `budget_reservation`，由 `Sereinwhile.Persistence.ExecutionLedgerStore` 拥有，迁移由 Persistence 负责。预算分配仍来自 `agent_budget_allocation`。
3. 预留在一个事务内先锁 `agent_instance`（`FOR UPDATE`），再创建/锁 partition（`FOR UPDATE`），提交分区计数与新预留。结算在同一事务先锁 partition、再锁 reservation，幂等写入实际用量。provider 调用发生在事务之外。
4. 结算只接受已验证的 prompt/completion/total usage。完整且已验证的 provider 流结束后，执行服务先在独立事务写入 `budget_usage_receipt`（只含 token 数与实际单位，不含 prompt、响应体或凭据），再读取该回执并在另一事务结算。缺失、非法或超过预留上界的用量不结算，保留 in-flight 预留，不释放预算。重启后恢复结算只读取该持久回执，不接受调用方构造的 usage；没有回执时返回类型化 `UsageReceiptMissing` 并保留在飞预留。回执使用预留的原始价格快照重算实际单位，防止后续价格变更重定价。
5. provider 端点、模型、密钥名与整数价格来自受信任 host 配置，不由 chat 输入决定；不硬编码生产价格；没有有效价格不执行。凭据值只在 `Authorization` 头发送，不进入 prompt、日志、导出或普通数据库记录。

## 备选与代价

- 将 SW-0009 全面改为异步持久策略：会重写同步公开契约和大量既有测试；当前纵切不需要。
- 内存策略与第二个持久账本并行双写：存在不一致与重复结算风险，拒绝。
- 仅进程内账本：无法满足重启有界，拒绝。
- 多节点/消息队列协调：当前没有需求；行锁只保证单库并发，不声称跨库或跨节点。

## 后果

- 新增三张表、一个持久适配器和一个 OpenAI-compatible 流式适配器；重启加载已结算与已预留计数，不重建全额。
- 完整流结束后先持久化回执，再结算；结算失败或进程中断后，恢复只能依据回执结清，缺少回执则继续保留在飞预留。
- in-flight/模糊结果需要人工对账；不会自动释放。
- 未实现重试、限流、工具调用、Host 组合、UI、调度器或 outbox。
- 回滚：停止模型执行，确认没有必须对账的 in-flight 预留，依次回滚 `AddProviderUsageReceipt` 与 `AddExecutionLedger`，或删除三张账本表；控制平面表不变。若仍有在飞预留，删除账本表会不安全地释放预算。

## 证据与回滚

[tests/contracts/SW-0031](../../tests/contracts/SW-0031/README.md) 的隔离 PostgreSQL 夹具验证迁移、并发预留上界、回执幂等/冲突、缺失/非法 usage 保留、缺少回执恢复拒绝、HTTP 500/401、超时、取消、真实重启后仅凭持久回执恢复结算、原始价格快照与凭据扫描。SW-0009 六组策略回归与 SW-0013 控制平面夹具在同一迁移上仍通过。回滚步骤如上；不得在未对账的在飞预留下删除账本。
