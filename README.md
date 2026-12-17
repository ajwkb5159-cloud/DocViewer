# DocViewer · 文档皮囊阅读器

> 把本地 TXT / EPUB，或者七猫、番茄、纵横、起点、自定义书源的小说，塞进一个「看起来就是 Word / Excel / PDF」的原生 Windows 窗口里。
>
> 正文按章实时获取，**不下载整本、不写磁盘正文缓存、不写回原文件**；当前章前后各 3 章只在内存里预取，换书/关闭立即清空；只保存阅读进度、阅读历史和书源配置。

**中文** | [English](#english)

**版本 / Version**：`1.26.12.17`

**历史发布页 / Published releases**：[DocViewer-win64.zip](https://github.com/ajwkb5159-cloud/DocViewer/releases/latest)（Windows 10 / 11，自包含，解压即用）

| Word 外壳 | Excel 外壳 | PDF 外壳 | 文件检索 · 搜索 |
| --- | --- | --- | --- |
| ![Word](DocViewer/screenshots/word.png) | ![Excel](DocViewer/screenshots/excel.png) | ![PDF](DocViewer/screenshots/pdf.png) | ![书库](DocViewer/screenshots/library.png) |

| 文件检索 · 书库 | 阅读历史 | 快捷键说明 |
| --- | --- | --- |
| ![书库榜单](DocViewer/screenshots/library-shelf.png) | ![历史](DocViewer/screenshots/history.png) | ![帮助](DocViewer/screenshots/help.png) |

---

## 中文

### 直接使用

本地构建可直接打开 `release/DocViewer-1.26.12.17-win64/DocViewer.exe`。也可下载发布页里的 `DocViewer-win64.zip`，解压后双击 **`DocViewer.exe`**。

这是自包含版本（约 140 MB），不需要另外安装 .NET 运行时，整个文件夹复制到别的 Windows 10/11 电脑上也能直接双击运行。

#### 看本地小说

- 把 `.txt` / `.epub` 文件**直接拖进窗口**；
- 或者按 `Ctrl+O` 选择文件。

支持 UTF-8、GBK / GB18030、UTF-16，编码自动识别（老 txt 小说的 GBK 不会乱码）。

#### 看在线小说

- 右键窗口 → **文件检索…**，或按 `Ctrl+L`；
- 左侧选书源：**七猫小说 / 番茄小说 / 纵横小说 / 起点中文网 / 自定义书源**；
- 输入书名或作者 → 搜索 → 双击结果开始阅读；
- 也可以切到 **书库** 页签，按榜单/分类浏览：七猫 8 个榜单、番茄分类书库、纵横免费书库和最新更新、起点月票榜/畅销榜/阅读指数榜；
- 顶部 **阅读历史** 会列出多本书的进度，双击从上次的章节/页码继续；
- 程序优先准备阅读方向的下一章，同时保留回翻页。直接从目录选章时，最后选择的章节优先。
- 进入正文后按 `Ctrl+F` 打开章节目录，双击或回车跳章。

搜索结果的「书名 / 作者 / 字数 / 最新章节」直接使用接口返回字段；正文按章实时请求，预取也只在内存里，不经过下载队列。

### 快速翻页与阅读权限

- 连点时，每个有效操作都按顺序计算，允许跳过中间画面。跨过还没有排版的章节，需要先取得正文并计算页数。回到已知页可以直接撤回尚未完成的一次跨章。
- 阅读中需要等待时，原页保留，底部只显示 `......`，不显示正在加载的章节信息。若章节被锁定、仅提供试读或疑似缺页，不自动购买或跳章。网络故障可按 `Ctrl+R` 重试。
- 读者账号入口在 **Ctrl+L → 管理书源**。七猫、番茄、纵横、起点可通过各自官网的登录页登录；登录状态用 Windows 当前用户加密保存，退出登录立即清除。只读取账号本来有权查看的完整章节，不破解、不代购、不自动订阅；未登录时仍可阅读公开的完整章节。番茄网页端若只给试读，会停在试读/无权状态，不会绕过 App 协议；起点的会员/已购章节只在官方页面正常渲染出可读文字时显示，遇到字体保护、试读或验证页会停在提示页，不展示乱码。
- 软件基于平台标记、正文结束提示、目录字数等判断完整性。缺少可靠标记的来源仍可能误判。内置接口随网站调整可能失效。
- 在线正文只留在内存，最多向前和向后各预取 3 章。按最近使用情况淘汰，目标上限为 12 章或约 16 MiB 的正文字符负载，当前章和正在定位的超大章临时例外。页表只保留当前章和相邻两章。换书、退出、切换账号时清空。
- 进度在停手约 300 毫秒后合并写入，长时间连续翻页约每 2 秒保存一次，正常退出、换书时完成最后一次保存。异常结束可能丢失最近数秒的进度。

### 测试与报告

[1.26.12.15 验收报告](Tests/RESULTS.md) 给出对照数据、测量环境和限制；1.26.12.16 的改动只做过编译检查，1.26.12.17 新增的起点接入和 Ctrl+L 小窗修复尚未运行测试，运行时效果需由你实际运行验证。运行测试需 Windows、PowerShell 5.1 或 7 与 .NET 10 SDK。在仓库根目录执行下列命令。

```powershell
powershell -File Tests/ReaderProbe.ps1 -Mode smoke
powershell -File Tests/ReaderProbe.ps1 -Mode current
powershell -File Tests/ReaderProbe.ps1 -Mode regression
powershell -File Tests/ReaderProbe.ps1 -Mode stream
powershell -File Tests/ReaderProbe.ps1 -Mode public
```

前三项依次为小规模连点、每种外壳 1,000 次输入、独立功能回归。stream 连续跨越 35 个章节。ReaderProbe 只有 public 模式访问三个真实书源，每家按正常阅读频率检查一次搜索、目录和免费章节，不使用账号或辅助程序。baseline 和 baseline-stream 需通过 -SourcePath 指定旧版 DocViewer 源码目录。

另外可用程序内置的联网自检核对三站正文、书库、预取、历史与自定义书源（会访问真实站点，番茄可能启动本地 sidecar；请指定隔离的数据目录）：

```powershell
.\DocViewer.exe --data-dir .\data-onlinetest --onlinetest .\onlinetest.txt
```

脚本在 `_test/` 下创建独立副本和数据目录。每次运行都有唯一编号，报告保存在对应的 `data/report.json`。这些测试以模拟输入调用真实 WPF 界面，记录目标正文布局后的绘制帧。用户常用数据目录不会用于压测。

### 三套外壳

| 快捷键 | 外壳 | 窗口标题显示为 |
| --- | --- | --- |
| `Ctrl+1` | Word 文档 | `2026年Q4部门工作总结.docx - Word` |
| `Ctrl+2` | Excel 表格 | `2026年Q4部门工作台账.xlsx - Excel` |
| `Ctrl+3` | PDF 阅读器 | `2026年度部门工作总结.pdf - Adobe Acrobat Reader DC` |

也可以**在窗口里点右键 → 伪装外壳**切换。

窗口图标、任务栏图标、标题栏文字都会跟着外壳变化。标题栏永远只显示伪装后的文件名，不会出现小说名。

**Excel 排版**：正文放在「事项内容」列，单元格内自动换行，行高按内容自适应，再按表格可用高度分页；超长段落会拆成带「（续）」的续行，不会被裁掉。状态 / 负责人 / 截止日期 / 备注 是伪装用的台账列。`Ctrl+滚轮` / `Ctrl+加号` / `Ctrl+减号` 会缩放整张表格，右下角实时显示缩放比例，并按缩放后的可用高度重新分页。

### 快捷键

| 按键 | 作用 |
| --- | --- |
| 滚轮 / `PageDown` / `→` / `↓` | 下一页（到章末自动进下一章） |
| `PageUp` / `←` / `↑` | 上一页 |
| `Home` / `End` | 本章第一页 / 最后一页 |
| `Ctrl+F` | 章节目录（双击或回车跳转，支持搜索章节名） |
| `Ctrl+L` | 文件检索：搜索 / 书库榜单 / 阅读历史 |
| `Ctrl+O` | 打开本地小说 |
| `Ctrl+R` | 重试加载失败的目录或目标章节，正常阅读时重载当前章 |
| `Ctrl+0` | 缩放回到「适合窗口」 |
| `Ctrl+滚轮` / `Ctrl+加号` / `Ctrl+减号` | 放大 / 缩小（Word / Excel / PDF 都生效） |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | 切换 Word / Excel / PDF 外壳 |
| `F1` | 打开快捷键与使用说明 |

三套外壳顶部的「帮助」按钮/标签，点击后也会弹出同一个说明窗口。

Word 外壳右下角的缩放滑块可以拖动；功能区的 `A+` / `A-` 会真的调整字号并重新排版（Excel 里也能用）。

### 在线书源

#### 内置

- **七猫小说**：搜索、目录、正文；正文是 AES-CBC 加密接口，程序本地解密。书库提供男频/女频的大热榜、新书榜、完结榜、更新榜。
- **番茄小说**：移动搜索 + 目录 + 正文；优先本机 sidecar，回退网页 SSR + 字体反混淆。书库按男频/女频分类浏览。
- **纵横小说**：搜索、详情、目录、正文、免费书库、最新更新；目录里的 `price/level` 标记收费章，正文按 `data-prescription` 判断是否试读，受限时保留最后可读页。
- **起点中文网**：搜索、详情、分卷目录（含章节字数）、免费正文、月票榜/畅销榜/阅读指数榜；支持官网登录，已购/会员章节按官方页面正常渲染后的可见正文读取。不实现字体映射、加密脚本或 OCR，只给试读/字体保护/验证页时停在提示页，不展示乱码或试读片段。

#### 书库/榜单

「文件检索」→ 选来源 → **书库**：

- 七猫：8 个榜单；
- 番茄：分类索引生成书库栏目（男频/女频/出版），分类索引失败时回退固定榜单；
- 纵横：免费书库（`vip=0`）和最新更新；
- 起点：月票榜、畅销榜、阅读指数榜；
- 自定义书源暂不支持书库浏览。

#### 自定义

「文件检索」→「管理书源」→「新建」：

- 填名称、Cookie、请求头 JSON、请求间隔；
- 分别填**搜索 / 目录 / 正文**三段接口：URL 模板、GET/POST、返回格式（JSON / HTML）、JSON 路径或命名分组正则、字段映射；
- 可以用「测试搜索 / 测试目录 / 测试正文」现场验证；
- 保存后写入 `%APPDATA%\DocViewer\sources.json`，下次启动仍在。

URL 支持占位符：`{keyword}`、`{page}`、`{bookId}`、`{chapterId}`。

自定义书源只做 HTTP 请求和 JSON/正则解析，不执行任何脚本。已读章节在内存中保留，淘汰后可重新加载；**不会把整本正文下载到本地**。

#### 权限边界

- 仅通过各书源官网登录页接入会员阅读。内置书源旧版保存的明文 Cookie 会在启动时自动清除，不再作为登录态使用；需要会员内容时请在“管理书源”中重新通过官网登录。
- 起点使用官网登录会话打开官方章节页；已购/会员章节仅在官方页面正常渲染出可读文字时显示。程序不逆向或执行站点的字体映射、加密脚本，不做 OCR，不调用购买/订阅接口；遇到未订阅、只给试读、字体保护或验证页时按无权/不完整处理。
- 番茄 sidecar 只读取匿名设备可见的免费章节；它不包含、不下载付费内容，也不会接收官网登录状态。

### 进度与本地文件

- `%APPDATA%\DocViewer\state.json`：上次读的书、章节、页码、外壳、缩放、置顶；在线书记录来源 id + 书号 + 书名。
- `%APPDATA%\DocViewer\history.json`：多书阅读历史（书名、作者、章节、页码、总章数、上次阅读时间），Ctrl+L 的「阅读历史」读取这个文件。只存元数据，不存正文。
- `%APPDATA%\DocViewer\sources.json`：书源配置（自定义书源填写的 Cookie 可能明文保存，注意保管；内置书源 Cookie 会自动清空）。
- `%APPDATA%\DocViewer\accounts\`：七猫 / 番茄 / 纵横 / 起点官网登录会话，按当前 Windows 用户加密，只有本机当前账号能解密；退出登录会删除对应文件。
- `%APPDATA%\DocViewer\sidecar\`：番茄 sidecar 的匿名设备档案，不是小说正文。
- 程序不写回原文件、不生成磁盘正文缓存；预取只留在内存里，没有后台下载整本的任务。

### 已知限制（如实说明）

- 七猫 / 番茄 / 纵横接口都是未公开接口，可能随站点改版失效；既有三站公开章节验证日期为 2026-12-15。起点的搜索、目录、榜单、正文和会员页面渲染按 2026-12 的官方页面结构实现，尚未做运行时验证，站点改版后可能需要调整。
- 纵横「最新更新」接口返回结构未公开，程序做了多路径兼容，并在失败时回退到免费书库的连载列表；如果两个接口都改版，会在书库页显示错误提示。
- 番茄全文依赖 `Tools\fqsidecar.exe`（GPL-3.0，社区预发布组件）。它可能被安全软件误报，或随官方改版失效；缺失/失败时尝试网页读取，检测到试读时停止。许可与来源见 `Tools/THIRD_PARTY_NOTICES.txt`。
- 番茄分类书库的栏目来自官方分类索引；索引接口改版时会回退到固定榜单。
- 功能区的绝大部分按钮是**装饰性的**（外观、悬停、按下状态都正常，但不会真的改格式）；真正可用的有：打开文件、文件检索、查找（章节目录）、缩放、字号增减、翻页、重新加载本章。
- 其他功能区标签页（插入 / 视图 / 审阅 等）点下去只会切换选中态，不会切换功能区内容；「帮助」标签会弹出快捷键说明。
- EPUB 解析是基础实现（按 spine 顺序取正文、从 `title` / `h1` / `h2` 取章节名），极少数排版复杂的 epub 可能分章不理想。
- 内存预取是“尽力而为”：每次进章最多补前后 3 章，按书源间隔逐章请求。遇到受限章节暂停该方向预取，不会自动跳过该章。
- 登录页和起点会员章页面渲染使用系统 Microsoft Edge WebView2 Runtime；精简系统若缺少该组件，登录时会提示安装，不影响公开章节阅读。番茄网页端可能不提供 App 内的会员章全文，此时会按试读/无权处理。起点官方页面若使用动态字体或只返回试读，程序不会解析字体映射或加密脚本，会停在提示页而不是显示乱码。
- 仅支持 Windows 10 / 11。

### 从源码构建

需要 .NET 10 SDK（Windows）：

```bat
cd DocViewer
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ..\DocViewer-win64
```

`Tools\fqsidecar.exe` 会自动复制到输出/发布目录的 `Tools\` 下。不需要番茄全文时，可以删掉 `DocViewer\Tools\fqsidecar.exe`（程序会自动回退网页正文）。

项目结构：

```text
DocViewer/
├─ Core/            读取（编码识别 / TXT / EPUB）、分章、分页、状态与阅读历史
│  └─ Online/       七猫 / 番茄 / 纵横 / 起点 / 自定义书源、HTTP、字体反混淆、sidecar、书库、自测
├─ Skins/           WordSkin / ExcelSkin / PdfSkin 三套外壳
├─ Themes/          功能区按钮、标签页等共用样式
├─ Assets/          三套外壳的 ico
├─ Tools/           fqsidecar.exe + 第三方许可说明
├─ screenshots/     外观截图
├─ MainWindow.xaml  窗口与全局快捷键
├─ LibraryWindow.xaml       文件检索（搜索 / 书库 / 历史）
├─ SourceEditorWindow.xaml  书源管理
├─ HelpWindow.xaml          快捷键与使用说明
└─ ChapterWindow.xaml       章节目录
```

### 命令行（可选）

```text
DocViewer.exe --book "D:\小说\某某.txt" --skin word|excel|pdf
DocViewer.exe --online qimao:1851380 --skin excel
DocViewer.exe --online zongheng:1217041 --skin word
DocViewer.exe --online qidian:1010868264 --skin word
DocViewer.exe --library
```

- `--book`：直接打开本地书；
- `--online 来源:书号`：直接打开在线书，例如 `qimao:1851380`、`fanqie:7143038691944959011`、`zongheng:1217041`、`qidian:1010868264`；
- `--library`：启动后打开在线书库；
- `--data-dir <目录>`：把 state/sources 重定向到指定目录（测试用）；
- `--shot <png>` / `--selftest <txt>` / `--onlinetest <txt>` / `--uitest <目录>`：自动化截图与自测。

### 隐私

- 在线请求直接发往你选择的站点（七猫、番茄、纵横、起点或自定义书源），不经过 DocViewer 的服务器，也没有任何上传逻辑。
- 番茄 sidecar 只监听 `127.0.0.1`，只与 DocViewer 通信，再直连番茄官方接口。
- 本地文件只读，不写回、不改名。
- 阅读历史只记录书名、章节、页码等元数据；正文不落盘。前后各 3 章的预取只存在内存里，换书或关闭软件时取消并清空。
- 自定义书源填写的 Cookie 可能以明文保存在本机 `sources.json`，请自行保管；内置书源的官网登录会话保存在 `accounts\`，由 Windows 当前用户加密保护，不写入 `sources.json`。

### 免责声明

本项目仅供个人学习、技术研究与界面伪装实验使用。请支持正版阅读，不要用于商业用途或传播盗版内容。程序不绕过七猫、番茄、纵横、起点的任何付费/会员鉴权；在线阅读能力依赖第三方站点的公开页面，站点改版后可能失效。因使用本程序产生的任何后果由使用者自行承担。

---

<a id="english"></a>
## English

### What is this?

DocViewer puts local TXT/EPUB novels — or online novels from Qimao, Fanqie, Zongheng, Qidian and custom sources — inside a native Windows window that **looks like Microsoft Word, Excel or Adobe Acrobat Reader**.

Chapters are fetched on demand. The app **does not download whole books, write novel text to disk, or modify the original file**. It prefetches the current chapter's 3 previous and 3 next chapters **in memory only**, cancels the queue and clears the text when you switch books or close the app. It only stores reading progress, reading history and source settings.

**Version**: `1.26.12.17`

**Download**: [DocViewer-win64.zip](https://github.com/ajwkb5159-cloud/DocViewer/releases/latest) — Windows 10/11, self-contained, unzip and run.

### Quick start

1. Download and unzip `DocViewer-win64.zip`.
2. Double-click `DocViewer.exe`.
3. To read a local book, drag a `.txt` / `.epub` file into the window, or press `Ctrl+O`.
4. To read an online book, press `Ctrl+L`, pick a source on the left, search by title/author, then double-click a result.
5. Use the **书库 (Library)** tab to browse Qimao rankings, Fanqie categories, Zongheng's free library and latest updates, or Qidian's monthly-ticket / bestseller / read-index rankings.
6. DocViewer prefetches up to three chapters in each direction. It prioritizes the current target, reuses neighboring page layouts, and saves the last readable position.

The window title, taskbar icon and window icon always match the fake document name — never the novel title.

### The three shells

| Shortcut | Shell | Window title |
| --- | --- | --- |
| `Ctrl+1` | Word document | `2026年Q4部门工作总结.docx - Word` |
| `Ctrl+2` | Excel workbook | `2026年Q4部门工作台账.xlsx - Excel` |
| `Ctrl+3` | PDF reader | `2026年度部门工作总结.pdf - Adobe Acrobat Reader DC` |

Right-click inside the window → **伪装外壳** to switch shells. The Excel shell puts the novel text in the "事项内容" column, wraps it inside cells, measures each row's height, paginates by the visible table height, and splits oversized paragraphs into rows marked "（续）". `Ctrl+wheel` / `Ctrl++` / `Ctrl+-` zoom the whole sheet and repaginate to the new viewport; the real zoom percentage is shown at the bottom right.

### Shortcuts

| Key | Action |
| --- | --- |
| Wheel / `PageDown` / `→` / `↓` | Next page (auto-advances at chapter end) |
| `PageUp` / `←` / `↑` | Previous page |
| `Home` / `End` | First / last page of the chapter |
| `Ctrl+F` | Table of contents (searchable) |
| `Ctrl+L` | File search: search / library rankings / reading history |
| `Ctrl+O` | Open a local book |
| `Ctrl+R` | Reload the current online chapter |
| `Ctrl+0` | Reset zoom to fit |
| `Ctrl+wheel` / `Ctrl++` / `Ctrl+-` | Zoom in / out (works in all three shells) |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | Switch Word / Excel / PDF shell |
| `F1` | Open the shortcut and usage help window |

The **帮助 (Help)** button/tab in each shell opens the same help window.

### Online sources

- **Qimao**: search, catalog, chapter text (AES-CBC decrypted locally). Library: 8 rankings across male/female channels (hot, new, completed, updated).
- **Fanqie**: mobile search, catalog, chapter text. Prefers the bundled local sidecar, falls back to the web SSR text with font de-obfuscation. Library: categories for male/female/published.
- **Zongheng**: search, book details, catalog, chapter text, free library (`vip=0`) and latest updates. `price/level` marks possible paid chapters; the actual paywall is detected via `data-prescription` on the reading page. Restricted chapters preserve the last readable position.
- **Qidian**: search, book details, volume catalog with chapter word counts, free chapter text, and monthly-ticket / bestseller / read-index rankings. Official web login is supported; purchased/member chapters are read from the visible text after the official page renders normally. The app does not implement font mapping, decryption scripts or OCR, and stops with a status message (never garbled text or previews) when the page only offers a preview, font protection or a verification page.
- **Custom sources**: configure search / catalog / chapter endpoints with URL templates, GET/POST, JSON/HTML parsing, JSON paths or named-group regexes, and field mappings. Saved to `%APPDATA%\DocViewer\sources.json`. URL placeholders: `{keyword}`, `{page}`, `{bookId}`, `{chapterId}`. No scripts are executed.

**Accounts.** Open Ctrl+L → 管理书源 to sign in through each source's official web login page for Qimao, Fanqie, Zongheng and Qidian. Sessions are encrypted for the current Windows user and cleared on logout. The reader only accepts complete chapters the account is entitled to view, never purchases or subscribes, and still reads public complete chapters while signed out. If Fanqie's web page only provides a preview, it stops there instead of using the anonymous sidecar. For Qidian, purchased/member chapters are shown only when the official page renders readable text; font-protected, preview-only or verification pages stop at a status message. Custom source settings may retain plain-text cookies; legacy built-in cookies are cleared automatically.

The in-memory cache targets 12 chapters or about 16 MiB of text, with temporary exceptions for required content. The current chapter and its immediate neighbors keep page layouts. See the [1.26.12.15 verification report](Tests/RESULTS.md) for benchmark details and limits; 1.26.12.16 changes were compile-checked only, and 1.26.12.17's Qidian support and Ctrl+L window fix have not been runtime-tested yet.

### Reading history and local data

- `%APPDATA%\DocViewer\state.json` — last book, chapter, page, shell, zoom and always-on-top state. Online books store source id + book id + title.
- `%APPDATA%\DocViewer\history.json` — multi-book reading history (title, author, chapter, page, total chapters, last-read time). Only metadata; no novel text.
- `%APPDATA%\DocViewer\sources.json` — source configuration. Custom-source cookies may be stored in plain text locally; keep the file private. Built-in cookies are cleared automatically.
- `%APPDATA%\DocViewer\accounts\` — encrypted official login sessions for Qimao / Fanqie / Zongheng / Qidian. Encrypted for the current Windows user and removed on logout.
- `%APPDATA%\DocViewer\sidecar\` — anonymous device profile for the Fanqie sidecar, not novel content.
- No background book downloads, no novel-text cache on disk; the ±3 chapter prefetch lives in memory only and is cleared on book switch/exit. Original files are read-only.

### Known limitations

- Qimao / Fanqie / Zongheng endpoints are unofficial and may break when the sites change. Their public chapters were checked on 2026-12-15. Qidian support follows the official pages as of December 2026 and has not been runtime-verified yet; page changes may require parser updates.
- Zongheng's "latest updates" response structure is undocumented; the app tries several paths and falls back to the free library's serialized list.
- Fanqie full text depends on `Tools\fqsidecar.exe` (GPL-3.0, community pre-release). It may trigger antivirus false positives or break after official changes; when missing/failing, the app tries the web page and stops when it only gets a preview. See `Tools/THIRD_PARTY_NOTICES.txt`.
- Official login pages and Qidian member-chapter page rendering require the system Microsoft Edge WebView2 Runtime. A trimmed Windows image without it shows an install hint on login, while public chapters remain readable. Fanqie's web page may not expose App-only member chapters; the reader then stops at preview/denied. Qidian pages using dynamic fonts or preview-only content are not de-obfuscated; the reader stops at a status message instead of showing garbled text.
- Most ribbon buttons are **decorative** (correct hover/pressed visuals, but they do not change formatting). The working controls are: open file, file search, find (table of contents), zoom, font size +/-, page navigation, reload chapter.
- Non-"开始" ribbon tabs only toggle their selected state; the **帮助** tab opens the help window.
- EPUB support is basic (spine order; chapter titles from `title` / `h1` / `h2`). Very complex EPUB layouts may split chapters imperfectly.
- The in-memory prefetch is best-effort: up to 6 neighbour chapters per entry, one request at a time with the source's request interval. A blocked chapter pauses prefetching in that direction.
- Windows 10 / 11 only.

### Build from source

Requires the .NET 10 SDK on Windows:

```bat
cd DocViewer
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o ..\DocViewer-win64
```

`Tools\fqsidecar.exe` is copied to the output/publish `Tools\` folder automatically. If you do not need Fanqie full text, you can delete `DocViewer\Tools\fqsidecar.exe`; the app falls back to the web text.

### CLI (optional)

```text
DocViewer.exe --book "D:\Novels\demo.txt" --skin word|excel|pdf
DocViewer.exe --online qimao:1851380 --skin excel
DocViewer.exe --online zongheng:1217041 --skin word
DocViewer.exe --online qidian:1010868264 --skin word
DocViewer.exe --library
```

- `--book`: open a local book;
- `--online source:bookId`: open an online book, e.g. `qimao:1851380`, `fanqie:7143038691944959011`, `zongheng:1217041`, `qidian:1010868264`;
- `--library`: open the online library on startup;
- `--data-dir <dir>`: redirect state/sources to a custom directory (for testing);
- `--shot <png>` / `--selftest <txt>` / `--onlinetest <txt>` / `--uitest <dir>`: automation and self-tests.

### Privacy

- Requests go directly to the site you choose (Qimao, Fanqie, Zongheng or your custom source). There is no DocViewer server and no upload logic.
- The Fanqie sidecar listens only on `127.0.0.1`, talks only to DocViewer, and connects directly to Fanqie's official endpoints.
- Local files are opened read-only — never written back or renamed.
- Reading history stores only metadata (title, chapter, page); novel text is never written to disk. The ±3 chapter prefetch exists only in memory; switching books or closing the app cancels it and clears the text.
- Custom sources and older configurations can store plain-text cookies in the local `sources.json`.

### Disclaimer

This project is for personal learning, technical research and UI-disguise experiments only. Please support the official/legal editions. Do not use it commercially or to redistribute pirated content. The app does not bypass any paid or member-only authentication on Qimao, Fanqie or Zongheng. Online reading depends on public pages of third-party sites and may stop working after site changes. Use at your own risk.

---

### Third-party components / 第三方组件

`DocViewer/Tools/fqsidecar.exe` is a separate GPL-3.0 component. Source, version, SHA-256 and license details are in [`DocViewer/Tools/THIRD_PARTY_NOTICES.txt`](DocViewer/Tools/THIRD_PARTY_NOTICES.txt).

DocViewer is not affiliated with Qimao, Fanqie, ByteDance, Zongheng, Ex Libris or ch6vip/fqapp.
