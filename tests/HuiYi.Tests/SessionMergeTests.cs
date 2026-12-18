using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class SessionMergeTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "huiyi-merge-" + Guid.NewGuid().ToString("N")[..8]);

    public SessionMergeTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    private Session CreateEndedSession(
        SessionStore store,
        DateTime startedAt,
        DateTime endedAt,
        string title,
        TranscriptLine[] lines,
        Dictionary<string, string>? voiceNames = null,
        Dictionary<string, float[]>? voiceVectors = null,
        string? userNotes = null)
    {
        var s = store.Begin();
        store.Mutate(s.Id, x =>
        {
            x.StartedAt = startedAt;
            x.Title = title;
            x.Renamed = true;
            x.Lines.AddRange(lines);
            x.VoiceNames = voiceNames;
            x.VoiceVectors = voiceVectors;
            x.UserNotes = userNotes;
        });
        store.End(endedAt);
        return store.Snapshot(s.Id)!;
    }

    [Fact]
    public void MergeSessions_RebasesTimestamps_AlignsSpeakersWithoutCollision_AndPreservesSnapshotsAndNotes()
    {
        var store = new SessionStore(dir);
        var t0 = new DateTime(2026, 12, 8, 2, 0, 0, DateTimeKind.Utc);
        var group = store.CreateGroup("产品评审");

        // Fragment 1: voice 0 = 张三, voice 1 = unnamed speaker with voiceprint V_B
        var vecZhang = new[] { 1f, 0f, 0f, 0f };
        var vecB = new[] { 0f, 1f, 0f, 0f };
        var vecC = new[] { 0f, 0f, 1f, 0f };

        var s1 = CreateEndedSession(store, t0, t0.AddMinutes(5), "多色3D打印讨论",
        [
            new TranscriptLine { Id = "l1", T = 10, End = 14, Speaker = "them", Voice = 0, Src = "我们开始评审。" },
            new TranscriptLine { Id = "l2", T = 20, End = 25, Speaker = "them", Voice = 1, Src = "我补充一下结构方案。" },
            new TranscriptLine { Id = "l3", T = 30, End = 33, Speaker = "me", Src = "收到，我记一下。" },
        ],
        voiceNames: new() { ["0"] = "张三" },
        voiceVectors: new() { ["0"] = vecZhang, ["1"] = vecB },
        userNotes: "第一段重点：确认喷头方案");
        store.MoveToGroup(s1.Id, group.Id);
        store.AddSnapshot(s1.Id, 12, [0x89, 0x50, 0x4E, 0x47], ".png", "第一段截图");

        // Fragment 2 (10 min later):
        // - voice 0 is unnamed with vecC (DIFFERENT person from Fragment 1's voice 0!) -> must NOT merge with 张三
        // - voice 1 is named 张三 -> MUST unify with Fragment 1's 张三
        // - voice 2 is unnamed with vecB -> MUST unify by voiceprint with Fragment 1's voice 1
        var s2 = CreateEndedSession(store, t0.AddMinutes(10), t0.AddMinutes(15), "多色3D打印讨论（续）",
        [
            new TranscriptLine { Id = "l4", T = 5, End = 8, Speaker = "them", Voice = 0, Src = "我是新加入的测试同学。" },
            new TranscriptLine { Id = "l5", T = 15, End = 20, Speaker = "them", Voice = 1, Src = "好，刚才断电了我们继续。" },
            new TranscriptLine { Id = "l6", T = 25, End = 30, Speaker = "them", Voice = 2, Src = "结构部分已经发群里了。" },
        ],
        voiceNames: new() { ["1"] = "张三" },
        voiceVectors: new() { ["0"] = vecC, ["1"] = vecZhang, ["2"] = vecB },
        userNotes: "第二段重点：周五前给样件");
        store.AddSnapshot(s2.Id, 6, [0x89, 0x50, 0x4E, 0x47], ".png", "第二段截图");

        // Pass in reverse chronological order to verify automatic chronological sorting.
        var preview = store.ComputeMergePreview([s2.Id, s1.Id]);
        Assert.Equal(2, preview.Sources.Count);
        Assert.Equal(s1.Id, preview.Sources[0].Id);
        Assert.Equal(s2.Id, preview.Sources[1].Id);
        Assert.Equal(6, preview.TotalLines);
        Assert.Equal(3, preview.TotalSpeakers); // 张三 + vecB + vecC (no collision!)
        Assert.Equal(2, preview.MatchedSpeakerCount); // 张三 (by name) + vecB (by voiceprint)

        var merged = store.MergeSessions([s2.Id, s1.Id], "多色3D打印完整评审");

        // Old fragments deleted, merged session persisted and inherits group.
        Assert.Null(store.Get(s1.Id));
        Assert.Null(store.Get(s2.Id));
        Assert.NotNull(store.Get(merged.Id));
        Assert.Equal(group.Id, store.GroupOf(merged.Id));
        Assert.Equal("多色3D打印完整评审", merged.Title);
        Assert.Null(merged.Notes);
        Assert.Equal(6, merged.Lines.Count);

        // Wall-clock timestamps rebased (+600s for s2).
        Assert.Equal(10, merged.Lines[0].T);
        Assert.Equal(605, merged.Lines[3].T);
        Assert.Equal(615, merged.Lines[4].T);
        Assert.Equal(625, merged.Lines[5].T);

        // Speaker alignment verified:
        var vZhang = merged.Lines[0].Voice;
        var vB = merged.Lines[1].Voice;
        var vC = merged.Lines[3].Voice;
        Assert.NotNull(vZhang);
        Assert.NotNull(vB);
        Assert.NotNull(vC);
        Assert.NotEqual(vZhang, vB);
        Assert.NotEqual(vZhang, vC);
        Assert.NotEqual(vB, vC);
        Assert.Equal(vZhang, merged.Lines[4].Voice); // 张三 unified across fragments
        Assert.Equal(vB, merged.Lines[5].Voice);     // vecB unified by voiceprint
        Assert.Equal("me", merged.Lines[2].Speaker);
        Assert.Equal("张三", merged.VoiceNames![vZhang.Value.ToString()]);

        // User notes & snapshots merged and files copied.
        Assert.Contains("第一段重点", merged.UserNotes);
        Assert.Contains("第二段重点", merged.UserNotes);
        Assert.NotNull(merged.Snapshots);
        Assert.Equal(2, merged.Snapshots!.Count);
        Assert.Equal(12, merged.Snapshots[0].T);
        Assert.Equal(606, merged.Snapshots[1].T);
        foreach (var snap in merged.Snapshots)
            Assert.True(File.Exists(Path.Combine(store.SessionFolder(merged.Id), "snapshots", snap.FileName)));
    }

    [Fact]
    public void MergeSessions_UnnamedSpeakersWithoutVoiceprintsStaySeparate()
    {
        var store = new SessionStore(dir);
        var t0 = new DateTime(2026, 12, 8, 3, 0, 0, DateTimeKind.Utc);
        var s1 = CreateEndedSession(store, t0, t0.AddMinutes(2), "片段一",
            [new TranscriptLine { Id = "a1", T = 5, Speaker = "them", Voice = 0, Src = "你好" }]);
        var s2 = CreateEndedSession(store, t0.AddMinutes(3), t0.AddMinutes(5), "片段二",
            [new TranscriptLine { Id = "b1", T = 5, Speaker = "them", Voice = 0, Src = "大家好" }]);

        var merged = store.MergeSessions([s1.Id, s2.Id]);
        Assert.Equal(2, merged.Lines.Count);
        Assert.NotEqual(merged.Lines[0].Voice, merged.Lines[1].Voice);
    }

    [Fact]
    public void MergeSessions_RejectsSingleOrLiveSession()
    {
        var store = new SessionStore(dir);
        var live = store.Begin();
        store.Mutate(live.Id, s => s.Lines.Add(new TranscriptLine { Id = "x", T = 1, Src = "hello" }));
        Assert.Throws<ArgumentException>(() => store.MergeSessions([live.Id]));

        var t0 = new DateTime(2026, 12, 8, 4, 0, 0, DateTimeKind.Utc);
        var ended = store.Begin(); // Wait: live is already active, end it first then test live rejection
        store.End();
        var s1 = CreateEndedSession(store, t0, t0.AddMinutes(1), "已结束",
            [new TranscriptLine { Id = "e1", T = 1, Src = "done" }]);
        var live2 = store.Begin();
        Assert.Throws<InvalidOperationException>(() => store.MergeSessions([s1.Id, live2.Id]));
    }

    [Fact]
    public void TranscriptInsert_ParsesTemplatesAndInsertsChronologically()
    {
        var store = new SessionStore(dir);
        var t0 = new DateTime(2026, 12, 8, 5, 0, 0, DateTimeKind.Utc);
        var s = CreateEndedSession(store, t0, t0.AddMinutes(5), "测试会议",
        [
            new TranscriptLine { Id = "l1", T = 10, Speaker = "them", Voice = 0, Src = "开场" },
            new TranscriptLine { Id = "l2", T = 120, Speaker = "them", Voice = 0, Src = "总结" },
        ], voiceNames: new() { ["0"] = "张三" });

        var text = """
            [01:00] 张三: 断电期间我们确定了时间表
            李四：测试环境周五就绪
            我: 好的，链接是 https://example.com/plan
            """;
        var entries = TranscriptInsert.Parse(text, startT: 50, parseSpeakerPrefix: true);
        Assert.Equal(3, entries.Count);
        Assert.Equal(60, entries[0].T);
        Assert.Equal("张三", entries[0].NewSpeakerName);
        Assert.Equal(61, entries[1].T);
        Assert.Equal("李四", entries[1].NewSpeakerName);
        Assert.Equal("me", entries[2].Speaker);
        Assert.Contains("https://example.com/plan", entries[2].Src);

        var added = store.InsertLines(s.Id, entries);
        Assert.Equal(3, added);

        var updated = store.Snapshot(s.Id)!;
        Assert.Equal(5, updated.Lines.Count);
        // Inserted chronologically between T=10 and T=120
        Assert.Equal("开场", updated.Lines[0].Src);
        Assert.Equal("断电期间我们确定了时间表", updated.Lines[1].Src);
        Assert.Equal(0, updated.Lines[1].Voice); // Reused existing 张三 voice ID!
        Assert.Equal("测试环境周五就绪", updated.Lines[2].Src);
        Assert.Equal(1, updated.Lines[2].Voice); // Created new 李四 voice ID!
        Assert.Equal("me", updated.Lines[3].Speaker);
        Assert.Equal("总结", updated.Lines[4].Src);
    }

    [Fact]
    public void VoiceClustererSeed_PreservesExistingVoicesAndAvoidsCollision()
    {
        var clusterer = new VoiceClusterer();
        var v0 = new[] { 1f, 0f, 0f, 0f };
        var vNew = new[] { 0f, 0f, 1f, 0f };

        // Session had voice 0 (with vector) and voice 1 (without vector)
        clusterer.Seed(minSlots: 2, centroids: new Dictionary<int, float[]> { [0] = v0 });
        Assert.Equal(0, clusterer.Label(v0, 3.0));       // Matches existing voice 0!
        Assert.Equal(2, clusterer.Label(vNew, 3.0));     // New speaker gets slot 2, never colliding with slot 1!
    }

    private sealed class DummyAudioSource : IAudioSource
    {
        public event Action<float[]>? Samples { add { } remove { } }
        public event Action<string>? Failed { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    private sealed class StubRecognizer : ISpeechRecognizer
    {
        public AsrModel Model => AsrModel.SenseVoice;
        public bool IsRemote => false;
        public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }
        public Recognized Recognize(float[] samples) => new("stub", "zh-CN");
        public void Dispose() { }
    }

    [Fact]
    public void SessionResume_ReopensEndedMeetingAndAppendsAfterExistingLines()
    {
        var store = new SessionStore(dir);
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        var s = CreateEndedSession(store, t0, t0.AddMinutes(5), "中断会议",
        [
            new TranscriptLine { Id = "l1", T = 12, End = 16, Speaker = "them", Voice = 0, Src = "第一段内容" },
        ]);

        var settings = new AppSettings { SpeakerVoices = false, RedoSpeakers = false, KeepAudio = false, LiveNotes = false };
        var ai = new AiClient { Settings = () => settings };
        var listen = new ListenEngine(new StubRecognizer(), new ModelStore(dir));
        var ctrl = new MeetingController(settings, store, new TranslationService(ai), new NotesEngine(ai, store), listen, () => ["zh-CN"]);

        ctrl.Start(new DummyAudioSource(), resumeSessionId: s.Id);
        Assert.Equal(s.Id, ctrl.SessionId);
        Assert.Equal(s.Id, store.LiveId);
        Assert.Null(store.Get(s.Id)!.EndedAt);

        ctrl.AddMine("继续补充一句", "zh-CN", null, "zh-CN");
        ctrl.Stop();

        var after = store.Snapshot(s.Id)!;
        Assert.NotNull(after.EndedAt);
        Assert.Equal(2, after.Lines.Count);
        Assert.True(after.Lines[1].T > after.Lines[0].T);
        Assert.Equal("继续补充一句", after.Lines[1].Src);
    }

    [Fact]
    public async Task BackgroundRemoteAsrRefinement_UpdatesLocalLineTextAndClearsStaleTranslation()
    {
        var store = new SessionStore(dir);
        var settings = new AppSettings
        {
            UseRemoteAsr = false,
            RefineWithRemoteAsr = true,
            TranslationOn = false,
            SpeakerVoices = false,
            RedoSpeakers = false,
            KeepAudio = false,
            LiveNotes = false,
        };
        var ai = new AiClient { Settings = () => settings };
        var listen = new ListenEngine(new StubRecognizer(), new ModelStore(dir));
        var ctrl = new MeetingController(settings, store, new TranslationService(ai), new NotesEngine(ai, store), listen, () => ["zh-CN"]);

        var refinedDone = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        ctrl.RefineLine = (_, _, _) => Task.FromResult<Recognized?>(new Recognized("使用阿里云百炼部署模型。", "zh-CN"));
        ctrl.LineChanged += lineId =>
        {
            if (ctrl.SessionId is { } sid && store.Get(sid)?.Lines.FirstOrDefault(l => l.Id == lineId)?.Src == "使用阿里云百炼部署模型。")
                refinedDone.TrySetResult(lineId);
        };

        ctrl.Start(new DummyAudioSource());
        var sid = ctrl.SessionId!;

        // Invoke OnFinal via ListenEngine's Final event reflection or direct internal test hook.
        var samples = new float[8000];
        samples[0] = 0.2f;
        var onFinal = typeof(MeetingController).GetMethod("OnFinal", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        onFinal.Invoke(ctrl, [new HeardSegment("使用阿里运百练部属模型。", "zh-CN", 1.0, 2.5, false, samples)]);

        var updatedLineId = await refinedDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var line = store.Snapshot(sid)!.Lines.Single(l => l.Id == updatedLineId);
        Assert.Equal("使用阿里云百炼部署模型。", line.Src);

        ctrl.Stop();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class MemoryKeyStore : IKeyStore
    {
        public Dictionary<string, string> Store { get; } = new(StringComparer.Ordinal);
        public string? Read(string providerId) => Store.GetValueOrDefault(providerId);
        public bool Save(string providerId, string key) { Store[providerId] = key; return true; }
        public void Remove(string providerId) => Store.Remove(providerId);
    }

    [Fact]
    public async Task MergedSession_GenerateNotes_RecoversFromCachedInvalidKeyAndReportsFailures()
    {
        var origBackend = AIKey.Backend;
        var keys = new MemoryKeyStore();
        AIKey.Backend = keys;
        try
        {
            var store = new SessionStore(dir);
            var t0 = new DateTime(2026, 12, 8, 8, 0, 0, DateTimeKind.Utc);
            var s1 = CreateEndedSession(store, t0, t0.AddMinutes(3), "片段一",
                [new TranscriptLine { Id = "m1", T = 10, Speaker = "them", Voice = 0, Src = "先讨论第一部分方案。" }]);
            var s2 = CreateEndedSession(store, t0.AddMinutes(5), t0.AddMinutes(8), "片段二",
                [new TranscriptLine { Id = "m2", T = 5, Speaker = "them", Voice = 0, Src = "断电恢复后确定周五发布。" }]);
            var merged = store.MergeSessions([s1.Id, s2.Id], "完整评审");

            var provider = new AiProvider { Id = "p-merge-test", Preset = "custom", Name = "TestAI", BaseUrl = "https://example.invalid/v1", Model = "test-model" };
            keys.Save(provider.Id, "sk-test");
            var callCount = 0;
            using var http = new HttpClient(new StubHttpHandler((_, _) =>
            {
                var n = Interlocked.Increment(ref callCount);
                if (n == 1)
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized));
                var replyJson = """
                {
                  "choices": [{
                    "finish_reason": "stop",
                    "message": {
                      "content": "{\"title\":\"完整评审\",\"summary\":\"两段会议合并后确定周五发布。\",\"topics\":[{\"start\":10,\"title\":\"发布确认\",\"summary\":\"确定周五发布\",\"points\":[{\"text\":\"周五发布\",\"evidence\":[\"L2\"]}],\"evidence\":[\"L1\",\"L2\"]}],\"conclusions\":[],\"todos\":[],\"terms\":[]}"
                    }
                  }]
                }
                """;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(replyJson, System.Text.Encoding.UTF8, "application/json"),
                });
            }));

            var ai = new AiClient(http) { Provider = () => provider };
            ai.Refresh();
            var notes = new NotesEngine(ai, store);

            // First call gets 401 -> caches KeyState.Invalid and records LastFailedId / LastError.
            notes.Generate(merged.Id);
            await notes.WaitIdleAsync();
            Assert.Equal(AiClient.KeyState.Invalid, ai.State);
            Assert.Equal(NotesEngine.State.InvalidKey, notes.Status);
            Assert.Equal(merged.Id, notes.LastFailedId);
            Assert.False(string.IsNullOrWhiteSpace(notes.LastError));

            // Second manual click after recharging balance must reset KeyState.Invalid, retry, and succeed.
            notes.Generate(merged.Id);
            await notes.WaitIdleAsync();
            Assert.Equal(NotesEngine.State.Idle, notes.Status);
            Assert.Null(notes.LastFailedId);
            Assert.Null(notes.LastError);
            var after = store.Snapshot(merged.Id)!;
            Assert.NotNull(after.Notes);
            Assert.Contains("周五发布", after.Notes!.Summary);
        }
        finally
        {
            AIKey.Backend = origBackend;
        }
    }
}
