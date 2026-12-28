using System.IO;
using HuiYi.Localization;
using System.Windows;
using System.Windows.Threading;
using HuiYi.Audio;
using HuiYi.Speak;
using HuiYi.Speech;
using HuiYi.Sync;

namespace HuiYi.App;

/// The product name shown to users. Kept in one place: it is not "Cicada"/"知了", which belong to
/// the macOS project this one follows.
public static class Brand
{
    public static string Name => L.Language.StartsWith("zh") ? L.T("会译") : "HuiYi";
    public static string Tagline => L.T("会议实时字幕与纪要");
}

/// Wires the engines together and owns the windows. Engines raise events on worker threads; every
/// handler here hops to the UI thread first.
public sealed partial class AppModel
{
    public AppSettings Settings { get; } = AppSettings.Load();
    public SessionStore Store { get; } = new();
    public AiClient Ai { get; } = new();
    public ModelStore Models { get; } = new();
    public TranslationService Translator { get; }
    public NotesEngine Notes { get; }
    /// 整理稿: the transcript cleaned up by the AI, written on request (or with the notes, if asked).
    public CleanupEngine Cleanup { get; }
    public MeetingController? Meeting { get; private set; }
    public SpeakEngine? Speak { get; private set; }
    /// 同声传译's microphone switch: CABLE Output as the system mic while it is on.
    public MicRouting Routing { get; }
    public ISpeechRecognizer? Recognizer { get; private set; }
    /// The user's own notes templates (built-in ones are in `NoteTemplates.BuiltIn`).
    public List<NoteTemplate> MyTemplates { get; } = NoteTemplates.LoadMine();
    /// The user's glossary: recognition is corrected against it, translations and notes follow it.
    public Glossary Glossary { get; }
    public GlossaryReview GlossaryReview { get; } = new();
    /// Cross-meeting voiceprint library (stores normalized embeddings only, never raw audio).
    public VoiceLibrary Voices { get; } = new();
    /// Cross-device WebDAV cloud sync engine (completed meetings, organization, glossary, templates).
    public SyncEngine Sync { get; }

    public IReadOnlyList<NoteTemplate> Templates => NoteTemplates.All(MyTemplates);

    /// The template a meeting's notes follow: its own pick, else the default.
    public NoteTemplate TemplateFor(Session? s) => NoteTemplates.Find(s?.TemplateId ?? Settings.DefaultTemplateId, MyTemplates);

    public bool TrySaveTemplates(IEnumerable<NoteTemplate> next)
    {
        var templates = next.ToList();
        if (!NoteTemplates.TrySaveMine(templates)) return false;
        MyTemplates.Clear();
        MyTemplates.AddRange(templates);
        // A deleted default falls back to the general template.
        if (Templates.All(t => t.Id != Settings.DefaultTemplateId))
        {
            Settings.DefaultTemplateId = NoteTemplates.DefaultId;
            Settings.Save();
        }
        StateChanged?.Invoke();
        Sync.RequestAutoSync(5000);
        return true;
    }

    private void ApplySyncedTemplates(List<NoteTemplate> synced)
    {
        Ui(() =>
        {
            MyTemplates.Clear();
            MyTemplates.AddRange(synced.Where(t => !t.BuiltIn));
            NoteTemplates.SaveMine(MyTemplates);
            if (Templates.All(t => t.Id != Settings.DefaultTemplateId))
            {
                Settings.DefaultTemplateId = NoteTemplates.DefaultId;
                Settings.Save();
            }
            StateChanged?.Invoke();
        });
    }

    public event Action? StateChanged;
    public event Action<MeetingController.Subtitle>? Subtitle;
    public event Action<string>? LineChanged;
    public event Action? NotesChanged;
    public event Action? CleanupChanged;
    public event Action? SpeakChanged;
    public event Action<string>? Toast;
    public event Action<MeetingEndWatch.Pending?>? EndPending;

    private readonly Dispatcher ui = Application.Current.Dispatcher;
    private Task? loading;
    private ListenEngine? listenEngine;
    private SonioxRecognizer? sonioxRecognizer;
    private Voiceprints? voiceprints;
    private Native.KeyWatch? keyWatch;

    public bool IsListening => Meeting?.IsListening == true;
    public bool IsPaused => Meeting?.IsPaused == true;
    public string? LiveSessionId => Meeting?.SessionId;
    internal object? ListeningRun => Meeting?.ListeningRun;
    public AsrModel ActiveAsrModel => AsrModels.Parse(Settings.AsrModel);
    public bool ModelsReady => Settings.UseSonioxAsr
        ? (Models.IsReady(ActiveAsrModel) && AIKey.Read(SonioxRecognizer.KeyId) != null)
        : Settings.UseRemoteAsr
            ? (Models.IsVadReady && Settings.RemoteAsr.IsConfigured())
            : Models.IsReady(ActiveAsrModel);

    public static IReadOnlyList<string> SystemLanguages()
    {
        try { return Windows.System.UserProfile.GlobalizationPreferences.Languages.ToArray(); }
        catch { return [System.Globalization.CultureInfo.CurrentUICulture.Name]; }
    }

