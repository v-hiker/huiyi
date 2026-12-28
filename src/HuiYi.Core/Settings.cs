using System.Text.Json;

namespace HuiYi;

public enum DisplayMode { Notes, Subtitles }
/// App appearance across normal windows and dialogs; live overlays stay dark.
public enum AppTheme { System, Light, Dark }
/// The hold-to-talk key. `RightCommand` is the Mac's (where `RightCtrl`, the default, means 右 Option).
public enum SpeakKey
{
    RightCtrl, RightAlt, RightCommand,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
}

public static class SpeakKeys
{
    public static readonly SpeakKey[] WindowsChoices =
    [
        SpeakKey.RightCtrl, SpeakKey.RightAlt,
        SpeakKey.F1, SpeakKey.F2, SpeakKey.F3, SpeakKey.F4, SpeakKey.F5, SpeakKey.F6,
        SpeakKey.F7, SpeakKey.F8, SpeakKey.F9, SpeakKey.F10, SpeakKey.F11, SpeakKey.F12,
    ];

    public static int WindowsVk(SpeakKey key) => key switch
    {
        SpeakKey.RightAlt => 0xA5,
        SpeakKey.F1 => 0x70, SpeakKey.F2 => 0x71, SpeakKey.F3 => 0x72, SpeakKey.F4 => 0x73,
        SpeakKey.F5 => 0x74, SpeakKey.F6 => 0x75, SpeakKey.F7 => 0x76, SpeakKey.F8 => 0x77,
        SpeakKey.F9 => 0x78, SpeakKey.F10 => 0x79, SpeakKey.F11 => 0x7A, SpeakKey.F12 => 0x7B,
        _ => 0xA3, // VK_RCONTROL
    };

    public static string Label(SpeakKey key) => key switch
    {
        SpeakKey.RightAlt => Localization.L.T("右 Alt"),
        SpeakKey.RightCommand => Localization.L.T("右 Command"),
        SpeakKey.RightCtrl => Localization.L.T("右 Ctrl"),
        _ => key.ToString(),
    };
}
/// How named speakers appear in transcripts, notes and exports.
public enum SpeakerDisplayMode { Name, NameWithNumber, NumberOnly }
/// How background update checks notify the user on desktop.
public enum UpdateCheckMode { TrayOnly, PopupWhenIdle, Manual }

/// Every setting, saved as %APPDATA%\HuiYi\settings.json. Never holds an API key.
public sealed class AppSettings
{
    /// The AI services set up (notes, sentence translation, speaker names), and the one in use.
    public List<AiProvider> Providers { get; set; } = [];
    public string? ActiveProviderId { get; set; }

    public AiProvider? ActiveProvider() =>
        Providers.FirstOrDefault(p => p.Id == ActiveProviderId) ?? Providers.FirstOrDefault();

    public AiProvider? SelectedTranslationProvider() => MachineTranslators.AiSourceServiceId(MachineTranslator) is { } id
        ? Providers.FirstOrDefault(p => p.Id == id) : null;

    public bool ResetMissingTranslationService()
    {
        if (MachineTranslators.AiSourceServiceId(MachineTranslator) == null || SelectedTranslationProvider() != null) return false;
        MachineTranslator = MachineTranslators.Auto;
        return true;
    }

