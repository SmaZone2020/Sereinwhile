# Workspace system
支持 Local、Server、Managed、Knowledge、Sandbox、Remote、Temporary 七类；每个 workspace 属于 user/agent/device，scope 与用途可查看、编辑、撤销。Windows 用户选择文件夹；系统权限与 Sereinwhile grant 双重检查。Android 使用 URI/SAF，Apple 使用 scoped reference，不以绝对路径抽象所有平台。默认只读且明确选择，写入、索引、监听、同步、删除、分享分别授权；删除/外传需确认。工作区 UI 显示设备、授权、可用性、最近活动；离线显示 unavailable 而非空目录。

`IWorkspaceProvider` 的候选契约：GetCapabilities, List, OpenRead, Write, Stat；引用是 workspaceId + provider-scoped relative reference，写入携带 expected version；不可操作未选范围。用户撤销时取消后续访问、清理索引和缓存，不能保证撤回已外传文件，事前明确。符号链接/junction/reparse point 默认拒绝跨界；由实际执行侧做可信路径/句柄与权限验证，避免仅字符串前缀；文件锁、并发变更、配额、断网显式错误。高风险写操作默认预览/确认；禁止自主批量删除及无关文件访问。

文件索引 opt-in，限制类型、大小、目录范围；跳过密钥和私密目录，解析结果为不可信数据；向量/摘要需同一授权和删除传播。事件 watch 去抖合并、以版本/内容哈希去重，文件变化是观察而非自动工作授权；溢出后在已授权目录内重建索引，离线不造事件。Living Projects 关联 workspace reference 而非复制所有数据。P0 文件树、预览、上传下载、读写与权限；P1 diff/历史、索引、watch；P2 图谱、同步、快照。实现需先验收隔离和撤销。

## SW-0072 Host 侧工作区实现注记

本轮在不引入 Device Runtime 配对/远程桥接的前提下，为 Host 侧本地工作区实现最小可用纵向切片：owner 认证的 `/api/workspace/roots` 注册显式绝对目录根（拒绝文件系统根、缺失目录、链接/重解析点根、含控制字符/非法 id），并支持有界前缀/操作（Read/Write/Execute）、锁定/离线状态、乐观版本、撤销与审计；owner/Agent 认证的 `/api/agents/{agentId}/workspace/grants` 只能收窄根目录前缀/操作，支持可选 ≤365 天过期、版本化撤销与审计。所有操作经 `WorkspaceRuntime` 授权（owner/Agent/workspace/前缀/操作/过期/撤销/状态/词法规范化，拒绝绝对路径/穿越/反斜杠/冒号/NUL/控制字符），并在实际打开与原子重命名前重新解析路径、逐段拒绝符号链接/junction/重解析点；工作目录/读写根严格在已注册根内。读取仅允许 ≤64 KiB UTF-8 文本（拒绝二进制/超限/密钥类文件名如 `.env*`、密钥/证书、`.git`、`.ssh`、`id_*`），写入采用同目录临时文件+原子替换且覆盖必须匹配现有 `expectedSha256`，列表有界/排序/跳过密钥与链接，状态返回类型/大小/SHA-256。Execute 为真实授权决策路径 + Host 严格配置的命名白名单命令目录（`SEREINWHILE_WORKSPACE_COMMANDS_FILE`：绝对可执行文件、固定参数、精确请求参数白名单、1–30 秒超时、256–65536 字节输出上限、无 shell、清理环境、cwd 位于授权根且重检链接）；未配置时经真实授权后失败关闭 `WorkspaceExecutionUnavailable`，从不运行任意 shell。每个操作以必需审计行开始（不可用 503 且无文件副作用），审计只含动作/结果/相对路径/grant id，不含绝对根路径或内容。残余限制：路径重检并非 OS 句柄相对无竞争原语；无删除/重命名/目录创建/二进制/流式上传；离线/锁定仅本地根状态，不含设备同步/远程提供器。UI 与 API/DB 契约详见 API_CONTRACT、DATABASE_SCHEMA、WEB_CLIENT 与 `tests/contracts/SW-0072/README.md`。

v0.1 Web-first 注记（SW-0073）：当前仅提供 Host 同源 Web UI 的根目录/授权管理与浏览器内文件操作；原生 OS 文件夹选择器、Android SAF URI、Apple scoped URL/bookmark、本地设备 provider、文件监听/同步以及原生桥权限撤销流程均未实现/Not Run，不应从 Web 验证推断原生工作区能力。
