# 会议便签（独立防共享 Markdown 悬浮便签）设计方案

## 1. 目标与动机

用户在屏幕共享、演示汇报、面试或客户沟通过程中，经常需要把提词稿、大纲要点、参考资料或私密笔记放在屏幕上随时浏览和记录，但不希望被对方通过屏幕共享、录屏或截图看到。

会译已具备系统级防捕获能力（Windows `WDA_EXCLUDEFROMCAPTURE`、macOS `NSWindow.sharingType = .none`），但现有的「随手记（`ScratchpadWindow`）」绑定单场会议、仅支持纯文本且不防屏幕共享。本功能提供一个**完全独立于会议、随时可用、支持长文档滚动与 Markdown 渲染、默认对屏幕共享/录屏隐身**的「会议便签」窗口，Windows 与 macOS 双端同步支持。

## 2. 范围、非目标与底线

- **目标**：
  - 不依赖会议状态，随时从托盘/菜单栏、主窗口或命令行开关打开。
  - 单窗多标签管理多份便签，内容自动本地落盘，重启保留。
  - 完整支持长文本与长 Markdown 文档流畅垂直滚动（编辑态与预览态均支持）。
  - 纯原生零依赖 Markdown 解析与渲染（标题、粗斜体、删除线、行内代码、代码块、无序/有序列表、可勾选待办、引用块、分割线、表格、链接）。
  - 便签窗口**默认开启「对方看不到」**（防屏幕共享/录屏/截图），并支持置顶、透明度调节（50%–100%）与字号调节。
- **非目标**：
  - 不绑定会议记录、不进入 `Sessions/` 目录、不参与 AI 会议纪要生成。
  - 不进入 WebDAV 云同步（避免私密提词/本地草稿扩散）。
  - 不引入 WebView2 / CEF 等重型浏览器内核（避免安装包膨胀与透明/防录屏兼容性风险）。
- **底线**：
  - 日志严禁记录便签正文或标题内容。
  - 与 `SubtitleWindow` / `NotesWindow` 不同，便签需要正常输入和粘贴文字，因此可正常获得键盘焦点，但仍通过系统防捕获 API 对屏幕共享隐身。

## 3. 备选方案对比

| 方案 | 优点 | 缺点 | 结论 |
|---|---|---|---|
| **方案 1：单窗多标签隐身便签** | 可同时备多份提词/笔记，桌面整洁，双端体验统一 | 同一时刻展示当前选中便签 | **采纳** |
| 方案 2：极简单页便签 | 最轻最简 | 多场景提词需反复覆盖粘贴 | 舍弃 |
| 方案 3：多窗口桌面贴纸 | 可多窗并排 | 窗口位置管理重、易遮挡会议画面 | 舍弃 |

## 4. 架构与模块设计

### 4.1 数据持久化：`src/HuiYi.Core/StickyNotes.cs`

- 存放在 `Path.Combine(Paths.Roaming, "sticky-notes.json")`（与 `settings.json` 同级，采用临时文件 + 原子替换写入）。
- 数据模型（camelCase JSON）：
  - `StickyNote`：`Id`、`Title`（用户手动命名，空时自动从首行/首个 Markdown 标题派生）、`Content`、`UpdatedAt`（UTC ISO-8601）。
  - `StickyNotesState`：`Notes`（至少保留 1 条）、`ActiveId`、`HideFromCaptures`（默认 `true`）、`Topmost`（默认 `true`）、`Preview`（默认 `false`）、`Opacity`（`0.50–1.0`，默认 `0.96`）、`FontSize`（`12–22`，默认 `14`）、窗口几何位置（`Width`/`Height`/`Left`/`Top`）。
- 提供 `ToggleTaskCheckbox(string markdown, int lineIndex)` 纯函数：预览态点击待办复选框时精确切换源文本对应行的 `- [ ]` ↔ `- [x]`，并立即触发保存。
- 防抖自动保存（编辑停止 400ms 自动落盘；切换便签、勾选待办或关闭窗口时立即落盘）。

### 4.2 轻量原生 Markdown 解析器：`src/HuiYi.Core/MarkdownDoc.cs`

纯 C# 零第三方依赖，将 Markdown 文本解析为结构化块与行内元素，供 Windows（WPF）与 macOS（Avalonia）共用：

