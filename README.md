<p align="center">
  <b>English</b>
  &nbsp;·&nbsp;
  <a href="README.md">简体中文</a>
  &nbsp;·&nbsp;
  <a href="https://huiyi.cturing.cn/?lang=en">🌐 Website</a>
</p>

<p align="center">
  <img src="assets/icon.svg" width="112" alt="HuiYi">
</p>

<h1 align="center">HuiYi (会译)</h1>

<p align="center">
  <b>Free, open-source, local-first AI meeting assistant for macOS, Windows &amp; Android.</b><br>
  Driver-free system audio + mic capture, real-time bilingual captions, local speaker diarization,<br>
  AI meeting notes &amp; Q&amp;A, push-to-talk simultaneous interpretation, and free E2EE cloud sync.
</p>

<p align="center">
  <a href="https://huiyi.cturing.cn/?lang=en"><b>🌐 Official Website</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-arm64.dmg"><b>⬇ macOS (Apple Silicon)</b></a>
  (<a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-x64.dmg">Intel</a>)
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Setup.exe"><b>⬇ Windows</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Android-arm64.apk"><b>⬇ Android</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/LingyiChen-AI/huiyi/releases">All Releases</a>
</p>

<p align="center">
  macOS 14.2+ (Apple Silicon &amp; Intel) · Windows 10/11 · Android 8.0+ · Apache-2.0 · Zero Subscriptions · No Meeting Bots
</p>

<p align="center">
  <img src="docs/images/mac-main.png" alt="HuiYi macOS workspace: AI meeting notes, timeline, action items, AI Q&amp;A, and folder organization">
</p>

---

## Why HuiYi?

Most AI meeting assistants join your calls as an awkward bot, lock basic features behind $20/mo subscriptions, or upload raw meeting audio to third-party servers. On macOS, listening to system audio also typically requires configuring virtual audio drivers first.

**HuiYi** runs speech recognition and speaker separation locally by default, captures system audio directly without bots or plugins, lets you bring your own AI API key (or 100% local Ollama), and syncs across **macOS, Windows, and Android** using your own WebDAV or S3-compatible storage.

You can pause during a meeting. Speech already captured is kept in the transcript, and speech after resuming starts a new segment. While listening, **Keep screen awake during meetings** stays on by default across Windows, macOS, and Android (toggleable in Settings), and all three platforms let you independently adjust live transcript/notes text size (`Aa`) and saved meeting reading text size (80%–200%).

| Capability | What HuiYi Does |
| --- | --- |
| 🎧 **Driver-Free Capture** | Captures Zoom, Microsoft Teams, Google Meet, Feishu, DingTalk, browsers, and videos alongside your microphone with echo cancellation — via **Core Audio Process Tap** on macOS 14.2+ and **WASAPI loopback** on Windows. Zero virtual drivers needed to listen. |
| 🌍 **Local Offline or Remote ASR** | Runs **sherpa-onnx** locally: **SenseVoice** (ultra-fast ZH/EN/JA/KO/YUE) or hot-swappable **Whisper Base / Small** (~99 languages) with tunable CPU threads (1–8). Prefer not to download a 240 MB+ model? Switch to lightweight **Remote ASR** (Groq, OpenAI, SiliconFlow, etc. — only ~1.8 MB Silero VAD needed) or run local live transcription with cloud post-refinement. All three platforms (Windows, macOS, and Android) also support **Soniox** for live transcription and whole-file imports. |
| 👥 **Local Speaker Diarization & Voiceprints** | Local **3D-Speaker CAM++** separates speakers live and refines post-meeting. Enroll recurring speakers in a **cross-meeting voiceprint library** (stores embedding vectors only, never raw audio) synced encrypted across devices, with one-click anonymous export mode. |
| 🗣️ **Push-to-Talk Simultaneous Interpretation** | Hold **Right Option** on macOS (routes through free open-source **BlackHole 2ch** with automatic mic switching) or **Right Ctrl** on Windows (**VB-CABLE**) to speak in your native language and broadcast translated speech back into the call. On macOS, you can also type in the live panel to speak translated TTS, and optionally enable cross-lingual voice cloning. |
| 💬 **AI Meeting Notes, Q&amp;A &amp; Global Todos** | 15+ customizable note templates (add your own sections and place each under every topic or at the end of the meeting notes), single-session &amp; cross-meeting folder **AI Q&amp;A** with timestamp citations, **Global Todo Center** with `.ics` calendar export, starred transcript lines, personal scratchpad, and mid-meeting screenshot/photo multimodal OCR. |
| 📁 **Workflow &amp; Multi-Format Exports** | Resume interrupted meetings in place, multi-select merge related sessions into one unified summary, auto-export Markdown to a local folder for **Obsidian / Logseq**, and export Word (`.docx`), Markdown, standalone HTML, TXT, and bilingual `.srt` / `.vtt` subtitles. HTML lets you switch between notes, cleaned text and the transcript offline, and prints all available views. It keeps screenshot filenames and captions. Choose **with images** to embed available screenshots and photos in the same file for offline viewing. Word, Markdown, HTML, and TXT exports omit the built-in **Names &amp; terminology** proofreading section, which you can still view in the app. Exports and new local recordings use `Title_YYYY-MM-DD` with the meeting’s local start date. |
| 🧹 **Clean Copy (整理稿)** | A third tab between notes and transcript: the AI removes filler words and stutters and fixes broken sentences, paragraph by speaker with timestamps you can click to replay. Numbers, names and conclusions are never changed (a paragraph whose numbers changed keeps the original words), and doubtful words are flagged for you to check against the transcript. Export as Markdown or plain text. |
| 🎧 **Optional Local-Only Audio Replay** | Off by default and never synced to the cloud. When enabled, stores compressed local audio (`Title_YYYY-MM-DD.m4a` / WAV) with configurable retention days so you can click any transcript sentence to replay the original voice. If live recognition falls behind, the recording keeps its original timing even when subtitles miss some speech. On Windows, new recordings can reduce loudspeaker echo when the native library is available. |
| ☁️ **Free Tri-Platform E2EE Sync (BYOS)** | Zero official servers and zero fees. Sync completed meetings, folders, todo checkmarks, glossaries, templates, and voiceprint vectors across **macOS, Windows, and Android** via your own WebDAV (Nextcloud, NAS, Nutstore) or S3-compatible bucket (Cloudflare R2 10 GB free, MinIO, AWS S3, Aliyun OSS, Tencent COS) with optional **AES-256-GCM** end-to-end encryption and 6-digit PIN QR pairing to Android. |
| 🌐 **5-Language UI** | Built-in **English**, **Simplified Chinese**, **Traditional Chinese**, **Japanese**, and **Korean** UI (follows system language by default; switchable in `Settings › General`). |

Merging meetings across Windows, macOS, and Android also joins their local recordings on the original timeline. If any meeting lacks a local recording or the gaps add up to more than two hours, the merged record has no audio. Select **Keep original meetings and recordings** to keep the source records as well.

---

## Screenshots

### macOS Native Desktop (Apple Silicon &amp; Intel)

<p align="center">
  <img src="docs/images/mac-panel.png" width="320" alt="macOS dark live panel with bilingual captions, push-to-talk interpretation, and text-to-speech bar">
  &nbsp;&nbsp;
  <img src="docs/images/mac-settings-speak.png" width="400" alt="macOS simultaneous interpretation settings with Right Option hotkey and BlackHole 2ch">
</p>

<p align="center">
  <img src="docs/images/mac-import.png" width="440" alt="macOS local audio/video file and video URL import">
  &nbsp;&nbsp;
  <img src="docs/images/mac-meeting-prompt.png" width="330" alt="Non-intrusive meeting detection prompt on macOS">
</p>

### Windows Desktop

In a narrow meeting records window, the title, action buttons, date and duration, and speaker controls appear on separate rows. Hover over a clipped title to read it in full.

The meeting list across Windows, macOS, and Android opens with its groups collapsed and Ungrouped pinned at the top. Other groups are ordered by their newest meeting in the current view. Search expands matching groups; clearing it restores the previous folds. The move-to-group menus and the group picker next to **Start listening** list Ungrouped first, then group names in one alphabetical order, using pinyin for Chinese and ignoring case for Latin letters.

If the transcript shows one person as multiple speakers (Windows, macOS, and Android), tap or click their name and choose **Merge into another speaker…**. Compare the line counts and speaking times before confirming. For a finished meeting, the same menu can undo the latest merge until a later speaker or notes edit makes it unavailable. Merges made during a live meeting cannot be undone.

<p align="center">
  <img src="docs/images/panel-lines.png" width="380" alt="Windows dark live panel bilingual transcript">
  &nbsp;&nbsp;
  <img src="docs/images/panel-notes.png" width="380" alt="Windows live AI meeting notes">
</p>

<p align="center">
  <img src="docs/images/subtitle.png" width="760" alt="Floating desktop bilingual subtitle bar">
</p>

### Android Mobile

<p align="center">
  <img src="docs/images/android-ready.png" width="230" alt="Android home screen">
  &nbsp;&nbsp;
  <img src="docs/images/android-notes.png" width="230" alt="Android AI meeting notes">
  &nbsp;&nbsp;
  <img src="docs/images/android-lines.png" width="230" alt="Android live bilingual transcript">
</p>

---

## Quick Start

### macOS (14.2+, Apple Silicon &amp; Intel)

1. Download [**HuiYi-mac-arm64.dmg**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-arm64.dmg) (Apple Silicon M1–M4) or [**HuiYi-mac-x64.dmg**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-mac-x64.dmg) (Intel) and drag **HuiYi** into `/Applications`. Runtime is bundled (no separate `.NET` install needed).
2. **First launch (unnotarized open-source build)**: macOS Gatekeeper may block the first open. Go to **System Settings › Privacy &amp; Security** and click **Open Anyway**, or run once in Terminal:
   ```bash
   xattr -dr com.apple.quarantine /Applications/HuiYi.app
   ```
3. Follow the 5-step onboarding wizard to pick Local ASR (~260 MB on-device model) or Remote ASR, grant **Microphone** &amp; **System Audio Recording** permissions, and optionally install free open-source [BlackHole 2ch](https://existential.audio/blackhole/) if you want push-to-talk simultaneous interpretation.
4. Built-in **Velopack** auto-updates check every 6 hours and use a consistent signature so macOS permissions are preserved across updates.

### Windows (10 / 11, x64)

1. Download and run [**HuiYi-Setup.exe**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Setup.exe) (no admin rights or separate `.NET` needed), or extract `HuiYi.App-win-Portable.zip`.
2. Download the on-device model (or choose Remote ASR) in the setup wizard.
3. Click the system tray icon and press **Start Meeting** for live bilingual captions &amp; AI notes.

To use **Soniox** (supported on Windows, macOS, and Android), download a local speech recognition model first. HuiYi uses it for echo checks, fallback if Soniox fails during live transcription, post-meeting speaker review, and push-to-talk interpretation. In **Settings › Subtitles › Speech recognition model**, choose **Soniox Live**, enter your Soniox API key, and click **Save &amp; apply**. The defaults are model `stt-rt-v6`, language `auto`, and **Continuous connection (experimental)** off. Change these settings between meetings.

HuiYi sends meeting audio and glossary hints to Soniox for live transcription. Soniox may charge for usage; continuous mode is billed for the full connection, including silence. In continuous mode, HuiYi sends up to the five most recent transcribed sentences as context when it connects or reconnects. Audio segments already uploaded are not sent to Soniox for transcription again.

With **Soniox Live** selected, **Import media** also uses Soniox for files you pick or drop (and for audio downloaded from video links on desktop). Confirm the upload before HuiYi sends the full audio track and any enabled glossary hints to `api.soniox.com`. Soniox bills by audio duration. Imports use `stt-async-v6` regardless of the live model and keep a local replay copy only if selected. HuiYi does not automatically submit another job if Soniox's response leaves its creation uncertain.

### Android (8.0+)

1. Install [**HuiYi-Android-arm64.apk**](https://github.com/LingyiChen-AI/huiyi/releases/latest/download/HuiYi-Android-arm64.apk) (or `HuiYi-Android-x64.apk` for x86_64 tablets/emulators).
2. Designed for in-person meetings, face-to-face bilingual conversations, lectures, and local audio/video import (via MediaCodec or OS Share sheet).
3. Scan the encrypted 6-digit PIN QR code generated on your macOS/Windows desktop to import AI &amp; cloud sync configs in one tap.

> **Android OS Note**: Due to Android audio isolation restrictions, Android captures via 48 kHz microphone and does not include desktop-only internal VoIP loopback capture or virtual-mic speak-back.

---

**Meeting notes templates.** With the topic timeline on, each topic starts with a one-sentence overview and up to four discussion points timestamped from the transcript, followed by any custom sections for that topic. Turning off the whole-meeting summary leaves the topic overviews in place. Turning off the timeline moves the topic sections to the end of the notes, before the whole-meeting sections.

Templates no longer generate the built-in fishbone cause analysis. You can still view and export fishbone analyses in saved notes and use custom sections for cause analysis.

**Review glossary terms (Windows, macOS, and Android).** Open **Review terms** in a meeting's notes, or **Find terms in meetings** in the glossary. You can edit new terms, add missing mishearings, or compare similar entries before saving to the project or global glossary. If the notes or glossary changed after you opened the review, HuiYi shows the updated candidates before you save. The original notes stay unchanged.

## Bring Your Own AI (or Use 100% Free / Local Ollama)

- **Zero API Key Required**: Offline ASR, speaker diarization, 5 free built-in translators (Google, Bing, Yandex, Tencent, Volcano — automatic fallback), glossary correction, and transcript/subtitle exports work out of the box.
- **15+ OpenAI-Compatible Presets**: OpenAI, OpenRouter, TrustedRouter, MartLLM, DeepSeek, Groq, SiliconFlow, Qwen, Doubao, Kimi, GLM, MiniMax, local **Ollama** (`http://localhost:11434`), or any OpenAI-compatible endpoint.

---

## Privacy &amp; Data Architecture

| Data | Where It Goes |
| --- | --- |
| Meeting audio &amp; recordings | Stays on your device in offline mode. Remote ASR and cloud refinement send audio to the configured provider; Soniox receives meeting audio during live transcription or the full audio track after you confirm an import. Optional local replay recordings are never synced to the cloud. |
| Transcript text | Sent to the translation engine or LLM provider you configure. With Soniox's experimental continuous connection enabled, up to five recent transcribed sentences also go to Soniox as context on connection or reconnection. |
| Glossary hints | Sent to Soniox when the glossary is enabled for Soniox live transcription or a confirmed file import. |
| API keys &amp; sync credentials | Encrypted locally via **macOS Keychain**, **Windows DPAPI**, or **AndroidKeyStore (AES-GCM)**. Never written to plain configs, exports, or logs. |
| Cloud sync (opt-in) | Syncs directly to your own WebDAV or S3-compatible bucket with optional **AES-256-GCM** client-side encryption. Zero official servers. |

---

## Building from Source

```bash
# Architecture
src/HuiYi.Core              # Shared cross-platform engine: ASR, diarization, translation, LLM, notes, sync
src/HuiYi.Platform.Mac      # macOS native bridge (C# + Swift): Core Audio Process Tap, AVFoundation, Keychain, BlackHole
src/HuiYi.Mac               # macOS Avalonia UI
src/HuiYi.Platform.Windows  # Windows native layer: WASAPI, DPAPI, VB-CABLE
src/HuiYi                   # Windows WPF UI
src/HuiYi.Android           # Android .NET 10 app: foreground mic service, MediaCodec, AndroidKeyStore
tests/                      # Cross-platform unit tests
tools/HuiYi.Cli             # Headless CLI for testing ASR, diarization, translation & audio pipelines
```

- **Windows**: `.NET 8 SDK` → `dotnet build HuiYi.sln` / `dotnet test tests/HuiYi.Tests`. See [EchoAec](tools/EchoAec/README.md) for building the native library before local packaging.
- **macOS**: `.NET 8 + .NET 10 SDK` + Xcode Command Line Tools → `scripts/mac-app.sh` / `scripts/package-mac.sh <version>`
- **Android**: `.NET 10 SDK` + `dotnet workload install android` → `dotnet build src/HuiYi.Android/HuiYi.Android.csproj -f net10.0-android`

---

## License &amp; Acknowledgements

Licensed under **Apache-2.0** (see [`LICENSE`](LICENSE)). Parts of the core processing logic (LLM conventions, summary prompts, sentence segmentation, speaker clustering rules) were ported from the open-source macOS app [Cicada](https://github.com/wquguru/cicada) (Apache-2.0); UI and product design are independent. See [`NOTICE`](NOTICE) for full third-party attributions.
