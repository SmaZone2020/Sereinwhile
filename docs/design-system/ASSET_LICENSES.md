# 字体与头像素材许可审查

日期：2026-12-15（初版 2026-12-12）。任务：SW-0004 / SW-0074。状态：所有者已确认 vivo Sans 与 Lvy Ma 头像可用于开源仓库及公开发布；当前包内仍无字体二进制，头像为用户提供资产。本文记录工程与许可事实，不替代许可原文。

## 决策摘要

| 素材 | 当前使用 | 决策 | 发布注意事项 |
|---|---|---|---|
| Source Han Serif SC（思源宋体） | 设计规范指定为语义标题字体族；`src/Sereinwhile.MobileWeb/style.css` 引用 `"Source Han Serif SC"` 并声明回退 `"Songti SC", serif`；无字体二进制、无 `@font-face` 文件 | 保留字体族引用。OFL 1.1 允许在满足原文条件时使用、修改、嵌入、捆绑和再分发；当前包内无字体二进制。 | 无额外许可审批门禁；分发字体文件时保留版权与许可文本，并遵守 Reserved Font Name 条款。 |
| vivo Sans | 设计规范指定为正文等字体族；`src/Sereinwhile.MobileWeb/style.css` 仅引用 `"vivo Sans"` 并声明回退 `"Segoe UI", sans-serif`；不包含二进制 | 2026-12-15 所有者确认 vivo Sans 可用于本开源仓库及公开发布，记录于 `TODO.md` 所有者决策。当前仍不打包、不转换、不 subset、不嵌入、不再分发字体二进制；官方开发者文章仅说明可商业使用。 | 本次确认覆盖仓库/发布中对字体族名的引用；如未来新增 vivo Sans 二进制或 Web 字体，应先归档并审查确切的包级许可/条款，不虚构第三方二进制许可。 |
| Lvy Ma 头像（`profiles/lvy-ma/avatar.jpg`） | 用户提供的可替换显示资产 | 2026-12-15 所有者确认该用户提供头像可用于开源仓库及公开发布，记录于 `TODO.md` 所有者决策。版权仍归提供该素材的所有者/用户所有，不虚构第三方许可。 | 保留“用户提供、所有者确认”记录；头像不是产品 Logo、认证凭证或真实身份外貌。 |

## 证据

### Source Han Serif

- 上游仓库及 `LICENSE.txt`：<https://github.com/adobe-fonts/source-han-serif/blob/master/LICENSE.txt>。
- 许可：SIL Open Font License 1.1。许可条件、保留名称和终止条款均以上游 `LICENSE.txt` 原文为准。
- 2026-12-12 核验记录：`LICENSE.txt` 位于 Adobe 官方仓库；许可允许在满足条件时使用、修改、嵌入、捆绑和再分发；版权声明列出 Reserved Font Name（本次记录为 “Source” 与 “Source Han”，以原文为准）。任何修改版必须按原文 Reserved Font Name 条款处理。当前包内无字体二进制。
- SIL 官方 FAQ：<https://openfontlicense.org/ofl-faq/>。其中关于嵌入、捆绑、Web 字体、格式转换和修改的说明不能替代许可原文；具体发布前按对应条目复核。
- 本仓库未跟踪 `.woff`、`.woff2`、`.ttf`、`.otf` 或 `.eot` 文件，也没有字体 `@font-face` 资源。

### vivo Sans

- vivo 官方开发者文章：<https://developers.vivo.com/doc/d/314fa33cbaec4a93be351cd44757d9d9>。
- 2026-12-12 核验记录：可访问说明允许商业使用；该说明未确立字体二进制随包分发、Web 字体转换、subset、仓库再分发或嵌入的包级条款。
- 2026-12-15 所有者确认：vivo Sans 可用于本仓库及公开发布（记录于 `TODO.md` 所有者决策）。因此不再以“权利未清、不得发布”作为仓库引用该字体族名的阻塞条件。
- 当前仍只在 CSS 中以字体族名引用并声明技术回退；`font-family: "vivo Sans"` 不构成字体文件分发。新增任何 vivo Sans 字体二进制、转换或 subset 资产前，仍需归档并审查确切包级条款。

### Lvy Ma 头像

- 文件：`profiles/lvy-ma/avatar.jpg`，用户提供。
- 2026-12-15 所有者确认：该头像可用于开源仓库及公开发布（记录于 `TODO.md` 所有者决策）。版权持有人保持为提供该素材的所有者/用户，不虚构第三方许可。
- 头像与产品 Logo 分离；头像不是身份认证凭证或智能体真实外貌。用户可替换头像或人格；替换新增的第三方头像素材必须自有权利或获得许可。

## 仓库事实与复查命令

2026-12-15 检查：

```powershell
git ls-files | Select-String -Pattern 'avatar|font|woff|ttf|otf|eot'
```

结果仅列出 `profiles/lvy-ma/avatar.jpg`；没有字体二进制。`src/Sereinwhile.MobileWeb/style.css` 仅引用字体族名并声明回退；未发现字体 `@font-face` 或打包字体资源。发布前应重新执行该命令并复核新增资源。

外部链接复查（2026-12-12，本环境）：

- OFL FAQ：HTTP 200，正文可读取；已从一手来源核验。
- Adobe 官方仓库/许可：已从一手来源核验，确认 SIL OFL 1.1 与 Reserved Font Name 条款；本环境直接使用 PowerShell `curl` 访问 GitHub 返回 HTTP 000。
- 官方 vivo 页面：HTTP 200，但正文不可读；官方索引来源证据说明允许商业使用；包级具体二进制权利仍未核验。

## 发布注意事项

- Source Han Serif 新增、嵌入、转换、subset、修改或再分发时，核对并遵守 OFL 原文条件，保留版权与许可文本并执行 Reserved Font Name 条款；分发时发布包必须包含适用的版权和许可文本。
- vivo Sans 在所有者确认范围内可用于开源仓库/发布中的字体族名引用；继续保持不打包字体二进制，新增字体二进制前完成包级条款归档与审查。
- Lvy Ma 头像可在所有者确认范围内随开源仓库/发布使用；在 `NOTICE.md` 与 `profiles/lvy-ma/README.md` 保持“用户提供、所有者确认、版权归所有者/用户”的准确表述。
- 若后续决定不使用某字体族或头像，回滚方式是移除规范、CSS 引用、对应 token 或素材文件并更新 `NOTICE.md`。

## 相关文档

- [排版规范](TYPOGRAPHY.md)
- [Lvy Ma Profile](../../profiles/lvy-ma/README.md)
- [NOTICE](../../NOTICE.md)
- [第三方依赖政策](../engineering/DEPENDENCIES.md)
