using System.Buffers.Binary;
using HuiYi.Audio;
using HuiYi.Speech;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class WindowsPlatformTests : IDisposable
{
    private readonly string originalRoaming = Paths.Roaming;
    private readonly IKeyStore? originalBackend = AIKey.Backend;
    private readonly Func<Dictionary<string, string>> originalMeetingApps = MeetingController.DefaultMeetingApps;
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "huiyi-win-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Paths.Roaming = originalRoaming;
        AIKey.Backend = originalBackend;
        MeetingController.DefaultMeetingApps = originalMeetingApps;
        if (Directory.Exists(tempDir))
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void ModuleInitializerRegistersDpapiKeyStoreAndMicUsers()
    {
        WindowsPlatform.EnsureRegistered();
        Assert.IsType<DpapiKeyStore>(AIKey.Backend);
        Assert.Equal((Func<Dictionary<string, string>>)MicUsers.InCall, MeetingController.DefaultMeetingApps);
    }

    [Fact]
    public void DpapiKeyStoreRoundTripsEncryptsAndHandlesInvalidFiles()
    {
        Paths.Roaming = tempDir;
        var store = new DpapiKeyStore();
        AIKey.Backend = store;

        Assert.Null(AIKey.Read("deepseek"));
        Assert.True(AIKey.Save("deepseek", "sk-win-dpapi-secret"));
        Assert.Equal("sk-win-dpapi-secret", AIKey.Read("deepseek"));

        var keyFile = Path.Combine(tempDir, "keys", "deepseek.key");
        Assert.True(File.Exists(keyFile));
        Assert.DoesNotContain("sk-win-dpapi-secret", File.ReadAllText(keyFile));

        // Corrupt bytes must not throw through AIKey.Read; returns null safely.
        File.WriteAllBytes(keyFile, [1, 2, 3, 4, 5]);
        AIKey.Backend = store; // clear cache
        Assert.Null(AIKey.Read("deepseek"));

        AIKey.Remove("deepseek");
        Assert.False(File.Exists(keyFile));
        Assert.Null(AIKey.Read("deepseek"));
    }

    [Fact]
    public void ResamplerToMonoFloatConvertsPcm16Pcm32AndFloat32()
    {
        // Stereo 16-bit PCM: (+16384, -8192) => average +4096 / 32768 = 0.125f
        var pcm16 = new byte[4];
        BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(0, 2), 16384);
        BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(2, 2), -8192);
        var m16 = Resampler.ToMonoFloat(pcm16, channels: 2, bitsPerSample: 16, isFloat: false);
        Assert.Single(m16);
        Assert.Equal(4096f / 32768f, m16[0], 5);

        // Mono 32-bit PCM: +0.5f
        var pcm32 = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(pcm32, 1 << 30);
        var m32 = Resampler.ToMonoFloat(pcm32, channels: 1, bitsPerSample: 32, isFloat: false);
        Assert.Single(m32);
        Assert.Equal(0.5f, m32[0], 5);

        // Stereo 32-bit IEEE float: (0.25f, 0.75f) => 0.5f
        var flt = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(flt.AsSpan(0, 4), 0.25f);
        BinaryPrimitives.WriteSingleLittleEndian(flt.AsSpan(4, 4), 0.75f);
        var mf = Resampler.ToMonoFloat(flt, channels: 2, bitsPerSample: 32, isFloat: true);
        Assert.Single(mf);
        Assert.Equal(0.5f, mf[0], 5);

        Assert.Throws<ArgumentOutOfRangeException>(() => Resampler.ToMonoFloat(pcm16, 0, 16, false));
        Assert.Throws<NotSupportedException>(() => Resampler.ToMonoFloat(pcm16, 1, 24, false));
    }

    [Fact]
    public void WaveFormatExtensionsMatchPureConverter()
    {
        var floatFmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        // NAudio's WaveFormatExtensible(rate, 32, ch) uses KSDATAFORMAT_SUBTYPE_IEEE_FLOAT.
        var extFloatFmt = new WaveFormatExtensible(48000, 32, 2);
        var pcm32Fmt = new WaveFormat(48000, 32, 1);
        var pcm16Fmt = new WaveFormat(16000, 16, 1);

        var flt = new byte[8];
        BinaryPrimitives.WriteSingleLittleEndian(flt.AsSpan(0, 4), -0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(flt.AsSpan(4, 4), 0.5f);
        Assert.Equal([0f], floatFmt.ToMonoFloat(flt, flt.Length));
        Assert.Equal([0f], extFloatFmt.ToMonoFloat(flt, flt.Length));

        var pcm32 = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(pcm32, 1 << 30);
        Assert.Equal([0.5f], pcm32Fmt.ToMonoFloat(pcm32, pcm32.Length));

        var pcm16 = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(pcm16, 16384);
        Assert.Equal([0.5f], pcm16Fmt.ToMonoFloat(pcm16, pcm16.Length));
    }

    [Fact]
    public async Task FileSourceDecodesTemporaryWavFileAndSignalsFinished()
    {
        Directory.CreateDirectory(tempDir);
        var wavPath = Path.Combine(tempDir, "sample.wav");
        using (var writer = new Pcm16WavWriter(wavPath, Recognizer.SampleRate))
        {
            writer.Write(Enumerable.Repeat(0.25f, Recognizer.SampleRate / 5).ToArray());
        }

        using var source = new FileSource(wavPath, realTime: false);
        var totalSamples = 0;
        string? error = null;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Samples += chunk => Interlocked.Add(ref totalSamples, chunk.Length);
        source.Failed += m => { error = m; finished.TrySetResult(); };
        source.Finished += () => finished.TrySetResult();

        source.Start();
        var done = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(finished.Task, done);
        Assert.Null(error);
        Assert.True(totalSamples >= Recognizer.SampleRate / 5);
    }

    [Fact]
    public void TrimAfter_TrimsM4aAndWavAndDeletesWhenCutoffZero()
    {
        var sessionDir = Path.Combine(tempDir, "session-trim");
        Directory.CreateDirectory(sessionDir);
        var wavSrc = Path.Combine(tempDir, "src-3s.wav");
        using (var w = new Pcm16WavWriter(wavSrc, 16000))
        {
            w.Write(Enumerable.Range(0, 16000 * 3).Select(i => MathF.Sin(i * 0.04f) * 0.25f).ToArray());
        }

        var archived = WindowsAudioArchive.CompressToLocalArchive(sessionDir, [wavSrc]);
        Assert.NotNull(archived);
        Assert.True(
            archived!.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
            || archived.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));

        var res = WindowsAudioArchive.TrimAfter(sessionDir, 1.2);
        Assert.True(res.Success, res.ErrorMessage);
        Assert.False(res.RemovedAll);
        Assert.NotNull(res.AudioPath);
        Assert.True(File.Exists(res.AudioPath));

        using (var player = new LocalAudioPlayer())
        {
            Assert.True(player.Load(res.AudioPath!));
            Assert.InRange(player.DurationSeconds, 0.6, 2.0);
        }

        var delRes = WindowsAudioArchive.TrimAfter(sessionDir, 0.05);
        Assert.True(delRes.Success);
        Assert.True(delRes.RemovedAll);
        Assert.Null(delRes.AudioPath);
        Assert.Null(AudioArchive.FindAudioFile(sessionDir));

        var wavDirect = Path.Combine(sessionDir, "audio.wav");
        File.Copy(wavSrc, wavDirect, overwrite: true);
        var wavRes = WindowsAudioArchive.TrimAfter(sessionDir, 1.5);
        Assert.True(wavRes.Success, wavRes.ErrorMessage);
        Assert.False(wavRes.RemovedAll);
        Assert.Equal(wavDirect, wavRes.AudioPath);
        Assert.Equal(44 + 24000 * 2, new FileInfo(wavDirect).Length);
    }

    [Fact]
    public void LocalAudioPlayer_LoadsSeeksPausesAndResumesCleanly()
    {
        var sessionDir = Path.Combine(tempDir, "session-player");
        Directory.CreateDirectory(sessionDir);
        var wavSrc = Path.Combine(tempDir, "src-2s.wav");
        using (var w = new Pcm16WavWriter(wavSrc, 16000))
        {
            w.Write(Enumerable.Range(0, 16000 * 2).Select(i => MathF.Sin(i * 0.04f) * 0.2f).ToArray());
        }

        var archived = WindowsAudioArchive.CompressToLocalArchive(sessionDir, [wavSrc]);
        Assert.NotNull(archived);
        Assert.True(
            archived!.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
            || archived.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(sessionDir, "audio.tmp.m4a")));

        using var player = new LocalAudioPlayer();
        Assert.True(player.Load(archived!));
        Assert.True(player.IsLoaded);
        Assert.False(player.IsPlaying);
        Assert.True(player.DurationSeconds > 1.5);

        player.Seek(0.8);
        Assert.InRange(player.PositionSeconds, 0.7, 0.95);

        if (HasAudioOutputDevice())
        {
            Assert.True(player.Play(), player.LastError);
            Assert.True(player.IsPlaying);
            Thread.Sleep(250);
            Assert.True(player.PositionSeconds > 0.85);

            player.Pause();
            Assert.False(player.IsPlaying);

            Assert.True(player.PlayFrom(archived!, 0.2), player.LastError);
            Assert.True(player.IsPlaying);
            Thread.Sleep(250);
            Assert.True(player.PositionSeconds > 0.25);
        }
        else
        {
            Assert.False(player.Play());
            Assert.False(player.IsPlaying);
            Assert.False(string.IsNullOrEmpty(player.LastError));
        }
    }

    [Fact]
    public void TrimAfter_PreservesTitledRecordingFilename()
    {
        var sessionDir = Path.Combine(tempDir, "session-trim-titled");
        Directory.CreateDirectory(sessionDir);
        var wavSrc = Path.Combine(tempDir, "src-titled-3s.wav");
        using (var w = new Pcm16WavWriter(wavSrc, 16000))
        {
            w.Write(Enumerable.Range(0, 16000 * 3).Select(i => MathF.Sin(i * 0.05f) * 0.25f).ToArray());
        }

        var titledWav = Path.Combine(sessionDir, "项目评审_2026-12-28.wav");
        File.Copy(wavSrc, titledWav, overwrite: true);
        var wavRes = WindowsAudioArchive.TrimAfter(sessionDir, 1.5);
        Assert.True(wavRes.Success, wavRes.ErrorMessage);
        Assert.False(wavRes.RemovedAll);
        Assert.Equal(titledWav, wavRes.AudioPath);
        Assert.Equal(titledWav, AudioArchive.FindAudioFile(sessionDir));
        Assert.Equal(44 + 24000 * 2, new FileInfo(titledWav).Length);

        var archived = WindowsAudioArchive.CompressToLocalArchive(sessionDir, [wavSrc]);
        Assert.NotNull(archived);
        var titledM4a = Path.Combine(sessionDir, "项目评审_2026-12-28" + Path.GetExtension(archived));
        if (!string.Equals(archived, titledM4a, StringComparison.OrdinalIgnoreCase))
            File.Move(archived!, titledM4a, overwrite: true);
        File.Delete(titledWav);

        var res = WindowsAudioArchive.TrimAfter(sessionDir, 1.2);
        Assert.True(res.Success, res.ErrorMessage);
        Assert.False(res.RemovedAll);
        Assert.NotNull(res.AudioPath);
        Assert.StartsWith("项目评审_2026-12-28", Path.GetFileNameWithoutExtension(res.AudioPath!));
        Assert.Equal(res.AudioPath, AudioArchive.FindAudioFile(sessionDir));
    }

    [Fact]
    public async Task AudioDeviceSwitchCoordinator_SwitchesOnlyWhenDefaultDeviceChanges()
    {
        var desired = "dev-a";
        var opened = new List<(int Token, string Device)>();
        var stops = 0;
        AudioDeviceSwitchCoordinator? coord = null;
        coord = new AudioDeviceSwitchCoordinator(
            () => desired,
            token =>
            {
                opened.Add((token, desired));
                coord!.MarkOpened(token, desired);
                return true;
            },
            () => stops++,
            debounceMs: 25,
            retryDelaysMs: [20, 20]);

        var t0 = coord.StartAndBeginSession();
        coord.MarkOpened(t0, "dev-a");

        // Same device ID: no stop or reopen glitch.
        coord.NotifyDeviceChanged();
        await Task.Delay(120);
        Assert.Equal(0, stops);
        Assert.Empty(opened);
        Assert.True(coord.IsCurrentCapture(t0));

        // Different device ID: switches once and retires old capture token.
        desired = "dev-b";
        coord.NotifyDeviceChanged();
        await Task.Delay(120);
        Assert.Equal(1, stops);
        Assert.Single(opened);
        Assert.Equal("dev-b", opened[0].Device);
        Assert.False(coord.IsCurrentCapture(t0));
        Assert.True(coord.IsCurrentCapture(opened[0].Token));
        Assert.Equal("dev-b", coord.CurrentDeviceId);
        coord.Dispose();
    }

    [Fact]
    public async Task AudioDeviceSwitchCoordinator_CoalescesRapidDeviceChanges()
    {
        var desired = "dev-1";
        var opens = 0;
        var stops = 0;
        AudioDeviceSwitchCoordinator? coord = null;
        coord = new AudioDeviceSwitchCoordinator(
            () => desired,
            token =>
            {
                Interlocked.Increment(ref opens);
                coord!.MarkOpened(token, desired);
                return true;
            },
            () => Interlocked.Increment(ref stops),
            debounceMs: 60,
            retryDelaysMs: [20]);

        var t0 = coord.StartAndBeginSession();
        coord.MarkOpened(t0, "dev-0");

        for (var i = 1; i <= 5; i++)
        {
            desired = $"dev-{i}";
            coord.NotifyDeviceChanged();
            await Task.Delay(15);
        }
        await Task.Delay(180);

        Assert.Equal(1, stops);
        Assert.Equal(1, opens);
        Assert.Equal("dev-5", coord.CurrentDeviceId);
        coord.Dispose();
    }

    [Fact]
    public async Task AudioDeviceSwitchCoordinator_IgnoresStaleCaptureStoppedAndCancelsOnStop()
    {
        var opens = 0;
        var stops = 0;
        AudioDeviceSwitchCoordinator? coord = null;
        coord = new AudioDeviceSwitchCoordinator(
            () => "dev-a",
            token =>
            {
                Interlocked.Increment(ref opens);
                coord!.MarkOpened(token, "dev-a");
                return true;
            },
            () => Interlocked.Increment(ref stops),
            debounceMs: 25,
            retryDelaysMs: [25]);

        var t0 = coord.StartAndBeginSession();
        coord.MarkOpened(t0, "dev-a");

        // Stale token callback must be completely ignored.
        coord.NotifyCaptureStopped(t0 - 1, delayMs: 10);
        await Task.Delay(80);
        Assert.Equal(0, stops);
        Assert.Equal(0, opens);

        // Pending switch must cancel cleanly on Stop().
        coord.NotifyCaptureStopped(t0, delayMs: 80);
        coord.Stop();
        await Task.Delay(160);
        Assert.Equal(0, stops);
        Assert.Equal(0, opens);
        coord.Dispose();
    }

    [Fact]
    public async Task AudioDeviceSwitchCoordinator_RetriesTransientOpenFailureThenRecovers()
    {
        var attempts = 0;
        var recovered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AudioDeviceSwitchCoordinator? coord = null;
        coord = new AudioDeviceSwitchCoordinator(
            () => "dev-bt",
            token =>
            {
                var n = Interlocked.Increment(ref attempts);
                if (n < 3) return false;
                coord!.MarkOpened(token, "dev-bt");
                recovered.TrySetResult(true);
                return true;
            },
            () => { },
            debounceMs: 15,
            retryDelaysMs: [20, 20, 20]);

        var t0 = coord.StartAndBeginSession();
        coord.MarkOpened(t0, "dev-old");
        coord.NotifyDeviceChanged();

        var completed = await Task.WhenAny(recovered.Task, Task.Delay(1000));
        Assert.Same(recovered.Task, completed);
        Assert.Equal(3, attempts);
        Assert.Equal("dev-bt", coord.CurrentDeviceId);
        coord.Dispose();
    }

    [Fact]
    public void FindActiveLineIndex_MatchesLyricPlaybackAndScrubbing()
    {
        double[] ts = [2.0, 5.0, 12.5, 20.0];

        Assert.Equal(-1, HuiYi.App.MainWindow.FindActiveLineIndex([], 0.0));
        Assert.Equal(-1, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 0.5, clampToFirst: false));
        Assert.Equal(0, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 0.5, clampToFirst: true));
        Assert.Equal(0, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 1.9, clampToFirst: false));
        Assert.Equal(1, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 5.0));
        Assert.Equal(1, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 10.2));
        Assert.Equal(2, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 12.4));
        Assert.Equal(3, HuiYi.App.MainWindow.FindActiveLineIndex(ts, 99.0));
    }

    [Fact]
    public void LineDeleteFlow_StepExitClearsSelectionFirstThenExitsMode()
    {
        Assert.Equal((false, false), HuiYi.App.LineDeleteFlow.StepExit(inMode: false, hasSelection: false));
        Assert.Equal((false, false), HuiYi.App.LineDeleteFlow.StepExit(inMode: false, hasSelection: true));
        Assert.Equal((true, true), HuiYi.App.LineDeleteFlow.StepExit(inMode: true, hasSelection: true));
        Assert.Equal((false, false), HuiYi.App.LineDeleteFlow.StepExit(inMode: true, hasSelection: false));
    }

    [Fact]
    public void LineDeleteFlow_ComputeRangeBoundsHandlesForwardBackwardAndSingleLine()
    {
        string[] ids = ["a", "b", "c", "d"];

        Assert.Null(HuiYi.App.LineDeleteFlow.ComputeRangeBounds([], "a", "b"));
        Assert.Null(HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, null, "b"));
        Assert.Null(HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, "missing", "b"));
        Assert.Equal((1, 1), HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, "b", null));
        Assert.Equal((1, 1), HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, "b", "b"));
        Assert.Equal((1, 3), HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, "b", "d"));
        Assert.Equal((1, 3), HuiYi.App.LineDeleteFlow.ComputeRangeBounds(ids, "d", "b"));
    }

    [Fact]
    public void LineVM_Sync_SupportsNewestFirstIncrementallyWithoutFlippingOrder()
    {
        var session = new Session
        {
            StartedAt = new DateTime(2026, 12, 28, 10, 0, 0, DateTimeKind.Utc),
            Lines =
            [
                new TranscriptLine { Id = "L1", T = 1, Src = "第一句" },
                new TranscriptLine { Id = "L2", T = 2, Src = "第二句" },
                new TranscriptLine { Id = "L3", T = 3, Src = "第三句" },
            ],
        };
        var vms = new System.Collections.ObjectModel.ObservableCollection<HuiYi.App.LineVM>();
        var events = new List<System.Collections.Specialized.NotifyCollectionChangedEventArgs>();
        vms.CollectionChanged += (_, e) => events.Add(e);

        HuiYi.App.LineVM.Sync(vms, session, newestFirst: true);
        Assert.Equal(["L3", "L2", "L1"], vms.Select(v => v.Id));

        events.Clear();
        session.Lines.Add(new TranscriptLine { Id = "L4", T = 4, Src = "第四句" });
        HuiYi.App.LineVM.Sync(vms, session, newestFirst: true);
        Assert.Equal(["L4", "L3", "L2", "L1"], vms.Select(v => v.Id));
        var added = Assert.Single(events);
        Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Add, added.Action);
        Assert.Equal(0, added.NewStartingIndex);

        events.Clear();
        session.Lines[1].Src = "第二句（改）";
        HuiYi.App.LineVM.Sync(vms, session, newestFirst: true);
        Assert.Empty(events);
        Assert.Equal("第二句（改）", vms.Single(v => v.Id == "L2").Src);

        session.Lines.RemoveAll(l => l.Id == "L2");
        HuiYi.App.LineVM.Sync(vms, session, newestFirst: true);
        Assert.Equal(["L4", "L3", "L1"], vms.Select(v => v.Id));

        HuiYi.App.LineVM.Sync(vms, session, newestFirst: false);
        Assert.Equal(["L1", "L3", "L4"], vms.Select(v => v.Id));
    }

    private static bool HasAudioOutputDevice()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            if (enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Count > 0)
                return true;
        }
        catch { }
        try { return WaveOut.DeviceCount > 0; }
        catch { return false; }
    }
}
