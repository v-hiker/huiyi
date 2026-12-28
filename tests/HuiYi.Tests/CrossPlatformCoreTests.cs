using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed class Pcm16WavTests : IDisposable
{
    private readonly List<string> tempFiles = [];

    private string NewTempWav()
    {
        var path = Path.Combine(Path.GetTempPath(), $"huiyi-wav-{Guid.NewGuid():N}.wav");
        tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in tempFiles)
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void WriterAndReaderRoundTripSamples()
    {
        var path = NewTempWav();
        var seg1 = Enumerable.Repeat(0.1f, Recognizer.SampleRate).ToArray();
        var seg2 = Enumerable.Repeat(-0.5f, Recognizer.SampleRate).ToArray();
        var seg3 = Enumerable.Repeat(0.9f, Recognizer.SampleRate).ToArray();

        using (var writer = new Pcm16WavWriter(path))
        {
            writer.Write(seg1);
            writer.Write(seg2);
            writer.Write(seg3);
            Assert.Equal(Recognizer.SampleRate * 3L * 2L, writer.DataBytes);
        }

        using var reader = new RecordingReader(path);
        Assert.Equal(3.0, reader.Seconds, 3);

        var r1 = reader.Slice(0.0, 1.0);
        var r2 = reader.Slice(1.0, 2.0);
        var r3 = reader.Slice(2.0, 3.0);

        Assert.Equal(Recognizer.SampleRate, r1.Length);
        Assert.Equal(Recognizer.SampleRate, r2.Length);
        Assert.Equal(Recognizer.SampleRate, r3.Length);

        Assert.InRange(Math.Abs(r1[0] - 0.1f), 0f, 1e-3f);
        Assert.InRange(Math.Abs(r1[^1] - 0.1f), 0f, 1e-3f);
        Assert.InRange(Math.Abs(r2[0] - (-0.5f)), 0f, 1e-3f);
        Assert.InRange(Math.Abs(r2[^1] - (-0.5f)), 0f, 1e-3f);
        Assert.InRange(Math.Abs(r3[0] - 0.9f), 0f, 1e-3f);
        Assert.InRange(Math.Abs(r3[^1] - 0.9f), 0f, 1e-3f);
    }

    [Fact]
    public void ReaderParsesWavWithExtraJunkChunkBeforeData()
    {
        var path = NewTempWav();
        const int sampleCount = 1600;
        var dataBytes = new byte[sampleCount * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            short pcm = i < sampleCount / 2 ? (short)16384 : (short)-16384;
            BinaryPrimitives.WriteInt16LittleEndian(dataBytes.AsSpan(i * 2, 2), pcm);
        }

        byte[] junkPayload = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]; // 11 bytes + 1 RIFF pad byte
        var wav = BuildWav(
            audioFormat: 1,
            channels: 1,
            sampleRate: Recognizer.SampleRate,
            bitsPerSample: 16,
            extraChunks: [("JUNK", junkPayload)],
            dataChunk: dataBytes);
        File.WriteAllBytes(path, wav);

        using var reader = new RecordingReader(path);
        Assert.Equal(sampleCount / (double)Recognizer.SampleRate, reader.Seconds, 5);

        var all = reader.Slice(0, 1);
        Assert.Equal(sampleCount, all.Length);
        Assert.Equal(16384 / 32768f, all[0], 5);
        Assert.Equal(16384 / 32768f, all[sampleCount / 2 - 1], 5);
        Assert.Equal(-16384 / 32768f, all[sampleCount / 2], 5);
        Assert.Equal(-16384 / 32768f, all[^1], 5);
    }

    [Theory]
    [InlineData("wrong-sample-rate")]
    [InlineData("stereo")]
    [InlineData("non-pcm")]
    [InlineData("wrong-bits")]
    [InlineData("truncated-header")]
    [InlineData("truncated-chunk")]
    [InlineData("missing-data")]
    [InlineData("not-riff")]
    public void InvalidOrTruncatedWavThrowsAndClosesFileHandle(string kind)
    {
        var path = NewTempWav();
        byte[] payload = kind switch
        {
            "wrong-sample-rate" => BuildWav(1, 1, 44100, 16, [], new byte[32]),
            "stereo" => BuildWav(1, 2, 16000, 16, [], new byte[32]),
            "non-pcm" => BuildWav(3, 1, 16000, 16, [], new byte[32]),
            "wrong-bits" => BuildWav(1, 1, 16000, 24, [], new byte[48]),
            "truncated-header" => Encoding.ASCII.GetBytes("RIFF\x24\0\0\0WAVE"),
            "truncated-chunk" => BuildWav(1, 1, 16000, 16, [], new byte[32])[..30],
            "missing-data" => BuildWav(1, 1, 16000, 16, [("JUNK", [1, 2, 3, 4])], null),
            "not-riff" => Encoding.ASCII.GetBytes("NOT_A_RIFF_FILE_AT_ALL_1234567890"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        File.WriteAllBytes(path, payload);

        Assert.Throws<InvalidDataException>(() => new RecordingReader(path));

        // Handle must be disposed on failure so the file can be deleted immediately.
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    private static byte[] BuildWav(
        ushort audioFormat,
        ushort channels,
        int sampleRate,
        ushort bitsPerSample,
        (string Id, byte[] Payload)[] extraChunks,
        byte[]? dataChunk)
    {
        using var body = new MemoryStream();
        using (var bw = new BinaryWriter(body, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));

            // fmt chunk
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write(audioFormat);
            bw.Write(channels);
            bw.Write(sampleRate);
            var blockAlign = (ushort)(channels * (bitsPerSample / 8));
            var byteRate = sampleRate * blockAlign;
            bw.Write(byteRate);
            bw.Write(blockAlign);
            bw.Write(bitsPerSample);

            foreach (var (id, chunkData) in extraChunks)
            {
                bw.Write(Encoding.ASCII.GetBytes(id));
                bw.Write(chunkData.Length);
                bw.Write(chunkData);
                if ((chunkData.Length & 1) != 0) bw.Write((byte)0);
            }

            if (dataChunk != null)
            {
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataChunk.Length);
                bw.Write(dataChunk);
            }
        }

        var bodyBytes = body.ToArray();
        using var riff = new MemoryStream();
        using (var rw = new BinaryWriter(riff, Encoding.ASCII, leaveOpen: true))
        {
            rw.Write(Encoding.ASCII.GetBytes("RIFF"));
            rw.Write(bodyBytes.Length);
            rw.Write(bodyBytes);
        }
        return riff.ToArray();
    }
}

