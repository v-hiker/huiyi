using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi;

/// Wires one meeting together: listening → lines in the record → translation → notes, and the live
/// subtitle (last line + the line being said). UI-free: events fire on worker threads.
public sealed class MeetingController
{
    /// `LineId`: the finished line shown (for whose voice it is), nil while nothing is.
    /// Source and Translation are the running streams (recent lines and the one being said);
    /// Partial and PartialTranslation are only the line being said.
    public sealed record Subtitle(string Source, string Translation, bool Live, string? LineId = null,
        string Partial = "", string PartialTranslation = "")
    {
        internal object? Run { get; init; }
        internal bool Ended { get; init; }
    }

    private object? lastStartedRun;

    // A subtitle queued by a worker may reach the UI after the meeting has stopped or resumed.
    public bool AcceptsSubtitle(Subtitle frame)
    {
        lock (gate)
            return frame.Run != null && ReferenceEquals(frame.Run, frame.Ended ? lastStartedRun : ListeningRun)
                && (!frame.Ended || ListeningRun == null);
    }

    public event Action<string>? LineChanged;      // line id (added or updated)
    public event Action<Subtitle>? SubtitleChanged;
    public event Action? StateChanged;
    /// A non-empty meeting just ended and was saved to the store: passes its session id.
    public event Action<string>? MeetingEnded;
    public event Action<string>? Error;
    public event Action<MeetingEndWatch.Pending?>? EndPending;
    /// The after-meeting check changed the record: session id, lines relabelled, lines split.
    public event Action<string, int, int>? Redone;

    /// Runs the after-meeting check (MeetingRedo with the app's models); null leaves records as heard.
    /// Its arguments: the recording read a stretch at a time, the lines, and a step callback.
    public Func<Func<double, double, float[]>, IReadOnlyList<TranscriptLine>, Action<int, int>, MeetingRedo.Plan?>? Redo { get; set; }
    /// Optional platform audio archiver invoked when `settings.KeepAudio` is enabled: receives (sessionId, channelWavPaths),
    /// writes a compressed local audio file inside the session folder, and returns its path (or null). Never synced.
    public Func<string, string?[], string?>? ArchiveAudio { get; set; }
    /// One after-meeting check at a time: two meetings ending close together queue up.
    private static readonly SemaphoreSlim RedoGate = new(1, 1);
    /// The glossary's AI check (off unless the user turns it on): corrections for a line just heard,
    /// or null. Runs in the background; the line is updated when it answers.
    public Func<string, GlossaryContext>? VocabularyContext { get; set; }
    public Func<string, string, Task<List<LineFix>?>>? CheckLine { get; set; }
    /// Optional background remote ASR refinement for finished local-ASR segments (off unless enabled in settings).
    /// Runs asynchronously without blocking local subtitles; when text improves, updates transcript, translation and notes.
    public Func<string, float[], CancellationToken, Task<Recognized?>>? RefineLine { get; set; }
    private readonly SemaphoreSlim refineSlots = new(2, 2);
    private int refinePending;
    private const int MaxRefinePending = 12;
    /// Meeting apps currently using a microphone (id → display name); overridden per platform.
    public static Func<Dictionary<string, string>> DefaultMeetingApps { get; set; } = () => new();
    /// Per-instance override for active meeting app detection; falls back to DefaultMeetingApps.
    public Func<Dictionary<string, string>>? ActiveMeetingApps { get; set; }
    /// One recording per channel (the PC, the microphone), checked separately after the meeting.
    private (LiveRecordingQueue Queue, IRecordingSink Sink)? recording;
    internal Func<string, IRecordingSink>? RecordingSinkFactory { get; init; }

    internal interface IRecordingSink : LiveRecordingQueue.ISink
    {
        string?[] Paths { get; }
    }
    /// Lines heard on the microphone in this meeting (by id): the after-meeting check runs them
    /// against the microphone's recording, the rest against the PC's.
    private readonly HashSet<string> micLines = [];
    /// Lines arrive from two channels' threads: one at a time.
    private readonly object finalGate = new();

    public string? SessionId { get; private set; }
    /// A resumed meeting keeps its stored ID but gets a new listening run.
    public object? ListeningRun { get; private set; }
    public bool IsListening => SessionId != null;
    public bool IsStopping => listen.IsStopping;
    public bool IsPaused { get; private set; }
    /// Active meeting duration in seconds, excluding any paused intervals.
    public double ElapsedSeconds
    {
        get
        {
            lock (gate)
            {
                if (SessionId == null) return 0;
                var now = IsPaused && pausedSinceUtc.HasValue ? pausedSinceUtc.Value : DateTime.UtcNow;
                return Math.Max(0, priorDurationSeconds + (now - startedAt - totalPausedDuration).TotalSeconds);
            }
        }
    }
    /// The language the other side spoke last (for speak-back's "auto" target).
    public string? TheirLanguage { get; private set; }

    private readonly AppSettings settings;
    private readonly SessionStore store;
    private readonly TranslationService translator;
    private readonly NotesEngine notes;
    private readonly ListenEngine listen;
    private readonly Func<IReadOnlyList<string>> systemLanguages;
    private readonly SpeakerTagger? speakers;
    private readonly SpeakerNamer? namer;
    private readonly VoiceLibrary? voiceLibrary;
    private readonly Dictionary<int, int> voiceSampleCounts = [];
    private readonly object gate = new();
    private readonly object lifecycleGate = new();
    private readonly object postProcessGate = new();
    private bool stopping;
    private readonly List<Task> postProcessTasks = [];

    public bool IsRedoing
    {
        get { lock (postProcessGate) return postProcessTasks.Count > 0; }
    }

