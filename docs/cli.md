# 命令行工具 `huiyi`

`huiyi` 让脚本和 AI 助手（Codex、Claude Code 等）读你的会议记录、让会译干活，Windows 和 Mac 都有。输出是纯文本，加 `--json` 就是 JSON。

## 安装

命令行工具已经随安装包带上，只需要加进 PATH：

- **Windows**：设置 → 通用 → 命令行工具 → 添加到 PATH。重新打开终端后生效。
- **Mac**：设置 → 通用 → 命令行工具 → 安装 huiyi 命令。会链接到 `/usr/local/bin/huiyi`；没有权限时改放 `~/.local/bin/huiyi`，请自己把它加进 PATH。

```
$ huiyi version
$ huiyi help
$ huiyi list --help
```

Windows PowerShell 5.1 里中文显示成乱码时，先运行 `[Console]::OutputEncoding=[Text.Encoding]::UTF8`（PowerShell 7 不需要）。

## 两类命令

**直接读**：`list` `show` `transcript` `notes` `search` `todos` `groups` `templates` `export` `audio`。直接读数据文件夹，会译没开也能用，也不会改任何东西（`export` 只写你用 `-o` 指定的文件）。

**交给 App**：`status` `start` `stop` `follow` `notes generate` `ask` `translate` `import` `transcribe` `rename` `move` `archive` `restore` `delete` `todo` `group`。这些要用到识别、翻译、AI，或者要改数据，所以由会译 App 来做；**只有 App 写数据**，命令行从不自己改文件。App 没开时会自动在后台启动（不弹窗口），`status`、`stop`、`follow` 除外：`status` 只回答"现在有没有在跑"，`stop` 和 `follow` 只对正在进行的会有意义，这三个都不会把 App 拉起来。

同一台电脑上、以你的用户身份运行的程序都能通过 `huiyi` 让会译开始录音、调用 AI、删除会议，这是有意的设计（脚本和 AI 助手就是这样用它的）；别的用户连不上。

## 会议 id 怎么写

- 完整 id，例如 `20261212-140000`
- 唯一的前缀，例如 `20261212-14`（匹配到多场会报错，换长一点的）
- `latest`：最近一场（按开始时间，可能是已归档的会）
- `live`：正在进行的这场

## 命令

读：

| 命令 | 说明 |
|---|---|
| `list [--group G] [--archived \| --all] [--search TEXT] [--since YYYY-MM-DD] [--limit N]` | 会议列表，新的在前 |
| `show ID` | 一场会议的详情 |
| `transcript ID [--format md\|txt\|srt\|vtt\|json]` | 逐字稿，默认 txt |
| `notes ID [--format md\|txt\|json]` | 会议纪要，默认 md；还没有纪要时退出码 4 |
| `search TEXT [--limit N]` | 在所有会议里搜匹配的句子 |
| `todos [ID] [--all]` | 待办，默认只列未完成的 |
| `groups` / `templates` | 分组 / 纪要模板 |
| `export ID --format md\|docx\|html\|html-images\|txt\|srt\|vtt\|json -o PATH` | 导出成文件 |
| `audio ID` | 本机录音的路径 |

导出网页时，`html` 只保留截图时间、文件名和说明，`html-images` 还会把本地可读的 PNG 和 JPEG 图片嵌入同一个 HTML 文件。缺失的图片仍会保留说明。

交给 App：

| 命令 | 说明 |
|---|---|
| `status` | App 是否在跑、是否在听、当前这场会 |
| `start [--resume ID]` / `stop` | 开始（或接着）听 / 结束，打印会议 id |
| `follow [--from-start]` | 实时输出字幕，会议结束或 Ctrl-C 退出 |
| `notes generate ID [--template T] [--no-wait]` | 重新生成纪要并打印，要先在设置里配好 AI 服务 |
| `ask ID "问题"` / `ask --group G "问题"` | 对一场会议或一个分组追问 |
| `translate "文字" --to LANG [--from LANG]` | 用 App 里的翻译源翻译 |
| `import FILE\|URL [--title T] [--group G] [--keep-audio] [--notes]` | 把音视频导入成一场会议，打印新 id |
| `transcribe FILE [--format txt\|srt\|vtt\|json]` | 只识别文件，不保存会议 |
| `rename ID TITLE`、`move ID... --group G\|none`、`archive ID...`、`restore ID...` | 整理会议 |
| `delete ID... --yes` | 删除会议和它的录音，必须带 `--yes`；正在进行的会不能删 |
| `todo done\|undone ID INDEX` | 勾选 / 取消待办 |
| `group create NAME`、`group rename G NAME`、`group delete G` | 管理分组 |