[CollectionDefinition("AI key store", DisableParallelization = true)]
public class AiKeyStoreCollection { }

[Collection("AI key store")]
public sealed class KeyStoreTests : IDisposable
{
    private readonly IKeyStore? originalBackend = AIKey.Backend;

    private sealed class InMemoryKeyStore : IKeyStore
    {
        public Dictionary<string, string> Store { get; } = new(StringComparer.Ordinal);
        public int ReadCalls { get; private set; }
        public bool FailSave { get; set; }
        public bool ThrowOnRead { get; set; }

        public string? Read(string providerId)
        {
            ReadCalls++;
            if (ThrowOnRead) throw new InvalidOperationException("simulated read error");
            return Store.GetValueOrDefault(providerId);
        }

        public bool Save(string providerId, string key)
        {
            if (FailSave) return false;
            Store[providerId] = key;
            return true;
        }

        public void Remove(string providerId) => Store.Remove(providerId);
    }

    public void Dispose()
    {
        AIKey.Backend = originalBackend;
    }

    [Fact]
    public void AIKeyDelegatesToBackendAndClearsCacheOnSwap()
    {
        var first = new InMemoryKeyStore();
        AIKey.Backend = first;

        Assert.True(AIKey.Save("deepseek", "sk-first-1234"));
        Assert.Equal("sk-first-1234", first.Store["deepseek"]);
        Assert.Equal("sk-first-1234", AIKey.Read("deepseek"));
        Assert.Equal(0, first.ReadCalls); // Populated cache on Save

        // Mutate underlying dictionary directly to verify AIKey.Read is using its cache.
        first.Store["deepseek"] = "sk-behind-back";
        Assert.Equal("sk-first-1234", AIKey.Read("deepseek"));
        Assert.Equal(0, first.ReadCalls);

        // Swapping Backend must clear Cache so stale keys from the previous backend are invisible.
        var second = new InMemoryKeyStore();
        AIKey.Backend = second;
        Assert.Null(AIKey.Read("deepseek"));
        Assert.Equal(1, second.ReadCalls);

        Assert.True(AIKey.Save("deepseek", "sk-second-5678"));
        Assert.Equal("sk-second-5678", second.Store["deepseek"]);
        Assert.Equal("sk-second-5678", AIKey.Read("deepseek"));

        AIKey.Remove("deepseek");
        Assert.False(second.Store.ContainsKey("deepseek"));
        Assert.Null(AIKey.Read("deepseek"));
    }

