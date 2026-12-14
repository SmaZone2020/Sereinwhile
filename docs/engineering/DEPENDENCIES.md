# 依赖与供应链治理
引入前记录目标、已有替代、许可证、来源、维护状态、目标 SDK、传递依赖、体积、安全风险和撤回方案；对 SDK/包锁定具体可验证版本。禁止依赖 latest 作为生产固定版本。NuGet central package management、npm lockfile 为候选；CI 使用锁定恢复。第三方源码、字体、头像分发独立审核，Apache-2.0 不覆盖第三方素材。

beUI 只允许官方索引列出的组件，其实际依赖不授权其它组件。Gravity UI Icons 唯一图标来源；beUI 内置图标经官方 slot 替换，否则先审批。专业可见 UI 库不得先安装再申请。非 UI 库按普通依赖审查。模型能力以 provider 探测为准，不依靠名称假设。

Skills 同样作为外部输入：读文本与脚本、锁定 commit/hash、许可证、权限、审核人和日期；未审批不执行安装或脚本。`skills-lock.json` 的 null 版本意味着未锁定，不是已安装依赖。更新重新审核，版本冲突以项目硬约束为准。

## Reviewed .NET packages — SW-0013 control-plane slice

Reviewed 2026-12-12 from nuget.org for `net10.0`. Versions are pinned directly in
the project files; central package management is not enabled. No UI component,
model SDK or unrelated package was added.

| Package | Version | License | Scope | Purpose and withdrawal |
|---|---|---|---|---|
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.4 | PostgreSQL | runtime | ADR-0006 EF Core PostgreSQL adapter. Remove the project reference and migration if the adapter is replaced. |
| Microsoft.EntityFrameworkCore | 10.0.16 | MIT | runtime | ORM used by the persistence adapter. |
| Microsoft.EntityFrameworkCore.Relational | 10.0.16 | MIT | runtime | Pins the relational assembly above the provider's `[10.0.15, 11.0.0)` floor so the adapter and consumers resolve one version. |
| Microsoft.EntityFrameworkCore.Design | 10.0.16 | MIT | design-time only (`PrivateAssets="all"`) | Migration scaffolding only; not a runtime or transitive consumer dependency. |
| Npgsql | 10.0.4 | PostgreSQL | test runtime | Direct fixture dependency for the raw `to_jsonb` secret scan; the provider already requires this version. |
| dotnet-ef | 10.0.16 | MIT | repository-local tool | Migration scaffolding only; pinned in [`.config/dotnet-tools.json`](../../.config/dotnet-tools.json). Remove the manifest entry if migrations are no longer authored here. |

The globally installed `dotnet-ef` is 10.0.10 while the runtime EF Core packages are
10.0.16. The global tool is deliberately left unchanged. The repository-local
manifest pins `dotnet-ef` 10.0.16; run `dotnet tool restore` before regenerating a
migration. Building and running the slice applies the checked-in migration through
`MigrateAsync` and does not require the tool. The provider declares
`Microsoft.EntityFrameworkCore >= 10.0.15 < 11.0.0` and `Npgsql 10.0.4`; the explicit
EF Core 10.0.16 references keep the resolved graph consistent.

## Reviewed .NET packages — SW-0031 provider slice

Reviewed 2026-12-12 for `net10.0`. The provider adapter and execution service add
**no package**. `Sereinwhile.ModelProvider` uses only the BCL
`System.Net.Http`, `System.Text.Json` and async iterators; it adds no channel,
retry, resilience or model SDK package. The disposable PostgreSQL fixture reuses
the already reviewed `Npgsql 10.0.4`; it adds no EF Core provider. The
`ExecutionLedgerStore` reuses the existing EF Core
10.0.16/Npgsql 10.0.4 graph from `Sereinwhile.Persistence` for the partition,
reservation and provider-validated usage receipt tables. NuGet
`--vulnerable --include-transitive` checks reported no vulnerable package for
Policy, ControlPlane, ModelProvider, Persistence or the SW-0031 fixture on
2026-12-12. A model SDK is not added; the compatible HTTP contract is implemented
directly and can be replaced behind `IModelProvider` if a reviewed SDK becomes
necessary.
