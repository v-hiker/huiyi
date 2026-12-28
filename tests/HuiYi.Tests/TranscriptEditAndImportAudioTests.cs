using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using HuiYi.Audio;
using HuiYi.Speech;
using Xunit;

namespace HuiYi.Tests;

public sealed class TranscriptEditAndImportAudioTests
{
    [Fact]
    public void UpdateLineTextPersistsChangesClearsStaleFixesAndRejectsBlankSrc()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-edit-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x => x.Lines.Add(new TranscriptLine
            {
                Id = "line-1",
                T = 12.5,
                End = 15.0,
                Speaker = "them",
                Src = "原始识别文本",
                Dst = "Original translation",
                Fixes = [new LineFix { From = "识别", To = "识别文本" }],
            }));
            store.End();

            var changeEvents = 0;
            store.Changed += () => changeEvents++;

            // Blank or whitespace-only Src must be rejected without mutating or firing Changed.
            Assert.False(store.UpdateLineText(s.Id, "line-1", ""));
            Assert.False(store.UpdateLineText(s.Id, "line-1", "   \t\r\n  ", "Should not apply"));
            Assert.Equal(0, changeEvents);
            var afterReject = store.Snapshot(s.Id)!.Lines[0];
            Assert.Equal("原始识别文本", afterReject.Src);
            Assert.Equal("Original translation", afterReject.Dst);
            Assert.NotNull(afterReject.Fixes);

            // Identical Src (with surrounding spaces) and omitted dst must return false (no-op).
            Assert.False(store.UpdateLineText(s.Id, "line-1", "  原始识别文本  "));
            Assert.False(store.UpdateLineText(s.Id, "line-1", "原始识别文本", "  Original translation  "));
            Assert.False(store.UpdateLineText(s.Id, "missing-line", "新文本"));
            Assert.False(store.UpdateLineText("missing-session", "line-1", "新文本"));
            Assert.Equal(0, changeEvents);

            // Updating only Dst keeps existing Fixes intact.
            Assert.True(store.UpdateLineText(s.Id, "line-1", "原始识别文本", "  Updated translation  "));
            Assert.Equal(1, changeEvents);
            var afterDstOnly = store.Snapshot(s.Id)!.Lines[0];
            Assert.Equal("Updated translation", afterDstOnly.Dst);
            Assert.NotNull(afterDstOnly.Fixes);

            // Updating Src persists trimmed text and clears stale glossary Fixes.
            Assert.True(store.UpdateLineText(s.Id, "line-1", "  人工校对后的原文  "));
            Assert.Equal(2, changeEvents);
            var afterSrcEdit = store.Snapshot(s.Id)!.Lines[0];
            Assert.Equal("人工校对后的原文", afterSrcEdit.Src);
            Assert.Equal("Updated translation", afterSrcEdit.Dst);
            Assert.Null(afterSrcEdit.Fixes);

            // Passing blank string for dst clears Dst to null and persists.
            Assert.True(store.UpdateLineText(s.Id, "line-1", "人工校对后的原文", "   "));
            Assert.Equal(3, changeEvents);
            Assert.Null(store.Snapshot(s.Id)!.Lines[0].Dst);

            // Clearing already-null Dst is a no-op.
            Assert.False(store.UpdateLineText(s.Id, "line-1", "人工校对后的原文", ""));
            Assert.Equal(3, changeEvents);

            // Reload from disk to confirm session.json persisted accurately.
            var reloaded = new SessionStore(dir);
            var loaded = reloaded.Snapshot(s.Id);
            Assert.NotNull(loaded);
            Assert.Single(loaded!.Lines);
            Assert.Equal("人工校对后的原文", loaded.Lines[0].Src);
            Assert.Null(loaded.Lines[0].Dst);
            Assert.Null(loaded.Lines[0].Fixes);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteLineRemovesTargetLineAndPersists()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-del-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 1.0, Src = "第一句" });
                x.Lines.Add(new TranscriptLine { Id = "l2", T = 4.0, Src = "第二句" });
            });
            store.End();

            var changeEvents = 0;
            store.Changed += () => changeEvents++;

            // Missing line or missing session returns false without firing Changed.
            Assert.False(store.DeleteLine(s.Id, "no-such-line"));
            Assert.False(store.DeleteLine("no-such-session", "l1"));
            Assert.Equal(0, changeEvents);

            // Deleting one line leaves the remaining line and persists to disk.
            Assert.True(store.DeleteLine(s.Id, "l1"));
            Assert.Equal(1, changeEvents);
            var afterFirst = new SessionStore(dir).Snapshot(s.Id);
            Assert.NotNull(afterFirst);
            Assert.Single(afterFirst!.Lines);
            Assert.Equal("l2", afterFirst.Lines[0].Id);

            // Deleting the last remaining line leaves Lines empty and persists cleanly.
            Assert.True(store.DeleteLine(s.Id, "l2"));
            Assert.Equal(2, changeEvents);
            var afterLast = new SessionStore(dir).Snapshot(s.Id);
            Assert.NotNull(afterLast);
            Assert.Empty(afterLast!.Lines);

            // Deleting the same line again returns false.
            Assert.False(store.DeleteLine(s.Id, "l2"));
            Assert.Equal(2, changeEvents);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task MediaImportAudioTapWritesValid16kMonoWavAndDeletesIncompleteFileOnFailure()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-tap-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);

            // 1. Complete path: writes a valid 16 kHz mono PCM16 WAV readable by AudioArchive.
            var goodWav = Path.Combine(dir, "nested", "import.wav");
            var samples = Enumerable.Range(0, 1600).Select(i => MathF.Sin(i * 0.1f) * 0.5f).ToArray();
            using (var tap = MediaImport.AudioTap.TryCreate(goodWav))
            {
                Assert.NotNull(tap);
                tap!.Write(samples[..800]);
                tap.Write(samples[800..]);
                tap.Complete();
            }

            Assert.True(File.Exists(goodWav));
            var bytes = File.ReadAllBytes(goodWav);
            Assert.Equal(44 + samples.Length * 2, bytes.Length);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(20, 2))); // PCM
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(22, 2))); // Mono
            Assert.Equal(16000u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(24, 4))); // 16 kHz
            Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(34, 2))); // 16-bit
            Assert.Equal((uint)(samples.Length * 2), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(40, 4)));

            var mixed = Path.Combine(dir, "mixed.wav");
            Assert.True(AudioArchive.MixWavsToMonoPcm16([goodWav], mixed));
            Assert.Equal(bytes.Length, new FileInfo(mixed).Length);

            // 2. Failure / abort path: disposing without Complete() closes stream and deletes file.
            var abortedWav = Path.Combine(dir, "aborted.wav");
            using (var tap = MediaImport.AudioTap.TryCreate(abortedWav))
            {
                Assert.NotNull(tap);
                tap!.Write(samples);
                Assert.True(File.Exists(abortedWav));
            }
            Assert.False(File.Exists(abortedWav));

            // 3. MediaImport.Recognize empty-speech failure cleanup with optional 9th parameter saveAudioWavPath.
            var emptyWav = Path.Combine(dir, "empty-recognize.wav");
            var rec = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
            var models = new ModelStore(Path.Combine(dir, "empty-models"));
            var sawWavDuringImport = false;
            var progress = new SyncProgress<double>(_ =>
            {
                if (File.Exists(emptyWav)) sawWavDuringImport = true;
            });
            using (var eofSource = new StubFiniteAudioSource(finishOnStart: true))
            {
                await Assert.ThrowsAsync<MediaImportException>(() =>
                    MediaImport.Recognize("测试无语音导入", 5.0, eofSource, rec, models, false, progress, CancellationToken.None, emptyWav));
            }
            Assert.True(sawWavDuringImport);
            Assert.False(File.Exists(emptyWav));

            // 4. MediaImport.Recognize source-failure cleanup deletes partial WAV file.
            var failedWav = Path.Combine(dir, "failed-recognize.wav");
            using (var failingSource = new StubFiniteAudioSource(failMessage: "模拟解码失败"))
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    MediaImport.Recognize("测试解码失败", 5.0, failingSource, rec, models, false, null, CancellationToken.None, failedWav));
                Assert.Equal("模拟解码失败", ex.Message);
            }
            Assert.False(File.Exists(failedWav));

            // 5. Mid-stream cancellation closes the WAV handle and deletes the incomplete file.
            var midCancelWav = Path.Combine(dir, "mid-cancel-recognize.wav");
            using (var midCts = new CancellationTokenSource())
            using (var streamingSource = new StubFiniteAudioSource(finishOnStart: false))
            {
                var cancelOnFirstAudio = new SyncProgress<double>(_ => midCts.Cancel());
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    MediaImport.Recognize("测试中途取消", 5.0, streamingSource, rec, models, false, cancelOnFirstAudio, midCts.Token, midCancelWav));
            }
            Assert.False(File.Exists(midCancelWav));

            // 6. Pre-canceled token leaves no file on disk either.
            var canceledWav = Path.Combine(dir, "canceled-recognize.wav");
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            using (var unusedSource = new StubFiniteAudioSource(finishOnStart: true))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    MediaImport.Recognize("测试取消", 5.0, unusedSource, rec, models, false, null, cts.Token, canceledWav));
            }
            Assert.False(File.Exists(canceledWav));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

