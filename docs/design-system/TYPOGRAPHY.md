# Typography
标题使用 Source Han Serif SC（思源宋体）；正文、导航、按钮、列表、文件树、输入、提示使用 vivo Sans；代码等宽字体待定，临时系统 monospace fallback。页面/章节/对话框真正语义标题使用宋体，不将所有行标签设为标题。不要添加英文装饰性标题。字号是候选：Desktop page 24、Mobile 22；section 18；body 14/15；caption 12；display 32/28 仅必要场景。用户字体缩放时不截断关键信息。

全局 token `--font-heading`, `--font-body`, `--font-mono`，通过官方主题能力绑定。禁止业务级 font-family。字体加载失败使用声明的系统 serif/sans-serif fallback，不假称 vivo Sans 已加载。思源宋体 OFL 1.1 许可参考 https://github.com/adobe-fonts/source-han-serif；vivo Sans 软件嵌入、Web 字体转换、仓库再分发需核验。包内无字体二进制。字体版权、subset 与性能测试完成前不分发。
