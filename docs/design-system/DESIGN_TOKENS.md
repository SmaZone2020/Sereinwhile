# Design tokens and superellipse
品牌基线：Digital Humanism，安静、自然、理性、克制；Lvy Ma 头像与产品 Logo 分离。候选主题：moss #78966B、forest #151D19、warm #F6F7F2、sage #B6C9A5、gold #C9A76C。正文、状态、焦点、边界使用语义 token，不直接使用色值；对比度实测后确定。

形状：超椭圆满足 |x/a|^n+|y/b|^n=1，n=4 是典型 squircle 参数示例，不保证 CSS 曲线与此等式完全相同。以 beUI 官方 token/扩展接口表达连续曲率；支持 `corner-shape: squircle` 的环境才启用，经 `@supports` 检测；普通圆角为兼容降级。SVG 自绘和组件内部改造须先批准。不强迫表格、文件树、编辑器变成卡片。

| Token | 建议值 |
|---|---|
| radius small / control / input | 8 / 12 / 14 px |
| radius message / card / surface / dialog / sheet | 18 / 20 / 24 / 28 / 32 px |
| space | 4, 8, 12, 16, 20, 24, 32 px |
| motion fast / normal / slow | 120 / 180 / 280 ms |
| icons small / regular / nav / large | 12 / 16 / 20 / 24 px |

上述是建议初值，主题和平台测试前不作为实测保证。减少动画时取消非必要位移/循环；真实状态变化才触发认知动画。色彩不能成为唯一状态信号。配置见 `config/design-tokens.json`。禁止业务页面随意发明 token。

参考 https://developer.mozilla.org/en-US/docs/Web/CSS/Reference/Properties/corner-shape （本轮已打开）。
