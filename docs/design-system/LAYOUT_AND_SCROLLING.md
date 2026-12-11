# Layout, scrolling and overlays
App root 有明确可用高度；纵向 Flex 剩余区域 min-height:0，横向主区 min-width:0，Grid 弹性列考虑 minmax(0,1fr)。这些是布局规则，不授权绘制组件。页面层定义 padding，内部按内容用 gap，避免重复。滚动仅由声明的 region 拥有：Desktop title/sidebar/main/inspector/status 中 sidebar/main/inspector 可独立滚动；Mobile 页面主区 + 必要嵌套内容局部滚动，底栏和 composer 不遮挡。长 URL、代码、表格按语义 wrap 或局部滚动。聊天只在用户靠近底部或主动发送时跟随流式内容；阅读历史保持锚点，新消息给非抢焦点提示。

Overlay 通过官方组件 Portal/层级机制；焦点恢复、Escape、点击外部、键盘导航、屏幕阅读器、视口约束均需测试。禁止任意 z-index 叠加。多窗口/MAUI 平台 capability 单独处理。Desktop/Mobile UI 共享业务 hook 而非页面布局；状态不因视图切换重置。
