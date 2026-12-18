using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class MeetingStopTests
{
    private sealed class SilentSource : IAudioSource
    {
        public event Action<float[]>? Samples { add { } remove { } }
        public event Action<string>? Failed { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DelayedConfirmationOnlyStopsItsOwnListeningRun(bool resumeSameMeeting)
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
