<p align="center">
  <b>简体中文</b>
  &nbsp;·&nbsp;
  <a href="README.en.md">English</a>
  &nbsp;·&nbsp;
  <a href="https://huiyi.cturing.cn/">🌐 官方网站：huiyi.cturing.cn</a>
  &nbsp;·&nbsp;
  <a href="https://linux.do/u/cturing/summary">💬 作者在 LINUX DO：@cturing</a>
</p>

<p align="center">
  <img src="assets/icon.svg" width="112" alt="会译">
</p>

<h1 align="center">会译 HuiYi</h1>

<p align="center">
  <b>Windows、Mac &amp; Android 本地 AI 会议助手：听得懂、记得住、说得出。</b><br>
  开会时它在旁边听：实时字幕和翻译、分清谁在说话、自动写纪要和待办，<br>
  电脑端还支持把你说的中文实时译成对方的语言，说进会议里。
</p>

<p align="center">
  <a href="https://huiyi.cturing.cn/"><b>🌐 访问官网</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Setup.exe"><b>⬇ 下载 Windows 安装包</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-arm64.dmg"><b>⬇ 下载 Mac 版</b></a>
  （<a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-x64.dmg">Intel 芯片</a>）
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Android-arm64.apk"><b>⬇ 下载 Android 安装包</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases">所有版本</a>
  &nbsp;·&nbsp;
  Windows 10/11 · macOS 14.2+ · Android 8.0+ · 免费开源
</p>

<p align="center">
  <img src="docs/images/main-notes.png" alt="会议记录：AI 按项目周会模板写好的纪要，议题时间线、进展、风险、结论和待办">
</p>

## 它是做什么的

开跨语言的会、听外语分享、或者只是不想边开会边记笔记的时候，打开会译就行。它不需要接进任何会议软件：**电脑里放出来的声音它都能听**，腾讯会议、飞书、钉钉、Zoom、Teams、网页会议、直播和视频都可以。**麦克风也同时在听**：你自己说的话、会议室里围着麦克风讨论的人，和电脑里对方的声音一起记进同一份逐字稿，线上线下的会都不漏。

会中可以暂停记录。暂停前已收音的内容仍会写入逐字稿；恢复后，新说的话另起一段。

| | |
|---|---|
| 🎧 **实时字幕 + 翻译** | 电脑里的声音和麦克风同时听，对方一开口就出字幕；默认 SenseVoice 极速识别中、英、日、韩、粤语，也可按需下载切换 Whisper 多语种模型支持俄、德、法、西等近百种语言并实时翻译 |
| 👥 **分清谁在说话** | 按声音把每个人分开（发言人 1、2…），抢话、接话也能在换人处切开；会后再用整场录音重新分一遍人，人数更准。支持**跨会议全局声纹库**记住常客声音（仅存特征向量、不留录音），自动认出老面孔；支持自定义姓名触发词和「仅姓名 / 姓名（编号）/ 仅编号（匿名）」显示；声纹库里改名遇到同名声纹时，可确认合并为一人 |
| 📝 **AI 会议纪要与追问** | 边开会边整理：议题时间线、结论、待办（带负责人和截止日期），会后再按整场写一遍。支持**逐字稿标星高亮、个人随手记、会中一键截图插图（含多模态 AI 识图）**以及**单场 / 跨会议分组 AI 追问** |
| ✅ **全局待办与本机回听** | 新增**全局待办中心**聚合所有会议行动项，支持勾选完成并多端同步、一键导出 `.ics` 日历提醒；可选开启**本机压缩录音留存**（永不上传云端）支持逐字稿点句回听，桌面端还提供**开会进程检测轻提醒**与安卓端**悬浮双语字幕条** |
| 🎬 **多格式导出** | 支持导出 Word（`.docx`）、Markdown、纯文本，以及可直接用于剪辑与播放器的**双语 / 原文字幕文件（`.srt` / `.vtt`）** |
| ⌨️ **命令行** | 自带 `huiyi` 命令（Windows / Mac）：脚本和 AI 助手能读会议、纪要、待办，也能让会译导入文件、翻译、追问，详见 [docs/cli.md](docs/cli.md) |
| ☁️ **多端云同步与配对** | 支持 WebDAV（坚果云 / NAS）与 S3 对象存储（阿里云 OSS、腾讯云 COS、Cloudflare R2、MinIO），可选 AES-256-GCM 端到端加密；电脑端可生成**本地加密配对二维码**，手机端扫码或粘贴即可一键导入云同步与 AI 配置 |
| 🧩 **纪要模板** | 周会、站会、需求评审、客户拜访、面试、复盘……15 个内置模板，也能自己做 |
| 📖 **词库** | 人名、产品名、行业术语录一次，以后识别错了自动改对，翻译和纪要也按你的写法和译法来 |
| 🗣️ **同声传译** | 按住右 Ctrl（Mac 上是右 Option）说中文，松开后译成对方的语言，用语音说进会议；支持 5 档播报语速调节，电脑端支持「我的声音」云端跨语种音色克隆 |
| 📌 **会议便签** | 独立于会议的防共享悬浮便签（Windows / Mac），不开会也能从托盘或主窗口随时打开：默认深色半透明（支持 10%–100% 透明度与深浅外观一键切换），支持多标签、长文档滚动、Markdown 渲染预览（含可勾选待办、代码块、表格、目录跳转）与窗口置顶，默认对屏幕共享/录屏隐身 |
| 🎨 **明暗主题与界面缩放** | Windows、macOS、Android 三端统一支持**跟随系统 / 日间 / 夜间**主题实时切换，弹窗与浮层视觉一致；实时面板和悬浮字幕保持深色悬浮风格；桌面端支持 **80%–200% 整体界面缩放**，会议记录与实时面板的阅读文字大小各自独立互不影响 |
| 🔒 **隐私** | 语音识别、分辨说话人都在你的电脑上完成，录音不上传 |