    [Fact]
    public void AIKeyHandlesBackendFailureAndWhitespaceGracefully()
    {
        var store = new InMemoryKeyStore { FailSave = true };
        AIKey.Backend = store;

        Assert.False(AIKey.Save("bailian", "sk-should-not-cache"));
        Assert.Null(AIKey.Read("bailian"));

        store.Store["bailian"] = "   ";
        AIKey.Backend = store; // Force cache clear before reading whitespace
        Assert.Null(AIKey.Read("bailian"));

        store.ThrowOnRead = true;
        AIKey.Backend = store;
        Assert.Null(AIKey.Read("bailian"));
    }

    [Fact]
    public void AIKeyWithNullBackendReturnsNullAndRefusesSave()
    {
        AIKey.Backend = null;

        Assert.False(AIKey.Save("deepseek", "sk-no-backend"));
        Assert.Null(AIKey.Read("deepseek"));
        AIKey.Remove("deepseek");
        Assert.Null(AIKey.Read("deepseek"));
    }
}

public sealed class SessionPackageTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "huiyi-pkg-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static Session BuildSampleSession()
    {
        var startedAt = new DateTime(2026, 11, 1, 6, 30, 0, DateTimeKind.Utc);
        var endedAt = new DateTime(2026, 11, 1, 7, 15, 30, DateTimeKind.Utc);
        var updatedAt = new DateTime(2026, 11, 1, 7, 16, 0, DateTimeKind.Utc);

        return new Session
        {
            Id = "original-id-kept-separate",
            Title = "架构评审",
            Renamed = true,
            TemplateId = "general",
            HasAudio = false,
            StartedAt = startedAt,
            EndedAt = endedAt,
            VoiceNames = new Dictionary<string, string> { ["1"] = "张工" },
            VoiceGuesses = new Dictionary<string, VoiceGuess> { ["2"] = new("李工", "00:05 “下周上线”") },
            Lines =
            [
                new TranscriptLine
                {
                    Id = "line-1",
                    T = 5.5,
                    End = 9.0,
                    Speaker = "them",
                    Src = "Atlas 发布时间确定在下周。",
                    Dst = "The Atlas release date is set for next week.",
                    SrcLang = "zh-CN",
                    DstLang = "en",
                    Voice = 1,
                    Fixes = [new LineFix { From = "Atlus", To = "Atlas" }]
                }
            ],
            Notes = new MeetingNotes
            {
                Title = "架构评审",
                Summary = "敲定了 Atlas 发布节奏。",
                Topics =
                [
                    new NoteTopic
                    {
                        Start = 5.5,
                        Title = "发布计划",
                        Summary = "下周上线",
                        Points = ["Atlas 下周发布"],
                        PointTimes = [5.5]
                    }
                ],
                Conclusions = [new NoteItem { Text = "下周发布 Atlas", Support = 1, T = 5.5 }],
                Todos = [new NoteItem { Text = "准备发布包", Owner = "张工", Due = "11月6日（周三）", Support = 1, T = 5.5 }],
                Terms = [new NoteTerm { Name = "Atlas", Note = "核心产品", Heard = ["Atlus"] }],
                Covered = 1,
                UpdatedAt = updatedAt,
                Final = true
            }
        };
    }

    [Fact]
    public void SessionPackageZipRoundTripsAndPreservesOriginalOnReimport()
    {
        var store = new SessionStore(root);
        var seed = BuildSampleSession();
        var originalId = store.Import(seed);
        var original = store.Get(originalId)!;

        var zipBytes = SessionPackage.ExportZip(original);
        Assert.NotEmpty(zipBytes);

        // Archive must contain strictly one entry named session.json with Cicada-compatible JSON.
        using (var verifyMs = new MemoryStream(zipBytes))
        using (var archive = new ZipArchive(verifyMs, ZipArchiveMode.Read))
        {
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("session.json", entry.FullName);
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var rawJson = reader.ReadToEnd();
            Assert.Contains("\"startedAt\":\"2026-11-01T06:30:00Z\"", rawJson);
            Assert.Contains("\"endedAt\":\"2026-11-01T07:15:30Z\"", rawJson);
            Assert.Contains("\"updatedAt\":\"2026-11-01T07:16:00Z\"", rawJson);
            Assert.Contains("\"voiceNames\":{\"1\":\"张工\"}", rawJson);
            Assert.Contains("\"fixes\":[{\"from\":\"Atlus\",\"to\":\"Atlas\"}]", rawJson);
        }

        // Re-import into the same store must allocate a new ID and leave the original untouched.
        string newId;
        using (var importMs = new MemoryStream(zipBytes))
        {
            newId = SessionPackage.ImportFromStream(store, importMs, "架构评审.zip");
        }

        Assert.NotEqual(originalId, newId);
        Assert.Equal(2, store.All.Count);

        var originalAfter = store.Get(originalId)!;
        Assert.Equal("架构评审", originalAfter.Title);
        Assert.Single(originalAfter.Lines);

        var reloaded = new SessionStore(root).Get(newId)!;
        Assert.Equal(newId, reloaded.Id);
        Assert.Equal(original.Title, reloaded.Title);
        Assert.Equal(original.Renamed, reloaded.Renamed);
        Assert.Equal(original.TemplateId, reloaded.TemplateId);
        Assert.Equal(original.HasAudio, reloaded.HasAudio);
        Assert.Equal(original.StartedAt.ToUniversalTime(), reloaded.StartedAt.ToUniversalTime());
        Assert.Equal(original.EndedAt!.Value.ToUniversalTime(), reloaded.EndedAt!.Value.ToUniversalTime());
        Assert.Equal("张工", reloaded.VoiceNames?["1"]);
        Assert.Equal("李工", reloaded.VoiceGuesses?["2"].Name);

        var line = Assert.Single(reloaded.Lines);
        Assert.Equal(1, line.Voice);
        Assert.Equal("Atlas 发布时间确定在下周。", line.Src);
        Assert.Equal("The Atlas release date is set for next week.", line.Dst);
        var fix = Assert.Single(line.Fixes!);
        Assert.Equal("Atlus", fix.From);
        Assert.Equal("Atlas", fix.To);

        Assert.NotNull(reloaded.Notes);
        Assert.True(reloaded.Notes!.Final);
        Assert.Equal(original.Notes!.UpdatedAt!.Value.ToUniversalTime(), reloaded.Notes.UpdatedAt!.Value.ToUniversalTime());
        Assert.Equal("敲定了 Atlas 发布节奏。", reloaded.Notes.Summary);
        Assert.Single(reloaded.Notes.Topics);
        Assert.Single(reloaded.Notes.Conclusions);
        Assert.Single(reloaded.Notes.Todos);
        Assert.Single(reloaded.Notes.Terms);
    }

    [Fact]
    public void SessionPackageAcceptsBareSessionJsonAndRejectsCorruptArchives()
    {
        var store = new SessionStore(root);
        var sample = BuildSampleSession();
        var bareJsonBytes = JsonSerializer.SerializeToUtf8Bytes(sample, Json.Options);

        string importedId;
        using (var ms = new MemoryStream(bareJsonBytes))
        {
            importedId = SessionPackage.ImportFromStream(store, ms, "session.json");
        }

        var imported = new SessionStore(root).Get(importedId);
        Assert.NotNull(imported);
        Assert.Equal("架构评审", imported!.Title);
        Assert.Single(imported.Lines);

        var dirsBefore = Directory.GetDirectories(root).OrderBy(x => x).ToArray();
        var countBefore = store.All.Count;

        // 1. Empty stream as .zip
        using (var empty = new MemoryStream())
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, empty, "empty.zip"));

        // 2. Corrupt non-zip bytes as .zip
        using (var garbage = new MemoryStream(Encoding.UTF8.GetBytes("not a zip archive")))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, garbage, "corrupt.zip"));

        // 3. Valid zip with 0 entries
        byte[] emptyZip;
        using (var ms = new MemoryStream())
        {
            using (new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) { }
            emptyZip = ms.ToArray();
        }
        using (var ms = new MemoryStream(emptyZip))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, ms, "no-entries.zip"));

        // 4. Valid zip missing session.json
        byte[] wrongEntryZip;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("other.txt");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("hello");
            }
            wrongEntryZip = ms.ToArray();
        }
        using (var ms = new MemoryStream(wrongEntryZip))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, ms, "wrong.zip"));

        // 5. Valid zip containing invalid JSON in session.json
        byte[] badJsonZip;
        using (var ms = new MemoryStream())
        {
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("session.json");
                using var writer = new StreamWriter(entry.Open());
                writer.Write("{broken json");
            }
            badJsonZip = ms.ToArray();
        }
        using (var ms = new MemoryStream(badJsonZip))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, ms, "bad-json.zip"));

        // 6. Bare JSON with invalid syntax
        using (var badJson = new MemoryStream(Encoding.UTF8.GetBytes("{not json")))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, badJson, "session.json"));

        // 7. Bare JSON missing EndedAt / empty Lines
        var incomplete = new Session { StartedAt = DateTime.UtcNow, EndedAt = null, Lines = [] };
        using (var incompleteJson = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(incomplete, Json.Options)))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, incompleteJson, "session.json"));

        // 8. Unsupported extension
        using (var txt = new MemoryStream(bareJsonBytes))
            Assert.Throws<InvalidDataException>(() => SessionPackage.ImportFromStream(store, txt, "session.txt"));

        Assert.Equal(countBefore, store.All.Count);
        Assert.Equal(dirsBefore, Directory.GetDirectories(root).OrderBy(x => x).ToArray());
    }
}

