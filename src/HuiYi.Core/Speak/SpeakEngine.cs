using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speech;

namespace HuiYi.Speak;

/// What 同声传译 needs from the computer: the microphone I speak into, the virtual microphone the
/// meeting app listens to, playback and the system's own voices. Windows: NAudio, VB-CABLE and WinRT
/// voices; Mac: Core Audio, BlackHole and AVSpeechSynthesizer.
public interface ISpeakPlatform
{
    /// The virtual microphone is there to speak into.
    bool VirtualMicInstalled { get; }
    /// What to tell the user when it isn't (each platform names its own).
    string MissingVirtualMic { get; }
    /// My microphone (never the virtual one), 16 kHz mono.
    IAudioSource OpenMic(string? id);
    /// Streamed 24 kHz mono 16-bit PCM, played as it arrives: into the virtual mic when `intoRoom`,
    /// and to my own speakers when `monitor`.
    Task PlayStream(IAsyncEnumerable<byte[]> pcm, bool intoRoom, bool monitor, CancellationToken ct);
    /// A whole WAV, to the same places.
    Task PlayWav(byte[] wav, bool intoRoom, bool monitor);
    /// The system has a voice for the language (the preferred one, or any).
    bool HasVoice(string language, string? preferredVoice);
    /// The text in the system's voice for the language, as a WAV; null when it has none.
    Task<byte[]?> Synthesize(string text, string language, string? preferredVoice, double speed = 1.0);
    /// Optional direct streaming TTS playback (e.g., Android TextToSpeech.Speak) that avoids synthesizing a
    /// full WAV file to disk first. Returns true when handled; default false falls back to Synthesize + PlayWav.
    Task<bool> SpeakDirectAsync(string text, string language, string? preferredVoice, double speed, bool intoRoom, bool monitor, CancellationToken ct = default) =>
        Task.FromResult(false);
    /// What to tell the user when the system has no voice for the language.
    string MissingVoice(string language);
}

/// 同声传译: hold the key and speak: my real mic → SenseVoice → translation → my voice, Ming or a
/// system voice → the virtual mic. Never speaks untranslated text into the room.
public sealed class SpeakEngine
{
    public enum State { Idle, Recording, Working, Speaking }

    public State Status { get; private set; }
    public event Action? StateChanged;
    /// A user-facing problem ("没装虚拟麦克风"…).
    public event Action<string>? Problem;
    /// What was said and what was spoken into the room.
    public event Action<string, string, string, string>? Spoke; // src, srcLang, dst, dstLang

    private readonly AppSettings settings;
    private readonly ISpeechRecognizer recognizer;
    private readonly TranslationService translator;
    private readonly Func<string?> theirLanguage;
    private readonly Func<IReadOnlyList<string>> systemLanguages;
    private readonly ISpeakPlatform? platform;
    private IAudioSource? mic;
    private readonly List<float> recorded = [];
    private readonly object gate = new();
    private DateTime pressedAt;
    /// The language this press or typed line goes into; null: Target() (their language).
    private string? pendingTarget;

    private readonly AiClient? ai;
    private volatile bool monitorPlaying;
    private long monitorTailUntilTick;
    /// True while translated speak-back or voice preview is playing to the local speakers/headphones
    /// (plus a short drain tail so loopback capture does not re-capture our own voice as a new speaker).
    public bool IsMonitoringPlayback =>
        monitorPlaying || Environment.TickCount64 < Interlocked.Read(ref monitorTailUntilTick);
    /// The microphone I speak into (never the virtual one, which may be the system default while interpreting).
    public Func<string?> MyMic { get; set; } = () => null;

    /// `platform`: null in tests, which play through `PlayStreamOverride` and have no system voices.
    public SpeakEngine(AppSettings settings, ISpeechRecognizer recognizer, TranslationService translator,
        Func<string?> theirLanguage, Func<IReadOnlyList<string>> systemLanguages, AiClient? ai = null, ISpeakPlatform? platform = null)
    {
        this.ai = ai;
        this.settings = settings;
        this.recognizer = recognizer;
        this.translator = translator;
        this.theirLanguage = theirLanguage;
        this.systemLanguages = systemLanguages;
        this.platform = platform;
    }

