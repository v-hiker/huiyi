using System.Globalization;
using Android.Content;
using Android.OS;
using HuiYi.App.Platform;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speak;
using HuiYi.Speech;
using HuiYi.Sync;

namespace HuiYi.App.Core;

/// Product identity shared across Android UI surfaces.
public static class Brand
{
    public static string Name => L.Language.StartsWith("zh") ? L.T("会译") : "HuiYi";
    public static string Tagline => L.T("会议实时字幕与纪要");
}

/// Coordinates HuiYi.Core engines on Android and marshals worker-thread events onto the main Looper.
public sealed class AndroidAppModel
{
    public AppSettings Settings { get; }
    public SessionStore Store { get; }
    public AiClient Ai { get; }
    public ModelStore Models { get; }
    public TranslationService Translator { get; }
    public NotesEngine Notes { get; }
    /// 整理稿 (issue #61): the transcript cleaned up by the AI, one meeting at a time.
    public CleanupEngine Cleanup { get; }
    public Glossary Glossary { get; }
    public GlossaryReview GlossaryReview { get; } = new();
    public VoiceLibrary Voices { get; }
    public List<NoteTemplate> MyTemplates { get; }
    public SyncEngine Sync { get; }
    public AndroidUpdater Updates { get; }
    public MeetingController? Meeting { get; private set; }
    public ISpeechRecognizer? Recognizer { get; private set; }
    /// 面对面翻译: hold, speak, and the translation is said out loud (SpeakEngine on the phone speaker).
    public SpeakEngine? Speak { get; private set; }
    private AndroidSpeakPlatform? speakPlatform;

    public IReadOnlyList<NoteTemplate> Templates => NoteTemplates.All(MyTemplates);

    public NoteTemplate TemplateFor(Session? s) =>
        NoteTemplates.Find(s?.TemplateId ?? Settings.DefaultTemplateId, MyTemplates);

    public SpeakerDisplayMode SpeakerDisplayFor(Session? s) =>
        SpeakerLabels.DisplayModeOf(s, Settings.SpeakerDisplay);

    public bool IsListening => Meeting?.IsListening == true;
    public bool IsPaused => Meeting?.IsPaused == true;
    public string? LiveSessionId => Meeting?.SessionId;
    public object? ListeningRun => Meeting?.ListeningRun;
    public bool IsMicMuted { get; private set; }
    public bool IsMicSilenced { get; private set; }
    public MeetingController.Subtitle? CurrentSubtitle { get; private set; }
    public MeetingEndWatch.Pending? CurrentEndPending { get; private set; }

    /// Bound by MeetingForegroundService so idle memory cleanup and cold-start checks know when background work is active.
    public Func<bool> IsBackgroundServiceBusy { get; set; } = () => false;
    public Func<Context, Task>? OnStartMeetingRequested { get; set; }
    public Action<Context>? OnStopMeetingRequested { get; set; }

    public event Action? StateChanged;
    public event Action? ReadingScaleChanged;
    public event Action<string>? MeetingEnded;
    public event Action<MeetingController.Subtitle>? Subtitle;
    public event Action<string>? LineChanged;
    public event Action<MeetingEndWatch.Pending?>? EndPending;
    public event Action? NotesChanged;
    public event Action? CleanupChanged;
    public event Action<string>? Toast;
    /// The face-to-face engine's state changed (listening, translating, speaking, idle).
    public event Action? SpeakChanged;
    /// A face-to-face turn: what was said and in which language, and what was spoken.
    public event Action<string, string, string, string>? Spoke;
    public event Action<bool>? MicSilencedChanged;

    private readonly Handler mainHandler = new(Looper.MainLooper!);
    private readonly object engineGate = new();
    private readonly SemaphoreSlim listenGate = new(1, 1);
    private string? pendingResumeSessionId;
    private string? pendingProjectId;
    private Task<bool>? loading;
    private bool isLoading;
    private int startingCount;
    private long stopEpoch;
    private int shutDown;
    private readonly object captureStartGate = new();
    private ListenEngine? listenEngine;
    private SonioxRecognizer? sonioxRecognizer;
    private Voiceprints? voiceprints;
    private bool printsFailed;

    public void SetTheme(AppTheme theme)
    {
        if (Settings.Theme == theme) return;
        Settings.Theme = theme;
        Settings.Save();
        UI.AppColors.ApplyAppTheme(theme);
    }

    public void SetReadingScale(double value)
    {
        var clamped = AppSettings.ClampReadingScale(value);
        if (Math.Abs(Settings.ReadingScale - clamped) < 0.001) return;
        Settings.ReadingScale = clamped;
        Settings.Save();
        Ui(() =>
        {
            ReadingScaleChanged?.Invoke();
            StateChanged?.Invoke();
        });
    }

    public void SetLivePanelReadingScale(double value)
    {
        var clamped = AppSettings.ClampReadingScale(value);
        if (Settings.LivePanelReadingScale is { } current && Math.Abs(current - clamped) < 0.001) return;
        Settings.LivePanelReadingScale = clamped;
        Settings.Save();
        Ui(() =>
        {
            ReadingScaleChanged?.Invoke();
            StateChanged?.Invoke();
        });
    }