[Collection("AI key store")]
public sealed class PostProcessWaitTests : IDisposable
{
    private readonly string originalRoaming = Paths.Roaming;
    private readonly string originalLocal = Paths.Local;
    private readonly IKeyStore? originalBackend = AIKey.Backend;
    private readonly string root = Path.Combine(Path.GetTempPath(), "huiyi-wait-test-" + Guid.NewGuid().ToString("N"));
    private readonly HttpListener listener;
    private readonly string baseUrl;
    private Func<int, Task<string>>? handleChat;
    private int chatIndex;

    private sealed class MemoryKeyStore : IKeyStore
    {
        private readonly Dictionary<string, string> keys = new(StringComparer.Ordinal);
        public string? Read(string providerId) => keys.GetValueOrDefault(providerId);
        public bool Save(string providerId, string key) { keys[providerId] = key; return true; }
        public void Remove(string providerId) => keys.Remove(providerId);
    }

    private sealed class DummyAudioSource : IAudioSource
    {
        public event Action<float[]>? Samples;
        public event Action<string>? Failed { add { } remove { } }
        public void Push(float[] samples) => Samples?.Invoke(samples);
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
    }

    public PostProcessWaitTests()
    {
        Directory.CreateDirectory(root);
        Paths.Roaming = Path.Combine(root, "roaming");
        Paths.Local = Path.Combine(root, "local");
        AIKey.Backend = new MemoryKeyStore();

        listener = TestHttpListener.Start(out var prefix, host: "localhost");
        baseUrl = prefix + "v1";
        _ = Task.Run(ServeAsync);
    }