#if WINDOWS
    [Fact]
    public void ImportedMediaArchiveUsesTheSavedTitleAndNeverOverwritesThePreviousTake()
    {
        var root = Directory.CreateTempSubdirectory("HuiYi-import-name-");
        try
        {
            var store = new SessionStore(root.CreateSubdirectory("sessions").FullName);
            var started = new DateTime(2026, 1, 2, 23, 59, 0, DateTimeKind.Local).ToUniversalTime();
            var id = store.Import(new Session
            {
                Title = "会议 2026-01-01 素材", Renamed = true, StartedAt = started, EndedAt = started.AddMinutes(3),
                Lines = [new TranscriptLine { Id = "1", Src = "测试" }],
            });
            var wave = Path.Combine(root.FullName, "input.wav");
            using (var writer = new Pcm16WavWriter(wave)) writer.Write(new float[16000]);

            var first = store.ArchiveRecording(id, [wave], WindowsAudioArchive.CompressToLocalArchive);
            Assert.NotNull(first);
            var extension = Path.GetExtension(first);
            var firstBytes = File.ReadAllBytes(first);
            var second = store.ArchiveRecording(id, [wave], WindowsAudioArchive.CompressToLocalArchive);
            Assert.Equal("会议 2026-01-01 素材_2026-01-02" + extension, Path.GetFileName(first));
            Assert.Equal("会议 2026-01-01 素材_2026-01-02 (2)" + extension, Path.GetFileName(second));
            Assert.Equal(firstBytes, File.ReadAllBytes(first));
            Assert.Equal(2, AudioArchive.FindAudioFiles(store.SessionFolder(id)).Count());
        }
        finally { root.Delete(true); }
    }
