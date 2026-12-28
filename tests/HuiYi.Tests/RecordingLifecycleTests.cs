using System.Reflection;
using HuiYi.Audio;
using HuiYi.Speech;
using Xunit.Abstractions;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class RecordingLifecycleTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private const int Block = 160;

    [Fact]
    public void EchoHistoryKeepsValidWindowsOnBothSidesOfLossAndRejectsOverwrittenSamples()
    {
        var history = new RecognitionHistory(12);
        history.Append(0, [0, 1, 2, 3, 4]);
        history.Append(7, [7, 8, 9]);
        Assert.Equal(new float[] { 2, 3, 4 }, history.Read(2, 5));
        Assert.Equal(new float[] { 7, 8, 9 }, history.Read(7, 12));
        Assert.Null(history.Read(4, 8));
        Assert.Null(history.Read(5, 7));
        history.Append(10, [10, 11, 12, 13, 14, 15, 16]);
        Assert.Null(history.Read(0, 5));
        Assert.Equal(new float[] { 7, 8, 9, 10, 11, 12 }, history.Read(7, 13));
        Assert.Null(history.Read(6, 8));
    }

    [Fact]
    public async Task FailedStartClosesTheSinkAndAllowsNewAndResumedRunsToStartAgain()
    {
        using var fixture = new Fixture();
        var error = new IOException("capture start failed");
        var fail = new PushSource(source => { source.Push(Tag(1)); throw error; });
        Assert.Same(error, Assert.Throws<IOException>(() => fixture.Meeting.Start(fail)));
        await fixture.Store.WaitRecordingSavesAsync().WaitAsync(Deadline);
        await fixture.Engine.StopCompletion.WaitAsync(Deadline);
        Assert.True(fail.Closed && Assert.Single(fixture.Sinks).Closed);
        Assert.Null(fixture.Meeting.ListeningRun);
        Assert.Null(fixture.Store.LiveId);
        Assert.Empty(fixture.Store.All);
        var missing = new PushSource();
        Assert.Throws<ArgumentException>(() => fixture.Meeting.Start(missing, resumeSessionId: "missing"));
        Assert.Equal(1, missing.DisposeCount);
        var primary = new PushSource(source => source.Fail("primary unavailable"));
        Assert.Throws<IOException>(() => fixture.Meeting.Start(primary));
        await fixture.Engine.StopCompletion.WaitAsync(Deadline);
        Assert.Equal(1, primary.DisposeCount);
        Assert.Null(fixture.Store.LiveId);

        fixture.Meeting.Start(new BothEnds(new PushSource(), new PushSource(source => source.Fail("optional mic unavailable"))));
        var id = fixture.Meeting.SessionId!;
        Publish(fixture.Meeting, new HeardSegment("first line", "en", 1, 2, false));
        fixture.Meeting.Stop();
        await fixture.Engine.StopCompletion.WaitAsync(Deadline);
        var saved = fixture.Store.Snapshot(id)!;
        Assert.Same(error, Assert.Throws<IOException>(() => fixture.Meeting.Start(new PushSource(_ => throw error), resumeSessionId: id)));
        await fixture.Engine.StopCompletion.WaitAsync(Deadline);
        Assert.Null(fixture.Store.LiveId);
        Assert.Equal(saved.EndedAt, fixture.Store.Get(id)!.EndedAt);
        Assert.Equal("first line", Assert.Single(fixture.Store.Get(id)!.Lines).Src);
        fixture.Meeting.Start(new PushSource(), resumeSessionId: id);
        Assert.Equal(id, fixture.Meeting.SessionId);
        fixture.Meeting.Stop();
        await fixture.Store.WaitRecordingSavesAsync().WaitAsync(Deadline);
    }

    [RecordingVadFact]
    public async Task StopAndExitSaveTheArchiveWithoutWaitingForTheBlockedRecognizer()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var block = 0;
        using var fixture = new Fixture(onRecognize: () =>
        {
            if (Interlocked.Exchange(ref block, 0) == 1)
            {
                entered.Set();
                release.Wait();
            }
        }, redoSpeakers: true, realWav: true);
        fixture.Meeting.ArchiveAudio = (id, tracks) => fixture.Store.WriteRecordingArchive(id, tracks, (folder, inputs) =>
        {
            var wav = Path.Combine(folder, "audio.wav");
            return AudioArchive.MixWavsToMonoPcm16(inputs, wav) ? wav : null;
        });
        var redoCalls = 0;
        fixture.Meeting.Redo = (_, _, _) => { Interlocked.Increment(ref redoCalls); return null; };
        var frames = new System.Collections.Concurrent.ConcurrentQueue<MeetingController.Subtitle>();
        fixture.Meeting.SubtitleChanged += frames.Enqueue;
        var pc = new PushSource();
        fixture.Meeting.Start(pc);
        var id = fixture.Meeting.SessionId!;
        var oldWorker = fixture.Engine.Completion;
        void Speech(PushSource src, bool flush)
        {
            var wave = NumericVowels();
            for (var start = 0; start < 32000; start += Block) src.Push(wave.AsSpan(start, Block).ToArray());
            if (flush) for (var i = 0; i < 130; i++) src.Push(new float[Block]);
        }
        try
        {
            Speech(pc, flush: true);
            Assert.True(SpinWait.SpinUntil(() => frames.Any(f => !f.Ended), Deadline));
            var first = frames.First(f => !f.Ended);
            Assert.True(fixture.Meeting.AcceptsSubtitle(first));
            fixture.Store.Mutate(id, s =>
            {
                for (var i = 0; i < 3; i++) s.Lines.Add(new TranscriptLine { Speaker = "them", Src = $"existing line {i}" });
            });
            var savedLines = fixture.Store.Snapshot(id)!.Lines.Count;
            Volatile.Write(ref block, 1);
            Speech(pc, flush: true);
            Assert.True(entered.Wait(Deadline));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            fixture.Meeting.Stop();
            output.WriteLine($"Stop with blocked worker: {timer.ElapsedMilliseconds} ms");
            Assert.InRange(timer.ElapsedMilliseconds, 0, 1000);
            Assert.False(oldWorker.IsCompleted);
            fixture.Meeting.Stop(); // idempotent while the worker is still blocked
            await fixture.Store.WaitRecordingSavesAsync().WaitAsync(TimeSpan.FromSeconds(2));
            var archive = Assert.IsType<string>(AudioArchive.FindAudioFile(fixture.Store.SessionFolder(id)));
            using (var replay = new RecordingReader(archive)) Assert.Equal(6.6, replay.Seconds, precision: 3);
            fixture.Store.DiscardRedoTracks();
            await fixture.Meeting.WaitPostProcessAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(fixture.Meeting.IsRedoing);
            Assert.Equal(0, Volatile.Read(ref redoCalls));
            Assert.False(oldWorker.IsCompleted);
            Assert.True(fixture.Meeting.IsStopping);
            var premature = new PushSource();
            Assert.False(fixture.Meeting.TryStart(premature, resumeSessionId: id));
            Assert.True(premature.Closed);
            release.Set();
            await fixture.Engine.StopCompletion.WaitAsync(Deadline);
            Assert.True(pc.Closed && oldWorker.IsCompletedSuccessfully);
            var clear = frames.Last(f => f.Ended);
            Assert.True(fixture.Meeting.AcceptsSubtitle(clear));
            var next = new PushSource();
            fixture.Meeting.Start(next, resumeSessionId: id);
            Assert.False(fixture.Meeting.AcceptsSubtitle(first));
            Assert.False(fixture.Meeting.AcceptsSubtitle(clear));
            Speech(next, flush: false);
            fixture.Meeting.Stop();
            await fixture.Engine.StopCompletion.WaitAsync(Deadline);
            Assert.Equal(savedLines + 1, fixture.Store.Snapshot(id)!.Lines.Count); // The normal tail of the new run was committed.
            Assert.False(fixture.Meeting.AcceptsSubtitle(clear));
            await oldWorker.WaitAsync(Deadline);
            Assert.Equal(savedLines + 1, fixture.Store.Snapshot(id)!.Lines.Count);
        }
        finally { release.Set(); fixture.Meeting.Stop(); await oldWorker.WaitAsync(Deadline); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveCompletionWaitsForClosedSinkAndArchiveFailureIsReported(bool throws)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var fixture = new Fixture(withTrackPath: true);
        var errors = new List<string>();
        fixture.Meeting.Error += errors.Add;
        fixture.Meeting.ArchiveAudio = (_, _) =>
        {
            Assert.True(Assert.Single(fixture.Sinks).Closed);
            entered.Set();
            release.Wait();
            if (throws) throw new IOException("archive refused output");
            return null;
        };
        var source = new PushSource();
        fixture.Meeting.Start(source);
        var id = fixture.Meeting.SessionId!;
        source.Push(Tag(1));
        Publish(fixture.Meeting, new HeardSegment("recorded", "en", 0, 0.01, false));
        fixture.Meeting.Stop();
        try
        {
            Assert.True(entered.Wait(Deadline));
            var wait = fixture.Store.WaitRecordingSavesAsync();
            Assert.False(wait.IsCompleted);
            release.Set();
            await wait.WaitAsync(Deadline);
            Assert.Single(errors);
            Assert.False(fixture.Store.Get(id)!.HasAudio);
        }
        finally { release.Set(); }
    }

    [RecordingVadFact]
    public async Task MeetingPersistsOriginalTimeAcrossRecognitionLossWhileSinkKeepsEveryBlock()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var fixture = new Fixture();
        var source = new PushSource();
        var passedToRecognition = 0;
        fixture.Engine.Audio += (_, _) =>
        {
            if (Interlocked.Increment(ref passedToRecognition) == 1) { entered.Set(); release.Wait(Deadline); }
        };
        const int VoicedFrom = 1801, FirstLost = 2001, ResumeAt = 2301, VoicedEnd = 2501, Last = 2600;
        var waveform = NumericVowels();
        var finals = new List<HeardSegment>();
        fixture.Engine.Final += finals.Add;
        void Push(int seq)
        {
            var chunk = seq >= VoicedFrom && seq < VoicedEnd
                ? waveform.AsSpan((seq - VoicedFrom) * Block, Block).ToArray() : new float[Block];
            chunk[^1] = (seq + 1) / 16_777_216f;
            source.Push(chunk);
        }
        fixture.Meeting.Start(source);
        var id = fixture.Meeting.SessionId!;
        try
        {
            Push(0);
            Assert.True(entered.Wait(Deadline));
            for (var i = 1; i < ResumeAt; i++) Push(i);
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref passedToRecognition) == FirstLost, Deadline));
            for (var i = ResumeAt; i <= Last; i++) Push(i);
            fixture.Engine.CompleteInput();
            await fixture.Engine.Completion.WaitAsync(Deadline);
        }
        finally { release.Set(); fixture.Meeting.Stop(); }
        await fixture.Store.WaitRecordingSavesAsync().WaitAsync(Deadline);
        var recorded = Assert.Single(fixture.Sinks);
        Assert.Equal(Enumerable.Range(0, Last + 1), recorded.Blocks.Select(b => (int)(b[^1] * 16_777_216f) - 1));
        var saved = new SessionStore(Path.Combine(fixture.Root, "sessions")).Snapshot(id)!.Lines;
        Assert.Equal(2, saved.Count);
        Assert.True(finals[1].StartsAfterGap);
        Assert.InRange(saved[0].T, 17.66, 18.36);
        Assert.InRange(saved[0].End!.Value, 19.66, 20.01);
        Assert.InRange(saved[1].T, 23.01, 23.36);
        Assert.InRange(saved[1].End!.Value, 24.66, 25.51);
        Assert.Equal(finals.Select(f => (Math.Round(f.Start, 2), Math.Round(f.End, 2))), saved.Select(l => (l.T, l.End!.Value)));
        output.WriteLine($"session.json T/End: {saved[0].T:F2}/{saved[0].End:F2} s and {saved[1].T:F2}/{saved[1].End:F2} s; " +
            $"recorded {recorded.Blocks.Count} numbered blocks without gaps; recognition omitted {ResumeAt - FirstLost} blocks.");
    }

    private static void Publish(MeetingController meeting, HeardSegment seg) =>
        typeof(MeetingController).GetMethod("OnFinal", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(meeting, [seg with { ListeningRun = meeting.ListeningRun }]);

    private static float[] Tag(int seq) { var samples = new float[Block]; samples[^1] = (seq + 1) / 16_777_216f; return samples; }

    private static float[] NumericVowels()
    {
        var data = new float[7 * 16_000];
        var noise = new Random(7);
        for (var i = 0; i < data.Length; i++)
        {
            var t = i / 16_000.0;
            var envelope = 0.5 + 0.5 * Math.Sin(2 * Math.PI * 4 * t);
            data[i] = (float)(0.3 * envelope * (Math.Sin(2 * Math.PI * 130 * t)
                + 0.5 * Math.Sin(2 * Math.PI * 260 * t) + 0.3 * Math.Sin(2 * Math.PI * 390 * t))
                + (noise.NextDouble() - 0.5) * 0.02);
        }
        return data;
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("huiyi-recording-test-").FullName;
        public SessionStore Store { get; }
        public ListenEngine Engine { get; }
        public MeetingController Meeting { get; }
        public List<MemorySink> Sinks { get; } = [];
        private readonly string previousLocal = Paths.Local;
        private readonly NumericRecognizer recognizer;

        public Fixture(Action? onRecognize = null, bool withTrackPath = false, bool redoSpeakers = false, bool realWav = false)
        {
            Paths.Local = Root;
            Store = new SessionStore(Path.Combine(Root, "sessions"));
            recognizer = new NumericRecognizer(onRecognize);
            Engine = new ListenEngine(recognizer, RecordingVadFact.Models(Path.Combine(Root, "models")), partialEvery: TimeSpan.Zero);
            var settings = new AppSettings { KeepAudio = true, SpeakerVoices = redoSpeakers, RedoSpeakers = redoSpeakers, TranslationOn = false, Target = "auto" };
            var ai = new AiClient();
            Meeting = new MeetingController(settings, Store, new TranslationService(ai), new NotesEngine(ai, Store), Engine,
                () => ["en"])
            {
                ArchiveAudio = (_, _) => null,
                RecordingSinkFactory = realWav ? null : id =>
                {
                    var sink = new MemorySink(withTrackPath ? Path.Combine(Root, id + ".track") : null);
                    Sinks.Add(sink);
                    return sink;
                },
            };
        }
        public void Dispose()
        {
            Meeting.Stop();
            Store.WaitRecordingSavesAsync().GetAwaiter().GetResult();
            Engine.Dispose();
            Engine.StopCompletion.WaitAsync(Deadline).GetAwaiter().GetResult();
            recognizer.Dispose();
            Paths.Local = previousLocal;
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class MemorySink(string? path) : MeetingController.IRecordingSink
    {
        public string?[] Paths { get; } = [path, null];
        public bool Closed { get; private set; }
        public List<float[]> Blocks { get; } = [];
        public void Write(int channel, float[] samples) => Blocks.Add(samples);
        public void Dispose() => Closed = true;
    }

    private sealed class PushSource(Action<PushSource>? onStart = null) : IAudioSource
    {
        public event Action<float[]>? Samples;
        public event Action<string>? Failed;
        public int DisposeCount { get; private set; }
        public bool Closed => DisposeCount > 0;
        public void Start() => onStart?.Invoke(this);
        public void Stop() { }
        public void Dispose() => DisposeCount++;
        public void Push(float[] samples) => Samples?.Invoke(samples);
        public void Fail(string message) => Failed?.Invoke(message);
    }

    private sealed class NumericRecognizer(Action? onRecognize) : ISpeechRecognizer
    {
        public AsrModel Model => AsrModel.SenseVoice;
        public bool IsRemote => false;
        public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }
        public Recognized Recognize(float[] samples)
        {
            onRecognize?.Invoke();
            return new("recognition result", "en");
        }
        public void Dispose() { }
    }
}
