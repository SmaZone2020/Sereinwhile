# Workspace system
支持 Local、Server、Managed、Knowledge、Sandbox、Remote、Temporary 七类；每个 workspace 属于 user/agent/device，scope 与用途可查看、编辑、撤销。Windows 用户选择文件夹；系统权限与 Sereinwhile grant 双重检查。Android 使用 URI/SAF，Apple 使用 scoped reference，不以绝对路径抽象所有平台。默认只读且明确选择，写入、索引、监听、同步、删除、分享分别授权；删除/外传需确认。工作区 UI 显示设备、授权、可用性、最近活动；离线显示 unavailable 而非空目录。

`IWorkspaceProvider` 的候选契约：GetCapabilities, List, OpenRead, Write, Stat；引用是 workspaceId + provider-scoped relative reference，写入携带 expected version；不可操作未选范围。用户撤销时取消后续访问、清理索引和缓存，不能保证撤回已外传文件，事前明确。符号链接/junction/reparse point 默认拒绝跨界；由实际执行侧做可信路径/句柄与权限验证，避免仅字符串前缀；文件锁、并发变更、配额、断网显式错误。高风险写操作默认预览/确认；禁止自主批量删除及无关文件访问。

文件索引 opt-in，限制类型、大小、目录范围；跳过密钥和私密目录，解析结果为不可信数据；向量/摘要需同一授权和删除传播。事件 watch 去抖合并、以版本/内容哈希去重，文件变化是观察而非自动工作授权；溢出后在已授权目录内重建索引，离线不造事件。Living Projects 关联 workspace reference 而非复制所有数据。P0 文件树、预览、上传下载、读写与权限；P1 diff/历史、索引、watch；P2 图谱、同步、快照。实现需先验收隔离和撤销。
