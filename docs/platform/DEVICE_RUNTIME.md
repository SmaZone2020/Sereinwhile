# Device Runtime
独立本地进程/平台宿主模块，不依赖 UI 窗口生命周期；移动按 OS 生命周期。Server 保存 Agent/任务状态，Device 保存本地 grant、文件句柄、凭证及操作记录。设备注册、状态、能力、文件提供器、索引、通知、权限 broker 分离。默认离线/未配对不接受任务；用户主动配对、撤销与暂停。网络传输及本地敏感内容访问须独立授权，默认不上传。

协议基线：认证连接、deviceId、requestId、workspaceId、capability、relative reference、grantVersion、deadline、idempotencyKey；结果含 status、observedVersion、errorCode、auditRef。操作端 A 在应用内远程操作 B 时，请求绑定 B 的应用会话。涉及 AI 时使用 B 的 AI 上下文；涉及本地能力时，B 的 broker 验证设备、任务、当前权限、操作类别、范围、过期、用户暂停。连接丢失或状态未知不重放写操作；只允许安全的读重试。取消与撤销独立于 UI；审计最小化，禁止任意远程 shell 或外部网页调用 native bridge。默认不授予整个磁盘；无隐式信任设备共享。具体传输和配对协议待威胁建模与原型。见[客户端远控决策](../adr/0004-client-remote-control.md)与[Service 出站及 Client 控制边界](../adr/0005-service-egress-and-client-control-boundary.md)。
