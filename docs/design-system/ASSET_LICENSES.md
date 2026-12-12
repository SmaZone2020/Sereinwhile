# 字体与头像素材许可审查

日期：2026-12-12。任务：SW-0004。状态：决策已记录。Source Han Serif 可在满足 SIL OFL 1.1 条件时分发；vivo Sans 字体二进制与头像公开仍未清权。当前包内无字体二进制。本文记录工程与许可事实，不替代许可原文。

## 决策摘要

| 素材 | 当前使用 | 决策 | 未关闭的发布门禁 |
|---|---|---|---|
| Source Han Serif SC（思源宋体） | 设计规范指定为语义标题字体族；当前无字体二进制、无 `@font-face` 文件 | 保留字体族引用。OFL 1.1 允许在满足原文条件时使用、修改、嵌入、捆绑和再分发；Source Han Serif 可在 OFL 合规条件下分发。当前包内无字体二进制。分发时保留版权与许可文本，并遵守 Reserved Font Name 条款。 | 无额外许可审批门禁；满足 OFL 条件即可分发。 |
| vivo Sans | 设计规范指定为正文等字体族；`src/Sereinwhile.Web/style.css` 仅引用 `"vivo Sans"` 字体族名 | 不打包、不转换、不 subset、不嵌入、不再分发字体二进制。官方开发者文章仅说明可商业使用，未提供包级字体二进制、Web 字体转换、subset、仓库再分发或嵌入条款。 | 归档并审查确切包级许可/条款前，不得分发；不得声称已清权。 |
| Lvy Ma 头像（`profiles/lvy-ma/avatar.jpg`） | 用户提供的私有设计评审资产 | 仅用于私有设计评审。版权持有人和再分发许可未核实；在取得许可或替换前不得公开发布。 | 公开使用前取得书面许可或替换为已清权资产。 |

## 证据

### Source Han Serif

- 上游仓库及 `LICENSE.txt`：<https://github.com/adobe-fonts/source-han-serif/blob/master/LICENSE.txt>。
- 许可：SIL Open Font License 1.1。许可条件、保留名称和终止条款均以上游 `LICENSE.txt` 原文为准。
- 2026-12-12 核验记录：`LICENSE.txt` 位于 Adobe 官方仓库；许可允许在满足条件时使用、修改、嵌入、捆绑和再分发；版权声明列出 Reserved Font Name（本次记录为 “Source” 与 “Source Han”，以原文为准）。任何修改版必须按原文 Reserved Font Name 条款处理。Source Han Serif 可在 OFL 合规条件下分发；当前包内无字体二进制。
- SIL 官方 FAQ：<https://openfontlicense.org/ofl-faq/>。其中关于嵌入、捆绑、Web 字体、格式转换和修改的说明不能替代许可原文；具体发布前按对应条目复核。
- 本仓库未跟踪 `.woff`、`.woff2`、`.ttf`、`.otf` 或 `.eot` 文件，也没有字体 `@font-face` 资源。

### vivo Sans

- vivo 官方开发者文章：<https://developers.vivo.com/doc/d/314fa33cbaec4a93be351cd44757d9d9>。
- 2026-12-12 核验记录：可访问说明允许商业使用；该说明未确立字体二进制随包分发、Web 字体转换、subset、仓库再分发或嵌入的包级条款。
- 因此当前只保留字体族名引用。CSS 中的 `font-family: "vivo Sans"` 不构成字体文件分发。
- 发布前必须归档并审查确切的软件包许可/条款；在此之前不得把 vivo Sans 二进制加入仓库、安装包、网页字体或演示材料。

### Lvy Ma 头像

- 文件：`profiles/lvy-ma/avatar.jpg`，用户提供。
- 2026-12-12 核验：未发现版权持有人或再分发许可记录。该文件仅供私有设计评审；公开再分发权未核实。
- 在取得许可或替换前，不得在公开仓库、网站、应用商店、演示、社交媒体或发布包中发布。
- 头像与产品 Logo 分离；头像不是身份认证凭证或智能体真实外貌。

## 仓库事实与复查命令

2026-12-12 检查：

```powershell
git ls-files | Select-String -Pattern 'avatar|font|woff|ttf|otf|eot'
```

结果仅列出 `profiles/lvy-ma/avatar.jpg`；没有字体二进制。`src/Sereinwhile.Web/style.css` 仅设置 `font-family: "vivo Sans"`；未发现字体 `@font-face` 或打包字体资源。发布前应重新执行该命令并复核新增资源。

外部链接复查（2026-12-12，本环境）：

- OFL FAQ：HTTP 200，正文可读取；已从一手来源核验。
- Adobe 官方仓库/许可：已从一手来源核验，确认 SIL OFL 1.1 与 Reserved Font Name 条款；本环境直接使用 PowerShell `curl` 访问 GitHub 返回 HTTP 000。
- 官方 vivo 页面：HTTP 200，但正文不可读；官方索引来源证据说明允许商业使用，包级具体权利仍未核验。

## 发布门禁与回滚

- Source Han Serif 新增、嵌入、转换、subset、修改或再分发时，核对并遵守 OFL 原文条件，保留版权与许可文本并执行 Reserved Font Name 条款；未清权的 vivo Sans 字体或头像资源不得进入公开构建。
- Source Han Serif 分发时，发布包必须包含适用的版权和许可文本；修改版、重命名版和 subset 遵守 Reserved Font Name 条款。
- vivo Sans 在包级条款归档和审查前保持“不打包、不转换、不再分发”；不得声称二进制分发已获许可。
- 头像保持私有设计评审状态；公开前取得书面许可或替换。
- 若后续决定不使用某字体族，回滚方式是移除规范、CSS 引用和对应 token。

## 相关文档

- [排版规范](TYPOGRAPHY.md)
- [Lvy Ma Profile](../../profiles/lvy-ma/README.md)
- [NOTICE](../../NOTICE.md)
- [第三方依赖政策](../engineering/DEPENDENCIES.md)