## 示例

下面的输出来自会译自带的演示数据。

```
$ huiyi list --limit 3
20261212-140000	2026-12-12 14:00	32:00	-	12月12日 支付项目周会
20261212-103000	2026-12-12 10:30	42:00	-	产品评审：会议助手 2.0 需求
20261211-160000	2026-12-11 16:00	35:00	-	客户拜访：东京分公司

$ huiyi show latest
id:        20261212-140000
title:     12月12日 支付项目周会
started:   2026-12-12 14:00
ended:     2026-12-12 14:32
duration:  32:00
group:     -
archived:  no
template:  weekly
speakers:  Daniel, Priya, 我
lines:     8
notes:     yes
audio:     ~/Library/Application Support/HuiYi/Sessions/20261212-140000/audio.wav

$ huiyi transcript latest | head -4
[00:08] Daniel: Morning everyone. Let's start with the login module — the regression tests all passed yesterday.
    大家早。先说登录模块，昨天回归测试全部通过了。
[04:20] Priya: The payment API integration is about eighty percent done. We still need to wire up the refund flow.
    支付接口联调完成了大约八成，退款流程还没接上。

$ huiyi notes latest | head -6
# 12月12日 支付项目周会

## 摘要
支付接口联调完成约八成，登录模块回归通过；超时问题定位到网关配置，Daniel 周五前修复，周末压测。上线日期维持12月21日（周一）。

## 议题

$ huiyi search 发布 --limit 3
20261212-140000	[28:55]	Daniel	我今天找运维看一下。另外发布说明也要和市场部同步。
20261206-110000	[00:20]	发言人	第一周先熟悉代码和发布流程。

$ huiyi todos
20261212-140000	1	[ ]	修改网关超时配置	Daniel 12月18日（周五）
20261212-140000	2	[ ]	整理压测报告	你 12月20日（周日）
…

$ huiyi export latest --format md -o ~/Desktop/weekly.md
/Users/me/Desktop/weekly.md

$ huiyi export latest --format html -o ~/Desktop/weekly.html
/Users/me/Desktop/weekly.html

$ huiyi export latest --format html-images -o ~/Desktop/weekly-images.html
/Users/me/Desktop/weekly-images.html

$ huiyi translate "你好，今天的会议几点开始？" --to en
Hello, what time does today's meeting start?

$ huiyi import ~/Downloads/a.wav --title 发布计划讨论
edcbb3bebe0d4eecb92736379d53523b

$ huiyi todo done 20261212-140000 1
20261212-140000#1 done: 修改网关超时配置

$ huiyi rename 20261212-103000 "产品评审 2.0"
renamed 20261212-103000

$ huiyi delete edcbb3bebe0d4eecb92736379d53523b
huiyi: delete removes meetings and their recordings; add --yes to confirm
$ huiyi delete edcbb3bebe0d4eecb92736379d53523b --yes
deleted 1 meeting(s)
```

听一场会：

```
$ huiyi status
HuiYi 0.6.23 is running
listening: no

$ huiyi start
20261212-142859-631e

$ huiyi follow
[00:00] 发言人: 今天的会议讨论了发布计划。

$ huiyi stop
20261212-142859-631e
```

## `--json` 输出

`--json` 放在命令前后都行。一次输出一个 JSON 文档；`follow` 这类流式命令一行一个对象。下面的输出做了截短（`…`）。

`list`：

```json
[
  {
    "id": "20261212-140000",
    "title": "12月12日 支付项目周会",
    "startedAt": "2026-12-12T14:00:00+08:00",
    "durationSeconds": 1920,
    "hasNotes": true,
    "hasAudio": true,
    "archived": false
  },
  …
]
```

`show`：

```json
{
  "id": "20261212-140000",
  "title": "12月12日 支付项目周会",
  "startedAt": "2026-12-12T14:00:00+08:00",
  "endedAt": "2026-12-12T14:32:00+08:00",
  "durationSeconds": 1920,
  "archived": false,
  "templateId": "weekly",
  "speakers": ["Daniel", "Priya", "我"],
  "lines": 8,
  "hasNotes": true,
  "audio": ["~/Library/Application Support/HuiYi/Sessions/20261212-140000/audio.wav"]
}
```

