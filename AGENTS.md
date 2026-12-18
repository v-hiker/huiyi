# AGENTS.md

会译 (HuiYi): a Windows tray app that turns what the PC plays into live translated subtitles and meeting notes, keeps each meeting as a bilingual record, and speaks what you say back into the room in their language. It follows the macOS app Cicada (Apache-2.0); see NOTICE for what was ported.

## Hard rules

- API keys live only in the platform's key store behind `AIKey`: on Windows `%APPDATA%\HuiYi\keys\<service id>.key`, DPAPI-encrypted; on macOS the login Keychain (`KeychainKeyStore`, service `io.github.lingyichen.huiyi`). Never in settings, logs or exports, and tests never touch the real Keychain.
- Every AI call goes through `AiClient` (start gate, priorities, the platform's own thinking switch from `ProviderPreset`, content in the system message). Services are OpenAI-compatible; platforms are presets in `Providers.cs`, never special cases elsewhere. **Global AI request rule: NEVER include `max_tokens` (or `max_completion_tokens`) in any AI model request (`AiClient` must omit it globally across chat, check, translation, speaker naming, glossary check, and notes), and ALWAYS disable thinking/reasoning via the platform's thinking-off parameter in `Providers.cs`.** Partial (draft) text goes to the free translator chosen in 翻译源 (`MachineTranslators`; auto tries them fastest first and rests one that fails), or to the AI only when the user picks AI 大模型 there; at most once a second, one at a time.
- Never speak untranslated text into the room (`TranslationService.LooksTranslated`). Never bundle VB-CABLE or the models; models are downloaded and checked against pinned SHA-256 (`ModelStore`).
- The live panel (实时面板) and the floating subtitles (悬浮字幕) never take focus (`WS_EX_NOACTIVATE`) and stay out of captures (`WDA_EXCLUDEFROMCAPTURE`) unless the user turns on 在屏幕共享和录屏中显示字幕窗口 (then they show 共享中可见).
- Engines in `HuiYi.Core` are UI-free and raise events on worker threads; `AppModel` hops to the UI thread.
- `session.json` stays compatible with Cicada's format (camelCase, ISO-8601 UTC dates without fractions).
- The debug log never holds transcript text, translations or the key.

## macOS (in progress)

`src/HuiYi.Platform.Mac` is the Mac's `HuiYi.Platform.Windows`: what the Mac plays through a Core Audio process tap (macOS 14.2+), the microphone through a HAL IOProc, keys in the Keychain, files under `~/Library/Application Support/HuiYi` (`Local/` inside it for models and the log). The native half is Swift in `Native/`, built into `libhuiyi_macaudio.dylib` (arm64 + x86_64) by the project on a Mac and reached by P/Invoke. `src/HuiYi.Mac` is the Mac app (Avalonia 12, a menu-bar app with no Dock icon unless a normal window is open), designed in `docs/superpowers/specs/2026-12-10-mac-app-design.md`: `MacAppModel` is `AppModel` with the Mac's audio, kept member for member so changes carry over; each window ports its Windows namesake (same names, same parts); colours are in `App.axaml` and `Palette.cs` (not `Theme`, which Avalonia windows already have). The live panel and the subtitles must never take focus from the meeting app: `FloatingWindow` swaps the window's class for an `AvnPanel` subclass that never becomes key or main and calls `_setPreventsActivation:` (changing the style mask alone still activates the app on a click). Things that bite: a .NET host must hand HAL notifications to the HAL's own thread (`kAudioHardwarePropertyRunLoop`), or the tap stalls ~90 s and stays silent; capture needs an app bundle with `NSAudioCaptureUsageDescription` / `NSMicrophoneUsageDescription`, and the first start blocks until the user answers, so never on the UI thread; the microphone is asked for (AVCaptureDevice) before its device starts; an ad-hoc signed build is asked again after every rebuild. coreaudiod can keep an input device "running" for a client that is gone; then every app's start of it waits ~10 s and fails with 'stop' until coreaudiod restarts: `hy_mic_start` returns 'ghst' for it (`MacCaptureFailure.DeviceStuck`, `MacAudioDevices.IsStuck`), so the user can be told to reboot instead of seeing a code.

## Design

会译 has its own look, deliberately unlike Cicada's: cool slate ground `#F5F6FA`, ink `#1E2235`, indigo `#4F5BD5` for actions and selection, green `#22B07D` for "on air", greys `#646B80` / `#9AA1B2`. The live panel is dark (`#1B1E2B`); the records window has a white sidebar grouped by day and notes split into cards; settings are tabbed pages; first run is a one-step-per-page wizard; the mark is a speech bubble (`Icons.cs`). Words: 发言人 (not 说话人), 实时面板, 悬浮字幕, 逐字稿, 同声传译. Colours live in `App.xaml` and `Theme.cs`. UI copy uses `HuiYi.Localization.L` and `Localization/Strings*.resx` for Simplified Chinese, Traditional Chinese, English, Japanese and Korean. Use `{local:Loc}` in XAML and `UiText.Set` / `UiText.Bind` for code-created labels so changes apply immediately. Keep copy short. API identifiers, speech preview sentences, AI prompts, transcripts and user-authored names/templates must keep their original values. The product name is `Brand.Name` in `AppModel.cs`.

## Commands

```powershell
dotnet build HuiYi.sln
dotnet test tests/HuiYi.Tests
dotnet run --project src/HuiYi -- --listen          # or --show main|settings|setup
dotnet run --project tools/HuiYi.Cli -- loopback <audio file>
powershell -File scripts/package.ps1
```

On a Mac (the .NET 10 SDK, whose C# compiler Avalonia 12's XAML generator needs, with the .NET 8 runtime, and the Xcode command line tools):

```bash
dotnet build HuiYi.Mac.sln
scripts/mac-app.sh                                   # HuiYi.app in artifacts/mac-app, started; any app switches after it
dotnet test tests/HuiYi.Tests                        # Core + Mac platform; `#if WINDOWS` marks Windows-only tests
scripts/mac-cli.sh loopback <audio file>             # huiyi-cli in an app bundle, so macOS can ask for permission
dotnet build tests/HuiYi.Tests -p:HuiYiPlatform=windows -p:EnableWindowsTargeting=true   # does Windows still build?
```

## Verifying

Run the app and check the behaviour, not just the build. Use `huiyi-cli loopback` with a clip to drive the real capture path, read `%LOCALAPPDATA%\HuiYi\debug.log`. To check the UI without taking over the desktop, run the app with `--snapshot <folder>`: every window renders to PNG off screen (the capture-proof ones too); `--feed <audio>` listens to a file instead of the PC. VB-CABLE, a real meeting and a real voice need a person.

On a Mac, `scripts/mac-app.sh` builds and starts the app as a bundle (needed for permissions); `--show setup|ready`, `--listen` and `--feed <audio>` work as on Windows, and `dotnet src/HuiYi.Mac/bin/Debug/net8.0/HuiYi.dll --snapshot <folder> [--demo] [--theme dark]` renders the windows off screen. `huiyi-cli` (`tools/HuiYi.Cli/Program.Mac.cs`) has `models`, `transcribe`, `listen`, `loopback`, `mic`, `both`, `mics` and `permissions`; run the ones that capture through `scripts/mac-cli.sh` (a plain Terminal works too, asking in Terminal's name). The debug log is `~/Library/Application Support/HuiYi/Local/debug.log`.

## Conventions

Commit messages follow Conventional Commits (`feat:`, `fix:`, `docs:`, `build:`, `refactor:`, `test:`, `chore:`) with the subject written entirely in Chinese, never mixed with English: `feat:` / `fix:` subjects become the release notes and the in-app update box, so each says what the user gets in one plain sentence. One change per commit. Comments say why. Keep `README.md` in step with user-visible changes.
