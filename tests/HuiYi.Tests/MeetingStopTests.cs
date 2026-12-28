using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class MeetingStopTests
{
    private sealed class SilentSource : IAudioSource
    {
        public event Action<float[]>? Samples;
        public event Action<string>? Failed { add { } remove { } }
        public void Push(float[] samples) => Samples?.Invoke(samples);
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    [Fact]
    public async Task ShutdownWaitsForQueuedRecordingArchive()
    {
        var root = Directory.CreateTempSubdirectory("huiyi-archive-stop-").FullName;
        var previousLocal = Paths.Local;
        Paths.Local = root;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var save = new ManualResetEventSlim();
        Task? waitForArchive = null;
        try
        {
            var store = new SessionStore(Path.Combine(root, "sessions"));
            var ai = new AiClient();
            using var listen = new ListenEngine(null!, new ModelStore(Path.Combine(root, "models")));
            var meeting = new MeetingController(new AppSettings { KeepAudio = true }, store, new TranslationService(ai),
                new NotesEngine(ai, store), listen, () => ["zh-CN"])
            {
                ArchiveAudio = (id, paths) =>
                {
                    started.SetResult();
                    save.Wait(TimeSpan.FromSeconds(20));
                    var archive = Path.Combine(store.SessionFolder(id), "audio.wav");
                    File.Copy(paths[0]!, archive);
                    return archive;
                },
            };

            var source = new SilentSource();
            meeting.Start(source);
            var sessionId = Assert.IsType<string>(meeting.SessionId);
            store.Mutate(sessionId, s => s.Lines.Add(new TranscriptLine { Id = "synthetic", Src = "合成测试文本。" }));
            source.Push([0.1f, 0.2f]);
            meeting.Stop();

            // Replacing the controller does not lose the already queued archive.
            waitForArchive = Task.Run(store.WaitRecordingArchives);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<TimeoutException>(() => waitForArchive.WaitAsync(TimeSpan.FromMilliseconds(100)));
            save.Set();
            await waitForArchive.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(store.Get(sessionId)?.HasAudio);
            await meeting.WaitPostProcessAsync();
        }
        finally
        {
            save.Set();
            if (waitForArchive != null) await waitForArchive.WaitAsync(TimeSpan.FromSeconds(10));
            Paths.Local = previousLocal;
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticSpeakerReviewDoesNotOverwriteAnExplicitMerge(bool mergeLive)
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var root = Directory.CreateTempSubdirectory("huiyi-merge-review-").FullName;
        var previousLocal = Paths.Local;
        Paths.Local = root;
        try
        {
            var store = new SessionStore(Path.Combine(root, "sessions"));
            var ai = new AiClient();
            using var listen = new ListenEngine(null!, new ModelStore(Path.Combine(root, "models")));
            var meeting = new MeetingController(new AppSettings(), store, new TranslationService(ai),
                new NotesEngine(ai, store), listen, () => ["zh-CN"]);
            meeting.Redo = (_, _, _) =>
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(15))) return null;
                return new(new() { ["0"] = [new(0, 1, "测试逐字稿。", "zh-CN", 20)] }, 1, 0);
            };
            var source = new SilentSource();
            meeting.Start(source);
            var id = meeting.SessionId!;
            try
            {
                store.Mutate(id, s => s.Lines = Enumerable.Range(0, 4).Select(i => new TranscriptLine
                {
                    Id = i.ToString(), Src = "测试逐字稿。", Voice = i == 0 ? 20 : 10,
                }).ToList());
                source.Push(new float[Recognizer.SampleRate]);
                if (mergeLive)
                {
                    Assert.True(meeting.MergeLiveVoices(id, 20, 10));
                    Assert.False(store.CanUndoVoiceMerge(id));
                }
                meeting.Stop();
                if (!mergeLive)
                {
                    Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
                    Assert.True(store.MergeArchivedVoices(id, 20, 10));
                }
            }
            finally
            {
                release.Set();
                meeting.Stop();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await meeting.WaitPostProcessAsync(timeout.Token);
            }
            Assert.Equal(!mergeLive, started.IsSet);
            Assert.Equal(!mergeLive, store.CanUndoVoiceMerge(id));
            Assert.All(store.Snapshot(id)!.Lines, line => Assert.Equal(10, line.Voice));
        }
        finally
        {
            Paths.Local = previousLocal;
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DelayedConfirmationOnlyStopsItsOwnListeningRun(bool resumeSameMeeting)
    {
        var root = Path.Combine(Path.GetTempPath(), "huiyi-stop-" + Guid.NewGuid());
        var previousLocal = Paths.Local;
        Paths.Local = root;
        try
        {
            var store = new SessionStore(Path.Combine(root, "sessions"));
            var ai = new AiClient();
            using var listen = new ListenEngine(null!, new ModelStore(Path.Combine(root, "models")));
            var meeting = new MeetingController(new AppSettings(), store, new TranslationService(ai),
                new NotesEngine(ai, store), listen, () => ["zh-CN"]);

            meeting.Start(new SilentSource());
            var firstRun = Assert.IsType<object>(meeting.ListeningRun);
            var firstId = Assert.IsType<string>(meeting.SessionId);
            store.Mutate(firstId, s => s.Lines.Add(new TranscriptLine { Id = "synthetic", Src = "合成测试文本。" }));
            meeting.Stop();
            Assert.False(meeting.TryStop(firstRun));
            await listen.StopCompletion.WaitAsync(TimeSpan.FromSeconds(5));

            meeting.Start(new SilentSource(), resumeSameMeeting ? firstId : null);
            try
            {
                var currentId = Assert.IsType<string>(meeting.SessionId);
                Assert.Equal(resumeSameMeeting, currentId == firstId);
                var currentRun = Assert.IsType<object>(meeting.ListeningRun);
                var states = 0;
                meeting.StateChanged += () => states++;
                Assert.False(meeting.TryStop(firstRun));
                Assert.Equal(currentId, meeting.SessionId);
                Assert.Equal(0, states);

                Assert.True(meeting.TryStop(currentRun));
                Assert.False(meeting.IsListening);
                Assert.Equal(1, states);
            }
            finally { meeting.Stop(); }
        }
        finally
        {
            Paths.Local = previousLocal;
            Directory.Delete(root, true);
        }
    }
}