    public AndroidAppModel()
    {
        Settings = AppSettings.Load();
        L.SetLanguage(L.Resolve(Settings.UiLanguage, SystemLanguages().FirstOrDefault()));

        Store = new SessionStore();
        Models = new ModelStore { PreferChinaMirror = Settings.ChinaMirror };
        Ai = new AiClient { Provider = Settings.ActiveProvider };
        Ai.Refresh();

        TranslationSourceWasRemoved = Settings.ResetMissingTranslationService();
        if (TranslationSourceWasRemoved) Settings.Save();
        translationAi = Ai.CreateSibling(Settings.SelectedTranslationProvider);
        translationAiProviderId = Settings.SelectedTranslationProvider()?.Id;
        Translator = new TranslationService(Ai, translationAi);
        MyTemplates = NoteTemplates.LoadMine();
        Glossary = new Glossary(projectExists: Store.HasGroup);
        Voices = new VoiceLibrary();
        Updates = new AndroidUpdater(global::Android.App.Application.Context, Ui, () => Settings.ChinaMirror);
        Notes = new NotesEngine(Ai, Store)
        {
            Template = TemplateFor,
            SpeakerDisplay = SpeakerDisplayFor,
            Terms = Glossary,
            UseGlossary = () => Settings.GlossaryOn,
            GlossaryProject = s => Store.GroupOf(s.Id),
            Live = () => Settings.LiveNotes,
            Language = () => Languages.EnglishName(Settings.NotesLanguage != "auto"
                ? Settings.NotesLanguage
                : Settings.Target != "auto" ? Settings.Target : Languages.MyLanguage(SystemLanguages())),
            OnFinalNotes = CleanupAfterNotes,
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
        Glossary.CurrentTemplate = () => LiveSessionId is { } live
            ? TemplateFor(Store.Get(live)).Id
            : Settings.DefaultTemplateId;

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

        CleanupOrphanedRecordings();
        _ = Task.Run(() => AudioArchive.PruneExpired(Store, Settings.AudioRetentionDays));
        if (Ai.State == AiClient.KeyState.Unchecked) _ = Ai.Check();
        Sync.RequestAutoSync(2500);
    }

    /// 生成纪要时一并生成整理稿: once the final notes are in, write the 整理稿 too unless it already covers every line.
    private Task CleanupAfterNotes(string id)
    {
        if (Settings.CleanupWithNotes && Store.Get(id) is { } s && (s.Cleaned == null || s.Cleaned.Covered < s.Lines.Count))
            Cleanup.Generate(id);
        return Task.CompletedTask;
    }

    public void Ui(Action action)
    {
        if (Looper.MainLooper?.IsCurrentThread == true) action();
        else mainHandler.Post(action);
    }

    public static IReadOnlyList<string> SystemLanguages()
    {
        try
        {
            var list = LocaleList.Default;
            if (list != null && list.Size() > 0)
            {
                var languages = new List<string>(list.Size());
                for (var i = 0; i < list.Size(); i++)
                {
                    var tag = list.Get(i)?.ToLanguageTag();
                    if (!string.IsNullOrWhiteSpace(tag)) languages.Add(tag!);
                }
                if (languages.Count > 0) return languages;
            }
        }
        catch
        {
            // Fall back to .NET UI culture when LocaleList is unavailable.
        }
        return [CultureInfo.CurrentUICulture.Name];
    }

    public AsrModel ActiveAsrModel => AsrModels.Parse(Settings.AsrModel);
    public bool ModelsReady => Settings.UseSonioxAsr
        ? (Models.IsReady(ActiveAsrModel) && AIKey.Read(SonioxRecognizer.KeyId) != null)
        : Settings.UseRemoteAsr
            ? (Models.IsVadReady && Settings.RemoteAsr.IsConfigured())
            : Models.IsReady(ActiveAsrModel);

    /// Ensures the speech recognizer and meeting controller are loaded; returns false when models are missing or fail to load.
    public async Task<bool> EnsureEnginesAsync()
    {
        Task<bool> task;
        lock (engineGate)
        {
            if (Meeting != null) return true;
            if (!ModelsReady) return false;
            if (loading == null)
            {
                isLoading = true;
                loading = Task.Run(LoadCore);
            }
            task = loading;
        }
        try
        {
            var ok = await task;
            if (!ok)
            {
                lock (engineGate)
                {
                    if (ReferenceEquals(loading, task)) loading = null;
                }
            }
            return ok;
        }
        catch (Exception e)
        {
            lock (engineGate)
            {
                if (ReferenceEquals(loading, task)) loading = null;
            }
            Log.Debug($"app: recognizer failed {e.Message}");
            Ui(() => Toast?.Invoke(L.T("识别模型加载失败：") + e.Message));
            return false;
        }
    }

    private bool LoadCore()
    {
        ISpeechRecognizer? rec = null;
        SonioxRecognizer? soniox = null;
        ListenEngine? listen = null;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var threads = Math.Clamp(System.Environment.ProcessorCount / 2, 2, 4);
            var asrModel = ActiveAsrModel;
            var asrLang = Settings.AsrLanguage;
            var useRemote = Settings.UseRemoteAsr && Settings.RemoteAsr.IsConfigured();
            TimeSpan partialInterval;
            float maxSpeech;
            if (Settings.UseSonioxAsr)
            {
                var key = AIKey.Read(SonioxRecognizer.KeyId)
                    ?? throw new InvalidOperationException(L.T("请先填写 Soniox 的 API Key"));
                rec = new Recognizer(Models, threads: threads, model: asrModel, language: asrLang)
                {
                    Fix = FixLiveText
                };
                soniox = new SonioxRecognizer(key, Settings.SonioxAsrModel, Settings.SonioxAsrLanguage,
                    fallback: rec, failed: _ => Say(L.T("Soniox 请求失败，已改用本地识别。")))
                {
                    Fix = FixLiveText
                };
                partialInterval = TimeSpan.Zero;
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
                    Fix = FixLiveText
                };
                partialInterval = TimeSpan.Zero;
                maxSpeech = 10f;
            }
            else
            {
                rec = new Recognizer(Models, threads: threads, model: asrModel, language: asrLang)
                {
                    Fix = FixLiveText
                };
                // Whisper decodes autoregressively over a 30 s window: use 10 s max segments (cut at acoustic
                // energy valleys) for full-sentence context without mid-word chops; Base keeps paced live drafts
                // (1.4 s) while heavier Small decodes finished segments only.
                partialInterval = asrModel switch
                {
                    AsrModel.WhisperBase => TimeSpan.FromMilliseconds(1400),
                    AsrModel.WhisperSmall => TimeSpan.Zero,
                    _ => TimeSpan.FromMilliseconds(600),
                };
                maxSpeech = AsrModels.IsWhisper(asrModel) ? 10f : 12f;
            }
            listen = new ListenEngine(soniox ?? rec, Models, partialInterval, maxSpeech: maxSpeech,
                echoRecognizer: soniox == null ? null : rec);
            // Voiceprints load lazily on first use; without the model, lines stay unlabelled.
            Voiceprints? Prints()
            {
                lock (engineGate)
                {
                    if (voiceprints != null || printsFailed) return voiceprints;
                    try { voiceprints = new Voiceprints(Models, threads: threads); }
                    catch (Exception e)
                    {
                        printsFailed = true;
                        Log.Debug($"voiceprint model failed to load: {e.Message}");
                    }
                    return voiceprints;
                }
            }
            var tagger = new SpeakerTagger(Prints);
            listen.Turns = (samples, heard) =>
            {
                if (!Settings.SpeakerVoices || Prints() is not { } p) return [];
                var finder = new TurnFinder(p.Embed, tagger.Nearest);
                return finder.Points(samples, heard.SentenceEnds());
            };
            var meeting = new MeetingController(Settings, Store, Translator, Notes, listen, SystemLanguages,
                tagger, new SpeakerNamer(Ai, Store), Voices);
            meeting.VocabularyContext = GlossaryFor;
            meeting.SubtitleChanged += s => Ui(() =>
            {
                if (!ReferenceEquals(Meeting, meeting) || !meeting.AcceptsSubtitle(s)) return;
                CurrentSubtitle = s.Live ? s : null;
                Subtitle?.Invoke(s);
            });
            meeting.LineChanged += id => Ui(() => LineChanged?.Invoke(id));
            meeting.StateChanged += () => Ui(() =>
            {
                if (!IsListening)
                {
                    CurrentSubtitle = null;
                    CurrentEndPending = null;
                }
                StateChanged?.Invoke();
            });
            meeting.MeetingEnded += id => Ui(() => MeetingEnded?.Invoke(id));
            meeting.Error += m => Ui(() => Toast?.Invoke(m));
            meeting.EndPending += p => Ui(() =>
            {
                CurrentEndPending = p;
                EndPending?.Invoke(p);
            });
            meeting.Redo = (slice, lines, step) => Prints() is { } vp
                ? MeetingRedo.Run(slice, lines, vp.Embed, rec.Recognize, step)
                : null;
            meeting.ArchiveAudio = (id, paths) => Store.WriteRecordingArchive(id, paths, (folder, inputs) =>
            {
                var outWav = Path.Combine(folder, "audio.wav");
                return AudioArchive.MixWavsToMonoPcm16(inputs, outWav) ? outWav : null;
            });
            meeting.CheckLine = CheckLine;
            if (soniox == null) meeting.RefineLine = RefineLineAsync;
            meeting.Redone += (_, relabelled, split) => Ui(() => Toast?.Invoke(
                L.F("已用整场录音重新校对了发言人：{0} 句有调整{1}，纪要会随之更新。",
                    relabelled + split,
                    split > 0 ? $"（其中 {split} 句拆成了两个人）" : "")));

            speakPlatform ??= new AndroidSpeakPlatform(Android.App.Application.Context);
            var speak = new SpeakEngine(Settings, rec, Translator, () => meeting.TheirLanguage, SystemLanguages, Ai, speakPlatform)
            {
                GlossaryContextFor = () => GlossaryFor(meeting.SessionId),
            };
            speak.StateChanged += () => Ui(() => SpeakChanged?.Invoke());
            speak.Problem += m => Ui(() => Toast?.Invoke(m));
            speak.Spoke += (src, sl, dst, dl) => Ui(() => Spoke?.Invoke(src, sl, dst, dl));

            lock (engineGate)
            {
                Recognizer = rec;
                sonioxRecognizer = soniox;
                listenEngine = listen;
                Meeting = meeting;
                Speak = speak;
            }
            Log.Debug(soniox != null
                ? $"app: soniox recognizer ready in {watch.ElapsedMilliseconds} ms"
                : useRemote
                    ? $"app: remote recognizer ({Settings.RemoteAsr.Provider}/{Settings.RemoteAsr.Protocol}) ready in {watch.ElapsedMilliseconds} ms"
                    : $"app: recognizer ({AsrModels.IdOf(asrModel)}, lang={asrLang}) loaded in {watch.ElapsedMilliseconds} ms (threads={threads})");
            return true;
        }
        catch
        {
            try { listen?.Dispose(); } catch { }
            try { (soniox ?? rec)?.Dispose(); } catch { }
            throw;
        }
        finally
        {
            lock (engineGate) isLoading = false;
        }
    }

    /// Switches between local ASR and remote ASR, saving the encrypted API key when touched and reloading engines.
    public async Task<bool> ApplyRemoteAsrSettingsAsync(bool useRemote, RemoteAsrSettings config, string? newApiKey = null, bool apiKeyTouched = false)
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

        Task<bool>? pending;
        lock (engineGate) pending = loading;
        if (pending != null)
        {
            try { await pending; } catch { }
        }
        if (!DisposeCachedEngines()) return false;
        Ui(() => StateChanged?.Invoke());
        if (ModelsReady)
        {
            var ok = await EnsureEnginesAsync();
            Ui(() => StateChanged?.Invoke());
            return ok;
        }
        return true;
    }

    /// Configures Soniox realtime ASR (requiring an installed local fallback model and encrypted key).
    public async Task<bool> ApplySonioxAsrSettingsAsync(bool useSoniox, string model, string language,
        bool continuousStream, string? apiKey = null)
    {
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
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

        Task<bool>? pending;
        lock (engineGate) pending = loading;
        if (pending != null)
        {
            try { await pending; } catch { }
        }
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;

        Settings.UseSonioxAsr = useSoniox;
        if (useSoniox) Settings.UseRemoteAsr = false;
        Settings.SonioxAsrModel = string.IsNullOrWhiteSpace(model) ? SonioxRecognizer.DefaultModel : model.Trim();
        Settings.SonioxAsrLanguage = string.IsNullOrWhiteSpace(language) ? "auto" : language.Trim();
        Settings.SonioxContinuousStream = continuousStream;
        Settings.Save();

        if (!DisposeCachedEngines()) return false;
        Ui(() => StateChanged?.Invoke());
        if (ModelsReady)
        {
            var ok = await EnsureEnginesAsync();
            Ui(() => StateChanged?.Invoke());
            return ok;
        }
        return true;
    }

    /// Switches the active ASR model (and/or Whisper language hint) when idle, unloading old engines.
    public async Task<bool> SwitchAsrModelAsync(AsrModel nextModel, string? language = null)
    {
        if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true) return false;
        Settings.UseRemoteAsr = false;
        Settings.UseSonioxAsr = false;
        Settings.AsrModel = AsrModels.IdOf(nextModel);
        if (language != null) Settings.AsrLanguage = language;
        Settings.Save();
        Task<bool>? pending;
        lock (engineGate) pending = loading;
        if (pending != null)
        {
            try { await pending; } catch { }
        }
        if (!DisposeCachedEngines()) return false;
        Ui(() => StateChanged?.Invoke());
        if (Models.IsReady(nextModel))
        {
            var ok = await EnsureEnginesAsync();
            Ui(() => StateChanged?.Invoke());
            return ok;
        }
        return true;
    }

    private bool DisposeCachedEngines()
    {
        ISpeechRecognizer? rec;
        Voiceprints? prints;
        ListenEngine? listen;
        lock (engineGate)
        {
            if (IsListening || Meeting?.IsStopping == true || Meeting?.IsRedoing == true || startingCount > 0) return false;
            rec = sonioxRecognizer ?? Recognizer;
            prints = voiceprints;
            listen = listenEngine;
            Recognizer = null;
            sonioxRecognizer = null;
            voiceprints = null;
            printsFailed = false;
            listenEngine = null;
            Meeting = null;
            Speak = null;
            loading = null;
        }
        try { listen?.Dispose(); } catch { }
        try { prints?.Dispose(); } catch { }
        try { rec?.Dispose(); } catch { }
        return true;
    }

    /// Deletes a non-active ASR model's files to free device storage.
    public bool DeleteAsrModel(AsrModel target)
    {
        if (IsListening || target == ActiveAsrModel) return false;
        Models.DeleteAsr(target);
        Ui(() => StateChanged?.Invoke());
        return true;
    }

    public Task StartMeeting(Context context, string? resumeSessionId = null, string? project = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!string.IsNullOrWhiteSpace(resumeSessionId) && IsListening) return Task.CompletedTask;
        var resume = string.IsNullOrWhiteSpace(resumeSessionId) ? null : resumeSessionId;
        var proj = resume == null && !string.IsNullOrWhiteSpace(project) ? project : null;
        Interlocked.Exchange(ref pendingResumeSessionId, resume);
        Interlocked.Exchange(ref pendingProjectId, proj);
        return OnStartMeetingRequested != null ? OnStartMeetingRequested(context) : Task.CompletedTask;
    }

    public Task ResumeMeeting(Context context, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(sessionId) || IsListening) return Task.CompletedTask;
        return StartMeeting(context, resumeSessionId: sessionId);
    }

    public void StopMeeting(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        OnStopMeetingRequested?.Invoke(context);
    }

    /// Stops the meeting only if the active listening run still matches `expectedRun`,
    /// so a stale confirmation dialog from an earlier run can never stop a new or resumed meeting.
    public bool StopMeeting(Context context, object expectedRun)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(expectedRun);
        MeetingController? meeting;
        lock (engineGate)
        {
            meeting = Meeting;
            if (meeting == null || !ReferenceEquals(meeting.ListeningRun, expectedRun)) return false;
        }
        if (!meeting.TryStop(expectedRun)) return false;
        lock (engineGate) stopEpoch++;
        IsMicMuted = false;
        ReportMicSilenced(false);
        Ui(() =>
        {
            CurrentSubtitle = null;
            CurrentEndPending = null;
            StateChanged?.Invoke();
        });
        Sync.RequestAutoSync(4000);
        OnStopMeetingRequested?.Invoke(context);
        return true;
    }

    public void SetPaused(bool paused)
    {
        Meeting?.SetPaused(paused);
    }

    public void TogglePaused()
    {
        Meeting?.TogglePaused();
    }

    public void SetMicMuted(bool muted)
    {
        if (IsMicMuted == muted) return;
        IsMicMuted = muted;
        Log.Debug($"mic: user mute {(muted ? "on" : "off")}");
        Ui(() => StateChanged?.Invoke());
    }

    public void ToggleMicMuted() => SetMicMuted(!IsMicMuted);

    /// Loads engines if needed and begins listening on the supplied audio source.
    public async Task<bool> StartListeningInternalAsync(IAudioSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        long myEpoch;
        lock (engineGate)
        {
            myEpoch = stopEpoch;
            startingCount++;
        }
        var gateAcquired = false;
        try
        {
            await listenGate.WaitAsync();
            gateAcquired = true;

            var aborted = false;
            lock (engineGate)
            {
                if (Volatile.Read(ref shutDown) != 0 || stopEpoch != myEpoch || IsListening) aborted = true;
            }
            if (aborted)
            {
                Interlocked.Exchange(ref pendingResumeSessionId, null);
                Interlocked.Exchange(ref pendingProjectId, null);
                try { source.Dispose(); } catch { }
                return false;
            }

            if (!await EnsureEnginesAsync())
            {
                Interlocked.Exchange(ref pendingResumeSessionId, null);
                Interlocked.Exchange(ref pendingProjectId, null);
                try { source.Dispose(); } catch { }
                return false;
            }

            MeetingController? meeting = null;
            lock (engineGate)
            {
                if (stopEpoch != myEpoch)
                {
                    aborted = true;
                }
                else
                {
                    meeting = Meeting;
                    if (meeting == null || meeting.IsListening) aborted = true;
                }
            }
            if (aborted || meeting == null)
            {
                Interlocked.Exchange(ref pendingResumeSessionId, null);
                Interlocked.Exchange(ref pendingProjectId, null);
                try { source.Dispose(); } catch { }
                return false;
            }

            IsMicMuted = false;
            ReportMicSilenced(false);
            var resumeId = Interlocked.Exchange(ref pendingResumeSessionId, null);
            var projectId = Interlocked.Exchange(ref pendingProjectId, null);
            try
            {
                lock (captureStartGate)
                {
                    if (Volatile.Read(ref shutDown) != 0)
                    {
                        source.Dispose();
                        return false;
                    }
                    if (!meeting.TryStart(source, resumeId, resumeId == null ? projectId : null))
                    {
                        if (meeting.IsStopping) Say(L.T("上一次识别还未结束，请稍后再试"));
                        return false;
                    }
                }
            }
            catch (Exception e)
            {
                ReportMicSilenced(false);
                Log.Debug($"listen: start failed ({e.GetType().Name})");
                Ui(() =>
                {
                    Toast?.Invoke(e is IOException ? e.Message : L.T("会议或分组已变更，请重新选择。"));
                    StateChanged?.Invoke();
                });
                return false;
            }

            var stoppedDuringStart = false;
            lock (engineGate)
            {
                if (stopEpoch != myEpoch) stoppedDuringStart = true;
            }
            if (stoppedDuringStart)
            {
                meeting.Stop();
                ReportMicSilenced(false);
                Ui(() => StateChanged?.Invoke());
                return false;
            }

            Ui(() => StateChanged?.Invoke());
            return true;
        }
        finally
        {
            if (gateAcquired) listenGate.Release();
            lock (engineGate) startingCount--;
        }
    }

    /// Stops active capture immediately and notifies observers.
    public void StopListeningInternal()
    {
        MeetingController? meeting;
        lock (engineGate)
        {
            stopEpoch++;
            meeting = Meeting;
        }
        meeting?.Stop();
        IsMicMuted = false;
        ReportMicSilenced(false);
        Ui(() =>
        {
            CurrentSubtitle = null;
            CurrentEndPending = null;
            StateChanged?.Invoke();
        });
        Sync.RequestAutoSync(4000);
    }

    /// Waits until both MeetingRedo and final Notes generation (including any pass triggered by Redo) finish.
    public async Task WaitAllPostProcessingAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var waited = false;
        try
        {
            while (true)
            {
                MeetingController? meeting;
                lock (engineGate) meeting = Meeting;
                var redoing = meeting?.IsRedoing == true;
                var noting = Notes.IsBusy;
                if (!redoing && !noting) return;

                waited = true;
                if (meeting != null) await meeting.WaitPostProcessAsync(ct);
                await Notes.WaitIdleAsync(ct);
            }
        }
        finally
        {
            if (waited) Ui(() => StateChanged?.Invoke());
        }
    }

    public void ReportMicSilenced(bool silenced)
    {
        if (IsMicSilenced == silenced) return;
        IsMicSilenced = silenced;
        Ui(() => MicSilencedChanged?.Invoke(silenced));
    }

    public void KeepGoing() => Meeting?.KeepGoing();

    public void SetTranslation(bool on)
    {
        if (Settings.TranslationOn == on) return;
        Settings.TranslationOn = on;
        Settings.Save();
        if (on) Meeting?.TranslationResumed();
        Ui(() => StateChanged?.Invoke());
    }

    /// Returns the display speaker label and optional speaker number for a live transcript line.
    public (string Who, int? Number) SpeakerOf(string? lineId)
    {
        if (lineId == null || LiveSessionId is not { } id || Store.Snapshot(id) is not { } s)
            return (L.T("发言人"), null);
        var line = s.Lines.FirstOrDefault(l => l.Id == lineId);
        if (line == null) return (L.T("发言人"), null);
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var mode = SpeakerDisplayFor(s);
        int? number = numbers.TryGetValue(lineId, out var n) ? n : null;
        var label = line.Speaker == "me" ? L.T("我")
            : number is { } speaker ? SpeakerLabels.Format(speaker, names.GetValueOrDefault(speaker), mode, num => L.F("发言人 {0}", num))
            : L.T("发言人");
        return (label, number);
    }

    public GlossaryContext GlossaryFor(string? sessionId) => new(
        TemplateFor(sessionId == null ? null : Store.Get(sessionId)).Id,
        sessionId == null ? null : Store.GroupOf(sessionId));

    private (string Text, IReadOnlyList<TermFix> Fixes) FixLiveText(string text)
    {
        if (!Settings.GlossaryOn) return (text, []);
        var context = GlossaryFor(LiveSessionId);
        return Glossary.FixWithDetails(text, context.Template, context.Project);
    }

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

    public void Say(string message) => Ui(() => Toast?.Invoke(message));

    /// Replaces a misheard phrase across all lines in a meeting and re-translates affected lines.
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
        if (changed.Count > 0) Ui(() => LineChanged?.Invoke(""));
        foreach (var l in changed.Where(l => l.Dst != null && Settings.TranslationOn))
        {
            var line = l;
            _ = Task.Run(async () =>
            {
                var dst = await Translator.Translate(line.Src, line.SrcLang, line.DstLang, TranslationService.Kind.Sentence,
                    context: GlossaryFor(sessionId), names: NotesEngine.GlossaryFrom(Store.Get(sessionId)?.Notes));
                if (dst != null)
                {
                    Store.Mutate(sessionId, _ => line.Dst = dst);
                    Ui(() => LineChanged?.Invoke(line.Id));
                }
            });
        }
        return count;
    }

    /// Whether this speaker has a live or saved voiceprint centroid that can be enrolled in the global library.
    public bool CanEnrollVoice(string sessionId, int voice) => VoiceVectorOf(sessionId, voice) != null;

    /// Attaches a photo/screenshot to a meeting and optionally runs AI vision extraction in the background.
    public MeetingSnapshot? AttachSnapshot(string sessionId, double secondsIn, byte[] imageBytes, string ext = ".jpg")
    {
        var snap = Store.AddSnapshot(sessionId, secondsIn, imageBytes, ext);
        if (snap == null) return null;
        Ui(() => NotesChanged?.Invoke());
        Say(L.T("已保存会议截图"));
        if (Settings.SnapshotVisionOn && Ai.HasKey)
        {
            var mime = ext.Equals(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            _ = DescribeSnapshotAsync(sessionId, snap.Id, imageBytes, mime);
        }
        return snap;
    }

    public async Task<bool> DescribeSnapshotAsync(string sessionId, string snapshotId, byte[]? imageBytes = null, string? mimeType = null)
    {
        if (!Ai.HasKey) return false;
        try
        {
            var mime = mimeType ?? "image/jpeg";
            if (imageBytes == null)
            {
                var snap = Store.Snapshot(sessionId)?.Snapshots?.FirstOrDefault(x => x.Id == snapshotId);
                if (snap == null) return false;
                var path = Path.Combine(Store.SessionFolder(sessionId), "snapshots", snap.FileName);
                if (!File.Exists(path)) return false;
                imageBytes = await File.ReadAllBytesAsync(path);
                mime = snap.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            }
            var caption = await Ai.DescribeImageAsync(imageBytes, mime);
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

    /// Downscales an Android content URI into a compact JPEG byte array suitable for local archival and AI vision.
    public static byte[]? CompressUriToJpeg(Context context, Android.Net.Uri uri, int maxDim = 1600)
    {
        try
        {
            var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
            using (var s1 = context.ContentResolver?.OpenInputStream(uri))
            {
                if (s1 == null) return null;
                Android.Graphics.BitmapFactory.DecodeStream(s1, null, bounds);
            }
            if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0) return null;

            var sample = 1;
            while (Math.Max(bounds.OutWidth, bounds.OutHeight) / sample > maxDim * 2) sample *= 2;
            var opts = new Android.Graphics.BitmapFactory.Options { InSampleSize = sample };
            Android.Graphics.Bitmap? bmp;
            using (var s2 = context.ContentResolver?.OpenInputStream(uri))
            {
                if (s2 == null) return null;
                bmp = Android.Graphics.BitmapFactory.DecodeStream(s2, null, opts);
            }
            if (bmp == null) return null;
            try
            {
                var maxSide = Math.Max(bmp.Width, bmp.Height);
                if (maxSide > maxDim)
                {
                    var scale = (float)maxDim / maxSide;
                    var w = Math.Max(1, (int)Math.Round(bmp.Width * scale));
                    var h = Math.Max(1, (int)Math.Round(bmp.Height * scale));
                    var scaled = Android.Graphics.Bitmap.CreateScaledBitmap(bmp, w, h, true);
                    if (scaled != null && !ReferenceEquals(scaled, bmp))
                    {
                        bmp.Recycle();
                        bmp.Dispose();
                        bmp = scaled;
                    }
                }
                using var ms = new MemoryStream();
                bmp.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, 85, ms);
                return ms.ToArray();
            }
            finally
            {
                bmp.Recycle();
                bmp.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"snapshot: compress failed ({ex.GetType().Name})");
            return null;
        }
    }

    public static Android.Graphics.Bitmap? DecodeSampledBitmap(string filePath, int maxDim)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
            Android.Graphics.BitmapFactory.DecodeFile(filePath, bounds);
            if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0) return null;
            var sample = 1;
            while (Math.Max(bounds.OutWidth, bounds.OutHeight) / sample > maxDim * 2) sample *= 2;
            return Android.Graphics.BitmapFactory.DecodeFile(filePath, new Android.Graphics.BitmapFactory.Options { InSampleSize = sample });
        }
        catch
        {
            return null;
        }
    }

    /// Enrolls a speaker's voiceprint centroid into the cross-meeting global voice library.
    public bool EnrollVoice(string sessionId, int voice, string name)
    {
        var vec = VoiceVectorOf(sessionId, voice);
        if (vec == null || string.IsNullOrWhiteSpace(name)) return false;
        var ok = Voices.Enroll(name, vec) != null;
        if (ok) Ui(() => StateChanged?.Invoke());
        return ok;
    }

    private float[]? VoiceVectorOf(string sessionId, int voice)
    {
        MeetingController? meeting;
        lock (engineGate) meeting = Meeting;
        if (meeting?.SessionId == sessionId && meeting.VoiceCentroid(voice) is { Length: > 0 } live)
            return live;
        return Store.Snapshot(sessionId)?.VoiceVectors?.GetValueOrDefault(voice.ToString());
    }

    /// Names a voice in a session and merges voices automatically if another already shares that name.
    public void RenameVoice(string sessionId, int voice, string name)
    {
        var twin = Store.Snapshot(sessionId) is { } s ? SpeakerLabels.NamedAlike(s, voice, name) : null;
        Store.SetVoiceName(sessionId, voice, name);
        if (twin is { } into)
        {
            MeetingController? meeting;
            lock (engineGate) meeting = Meeting;
            if (meeting != null) meeting.MergeVoices(sessionId, voice, into);
            else Store.Mutate(sessionId, x => SpeakerLabels.MergeVoice(x, voice, into));
        }
        Ui(() =>
        {
            LineChanged?.Invoke("");
            NotesChanged?.Invoke();
        });
    }

    /// Merges one speaker's transcript lines into another speaker (live or archived).
    public bool MergeVoice(string sessionId, int from, int into, bool live)
    {
        MeetingController? meeting;
        lock (engineGate) meeting = Meeting;
        var merged = live ? meeting?.MergeLiveVoices(sessionId, from, into) == true
            : Store.MergeArchivedVoices(sessionId, from, into);
        if (merged)
        {
            Ui(() =>
            {
                LineChanged?.Invoke("");
                NotesChanged?.Invoke();
            });
        }
        return merged;
    }

    /// Undoes the most recent archived speaker merge in this session when still eligible.
    public bool UndoVoiceMerge(string sessionId)
    {
        if (!Store.UndoVoiceMerge(sessionId)) return false;
        Ui(() =>
        {
            LineChanged?.Invoke("");
            NotesChanged?.Invoke();
        });
        return true;
    }

    /// Reassigns a single transcript line to another speaker ("me", an existing voice, or a new named speaker).
    public bool ReassignLineSpeaker(string sessionId, string lineId, string speaker, int? voice, string? newSpeakerName = null)
    {
        var changed = Store.ReassignLineSpeaker(sessionId, lineId, speaker, voice, newSpeakerName);
        if (changed)
        {
            Ui(() =>
            {
                LineChanged?.Invoke(lineId);
                NotesChanged?.Invoke();
            });
        }
        return changed;
    }

    /// Updates a single transcript line's source text (and optionally translation), notifies UI, and schedules cloud sync.
    public bool UpdateLineText(string sessionId, string lineId, string src, string? dst = null)
    {
        var changed = Store.UpdateLineText(sessionId, lineId, src, dst);
        if (changed)
        {
            Ui(() => LineChanged?.Invoke(lineId));
            Sync.RequestAutoSync(3000);
        }
        return changed;
    }

    /// Deletes a single transcript line, notifies UI, and schedules cloud sync.
    public bool DeleteLine(string sessionId, string lineId)
    {
        var removed = Store.DeleteLine(sessionId, lineId);
        if (removed)
        {
            Ui(() => LineChanged?.Invoke(lineId));
            Sync.RequestAutoSync(3000);
        }
        return removed;
    }

    public bool TrySaveTemplates(IEnumerable<NoteTemplate> next)
    {
        var templates = next.ToList();
        if (!NoteTemplates.TrySaveMine(templates)) return false;
        MyTemplates.Clear();
        MyTemplates.AddRange(templates);
        if (Templates.All(t => t.Id != Settings.DefaultTemplateId))
        {
            Settings.DefaultTemplateId = NoteTemplates.DefaultId;
            Settings.Save();
        }
        Ui(() => StateChanged?.Invoke());
        Sync.RequestAutoSync(5000);
        return true;
    }

    public void SaveTemplates() => TrySaveTemplates(MyTemplates);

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

    /// The AI service picked as the translation source was deleted, so the source fell back to auto:
    /// settings shows a one-line note until the user picks a source again.
    internal bool TranslationSourceWasRemoved { get; set; }

    /// The client for the AI service picked as the translation source (`ai:&lt;id&gt;`). It shares the
    /// default client's request gate, so the two never exceed the platform's rate together.
    private readonly AiClient translationAi;
    private string? translationAiProviderId;

    /// `editedProviderId`: the AI service whose address, model or key was just edited. When it is the
    /// one picked for translation its client starts over, as it does when the pick itself changes.
    public void SaveSettings(string? editedProviderId = null)
    {
        TranslationSourceWasRemoved |= Settings.ResetMissingTranslationService();
        var id = Settings.SelectedTranslationProvider()?.Id;
        if (id != translationAiProviderId || (id != null && editedProviderId == id))
        {
            translationAiProviderId = id;
            translationAi.Refresh();
        }
        Models.PreferChinaMirror = Settings.ChinaMirror;
        Settings.Save();
        Ui(() => StateChanged?.Invoke());
    }

    /// Deletes orphaned temporary recording/import files left by a prior crash when no recording or background task is active.
    public void CleanupOrphanedRecordings()
    {
        if (IsListening || IsBackgroundServiceBusy() || Meeting?.IsRedoing == true) return;
        try
        {
            if (Directory.Exists(Paths.Recordings))
            {
                foreach (var wav in Directory.EnumerateFiles(Paths.Recordings, "*.wav"))
                {
                    try { File.Delete(wav); }
                    catch { }
                }
            }
            var cacheDir = global::Android.App.Application.Context.CacheDir?.AbsolutePath;
            if (!string.IsNullOrEmpty(cacheDir) && Directory.Exists(cacheDir))
            {
                foreach (var wav in Directory.EnumerateFiles(cacheDir, "huiyi-import-*.wav"))
                {
                    try { File.Delete(wav); }
                    catch { }
                }
            }
        }
        catch (Exception e)
        {
            Log.Debug($"app: recordings cleanup failed {e.GetType().Name}");
        }
    }

    /// Disposes cached ONNX engines when completely idle so memory pressure does not keep ~260 MB resident.
    public void ReleaseIdleModels()
    {
        if (IsListening || IsBackgroundServiceBusy() || Notes.IsBusy) return;

        ISpeechRecognizer? rec;
        Voiceprints? prints;
        ListenEngine? listen;
        lock (engineGate)
        {
            if (IsListening || IsBackgroundServiceBusy() || Meeting?.IsStopping == true || Meeting?.IsRedoing == true
                || Notes.IsBusy || isLoading || startingCount > 0
                || Speak is { Status: not SpeakEngine.State.Idle })
                return;
            if (Recognizer == null && sonioxRecognizer == null && voiceprints == null && listenEngine == null && Meeting == null && loading == null)
                return;

            rec = sonioxRecognizer ?? Recognizer;
            prints = voiceprints;
            listen = listenEngine;

            Recognizer = null;
            sonioxRecognizer = null;
            voiceprints = null;
            printsFailed = false;
            listenEngine = null;
            Meeting = null;
            Speak = null;
            loading = null;
        }

        try { listen?.Dispose(); } catch { }
        try { prints?.Dispose(); } catch { }
        try { rec?.Dispose(); } catch { }
        Log.Debug("app: released idle models");
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref shutDown, 1) != 0) return;
        Sync.Dispose();
        lock (captureStartGate) StopListeningInternal();
        Store.WaitRecordingSavesAsync().GetAwaiter().GetResult();
        Store.DiscardRedoTracks();
        Store.Flush();
        ReleaseIdleModels();
    }
}
