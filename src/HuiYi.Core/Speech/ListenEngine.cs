using HuiYi.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using HuiYi.Audio;
using SherpaOnnx;

namespace HuiYi.Speech;

/// A finished stretch of speech. `Start`/`End`: seconds of audio since listening began. `Cut`: the
/// line was ended because it ran long, not at a pause, so the next one may carry it on.
/// `Samples`: the stretch's audio (16 kHz mono), for telling whose voice it is. `NewSpeaker`: it was
/// cut off the stretch before it because the voice changed there, so it never joins that line.
/// `Channel`: where it was heard (0: what the PC plays, 1: the microphone).
/// `Fixes`: what the user's glossary corrected in it (shown underlined in the transcript).
public sealed record HeardSegment(string Text, string Lang, double Start, double End, bool Cut, float[]? Samples = null,
    bool NewSpeaker = false, int Channel = 0, IReadOnlyList<LineFix>? Fixes = null)
{
    internal bool StartsAfterPause { get; init; }
    internal int? InputEpoch { get; init; }
    internal bool StartsAfterGap { get; init; }
    internal object? ListeningRun { get; init; }
}

/// Audio → Silero VAD → SenseVoice. A sentence ends at a pause (or after 12 s of unbroken speech);
/// while someone is talking, the speech so far is decoded again every ~0.6 s for the live (partial)
/// line. With `BothEnds`, what the PC plays and the microphone are heard as two channels, each
/// with its own VAD on its own thread, sharing the recognizer: two people talking at once (the far
/// side in the video, me in the room) are two lines, never one garbled one. Events fire on the
/// channels' threads.
public sealed partial class ListenEngine : IDisposable
{
    public event Action<string, string>? Partial;   // text, lang ("" clears)
    internal event Action<string, string, int, int?, string?>? PartialWithEpoch;
    public event Action<HeardSegment>? Final;
    public event Action<string>? Failed;
    /// Every chunk dequeued by recognition, 16 kHz mono, per channel, on its recognition thread.
    /// The live queue may drop chunks; the recording is written separately before this queue.
    public event Action<int, float[]>? Audio;

    private volatile bool isRunning;
    public bool IsRunning => isRunning;
    public bool IsPaused => (Volatile.Read(ref inputPhase) & 1) != 0;
    /// Where another person starts talking inside a stretch of speech (sample offsets; empty: one
    /// voice, or speakers aren't told apart). Each part becomes its own line: in a quick exchange
    /// with no pause the VAD hands over both people at once.
    /// Gets the stretch and its recognition (with sentence ends).
    public Func<float[], Recognized, IReadOnlyList<int>>? Turns { get; set; }
    /// Seconds of audio processed since Start (the first channel's clock).
    public double FedSeconds => channels.Count == 0 ? 0 : Interlocked.Read(ref channels[0].Fed) / (double)Recognizer.SampleRate;

    private const float MaxSpeech = 12f;
    private static readonly TimeSpan DefaultPartialEvery = TimeSpan.FromMilliseconds(600);
    private const int HistorySeconds = 40;
    /// The live line decodes only the last few seconds: a long stretch (a reverberant room has no
    /// pauses) would cost more on every refresh, and the finished line is decoded whole anyway.
    private const int PartialSeconds = 6;

    private readonly ISpeechRecognizer recognizer;
    private readonly ISpeechRecognizer? echoRecognizer;
    internal bool UsesSoniox => recognizer is SonioxRecognizer;
    private readonly ModelStore models;
    private readonly TimeSpan partialEvery;
    private readonly float vadThreshold;
    private readonly float maxSpeech;
    private List<Channel> channels = [];
    private TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource? cancellation;
    private TaskCompletionSource? sourceStarted;
    private LiveRecordingQueue? recording;
    private Task stopCleanup = Task.CompletedTask;
    private readonly object partialGate = new();
    private readonly object inputGate = new();
    // Odd while paused. The pause and its following resume share one new draft epoch.
    private int inputPhase;
    internal int InputEpoch => (Volatile.Read(ref inputPhase) + 1) >> 1;
    private const int QueueCapacity = 2000;
    // Null samples mark a pause. An offset jump marks recognition loss, not synthetic audio.
    private readonly record struct InputBlock(float[]? Samples, long StartSample);
    /// Completes after queued audio and the trailing sentence have been decoded.
    public Task Completion => completion.Task;
    /// File EOF closes input without dropping queued speech.
    public void CompleteInput()
    {
        lock (inputGate) CloseInput();
    }

    public void CancelInput()
    {
        lock (inputGate)
        {
            if (!IsRunning) return;
            cancellation!.Cancel();
            foreach (var c in channels) c.Soniox?.Stream?.Abort();
            CloseInput();
        }
    }

    private void CloseInput()
    {
        foreach (var c in channels)
        {
            Volatile.Write(ref c.InputEnded, true);
            c.Soniox?.Stream?.Close();
            c.CompleteRecognition();
        }
        recording?.CompleteInput();
        recording = null;
    }

    /// Pauses or resumes audio ingestion across all active channels without dropping the session.
    /// Pausing enqueues a flush marker so any in-progress utterance finishes cleanly and audio/VAD
    /// timestamps stay aligned with recorded audio when resumed.
    public void SetPaused(bool paused)
    {
        lock (inputGate)
        {
            if (!IsRunning || IsPaused == paused) return;
            Interlocked.Increment(ref inputPhase);
            if (!paused)
            {
                foreach (var c in channels) OpenSoniox(c);
                return;
            }
            foreach (var c in channels)
            {
                c.Soniox?.Stream?.Close();
                // A full audio backlog must not swallow the pause boundary.
                try { c.Queue.TryAdd(new InputBlock(null, c.CapturedSamples)); }
                catch (InvalidOperationException) { }
            }
        }
    }