    private void Set(State s)
    {
        Status = s;
        StateChanged?.Invoke();
    }

    /// The language spoken into the room. Never returns "auto" or empty: multilingual Whisper lines
    /// with unknown Latin language ("auto") fall back to the default opposite language (e.g. "en").
    public string Target() => ResolveTarget(settings.SpeakTarget, theirLanguage(), systemLanguages());

    public static string ResolveTarget(string? speakTarget, string? theirLanguage, IReadOnlyList<string> systemLanguages)
    {
        if (!string.IsNullOrWhiteSpace(speakTarget) && !speakTarget.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return speakTarget;
        var mine = Languages.MyLanguage(systemLanguages);
        if (!string.IsNullOrWhiteSpace(theirLanguage)
            && !theirLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase)
            && !Languages.SameLanguage(theirLanguage, mine))
            return theirLanguage == "yue" ? "zh-TW" : theirLanguage;
        return mine.StartsWith("zh") ? "en" : "zh-CN";
    }

    private bool ReadyToSpeak()
    {
        if (platform is { VirtualMicInstalled: true }) return true;
        Problem?.Invoke(platform?.MissingVirtualMic ?? L.T("还没装虚拟麦克风（VB-CABLE），先在设置里安装"));
        return false;
    }

    /// `target`: the language to translate into (face to face on Android: theirs for my turn, mine for
    /// theirs); null: Target(), the language spoken into the room.
    public void Press(string? target = null)
    {
        if (Status != State.Idle || !ReadyToSpeak()) return;
        pendingTarget = target;
        lock (gate) recorded.Clear();
        pressedAt = DateTime.Now;
        mic = platform!.OpenMic(MyMic());
        mic.Samples += s => { lock (gate) recorded.AddRange(s); };
        mic.Failed += m => Problem?.Invoke(m);
        mic.Start();
        Log.Debug("speak: press");
        Set(State.Recording);
    }

    public void Release()
    {
        if (Status != State.Recording) return;
        var activeMic = mic;
        mic = null;
        float[] audio;
        lock (gate) audio = recorded.ToArray();
        var held = DateTime.Now - pressedAt;
        Log.Debug($"speak: release {held.TotalMilliseconds:0} ms, {audio.Length} samples");
        if (held < TimeSpan.FromMilliseconds(400) || audio.Length < Recognizer.SampleRate / 3)
        {
            Set(State.Idle);
            if (activeMic != null) _ = Task.Run(() => { try { activeMic.Dispose(); } catch { } });
            return;
        }
        Set(State.Working);
        _ = Task.Run(async () =>
        {
            // Dispose the microphone off the UI thread so stopping AudioRecord/WASAPI never stutters the button release.
            if (activeMic != null)
            {
                try { activeMic.Dispose(); } catch { }
            }
            // Grab any tail samples pushed right as the capture loop unwound.
            float[] fullAudio;
            lock (gate) fullAudio = recorded.Count > audio.Length ? recorded.ToArray() : audio;
            await Process(fullAudio);
        });
    }

    /// Translates typed text and speaks it into the virtual microphone using the exact same
    /// translation safety check and TTS pipeline as voice speak-back.
    public bool SpeakText(string rawText, string? target = null)
    {
        if (Status != State.Idle) return false;
        pendingTarget = target;
        var text = rawText?.Trim() ?? "";
        if (!text.Any(char.IsLetterOrDigit))
        {
            Problem?.Invoke(L.T("输入要转译播报的内容"));
            return false;
        }
        if (!ReadyToSpeak()) return false;
        var srcLang = Languages.FromRecognizer(null, text);
        Set(State.Working);
        _ = Task.Run(() => TranslateAndSpeak(text, srcLang));
        return true;
    }

