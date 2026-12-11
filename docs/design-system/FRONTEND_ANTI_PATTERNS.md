# Frontend anti-patterns
以下规则针对生成式前端常见风险，是项目约束与审查清单，不是某模型缺陷率统计。必要例外须有实际功能理由；组件来源例外必须事前审批。

| ID | 禁止反模式 | 正确处理 |
|---|---|---|
| L01–L03 | 万物皆卡片、卡片套卡片、父子重复 padding | 独立语义才使用 beUI 卡片；页面边距/容器内距/gap 分责 |
| L04–L06 | 宣传网站 Hero、等权指标卡、滥用 Bento | 真实任务主次，工作空间优先 |
| L07–L09 | 万物居中、统一 max-width、页面各自 App Shell | 阅读可限宽，专业工作区充满；统一结构 |
| C01–C04 | absolute 拼布局、固定宽高、缺 min-w-0/min-h-0 | 正常文档流、Flex/Grid、最小尺寸及收缩策略 |
| C05–C09 | 100vw/100vh 滥用、flex-1 无计划、图标被压缩、Grid 溢出 | width:100% / 动态视口实测 / minmax(0,1fr) / 固有尺寸 |
| C10–C14 | 负 margin、!important、overflow-hidden 掩盖错误、z-index 99999、硬编码 calc 高度 | 修根因、统一层级 token、父级分配空间 |
| C15–C18 | JS 算普通位置、无意义 DOM、重复布局、只测一个窗口 | CSS 布局原语、复用 Shell、多尺寸测试 |
| S01–S05 | 全应用滚动、层层滚动、意外横滚、内外争抢、sticky 错归属 | 每区域显式 scroll owner，独立必要滚动 |
| S06–S10 | 底栏挡内容、弹窗越界、浮层裁剪、缩窗重叠、侧栏争宽 | 正常流/官方 Portal、视口约束、折叠优先级 |
| M01–M06 | 压缩桌面、抽屉假适配、多列卡、无 safe area、键盘遮挡、底栏遮挡 | 独立移动流程、键盘/视口实测 |
| M07–M12 | Hover 必须、触控过小、桌面 Dialog 硬塞、强横屏、层级过深、手势唯一 | 可发现触控替代、beUI 适配组件 |
| V01–V06 | 每层边框阴影、滥用渐变毛玻璃、随机圆角、过大圆角 | 语义层级、统一超椭圆 token |
| V07–V15 | 全加粗、小灰字、Badge 泛滥、标题装饰图标、全大写、过多色彩、无焦点、机械对称、每处动画 | 字体层级、对比、主任务、节制动效 |
| T01–T10 | 默认副标题、eyebrow、重复标题、卡片描述、营销文案、自解释、双语重复、重复状态、Prompt 文案泄漏、欢迎语 | 删除无信息增量内容；必要帮助/错误/风险保留 |
| A01–A06 | 聊天整体滚动、输入框漂移、强制滚底、表格/代码撑宽、工具卡无限展开 | 消息列表滚动、composer 稳定、尊重阅读位置、局部滚动 |
| A07–A14 | 巨大气泡、状态抖动、长内容卡顿、输入失焦、IME 误发送、主动消息抢焦点、后台污染聊天、假活动 | 真实数据、稳定状态、按需虚拟化、IME 检测、Journal 分离 |
| W01–W05 | drag 覆盖按钮、重复标题栏留白、最大化边界异常、DPI 错位、按钮无反馈 | native 验证、drag/no-drag、状态同步 |
| W06–W10 | 原生/自绘冲突、窄窗重叠、浮层干扰窗口、Web 显示窗口按钮、页面各自标题栏 | capability-gated 全局 Shell，原生回退 |
| P01–P04 | CSS 自绘、组件混库、猜 API、其它图标库 | beUI Only、Gravity Icons、事前例外审批 |

检查时不要靠 `overflow-hidden` 遮住问题。测试空/单条/大量、超长中英文/路径/URL/表格/代码、断网、权限不足、流式更新、字体缩放和动态 resize。不要截图仅展示理想假数据；测试 fixture 必须标明。相关参考： https://developer.chrome.com/docs/modern-web-guidance/guides ; https://vercel.com/design/guidelines ; https://www.w3.org/WAI/WCAG22/Understanding/reflow ; https://developer.mozilla.org/en-US/docs/Web/CSS/Guides/Display/Flow_layout_and_overflow （参考入口，未逐条重新核验）。