    public AppModel(bool preview = false)
    {
        L.SetLanguage(Settings.UiLanguage);
        ReadingScale.Instance.RecordsFactor = Settings.ReadingScale;
        ReadingScale.Instance.LivePanelFactor = Settings.EffectiveLivePanelReadingScale();
        ReadingScale.Instance.UiFactor = Settings.UiScale;
        Routing = new MicRouting(Settings);
        // Keep the raw tracks if a previous echo reduction was interrupted, and persist the disabled switch.
        if (!preview)
        {
            ArchiveEchoCancellation.PrepareRecordingsOnStartup(Paths.Recordings, Settings, out var echoSettingChanged);
            if (echoSettingChanged) Settings.Save();
        }
        Ai.Provider = Settings.ActiveProvider;
        Ai.Settings = () => Settings;
        Ai.Refresh();
        TranslationSourceWasRemoved = Settings.ResetMissingTranslationService();
        if (TranslationSourceWasRemoved) Settings.Save();
        translationAi = Ai.CreateSibling(Settings.SelectedTranslationProvider);
        translationAiProviderId = Settings.SelectedTranslationProvider()?.Id;
        Translator = new TranslationService(Ai, translationAi);
        Glossary = new(projectExists: Store.HasGroup);
        Notes = new NotesEngine(Ai, Store)
        {
            Template = TemplateFor,
            SpeakerDisplay = SpeakerDisplayFor,
            Terms = Glossary,
            UseGlossary = () => Settings.GlossaryOn,
            GlossaryProject = s => Store.GroupOf(s.Id),
            Live = () => Settings.LiveNotes,
            Language = () => Languages.EnglishName(
                Settings.NotesLanguage != "auto" ? Settings.NotesLanguage
                : Settings.Target != "auto" ? Settings.Target : Languages.MyLanguage(SystemLanguages())),
            OnFinalNotes = OnFinalNotesAsync,
        };
        Cleanup = new CleanupEngine(Ai, Store)
        {
            Terms = Glossary,
            UseGlossary = () => Settings.GlossaryOn,
            GlossaryProject = s => Store.GroupOf(s.Id),
            Template = s => TemplateFor(s).Id,
        };
        Translator.Terms = Glossary;
        Translator.UseGlossary = () => Settings.GlossaryOn;
        Translator.Machine = () => Settings.MachineTranslator;
        Glossary.CurrentTemplate = () => TemplateFor(null).Id;
        Ai.Changed += () => Ui(() => StateChanged?.Invoke());
        Sync = new SyncEngine(() => Settings.Sync, Store, Glossary, () => MyTemplates.ToList(), ApplySyncedTemplates, voices: Voices);
        Sync.Changed += () => Ui(() => StateChanged?.Invoke());
        Notes.Changed += () => Ui(() =>
        {
            NotesChanged?.Invoke();
            if (!IsListening) Sync.RequestAutoSync(6000);
        });
        Cleanup.Changed += () => Ui(() =>
        {
            CleanupChanged?.Invoke();
            if (!IsListening) Sync.RequestAutoSync(6000);
        });
        Store.Changed += () =>
        {
            if (!IsListening) Sync.RequestAutoSync(6000);
        };
        Glossary.Changed += () =>
        {
            if (!IsListening) Sync.RequestAutoSync(6000);
        };
        Voices.Changed += () =>
        {
            if (!IsListening) Sync.RequestAutoSync(6000);
        };
        Translator.MachineLimited += id => Ui(() =>
        {
            var who = MachineTranslators.ById(id) is { } e ? L.T(e.Name) : L.T("免费翻译");
            Toast?.Invoke(Ai.Usable
                ? L.F("{0}暂时连不上，正在说的话先不翻译，整句译文由 {1} 提供", who, Ai.Current?.Name)
                : L.F("{0}暂时连不上，字幕先只显示原文。可以在「设置 › 字幕」换一个翻译源", who));
        });
        if (!preview)
        {
            Models.PreferChinaMirror = Settings.ChinaMirror;
            if (Ai.State == AiClient.KeyState.Unchecked) _ = Ai.Check();
            if (ModelsReady) loading = Task.Run(Load);
            ApplySpeakKey();
            _ = Task.Run(() => AudioArchive.PruneExpired(Store, Settings.AudioRetentionDays));
            Sync.RequestAutoSync(2500);
        }
    }

    private void Ui(Action a)
    {
        if (ui.CheckAccess()) a();
        else ui.BeginInvoke(a);
    }

