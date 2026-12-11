# Visual acceptance
UI 任务交付真实截图和交互记录，不得以 mockup 或编译代替。Playwright Web 端测试候选，MAUI 原生测试分开；对比截图须固定字体、数据、主题、视口、动画状态和版本。截图中不能出现私人数据。图像差异是提示，人工仍审查对齐、层次、密度、冗余副标题和组件来源。

| Profile | CSS viewport |
|---|---|
| Small mobile | 320×640 |
| Standard mobile | 390×844 |
| Large mobile | 430×932 |
| Tablet | 768×1024 |
| Compact desktop | 1024×768 |
| Laptop | 1366×768 |
| Desktop | 1440×900, 1920×1080 |
| Wide | 2560×1440, 3440×1440 |

每个改动至少覆盖相关标准与窄尺寸、明暗、长/空/错误/loading、真实交互；发布前全矩阵。Native Windows DPI 100/125/150/200%，多显示器、拖动、Snap、最大化/还原；Android/iOS 键盘、安全区、旋转、返回；WebView2/Android WebView/WKWebView 分别记录。WCAG 2.2 AA 为目标（对比、焦点、可访问名称、reflow、减少动画）；专业二维内容可局部滚动。未经实测记 Not Run，不能 Done。验收报告记录 screenshots、viewport、locale、theme、browser/runtime、checks、failures。