    /// Trims leading and trailing near-silence from a push-to-talk recording (keeping a short margin)
    /// so on-device ASR spends less time decoding button-press silence, especially on mobile CPUs.
    internal static float[] TrimSilence(float[] audio, int sampleRate = Recognizer.SampleRate)
    {
        const int windowMs = 20;
        const int marginMs = 120;
        const float rmsThreshold = 0.012f;
        var win = sampleRate * windowMs / 1000;
        if (audio.Length <= win * 12) return audio;

        int firstVoice = -1, lastVoice = -1;
        for (var start = 0; start + win <= audio.Length; start += win)
        {
            double sum = 0;
            for (var i = 0; i < win; i++)
            {
                var s = audio[start + i];
                sum += s * s;
            }
            if (Math.Sqrt(sum / win) >= rmsThreshold)
            {
                if (firstVoice < 0) firstVoice = start;
                lastVoice = start + win;
            }
        }
        if (firstVoice < 0) return audio;
        var margin = sampleRate * marginMs / 1000;
        var from = Math.Max(0, firstVoice - margin);
        var to = Math.Min(audio.Length, lastVoice + margin);
        if (from == 0 && to == audio.Length) return audio;
        if (to - from < sampleRate / 4) return audio;
        return audio[from..to];
    }

    private async Task Process(float[] audio)
    {
        try
        {
            var trimmed = TrimSilence(audio);
            var asrSw = System.Diagnostics.Stopwatch.StartNew();
            var r = recognizer.Recognize(trimmed);
            asrSw.Stop();
            Log.Debug($"speak: asr {asrSw.ElapsedMilliseconds} ms ({audio.Length}->{trimmed.Length} samples, lang={r.Lang})");
            var text = HeardText.Clean(r.Text);
            if (!text.Any(char.IsLetter))
            {
                Problem?.Invoke(L.T("没听清，再说一次"));
                Set(State.Idle);
                return;
            }
            await TranslateAndSpeak(text, r.Lang);
        }
        catch (Exception e)
        {
            Log.Debug($"speak: failed {e.Message}");
            Problem?.Invoke(L.T("说话功能出错：") + e.Message);
            Set(State.Idle);
        }
    }

    public Func<GlossaryContext>? GlossaryContextFor { get; set; }

    private async Task TranslateAndSpeak(string text, string srcLang)
    {
        try
        {
            var target = pendingTarget ?? Target();
            string spoken;
            if (Languages.SameLanguage(srcLang, target))
            {
                // Already in their language: say it as it was said.
                spoken = text;
            }
            else
            {
                var t = await translator.Translate(text, srcLang, target, TranslationService.Kind.Speak, context: GlossaryContextFor?.Invoke());
                if (t == null || !TranslationService.LooksTranslated(text, t, target))
                {
                    Problem?.Invoke(L.T("翻译没成功，这句没有说出去"));
                    Log.Debug("speak: no usable translation, nothing spoken");
                    return;
                }
                spoken = t;
            }
            Spoke?.Invoke(text, srcLang, spoken, target);
            Set(State.Speaking);
            await SayIntoRoom(spoken, target);
        }
        catch (Exception e)
        {
            Log.Debug($"speak: failed {e.Message}");
            Problem?.Invoke(L.T("说话功能出错：") + e.Message);
        }
        finally
        {
            Set(State.Idle);
        }
    }

    /// Ming's built-in voice for a language (nil: Ming has none for it), and its `language_id`.
    public static (string Voice, string? Language)? MingVoice(string code)
    {
        var k = code.Split('-')[0];
        return k switch
        {
            "en" => ("US_Emma", null),
            "zh" or "yue" => ("灵小雅", null),
            "ja" or "ko" or "de" or "fr" or "es" => ("US_Emma", k),
            _ => null,
        };
    }

    /// Optional test hook replacing playback in unit tests without touching real audio hardware.
    internal Func<IAsyncEnumerable<byte[]>, bool, CancellationToken, Task>? PlayStreamOverride { get; set; }