`transcript --format json`（`t` 和 `end` 是距会议开始的秒数，`translation` 只有翻译过才有）：

```json
[
  {
    "id": "L1",
    "t": 8,
    "end": 17,
    "speaker": "Daniel",
    "text": "Morning everyone. Let's start with the login module — the regression tests all passed yesterday.",
    "translation": "大家早。先说登录模块，昨天回归测试全部通过了。"
  },
  …
]
```

`notes --json`：

```json
{
  "title": "支付项目周会",
  "summary": "支付接口联调完成约八成，登录模块回归通过；……",
  "topics": [
    {
      "start": 0,
      "title": "本周进展",
      "summary": "登录与支付两条线的进度。",
      "points": ["登录模块回归测试全部通过", "支付接口联调完成约 80%，退款流程待接"],
      "pointTimes": [8, 260]
    },
    …
  ],
  …
}
```

`search --json`：

```json
[
  {
    "meetingId": "20261212-140000",
    "title": "12月12日 支付项目周会",
    "t": 1735,
    "speaker": "Daniel",
    "text": "我今天找运维看一下。另外发布说明也要和市场部同步。"
  },
  …
]
```

`todos --json`：

```json
[
  {
    "meetingId": "20261212-140000",
    "title": "12月12日 支付项目周会",
    "index": 1,
    "text": "修改网关超时配置",
    "owner": "Daniel",
    "due": "12月18日（周五）",
    "done": false
  },
  …
]
```

`status --json`（没在听时只有前两项）：

```json
{
  "version": "0.6.23",
  "listening": true,
  "liveId": "20261212-142859-631e",
  "liveTitle": "会议 12月12日 14:28"
}
```

`follow --json`，每行一句。同一句可能来好几次（识别修正、翻译到了），按 `id` 覆盖即可；`final` 为 `true` 表示这句基本不会再变：翻译已经好了、不需要翻译、App 里关了翻译，或者会议已经结束（结束时还在等翻译的句子会以 `final: true` 再发一次）。不加 `--json` 时只打印 `final` 的句子：

```json
{"id":"bb398c825a6a","t":0.07,"speaker":"发言人","src":"今天的会议讨论了发布计划。","final":false}
```

`translate --json`：

```json
{
  "text": "Hello",
  "from": "zh-CN",
  "to": "en"
}
```

`import --json`：

```json
{
  "id": "3590cad233b14c29a6360ef5b5e714ec",
  "title": "json导入"
}
```

## 退出码

| 码 | 含义 |
|---|---|
| 0 | 成功 |
| 1 | 失败，原因在 stderr，例如没配 AI 服务时 `huiyi: no AI service configured` |
| 2 | 用法不对，例如缺参数、`--since` 格式错、`delete` 没带 `--yes` |
| 3 | 连不上 App，例如 `status` 时会译没开，或找不到能启动的 App |
| 4 | 找不到，例如没有匹配的会议，或这场会还没有纪要 |

## 给 AI 助手用

把下面这段放进项目的 `AGENTS.md` 或 `CLAUDE.md`，助手就知道怎么用了：

```markdown
## 会议记录（huiyi 命令行）

会议记录在本机的会译里，用 `huiyi` 命令读取。读取时一律加 `--json`。

- 最近的会议：`huiyi list --limit 5 --json`
- 最近一场的纪要：`huiyi notes latest --json`
- 逐字稿：`huiyi transcript ID --format json`
- 找某句话：`huiyi search 关键词 --limit 10 --json`
- 待办：`huiyi todos --json`
- 纪要还没生成时：`huiyi notes generate ID`
- 针对一场会议提问：`huiyi ask ID "问题"`
- ID 可以写完整 id、唯一前缀、`latest`（最近一场）、`live`（正在进行的）。
- 退出码 4 表示没找到，3 表示会译没法启动，不要重试。
- 不要运行 `delete`、`move`、`archive`、`rename`，除非用户明确要求。
```

## 数据目录

默认读写会译自己的数据文件夹（Windows 是 `%APPDATA%\HuiYi`，Mac 是 `~/Library/Application Support/HuiYi`）。要指向别处，用 `--data DIR` 或环境变量 `HUIYI_DATA`；两者都给时 `--data` 优先。数据文件夹不存在时，`list`、`search`、`todos`、`groups` 输出为空并在 stderr 提示一行，退出码仍是 0。

自动启动 App 时，默认找已安装的会译；找不到就设环境变量 `HUIYI_APP` 指向它（`.app`、`.dll` 或可执行文件）。