- **块级元素（`MdBlock`）**：
  - `Heading(Level 1..4, Inlines)`
  - `Paragraph(Inlines)`
  - `BulletItem(Inlines, Indent)` / `NumberedItem(Number, Inlines, Indent)`
  - `TaskItem(Checked, LineIndex, Inlines, Indent)`（可点击回写）
  - `Quote(Inlines)`
  - `CodeBlock(Language, Code)`（等宽字体卡片，支持横向滚动）
  - `Table(Headers, Rows)`（自适应网格表头与边框）
  - `Divider`
- **行内元素（`MdInline`）**：
  - `Text`、`Bold`、`Italic`、`BoldItalic`、`Strike`、`Code`、`Link(Label, Url)`（仅允许 `http://` / `https://` 安全外链）。

### 4.3 窗口布局与交互（Windows `StickyNotesWindow` & macOS `StickyNotesWindow`）

```text
+-------------------------------------------------------------------+
| 会议便签   [● 对方看不到]        [ 编辑 | 预览 ]  [📌] [A-][A+] [复制] |
+-------------------------------------------------------------------+
| [ 汇报提词 × ] [ 面试要点 × ] [ 临时草稿 × ]  [ + ]               |
+-------------------------------------------------------------------+
|                                                                ^  |
|  ## Q4 项目汇报要点                                            |  |
|                                                                |  |
|  - [x] 展示核心指标增长 38%                                    |  |
|  - [ ] 强调**端侧低延迟**与隐私安全优势                        |  |
|                                                                |  |
|  > 重点提醒：客户问到报价时先介绍标准版                        |  |
|                                                                v  |
+-------------------------------------------------------------------+
| 透明度 [━━━━●──] 96%          1,248 字 · 已自动保存  Ctrl+E 切预览 |
+-------------------------------------------------------------------+
```

- **默认尺寸**：`460 × 560`（最小 `340 × 320`，可自由缩放与拖动，记忆大小与位置）。
- **防屏幕共享隐身**：
  - Windows：窗口创建后即调用 `Native.SetCapturable(this, !HideFromCaptures)`（`WDA_EXCLUDEFROMCAPTURE`）。
  - macOS：窗口打开后调用 `MacWindows.SetCapturable(nativeHandle, !HideFromCaptures)`（`NSWindow.sharingType = .none`），同时保留普通窗口的正常输入焦点与 `Topmost` 置顶能力。
  - 顶栏状态胶囊：开启隐身时显示绿色/靛蓝徽章 `对方看不到`；点击可临时切换为琥珀色 `共享中可见`。
- **长文本滚动**：
  - 编辑态：多行文本框 `VerticalScrollBarVisibility="Auto"`、`TextWrapping="Wrap"`、支持粘贴长文本与 `Ctrl+E`（Mac `⌘E`）快捷切换预览。
  - 预览态：`ScrollViewer` 包裹原生排版块列表，鼠标滚轮/触控板顺滑垂直滚动，代码块支持横向滚动，正文支持文本选择复制。
- **便签标签管理**：
  - 横向可滚动标签栏，支持点击切换、`+` 新建、双击标签重命名、点击 `×` 删除（剩最后 1 张时清空内容）。
- **入口**：
  - Windows / macOS 托盘菜单：新增「会议便签」条目（位于「会议记录」下方，未开会时也随时可点）。
  - 主窗口（Windows `MainWindow` / macOS `RecordsWindow`）顶部工具栏：新增轻量「便签」入口按钮。
  - 支持 `--show sticky` 启动参数及 `--snapshot` 离屏截图验收（导出 `sticky-notes-edit.png` 与 `sticky-notes-preview.png`）。

## 5. 本地化与验证计划

- 5 套语言资源（`Strings*.resx`）键完全对齐，通过 `LocalizationTests`。
- `HuiYi.Tests` 补齐 `MarkdownDocTests`（覆盖标题、行内样式、嵌套列表、待办勾选、代码块、表格、安全链接校验）和 `StickyNotesStoreTests`（持久化、自动标题、删除保底、待办回写）。
- Windows 端验证 Release 编译、全量单测并通过 `--snapshot` 实拍编辑态与预览态截图肉眼验收；macOS 端验证 `HuiYi.Mac.csproj` 编译零警告零错误。