    private async Task RunWithMonitorGuard(bool intoRoom, Func<Task> play)
    {
        var monitoring = !intoRoom || settings.SpeakMonitor;
        if (!monitoring)
        {
            await play();
            return;
        }
        monitorPlaying = true;
        try
        {
            await play();
        }
        finally
        {
            // Keep loopback/mic muted briefly after playback returns so hardware render buffers drain cleanly.
            Interlocked.Exchange(ref monitorTailUntilTick, Environment.TickCount64 + 450);
            monitorPlaying = false;
        }
    }

    /// Where the voice goes: the virtual mic, plus my speakers when monitoring (or only them for a try).
    private bool Monitor(bool intoRoom) => !intoRoom || settings.SpeakMonitor;

    private Task PlayChunks(IAsyncEnumerable<byte[]> chunks, bool intoRoom, CancellationToken ct = default) =>
        RunWithMonitorGuard(intoRoom, () => PlayStreamOverride != null
            ? PlayStreamOverride(chunks, intoRoom, ct)
            : platform?.PlayStream(chunks, intoRoom, Monitor(intoRoom), ct) ?? Task.CompletedTask);

    /// Speaks `text` into the virtual mic: cloud cloned voice ("我的声音") when enabled, else Ming
    /// with an Ant Ling service (natural voices, every language it has), else a system voice.
    public async Task SayIntoRoom(string text, string language, bool intoRoom = true)
    {
        var speed = AppSettings.SpeakSpeedRate(settings.SpeakSpeed);
        if (settings.VoiceClone.Enabled && ai?.CanUseVoiceClone == true)
        {
            try
            {
                await PlayChunks(ai.CloneSpeech(text, language, speed: speed), intoRoom);
                Log.Debug($"speak: voiced by voice-clone (speed={speed:0.00})");
                return;
            }
            catch (Exception e)
            {
                Log.Debug($"speak: voice-clone failed {e.GetType().Name}, falling back");
            }
        }
        var chosen = settings.Voices.GetValueOrDefault(language);
        var useSystemVoice = chosen != null && platform?.HasVoice(language, chosen) == true;
        if (!useSystemVoice && ai?.HasMingVoices == true && MingVoice(language) is { } ming)
        {
            try
            {
                await PlayChunks(ai.Speech(text, ming.Voice, ming.Language, speed), intoRoom);
                Log.Debug($"speak: voiced by ming (speed={speed:0.00})");
                return;
            }
            catch (Exception e)
            {
                Log.Debug($"speak: ming failed {e.Message}, using a system voice");
            }
        }
        if (platform != null)
        {
            var spokenDirect = false;
            await RunWithMonitorGuard(intoRoom, async () =>
            {
                spokenDirect = await platform.SpeakDirectAsync(text, language, chosen, speed, intoRoom, Monitor(intoRoom));
            });
            if (spokenDirect)
            {
                Log.Debug($"speak: voiced by direct system tts (speed={speed:0.00})");
                return;
            }
        }
        var wav = platform == null ? null : await platform.Synthesize(text, language, chosen, speed);
        if (wav == null)
        {
            Problem?.Invoke(platform?.MissingVoice(language)
                ?? L.F("系统里没有{0}语音，这句没有播报：在「设置 › 同声传译 › 播报声音」里一键安装", Languages.ChineseName(language)));
            return;
        }
        await RunWithMonitorGuard(intoRoom, () => platform!.PlayWav(wav, intoRoom, Monitor(intoRoom)));
        Log.Debug($"speak: voiced by a system voice (speed={speed:0.00})");
    }

    /// Streams the enrolled cloned voice directly to local speakers for Settings preview without silent fallback.
    public async Task PreviewClonedVoiceAsync(string text, string language, CancellationToken ct = default)
    {
        if (ai == null) throw new InvalidOperationException("AI client is not configured.");
        var speed = AppSettings.SpeakSpeedRate(settings.SpeakSpeed);
        await PlayChunks(ai.CloneSpeech(text, language, requireEnabled: false, speed: speed, ct: ct), intoRoom: false, ct);
    }
}
