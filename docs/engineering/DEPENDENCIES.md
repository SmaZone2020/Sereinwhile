# 依赖与供应链治理
引入前记录目标、已有替代、许可证、来源、维护状态、目标 SDK、传递依赖、体积、安全风险和撤回方案；对 SDK/包锁定具体可验证版本。禁止依赖 latest 作为生产固定版本。NuGet central package management、npm lockfile 为候选；CI 使用锁定恢复。第三方源码、字体、头像分发独立审核，Apache-2.0 不覆盖第三方素材。

beUI 只允许官方索引列出的组件，其实际依赖不授权其它组件。Gravity UI Icons 唯一图标来源；beUI 内置图标经官方 slot 替换，否则先审批。专业可见 UI 库不得先安装再申请。非 UI 库按普通依赖审查。模型能力以 provider 探测为准，不依靠名称假设。

Skills 同样作为外部输入：读文本与脚本、锁定 commit/hash、许可证、权限、审核人和日期；未审批不执行安装或脚本。`skills-lock.json` 的 null 版本意味着未锁定，不是已安装依赖。更新重新审核，版本冲突以项目硬约束为准。