    /// Loads the active speech recognizer and builds the engines that need it.
    private void Load()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var asrModel = ActiveAsrModel;
        var asrLang = Settings.AsrLanguage;
        var threads = AppSettings.ClampAsrThreads(Settings.AsrThreads);
        var useRemote = Settings.UseRemoteAsr && Settings.RemoteAsr.IsConfigured();
        SonioxRecognizer? soniox = null;
        ISpeechRecognizer rec;
        TimeSpan? partialEvery;
        float maxSpeech;
        if (Settings.UseSonioxAsr)
        {
            // Non-meeting features and echo checks stay on-device even while Soniox is selected.
            var key = AIKey.Read(SonioxRecognizer.KeyId) ?? throw new InvalidOperationException(L.T("请先填写 Soniox 的 API Key"));
            rec = new Recognizer(Models, threads: threads, model: asrModel, language: asrLang) { Fix = FixLiveText };
            soniox = new SonioxRecognizer(key, Settings.SonioxAsrModel, Settings.SonioxAsrLanguage,
                fallback: rec, failed: _ => Say(L.T("Soniox 请求失败，已改用本地识别。"))) { Fix = FixLiveText };
            partialEvery = TimeSpan.Zero;
            maxSpeech = 12f;
        }
        else if (useRemote)
        {
            rec = new RemoteAsrRecognizer(
                Settings.RemoteAsr,
                localFallbackFactory: () => Models.IsReady(asrModel)
                    ? new Recognizer(Models, threads: threads, model: asrModel, language: asrLang)
                    : null,
                onRemoteFailure: Say)
            {
                Fix = FixLiveText,
            };
            // Remote HTTP ASR runs once per completed sentence (or ~10 s acoustic energy valley) to avoid
            // 0.6 s draft request storms while keeping latency ~0.5-1.2 s and local CPU near zero.
            partialEvery = TimeSpan.Zero;
            maxSpeech = 10f;
        }
        else
        {
            rec = new Recognizer(Models, threads: threads, model: asrModel, language: asrLang)
            {
                Fix = FixLiveText,
            };
            // Whisper decodes autoregressively over a 30 s window: use 12 s max segments (cut at acoustic
            // energy valleys) so full sentences stay intact without mid-word chops or cut-boundary ellipses,
            // and pace live drafts by model speed (backlog guard skips drafts if behind).
            partialEvery = asrModel switch
            {
                AsrModel.WhisperBase => TimeSpan.FromMilliseconds(1000),
                AsrModel.WhisperSmall => TimeSpan.FromMilliseconds(1800),
                _ => (TimeSpan?)null,
            };
            maxSpeech = 12f;
        }
        var listen = new ListenEngine(soniox ?? rec, Models, partialEvery: partialEvery, maxSpeech: maxSpeech,
            echoRecognizer: soniox == null ? null : rec);
        // Voiceprints load on first use; without the model, lines just stay 对方.
        Voiceprints? prints = null;
        var printsFailed = false;
        Voiceprints? Prints()
        {
            if (prints != null || printsFailed) return prints;
            try { prints = new Voiceprints(Models); voiceprints = prints; }
            catch (Exception e)
            {
                printsFailed = true;
                Log.Debug($"voiceprint model failed to load: {e.Message}");
            }
            return prints;
        }
        var tagger = new SpeakerTagger(Prints);
        // A long stretch holding two people (no pause between them) is cut where the voice changes.
        listen.Turns = (samples, heard) =>
        {
            if (!Settings.SpeakerVoices || Prints() is not { } p) return [];
            var finder = new TurnFinder(p.Embed, tagger.Nearest);
            return finder.Points(samples, heard.SentenceEnds());
        };
        var meeting = new MeetingController(Settings, Store, Translator, Notes, listen, SystemLanguages,
            tagger, new SpeakerNamer(Ai, Store), Voices);
        var speak = new SpeakEngine(Settings, rec, Translator, () => meeting.TheirLanguage, SystemLanguages, Ai, new WindowsSpeakPlatform());
        meeting.VocabularyContext = GlossaryFor;
        speak.GlossaryContextFor = () => GlossaryFor(meeting.SessionId);
        meeting.SubtitleChanged += s => Ui(() =>
        {
            if (ReferenceEquals(Meeting, meeting) && meeting.AcceptsSubtitle(s)) Subtitle?.Invoke(s);
        });
        meeting.LineChanged += id => Ui(() => LineChanged?.Invoke(id));
        meeting.StateChanged += () => Ui(() =>
        {
            UpdateScreenAwake();
            StateChanged?.Invoke();
        });
        meeting.Error += m => Ui(() => Toast?.Invoke(m));
        meeting.EndPending += p => Ui(() => EndPending?.Invoke(p));
        meeting.Redo = (slice, lines, step) => Prints() is { } vp ? MeetingRedo.Run(slice, lines, vp.Embed, rec.Recognize, step) : null;
        meeting.ArchiveAudio = (id, paths) => Store.WriteRecordingArchive(id, paths, (dir, inputs) =>
            WindowsAudioArchive.CompressMeetingArchive(dir, inputs, Settings, archiveEchoShutdown.Token));
        meeting.CheckLine = CheckLine;
        if (soniox == null) meeting.RefineLine = RefineLineAsync;
        meeting.Redone += (id, relabelled, split) => Ui(() => Toast?.Invoke(
            L.F("已用整场录音重新校对了发言人：{0} 句有调整{1}，纪要会随之更新。", relabelled + split, (split > 0 ? $"（其中 {split} 句拆成了两个人）" : ""))));
        speak.MyMic = Routing.MyMicId;
        speak.StateChanged += () => Ui(() => SpeakChanged?.Invoke());
        speak.Problem += m => Ui(() => Toast?.Invoke(m));
        speak.Spoke += (src, sl, dst, dl) => meeting.AddMine(src, sl, dst, dl);
        listenEngine = listen;
        sonioxRecognizer = soniox;
        Recognizer = rec;
        Meeting = meeting;
        Speak = speak;
        Log.Debug(soniox != null ? $"app: soniox recognizer ready in {watch.ElapsedMilliseconds} ms" : useRemote
            ? $"app: remote recognizer ({Settings.RemoteAsr.Provider}/{Settings.RemoteAsr.Protocol}) ready in {watch.ElapsedMilliseconds} ms"
            : $"app: recognizer ({AsrModels.IdOf(asrModel)}, lang={asrLang}) loaded in {watch.ElapsedMilliseconds} ms");
    }

    private void UnloadEngines()
    {
        var oldRec = sonioxRecognizer ?? Recognizer;
        var oldListen = listenEngine;
        var oldPrints = voiceprints;
        Recognizer = null;
        sonioxRecognizer = null;
        listenEngine = null;
        voiceprints = null;
        Meeting = null;
        Speak = null;
        loading = null;
        try { oldListen?.Dispose(); } catch { }
        try { oldRec?.Dispose(); } catch { }
        try { oldPrints?.Dispose(); } catch { }
    }

    /// Switches between local ASR and remote ASR, saving the encrypted API key when touched and reloading engines.
    public async Task<bool> ApplyRemoteAsrSettings(bool useRemote, RemoteAsrSettings config, string? newApiKey = null, bool apiKeyTouched = false)
    {
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
        if (apiKeyTouched)
        {
            if (string.IsNullOrWhiteSpace(newApiKey)) AIKey.Remove(RemoteAsrSettings.KeyId);
            else AIKey.Save(RemoteAsrSettings.KeyId, newApiKey.Trim());
        }
        Settings.UseRemoteAsr = useRemote;
        Settings.UseSonioxAsr = false;
        Settings.RemoteAsr = config.Clone();
        Settings.Save();

        if (useRemote && !Models.IsVadReady)
        {
            try
            {
                await Models.EnsureVadAsync();
            }
            catch (Exception ex)
            {
                Log.Debug($"remote-asr: vad download failed ({ex.GetType().Name})");
                Say(L.T("下载语音检测模型失败，请检查网络后重试"));
                return false;
            }
        }

        if (loading != null)
        {
            try { await loading; } catch { }
        }
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
        UnloadEngines();
        StateChanged?.Invoke();
        if (ModelsReady)
        {
            var ok = await EnsureEngines();
            StateChanged?.Invoke();
            return ok;
        }
        return true;
    }

    public async Task<bool> ApplySonioxAsrSettings(bool useSoniox, string model, string language,
        bool continuousStream, string? apiKey = null)
    {
        if (IsListening) return false;
        if (useSoniox)
        {
            if (!Models.IsReady(ActiveAsrModel))
            {
                Say(L.T("启用 Soniox 前，请先下载本地识别模型。"));
                return false;
            }
            if (!string.IsNullOrWhiteSpace(apiKey) && !AIKey.Save(SonioxRecognizer.KeyId, apiKey.Trim()))
            {
                Say(L.T("保存 API Key 失败，请重试"));
                return false;
            }
            if (AIKey.Read(SonioxRecognizer.KeyId) == null) return false;
        }

        if (loading is { } currentLoad)
        {
            try { await currentLoad; } catch { }
        }
        if (IsListening) return false;
        Settings.UseSonioxAsr = useSoniox;
        if (useSoniox) Settings.UseRemoteAsr = false;
        Settings.SonioxAsrModel = string.IsNullOrWhiteSpace(model) ? SonioxRecognizer.DefaultModel : model.Trim();
        Settings.SonioxAsrLanguage = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        Settings.SonioxContinuousStream = continuousStream;
        Settings.Save();

        UnloadEngines();
        var ok = !ModelsReady || await EnsureEngines();
        StateChanged?.Invoke();
        return ok;
    }

    /// Switches the active ASR model (and/or Whisper language hint) when idle, reloading the recognizer if ready.
    public async Task<bool> SwitchAsrModel(AsrModel nextModel, string? language = null)
    {
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
        Settings.UseRemoteAsr = false;
        Settings.UseSonioxAsr = false;
        Settings.AsrModel = AsrModels.IdOf(nextModel);
        if (language != null) Settings.AsrLanguage = language;
        Settings.Save();
        if (loading != null)
        {
            try { await loading; } catch { }
        }
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
        UnloadEngines();
        StateChanged?.Invoke();
        if (Models.IsReady(nextModel))
        {
            var ok = await EnsureEngines();
            StateChanged?.Invoke();
            return ok;
        }
        return true;
    }

    /// Deletes a non-active ASR model's files to free disk space.
    public bool DeleteAsrModel(AsrModel target)
    {
        if (IsListening || target == ActiveAsrModel) return false;
        Models.DeleteAsr(target);
        StateChanged?.Invoke();
        return true;
    }

    /// Makes sure the engines exist: false when the models still need downloading.
    public async Task<bool> EnsureEngines()
    {
        if (Meeting != null) return true;
        if (!ModelsReady) return false;
        loading ??= Task.Run(Load);
        try { await loading; }
        catch (Exception e)
        {
            loading = null;
            Log.Debug($"app: recognizer failed {e.Message}");
            Toast?.Invoke(L.T("识别模型加载失败：") + e.Message);
            return false;
        }
        return Meeting != null;
    }

    /// Developer switch (--feed): listen to this audio file instead of the PC, at real speed.
    public string? FeedFile { get; set; }
    /// Developer switch (--feed-mic): the microphone channel from this file too (with --feed), e.g. the
    /// video as a microphone hears it from the speakers.
    public string? FeedMicFile { get; set; }

    private readonly object captureStartGate = new();

    public async Task<bool> StartListening(string? resumeSessionId = null, string? project = null)
    {
        if (Volatile.Read(ref shutDown) != 0) return false;
        if (IsListening) return true;
        if (!await EnsureEngines()) return false;
        if (Meeting?.IsStopping == true)
        {
            Say(L.T("上一次识别还未结束，请稍后再试"));
            return false;
        }
        IAudioSource source;
        SwitchableSource? nextMic = null;
        if (FeedFile != null)
            source = FeedMicFile != null ? new BothEnds(new FileSource(FeedFile), new FileSource(FeedMicFile)) : new FileSource(FeedFile);
        else
        {
            // Listening to the cable would hear only our own interpreted voice, never the meeting.
            DefaultDevices.KeepRealSpeaker();
            // Both ends of the meeting, each recognized on its own: the far side in the video and me
            // in the room can talk at once. While I hold the interpreting key my words become a 我
            // line of their own, so the microphone is muted for them here.
            // The microphone can be closed and opened again from the panel or the subtitles mid-meeting;
            // while closed the device is let go and the channel hears silence, on the same clock.
            nextMic = DefaultDevices.Mics().Count > 0 ? new SwitchableSource(() => new MicSource(ListenMicId), Settings.ListenMic) : null;
            var mic = nextMic != null ? new SteadySource(nextMic) : null;
            source = new BothEnds(
                new SteadySource(new LoopbackSource()),
                mic,
                muteMic: () => Speak?.Status == SpeakEngine.State.Recording || Speak?.IsMonitoringPlayback == true,
                mutePc: () => Speak?.IsMonitoringPlayback == true);
        }
        try
        {
            lock (captureStartGate)
            {
                if (Volatile.Read(ref shutDown) != 0 || Meeting is not { } meeting)
                {
                    source.Dispose();
                    return false;
                }
                if (!meeting.TryStart(source, resumeSessionId, project)) return IsListening;
                micSwitch = nextMic;
            }
        }
        catch (Exception e)
        {
            Log.Debug($"listen: start failed ({e.GetType().Name})");
            Say(e is IOException ? e.Message : L.T("会议或分组已变更，请重新选择。"));
            return false;
        }
        StateChanged?.Invoke();
        return true;
    }

    public Task<bool> ResumeMeeting(string sessionId) => StartListening(sessionId);

    private SwitchableSource? micSwitch;

    /// The microphone button (panel and subtitles): heard or not, now and for the next meetings.
    public void SetMic(bool on)
    {
        if (Settings.ListenMic == on) return;
        Settings.ListenMic = on;
        Settings.Save();
        if (micSwitch != null) micSwitch.On = on;
        Log.Debug($"listen: microphone {(on ? "on" : "off")}");
        StateChanged?.Invoke();
    }

    /// The room's microphone: the one chosen, else my real one (never the cable, which is the
    /// system default while interpreting is on).
    public string? ListenMicId() =>
        Settings.ListenMicId is { } chosen && DefaultDevices.Active(chosen) ? chosen : Routing.MyMicId();

    public void StopListening()
    {
        Meeting?.Stop();
        StateChanged?.Invoke();
        Sync.RequestAutoSync(4000);
    }

    internal void StopListening(object expectedRun)
    {
        if (Meeting?.TryStop(expectedRun) != true) return;
        StateChanged?.Invoke();
        Sync.RequestAutoSync(4000);
    }

    public void SetPaused(bool paused) => Meeting?.SetPaused(paused);
    public void TogglePaused() => Meeting?.TogglePaused();

    public void KeepGoing() => Meeting?.KeepGoing();

    /// The translation switch (panel, tray menu, settings): one place, so they all agree.
    public void SetTranslation(bool on)
    {
        if (Settings.TranslationOn == on) return;
        Settings.TranslationOn = on;
        Settings.Save();
        if (on) Meeting?.TranslationResumed();
        StateChanged?.Invoke();
    }

    public SpeakerDisplayMode SpeakerDisplayFor(Session? s) => SpeakerLabels.DisplayModeOf(s, Settings.SpeakerDisplay);

    /// Who said a line of the live meeting ("发言人 2", a name, "名称（发言人 2）", or 发言人) and their number, if shown.
    public (string Who, int? Number) SpeakerOf(string? lineId)
    {
        if (lineId == null || LiveSessionId is not { } id || Store.Snapshot(id) is not { } s) return (L.T("发言人"), null);
        var line = s.Lines.FirstOrDefault(l => l.Id == lineId);
        if (line == null) return (L.T("发言人"), null);
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var mode = SpeakerDisplayFor(s);
        int? number = numbers.TryGetValue(lineId, out var n) ? n : null;
        var label = line.Speaker == "me" ? L.T("我") : number is { } speaker
            ? SpeakerLabels.Format(speaker, names.GetValueOrDefault(speaker), mode, num => L.F("发言人 {0}", num)) : L.T("发言人");
        return (label, number);
    }

    internal GlossaryContext GlossaryFor(string? sessionId) => new(
        TemplateFor(sessionId == null ? null : Store.Get(sessionId)).Id,
        sessionId == null ? null : Store.GroupOf(sessionId));

    private (string Text, IReadOnlyList<TermFix> Fixes) FixLiveText(string text)
    {
        if (!Settings.GlossaryOn) return (text, []);
        var context = GlossaryFor(LiveSessionId);
        return Glossary.FixWithDetails(text, context.Template, context.Project);
    }

    /// The glossary's AI check: only for a line with words that sound close to a term, and only
    /// corrections into the glossary's spellings are taken.
    private async Task<List<LineFix>?> CheckLine(string sessionId, string text)
    {
        if (!Settings.GlossaryAiCheck || !Settings.GlossaryOn || !Ai.Usable) return null;
        var context = GlossaryFor(sessionId);
        var suspects = Glossary.Suspects(text, context.Template, context.Project);
        if (suspects.Count == 0) return null;
        var terms = Glossary.ActiveTerms(context.Template, context.Project);
        var reply = await Ai.Chat(GlossaryAiCheck.Prompt(text, suspects, terms), "Judge each word.", AiClient.Priority.Notes,
            json: true, maxTokens: null, timeout: TimeSpan.FromSeconds(20), temperature: 0);
        var fixes = GlossaryAiCheck.Corrections(reply, suspects);
        Log.Debug($"glossary: AI check on {suspects.Count} suspect(s), {(fixes == null ? "no change taken" : $"{fixes.Count} correction(s)")}");
        return fixes;
    }

    private Task<Recognized?> RefineLineAsync(string sessionId, float[] samples, CancellationToken ct)
    {
        if (Settings.UseRemoteAsr || !Settings.RefineWithRemoteAsr || !Settings.RemoteAsr.IsConfigured())
            return Task.FromResult<Recognized?>(null);
        var context = GlossaryFor(sessionId);
        Func<string, (string Text, IReadOnlyList<TermFix>? Fixes)>? fix = Settings.GlossaryOn
            ? text => Glossary.FixWithDetails(text, context.Template, context.Project)
            : null;
        return RemoteAsrRecognizer.TranscribeOnceAsync(Settings.RemoteAsr, samples, fix, ct: ct);
    }

    private async Task OnFinalNotesAsync(string id)
    {
        await ExportFinalNotesAsync(id);
        // 生成纪要时一并生成整理稿: only when there is none yet or the transcript has grown since.
        if (Settings.CleanupWithNotes && Store.Get(id) is { } s && (s.Cleaned == null || s.Cleaned.Covered < Store.LinesOf(id).Count))
            Cleanup.Generate(id);
    }

    private Task ExportFinalNotesAsync(string id)
    {
        var group = Store.GroupOf(id);
        if (group == null || Store.GroupExportFolder(group) is not { } folder || Store.Snapshot(id) is not { EndedAt: not null } session)
            return Task.CompletedTask;
        return Task.Run(() =>
        {
            if (!SessionGroupExport.TryWrite(session, Store.SessionFolder(id), folder, SpeakerDisplayFor(session)))
                Ui(() => Toast?.Invoke(L.T("会议已保存，但自动导出失败。请检查分组绑定的文件夹。")));
        });
    }

    /// A short message at the corner of the screen.
    public void Say(string message) => Ui(() => Toast?.Invoke(message));

    /// A misheard word written right everywhere in one meeting: each line holding it is corrected
    /// (and marked, as glossary corrections are), and lines that had a translation are translated
    /// again. Returns how many places changed.
    public int CorrectMeeting(string sessionId, string heard, string right)
    {
        if (heard.Length == 0 || heard == right) return 0;
        var changed = new List<TranscriptLine>();
        var count = 0;
        Store.Mutate(sessionId, s =>
        {
            foreach (var l in s.Lines)
            {
                if (!l.Src.Contains(heard)) continue;
                count += Glossary.CountOf(l.Src, heard);
                l.Src = l.Src.Replace(heard, right);
                l.Fixes = LineFix.Merge(l.Fixes, [new LineFix { From = heard, To = right }]);
                changed.Add(l);
            }
        });
        foreach (var l in changed.Where(l => l.Dst != null && Settings.TranslationOn))
        {
            var line = l;
            _ = Task.Run(async () =>
            {
                var dst = await Translator.Translate(line.Src, line.SrcLang, line.DstLang, TranslationService.Kind.Sentence,
                    context: GlossaryFor(sessionId), names: NotesEngine.GlossaryFrom(Store.Get(sessionId)?.Notes));
                if (dst != null) Store.Mutate(sessionId, _ => line.Dst = dst);
            });
        }
        return count;
    }

    /// Attaches a PNG screenshot to a meeting and optionally runs AI vision extraction in the background.
    public MeetingSnapshot? AttachSnapshot(string sessionId, double secondsIn, byte[] pngBytes)
    {
        var snap = Store.AddSnapshot(sessionId, secondsIn, pngBytes, ".png");
        if (snap == null) return null;
        Say(L.T("已保存会议截图"));
        if (Settings.SnapshotVisionOn && Ai.HasKey)
            _ = DescribeSnapshotAsync(sessionId, snap.Id, pngBytes);
        return snap;
    }

    public async Task<bool> DescribeSnapshotAsync(string sessionId, string snapshotId, byte[]? pngBytes = null)
    {
        if (!Ai.HasKey) return false;
        try
        {
            if (pngBytes == null)
            {
                var snap = Store.Snapshot(sessionId)?.Snapshots?.FirstOrDefault(x => x.Id == snapshotId);
                if (snap == null) return false;
                var path = Path.Combine(Store.SessionFolder(sessionId), "snapshots", snap.FileName);
                if (!File.Exists(path)) return false;
                pngBytes = await File.ReadAllBytesAsync(path);
            }
            var caption = await Ai.DescribeImageAsync(pngBytes, "image/png");
            if (string.IsNullOrWhiteSpace(caption)) return false;
            Store.SetSnapshotCaption(sessionId, snapshotId, caption);
            Ui(() => NotesChanged?.Invoke());
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"snapshot: vision failed ({ex.GetType().Name})");
            return false;
        }
    }

    /// Whether this speaker has a saved or live voiceprint centroid that can be enrolled in the global library.
    public bool CanEnrollVoice(string sessionId, int voice) => VoiceVectorOf(sessionId, voice) != null;

    /// Enrolls a speaker's voiceprint centroid into the cross-meeting global voice library.
    public bool EnrollVoice(string sessionId, int voice, string name)
    {
        var vec = VoiceVectorOf(sessionId, voice);
        if (vec == null || string.IsNullOrWhiteSpace(name)) return false;
        return Voices.Enroll(name, vec) != null;
    }

    private float[]? VoiceVectorOf(string sessionId, int voice)
    {
        if (Meeting?.SessionId == sessionId && Meeting.VoiceCentroid(voice) is { Length: > 0 } live)
            return live;
        return Store.Snapshot(sessionId)?.VoiceVectors?.GetValueOrDefault(voice.ToString());
    }

    /// Names a voice in a meeting; every view of its notes redraws with the name.
    public void RenameVoice(string sessionId, int voice, string name)
    {
        UiWatch.Time("rename voice", () =>
        {
            // The name another speaker already goes by: the same person heard as two voices (issue #5).
            var twin = Store.Snapshot(sessionId) is { } s ? SpeakerLabels.NamedAlike(s, voice, name) : null;
            Store.SetVoiceName(sessionId, voice, name);
            if (twin is { } into)
            {
                if (Meeting != null) Meeting.MergeVoices(sessionId, voice, into);
                else Store.Mutate(sessionId, x => SpeakerLabels.MergeVoice(x, voice, into));
            }
            NotesChanged?.Invoke();
        });
    }

    public bool MergeVoice(string sessionId, int from, int into, bool live)
    {
        var merged = live ? Meeting?.MergeLiveVoices(sessionId, from, into) == true
            : Store.MergeArchivedVoices(sessionId, from, into);
        if (merged) NotesChanged?.Invoke();
        return merged;
    }

    public bool UndoVoiceMerge(string sessionId)
    {
        if (!Store.UndoVoiceMerge(sessionId)) return false;
        NotesChanged?.Invoke();
        return true;
    }

    /// Reassigns a single transcript line to another speaker ("me", an existing voice, or a new named speaker).
    public bool ReassignLineSpeaker(string sessionId, string lineId, string speaker, int? voice, string? newSpeakerName = null)
    {
        var changed = Store.ReassignLineSpeaker(sessionId, lineId, speaker, voice, newSpeakerName);
        if (changed)
        {
            LineChanged?.Invoke(lineId);
            NotesChanged?.Invoke();
        }
        return changed;
    }

    /// Updates a single transcript line's text (and optionally translation), notifies live views, and schedules cloud sync.
    public bool UpdateLineText(string sessionId, string lineId, string src, string? dst = null)
    {
        var changed = Store.UpdateLineText(sessionId, lineId, src, dst);
        if (changed)
        {
            LineChanged?.Invoke(lineId);
            Sync.RequestAutoSync(3000);
        }
        return changed;
    }

    /// Deletes a single transcript line, notifies live views, and schedules cloud sync.
    public bool DeleteLine(string sessionId, string lineId)
    {
        var removed = Store.DeleteLine(sessionId, lineId);
        if (removed)
        {
            LineChanged?.Invoke(lineId);
            Sync.RequestAutoSync(3000);
        }
        return removed;
    }

    /// Deletes multiple transcript lines in one save, notifies live views, and schedules cloud sync.
    public int DeleteLines(string sessionId, IEnumerable<string> lineIds)
    {
        var removed = Store.DeleteLines(sessionId, lineIds);
        if (removed > 0)
        {
            LineChanged?.Invoke("");
            Sync.RequestAutoSync(3000);
        }
        return removed;
    }

    /// Deletes transcript lines from `cutoffSeconds` (or `fromLineId`) onward, optionally shortening `EndedAt`.
    public int DeleteLinesAfter(string sessionId, double cutoffSeconds, string? fromLineId = null, bool shortenEndedAt = false)
    {
        var removed = Store.DeleteLinesAfter(sessionId, cutoffSeconds, fromLineId, shortenEndedAt);
        if (removed > 0 || shortenEndedAt)
        {
            LineChanged?.Invoke("");
            Sync.RequestAutoSync(3000);
        }
        return removed;
    }

    /// Shortens a finished meeting's `EndedAt` when local audio is trimmed, scheduling cloud sync if changed.
    public bool ShortenEndedAt(string sessionId, double maxDurationSeconds)
    {
        var changed = Store.ShortenEndedAt(sessionId, maxDurationSeconds);
        if (changed) Sync.RequestAutoSync(3000);
        return changed;
    }

    internal bool TranslationSourceWasRemoved { get; set; }
    private readonly AiClient translationAi;
    private string? translationAiProviderId;

    public void SaveSettings(string? editedProviderId = null)
    {
        TranslationSourceWasRemoved |= Settings.ResetMissingTranslationService();
        var id = Settings.SelectedTranslationProvider()?.Id;
        if (id != translationAiProviderId || (id != null && editedProviderId == id))
        {
            translationAiProviderId = id;
            translationAi.Refresh();
        }
        Settings.Save();
        if (micSwitch != null) micSwitch.On = Settings.ListenMic;
        // Checking the system mic asks Windows about every audio device (half a second or more): only
        // when 同声传译 or its routing changed, not for every switch flipped in settings (issue #1).
        ApplySpeakKey(route: routedFor != (Settings.SpeakEnabled, Settings.SpeakRouteMic));
        UpdateScreenAwake();
        StateChanged?.Invoke();
    }

    private void UpdateScreenAwake() => Ui(() => Native.SetKeepScreenOn(IsListening && Settings.KeepScreenOn));

    /// Reading text size for the records window (independent of the live panel); saved at once.
    public void SetReadingScale(double value)
    {
        Settings.ReadingScale = AppSettings.ClampReadingScale(value);
        ReadingScale.Instance.RecordsFactor = Settings.ReadingScale;
        SaveSettings();
    }

    /// Independent reading text size for the floating live panel; saved at once.
    public void SetLivePanelReadingScale(double value)
    {
        var clamped = AppSettings.ClampReadingScale(value);
        Settings.LivePanelReadingScale = clamped;
        ReadingScale.Instance.LivePanelFactor = clamped;
        SaveSettings();
    }

    /// Overall desktop UI scale (80%–200%, 5% steps) for Records, Settings, and secondary windows.
    public void SetUiScale(double value)
    {
        var clamped = AppSettings.ClampUiScale(value);
        Settings.UiScale = clamped;
        ReadingScale.Instance.UiFactor = clamped;
        SaveSettings();
        if (System.Windows.Application.Current is { } app)
            foreach (System.Windows.Window w in app.Windows)
                if (w is MainWindow or SettingsWindow or GlossaryWindow or TemplateWindow or TodoCenterWindow)
                    Theme.ClampWindowToWorkArea(w);
    }

    /// Applies and persists the selected Light / Dark / Follow-System theme immediately.
    public void SetTheme(AppTheme mode)
    {
        Settings.Theme = mode;
        Theme.Apply(mode);
        SaveSettings();
    }

    private (bool On, bool Route)? routedFor;

    /// 同声传译 on or off: the push-to-talk key is watched, and the system mic switched, only while it is on.
    public void ApplySpeakKey(bool route = true)
    {
        if (route)
        {
            routedFor = (Settings.SpeakEnabled, Settings.SpeakRouteMic);
            try { Routing.Apply(); }
            catch (Exception e) { Log.Debug($"routing: {e.Message}"); }
        }
        var key = SpeakKeys.WindowsVk(Settings.SpeakKey);
        if (!Settings.SpeakEnabled)
        {
            keyWatch?.Dispose();
            keyWatch = null;
            return;
        }
        if (keyWatch == null)
        {
            keyWatch = new Native.KeyWatch(key);
            keyWatch.Down += BeginHoldSpeak;
            keyWatch.Up += EndHoldSpeak;
        }
        keyWatch.Key = key;
    }

    private volatile bool speakKeyDown;

    public void BeginHoldSpeak()
    {
        speakKeyDown = true;
        Ui(() => _ = PressSpeak());
    }

    public void EndHoldSpeak()
    {
        speakKeyDown = false;
        Ui(() => Speak?.Release());
    }

    private async Task PressSpeak()
    {
        if (!await EnsureEngines()) { Toast?.Invoke(L.T("请先完成识别模型下载")); return; }
        if (!speakKeyDown) return;
        Speak?.Press();
    }

    /// One-click VB-CABLE (settings and setup share it). Returns what to tell the user, null when it just worked.
    public async Task<string?> InstallCable(IProgress<string>? progress = null)
    {
        var (result, error) = await VirtualCable.Install(progress);
        if (result == VirtualCable.InstallResult.Installed) ApplySpeakKey();
        StateChanged?.Invoke();
        return result switch
        {
            VirtualCable.InstallResult.Installed => null,
            VirtualCable.InstallResult.NeedsRestart => L.T("安装程序已经运行完。如果这里还显示没装上，重启电脑后就能用了。"),
            VirtualCable.InstallResult.Cancelled => L.T("安装已取消。"),
            _ => L.T("安装没成功：") + error + L.T("。也可以去 vb-audio.com/Cable 手动下载安装。"),
        };
    }

    private int shutDown;
    private readonly CancellationTokenSource archiveEchoShutdown = new();

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref shutDown, 1) != 0) return;
        if (ui.CheckAccess()) Native.SetKeepScreenOn(false);
        else try { ui.Invoke(() => Native.SetKeepScreenOn(false)); } catch { }
        Sync.Dispose();
        keyWatch?.Dispose();
        try { Routing.Restore(); }
        catch (Exception e) { Log.Debug($"routing: restore failed {e.Message}"); }
        // Skip optional echo processing on exit, and let any in-flight startup seal its tracks before waiting.
        archiveEchoShutdown.Cancel();
        MeetingController? meeting;
        lock (captureStartGate) meeting = Meeting;
        meeting?.Stop();
        Store.WaitRecordingSavesAsync().GetAwaiter().GetResult();
        Store.DiscardRedoTracks();
        archiveEchoShutdown.Dispose();
        Store.Flush();
    }
}
