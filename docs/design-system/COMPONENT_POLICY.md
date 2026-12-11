# BeUI Only — 强制组件来源政策
唯一默认授权来源 https://beui.dev/llms.txt。每次实现 UI 前先查索引，阅读对应官方 Markdown 与安装说明，记录实际 slug/variant/exports/来源 URL、获取日期、源码 hash 与许可证。beUI 是源码 Registry，shadcn CLI 是安装工具，并非允许 shadcn 任意组件库。不得假设组件存在。

允许：组合官方组件、使用官方 Props/slot/主题变量；语义化内容 HTML；Flex/Grid/gap、响应式布局、滚动、已批准全局 token。禁止：用 HTML/CSS/Tailwind/SVG/React 自绘按钮、卡片、输入、下拉、弹窗、窗口控件、其它可见组件；擅改组件内部视觉或交互；通过 wrapper、第三方库、复制其它模板规避。OS 原生选择器由系统提供，不属于自绘。外部内容渲染也不得获得 Native Bridge。

缺失组件流程：检索 → 尝试官方组合 → 记录缺口及 Desktop/Mobile 行为、替代、风险、依赖、截图计划 → 停止该组件 → 询问用户 → 明确批准后记录 exception ID 与范围才可设计、实现。沉默、旧候选清单、原型需求均非授权。未批准则调整页面或保持待决。其它独立工作可继续。

`config/component-registry.json` 为来源登记；`config/component-exceptions.json` 初始为空。未来 AST 检查禁止非白名单 UI imports、业务源码的原生交互标签（必要语义内容需区分）；内部 vendored 源码单独审查。对 className 自绘、视觉 Wrapper 必须人工 review，静态检查不能保证全部识别。不得为了超椭圆或替换图标绕过审批。