#endif

    [Fact]
    public void ResolveImportedDuration_PrefersActualDecodedLengthOverUnderReportedHeader()
    {
        // VBR MP3 / phone recording header says 60s, but decoder decoded 600s (+ 2s trailing silence).
        Assert.Equal(600.0, MediaImport.ResolveImportedDuration(estimatedDuration: 60.0, fedSeconds: 602.0, lastSegmentEnd: 598.5), precision: 3);
        // Normal file with trailing music after last word.
        Assert.Equal(300.0, MediaImport.ResolveImportedDuration(estimatedDuration: 300.0, fedSeconds: 302.0, lastSegmentEnd: 285.0), precision: 3);
        // Very short clip below 2.2s keeps raw fed seconds.
        Assert.Equal(1.8, MediaImport.ResolveImportedDuration(estimatedDuration: 1.8, fedSeconds: 1.8, lastSegmentEnd: 1.5), precision: 3);
        // Speech timestamp beyond decodedSeconds still wins.
        Assert.Equal(605.0, MediaImport.ResolveImportedDuration(estimatedDuration: 60.0, fedSeconds: 602.0, lastSegmentEnd: 605.0), precision: 3);
    }

    [Fact]
    public void LooksPartiallyCached_DetectsSparseTailSilenceWithoutFalsePositives()
    {
        // WeChat 10:30 video with only the first 56.7 s cached.
        Assert.True(MediaImport.LooksPartiallyCached(totalSeconds: 630.3, activeSeconds: 56.7, lastActiveSeconds: 56.7));
        // WeChat 10:30 video scrubbed up to 5:00 with uncached gaps inside.
        Assert.True(MediaImport.LooksPartiallyCached(totalSeconds: 630.3, activeSeconds: 215.0, lastActiveSeconds: 300.0));
        // Full 10:30 video with normal speech throughout.
        Assert.False(MediaImport.LooksPartiallyCached(totalSeconds: 630.3, activeSeconds: 630.1, lastActiveSeconds: 630.1));
        // 10-min lecture with 7.5 min talk and 2.5 min trailing silence (active ratio >= 60%).
        Assert.False(MediaImport.LooksPartiallyCached(totalSeconds: 600.0, activeSeconds: 450.0, lastActiveSeconds: 450.0));
        // Short clip (< 90s) never triggers.
        Assert.False(MediaImport.LooksPartiallyCached(totalSeconds: 60.0, activeSeconds: 10.0, lastActiveSeconds: 10.0));
        // Completely silent file falls through to normal empty-speech error.
        Assert.False(MediaImport.LooksPartiallyCached(totalSeconds: 300.0, activeSeconds: 0.0, lastActiveSeconds: 0.0));
    }

    [Fact]
    public async Task Pcm16WavSource_StreamsWrittenSamplesAndAppendsTrailingSilence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "HuiYi-wavsrc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var wav = Path.Combine(dir, "clip.wav");
            var input = new float[4000]; // 0.25 s at 16 kHz
            for (var i = 0; i < input.Length; i++) input[i] = i % 2 == 0 ? 0.5f : -0.5f;
            using (var writer = new Pcm16WavWriter(wav, 16000)) writer.Write(input);

            var received = new List<float>();
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string? err = null;
            using var src = new Pcm16WavSource(wav);
            src.Samples += chunk => { lock (received) received.AddRange(chunk); };
            src.Failed += m => { err = m; done.TrySetResult(); };
            src.Finished += () => done.TrySetResult();
            src.Start();

            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(err);
            // 4000 written samples + 32000 trailing silence samples (2.0 s at 16 kHz)
            Assert.Equal(4000 + 32000, received.Count);
            Assert.InRange(received[0], 0.49f, 0.51f);
            Assert.InRange(received[1], -0.51f, -0.49f);
            Assert.Equal(0f, received[^1]);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteLines_RemovesBatchPersistsOnceAndFiresChangedOnce()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-batch-del-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 1.0, Src = "第一句" });
                x.Lines.Add(new TranscriptLine { Id = "l2", T = 2.0, Src = "第二句" });
                x.Lines.Add(new TranscriptLine { Id = "l3", T = 3.0, Src = "第三句" });
                x.Lines.Add(new TranscriptLine { Id = "l4", T = 4.0, Src = "第四句" });
            });
            store.End();

            var changeEvents = 0;
            store.Changed += () => changeEvents++;

            Assert.Equal(0, store.DeleteLines(s.Id, ["", "  ", "missing"]));
            Assert.Equal(0, changeEvents);

            var removed = store.DeleteLines(s.Id, ["l2", "l4", "missing", ""]);
            Assert.Equal(2, removed);
            Assert.Equal(1, changeEvents);

            var reloaded = new SessionStore(dir).Snapshot(s.Id)!;
            Assert.Equal(["l1", "l3"], reloaded.Lines.Select(l => l.Id).ToArray());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteLinesAfter_ByTimestampAndByAnchorLineId_HandlesDuplicateTimestampsAndShortensEndedAt()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-trim-lines-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 10.0, End = 12.0, Src = "开场" });
                x.Lines.Add(new TranscriptLine { Id = "l2", T = 20.0, End = 22.0, Src = "同时间第一句" });
                x.Lines.Add(new TranscriptLine { Id = "l3", T = 20.0, End = 23.0, Src = "同时间第二句" });
                x.Lines.Add(new TranscriptLine { Id = "l4", T = 45.0, End = 48.0, Src = "末尾闲聊" });
            });
            store.End();
            store.Mutate(s.Id, x => x.EndedAt = x.StartedAt.AddSeconds(100));

            // Anchor on l3: keeps l1 and l2 (even though l2 shares T=20.0), deletes l3 and l4, and shortens EndedAt.
            var removed = store.DeleteLinesAfter(s.Id, cutoffSeconds: 20.0, fromLineId: "l3", shortenEndedAt: true);
            Assert.Equal(2, removed);

            var snap = new SessionStore(dir).Snapshot(s.Id)!;
            Assert.Equal(["l1", "l2"], snap.Lines.Select(l => l.Id).ToArray());
            // Remaining line ends at 22.0s (> 20.0s), so EndedAt clamps at 22.0s.
            Assert.Equal(22.0, snap.Duration.TotalSeconds, precision: 0);

            // Cutoff by timestamp (no anchor): removes l2 at T=20.0.
            var removed2 = store.DeleteLinesAfter(s.Id, cutoffSeconds: 20.0, fromLineId: null, shortenEndedAt: true);
            Assert.Equal(1, removed2);
            var snap2 = new SessionStore(dir).Snapshot(s.Id)!;
            Assert.Equal(["l1"], snap2.Lines.Select(l => l.Id).ToArray());
            Assert.Equal(20.0, snap2.Duration.TotalSeconds, precision: 0);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void DeleteLinesAfter_LiveSession_DoesNotSetEndedAt()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-live-trim-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 5.0, Src = "进行中第一句" });
                x.Lines.Add(new TranscriptLine { Id = "l2", T = 15.0, Src = "进行中第二句" });
            });

            var removed = store.DeleteLinesAfter(s.Id, cutoffSeconds: 10.0, shortenEndedAt: true);
            Assert.Equal(1, removed);
            var snap = store.Snapshot(s.Id)!;
            Assert.Null(snap.EndedAt);
            Assert.Single(snap.Lines);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ShortenEndedAt_RespectsRemainingLines()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-shorten-{Guid.NewGuid():N}");
        try
        {
            var store = new SessionStore(dir);
            var s = store.Begin();
            store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 10.0, End = 12.0, Src = "第一句" });
                x.Lines.Add(new TranscriptLine { Id = "l2", T = 30.0, End = 35.0, Src = "第二句" });
            });
            store.End();
            store.Mutate(s.Id, x => x.EndedAt = x.StartedAt.AddSeconds(120));

            // Even if audio is trimmed at 20s, EndedAt won't shrink below remaining line l2's End (35s).
            Assert.True(store.ShortenEndedAt(s.Id, 20.0));
            Assert.Equal(35.0, store.Snapshot(s.Id)!.Duration.TotalSeconds, precision: 0);

            // Calling again with smaller duration does not shrink further when l2 still remains.
            Assert.False(store.ShortenEndedAt(s.Id, 10.0));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TryParseClock_ParsesStandardAndFullWidthAndRejectsInvalid()
    {
        Assert.True(TranscriptExport.TryParseClock("00:00", out var s0));
        Assert.Equal(0.0, s0, precision: 3);

        Assert.True(TranscriptExport.TryParseClock("12:34", out var s1));
        Assert.Equal(12 * 60 + 34, s1, precision: 3);

        Assert.True(TranscriptExport.TryParseClock("1：42：06.5", out var s2));
        Assert.Equal(3600 + 42 * 60 + 6.5, s2, precision: 3);

        Assert.False(TranscriptExport.TryParseClock("", out _));
        Assert.False(TranscriptExport.TryParseClock("99", out _));
        Assert.False(TranscriptExport.TryParseClock("1:60:00", out _));
        Assert.False(TranscriptExport.TryParseClock("12:60", out _));
        Assert.False(TranscriptExport.TryParseClock("-1:00", out _));
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class StubFiniteAudioSource(bool finishOnStart = true, string? failMessage = null) : IFiniteAudioSource
    {
        public bool CanWait => true;
        public event Action<float[]>? Samples;
        public event Action<string>? Failed;
        public event Action? Finished;

        public void Start()
        {
            Samples?.Invoke(new float[160]);
            if (failMessage != null)
            {
                Failed?.Invoke(failMessage);
                return;
            }
            if (finishOnStart) Finished?.Invoke();
        }

        public void Stop() => Finished?.Invoke();
        public void Dispose() { }
    }
}
