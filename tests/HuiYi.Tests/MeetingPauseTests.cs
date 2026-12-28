using System.Reflection;
using HuiYi.Audio;
using HuiYi.Speech;
using Xunit;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class MeetingPauseTests
{
    private sealed class PushAudioSource : IAudioSource
    {
        public event Action<float[]>? Samples;
        public event Action<string>? Failed;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public void Push(float[] chunk) => Samples?.Invoke(chunk);
        public void Fail(string msg) => Failed?.Invoke(msg);
    }

    [Theory]
    [InlineData(0, 9215, 9215)]
    [InlineData(8704, 9215, 511)]
    [InlineData(9215, 9215, 0)]
    [InlineData(0, 9216, 9216)]
    public void ListenEngine_PauseFlushKeepsOnlyUncommittedRealSamples(int consumed, int fed, int count)
    {
        // Also check a resumed interval, where VAD starts at zero but the audio clock does not.
        const int intervalStart = 9215;
        var padded = Enumerable.Range(0, 9216).Select(i => (float)i).ToArray();
        var (start, samples) = ListenEngine.TrimPauseFlush(padded, intervalStart, intervalStart + consumed, intervalStart + fed);

        Assert.Equal(intervalStart + consumed, start);
        Assert.Equal(padded.AsSpan(consumed, count).ToArray(), samples);
        Assert.Equal(intervalStart + fed, start + samples.Length);
    }

    [Fact]
    public void MeetingController_PauseBoundaryRejectsLateDraftButKeepsFinalAndStartsNewLine()
    {
        var root = Path.Combine(Path.GetTempPath(), $"huiyi-pause-test-{Guid.NewGuid():N}");
        var previousLocal = Paths.Local;
        var models = new ModelStore();
        Paths.Local = root;
        try
        {
            var store = new SessionStore(root);
            var ai = new AiClient();
            using var listen = new ListenEngine(null!, models);
            var controller = new MeetingController(new AppSettings(), store, new TranslationService(ai),
                new NotesEngine(ai, store), listen, () => ["zh-CN"]);
            MeetingController.Subtitle? shown = null;
            controller.SubtitleChanged += value => shown = value;
            controller.Start(new PushAudioSource());
            try
            {
                var id = controller.SessionId!;
                var onPartial = typeof(MeetingController).GetMethod("OnPartial", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var onFinal = typeof(MeetingController).GetMethod("OnFinal", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var before = listen.InputEpoch;
                controller.SetPaused(true);
                onPartial.Invoke(controller, ["late draft", "en", before, null, null]);
                Assert.Empty(shown!.Partial);

                controller.SetPaused(false);
                var after = listen.InputEpoch;
                onPartial.Invoke(controller, ["resumed draft", "en", after, null, null]);
                onPartial.Invoke(controller, ["late draft", "en", before, null, null]);
                Assert.Equal("resumed draft", shown!.Partial);

                onFinal.Invoke(controller, [new HeardSegment("before pause", "en", 0, 1, false) { InputEpoch = before, ListeningRun = controller.ListeningRun }]);
                Assert.Equal("before pause", Assert.Single(store.Get(id)!.Lines).Src);
                Assert.Equal("resumed draft", shown!.Partial);

                // With zero audio-clock gap these short segments would otherwise join.
                onFinal.Invoke(controller, [new HeardSegment("after resume", "en", 1, 2, false)
                    { StartsAfterPause = true, InputEpoch = after, ListeningRun = controller.ListeningRun }]);
                Assert.Equal(new[] { "before pause", "after resume" }, store.Get(id)!.Lines.Select(line => line.Src));
            }
            finally { controller.Stop(); }
        }
        finally
        {
            Paths.Local = previousLocal;
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MeetingController_PauseFreezesElapsedAndResumesCleanly()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"huiyi-pause-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var models = new ModelStore();
        var prevRoaming = Paths.Roaming;
        var prevLocal = Paths.Local;
        Paths.Roaming = Paths.Local = tempRoot;
        try
        {
            var settings = new AppSettings();
            var store = new SessionStore();
            var ai = new AiClient();
            var translator = new TranslationService(ai);
            var notes = new NotesEngine(ai, store);
            using var listen = new ListenEngine(null!, models);
            var controller = new MeetingController(settings, store, translator, notes, listen, () => ["zh-CN"]);

            var stateChanges = 0;
            controller.StateChanged += () => stateChanges++;

            var src = new PushAudioSource();
            controller.Start(src);
            Assert.True(controller.IsListening);
            Assert.False(controller.IsPaused);

            Thread.Sleep(120);
            controller.SetPaused(true);
            Assert.True(controller.IsPaused);
            Assert.True(listen.IsPaused);
            var pausedElapsed = controller.ElapsedSeconds;
            Assert.True(pausedElapsed > 0.05);

            // ElapsedSeconds must remain frozen while paused, and pushed samples must not advance FedSeconds.
            var fedBefore = listen.FedSeconds;
            src.Push(new float[1600]);
            Thread.Sleep(220);
            Assert.Equal(pausedElapsed, controller.ElapsedSeconds, precision: 3);
            Assert.Equal(fedBefore, listen.FedSeconds, precision: 3);

            // Resume should continue from pausedElapsed without counting the 220 ms pause interval.
            controller.SetPaused(false);
            Assert.False(controller.IsPaused);
            Assert.False(listen.IsPaused);
            Thread.Sleep(80);
            var resumedElapsed = controller.ElapsedSeconds;
            Assert.True(resumedElapsed >= pausedElapsed + 0.04);
            Assert.True(resumedElapsed < pausedElapsed + 0.25);

            // Stopping while paused must reset pause state cleanly without hanging.
            controller.SetPaused(true);
            Assert.True(controller.IsPaused);
            controller.Stop();
            Assert.False(controller.IsListening);
            Assert.False(controller.IsPaused);
            Assert.False(listen.IsPaused);
            Assert.True(stateChanges >= 4);
        }
        finally
        {
            Paths.Roaming = prevRoaming;
            Paths.Local = prevLocal;
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