    private async Task ServeAsync()
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { return; }
            _ = Task.Run(() => RespondAsync(ctx));
        }
    }

    private async Task RespondAsync(HttpListenerContext ctx)
    {
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream);
            _ = await reader.ReadToEndAsync();
            var idx = Interlocked.Increment(ref chatIndex);
            var content = handleChat != null
                ? await handleChat(idx)
                : """{"title":"测试会议","summary":"讨论完成。","topics":[],"conclusions":[],"todos":[],"terms":[]}""";
            var json = JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { content }, finish_reason = "stop" } }
            });
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
        catch
        {
            // Listener stopping during teardown.
        }
    }

    public void Dispose()
    {
        listener.Stop();
        Paths.Roaming = originalRoaming;
        Paths.Local = originalLocal;
        AIKey.Backend = originalBackend;
        if (Directory.Exists(root))
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public async Task MeetingWaitPostProcessReturnsImmediatelyWhenIdleAndWaitsForActiveRedoAndRedoneEvent()
    {
        var store = new SessionStore(Path.Combine(root, "sessions"));
        var settings = new AppSettings { RedoSpeakers = true, SpeakerVoices = true, TranslationOn = false };
        var ai = new AiClient();
        var translator = new TranslationService(ai);
        var notes = new NotesEngine(ai, store);
        var rec = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
        using var listen = new ListenEngine(rec, new ModelStore(Path.Combine(root, "models")));
        var controller = new MeetingController(settings, store, translator, notes, listen, () => ["zh-CN"]);

        // Idle: WaitPostProcessAsync completes immediately.
        var idleTask = controller.WaitPostProcessAsync();
        Assert.True(idleTask.IsCompletedSuccessfully);
        Assert.False(controller.IsRedoing);

        var redoEntered = new ManualResetEventSlim(false);
        var redoRelease = new ManualResetEventSlim(false);
        var redoneFired = new ManualResetEventSlim(false);
        string? redoneSession = null;
        int redoneRelabelled = -1;

        controller.Redo = (_, lines, _) =>
        {
            redoEntered.Set();
            Assert.True(redoRelease.Wait(TimeSpan.FromSeconds(10)));
            var first = lines[0];
            return new MeetingRedo.Plan(
                new Dictionary<string, List<MeetingRedo.Piece>>
                {
                    [first.Id] = [new MeetingRedo.Piece(first.T, first.End ?? first.T + 1.0, first.Src, first.SrcLang, 2)]
                },
                Relabelled: 1,
                Split: 0);
        };
        controller.Redone += (id, relabelled, _) =>
        {
            redoneSession = id;
            redoneRelabelled = relabelled;
            redoneFired.Set();
        };

        using var source = new DummyAudioSource();
        controller.Start(source);
        var sessionId = controller.SessionId!;
        store.Mutate(sessionId, s =>
        {
            for (var i = 0; i < 4; i++)
            {
                s.Lines.Add(new TranscriptLine
                {
                    Id = $"line-{i}",
                    T = i * 0.4,
                    End = i * 0.4 + 0.3,
                    Speaker = "them",
                    Src = $"第 {i + 1} 句测试话语",
                    SrcLang = "zh-CN",
                    DstLang = "en",
                    Voice = 1,
                });
            }
        });
        source.Push(new float[Recognizer.SampleRate * 2]);

        controller.Stop();
        try
        {
            var waitTask = controller.WaitPostProcessAsync();

            Assert.True(redoEntered.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(controller.IsRedoing);
            Assert.False(waitTask.IsCompleted);
            Assert.False(redoneFired.IsSet);

            redoRelease.Set();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await waitTask.WaitAsync(timeoutCts.Token);

            Assert.True(redoneFired.IsSet);
            Assert.Equal(sessionId, redoneSession);
            Assert.Equal(1, redoneRelabelled);
            Assert.False(controller.IsRedoing);
            Assert.True(controller.WaitPostProcessAsync().IsCompletedSuccessfully);
        }
        finally
        {
            redoRelease.Set();
        }
    }

    [Fact]
    public async Task MeetingControllerEmitsStateChangedWhenEarlyRedoSpeakersFinishes()
    {
        var settings = new AppSettings { RedoSpeakers = true, SpeakerVoices = true };
        var store = new SessionStore(Path.Combine(root, "sessions"));
        var ai = new AiClient { Provider = () => null };
        var translator = new TranslationService(ai);
        var notes = new NotesEngine(ai, store);
        var rec = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
        using var listen = new ListenEngine(rec, new ModelStore(Path.Combine(root, "models")));
        var controller = new MeetingController(settings, store, translator, notes, listen, () => ["zh-CN"]);

        var gate = new ManualResetEventSlim(false);
        var redoStarted = new ManualResetEventSlim(false);
        var observedAfterIdle = new ManualResetEventSlim(false);
        var observedStateValues = new List<bool>();

        controller.Redo = (_, _, _) =>
        {
            redoStarted.Set();
            Assert.True(gate.Wait(TimeSpan.FromSeconds(10)));
            return null;
        };
        controller.StateChanged += () =>
        {
            if (!controller.IsListening)
            {
                var redoing = controller.IsRedoing;
                observedStateValues.Add(redoing);
                if (!redoing) observedAfterIdle.Set();
            }
        };

        using var source = new DummyAudioSource();
        controller.Start(source);
        var sessionId = controller.SessionId!;
        store.Mutate(sessionId, s =>
        {
            for (var i = 0; i < 4; i++)
            {
                s.Lines.Add(new TranscriptLine
                {
                    Id = $"line-{i}",
                    T = i * 0.4,
                    End = i * 0.4 + 0.3,
                    Speaker = "them",
                    Src = $"第 {i + 1} 句测试话语",
                    SrcLang = "zh-CN",
                    DstLang = "en",
                    Voice = 1,
                });
            }
        });
        source.Push(new float[Recognizer.SampleRate * 2]);
        observedStateValues.Clear();
        observedAfterIdle.Reset();

        controller.Stop();
        try
        {
            Assert.True(redoStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(controller.IsRedoing);

            gate.Set();
            await controller.WaitPostProcessAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(observedAfterIdle.Wait(TimeSpan.FromSeconds(5)));
            Assert.Contains(false, observedStateValues);
        }
        finally
        {
            gate.Set();
        }
    }

    [Fact]
    public async Task NotesWaitIdleReturnsImmediatelyWhenIdleAndWaitsThroughQueuedFinalUpdate()
    {
        var provider = new AiProvider { Preset = "custom", Name = "custom", BaseUrl = baseUrl, Model = "test-model" };
        AIKey.Save(provider.Id, "sk-test");
        var ai = new AiClient { Provider = () => provider };
        ai.Refresh();

        var store = new SessionStore(Path.Combine(root, "sessions"));
        var session = store.Begin();
        store.Mutate(session.Id, s =>
        {
            s.Lines.Add(new TranscriptLine { Id = "l1", T = 1.0, Speaker = "them", Src = "今天确定发布节奏。" });
        });

        var notes = new NotesEngine(ai, store) { Language = () => "Simplified Chinese" };

        // Idle: WaitIdleAsync completes immediately.
        Assert.False(notes.IsBusy);
        Assert.True(notes.WaitIdleAsync().IsCompletedSuccessfully);

        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        handleChat = async idx =>
        {
            if (idx == 1)
            {
                firstStarted.TrySetResult();
                return await releaseFirst.Task;
            }
            secondStarted.TrySetResult();
            return await releaseSecond.Task;
        };

        notes.Begin(session.Id);
        notes.UpdateNow();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(notes.IsBusy);

        // Calling Finish while live update is in flight must queue the final pass and keep WaitIdleAsync pending.
        notes.Finish();
        var waitTask = notes.WaitIdleAsync();
        Assert.False(waitTask.IsCompleted);

        releaseFirst.SetResult("""{"title":"实时标题","summary":"阶段摘要。","topics":[],"conclusions":[],"todos":[],"terms":[]}""");
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(notes.IsBusy);
        Assert.False(waitTask.IsCompleted);

        releaseSecond.SetResult("""{"title":"最终标题","summary":"最终纪要摘要。","topics":[],"conclusions":[],"todos":[],"terms":[]}""");
        await waitTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(notes.IsBusy);
        Assert.True(notes.Notes.Final);
        Assert.Equal("最终标题", store.Get(session.Id)!.Notes!.Title);
        Assert.True(notes.WaitIdleAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task MeetingWaitPostProcessNeverMissesRedoWhenStopRunsConcurrently()
    {
        var store = new SessionStore(Path.Combine(root, "sessions"));
        var settings = new AppSettings { RedoSpeakers = true, SpeakerVoices = true, TranslationOn = false };
        var ai = new AiClient();
        var translator = new TranslationService(ai);
        var notes = new NotesEngine(ai, store);
        var rec = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
        using var listen = new ListenEngine(rec, new ModelStore(Path.Combine(root, "models")));
        var controller = new MeetingController(settings, store, translator, notes, listen, () => ["zh-CN"]);

        var redoCalls = 0;
        var redoEntered = new ManualResetEventSlim(false);
        var redoRelease = new ManualResetEventSlim(false);
        var redoneFired = new ManualResetEventSlim(false);

        controller.Redo = (_, lines, _) =>
        {
            Interlocked.Increment(ref redoCalls);
            redoEntered.Set();
            Assert.True(redoRelease.Wait(TimeSpan.FromSeconds(10)));
            var first = lines[0];
            return new MeetingRedo.Plan(
                new Dictionary<string, List<MeetingRedo.Piece>>
                {
                    [first.Id] = [new MeetingRedo.Piece(first.T, first.End ?? first.T + 1.0, first.Src, first.SrcLang, 2)]
                },
                Relabelled: 1,
                Split: 0);
        };
        controller.Redone += (_, _, _) => redoneFired.Set();

        using var source = new DummyAudioSource();
        controller.Start(source);
        var sessionId = controller.SessionId!;
        store.Mutate(sessionId, s =>
        {
            for (var i = 0; i < 4; i++)
            {
                s.Lines.Add(new TranscriptLine
                {
                    Id = $"line-{i}",
                    T = i * 0.4,
                    End = i * 0.4 + 0.3,
                    Speaker = "them",
                    Src = $"第 {i + 1} 句测试话语",
                    SrcLang = "zh-CN",
                    DstLang = "en",
                    Voice = 1,
                });
            }
        });
        source.Push(new float[Recognizer.SampleRate * 2]);

        var hookActive = true;
        var sawIsRedoingInGap = false;
        var sawWaitPendingInGap = false;
        var stop2FinishedWhileInGap = false;
        Task? waitFromGap = null;
        Task? concurrentStop = null;

        store.Changed += () =>
        {
            if (!Volatile.Read(ref hookActive)) return;
            Volatile.Write(ref hookActive, false);
            // Inside store.End(at): SessionId is already cleared, while RedoSpeakers has not been queued yet.
            sawIsRedoingInGap = controller.IsRedoing;
            waitFromGap = controller.WaitPostProcessAsync();
            sawWaitPendingInGap = !waitFromGap.IsCompleted;

            var stop2Started = new ManualResetEventSlim(false);
            concurrentStop = Task.Run(() =>
            {
                stop2Started.Set();
                controller.Stop();
            });
            stop2Started.Wait(TimeSpan.FromSeconds(5));
            Thread.Sleep(20);
            stop2FinishedWhileInGap = concurrentStop.IsCompleted;
        };

        controller.Stop();
        try
        {
            Assert.True(sawIsRedoingInGap);
            Assert.True(sawWaitPendingInGap);
            Assert.False(stop2FinishedWhileInGap);
            Assert.NotNull(waitFromGap);
            Assert.NotNull(concurrentStop);

            Assert.True(redoEntered.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(waitFromGap!.IsCompleted);

            redoRelease.Set();
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Task.WhenAll(concurrentStop!, waitFromGap).WaitAsync(timeoutCts.Token);

            Assert.Equal(1, Volatile.Read(ref redoCalls));
            Assert.True(redoneFired.IsSet);
            Assert.False(controller.IsRedoing);
        }
        finally
        {
            redoRelease.Set();
        }
    }
}