    /// Waits until any active or queued after-meeting speaker check completes.
    public async Task WaitPostProcessAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            Task[] snapshot;
            lock (postProcessGate)
            {
                if (postProcessTasks.Count == 0) return;
                snapshot = [.. postProcessTasks];
            }
            await Task.WhenAll(snapshot).WaitAsync(ct);
        }
    }

    private DateTime startedAt;
    private DateTime? pausedSinceUtc;
    private TimeSpan totalPausedDuration;
    private double timeOffsetSeconds;
    private double priorDurationSeconds;
    private bool isResumedSession;
    /// Per channel: the line a following piece may join, how it ended.
    private readonly string?[] lastThemId = new string?[2];
    private readonly bool[] lastCut = new bool[2];
    private readonly double[] lastEnd = new double[2];
    /// The line heard last on either channel: the subtitle shows it.
    private string? lastShownId;
    private string partial = "";
    private string partialLang = "";
    private string partialTranslation = "";
    /// The text partialTranslation was made from (the line goes on while it is out).
    private string partialTranslatedFrom = "";
    /// The ended sentences of the line being said, translated once and kept: the next drafts translate
    /// only what follows, so a sentence already read isn't reworded every second.
    private string frozenSrc = "", frozenDst = "";
    /// A line just finished whose own translation hasn't come yet: the subtitle keeps showing the
    /// draft of it meanwhile, instead of dropping it for a second.
    private readonly Dictionary<string, string> standIns = [];
    /// Lines whose translation on screen stays (the draft, with any words it lacked translated and
    /// added on). Their own translation, a second later, goes into the record but not on screen:
    /// swapped in, the sentence just read turned into other words saying the same thing.
    private readonly HashSet<string> settled = [];
    private int partialEpoch;
    private int? streamDraftChannel;
    private string streamDraftSource = "";
    private bool draftInFlight;
    private string lastDraftSent = "";
    private DateTime lastDraftAt = DateTime.MinValue;
    private MeetingEndWatch? endWatch;
    private Timer? endTimer;

    public MeetingController(AppSettings settings, SessionStore store, TranslationService translator, NotesEngine notes,
        ListenEngine listen, Func<IReadOnlyList<string>> systemLanguages, SpeakerTagger? speakers = null, SpeakerNamer? namer = null,
        VoiceLibrary? voiceLibrary = null)
    {
        this.speakers = speakers;
        this.namer = namer;
        this.voiceLibrary = voiceLibrary;
        if (namer != null)
        {
            namer.Keywords = () => settings.SpeakerNameKeywords;
            namer.Guessed += id =>
            {
                if (id == SessionId) LineChanged?.Invoke("");
            };
        }
        this.settings = settings;
        this.store = store;
        this.translator = translator;
        this.notes = notes;
        this.listen = listen;
        this.systemLanguages = systemLanguages;
        listen.PartialWithEpoch += OnPartial;
        listen.Final += OnFinal;
        listen.Failed += m => Error?.Invoke(m);
        translator.Glossary = () => notes.Glossary;
    }

    /// The language subtitles go into for speech in `source`.
    public string TargetFor(string? source) =>
        settings.Target == "auto" ? Languages.FollowSystemTarget(source, systemLanguages()) : settings.Target;

    /// The language the notes are written in.
    public string NotesLanguage() =>
        Languages.EnglishName(settings.NotesLanguage != "auto" ? settings.NotesLanguage
            : settings.Target != "auto" ? settings.Target : Languages.MyLanguage(systemLanguages()));

    /// Returns the live normalized voiceprint centroid for `voice` in the current meeting, if available.
    public float[]? VoiceCentroid(int voice) => speakers?.CentroidOf(voice);

    public void Start(IAudioSource source, string? resumeSessionId = null, string? project = null) =>
        TryStart(source, resumeSessionId, project);

    /// Takes ownership of the capture source, including when the meeting cannot start.
    public bool TryStart(IAudioSource source, string? resumeSessionId = null, string? project = null)
    {
        lock (lifecycleGate)
        {
            if (IsListening || stopping || IsStopping)
            {
                DisposeSource(source);
                return false;
            }
            var resuming = !string.IsNullOrWhiteSpace(resumeSessionId);
            Session? s = null;
            Session? before = null;
            var handedToListen = false;
            try
            {
                double offsetSec = 0, priorSec = 0;
                if (resuming)
                {
                    before = store.Snapshot(resumeSessionId!)
                        ?? throw new ArgumentException("Unknown meeting.", nameof(resumeSessionId));
                    var lastLineEnd = before.Lines.Count > 0
                        ? Math.Max(0, before.Lines[^1].End ?? before.Lines[^1].T)
                        : 0;
                    var wallOffset = Math.Max(0, (DateTime.UtcNow - before.StartedAt.ToUniversalTime()).TotalSeconds);
                    offsetSec = Math.Round(Math.Max(wallOffset, lastLineEnd + 1.0), 2);
                    priorSec = Math.Max(0, ((before.EndedAt ?? DateTime.UtcNow).ToUniversalTime() - before.StartedAt.ToUniversalTime()).TotalSeconds);
                    s = store.Resume(resumeSessionId!, bound => s = bound);
                }
                else s = store.Begin(project, bound => s = bound);

                var run = new object();
                lock (gate)
                {
                    SessionId = s.Id;
                    ListeningRun = lastStartedRun = run;
                    startedAt = resuming ? DateTime.UtcNow : s.StartedAt;
                    timeOffsetSeconds = offsetSec;
                    priorDurationSeconds = priorSec;
                    isResumedSession = resuming;
                    TheirLanguage = null;
                    Array.Clear(lastThemId);
                    lastShownId = null;
                    micLines.Clear();
                    standIns.Clear();
                    settled.Clear();
                    voiceSampleCounts.Clear();
                    partialEpoch++;
                    draftInFlight = false;
                    lastDraftSent = "";
                    partial = partialTranslation = partialTranslatedFrom = frozenSrc = frozenDst = "";
                    streamDraftChannel = null;
                    streamDraftSource = "";
                }
                if (resuming) speakers?.Seed(s);
                else speakers?.Reset();
                if (!resuming) recording = StartRecording(s.Id);
                notes.Language = NotesLanguage;
                notes.Begin(s.Id);
                handedToListen = true;
                if (listen.UsesSoniox)
                    listen.Start(source, recording?.Queue, run, () => SonioxVocabulary(s.Id), settings.SonioxContinuousStream,
                        () => store.LinesOf(s.Id).TakeLast(SonioxContext.RecentLineCount).Select(line => line.Src).ToArray());
                else listen.Start(source, recording?.Queue, run);
                var watch = endWatch = new MeetingEndWatch(EndConfig(), DateTime.Now);
                endTimer = new Timer(_ => TickEnd(watch, s.Id, run), null, 5000, 5000);
                Log.Debug(resuming ? $"meeting: resumed {s.Id} (+{offsetSec:0.0}s)" : $"meeting: started {s.Id}");
            }
            catch
            {
                lock (gate)
                {
                    ClearListeningRun();
                    lastStartedRun = null;
                }
                endTimer?.Dispose();
                endTimer = null;
                endWatch = null;
                if (handedToListen)
                {
                    listen.CancelInput();
                    listen.Stop();
                }
                else DisposeSource(source);
                if (recording is { } failed)
                {
                    recording = null;
                    failed.Queue.CompleteInput();
                    _ = store.TrackRecordingSave(async () =>
                    {
                        await failed.Queue.Completion.ConfigureAwait(false);
                        store.DeleteRecordingTracks(failed.Sink.Paths);
                    });
                }
                if (s != null)
                {
                    notes.Abort(s.Id);
                    try { store.RollbackStart(s.Id, before); }
                    catch (Exception e) { Log.Debug($"meeting: startup rollback notification failed ({e.GetType().Name})"); }
                }
                throw;
            }
        }
        StateChanged?.Invoke();
        return true;
    }

    private static void DisposeSource(IAudioSource source)
    {
        try { source.Dispose(); }
        catch (Exception e) { Log.Debug($"meeting: source cleanup failed ({e.GetType().Name})"); }
    }

    public void Stop(DateTime? at = null) => StopCore(at, expectedRun: null);

    /// A delayed confirmation can only stop the run for which it was opened.
    public bool TryStop(object expectedRun) => StopCore(at: null, expectedRun);

    private bool StopCore(DateTime? at, object? expectedRun)
    {
        string? savedSessionId = null;
        object stoppedRun;
        lock (lifecycleGate)
        {
            if (stopping || SessionId is not { } id || (expectedRun != null && !ReferenceEquals(ListeningRun, expectedRun))) return false;
            stopping = true;
            stoppedRun = ListeningRun!;
            var stopSentinel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var sentinelTask = stopSentinel.Task;
            lock (postProcessGate) postProcessTasks.Add(sentinelTask);
            if (recording != null) store.TrackRecordingSave(sentinelTask);
            try
            {
                endTimer?.Dispose();
                endTimer = null;
                endWatch = null;
                listen.Stop();
                listen.DrainTailBriefly();
                HashSet<string> mic;
                int[] voices;
                lock (gate)
                {
                    mic = [.. micLines];
                    voices = [.. voiceSampleCounts.Keys];
                    ClearListeningRun();
                }
                if (speakers != null)
                    foreach (var voice in voices)
                        if (speakers.CentroidOf(voice) is { } vector) store.SetVoiceVector(id, voice, vector);

                store.End(at);
                var capture = recording;
                recording = null;
                var saved = store.Get(id) != null;
                if (capture is { } tracks) QueueRecordingSave(id, tracks, mic, listen.Completion, saved);
                if (saved)
                {
                    savedSessionId = id;
                    notes.Finish();
                    namer?.Guess(id, force: true);
                }
                else notes.Abort(id);
                Log.Debug($"meeting: ended {id}");
            }
            finally
            {
                if (recording is { } interrupted)
                {
                    recording = null;
                    QueueRecordingSave(id, interrupted, [], listen.Completion, saved: false);
                }
                lock (postProcessGate) postProcessTasks.Remove(sentinelTask);
                stopping = false;
                stopSentinel.TrySetResult();
            }
        }
        SubtitleChanged?.Invoke(new Subtitle("", "", false) { Run = stoppedRun, Ended = true });
        StateChanged?.Invoke();
        EndPending?.Invoke(null);
        if (savedSessionId != null) MeetingEnded?.Invoke(savedSessionId);
        return true;
    }

    // Invalidate the run under gate before another can reuse the session ID.
    private void ClearListeningRun()
    {
        SessionId = null;
        ListeningRun = null;
        IsPaused = false;
        pausedSinceUtc = null;
        totalPausedDuration = TimeSpan.Zero;
        micLines.Clear();
    }

    private void QueueRecordingSave(string id, (LiveRecordingQueue Queue, IRecordingSink Sink) capture,
        HashSet<string> mic, Task recognition, bool saved)
    {
        var archive = saved && settings.KeepAudio ? ArchiveAudio : null;
        var wantRedo = saved && Redo != null && settings.RedoSpeakers && settings.SpeakerVoices;
        var retained = false;
        var save = store.TrackRecordingSave(async () =>
        {
            try
            {
                if (await capture.Queue.Completion.ConfigureAwait(false) != null)
                {
                    Error?.Invoke(HuiYi.Localization.L.T("录音保存失败"));
                    return;
                }
                var audio = capture.Sink.Paths;
                if (audio.All(path => path == null)) return;
                if (archive != null) SaveRecordingArchive(id, archive, audio);
                if (wantRedo)
                {
                    // Redo may use the same recognizer. Don't queue work behind a stalled decoder.
                    if (recognition.IsCompletedSuccessfully) retained = store.RetainRedoTracks(audio);
                    else Log.Debug("redo: skipped because the previous recognition worker has not returned");
                }
            }
            finally
            {
                if (!retained) store.DeleteRecordingTracks(capture.Sink.Paths);
            }
        });
        lock (postProcessGate)
        {
            Task? postProcess = null;
            postProcess = Task.Run(async () =>
            {
                try
                {
                    await save.ConfigureAwait(false);
                    if (retained) RedoSpeakers(id, capture.Sink.Paths, mic);
                }
                finally
                {
                    if (retained) store.DeleteRecordingTracks(capture.Sink.Paths);
                    bool idle;
                    lock (postProcessGate)
                    {
                        postProcessTasks.Remove(postProcess!);
                        idle = postProcessTasks.Count == 0;
                    }
                    if (idle) StateChanged?.Invoke();
                }
            });
            postProcessTasks.Add(postProcess);
        }
    }

    // MARK: The recording for the after-meeting check

    private void SaveRecordingArchive(string id, Func<string, string?[], string?> archive, string?[] audio)
    {
        if (store.Get(id) == null) return;
        string? saved = null;
        try { saved = archive(id, audio); }
        catch (Exception e) { Log.Debug($"audio: archive failed ({e.GetType().Name})"); }
        if (string.IsNullOrEmpty(saved))
        {
            Log.Debug("audio: normal archive unavailable; trying the playback WAV");
            try { saved = store.KeepFallbackRecording(id, audio); }
            catch (Exception e) { Log.Debug($"audio: archive WAV fallback failed ({e.GetType().Name})"); }
            if (store.Get(id) != null)
                Error?.Invoke(HuiYi.Localization.L.T(saved != null ? "录音归档失败，已保留 WAV 回放" : "录音归档失败，未能保存回放"));
        }
        if (!string.IsNullOrEmpty(saved))
        {
            store.SetHasAudio(id, true);
            Log.Debug($"audio: archived local recording for {id}");
        }
    }

    private (LiveRecordingQueue Queue, IRecordingSink Sink)? StartRecording(string id)
    {
        var wantRedo = Redo != null && settings.RedoSpeakers && settings.SpeakerVoices;
        var wantKeep = settings.KeepAudio && ArchiveAudio != null;
        if (!wantRedo && !wantKeep) return null;
        var sink = RecordingSinkFactory?.Invoke(id) ?? new RecordingSink(Paths.Recordings, id);
        return (new LiveRecordingQueue(sink), sink);
    }

    /// Only the recording worker opens, writes and closes these files. Never create empty tracks.
    private sealed class RecordingSink(string directory, string id) : IRecordingSink
    {
        private readonly Pcm16WavWriter?[] writers = new Pcm16WavWriter?[2];
        public string?[] Paths { get; } = new string?[2];

        public void Write(int channel, float[] samples)
        {
            if (writers[channel] is not { } writer)
            {
                Directory.CreateDirectory(directory);
                var path = Paths[channel] = Path.Combine(directory, id + (channel == 0 ? ".wav" : "-mic.wav"));
                writers[channel] = writer = new Pcm16WavWriter(path, Recognizer.SampleRate);
            }
            writer.Write(samples);
        }

        public void Dispose()
        {
            try { writers[0]?.Dispose(); }
            finally { writers[1]?.Dispose(); }
        }
    }

    /// Who said what, checked again over the whole meeting, each channel against its own
    /// recording (so my words are never re-heard as the video's).
    private void RedoSpeakers(string id, string?[] paths, HashSet<string> mic)
    {
        RedoGate.Wait();
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        try
        {
            thread.Priority = ThreadPriority.BelowNormal;
            for (var ch = 0; ch < paths.Length; ch++)
                if (paths[ch] is { } path) RedoSpeakers(id, path, ch == 1 ? mic.Contains : l => !mic.Contains(l));
        }
        finally
        {
            thread.Priority = priority;
            RedoGate.Release();
        }
    }

    private void RedoSpeakers(string id, string path, Func<string, bool> ofChannel)
    {
        try
        {
            if (store.Get(id)?.HasExplicitVoiceMerge == true) return;
            var snap = store.Snapshot(id);
            var lines = snap?.Lines.Where(l => ofChannel(l.Id)).ToList();
            if (lines == null || Redo == null || lines.Count(l => l.Speaker == "them") < 4) return;
            using var recording = new RecordingReader(path);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var said = watch.Elapsed;
            var paused = TimeSpan.Zero;
            void Step(int done, int total)
            {
                // A new meeting is being heard: it needs the recognizer; carry on once it ends.
                if (IsListening)
                {
                    var at = watch.Elapsed;
                    Log.Debug($"redo: paused at {done}/{total} while a meeting is heard");
                    while (IsListening) Thread.Sleep(1000);
                    paused += watch.Elapsed - at;
                }
                if (watch.Elapsed - said < TimeSpan.FromSeconds(60)) return;
                said = watch.Elapsed;
                Log.Debug($"redo: {done}/{total} steps, {watch.Elapsed.TotalSeconds:F0} s");
            }
            var plan = Redo(recording.Slice, lines, Step);
            Log.Debug($"redo: {recording.Seconds:F0} s checked in {watch.ElapsedMilliseconds} ms" +
                      (paused > TimeSpan.Zero ? $" ({paused.TotalSeconds:F0} s of it paused)" : "") +
                      $", {plan?.Relabelled ?? 0} relabelled, {plan?.Split ?? 0} split");
            if (plan == null || plan.Lines.Count == 0) return;
            var added = new List<string>();
            var applied = store.MutateIfChanged(id, s =>
            {
                // A manual merge may have been made while the whole-recording check was running.
                if (s.HasExplicitVoiceMerge) return false;
                var rebuilt = new List<TranscriptLine>();
                foreach (var l in s.Lines)
                {
                    if (!plan.Lines.TryGetValue(l.Id, out var pieces) || pieces.Count == 0)
                    {
                        rebuilt.Add(l);
                        continue;
                    }
                    if (pieces.Count == 1)
                    {
                        l.Voice = pieces[0].Voice;
                        rebuilt.Add(l);
                        continue;
                    }
                    // The line held two people: one line each, translated again.
                    for (var k = 0; k < pieces.Count; k++)
                    {
                        var p = pieces[k];
                        var line = k == 0 ? l : new TranscriptLine { Id = Guid.NewGuid().ToString("N")[..12], Speaker = "them" };
                        line.T = p.Start;
                        line.End = p.End;
                        line.Src = p.Text;
                        line.SrcLang = p.Lang;
                        line.DstLang = TargetFor(p.Lang);
                        line.Dst = null;
                        line.Voice = p.Voice;
                        rebuilt.Add(line);
                        added.Add(line.Id);
                    }
                }
                s.Lines = rebuilt;
                return true;
            });
            if (!applied) return;
            if (settings.TranslationOn) foreach (var lineId in added) TranslateLine(id, lineId);
            namer?.Guess(id, force: true);
            notes.Generate(id);
            Redone?.Invoke(id, plan.Relabelled, plan.Split);
        }
        catch (Exception e)
        {
            Log.Debug($"redo: failed {e.Message}");
        }
    }

    private MeetingEndWatch.Config EndConfig() => new()
    {
        FollowApps = settings.FollowMeetingApps,
        Silence = settings.SilenceEnd,
        SilenceAfter = TimeSpan.FromMinutes(Math.Max(1, settings.SilenceMinutes)),
    };

    /// Translation was switched on mid-meeting: translate the last few lines of the other side, so
    /// what is on screen reads in both languages at once.
    public void TranslationResumed()
    {
        if (SessionId is not { } id) return;
        foreach (var l in store.LinesOf(id).Where(l => l.Speaker == "them" && l.Dst == null).TakeLast(6))
        {
            // The target may have changed since the line was heard.
            store.Mutate(id, _ => l.DstLang = TargetFor(l.SrcLang));
            TranslateLine(id, l.Id);
        }
    }

    /// Pauses or resumes the active meeting without ending the session.
    public void SetPaused(bool paused)
    {
        string? id;
        lock (lifecycleGate)
        {
            if (!IsListening || stopping || IsPaused == paused) return;
            id = SessionId;
            if (paused)
            {
                lock (gate)
                {
                    IsPaused = true;
                    pausedSinceUtc = DateTime.UtcNow;
                    Array.Clear(lastThemId);
                    partial = partialTranslation = partialTranslatedFrom = frozenSrc = frozenDst = "";
                    lastDraftSent = "";
                    partialEpoch++;
                }
                listen.SetPaused(true);
                EndPending?.Invoke(null);
                Log.Debug($"meeting: paused {id}");
            }
            else
            {
                lock (gate)
                {
                    if (pausedSinceUtc.HasValue)
                    {
                        var delta = DateTime.UtcNow - pausedSinceUtc.Value;
                        if (delta > TimeSpan.Zero) totalPausedDuration += delta;
                    }
                    pausedSinceUtc = null;
                    IsPaused = false;
                }
                endWatch?.Heard(DateTime.Now);
                listen.SetPaused(false);
                Log.Debug($"meeting: resumed {id}");
            }
        }
        Render();
        StateChanged?.Invoke();
    }

    public void TogglePaused() => SetPaused(!IsPaused);

    /// "继续记录": the end prompt was dismissed.
    public void KeepGoing()
    {
        endWatch?.KeepGoing(DateTime.Now);
        EndPending?.Invoke(null);
    }

    private void TickEnd(MeetingEndWatch w, string id, object run)
    {
        if (!IsCurrentRun(run) || IsPaused) return;
        w.Settings = EndConfig();
        var said = store.Get(id)?.Lines.Count > 0;
        var before = w.Waiting;
        var reason = w.Tick(DateTime.Now, (ActiveMeetingApps ?? DefaultMeetingApps)(), said);
        if (reason != null)
        {
            Log.Debug($"meeting: ended by itself ({reason.GetType().Name})");
            StopCore(reason is MeetingEndWatch.Reason.AppLeft ? DateTime.Now.AddSeconds(-30) : null, run);
            return;
        }
        if (!Equals(before, w.Waiting) && IsCurrentRun(run)) EndPending?.Invoke(w.Waiting);
    }

    // MARK: Listening

    private SpeechVocabulary SonioxVocabulary(string id)
    {
        if (!settings.GlossaryOn || notes.Terms is not { } glossary) return new([], text => (text, []));
        var context = VocabularyContext?.Invoke(id);
        return new(glossary.ActiveTerms(context?.Template, context?.Project),
            text => glossary.FixWithDetails(text, context?.Template, context?.Project));
    }

    private void OnPartial(string text, string lang, int inputEpoch, int? channel, string? translationSource)
    {
        int epoch;
        string source;
        object run;
        lock (gate)
        {
            if (ListeningRun is not { } active || IsPaused || inputEpoch != listen.InputEpoch) return;
            if (streamDraftChannel != channel)
            {
                streamDraftChannel = channel;
                partialTranslation = partialTranslatedFrom = frozenSrc = frozenDst = lastDraftSent = "";
                partialEpoch++;
            }
            if (channel != null)
            {
                // A revised Soniox draft replaces the snapshot, including text already translated.
                streamDraftSource = translationSource ?? text;
                if (lang != partialLang || !streamDraftSource.StartsWith(frozenSrc, StringComparison.Ordinal))
                    frozenSrc = frozenDst = "";
                if (lang != partialLang || !streamDraftSource.StartsWith(partialTranslatedFrom, StringComparison.Ordinal))
                {
                    partialTranslation = frozenDst;
                    partialTranslatedFrom = frozenSrc;
                    lastDraftSent = "";
                }
            }
            else streamDraftSource = "";
            partial = channel == null ? HeardText.Stitch(partial, text) : text;
            source = channel == null ? partial : streamDraftSource;
            partialLang = lang;
            if (text.Length == 0) partialTranslation = partialTranslatedFrom = frozenSrc = frozenDst = lastDraftSent = "";
            epoch = partialEpoch;
            run = active;
            if (text.Length > 0) endWatch?.Heard(DateTime.Now);
        }
        Render(run);
        TranslateDraft(source, lang, epoch, run);
    }

    private void TranslateDraft(string text, string lang, int epoch, object run)
    {
        if (!settings.TranslationOn || text.Length < 2 || translator.MachineResting) return;
        var target = TargetFor(lang);
        if (Languages.SameLanguage(lang, target)) return;
        string keptSrc, keptDst, ended, going, nextSrc, id;
        lock (gate)
        {
            // One draft at a time, at most one a second: the free endpoint blocks eager clients.
            if (!ReferenceEquals(ListeningRun, run) || IsPaused || epoch != partialEpoch || SessionId is not { } sessionId
                || draftInFlight || text == lastDraftSent
                || DateTime.Now - lastDraftAt < TimeSpan.FromSeconds(1)) return;
            // Where the kept pieces end in the text now (its punctuation, a word or two, may have been
            // redone). Lost: what is on screen stays, and the line's end fills in the rest.
            var at = frozenSrc.Length == 0 ? 0 : StableDraft.After(frozenSrc, text);
            if (at < 0) return;
            id = sessionId;
            keptSrc = frozenSrc;
            keptDst = frozenDst;
            var rest = text[at..];
            var cut = StableDraft.EndedUpTo(rest);
            ended = rest[..cut];
            going = rest[cut..];
            nextSrc = text[..(at + cut)];
            // Pieces that ended are translated once and kept; the piece being said is translated as it
            // goes, so the translation keeps up with the speaker (only its own words may still change).
            if (!rest.Any(char.IsLetterOrDigit)) return;
            draftInFlight = true;
            lastDraftSent = text;
            lastDraftAt = DateTime.Now;
        }
        var context = VocabularyContext?.Invoke(id);
        var names = NamesFor(id);
        _ = Task.Run(async () =>
        {
            // Pieces that just ended, then the one being said: shown together, in one change.
            string? endedOut = ended.Any(char.IsLetterOrDigit) ? await translator.Translate(ended, lang, target, TranslationService.Kind.Draft, context: context, names: names) : "";
            string? goingOut = endedOut != null && going.Any(char.IsLetterOrDigit)
                ? await translator.Translate(going, lang, target, TranslationService.Kind.Draft, context: context, names: names) : "";
            string next;
            string nextLang;
            lock (gate)
            {
                if (!ReferenceEquals(ListeningRun, run)) return;
                draftInFlight = false;
                if (endedOut != null && epoch == partialEpoch && partial.Length > 0 && frozenSrc == keptSrc
                    && (streamDraftChannel == null || (partialLang == lang && streamDraftSource.StartsWith(text, StringComparison.Ordinal))))
                {
                    frozenSrc = nextSrc;
                    frozenDst = StableDraft.Join(keptDst, endedOut, target);
                    partialTranslation = StableDraft.Join(frozenDst, goingOut ?? "", target);
                    partialTranslatedFrom = goingOut != null ? text : frozenSrc;
                }
                // The line grew while this one was out: translate what is there now.
                var newest = streamDraftChannel == null ? partial : streamDraftSource;
                next = newest != lastDraftSent && epoch == partialEpoch ? newest : "";
                nextLang = partialLang;
            }
            Render(run);
            if (next.Length > 0) TranslateDraft(next, nextLang, epoch, run);
        });
    }

    private bool IsCurrentRun(object run)
    {
        lock (gate) return ReferenceEquals(ListeningRun, run);
    }

    private void OnFinal(HeardSegment seg)
    {
        if (seg.ListeningRun is not { } run || !IsCurrentRun(run)) return;
        lock (finalGate) OnFinalOne(seg, run);
    }

    private void OnFinalOne(HeardSegment seg, object run)
    {
        string id;
        double offset;
        lock (gate)
        {
            if (!ReferenceEquals(ListeningRun, run) || SessionId is not { } active) return;
            id = active;
            offset = timeOffsetSeconds;
        }
        var target = TargetFor(seg.Lang);
        // Two voices never share a line: hear whose this is first (tens of milliseconds). A line with
        // hardly a letter (a breath, a click) gets no voiceprint.
        int? voice = settings.SpeakerVoices && speakers != null && seg.Samples != null && seg.Text.Count(char.IsLetter) >= 2
            ? speakers.Voice(seg.Samples, () => IsCurrentRun(run), (from, into) => Relabel(from, into, run)) : null;
        // Seconds since the meeting started, from the audio clock (plus resume offset when continuing an ended meeting).
        var t = offset + seg.Start;
        var segEnd = offset + seg.End;
        string lineId;
        bool joined;
        string draft, draftFrom, endedSrc, endedDst;
        Action? notifyStore;
        bool fromSnapshot = false;
        lock (gate)
        {
            if (!ReferenceEquals(ListeningRun, run)) return;
            endWatch?.Heard(DateTime.Now);
            // Whisper can return "auto"; it is not a language for speak-back.
            if (!string.IsNullOrWhiteSpace(seg.Lang) && !seg.Lang.Equals("auto", StringComparison.OrdinalIgnoreCase))
                TheirLanguage = seg.Lang;
            draft = draftFrom = endedSrc = endedDst = "";
            // A delayed final is still valid for the transcript, but cannot consume the live draft
            // from a newer interval (the other audio channel may already have resumed).
            if (!IsPaused && (seg.InputEpoch == null || seg.InputEpoch == listen.InputEpoch)
                && (streamDraftChannel == null || streamDraftChannel == seg.Channel))
            {
                fromSnapshot = streamDraftChannel != null;
                draft = partialTranslation;
                draftFrom = partialTranslatedFrom;
                endedSrc = frozenSrc;
                endedDst = frozenDst;
                partial = streamDraftSource = "";
                partialTranslation = partialTranslatedFrom = frozenSrc = frozenDst = "";
                lastDraftSent = "";
                partialEpoch++;
            }
            // A piece joins only the line before it on its own channel: the PC and the microphone
            // are two people, never one line.
            var ch = Math.Clamp(seg.Channel, 0, 1);
            var prev = lastThemId[ch] == null ? null : store.Get(id)?.Lines.FirstOrDefault(l => l.Id == lastThemId[ch]);
            var prevCut = lastCut[ch];
            joined = prev != null && !seg.NewSpeaker && !seg.StartsAfterPause && !seg.StartsAfterGap && prev.SrcLang == seg.Lang
                     && (voice == null || prev.Voice == null || voice == prev.Voice)
                     && HeardText.Continues(prev.Src, seg.Text, t - lastEnd[ch], prevCut);
            lastCut[ch] = seg.Cut;
            lastEnd[ch] = segEnd;
            if (joined)
            {
                lineId = prev!.Id;
                var text = HeardText.Join(prev.Src, seg.Text, stripEllipsis: prevCut);
                notifyStore = store.MutateDeferred(id, _ =>
                {
                    prev.Src = text;
                    prev.End = Math.Round(segEnd, 2);
                    prev.Fixes = LineFix.Merge(prev.Fixes, seg.Fixes);
                });
            }
            else
            {
                lineId = Guid.NewGuid().ToString("N")[..12];
                var line = new TranscriptLine
                {
                    Id = lineId, T = Math.Round(t, 2), End = Math.Round(segEnd, 2), Speaker = "them",
                    Src = seg.Text, SrcLang = seg.Lang, DstLang = target, Voice = voice, Fixes = seg.Fixes?.ToList(),
                };
                // Two channels hand lines over out of order: keep the transcript in time order.
                notifyStore = store.MutateDeferred(id, s =>
                {
                    var at = s.Lines.Count;
                    while (at > 0 && s.Lines[at - 1].T > line.T) at--;
                    s.Lines.Insert(at, line);
                });
                lastThemId[ch] = lineId;
                if (ch == 1) micLines.Add(lineId);
            }
        }
        notifyStore?.Invoke();
        string? missing = null;
        string? expect = null;
        var needsTranslation = settings.TranslationOn && !Languages.SameLanguage(seg.Lang, target);
        lock (gate)
        {
            if (!ReferenceEquals(ListeningRun, run)) return;
            lastShownId = lineId;
            if (!needsTranslation)
            {
                // Finalized line needs no translation (same language as target): never keep a stale
                // draft translation from a misdetected partial (e.g. "hat" -> "帽子" over a Chinese line).
                standIns.Remove(lineId);
                settled.Remove(lineId);
            }
            else
            {
                // What the draft lacks of the line, null when the recognizer heard it again differently.
                bool Within(string from) => from.Length > 0 && StableDraft.Letters(from) <= StableDraft.Letters(seg.Text) + StableDraft.MaxDrift;
                string? Rest(string from) => fromSnapshot ? StableDraft.RestFromPrefix(from, seg.Text)
                    : Within(from) ? StableDraft.Rest(from, seg.Text) ?? StableDraft.RestLoosely(from, seg.Text) : null;
                var rest = draft.Length > 0 ? Rest(draftFrom) : null;
                // The sentence being said came out differently once finished: keep the sentences that had
                // ended, and translate the rest of the line after them.
                if (rest == null && endedDst.Length > 0 && Rest(endedSrc) is { } afterEnded)
                {
                    draft = endedDst;
                    rest = afterEnded;
                }
                if (rest != null)
                {
                    // A piece joined on: the line's translation as on screen plus the draft of the piece.
                    // The earlier part must have words on screen that stay (kept, or its own translation).
                    var before = joined ? standIns.GetValueOrDefault(lineId) ?? store.Get(id)?.Lines.FirstOrDefault(l => l.Id == lineId)?.Dst : null;
                    var stays = !joined || (before is { Length: > 0 } && (settled.Contains(lineId) || !standIns.ContainsKey(lineId)));
                    standIns[lineId] = expect = StableDraft.Join(before ?? "", draft, target);
                    if (stays)
                    {
                        settled.Add(lineId);
                        if (rest.Length > 0) missing = rest;
                    }
                    else settled.Remove(lineId);
                }
                else
                {
                    // No draft to keep: the line's own translation shows when it comes.
                    if (!fromSnapshot && draft.Length > 0 && Within(draftFrom))
                    {
                        var before = joined ? standIns.GetValueOrDefault(lineId) ?? store.Get(id)?.Lines.FirstOrDefault(l => l.Id == lineId)?.Dst : null;
                        standIns[lineId] = StableDraft.Join(before ?? "", draft, target);
                    }
                    settled.Remove(lineId);
                }
            }
        }
        LineChanged?.Invoke(lineId);
        if (!IsCurrentRun(run)) return;
        Render(run);
        if (voice is { } v && speakers?.CentroidOf(v) is { } centroid)
            UpdateVoiceProfile(id, v, centroid, run);
        if (missing != null) _ = AddMissing(id, lineId, missing, seg.Lang, target, expect!);
        TranslateLine(id, lineId);
        if (CheckLine is { } check) _ = Check(check, id, lineId, seg.Text);
        if (!settings.UseRemoteAsr && settings.RefineWithRemoteAsr && RefineLine is { } refine
            && seg.Samples is { Length: >= 4800 })
            QueueRefine(refine, id, lineId, seg.Text, seg.Samples, voice != null);
        // Trigger early name extraction when a cue keyword appears, else check every 20 lines.
        namer?.OnLine(id, seg.Text, voice != null);
    }

    private void UpdateVoiceProfile(string sessionId, int voice, float[] centroid, object run)
    {
        int count;
        lock (gate)
        {
            if (!ReferenceEquals(ListeningRun, run)) return;
            voiceSampleCounts.TryGetValue(voice, out count);
            count++;
            voiceSampleCounts[voice] = count;
        }
        // Persist updated voiceprint centroid at powers of two so post-meeting enrollment has a clean centroid without disk churn.
        if ((count & (count - 1)) == 0)
            store.SetVoiceVector(sessionId, voice, centroid);

        if (voiceLibrary == null || voiceLibrary.Count == 0) return;
        // Require at least 2 utterances for stable recognition against the global voiceprint library.
        if (count < 2) return;
        var snap = store.Snapshot(sessionId);
        if (snap == null) return;
        var key = voice.ToString();
        if (snap.VoiceNames?.ContainsKey(key) == true || snap.VoiceGuesses?.ContainsKey(key) == true) return;
        if (voiceLibrary.Match(centroid) is not { } hit) return;

        // Avoid assigning the same person to two distinct voices automatically.
        var taken = (snap.VoiceNames?.Values ?? Enumerable.Empty<string>())
            .Concat(snap.VoiceGuesses?.Values.Select(g => g.Name) ?? Enumerable.Empty<string>())
            .Any(n => string.Equals(n, hit.Name, StringComparison.CurrentCultureIgnoreCase));
        if (taken) return;

        store.SetVoiceGuess(sessionId, voice, new VoiceGuess(hit.Name, "声纹库自动识别"));
        Log.Debug($"voices: auto-matched voice {voice} from global library");
        LineChanged?.Invoke("");
    }

    /// Asks the AI check about a piece just heard; its corrections go into the line (wherever the
    /// misheard words still are), marked like the glossary's own, and the line is translated again.
    private async Task Check(Func<string, string, Task<List<LineFix>?>> check, string sessionId, string lineId, string heard)
    {
        try
        {
            if (await check(sessionId, heard) is not { Count: > 0 } fixes) return;
            var changed = false;
            store.Mutate(sessionId, s =>
            {
                if (s.Lines.FirstOrDefault(l => l.Id == lineId) is not { } line) return;
                foreach (var f in fixes)
                {
                    if (!line.Src.Contains(f.From)) continue;
                    line.Src = line.Src.Replace(f.From, f.To);
                    line.Fixes = LineFix.Merge(line.Fixes, [f]);
                    changed = true;
                }
            });
            if (!changed) return;
            // Corrected words: the draft on screen says the old ones, the new translation must show.
            lock (gate) settled.Remove(lineId);
            Log.Debug($"glossary: the AI check corrected {fixes.Count} word(s) in a line");
            LineChanged?.Invoke(lineId);
            Render();
            TranslateLine(sessionId, lineId);
        }
        catch (Exception e) { Log.Debug($"glossary: AI check failed {e.Message}"); }
    }

    private void QueueRefine(Func<string, float[], CancellationToken, Task<Recognized?>> refine, string sessionId, string lineId,
        string localSegmentText, float[] samples, bool hasVoice)
    {
        // Cap queued audio segments so a slow network can never accumulate unbounded PCM buffers.
        if (Interlocked.Increment(ref refinePending) > MaxRefinePending)
        {
            Interlocked.Decrement(ref refinePending);
            Log.Debug("remote-asr: refine queue full, skipping segment");
            return;
        }
        _ = Task.Run(async () =>
        {
            var acquired = false;
            try
            {
                await refineSlots.WaitAsync().ConfigureAwait(false);
                acquired = true;
                var refined = await refine(sessionId, samples, CancellationToken.None).ConfigureAwait(false);
                if (refined == null || string.IsNullOrWhiteSpace(refined.Text)) return;

                var cleanRefined = refined.Text.Trim();
                var cleanLocal = localSegmentText.Trim();
                if (cleanRefined.Length == 0 || string.Equals(cleanRefined, cleanLocal, StringComparison.Ordinal))
                    return;

                var refinedFixes = LineFix.Kept(refined.Fixes, cleanRefined);
                var changed = false;
                var langChanged = false;
                string? updatedSrc = null;

                store.Mutate(sessionId, s =>
                {
                    if (s.Lines.FirstOrDefault(l => l.Id == lineId) is not { } line) return;
                    string nextSrc;
                    if (string.Equals(line.Src.Trim(), cleanLocal, StringComparison.Ordinal))
                    {
                        nextSrc = cleanRefined;
                        line.Fixes = refinedFixes;
                    }
                    else
                    {
                        var idx = line.Src.IndexOf(localSegmentText, StringComparison.Ordinal);
                        if (idx < 0) idx = line.Src.IndexOf(cleanLocal, StringComparison.Ordinal);
                        if (idx < 0) return;
                        var replaceLen = line.Src.IndexOf(localSegmentText, StringComparison.Ordinal) >= 0
                            ? localSegmentText.Length
                            : cleanLocal.Length;
                        nextSrc = string.Concat(line.Src.AsSpan(0, idx), cleanRefined, line.Src.AsSpan(idx + replaceLen));
                        line.Fixes = LineFix.Merge(line.Fixes, refinedFixes);
                    }
                    if (string.Equals(line.Src, nextSrc, StringComparison.Ordinal)) return;
                    line.Src = nextSrc;
                    updatedSrc = nextSrc;
                    if (!string.IsNullOrWhiteSpace(refined.Lang)
                        && !refined.Lang.Equals("auto", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(line.SrcLang, refined.Lang, StringComparison.OrdinalIgnoreCase))
                    {
                        line.SrcLang = refined.Lang;
                        line.DstLang = TargetFor(refined.Lang);
                        langChanged = true;
                    }
                    if (Languages.SameLanguage(line.SrcLang, line.DstLang))
                        line.Dst = null;
                    changed = true;
                });

                if (!changed) return;
                lock (gate)
                {
                    settled.Remove(lineId);
                    standIns.Remove(lineId);
                }
                if (SessionId != sessionId) store.SaveNow(sessionId);
                Log.Debug($"remote-asr: refined line {lineId}{(langChanged ? " (lang updated)" : "")}");
                LineChanged?.Invoke(lineId);
                Render();
                TranslateLine(sessionId, lineId);
                if (!string.IsNullOrEmpty(updatedSrc)) namer?.OnLine(sessionId, updatedSrc, hasVoice);
            }
            catch (Exception ex)
            {
                Log.Debug($"remote-asr: background refine failed ({ex.GetType().Name})");
            }
            finally
            {
                if (acquired) refineSlots.Release();
                Interlocked.Decrement(ref refinePending);
            }
        });
    }

    /// The words the draft lacked when the line ended, translated and added after what is on screen.
    /// Failing, the line's own translation shows instead when it comes.
    private async Task AddMissing(string sessionId, string lineId, string missing, string lang, string target, string expect)
    {
        var outText = await translator.Translate(missing, lang, target, TranslationService.Kind.Draft,
            context: VocabularyContext?.Invoke(sessionId), names: NamesFor(sessionId));
        lock (gate)
        {
            if (!standIns.TryGetValue(lineId, out var now) || now != expect || !settled.Contains(lineId)) return;
            if (outText != null) standIns[lineId] = StableDraft.Join(now, outText, target);
            else
            {
                settled.Remove(lineId);
                if (store.Get(sessionId)?.Lines.FirstOrDefault(l => l.Id == lineId)?.Dst != null) standIns.Remove(lineId);
            }
        }
        LineChanged?.Invoke(lineId);
        Render();
    }

    /// The translation of a line as the live views show it while the meeting runs: what was on screen
    /// (the draft, grown), not the line's own translation that came later in other words. Null: the
    /// line's own.
    public string? Shown(string lineId)
    {
        lock (gate) return standIns.GetValueOrDefault(lineId);
    }

    private IReadOnlyList<string>? NamesFor(string id) => VocabularyContext == null ? null : NotesEngine.GlossaryFrom(store.Get(id)?.Notes);

    private void TranslateLine(string sessionId, string lineId, int attempt = 0)
    {
        var line = store.Get(sessionId)?.Lines.FirstOrDefault(l => l.Id == lineId);
        if (line == null || !settings.TranslationOn) return;
        var src = line.Src;
        if (Languages.SameLanguage(line.SrcLang, line.DstLang)) return;
        string? shown;
        lock (gate) shown = standIns.GetValueOrDefault(lineId);
        _ = Task.Run(async () =>
        {
            var outText = await translator.Translate(src, line.SrcLang, line.DstLang, TranslationService.Kind.Sentence, shown,
                VocabularyContext?.Invoke(sessionId), NamesFor(sessionId));
            if (outText == null)
            {
                // No translator answered: try again later so the record ends up bilingual.
                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(20 * (attempt + 1)));
                    if (line.Dst == null && line.Src == src) TranslateLine(sessionId, lineId, attempt + 1);
                }
                return;
            }
            // The line grew while this was out: its newer translation wins.
            if (line.Src != src) return;
            store.Mutate(sessionId, _ => line.Dst = outText);
            bool kept;
            lock (gate)
            {
                kept = settled.Contains(lineId);
                if (!kept) standIns.Remove(lineId);
            }
            LineChanged?.Invoke(lineId);
            if (!kept) Render();
        });
    }

    /// A stray voice was folded into a main one: its lines (and a name given to it, if the main
    /// voice has none) move over, so the transcript shows one person where it showed two.
    private void Relabel(int from, int into, object run)
    {
        Action? notify;
        lock (gate)
        {
            if (!ReferenceEquals(ListeningRun, run) || SessionId is not { } id) return;
            notify = store.MutateDeferred(id, s => SpeakerLabels.MergeVoice(s, from, into));
        }
        notify?.Invoke();
        if (IsCurrentRun(run)) LineChanged?.Invoke("");
    }

    /// The user said two voices are one person (gave them the same name). In the meeting being
    /// heard, what they say next goes to that one voice too.
    public void MergeVoices(string id, int from, int into)
    {
        if (from == into) return;
        if (id == SessionId) speakers?.Merge(from, into);
        store.Mutate(id, s => SpeakerLabels.MergeVoice(s, from, into));
        Log.Debug($"speakers: voice {from} merged into {into} (same name)");
        LineChanged?.Invoke("");
    }

    /// Explicitly merges two voices in the current transcript without creating an undo entry.
    public bool MergeLiveVoices(string id, int from, int into)
    {
        Action? notifyStore;
        lock (lifecycleGate)
        lock (finalGate)
        {
            // Finish any line being assigned before merging its voice in both the transcript and clusterer.
            if (SessionId != id) return false;
            notifyStore = store.MergeLiveVoicesDeferred(id, from, into, out var changed);
            if (!changed) return false;
            speakers?.Merge(from, into);
        }
        notifyStore?.Invoke();
        Log.Debug($"speakers: voice {from} merged into {into} in transcript");
        LineChanged?.Invoke("");
        return true;
    }

    /// Something I said into the room (speak-back), recorded as "me".
    public void AddMine(string src, string srcLang, string? dst, string dstLang)
    {
        var id = SessionId;
        if (id == null) return;
        var t = isResumedSession ? timeOffsetSeconds + listen.FedSeconds : ElapsedSeconds;
        var line = new TranscriptLine
        {
            Id = Guid.NewGuid().ToString("N")[..12], T = Math.Round(t, 2),
            Speaker = "me", Src = src, SrcLang = srcLang, Dst = dst, DstLang = dstLang,
        };
        store.Mutate(id, s => s.Lines.Add(line));
        endWatch?.Heard(DateTime.Now);
        LineChanged?.Invoke(line.Id);
    }

    /// The subtitle: two running streams, what was said and its translation — the last few lines
    /// heard plus the one being said. The subtitle window shows the end of each. The AI's translation
    /// of a line comes a second or so after the line: until then the translation stream keeps the
    /// lines before it rather than going blank, and the new translation is added on, not swapped in.
    private void Render(object? expectedRun = null)
    {
        List<TranscriptLine> recent = [];
        List<string> translated;
        string p, pt, pl;
        object run;
        lock (gate)
        {
            if (SessionId is not { } id || ListeningRun is not { } active ||
                (expectedRun != null && !ReferenceEquals(active, expectedRun))) return;
            run = active;
            if (lastShownId != null && store.Get(id)?.Lines is { } lines)
                recent = Recent(lines, lastShownId);
            p = partial;
            pt = partialTranslation;
            pl = partialLang;
            translated = recent.Select(l => standIns.GetValueOrDefault(l.Id) ?? l.Dst ?? "").ToList();
        }
        var last = recent.LastOrDefault();
        var srcJoin = Languages.Joiner(pl.Length > 0 ? pl : last?.SrcLang ?? "en");
        var source = string.Join(srcJoin, recent.Select(l => l.Src).Append(p).Where(x => x.Length > 0));
        var tgtJoin = Languages.Joiner(TargetFor(pl.Length > 0 ? pl : last?.SrcLang));
        var translation = string.Join(tgtJoin, translated.Append(pt).Where(x => x.Length > 0));
        if (IsCurrentRun(run))
            SubtitleChanged?.Invoke(new Subtitle(source, translation, p.Length > 0, last?.Id, p, pt) { Run = run });
    }

    /// The lines still on screen: the one last shown and up to two heard just before it, back to
    /// the first pause of more than ten seconds (after a pause the subtitle starts afresh).
    internal static List<TranscriptLine> Recent(IReadOnlyList<TranscriptLine> lines, string lastId)
    {
        var at = -1;
        for (var i = lines.Count - 1; i >= 0; i--)
            if (lines[i].Id == lastId) { at = i; break; }
        if (at < 0) return [];
        var recent = new List<TranscriptLine> { lines[at] };
        for (var i = at - 1; i >= 0 && recent.Count < 3; i--)
        {
            var l = lines[i];
            if (l.Speaker != "them") continue;
            var gap = recent[0].T - (l.End ?? l.T);
            if (gap > 10) break;
            recent.Insert(0, l);
        }
        return recent;
    }
}