## 看看它的样子

### 导入录音、视频和视频链接

会议记录左上角点击「导入音视频」，选择本地 WAV、MP3、M4A、MP4 等音视频文件，或粘贴视频链接（Android 端支持应用内选择本地音视频，也支持从系统录音机、微信、QQ、文件管理等直接「分享」或「用其他应用打开」导入会译）。识别复用已下载的 SenseVoice、Silero 和 CAM++ 模型，无需播放文件，支持取消。导入时支持在本机保留音频（Windows 端默认压缩归档为本地音频、Android 端留存本机 WAV，均永不上传云端），完成后记录保存在「未分组」，可查看与编辑逐字稿、点击任意一句定位原声回听、修改发言人、搜索、生成纪要和导出。

Windows 导入本地文件时先用系统自带解码器。若系统在送出任何音频前就解码失败，导入窗口会询问是否下载约 120 MB 的 FFmpeg 9.1。若识别已经收到音频，解码中断后会停止导入，请先转换文件格式再试。你同意后，会译校验 SHA-256，在本机提取音轨，并缓存已校验的组件供下次使用；原文件不会上传。拒绝或取消下载后，也可以先将文件转成 MP4、WAV 等常见格式再导入。命令行导入不自动下载此组件。

视频链接使用 [yt-dlp](https://github.com/yt-dlp/yt-dlp) 下载音轨，首次使用会自动下载官方 Windows 工具并验证官方 SHA-256。链接导入需要先安装 FFmpeg 并加入 PATH，例如运行 `winget install Gyan.FFmpeg` 后重新打开会译。网站支持和访问要求取决于 yt-dlp 与目标网站，当前每次导入一个视频。下载音轨在导入结束或取消后清理。 B 站链接遇到 HTTP 412 时会自动绕过代理直连重试一次，失败提示会显示 HTTP 状态码。

### 开会时：实时面板

单击任务栏右下角的会译图标，会弹出实时面板，点「开始会议」才开始收听，不会一点就录。开会时电脑声音和麦克风同时收听、分开识别：视频里的人在说、你在旁边也说，两边的话都会记下来；用音箱外放时，麦克风收到的回声会按内容自动去掉，同一句不会记两遍。在「设置 › 字幕 › 收听」里可以指定用哪个麦克风；开会中想闭麦，点面板或悬浮字幕右上角的麦克风按钮就行，关掉后只听电脑里的声音，再点一下重新开启。右键图标是常用入口的菜单。

<p align="center">
  <img src="docs/images/panel-ready.png" width="320" alt="实时面板：点「开始会议」开始收听">
  &nbsp;&nbsp;
  <img src="docs/images/tray-menu.png" width="200" alt="托盘右键菜单">
</p>

开始收听后，屏幕边上会出现一个深色小面板：上面是逐字稿，原文和译文对照，每句标出是谁说的、几点说的；切到「纪要」，能看到 AI 正在整理的要点。**点发言人的名字就能改名**，这场会里这个人的话和纪要都会换成新名字。两个人快速对话、中间不停顿时，会译会在句子结束、声音变了的地方切开；会议结束后还会用整场录音把发言人再校对一遍：所有人的声音放在一起重新分组，会议开头临时多出来的发言人会并回真正的人（录音校对完就删除，可以在设置里关掉）。面板不会抢走焦点，可以直接用系统截图键截下来；需要的话，也能在设置里让它在共享屏幕时对对方隐藏。

<p align="center">
  <img src="docs/images/panel-lines.png" width="380" alt="实时面板：逐字稿">
  &nbsp;&nbsp;
  <img src="docs/images/panel-notes.png" width="380" alt="实时面板：实时纪要">
</p>

<p align="center">
  <img src="docs/images/speaker-name.png" width="340" alt="在实时面板里点发言人的名字改名">
</p>

不想要面板的话，也可以换成屏幕底部的悬浮字幕：开会中点面板右上角的「字幕」就能切过去，字幕上点「面板」再切回来。

手动结束会议时（Windows / macOS / Android 三端一致），会译会先确认。点「结束会议」才会停止收听并保存记录；默认按 Enter（或手机端点「继续记录」）会继续记录，按 Esc 或关闭确认窗也一样。若面板正在倒计时，关闭确认窗不会取消自动结束；要取消倒计时，请点面板的「不结束，继续」。

<p align="center">
  <img src="docs/images/subtitle.png" width="760" alt="悬浮字幕">
</p>

在「设置」的语音识别模型中，选择本地识别后可调整识别线程数（1–8，默认 4）。线程少一些可降低处理器占用；结束会议后再调整，模型会重新加载。

实时面板的透明度菜单与会议记录的「Aa」各自独立调节文字大小，互不影响；高分屏下还可在「设置 › 通用」中调节 80%–200% 整体界面缩放及切换「跟随系统 / 日间 / 夜间」主题。悬浮字幕字号单独调整，也可在「设置 › 字幕」中修改。

### 开完会：纪要和逐字稿

每场会议自动存一份记录，直接列在所属分组下面，可以搜索。纪要里的时间都是**真实时间**：议题标会上的钟点，「周五前」「下周一」会换算成具体日期；待办事项带负责人和截止日期，点击「导出」可选择 Word 文档（.docx）、Markdown 或文本。Word 文档包含纪要、待办表格、发言人和双语逐字稿。Windows 窗口较窄时，会议标题、操作按钮、日期与时长、发言人入口分行显示；标题显示不全时，可悬停查看全文。

需要留存录音时，在桌面端「设置 › 会议」开启本机录音回听，默认关闭。会后保存的 `audio.m4a`（编码不可用时保存为 WAV）可在会议详情里用「打开录音文件」交给系统默认播放器，或用「在文件夹中显示」定位；逐字稿仍可点句回听。录音只保存在本机，从不同步，默认保留 30 天，可在设置中调整。可从「导出 ▾ → 另存录音…」按会议开始时间另存原格式副本；删除含录音的会议时，可先另存或连录音一起删除，取消或另存失败时保留原记录和录音。

纪要和逐字稿支持按段拖选文字、复制；Windows 与 Android 双端均支持编辑单句逐字稿的原文/译文（悬停或点击编辑按钮、右键或长按即可修改）以及删除误识别的句子，保存后立即同步并可用于重新整理纪要或导出；留存了本机音频的会议或导入音视频，点击逐字稿旁的播放图标即可精准定位到该句原声回听。左侧搜索框同时搜索标题、纪要、原文和译文，自动切换页签、滚动到匹配位置并高亮；用上下箭头或 Enter / Shift+Enter 查看前后匹配。发言人区始终保持一行，点击「管理发言人」可搜索姓名、改名，人数多时名单独立滚动。

左侧按「分组 → 会议」展示，点击分组箭头可展开或折叠。原先没有分组的历史会议自动放在「未分组」下面；自定义分组的「⋯」菜单可改名，空分组可以删除，含会议的分组需要先移出或删除会议（包括已归档会议）。「未分组」作为默认分组保留。

在桌面端分组的「⋯」菜单选择「绑定导出文件夹…」，分组名旁会显示导出标记。会后纪要定稿时，会译把纪要和双语逐字稿写入该文件夹，文件名为 `YYYY-MM-DD 标题.md`。重新整理纪要会更新该会议的导出文件；同名文件会加序号，不覆盖其他文件。绑定只在本机生效。移动会议后，下次生成纪要按新分组导出；移到未分组或取消绑定后不再导出，已导出的文件会保留。

会议的「⋯」及右键菜单支持移动分组、归档、恢复和删除。移动分组的子菜单里有「＋ 新建分组」，创建后会把会议移入新组，左侧分组标题旁的「＋」可直接建组。「未归档 / 全部 / 已归档」切换查看和搜索范围，「全部」包含归档会议，恢复时会回到原分组。按住 Ctrl（Mac 上是 ⌘）点击可逐场多选，按住 Shift 点击可跨展开的分组连续选择，右键已选会议可批量移动、归档或恢复；Android 端长按会议卡片进入多选。

长会议自动分块生成纪要，每次请求最多 24,000 字符，最多两路并发，再分层合并为完整纪要。短会议沿用单次请求；分块或合并失败时保留原纪要。

会议详情的页签是「纪要 · 整理稿 · 逐字稿」。**整理稿**介于两者之间：AI 通读逐字稿，去掉「嗯、那个、就是说」这类口头语，合并被停顿打断的半句，重新断句加标点，信息完整度接近逐字稿、读起来接近书面语，适合通读或转给没参会的同事。同一位发言人连续说的话合成一段，保留发言人和时间，点时间可回听原声；数字、日期、人名、结论一律不改，AI 改动了数字的段落会保留原话并标「保留原话」；疑似识别错误但词库没覆盖的词标成「待确认」，点开可对照逐字稿原文。在整理稿页签点「生成整理稿」生成，也可以在「设置 › AI 服务」打开「生成纪要时一并生成整理稿」（整理稿和逐字稿差不多长，会多消耗一份 AI 用量，默认关闭）。整理稿可单独导出为 Markdown 或纯文本，完整导出里也会带上。

<p align="center">
  <img src="docs/images/notes-weekly.png" width="560" alt="完整的会议纪要：议题、进展、计划、风险、结论、待办、术语">
</p>

逐字稿是双语对照的。外国同事说英文，你说中文，都能看懂：

<p align="center">
  <img src="docs/images/main-lines.png" alt="双语逐字稿，按发言人区分">
</p>

### 纪要模板中心

不同的会关心的东西不一样：周会看进展和风险，评审会看结论和待澄清问题，客户拜访看需求和承诺。选一个模板，AI 就按它的结构写；也可以复制一份，改成你们团队自己的格式。

<p align="center">
  <img src="docs/images/templates.png" alt="纪要模板中心">
</p>

### 词库：专有名词不再写错

识别模型不认识的人名、产品名、行业术语，录进词库一次，之后每场会议都按你的写法来：

- **识别后自动改对**：你列出的「常被听成」的写法一律替换；读音相同的错字也会改（「洗败」→「惜败」），两个字的词要读音完全相同，三个字以上可以容忍 zh/z、n/l、前后鼻音这类口音差别。实时字幕、逐字稿、导入的音视频、同声传译里你说的话都生效。
- **翻译按你的译法**：「网关」固定译成 gateway；免费翻译和 AI 翻译都遵守。
- **纪要按你的写法**：AI 写纪要时拿到词库，不会把名字写成别字。
- **越用越准**：逐字稿里选中认错的字，右键「改正并加入词库」，以后都按新写法改，还能顺手把这场会议里同样的错字全部改掉；AI 写纪要时发现的听错的人名和术语，在「人名与术语」里点「加入词库」就收下了。
- **项目词库（Windows / macOS / Android 三端支持）**：在词库里选择会议分组，例如「支付项目」。在开始收听前选好本次会议的分组，再点「开始收听」。识别纠错、翻译和纪要会用该项目的词条；有同名词时优先用启用的项目词，其他项目不受影响。从纪要收录词条或在逐字稿里纠错时，词条存入这场会议的项目；未分组会议才存入全局。
- **移动词条**：编辑词条时更改「所属范围」再保存，可在全局和各项目之间移动。目标有同名词时，确认后合并误听写法，保留目标已有的译法和说明。项目词条只保存在本机；导入、导出和词库同步只包括全局词条。
- **全局词库的原有分组**：原有词条、分组和纪要模板限定继续有效，也仍可编辑。把全局词条移入项目后，该词条随项目生效，不再受原来的模板限定。
- **疑似认错时让 AI 核对**（默认关闭）：一句话里有读音接近词条、但没到自动替换程度的字（「快越星球」之于「快乐星球」）时，才让大模型判断；只采纳改成词库写法的改动，改了别的字一律不要。实测 2 小时访谈约 1% 的句子会触发。
- **批量收录新词**：在词库点「从会议里找词」，勾选过去会议纪要里发现的人名与术语，再一次加入词库。
- **看得见改了什么**：被词库改过的字在逐字稿里带虚线下划线，鼠标停上去显示原来识别成什么。
- 窗口里可以「试一试」，输入一句话立刻看会被改成什么；支持导入导出，一行一条（`正确写法<TAB>常被听成|…<TAB>译法<TAB>说明`），方便团队共用一份行业词库。

<p align="center">
  <img src="docs/images/glossary.png" width="760" alt="词库：正确写法、常被听成、译法、说明，以及试一试">
</p>

### 翻译源

正在说的话边说边翻，用免费翻译，不用注册：腾讯交互翻译、火山翻译、Google 翻译、Yandex 翻译、必应翻译。默认「自动」，按速度依次尝试，哪个被限流就先歇着、换下一个，所以 Google 在国内连不上也不影响。也可以在「设置 › 字幕 › 翻译源」固定用其中一个，或者选「AI 大模型」让正在说的话也交给你的大模型翻译（更准，但更耗额度）。说完的整句，接入了大模型就由大模型翻译，没接入时用免费翻译。也可以在同一个下拉框直接选已添加的某个 AI 模型，它优先用于实时字幕、整句和同传回说；这个模型暂时用不了时，整句和同传回说改用默认 AI 服务。删除所选服务后，翻译源会切回「自动」。

### 用你自己的大模型

纪要和整句翻译需要一个大模型。选平台、填 API key 就能用，Base URL 会自动填好，模型列表一键获取：DeepSeek、阿里云百炼（通义千问）、火山方舟（豆包）、蚂蚁百灵、Kimi、智谱、MiniMax、腾讯混元、百度千帆、硅基流动、UCloud、OpenAI、OpenRouter、本地 Ollama，或者任何兼容 OpenAI 接口的服务。不接大模型也能用：字幕、翻译、会议记录都照常工作，只是没有 AI 纪要。

使用本地模型时，在「设置 › AI 服务」添加服务，平台选择「本地 Ollama」。Base URL 可以填 `http://localhost:11434`、局域网地址（例如 `http://192.168.1.20:11434`），或完整的兼容接口地址。根地址会自动补全 `/v1`，已有路径保持填写值。API key 可留空，点击「获取模型列表」选择已下载的模型，再点「保存并验证」。

<p align="center">
  <img src="docs/images/settings-ai.png" width="560" alt="AI 服务设置">
</p>

### 同声传译：让对方听懂你

按住右 Ctrl 说中文，松开后会译把它译成对方的语言，用语音通过虚拟麦克风说进会议，对方在会议软件里直接就能听到。虚拟麦克风可以在设置里一键安装，打开同声传译时会自动切换系统麦克风，关掉时再切回来。没翻译成功的话，这句绝不会说出去。

Windows 端支持在「设置 › 同声传译 › 播报声音」中开启**我的声音（云端跨语种音色克隆）**：接入**硅基流动**、**阿里云百炼**与 **MiniMax** 三大平台（自动复用已配置的同平台 AI 服务 API key，也支持单独配置并经 Windows DPAPI 加密保存），可直接录制参考语音、导入本地音频或粘贴已有音色 ID 立即试听；当云端服务不可用时自动无缝回退到蚂蚁百灵或 Windows 本地语音。

<p align="center">
  <img src="docs/images/settings-speak.png" width="560" alt="同声传译设置">
</p>

## 安装和上手

界面支持简体中文、繁體中文、English、日本語和한국어，默认跟随系统。在「设置 › 通用 › 界面语言」选择后立即生效，已打开的窗口和托盘菜单同步更新。字幕翻译与纪要输出语言可以分别设置。

1. 下载 [**HuiYi-Setup.exe**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Setup.exe)，双击安装，可以自己选安装位置。安装向导支持高 DPI 缩放和说明文字自动换行。不需要管理员权限，也不用另装 .NET。
2. 第一次打开会下载约 260 MB 的本机识别模型，下载完会自动校验。
3. 开会时单击任务栏右下角的会译图标，在弹出的面板上点「开始会议」（或者点主界面的「开始收听」），字幕就出来了。想单击图标就直接开始，在「设置 › 通用」里打开对应开关。
4. 想要 AI 纪要：在「设置 › AI 服务」里选一个平台，填上 API key。
5. 想要同声传译：在「设置 › 同声传译」里一键安装虚拟麦克风，然后打开开关。

会译会自己检查新版本：每 6 小时去 GitHub 看一次，发现新版本时弹窗告诉你更新了什么，点「立即更新」才下载并重启，点「下次提醒」就先不管；也可以在「设置 › 通用」里点「检查更新」。

<p align="center">
  <img src="docs/images/update.png" width="420" alt="发现新版本弹窗">
</p>

> 也有免安装版 `HuiYi.App-win-Portable.zip`，解压到任意文件夹就能用，同样会自动更新。

## Mac 端

Mac 版和 Windows 版功能一致（支持 macOS 14.2 及以上，Apple 芯片和 Intel 都有）：会议软件、网页和视频里的声音直接从系统里听，不用装任何驱动；麦克风同时在听；实时字幕和翻译、分清谁在说话、AI 纪要和追问、待办中心、模板、词库、导入音视频、会中截图、云同步全都有。会译平时待在屏幕顶部的菜单栏里，程序坞里也有图标，点开就是会议记录。

<p align="center">
  <img src="docs/images/mac-main.png" alt="Mac 版会议记录：AI 写好的纪要，议题时间线、结论和待办">
</p>

<p align="center">
  <img src="docs/images/mac-panel.png" width="320" alt="Mac 版实时面板：逐字稿、同声传译状态和打字转译">
  &nbsp;&nbsp;
  <img src="docs/images/mac-settings-speak.png" width="400" alt="Mac 版同声传译设置：按住右 Option 说话、BlackHole 虚拟麦克风、播报声音">
</p>

<p align="center">
  <img src="docs/images/mac-import.png" width="440" alt="Mac 版导入音视频：选择文件、拖进窗口或粘贴视频链接">
  &nbsp;&nbsp;
  <img src="docs/images/mac-meeting-prompt.png" width="330" alt="开会检测：腾讯会议开始通话时，提醒开始记录">
</p>

### 安装

1. 下载 [**HuiYi-mac-arm64.dmg**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-arm64.dmg)（Apple 芯片：M1 及之后）或 [**HuiYi-mac-x64.dmg**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-x64.dmg)（Intel 芯片），打开后把 HuiYi 拖进「应用程序」。自带运行环境，不用另装 .NET。
2. **第一次打开**：会译没有上架 App Store，也没有付费的 Apple 开发者签名，所以系统第一次会拦下，提示「无法验证开发者」。点「完成」，然后打开「系统设置 › 隐私与安全性」，在页面底部点「仍要打开」，输入开机密码确认即可，以后正常打开。也可以在「终端」里运行一次：

   ```bash
   xattr -dr com.apple.quarantine /Applications/HuiYi.app
   ```

3. 按首次引导下载约 260 MB 的本机识别模型，并按提示授权：
   - **麦克风**、**系统录音**：收听你和会议里对方的声音，开始收听时系统会问一次；
   - **输入监控**：同声传译按住右 Option 说话时需要；
   - **屏幕录制**：「截取画面」时需要。

   这几项在「系统设置 › 隐私与安全性」里打开后，需要重新打开一次会译才生效（这是 macOS 的规定）。

<p align="center">
  <img src="docs/images/mac-setup.png" width="560" alt="Mac 版首次引导：同声传译这一步">
</p>

### 和 Windows 版不同的地方

- **同声传译**按住**右 Option** 说话（也可以在设置里改成右 Command）。虚拟麦克风用免费开源的 [BlackHole 2ch](https://existential.audio/blackhole/)：在设置里点下载安装，装好后如果提示还没生效，在「终端」运行 `sudo killall coreaudiod` 或重启电脑。打开同传后，会译把系统默认麦克风切到 BlackHole，会议软件的麦克风选「默认」即可；关掉同传或退出会译时自动切回。
- **导入音视频**：MP3、M4A、WAV、FLAC、MP4、MOV 等用系统自带解码器读取；MKV、WebM 等格式和部分视频链接需要 FFmpeg（`brew install ffmpeg`）。视频链接首次使用会自动下载 yt-dlp 并校验 SHA-256。
- **会中截图**用的是系统自带的框选截图：拖动框选区域，按空格改为截取整个窗口，按 Esc 取消。
- **开机自启**在「设置 › 通用」里打开，登录后会译在菜单栏待命，不打开窗口。
- **自动更新**：和 Windows 版一样，每 6 小时检查一次新版本，弹窗告诉你更新了什么，点「立即更新」才下载并重启；也可以在「设置 › 通用」或菜单栏菜单里检查。每个版本都用同一个签名，更新后已经授予的权限不用重新打开，也不会再被系统拦一次。0.6.18 还没有这个功能，从它升级需要手动下载一次新版本，拖进「应用程序」替换。

## Android 端

Android 端面向**线下会议、面对面访谈与现场课程记录**（支持 Android 8.0 及以上）：通过手机麦克风和前台服务持续收听，语音识别与说话人区分都在本机完成，录音不上传。

<p align="center">
  <img src="docs/images/android-ready.png" width="230" alt="Android 端首页：模型就绪、模板选择与实时翻译开关">
  &nbsp;&nbsp;
  <img src="docs/images/android-notes.png" width="230" alt="Android 端会议纪要：概要、议题时间线、结论与待办">
  &nbsp;&nbsp;
  <img src="docs/images/android-lines.png" width="230" alt="Android 端双语逐字稿：发言人区分与中英对照">
</p>

- **本机识别与说话人区分**：复用 SenseVoice、Silero VAD 与 CAM++ 模型，首次使用按引导下载并校验 SHA-256；支持实时区分发言人、点名改名与合并，以及会后用整场录音重新分人。
- **实时双语字幕与免费翻译**：支持中、英、日、韩、粤语识别；正在说的话支持腾讯交互翻译、火山翻译、Google 翻译、Yandex 翻译、必应翻译（支持自动轮询）或你自己的大模型，也可以在仅需本地转写时关闭实时翻译。
- **AI 会议纪要与模板**：内置 15 个常用模板并支持新建、复制和编辑自定义模板；支持开会时实时更新纪要和会后整场生成（含长会议分块），兼容主流大模型及局域网本地 Ollama 服务，API key 通过系统 `AndroidKeyStore`（AES-GCM）加密保存在应用私有目录。
- **词库**：支持分组管理、按纪要模板作用域生效、拼音近似纠错、长按逐字稿「改正并加入词库」，以及内置「试一试」与 TSV 导入导出（格式与桌面端一致）。
- **本地音视频导入与系统分享接收**：调用系统 `MediaExtractor` / `MediaCodec` 解码手机里的本地音视频文件并离线转写，无需播放，支持随时取消；已注册为系统音频/视频的「分享」和「打开方式」接收方，可直接从小米录音机、微信、QQ、文件管理等一键分享至会译自动导入并留存回听音频。
- **记录管理、导出与双端互通**：支持自定义分组、归档与全文搜索跳转；可分享导出 Word（`.docx`）、Markdown（`.md`）、纯文本（`.txt`）和会话包（`.zip`），并支持导入桌面端的 `session.json` 或 `.zip` 会话包，把会议记录带到另一端继续查看或生成纪要。

### Android 系统级限制

受 Android 系统权限与音频隔离限制，Android 端**不包含**以下两项仅桌面端提供的能力：

- **不支持线上会议软件内录**：Android 不允许普通应用直接录制腾讯会议、Zoom、微信语音等 VoIP 通话的对端下行音频（线下会议或设备外放可通过麦克风收音）。
- **不支持同声传译**：Android 无法注册系统级虚拟麦克风向通话应用注入合成语音。

## 免费跨端云同步（Windows / Mac ↔ Android）

会译支持通过你自己的 **WebDAV 网盘** 或 **S3 兼容对象存储**（免费**坚果云**、**阿里云 OSS**、**腾讯云 COS**、免费 10 GB **Cloudflare R2**、群晖/飞牛 NAS、Alist/OpenList、MinIO 等）在 Windows 电脑与 Android 手机间自动双向同步：**无订阅费、无官方服务器，完全由你自己掌控**。

- **同步范围**：已结束的会议记录（逐字稿、译文、发言人姓名、AI 纪要）、会议分组与归档状态、专有名词词库、自定义纪要模板。
- **不会上传**：正在录制中的会议、临时录音、以及你的 AI 服务 API key。
- **可选端到端加密（E2EE）**：开启后所有同步文件会先在本机用 AES-256-GCM 加密再上传，连云盘或对象存储服务商也无法读取内容（所有设备填写同一加密口令即可）。

### 方式一：免费坚果云 WebDAV（最推荐，1 分钟配好）

坚果云免费版每月提供 1 GB 上传 / 3 GB 下载流量，会译仅同步压缩后的纯文本数据（百场会议不足 5 MB），免费额度完全够用：

1. **在坚果云生成专用应用密码**：
   - 登录 [坚果云网页版](https://www.jianguoyun.com/) → 点击右上角账号 → **账户信息** → **安全选项**。
   - 拉到最下方 **第三方应用管理** → 点击 **添加应用**（名称填 `HuiYi`）→ 点击 **生成密码** 并复制。
2. **在 Windows 与 Android 端开启同步**：
   - 打开 **设置 › 云同步**，服务类型选 **坚果云（WebDAV · 免费推荐）**（服务器地址自动填为 `https://dav.jianguoyun.com/dav/`）。
   - 填写你的**坚果云邮箱账号**、刚刚生成的**应用密码**（注意不是登录密码），按需勾选**端到端加密**并设置口令。
   - 点击 **保存并测试连接**，验证通过后自动开启同步并完成首次同步。

### 方式二：对象存储（阿里云 OSS / 腾讯云 COS / Cloudflare R2 / 通用 S3・MinIO）

在 **设置 › 云同步** 中切换对应的服务类型，填入参数后点击 **保存并测试连接** 即可：

| 服务类型 | Endpoint 地址示例 | Bucket 要求 | Region | Path-Style |
|---|---|---|---|---|
| **阿里云 OSS** | `https://oss-cn-hangzhou.aliyuncs.com` | 你的存储桶名 | 留空自动识别（如 `cn-hangzhou`） | **关闭**（虚拟主机模式） |
| **腾讯云 COS** | `https://cos.ap-shanghai.myqcloud.com` | 必须带 `-APPID`（如 `huiyi-1250000000`） | 留空自动识别（如 `ap-shanghai`） | **关闭**（虚拟主机模式） |
| **Cloudflare R2**（免费 10 GB） | `https://<AccountID>.r2.cloudflarestorage.com` | 你的 R2 桶名 | `auto` | **开启** |
| **通用 S3 / MinIO** | `https://s3.amazonaws.com` 或 `http://NAS_IP:9000` | 你的桶名 | 如 `us-east-1` | 自建 MinIO **开启** |

> 安全建议：为对象存储创建**仅限当前同步存储桶读写权限**的子账号密钥（阿里云 RAM / 腾讯云 CAM / Cloudflare R2 API Token），不要使用主账号全权限密钥。开启同步前需先填写完整同步信息并通过连接验证。

## 隐私：什么会离开你的电脑

| 内容 | 去哪里 |
|---|---|
| 会议声音、录音 | **不离开电脑**。识别和分辨说话人都在本机完成 |
| 识别出的文字 | 打开翻译时发给你选的翻译源（免费翻译或你的大模型）；接了大模型时发给你自己选的大模型，用来写纪要 |
| 同声传译时你说的话 | 先在本机识别成文字，再把文字送去翻译；用蚂蚁百灵时，译文会发给它合成语音；开启「我的声音」时，复刻参考音频与待播报译文会发给你选择的云端音色平台合成语音 |
| API key 与同步凭据 | 只存在本机，用 Windows DPAPI / macOS 钥匙串 / AndroidKeyStore 加密保护，不会写入设置、日志或导出文件 |
| 云同步数据（仅在用户主动开启后） | 同步到用户自己配置的 WebDAV 网盘或 OSS/COS/S3 存储桶（支持本地端到端加密，不经过任何官方服务器） |

## 数据放在哪

| 内容 | 位置 |
|---|---|
| 设置、会议记录（`Sessions\<id>\session.json`，格式与 Cicada 相同） | `%APPDATA%\HuiYi` |
| 自定义分组与归档状态 | `%APPDATA%\HuiYi\Sessions\organization.json` |
| 项目词库 | `%APPDATA%\HuiYi\glossary.projects.json`（全局词条和原模板限定仍保存在 `glossary.json` 和 `glossary-groups.json`） |
| 各 AI 服务的 API key（每个服务一个文件，DPAPI 加密，只有当前 Windows 用户能解开） | `%APPDATA%\HuiYi\keys\` |
| 识别模型、调试日志（日志里没有对话内容和 key） | `%LOCALAPPDATA%\HuiYi` |

Mac 上，设置和会议记录在 `~/Library/Application Support/HuiYi`，识别模型、本机录音和调试日志在其中的 `Local` 文件夹，API key 存在 macOS 钥匙串里。

## 命令行（给脚本和 AI 助手）

安装包里自带 `huiyi` 命令，Windows 和 Mac 都有。在 设置 → 通用 → 命令行工具 里一键加进 PATH 后，脚本和 AI 助手就能读你的会议记录：

```
huiyi list --limit 5 --json
huiyi notes latest --json
```

读记录不需要打开会译；生成纪要、追问、翻译、导入这类要用到识别和 AI 的事，会译没开会自动在后台启动。完整命令、JSON 输出和给 AI 助手的提示词见 [docs/cli.md](docs/cli.md)。

## 开发

Windows 桌面端需要 .NET 8 SDK；Mac 端需要 .NET 8 和 .NET 10 SDK（Avalonia 的 XAML 生成器要用 SDK 10 的编译器）及 Xcode 命令行工具；Android 端需要 .NET 10 SDK 及 `android` 工作负载（`dotnet workload install android`）。README 里的截图用演示数据生成：`HuiYi.exe --snapshot <目录> --demo`（Mac 端同样支持这个参数）。

```powershell
# Windows 桌面端
dotnet build HuiYi.sln
dotnet test tests/HuiYi.Tests                      # 单测（含从 Cicada 移植的用例与跨平台测试）
dotnet run --project src/HuiYi -- --show main      # 运行；--listen 启动即收听，--show main|settings|setup
                                                        # --feed <音频> 用文件代替系统声音；--snapshot <目录> 把各窗口渲染成 PNG
powershell -File scripts/package.ps1                    # 本地打包：artifacts\HuiYi-Setup.exe 安装向导 + 免安装 zip
powershell -File scripts/release.ps1 0.2.0              # 发版：改版本号、测试、打 tag 推送；GitHub Actions 打包并发布 Release

# Mac 端
scripts/mac-dev-cert.sh                                 # 每台 Mac 一次：建本地签名证书，重新编译后系统权限不用重新授予
scripts/mac-app.sh                                      # 编译成 HuiYi.app 并启动；--show main|settings|setup、--listen、--feed <音频>
scripts/package-mac.sh 0.2.0                            # 本地打包（需要 vpk）：artifacts/HuiYi-mac-arm64.dmg + HuiYi-mac-x64.dmg（自带 .NET），
                                                        # 以及 artifacts/mac-releases/ 里的自动更新包；HUIYI_UPDATE_FEED=<目录> 让应用从本地目录取更新

# Android 端
dotnet build src/HuiYi.Android/HuiYi.Android.csproj -f net10.0-android
powershell -File scripts/package-android.ps1            # 本地打包：artifacts\HuiYi-Android-arm64.apk + HuiYi-Android-x64.apk
```

不带界面检查引擎：`tools/HuiYi.Cli`

```powershell
huiyi-cli models                        # 下载 / 校验模型
huiyi-cli transcribe <音频>             # 整段识别一次
huiyi-cli listen <音频> [目标语言]       # 在文件上跑完整的听写 + 翻译链路
huiyi-cli loopback <音频> [目标语言]     # 在扬声器上播放，同时采集系统声音识别（真实路径）
huiyi-cli mic <音频> [目标语言]          # 播进 VB-CABLE，再从 CABLE Output 当麦克风采集识别
huiyi-cli both <对方音频> <我的音频>     # 软件里的真实收听：扬声器放一段、虚拟麦克风放一段，两路混合识别
huiyi-cli translate <文本> <源> <目标>
huiyi-cli dialog <输出.wav>             # 用两个 Windows 语音合成一段两人对话（测发言人区分）
huiyi-cli voices | say <文本> <语言> | micusers
```

目录：

```
src/HuiYi.Core              跨平台引擎，不含界面：识别、发言人区分、翻译、AI 服务（OpenAI 兼容）、纪要、会议记录
src/HuiYi.Platform.Windows  Windows 平台实现：WASAPI 采集、音视频解码、DPAPI 密钥库、虚拟麦克风同声传译
src/HuiYi.Platform.Mac      Mac 平台实现（C# + Swift）：Core Audio 进程抓取、AVFoundation 解码、钥匙串、BlackHole 同声传译
src/HuiYi.Mac               Mac Avalonia 界面：菜单栏、实时面板、悬浮字幕、会议记录、设置、首次引导
src/HuiYi                     Windows WPF 界面：托盘、实时面板、悬浮字幕、会议记录、设置、首次引导向导
src/HuiYi.Android           Android 端应用：麦克风前台服务、MediaCodec 离线导入、AndroidKeyStore 与原生界面
tests/                      单测
tools/                      命令行检查工具
scripts/package.ps1         Windows 本地打包
scripts/package-android.ps1 Android 本地打包
scripts/package-mac.sh      Mac 本地打包
```

## 致谢与许可

Apache-2.0，见 `LICENSE`。部分处理逻辑（大模型调用约定、纪要提示词、断句合并、会议结束判断、发言人聚类规则等）移植自开源 macOS 应用 [Cicada](https://github.com/wquguru/cicada)（Apache-2.0），界面与产品形态为本项目自行设计，与该项目无隶属关系。移植内容和第三方组件的完整清单见 `NOTICE`。