    /// "auto" follows the system languages; otherwise a target code ("zh-CN", "en"…).
    public string Target { get; set; } = "auto";
    public DisplayMode Display { get; set; } = DisplayMode.Notes;
    /// Interface only; subtitle and notes languages keep their own settings.
    public string UiLanguage { get; set; } = "auto";
    /// App theme for normal windows & dialogs (System follows OS Light/Dark).
    public AppTheme Theme { get; set; } = AppTheme.System;
    /// Overall desktop interface scale (0.80–2.00, 5% steps) for records, settings, and secondary windows.
    public double UiScale { get; set; } = 1.0;
    public static double ClampUiScale(double value) =>
        Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Round(value * 20) / 20.0, 0.8, 2.0);
    /// Listen to the microphone too, beside what the PC plays: my own words, or a room round one
    /// mic. On by default, as a meeting app records both ends.
    public bool ListenMic { get; set; } = true;
    /// The microphone listened to (an endpoint id); null: my real one, never the virtual cable.
    public string? ListenMicId { get; set; }
    /// Keep the live panel and subtitles out of screenshots, recordings and screen shares (with a
    /// badge). Off by default: people screenshot the panel. (Replaces NotesCapturable, whose saved
    /// "false" would otherwise keep hiding it.)
    public bool HideFromCaptures { get; set; }
    /// Translate the subtitles. Off by default: many meetings only need the words and the notes,
    /// and with it off nothing is sent to a translator.
    public bool TranslationOn { get; set; }
    /// The free translator for the line being said (and whole lines without an AI service):
    /// "auto" or an engine id from MachineTranslators.
    public string MachineTranslator { get; set; } = MachineTranslators.Auto;
    /// Tell the other side's voices apart (发言人 1、发言人 2…). On by default.
    public bool SpeakerVoices { get; set; } = true;
    /// After a meeting, check who said what again over its whole recording (kept until then). On by default.
    public bool RedoSpeakers { get; set; } = true;
    /// Default way named speakers appear across transcripts, notes and exports.
    public SpeakerDisplayMode SpeakerDisplay { get; set; } = SpeakerDisplayMode.Name;
    /// Custom trigger keywords that prompt earlier AI speaker-name extraction; null uses SpeakerNameGuess.DefaultKeywords.
    public List<string>? SpeakerNameKeywords { get; set; }
    /// Notes updated every ~45 s while the meeting runs; off, written once when it ends (issue #3: tokens).
    public bool LiveNotes { get; set; } = true;
    /// 生成纪要时一并生成整理稿: off by default, as it costs about as much again as the transcript is long.
    public bool CleanupWithNotes { get; set; }
    /// Correct recognized text against the glossary (its misheard spellings and sound-alikes). On by default.
    public bool GlossaryOn { get; set; } = true;
    /// When a line has words that sound close to a glossary term, ask the AI whether they were
    /// misheard. Off by default: it uses the user's AI quota.
    public bool GlossaryAiCheck { get; set; }
    public double SubtitleFontSize { get; set; } = 26;
    /// Whole-window opacity (0.35–1.0) for the Windows live panel & floating subtitles and Android floating subtitle bar.
    public double OverlayOpacity { get; set; } = 1.0;
    public static double ClampOpacity(double value) =>
        Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : value, 0.35, 1.0);
    /// How large the reading text is in the records window (transcript lines and notes): 1.0 is the
    /// original size, 0.8–2.0. The live panel and floating subtitles keep their own independent sizes.
    public double ReadingScale { get; set; } = 1.0;
    public static double ClampReadingScale(double value) =>
        Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : value, 0.8, 2.0);
    /// Independent reading text scale for the live panel (null falls back to ReadingScale for upgrades).
    public double? LivePanelReadingScale { get; set; }
    public double EffectiveLivePanelReadingScale() => ClampReadingScale(LivePanelReadingScale ?? ReadingScale);
    /// The notes template new meetings use (built-in id or one of the user's).
    public string DefaultTemplateId { get; set; } = NoteTemplates.DefaultId;
    /// "auto": the notes follow the subtitles' target language.
    public string NotesLanguage { get; set; } = "auto";

    public bool SpeakEnabled { get; set; }
    public SpeakKey SpeakKey { get; set; } = SpeakKey.RightCtrl;
    /// When true, the live panel shows the newest transcript lines at the top instead of the bottom.
    public bool LiveNewestFirst { get; set; } = false;
    /// What I speak into the room: "auto" is the language the other side last spoke.
    public string SpeakTarget { get; set; } = "auto";
    /// Playback speed level for simultaneous interpretation / face-to-face TTS (1 = slowest .. 5 = fastest, default 3 = 1.0x).
    public int SpeakSpeed { get; set; } = 3;
    public static int ClampSpeakSpeed(int level) => level <= 0 ? 3 : Math.Clamp(level, 1, 5);
    public static double SpeakSpeedRate(int level) => ClampSpeakSpeed(level) switch
    {
        1 => 0.75,
        2 => 0.88,
        3 => 1.0,
        4 => 1.15,
        _ => 1.30,
    };
    /// The Windows voice for speak-back, per language code; empty picks the first that fits.
    public Dictionary<string, string> Voices { get; set; } = new();
    /// Also play what is spoken into the room on my own speakers.
    public bool SpeakMonitor { get; set; }
    /// While interpreting is on, make "CABLE Output" the system's default microphone, so meeting apps on
    /// "default" hear the interpreted voice with no setup; switched back when it goes off or the app quits.
    public bool SpeakRouteMic { get; set; } = true;
    /// The microphone I speak into (an endpoint id); null: the system default from before the switch.
    public string? SpeakMicId { get; set; }
    /// The default microphone the switch replaced, kept on disk so a crash still gets it back next start.
    public string? SpeakSavedMicId { get; set; }
    private VoiceCloneSettings voiceClone = new();
    /// Cloud voice cloning ("我的声音") preferences for simultaneous interpretation; API keys live only in AIKey.
    public VoiceCloneSettings VoiceClone
    {
        get => voiceClone;
        set => voiceClone = value ?? new();
    }

    public bool FollowMeetingApps { get; set; } = true;
    public MeetingEndWatch.Silence SilenceEnd { get; set; } = MeetingEndWatch.Silence.Prompt;
    public int SilenceMinutes { get; set; } = 10;

    public bool LaunchAtLogin { get; set; }
    /// Prefer China mirror (hf-mirror) when downloading on-device speech models; falls back to official hosts on failure.
    public bool ChinaMirror { get; set; } = true;
    /// On-device speech recognition model id ("sensevoice", "whisper-base", "whisper-small").
    public string AsrModel { get; set; } = "sensevoice";
    /// Spoken language hint for multilingual Whisper models ("auto" or ISO code like "ru", "de", "fr").
    public string AsrLanguage { get; set; } = "auto";
    /// When true, replaces on-device ASR inference with a configured remote ASR HTTP API (local Silero VAD still segments speech).
    public bool UseRemoteAsr { get; set; }
    /// Use Soniox for live speech recognition on Windows. The API key lives only in AIKey.
    public bool UseSonioxAsr { get; set; }
    public string SonioxAsrModel { get; set; } = Speech.SonioxRecognizer.DefaultModel;
    public string SonioxAsrLanguage { get; set; } = "auto";
    /// Experimental: keep a Soniox connection open while listening instead of sending individual segments.
    public bool SonioxContinuousStream { get; set; }
    /// When using local ASR, optionally send each finished utterance to the configured remote ASR in the background to refine accuracy.
    public bool RefineWithRemoteAsr { get; set; }
    private Speech.RemoteAsrSettings remoteAsr = new();
    /// Remote ASR configuration (DeepSeek ASR / OpenAI-compatible `/audio/transcriptions`); API key lives only in AIKey.
    public Speech.RemoteAsrSettings RemoteAsr
    {
        get => remoteAsr;
        set => remoteAsr = value ?? new();
    }
    /// CPU threads the on-device recognizer uses (1–8). Fewer: quieter and lighter beside other apps.
    public int AsrThreads { get; set; } = 4;
    public static int ClampAsrThreads(int value) => Math.Clamp(value, 1, 8);
    /// A click on the tray icon starts recording at once. Off by default: the click opens the live
    /// panel, and recording starts with its 开始会议 button, so nothing is recorded by accident.
    public bool TrayClickStarts { get; set; }
    /// Automatically run AI vision description on captured meeting screenshots when an AI service is configured.
    public bool SnapshotVisionOn { get; set; } = true;
    /// Optional local compressed audio retention for click-to-replay transcript verification (off by default, never synced).
    public bool KeepAudio { get; set; }
    /// Windows only: reduce loudspeaker echo when creating a new meeting playback archive.
    public bool ReduceArchiveEcho { get; set; } = true;
    /// Automatic retention window in days for locally kept meeting audio (0 = keep until deleted).
    public int AudioRetentionDays { get; set; } = 30;
    /// Keep display awake while listening to a meeting so live captions and transcripts stay visible. On by default.
    public bool KeepScreenOn { get; set; } = true;
    /// Notify when a meeting app activates the microphone while HuiYi is idle (never auto-records without user click).
    public bool MeetingDetectPrompt { get; set; } = true;
    /// Android floating bilingual subtitle overlay toggle (requires SYSTEM_ALERT_WINDOW on demand).
    public bool AndroidFloatingSubtitles { get; set; }
    /// How background update checks behave on desktop. Defaults to TrayOnly (silent check, no unsolicited popup).
    public UpdateCheckMode UpdateMode { get; set; } = UpdateCheckMode.TrayOnly;
    /// Version skipped by the user in the update dialog, suppressed for automatic prompts.
    public string? SkippedUpdateVersion { get; set; }

    public static bool ShouldAutoPromptUpdate(
        UpdateCheckMode mode,
        string? availableVersion,
        string? lastPromptedVersion,
        string? skippedVersion,
        bool userBusyOrFullscreen)
    {
        if (mode != UpdateCheckMode.PopupWhenIdle) return false;
        if (userBusyOrFullscreen) return false;
        if (string.IsNullOrWhiteSpace(availableVersion)) return false;
        if (string.Equals(availableVersion, lastPromptedVersion, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.Equals(availableVersion, skippedVersion, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public bool OnboardingDone { get; set; }
    /// Optional WebDAV cloud sync configuration (passwords and E2EE passphrases live only in AIKey).
    public Sync.SyncSettings Sync { get; set; } = new();

    private static string File => Path.Combine(Paths.Roaming, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (System.IO.File.Exists(File))
                return JsonSerializer.Deserialize<AppSettings>(System.IO.File.ReadAllText(File), Json.Options) ?? new();
        }
        catch (Exception e)
        {
            Log.Debug($"settings: unreadable ({e.GetType().Name}), using defaults");
        }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Paths.Roaming);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, Json.Options));
        }
        catch (Exception e)
        {
            Log.Debug($"settings: save failed ({e.GetType().Name})");
        }
    }
}
