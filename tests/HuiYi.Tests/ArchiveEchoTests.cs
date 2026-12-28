#if WINDOWS
using System.Runtime.InteropServices;
using HuiYi.Audio;
using NAudio.Wave;

namespace HuiYi.Tests;

public sealed class ArchiveEchoTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("huiyi archive echo ");
    private string PathFor(string name) => Path.Combine(root.FullName, name + ".wav");

    private static string BundledLibrary => Path.Combine(AppContext.BaseDirectory, "huiyi_aec.dll");

    public sealed class DllFactAttribute : FactAttribute
    {
        public DllFactAttribute()
        {
            if (!File.Exists(BundledLibrary))
                Skip = "Build artifacts/EchoAec/huiyi_aec.dll with tools/EchoAec/build.py to run the native DLL tests.";
        }
    }

    [Fact]
    public void UsesOnlyTheCleanMicAndLeavesBothOriginalsIntact()
    {
        var render = WriteMono("render", 16000, [1000, 1000, 1000]);
        var mic = WriteMono("mic", 16000, [9000, 9000]);
        var output = PathFor("output");
        var mixer = new ArchiveEchoCancellation((r, m, _) =>
        {
            Assert.Equal(new short[] { 1000, 1000, 1000 }, r);
            Assert.Equal(new short[] { 9000, 9000, 0 }, m);
            return (ArchiveEchoCancellation.Result.Applied, [0, 0, 0]);
        });
        Assert.True(mixer.Mix([render, mic], output, default));
        Assert.Equal(new short[] { 999, 999, 999 }, Read(output));
        Assert.Equal(new short[] { 1000, 1000, 1000 }, Read(render));
        Assert.Equal(new short[] { 9000, 9000 }, Read(mic));
        Assert.Empty(root.GetDirectories());
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("error")]
    [InlineData("length")]
    [InlineData("throw")]
    [InlineData("silent")]
    [InlineData("empty")]
    [InlineData("cancel")]
    public void FallsBackToTheIdenticalOriginalMix(string failure)
    {
        var render = WriteMono("render", 16000, failure is "silent" ? [0, 0] : failure is "empty" ? [] : [1000, 1000]);
        var mic = WriteMono("mic", 16000, [3000, 4000, 5000]);
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, mic], expected));
        using var cancel = new CancellationTokenSource();
        var calls = 0;
        var mixer = failure switch
        {
            "missing" => ArchiveEchoCancellation.FromLibrary(Path.Combine(root.FullName, "not installed.dll")),
            "corrupt" => ArchiveEchoCancellation.FromLibrary(WriteCorruptLibrary()),
            _ => new ArchiveEchoCancellation((_, _, token) =>
            {
                calls++;
                switch (failure)
                {
                    case "throw": throw new DllNotFoundException("native failure");
                    case "cancel": cancel.Cancel(); throw new OperationCanceledException(token);
                }
                return failure switch
                {
                    "error" => (ArchiveEchoCancellation.Result.DllError, null),
                    "length" => (ArchiveEchoCancellation.Result.Applied, new short[2]),
                    _ => (ArchiveEchoCancellation.Result.Applied, new short[] { 0, 0, 0 }),
                };
            }),
        };
        Assert.True(mixer.Mix([render, mic], actual, cancel.Token));
        Assert.Equal(failure is "silent" or "empty" or "missing" or "corrupt" ? 0 : 1, calls);
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public void MissingBundledLibraryUsesTheOriginalMix()
    {
        var render = WriteMono("render", 16000, [1000]);
        var mic = WriteMono("mic", 16000, [2000]);
        var mixer = ArchiveEchoCancellation.FromLibrary(Path.Combine(root.FullName, "not installed.dll"));
        var output = PathFor("output");
        Assert.True(mixer.Mix([render, mic], output, default));
        Assert.Equal(new short[] { 2999 }, Read(output));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public async Task CancellationStopsWaitingForTheNativeCallAndKeepsTheOriginalMix()
    {
        var render = WriteMono("render", 16000, [1000, 1000]);
        var mic = WriteMono("mic", 16000, [2000, 2000]);
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, mic], expected));
        using var cancel = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var marker = Path.Combine(root.FullName, "render" + ArchiveEchoCancellation.MarkerSuffix);
        var mixer = new ArchiveEchoCancellation((_, _, _) =>
        {
            // Simulates a native call that cannot be interrupted once started.
            started.Set();
            release.Wait(TimeSpan.FromSeconds(20));
            return (ArchiveEchoCancellation.Result.Applied, new short[] { 0, 0 });
        });
        var run = Task.Run(() => mixer.Mix([render, mic], actual, cancel.Token));
        try
        {
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            cancel.Cancel();
            // Mix stops waiting and writes the fallback while the worker and its recovery marker remain active.
            Assert.True(await run.WaitAsync(TimeSpan.FromSeconds(8)));
            Assert.True(File.Exists(marker));
            Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        }
        finally { release.Set(); }
        Assert.True(SpinWait.SpinUntil(() => !File.Exists(marker), TimeSpan.FromSeconds(8)));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public void TimeoutStopsWaitingForADllThatNeverReturnsAndKeepsTheOriginalMix()
    {
        var render = WriteMono("render", 16000, [1000, 1000]);
        var mic = WriteMono("mic", 16000, [2000, 2000]);
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, mic], expected));
        using var release = new ManualResetEventSlim();
        var mixer = new ArchiveEchoCancellation((_, _, _) =>
        {
            // A native call cannot be interrupted mid-call; Mix must give up waiting on its own.
            release.Wait(TimeSpan.FromSeconds(15));
            return (ArchiveEchoCancellation.Result.Applied, new short[] { 0, 0 });
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(mixer.Mix([render, mic], actual, default));
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.5, 8);
        release.Set();
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public void DownmixesStereoResamplesBothRatesAndPadsOnlyTheTail()
    {
        // Two quiet starts; the two tone centres are exactly 30 ms apart on the same timeline.
        var render = PathFor("stereo");
        using (var stereo = new WaveFileWriter(render, new WaveFormat(48000, 16, 2)))
            for (var i = 0; i < 4800; i++)
            {
                stereo.WriteSample(i is >= 948 and < 972 ? 0.5f : 0);
                stereo.WriteSample(i is >= 948 and < 972 ? 0.25f : 0);
            }
        var mic = WriteMono("mic", 8000, Enumerable.Range(0, 640)
            .Select(i => (short)(i is >= 398 and < 402 ? 8000 : 0)).ToArray());
        var output = PathFor("output");
        var tested = false;
        var mixer = new ArchiveEchoCancellation((r, m, _) =>
        {
            Assert.Equal(1600, r.Length);
            Assert.Equal(1600, m.Length);
            Assert.InRange(Array.IndexOf(r, r.Max()), 310, 325);
            Assert.InRange(r.Max(), 11_000, 14_000); // Average of the two channels, not their sum.
            Assert.InRange(Array.IndexOf(m, m.Max()), 790, 805);
            Assert.All(m[1280..], sample => Assert.Equal(0, sample));
            tested = true;
            return (ArchiveEchoCancellation.Result.Applied, (short[])m.Clone());
        });
        Assert.True(mixer.Mix([render, mic], output, default));
        Assert.True(tested);
        Assert.Equal(1600, Read(output).Length);
    }

    [DllFact]
    public void NativeDllCleansTheMicAndReturnsTheSameLength()
    {
        // 6 s of render noise and a delayed, attenuated copy as the mic track.
        const int length = 6 * 16000, lag = 960;
        var random = new Random(71);
        var render = new short[length];
        var mic = new short[length];
        double filtered = 0;
        for (var i = 0; i < length; i++)
        {
            var white = random.NextDouble() * 2 - 1;
            filtered += 0.25 * (white - filtered);
            render[i] = (short)(filtered * 14000);
            if (i >= lag) mic[i] = (short)(render[i - lag] * 0.6);
        }
        var renderPath = WriteSamples("render", render);
        var micPath = WriteSamples("mic", mic);
        var output = PathFor("output");
        var direct = PathFor("direct");
        Assert.True(ArchiveEchoCancellation.Bundled.Mix([renderPath, micPath], output, default));
        var product = Read(output);
        Assert.Equal(length, product.Length);
        // The same two tracks through the raw export give the same cleaned mic track.
        var clean = new short[length];
        var function = ArchiveEchoCancellation.Native.Get(BundledLibrary);
        Assert.Equal(0, ArchiveEchoCancellation.Native.Call(function, ArchiveEchoCancellation.Native.FullMode,
            render, mic, clean));
        var cleanPath = PathFor("clean");
        using (var cleanWriter = new Pcm16WavWriter(cleanPath))
            cleanWriter.WritePcm16(MemoryMarshal.AsBytes(clean.AsSpan()));
        var mixed = PathFor("mixed");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([renderPath, cleanPath], mixed));
        Assert.Equal(Read(mixed), product);
        Assert.Equal(render, Read(renderPath));
        Assert.Equal(mic, Read(micPath));
        Assert.Empty(root.GetDirectories());
    }

    [DllFact]
    public void NativeDllRejectsBadArgumentsWithoutTouchingTheOutput()
    {
        var function = ArchiveEchoCancellation.Native.Get(BundledLibrary);
        var samples = new short[160];
        var output = Enumerable.Repeat((short)1234, 160).ToArray();
        var render = samples;
        var mic = samples;
        var renderHandle = GCHandle.Alloc(render, GCHandleType.Pinned);
        var micHandle = GCHandle.Alloc(mic, GCHandleType.Pinned);
        var outputHandle = GCHandle.Alloc(output, GCHandleType.Pinned);
        try
        {
            var r = renderHandle.AddrOfPinnedObject();
            var m = micHandle.AddrOfPinnedObject();
            var o = outputHandle.AddrOfPinnedObject();
            Assert.NotEqual(0, function(-1, r, m, 160, o));
            Assert.NotEqual(0, function(2, r, m, 160, o));
            Assert.NotEqual(0, function(1, IntPtr.Zero, m, 160, o));
            Assert.NotEqual(0, function(1, r, IntPtr.Zero, 160, o));
            Assert.NotEqual(0, function(1, r, m, 0, o));
            Assert.NotEqual(0, function(1, r, m, -1, o));
            Assert.NotEqual(0, function(1, r, m, 160, IntPtr.Zero));
            Assert.All(output, sample => Assert.Equal(1234, sample));
            // Managed guard: unequal lengths never reach the native ABI.
            Assert.NotEqual(0, ArchiveEchoCancellation.Native.Call(function, 1, samples, new short[160], new short[159]));
            // One full 10 ms frame in linear mode still succeeds and writes the output buffer.
            Assert.Equal(0, function(0, r, m, 160, o));
        }
        finally
        {
            outputHandle.Free();
            micHandle.Free();
            renderHandle.Free();
        }
    }

    [DllFact]
    public void NativeDllCanRunSeveralCallsConcurrently()
    {
        const int length = 16000, lag = 960;
        var random = new Random(9);
        var render = new short[length];
        var mic = new short[length];
        double filtered = 0;
        for (var i = 0; i < length; i++)
        {
            var white = random.NextDouble() * 2 - 1;
            filtered += 0.25 * (white - filtered);
            render[i] = (short)(filtered * 14000);
            if (i >= lag) mic[i] = (short)(render[i - lag] * 0.6);
        }
        var expected = new short[length];
        var function = ArchiveEchoCancellation.Native.Get(BundledLibrary);
        Assert.Equal(0, ArchiveEchoCancellation.Native.Call(function, ArchiveEchoCancellation.Native.FullMode,
            render, mic, expected));
        var results = new short[4][];
        Parallel.For(0, results.Length, i =>
        {
            var clean = new short[length];
            Assert.Equal(0, ArchiveEchoCancellation.Native.Call(function, ArchiveEchoCancellation.Native.FullMode,
                (short[])render.Clone(), (short[])mic.Clone(), clean));
            results[i] = clean;
        });
        Assert.All(results, clean => Assert.Equal(expected, clean));
    }

    [Fact]
    public void MeetingArchiveUsesEchoOnlyWhenSwitchedOnAndHonorsCancellation()
    {
        var render = WriteMono("render", 16000, [1000, 1000, 1000]);
        var mic = WriteMono("mic", 16000, [2000, 2000, 2000]);
        var calls = 0;
        var echo = new ArchiveEchoCancellation((_, _, _) =>
        {
            calls++;
            return (ArchiveEchoCancellation.Result.Applied, [0, 0, 0]);
        });
        var settings = new AppSettings { ReduceArchiveEcho = true };
        var on = WindowsAudioArchive.CompressMeetingArchive(Path.Combine(root.FullName, "echo-on"),
            [render, mic], settings, default, echo);
        Assert.True(File.Exists(on));
        Assert.Equal(1, calls);

        settings.ReduceArchiveEcho = false;
        var off = WindowsAudioArchive.CompressMeetingArchive(Path.Combine(root.FullName, "echo-off"),
            [render, mic], settings, default, echo);
        Assert.True(File.Exists(off));
        Assert.Equal(1, calls);

        settings.ReduceArchiveEcho = true;
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var cancelled = WindowsAudioArchive.CompressMeetingArchive(Path.Combine(root.FullName, "cancelled"),
            [render, mic], settings, cancel.Token, echo);
        Assert.True(File.Exists(cancelled));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("truncated")]
    public void CorruptOrTruncatedTrackFallsBackToTheOriginalMix(string damage)
    {
        var render = WriteMono("render", 16000, [1000, 1000, 1000, 1000]);
        var micPath = WriteMono("mic", 16000, [2000, 3000, 4000, 5000]);
        if (damage == "garbage") File.WriteAllBytes(micPath, Enumerable.Repeat((byte)0x5A, 200).ToArray());
        else
        {
            var bytes = File.ReadAllBytes(micPath);
            File.WriteAllBytes(micPath, bytes[..^4]); // header still declares all four samples
        }
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, micPath], expected));
        var calls = 0;
        var mixer = new ArchiveEchoCancellation((_, _, _) =>
        {
            calls++;
            return (ArchiveEchoCancellation.Result.Applied, [0, 0]);
        });
        Assert.True(mixer.Mix([render, micPath], actual, default));
        Assert.Equal(0, calls);
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Empty(root.GetDirectories());
    }

    [DllFact]
    public void NativeDllErrorCodeFallsBackThroughMix()
    {
        var render = WriteMono("render", 16000, [1000, 1000, 1000, 1000]);
        var mic = WriteMono("mic", 16000, [2000, 3000, 4000, 5000]);
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, mic], expected));
        // Mode 99 is rejected by the real DLL with error code 1; Mix must fall back to the original tracks.
        var mixer = ArchiveEchoCancellation.FromLibrary(BundledLibrary, mode: 99);
        Assert.True(mixer.Mix([render, mic], actual, default));
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.Empty(root.GetDirectories());
    }

    [Fact]
    public void EchoMarkerExistsOnlyWhileProcessingAndIsRemovedOnFallback()
    {
        var dir = root.CreateSubdirectory("recordings");
        var render = Path.Combine(dir.FullName, "20261201-100000-aaaa.wav");
        var mic = Path.Combine(dir.FullName, "20261201-100000-aaaa-mic.wav");
        using (var writer = new Pcm16WavWriter(render, 16000))
            writer.WritePcm16(MemoryMarshal.AsBytes(new short[] { 1000, 1000 }.AsSpan()));
        using (var writer = new Pcm16WavWriter(mic, 16000))
            writer.WritePcm16(MemoryMarshal.AsBytes(new short[] { 2000, 2000 }.AsSpan()));
        var marker = Path.Combine(dir.FullName, "20261201-100000-aaaa" + ArchiveEchoCancellation.MarkerSuffix);
        var sawMarker = false;
        var mixer = new ArchiveEchoCancellation((_, _, _) =>
        {
            sawMarker = File.Exists(marker);
            return (ArchiveEchoCancellation.Result.DllError, null);
        });
        Assert.True(mixer.Mix([render, mic], PathFor("output"), default));
        Assert.True(sawMarker);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public void StartupWithInterruptedEchoMarkerKeepsRawTracksAndTurnsEchoOff()
    {
        var recordings = root.CreateSubdirectory("recordings").FullName;
        var render = Path.Combine(recordings, "20261201-100000-aaaa.wav");
        var mic = Path.Combine(recordings, "20261201-100000-aaaa-mic.wav");
        File.WriteAllBytes(render, [1, 2, 3]);
        File.WriteAllBytes(mic, [4, 5, 6]);
        File.WriteAllText(Path.Combine(recordings, "20261201-100000-aaaa" + ArchiveEchoCancellation.MarkerSuffix), "");
        var settings = new AppSettings { ReduceArchiveEcho = true };
        Assert.True(ArchiveEchoCancellation.PrepareRecordingsOnStartup(recordings, settings, out var changed));
        Assert.True(changed);
        Assert.False(settings.ReduceArchiveEcho);
        Assert.False(Directory.Exists(recordings));
        var kept = Directory.GetDirectories(root.FullName, "recordings.recovered-*").Single();
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(kept, "20261201-100000-aaaa.wav")));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Path.Combine(kept, "20261201-100000-aaaa-mic.wav")));

        // A normal start still clears an old recordings folder that has no marker.
        var normal = root.CreateSubdirectory("normal-recordings").FullName;
        File.WriteAllBytes(Path.Combine(normal, "x.wav"), [9]);
        var fresh = new AppSettings { ReduceArchiveEcho = true };
        Assert.False(ArchiveEchoCancellation.PrepareRecordingsOnStartup(normal, fresh, out var changedAgain));
        Assert.False(changedAgain);
        Assert.True(fresh.ReduceArchiveEcho);
        Assert.False(Directory.Exists(normal));
    }

    [Fact]
    public void TimeoutScalesWithLengthAndOversizedTracksSkipEcho()
    {
        Assert.True(ArchiveEchoCancellation.TimeoutFor(45L * 60 * 16000) >= TimeSpan.FromSeconds(60));
        Assert.True(ArchiveEchoCancellation.TimeoutFor(3L * 3600 * 16000) >= TimeSpan.FromMinutes(4));
        Assert.True(ArchiveEchoCancellation.WithinBudget(16000));
        Assert.False(ArchiveEchoCancellation.WithinBudget(0));

        var render = WriteMono("render", 16000, [1000, 1000]);
        var mic = WriteMono("mic", 16000, [2000, 2000]);
        var expected = PathFor("expected");
        var actual = PathFor("actual");
        Assert.True(AudioArchive.MixWavsToMonoPcm16([render, mic], expected));
        var calls = 0;
        // 6 bytes cannot hold two 2-sample PCM16 tracks plus output: skipped before allocation.
        var mixer = new ArchiveEchoCancellation((_, _, _) =>
        {
            calls++;
            return (ArchiveEchoCancellation.Result.Applied, [0, 0]);
        }, maxWorkingBytes: 6);
        Assert.True(mixer.Mix([render, mic], actual, default));
        Assert.Equal(0, calls);
        Assert.Equal(File.ReadAllBytes(expected), File.ReadAllBytes(actual));
        Assert.False(File.Exists(Path.Combine(root.FullName, "render" + ArchiveEchoCancellation.MarkerSuffix)));
    }

    private string WriteCorruptLibrary()
    {
        var path = Path.Combine(root.FullName, "broken.dll");
        File.WriteAllText(path, "not a PE image");
        return path;
    }

    private string WriteSamples(string name, short[] samples)
    {
        var path = PathFor(name);
        using var writer = new Pcm16WavWriter(path, 16000);
        writer.WritePcm16(MemoryMarshal.AsBytes(samples.AsSpan()));
        return path;
    }

    private string WriteMono(string name, int rate, short[] samples)
    {
        var path = PathFor(name);
        using var writer = new Pcm16WavWriter(path, rate);
        writer.WritePcm16(MemoryMarshal.AsBytes(samples.AsSpan()));
        return path;
    }

    private static short[] Read(string path)
    {
        using var reader = new WaveFileReader(path);
        Assert.Equal(new WaveFormat(16000, 16, 1), reader.WaveFormat);
        using var pcm = new BinaryReader(reader);
        return Enumerable.Range(0, (int)(reader.Length / 2)).Select(_ => pcm.ReadInt16()).ToArray();
    }

    public void Dispose() => root.Delete(recursive: true);
}
#endif