    private sealed class Channel(int index, IAudioSource source, object? listeningRun, Func<SpeechVocabulary>? vocabulary)
    {
        public readonly int Index = index;
        public readonly IAudioSource Source = source;
        public readonly object? ListeningRun = listeningRun;
        public readonly Func<SpeechVocabulary>? Vocabulary = vocabulary;
        public readonly BlockingCollection<InputBlock> Queue = new(new ConcurrentQueue<InputBlock>());
        public readonly SemaphoreSlim? FileQueueSlots = source.CanWait ? new(QueueCapacity, QueueCapacity) : null;
        private readonly CancellationTokenSource closeInput = new();
        public CancellationToken InputClosed => closeInput.Token;
        public void CompleteRecognition() { Queue.CompleteAdding(); closeInput.Cancel(); }
        public SonioxPath? Soniox;
        public Task? StreamWork;
        public string? PartialTranslationSource;
        public int WorkerEpoch;
        public bool StartsAfterPause;
        public bool StartsAfterGap;
        public bool InputEnded;
        public long CapturedSamples;
        public int PartialEpoch;
        public readonly RecognitionHistory History = new(HistorySeconds * Recognizer.SampleRate);
        public long Fed;
        public long QueuedSamples;
        private long droppedChunks;
        private int dropLogScheduled;
        public Thread? Worker;
        public Action<float[]>? Feed;
        public Action<string>? SourceFailed;
        public string Partial = "", PartialLang = "";

        public void DropChunk()
        {
            var count = Interlocked.Increment(ref droppedChunks);
            if ((count == 1 || count % 50 == 0) && Interlocked.Exchange(ref dropLogScheduled, 1) == 0)
                _ = Task.Run(LogDrops);
        }

        private long ReportableDrops()
        {
            var count = Interlocked.Read(ref droppedChunks);
            return count < 50 ? count : count / 50 * 50;
        }

        private void LogDrops()
        {
            // Coalesce pending reports; the capture callback never has to write to disk.
            long count;
            do
            {
                count = ReportableDrops();
                Log.Debug($"listen: [{Index}] queue full, dropped {count} chunk(s)");
                Volatile.Write(ref dropLogScheduled, 0);
            }
            while (count < ReportableDrops() && Interlocked.Exchange(ref dropLogScheduled, 1) == 0);
        }
    }

    public ListenEngine(ISpeechRecognizer recognizer, ModelStore models, TimeSpan? partialEvery = null, float vadThreshold = 0.5f, float maxSpeech = MaxSpeech,
        ISpeechRecognizer? echoRecognizer = null)
    {
        this.recognizer = recognizer;
        this.echoRecognizer = recognizer == null ? null
            : !recognizer.Capabilities.HasFlag(SpeechCapabilities.Metered) ? recognizer
            : echoRecognizer is not null && !echoRecognizer.Capabilities.HasFlag(SpeechCapabilities.Metered) ? echoRecognizer : null;
        this.models = models;
        this.partialEvery = recognizer != null && recognizer.Capabilities.HasFlag(SpeechCapabilities.RepeatedDecoding)
            ? partialEvery ?? DefaultPartialEvery : TimeSpan.Zero;
        this.vadThreshold = Math.Clamp(vadThreshold, 0.1f, 0.9f);
        this.maxSpeech = Math.Clamp(maxSpeech, 4f, 25f);
    }

    public void Start(IAudioSource audio) => Start(audio, null, null, null, false, null);

    internal void Start(IAudioSource audio, LiveRecordingQueue? recording, object? listeningRun = null) =>
        Start(audio, recording, listeningRun, null, false, null);

    internal void Start(IAudioSource audio, Func<SpeechVocabulary>? vocabulary, bool continuousSoniox = false,
        Func<IReadOnlyList<string>>? recentTranscript = null) =>
        Start(audio, null, null, vocabulary, continuousSoniox, recentTranscript);

    internal void Start(IAudioSource audio, LiveRecordingQueue? recording, object? listeningRun,
        Func<SpeechVocabulary>? vocabulary, bool continuousSoniox,
        Func<IReadOnlyList<string>>? recentTranscript = null)
    {
        var installed = false;
        var sourcesReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var both = audio as BothEnds;
            var list = new List<Channel> { new(0, both?.Pc ?? audio, listeningRun, vocabulary) };
            if (both?.Mic is { } mic) list.Add(new Channel(1, mic, listeningRun, vocabulary));
            var running = list.Count;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancel = new CancellationTokenSource();
            var token = cancel.Token;
            var soniox = continuousSoniox ? recognizer as SonioxRecognizer : null;
            lock (inputGate)
            {
                if (IsRunning || IsStopping)
                {
                    cancel.Dispose();
                    throw new InvalidOperationException("The previous listening run has not stopped.");
                }
                var epoch = Interlocked.Add(ref inputPhase, 2) >> 1;
                // A previous run may have ended mid-sentence with its channel still showing.
                lock (partialGate)
                {
                    showing = null;
                    pcSaid = "";
                }
                channels = list;
                completion = done;
                cancellation = cancel;
                sourceStarted = sourcesReady;
                this.recording = recording;
                UsesSonioxContinuousStream = soniox != null && list.Any(c => !c.Source.CanWait);
                sonioxWarned = false;
                isRunning = true;
                installed = true;
                foreach (var c in list)
                {
                    c.WorkerEpoch = epoch;
                    if (soniox != null && !c.Source.CanWait)
                        c.Soniox = new(soniox, recentTranscript) { VadIsQuiet = true };
                }
            }

            var workersStarted = 0;
            try
            {
                foreach (var c in list)
                {
                    c.Worker = new Thread(() =>
                    {
                        try { Run(c, token, c.Source.CanWait); }
                        finally
                        {
                            lock (inputGate)
                            {
                                Volatile.Write(ref c.InputEnded, true);
                                c.Soniox?.Stream?.Close();
                                c.CompleteRecognition();
                            }
                            if (Interlocked.Decrement(ref running) == 0) done.TrySetResult();
                        }
                    }) { IsBackground = true, Name = "listen-" + c.Index, Priority = ThreadPriority.AboveNormal };
                    c.Worker.Start();
                    workersStarted++;
                }
            }
            finally
            {
                if (Interlocked.Add(ref running, workersStarted - list.Count) == 0) done.TrySetResult();
            }

            foreach (var c in list)
            {
                var mute = c.Index == 1 ? both?.MuteMic : both?.MutePc;
                c.Feed = samples =>
                {
                    var phase = Volatile.Read(ref inputPhase);
                    if ((phase & 1) != 0 || token.IsCancellationRequested) return;
                    // Do not record push-to-talk or our own monitored playback.
                    if (mute?.Invoke() == true) samples = new float[samples.Length];
                    Feed(c, samples, phase, token);
                };
                c.Source.Samples += c.Feed;

                var optional = c.Index == 1;
                var starting = true;
                string? startError = null;
                var startGate = new object();
                c.SourceFailed = message =>
                {
                    lock (inputGate)
                    {
                        if (Volatile.Read(ref c.InputEnded)) return;
                        if (c.Soniox is { } path)
                        {
                            path.SourceUnavailable = true;
                            path.Stream?.Close();
                        }
                    }
                    if (optional)
                    {
                        Log.Debug($"listen: microphone left out ({message})");
                        return;
                    }
                    if (listeningRun != null)
                    {
                        lock (startGate)
                        {
                            if (starting) { startError ??= message; return; }
                        }
                    }
                    if (IsRunning && !Volatile.Read(ref c.InputEnded) && !token.IsCancellationRequested) OnFailed(message);
                };
                c.Source.Failed += c.SourceFailed;
                try { c.Source.Start(); }
                finally { lock (startGate) starting = false; }
                if (startError != null) throw new IOException(startError);
                lock (inputGate) OpenSoniox(c);
            }
        }
        catch
        {
            if (installed)
            {
                CancelInput();
                Stop();
            }
            else DisposeSource(audio);
            throw;
        }
        finally { sourcesReady.TrySetResult(); }
    }

    private void OnFailed(string message) => Failed?.Invoke(message);

    private void Feed(Channel c, float[] samples, int phase, CancellationToken token)
    {
        // A stalled decoder must never back up live audio. A file source can wait, but never
        // while holding the gate that queues a pause marker.
        var slots = c.FileQueueSlots;
        try { slots?.Wait(c.InputClosed); }
        catch (OperationCanceledException) { return; }
        samples = SanitizeChunk(samples);
        lock (inputGate)
        {
            if (!IsRunning || phase != inputPhase || c.InputEnded || token.IsCancellationRequested)
            {
                slots?.Release();
                return;
            }
            var start = c.CapturedSamples;
            recording?.Enqueue(c.Index, samples);
            if (c.Soniox is { } path && samples.Length > 0 && !c.Queue.IsAddingCompleted)
            {
                if (path.SourceUnavailable) path.SourceUnavailable = false;
                OpenSoniox(c);
                if (!path.Disabled) path.Stream?.Feed(start, samples);
            }
            c.CapturedSamples += samples.Length;
            // Even an exited recognition worker must not cut the recording short.
            if (c.Queue.IsAddingCompleted)
            {
                slots?.Release();
                return;
            }
            if (slots != null || c.Queue.Count < QueueCapacity)
            {
                Interlocked.Add(ref c.QueuedSamples, samples.Length);
                c.Queue.Add(new InputBlock(samples, start));
                return;
            }
        }
        c.DropChunk();
    }

    public bool IsStopping => !StopCompletion.IsCompleted;
    internal Task StopCompletion => Volatile.Read(ref stopCleanup);

    public void Stop()
    {
        if (UsesSoniox)
        {
            StopAsync().GetAwaiter().GetResult();
            return;
        }
        BeginStop();
    }

    internal async Task StopAsync()
    {
        if (!BeginStop()) return;
        await StopCompletion.ConfigureAwait(false);
    }

    private bool BeginStop()
    {
        lock (inputGate)
        {
            if (!IsRunning) return false;
            isRunning = false;
            if (IsPaused) Interlocked.Increment(ref inputPhase);
            CloseInput(); // Seal the recording before waiting for any devices or workers.
            var old = channels;
            var done = Completion;
            var started = sourceStarted!.Task;
            var cancel = cancellation!;
            var sonioxMode = UsesSoniox;
            Volatile.Write(ref stopCleanup, Task.Run(async () =>
            {
                var releaseDevices = Task.Run(async () =>
                {
                    await started.ConfigureAwait(false);
                    foreach (var c in old)
                    {
                        if (c.Feed != null) c.Source.Samples -= c.Feed;
                        if (c.SourceFailed != null) c.Source.Failed -= c.SourceFailed;
                        DisposeSource(c.Source);
                    }
                });
                // Give a normal tail time to finish (longer for Soniox cloud requests), then cancel backlog.
                var grace = sonioxMode ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(250);
                if (await Task.WhenAny(done, Task.Delay(grace)).ConfigureAwait(false) != done) cancel.Cancel();
                await Task.WhenAll(done, releaseDevices).ConfigureAwait(false);
                foreach (var c in old)
                    if (c.StreamWork is { } stream) await stream.ConfigureAwait(false);
                cancel.Dispose();
            }));
            return true;
        }
    }

    internal void DrainTailBriefly()
    {
        // A Final handler can request stop; it cannot wait for its own worker.
        if (channels.Any(c => c.Worker == Thread.CurrentThread)) return;
        Completion.Wait(200);
    }

    private static void DisposeSource(IAudioSource source)
    {
        try { source.Dispose(); }
        catch (Exception error) { Log.Debug($"listen: source close failed ({error.GetType().Name})"); }
    }

    /// Text kept and text heard after it: a space between them unless they are written without one.
    private static string Glue(string kept, string next) =>
        kept.Length > 0 && kept[^1] < 128 && next.Length > 0 && !char.IsWhiteSpace(next[0]) ? kept + " " + next : kept + next;

    private static bool ClauseEnd(char ch) => ch is '。' or '？' or '！' or '，' or '、' or '；' or '?' or '!' or '.' or ',' or ';';
    private static bool SentenceEnd(char ch) => ch is '。' or '？' or '！' or '?' or '!' or '.';

    /// A line being said this long is ended at its last sentence end (else clause end), as Cicada does:
    /// the live line stays a sentence or so, and only that much can still change on screen.
    internal static bool LongLine(string text) =>
        HeardText.IsCjk(text) ? text.Count(char.IsLetterOrDigit) >= 24 : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 10;

    /// Where the live line may be cut for good: just after the last clause end heard before `before`
    /// seconds into the clip (the start of the word after it), and how much of the text that is.
    /// Null when there is none.
    internal static (int Chars, double Seconds)? KeepUpTo(Recognized r, double before, bool sentences = false)
    {
        if (r.Tokens == null || r.Times == null || r.Tokens.Length != r.Times.Length) return null;
        Func<char, bool> ClauseEnd = sentences ? SentenceEnd : ListenEngine.ClauseEnd;
        (int Chars, double Seconds)? best = null;
        var marks = 0;
        for (var i = 0; i + 1 < r.Tokens.Length; i++)
        {
            var t = r.Tokens[i].Trim();
            if (t.Length == 0 || !t.Any(ClauseEnd)) continue;
            marks += t.Count(ClauseEnd);
            var j = i + 1;
            while (j < r.Tokens.Length && r.Tokens[j].Trim().All(ch => char.IsPunctuation(ch) || char.IsWhiteSpace(ch)))
            {
                marks += r.Tokens[j].Count(ClauseEnd);
                j++;
            }
            if (j >= r.Tokens.Length || r.Times[j] > before) break;
            // The same number of clause ends into the text (its glossary fixes keep the punctuation).
            var seen = 0;
            for (var k = 0; k < r.Text.Length; k++)
                if (ClauseEnd(r.Text[k]) && ++seen == marks)
                {
                    best = (k + 1, r.Times[j]);
                    break;
                }
            i = j - 1;
        }
        return best;
    }

    /// Picks a clean sentence (else clause) boundary inside a long unbroken stretch so forced
    /// max-speech flushes never chop mid-word. Leaves at least 0.8 s of trailing audio so we do
    /// not trust an end-of-clip period placed right before the next word.
    internal static (int Chars, int CutSamples, bool IsSentence)? FindSmartCut(Recognized r, int sampleCount, int sampleRate)
    {
        if (r.Tokens == null || r.Times == null || r.Tokens.Length != r.Times.Length || sampleCount <= sampleRate)
            return null;
        var lenSec = sampleCount / (double)sampleRate;
        var minSec = Math.Min(4.0, lenSec * 0.4);
        var maxSec = lenSec - 0.8;
        if (maxSec <= minSec) return null;

        (int Chars, int CutSamples, bool IsSentence)? bestSent = null;
        (int Chars, int CutSamples, bool IsSentence)? bestClause = null;
        var clauseMarks = 0;
        var sentMarks = 0;

        for (var i = 0; i + 1 < r.Tokens.Length; i++)
        {
            var t = r.Tokens[i].Trim();
            if (t.Length == 0 || !t.Any(ClauseEnd)) continue;
            var isSent = t.Any(SentenceEnd);
            clauseMarks += t.Count(ClauseEnd);
            sentMarks += t.Count(SentenceEnd);
            var j = i + 1;
            while (j < r.Tokens.Length && r.Tokens[j].Trim().All(ch => char.IsPunctuation(ch) || char.IsWhiteSpace(ch)))
            {
                if (r.Tokens[j].Any(SentenceEnd)) isSent = true;
                clauseMarks += r.Tokens[j].Count(ClauseEnd);
                sentMarks += r.Tokens[j].Count(SentenceEnd);
                j++;
            }
            if (j >= r.Tokens.Length) break;
            var cutSec = Math.Clamp((r.Times[i] + r.Times[j]) / 2.0, r.Times[i], r.Times[j]);
            if (cutSec > maxSec) break;
            if (cutSec >= minSec)
            {
                var target = isSent ? sentMarks : clauseMarks;
                Func<char, bool> pred = isSent ? SentenceEnd : ClauseEnd;
                var seen = 0;
                for (var k = 0; k < r.Text.Length; k++)
                {
                    if (pred(r.Text[k]) && ++seen == target)
                    {
                        var cutSamples = Math.Clamp((int)Math.Round(cutSec * sampleRate), sampleRate, sampleCount - 1);
                        var candidate = (k + 1, cutSamples, isSent);
                        if (isSent) bestSent = candidate;
                        bestClause = candidate;
                        break;
                    }
                }
            }
            i = j - 1;
        }
        return bestSent ?? bestClause;
    }

    /// Finds the center of the quietest 100 ms acoustic energy valley in the trailing ~3.5 s of a
    /// long clip (stopping 0.35 s before the end), so Whisper or unpunctuated speech cuts at a
    /// natural breath/word gap instead of slicing mid-syllable.
    internal static int FindEnergyValley(float[] samples, int sampleRate)
    {
        var win = Math.Max(1, sampleRate / 10); // 100 ms
        var hop = Math.Max(1, sampleRate / 50); // 20 ms
        var minCut = Math.Min(samples.Length, sampleRate * 4);
        var searchStart = Math.Max(minCut, samples.Length - (int)(sampleRate * 3.5));
        var searchEnd = samples.Length - (int)(sampleRate * 0.35);
        if (searchStart + win > searchEnd) return samples.Length;

        var bestEnergy = double.MaxValue;
        var bestMid = samples.Length - sampleRate / 2;
        for (var i = searchStart; i + win <= searchEnd; i += hop)
        {
            double energy = 0;
            for (var j = 0; j < win; j++)
            {
                var v = samples[i + j];
                energy += v * v;
            }
            if (energy < bestEnergy)
            {
                bestEnergy = energy;
                bestMid = i + win / 2;
            }
        }
        return Math.Clamp(bestMid, sampleRate, samples.Length);
    }

    /// Slices an already-decoded result down to its leading `chars` / `cutSec` without running the
    /// recognizer a second time.
    private static Recognized TrimRecognizedHead(Recognized whole, int chars, double cutSec)
    {
        var text = whole.Text[..Math.Clamp(chars, 0, whole.Text.Length)].Trim();
        string[]? tokens = null;
        float[]? times = null;
        if (whole.Tokens != null && whole.Times != null && whole.Tokens.Length == whole.Times.Length)
        {
            var count = 0;
            while (count < whole.Times.Length && whole.Times[count] <= cutSec) count++;
            tokens = whole.Tokens[..count];
            times = whole.Times[..count];
        }
        return new Recognized(text, whole.Lang, tokens, times, whole.Fixes);
    }

    /// The channel whose words the live line shows, and what the PC said last (its echo comes in on the
    /// microphone a moment later, heard a little differently).
    private Channel? showing;
    private string pcSaid = "";
    private int shownEpoch;

    /// The live line: the channel that started talking keeps it until it goes quiet; then the other's
    /// shows, unless it is only the PC's words coming back through the microphone. Each partial taking
    /// the line as it came, the two versions of one sentence (speakers and their echo) took turns on
    /// screen, a different sentence every moment.
    private void SetPartial(Channel c, string text, string lang, string? translationSource = null)
    {
        lock (partialGate)
        {
            var epoch = c.WorkerEpoch;
            if (!IsRunning || IsPaused || epoch != InputEpoch) return;
            if (shownEpoch != epoch)
            {
                shownEpoch = epoch;
                showing = null;
                pcSaid = "";
            }
            c.Partial = text;
            c.PartialLang = lang;
            c.PartialTranslationSource = translationSource;
            c.PartialEpoch = epoch;
            // What the PC said lately, not only its line now: the microphone hears the speakers a moment
            // late, still on words the PC's line has already handed to the transcript.
            if (c.Index == 0 && text.Length > 0)
            {
                pcSaid = pcSaid.EndsWith(text, StringComparison.Ordinal) ? pcSaid : pcSaid + " " + text;
                // A sentence or two: longer, my own words would share enough letters with it to pass for echo.
                if (pcSaid.Length > 150) pcSaid = pcSaid[^150..];
            }
            // The PC's words back through the microphone are not someone talking: they never hold the line.
            bool Talking(Channel o) => o.PartialEpoch == epoch && o.Partial.Length > 0
                && !(o.Index == 1 && EchoCheck.IsEcho(o.Partial, pcSaid));
            if (showing != null && !channels.Contains(showing)) showing = null;
            var was = showing;
            if (showing == null || !Talking(showing)) showing = Talking(c) ? c : channels.FirstOrDefault(Talking);
            if (showing == null || showing == c || showing != was)
            {
                var shownText = showing?.Partial ?? "";
                var shownLang = showing?.PartialLang ?? "";
                PartialWithEpoch?.Invoke(shownText, shownLang, epoch, UsesSonioxContinuousStream ? showing?.Index : null,
                    showing?.PartialTranslationSource);
                if (!IsPaused && epoch == InputEpoch) Partial?.Invoke(shownText, shownLang);
            }
        }
    }

    /// Live partial refresh runs only when enough speech is buffered, the interval elapsed, and the
    /// worker is near the live edge (<= 250 ms queued). Skipping partials while backlogged lets slower
    /// mobile CPUs drain queued chunks into VAD instead of spiralling into higher latency.
    internal static bool ShouldDecodePartial(TimeSpan elapsed, TimeSpan every, long speechSamples, long queuedSamples, int sampleRate) =>
        elapsed >= every && speechSamples >= sampleRate / 2 && queuedSamples <= sampleRate / 4;

    /// The uncommitted real samples in a pause-flushed VAD segment, excluding any window padding.
    internal static (long Start, float[] Samples) TrimPauseFlush(float[] samples, long start, long consumed, long fed)
    {
        var from = Math.Max(start, consumed);
        var end = Math.Min(start + samples.Length, fed);
        if (end <= from) return (from, []);
        if (from == start && end == start + samples.Length) return (start, samples);
        return (from, samples[(int)(from - start)..(int)(end - start)]);
    }

    private void Run(Channel c, CancellationToken token, bool offline)
    {
        var config = new VadModelConfig();
        config.SileroVad.Model = models.Vad;
        config.SileroVad.Threshold = vadThreshold;
        // 0.4 s of quiet ends a line without chopping English mid-breath or mid-phrase.
        config.SileroVad.MinSilenceDuration = 0.4f;
        config.SileroVad.MinSpeechDuration = 0.25f;
        // Keep Silero's hard ceiling well above maxSpeech so ListenEngine's smart-cut (sentence/clause
        // boundary or acoustic energy valley) runs first instead of Silero blindly slicing mid-word.
        var vadMaxSpeech = Math.Clamp(maxSpeech + 12f, 20f, 30f);
        config.SileroVad.MaxSpeechDuration = vadMaxSpeech;
        config.SileroVad.WindowSize = 512;
        config.SampleRate = Recognizer.SampleRate;
        config.NumThreads = 1;
        config.Provider = "cpu";
        VoiceActivityDetector vad;
        try { vad = new VoiceActivityDetector(config, 60); }
        catch (Exception e)
        {
            Log.Debug($"listen: VAD failed {e.Message}");
            if (IsRunning) Failed?.Invoke(L.T("语音检测模型加载失败"));
            return;
        }

        var rate = Recognizer.SampleRate;
        var history = c.History;
        long fed = 0;
        long intervalStart = 0;
        long speechStart = -1;
        // Silero's own 12 s limit does not hold when there is never a pause (a reverberant room, a
        // video over music): a stretch running past it is handed on here, and what the VAD later
        // hands over up to `consumed` is left out.
        long consumed = 0, runStart = -1;
        var streamDraft = c.Soniox != null ? new SonioxDraftState() : null;
        var lastPartial = Stopwatch.StartNew();
        var partialShown = false;
        string lastPartialText = "";
        // The live line of a long stretch of talk: only its last PartialSeconds are decoded again each
        // time. Sliding that window anywhere cut a word in two and the line read differently every
        // time (another sentence on screen each second); it moves only to a clause end of what was
        // heard last, and the words before it stay as they were.
        long keptTo = -1;
        var kept = "";
        Recognized? lastHeard = null;
        long lastFrom = 0;

        void StartInterval(long nextSample)
        {
            // Pad the last VAD window, but never send padding or samples across the gap to ASR.
            var remainder = (int)((fed - intervalStart) % config.SileroVad.WindowSize);
            if (remainder != 0) vad.AcceptWaveform(new float[config.SileroVad.WindowSize - remainder]);
            vad.Flush();
            while (!vad.IsEmpty())
            {
                var seg = vad.Front();
                var (start, samples) = TrimPauseFlush(seg.Samples, intervalStart + seg.Start, consumed, fed);
                vad.Pop();
                if (samples.Length == 0) continue;
                Finish(c, samples, start, cut: false, token);
                consumed = start + samples.Length;
            }
            vad.Reset();
            if (nextSample > fed)
            {
                c.StartsAfterGap = true;
                if (partialShown) SetPartial(c, "", "");
            }
            intervalStart = consumed = fed = nextSample;
            speechStart = runStart = -1;
            lastPartialText = kept = "";
            keptTo = -1;
            lastHeard = null;
            partialShown = false;
        }

        try
        {
            foreach (var block in c.Queue.GetConsumingEnumerable(token))
            {
                if (block.Samples is not { } chunk)
                {
                    StartInterval(block.StartSample);
                    c.WorkerEpoch++;
                    c.StartsAfterPause = true;
                    lock (partialGate)
                    {
                        // Do not clear a live line another channel has already shown after resuming.
                        if (c.WorkerEpoch == InputEpoch && shownEpoch != c.WorkerEpoch && showing != null && IsRunning)
                        {
                            showing = null;
                            Partial?.Invoke("", "");
                        }
                    }
                    continue;
                }

                c.FileQueueSlots?.Release();
                Interlocked.Add(ref c.QueuedSamples, -chunk.Length);
                if (block.StartSample > fed) StartInterval(block.StartSample);
                Audio?.Invoke(c.Index, chunk);
                history.Append(fed, chunk);
                fed += chunk.Length;
                Interlocked.Exchange(ref c.Fed, fed);
                vad.AcceptWaveform(chunk);

                while (!vad.IsEmpty())
                {
                    var seg = vad.Front();
                    var samples = seg.Samples;
                    long start = intervalStart + seg.Start;
                    vad.Pop();
                    if (start + samples.Length <= consumed + rate / 5) continue;
                    if (start < consumed)
                    {
                        samples = samples[(int)(consumed - start)..];
                        start = consumed;
                    }
                    var cut = samples.Length >= (vadMaxSpeech - 0.5f) * rate;
                    var nextStart = c.Soniox != null && !vad.IsEmpty() ? intervalStart + vad.Front().Start : (long?)null;
                    var said = Finish(c, samples, start, cut, token, nextStart: nextStart);
                    consumed = Math.Max(consumed, start + samples.Length);
                    // The live line continues from where this piece ended.
                    speechStart = vad.IsSpeechDetected() ? start + samples.Length : -1;
                    runStart = speechStart;
                    lastPartialText = "";
                    keptTo = -1;
                    kept = "";
                    lastHeard = null;
                    if (!said && partialShown) SetPartial(c, "", "");
                    partialShown = false;
                }

                var speaking = vad.IsSpeechDetected();
                if (c.Soniox is { } path)
                    lock (inputGate) path.VadIsQuiet = !speaking;
                if (streamDraft != null) RefreshSonioxDraft(c, streamDraft, speaking);

                if (speaking)
                {
                    if (runStart < 0) runStart = Math.Max(Math.Max(consumed, intervalStart), fed - (long)(0.6 * rate));
                    if (fed - runStart >= (long)(maxSpeech * rate))
                    {
                        if (history.Read(runStart, fed) is not { } full) continue;
                        long cutAt;
                        if (!recognizer.IsRemote && CanRedecodeWithTimestamps)
                        {
                            var whole = Decode(full, token);
                            if (FindSmartCut(whole, full.Length, rate) is { } smart)
                            {
                                var head = full[..smart.CutSamples];
                                var headRec = TrimRecognizedHead(whole, smart.Chars, smart.CutSamples / (double)rate);
                                Finish(c, head, runStart, cut: !smart.IsSentence, token, predecoded: headRec);
                                cutAt = runStart + smart.CutSamples;
                            }
                            else
                            {
                                var cutSamples = FindEnergyValley(full, rate);
                                var head = cutSamples < full.Length ? full[..cutSamples] : full;
                                Finish(c, head, runStart, cut: true, token);
                                cutAt = runStart + head.Length;
                            }
                        }
                        else
                        {
                            var cutSamples = FindEnergyValley(full, rate);
                            var head = cutSamples < full.Length ? full[..cutSamples] : full;
                            Finish(c, head, runStart, cut: true, token);
                            cutAt = runStart + head.Length;
                        }
                        consumed = Math.Max(consumed, cutAt);
                        runStart = speechStart = cutAt;
                        lastPartialText = "";
                        keptTo = -1;
                        kept = "";
                        lastHeard = null;
                    }
                }
                else runStart = -1;

                if (!offline && partialEvery > TimeSpan.Zero && !IsPaused && c.WorkerEpoch == InputEpoch && vad.IsSpeechDetected())
                {
                    // Silero needs ~0.3 s of speech to say so: start the live line a little earlier.
                    if (speechStart < 0) speechStart = Math.Max(intervalStart, fed - (long)(0.6 * rate));
                    // Both ends talking at once share the recognizer: refresh half as often.
                    var every = channels.Count > 1 && channels.Any(o => o != c && o.PartialEpoch == c.WorkerEpoch && o.Partial.Length > 0) ? partialEvery * 2 : partialEvery;
                    // The microphone hearing only the PC's words from the speakers: its live line is
                    // never shown, so it looks again seldom and leaves the recognizer to the PC's.
                    if (c.Index == 1 && c.PartialEpoch == c.WorkerEpoch && c.Partial.Length > 0 && EchoCheck.IsEcho(c.Partial, pcSaid)) every = partialEvery * 5;
                    if (ShouldDecodePartial(lastPartial.Elapsed, every, fed - speechStart, Interlocked.Read(ref c.QueuedSamples), rate))
                    {
                        try
                        {
                            var from = Math.Max(speechStart, keptTo);
                            // A clause that ended two seconds ago is done: kept as it reads now, so the words
                            // already read stop changing (decoded again, earlier words came out differently).
                            if (lastHeard != null
                                && KeepUpTo(lastHeard, (fed - 2 * rate - lastFrom) / (double)rate) is { } keep
                                && lastFrom + (long)(keep.Seconds * rate) > from)
                            {
                                kept = HeardText.Clean(Glue(kept, lastHeard.Text[..keep.Chars]));
                                keptTo = from = lastFrom + (long)(keep.Seconds * rate);
                            }
                            // No clause end to move to: slide as before.
                            if (fed - from > (PartialSeconds + 3) * rate)
                            {
                                Log.Debug($"listen: [{c.Index}] live line slid: {(fed - from) / (double)rate:0.0} s since {(keptTo > 0 ? "a clause end" : "it began")}, tokens {(lastHeard?.Tokens?.Length ?? -1)}");
                                from = fed - PartialSeconds * rate;
                            }
                            if (history.Read(from, fed) is not { } slice) continue;
                            var r = Decode(slice, token);
                            if (IsPaused || c.WorkerEpoch != InputEpoch) continue;
                            lastHeard = r;
                            lastFrom = from;
                            var text = HeardText.Clean(Glue(kept, r.Text));
                            // Long enough: commit completed sentences immediately; only fall back to a
                            // comma cut once unbroken speech has run >= 8 s so short English clauses
                            // are not sliced in half mid-sentence.
                            var heardFor = (fed - rate / 2 - from) / (double)rate;
                            var sentence = true;
                            var ending = LongLine(text) ? KeepUpTo(r, heardFor, sentences: true) : null;
                            if (ending == null && LongLine(text) && fed - speechStart >= 8 * rate)
                            {
                                ending = KeepUpTo(r, heardFor);
                                sentence = false;
                            }
                            if (ending is { } end && from + (long)(end.Seconds * rate) - speechStart >= rate)
                            {
                                // Back off 40 ms before the next token's onset so its initial consonant is not clipped.
                                var cutAt = Math.Max(speechStart + rate, from + (long)(end.Seconds * rate) - rate / 25);
                                var rest = HeardText.Clean(r.Text[end.Chars..]);
                                if (history.Read(speechStart, cutAt) is { } cutSlice)
                                    Finish(c, cutSlice, speechStart, cut: !sentence, token);
                                consumed = Math.Max(consumed, cutAt);
                                runStart = speechStart = cutAt;
                                keptTo = -1;
                                kept = "";
                                lastHeard = null;
                                lastPartialText = rest;
                                partialShown = rest.Length > 0;
                                SetPartial(c, rest, rest.Length > 0 ? r.Lang : "");
                                continue;
                            }
                            if (text.Length > 0 && text != lastPartialText)
                            {
                                lastPartialText = text;
                                partialShown = true;
                                SetPartial(c, text, r.Lang);
                            }
                        }
                        finally
                        {
                            // Measure the next refresh interval after decoding finishes so a slow mobile
                            // decode/Finish never immediately triggers another partial on the next chunk.
                            lastPartial.Restart();
                        }
                    }
                }
                else
                {
                    speechStart = -1;
                }
            }
            // Listening stopped: whatever was being said still counts (skip audio already flushed).
            vad.Flush();
            while (!vad.IsEmpty())
            {
                var seg = vad.Front();
                var samples = seg.Samples;
                long start = intervalStart + seg.Start;
                vad.Pop();
                if (start + samples.Length <= consumed + rate / 5) continue;
                if (start < consumed)
                {
                    samples = samples[(int)(consumed - start)..];
                    start = consumed;
                }
                Finish(c, samples, start, false, token);
                consumed = Math.Max(consumed, start + samples.Length);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (UsesSoniox)
            {
                Log.Debug($"listen: soniox worker {c.Index} failed ({e.GetType().Name})");
                if (IsRunning && !token.IsCancellationRequested) OnFailed(L.T("识别出错：") + L.T("Soniox 实时"));
            }
            else
            {
                Log.Debug($"listen: worker {c.Index} failed {e}");
                if (IsRunning && !token.IsCancellationRequested) OnFailed(L.T("识别出错：") + e.Message);
            }
        }
        finally
        {
            vad.Dispose();
        }
    }

    /// Replaces non-finite samples (NaN/Infinity) with silence so a single bad decoder frame
    /// can never poison Silero VAD's recurrent LSTM state for the rest of a recording.
    private static float[] SanitizeChunk(float[] chunk)
    {
        var dirty = false;
        for (var i = 0; i < chunk.Length; i++)
        {
            if (!float.IsFinite(chunk[i])) { dirty = true; break; }
        }
        if (!dirty) return chunk;
        var clean = new float[chunk.Length];
        for (var i = 0; i < chunk.Length; i++)
        {
            var v = chunk[i];
            clean[i] = float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0f;
        }
        return clean;
    }

    private Recognized Decode(float[] samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = recognizer.Recognize(samples);
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// The microphone hearing the speakers: the PC played the same words a moment before, so it is
    /// the far side again, not someone in the room.
    private bool IsEcho(Channel c, long start, int length, string heard, CancellationToken token)
    {
        if (c.Index == 0 || channels.Count < 2 || echoRecognizer == null) return false;
        var pc = channels[0];
        var rate = Recognizer.SampleRate;
        var from = Math.Max(0, start - (long)(EchoCheck.MaxLag * rate));
        var to = start + length + rate / 4;
        // The PC's channel may be behind on its own thread (it decodes too): wait for it, up to 2 s.
        // A finished line on the microphone can wait; a half-heard echo would pass as new words.
        for (var i = 0; i < 40 && IsRunning && !pc.Queue.IsCompleted && Interlocked.Read(ref pc.Fed) < to; i++) Thread.Sleep(50);
        var played = pc.History.Read(from, to, minimum: rate / 2);
        if (played == null || !EchoCheck.Playing(played)) return false;
        var said = HeardText.Clean(echoRecognizer.Recognize(played, token, c.Vocabulary?.Invoke()).Text);
        var overlap = EchoCheck.Overlap(heard, said);
        Log.Debug($"listen: microphone {length / (double)rate:F1} s, {overlap:P0} of its words also played on the PC");
        return EchoCheck.IsEcho(heard, said);
    }

    private bool CanRedecodeWithTimestamps => recognizer.Capabilities.HasFlag(
        SpeechCapabilities.RepeatedDecoding | SpeechCapabilities.WordTimestamps);

    /// Recognizes a stretch of speech, cut where the speaker changes, and hands on each part with
    /// words in it. True when anything was said.
    private bool Finish(Channel c, float[] samples, long start, bool cut, CancellationToken token,
        Recognized? predecoded = null, long? nextStart = null)
    {
        var rate = Recognizer.SampleRate;
        var watch = Stopwatch.StartNew();
        var vocabulary = c.Vocabulary?.Invoke();
        var whole = predecoded;
        if (whole == null && c.Soniox is { } path)
        {
            whole = RecognizeSoniox(c, start, start + samples.Length, nextStart, cut, vocabulary, token, out var useLocal);
            if (whole == null)
            {
                SetSonioxDraft(c, "", "");
                if (useLocal) whole = path.Recognizer.RecognizeLocally(samples, token, vocabulary);
            }
        }
        whole ??= recognizer.Recognize(samples, token, vocabulary);
        IReadOnlyList<int> points = [];
        // Autoregressive Whisper lacks word timestamps and re-decoding sub-splits multiplies latency
        // (and makes 2 s fragments misdetect languages); speaker tagging per utterance and post-meeting redo still apply.
        if (Turns != null && CanRedecodeWithTimestamps && samples.Length >= 2 * TurnFinder.MinSentence * rate)
        {
            try { points = Turns(samples, whole); }
            catch (Exception e) { Log.Debug($"listen: turn split failed {e.Message}"); }
        }
        var edges = new List<int> { 0 };
        edges.AddRange(points);
        edges.Add(samples.Length);
        var said = false;
        for (var k = 0; k + 1 < edges.Count; k++)
        {
            var piece = points.Count == 0 ? samples : samples[edges[k]..edges[k + 1]];
            // One part: the whole decode serves; parts are decoded on their own.
            var r = points.Count == 0 ? whole : recognizer.Recognize(piece, token, vocabulary);
            var text = HeardText.Clean(r.Text);
            var last = k + 2 == edges.Count;
            Log.Debug($"listen: final [{c.Index}] {piece.Length / (double)rate:F1} s audio, {text.Length} chars, {r.Lang}" +
                      (points.Count > 0 ? $", part {k + 1}/{edges.Count - 1} (speaker changed)" : "") +
                      $", {watch.ElapsedMilliseconds} ms{(cut && last ? " (cut)" : "")}");
            if (!text.Any(char.IsLetter)) continue;
            // Each part on its own: one stretch on the microphone can be the speakers' echo and then
            // me answering over it.
            if (IsEcho(c, start + edges[k], piece.Length, text, token))
            {
                Log.Debug($"listen: {piece.Length / (double)rate:F1} s on the microphone is the speakers' echo, left out");
                continue;
            }
            token.ThrowIfCancellationRequested();
            said = true;
            Final?.Invoke(new HeardSegment(text, r.Lang, (start + edges[k]) / (double)rate, (start + edges[k + 1]) / (double)rate,
                cut && last, piece, NewSpeaker: k > 0, Channel: c.Index, Fixes: LineFix.Kept(r.Fixes, text))
                { StartsAfterPause = c.StartsAfterPause, StartsAfterGap = c.StartsAfterGap, InputEpoch = c.WorkerEpoch,
                    ListeningRun = c.ListeningRun });
            c.StartsAfterPause = c.StartsAfterGap = false;
        }
        if (c.Soniox != null) SetSonioxDraft(c, "", "");
        return said;
    }

    public void Dispose() => Stop();
}
