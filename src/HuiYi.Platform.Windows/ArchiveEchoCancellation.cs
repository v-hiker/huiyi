using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HuiYi.Audio;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace HuiYi;

/// Offline only. Never modifies either source recording used by speaker correction.
internal sealed class ArchiveEchoCancellation
{
    internal enum Result
    {
        Applied,
        MissingLibrary,
        LoadFailed,
        TimedOut,
        DllError,
        InvalidOutput,
        EmptyTrack,
        SilentRender,
        Cancelled,
        InvalidInput,
        OverBudget,
        MarkerUnavailable,
    }

    internal const string MarkerSuffix = ".aec-in-progress";
    // Three full-length PCM16 buffers (render, mic, output) at 6 bytes per sample: 1 GiB covers
    // meetings up to about 3 hours; longer ones skip echo reduction instead of paging the machine.
    internal const long MaxWorkingBytes = 1L << 30;

    /// Equal-length 16 kHz mono PCM16 inputs in; the cleaned mic track (same length) out.
    internal delegate (Result Result, short[]? Clean) Processor(short[] render, short[] mic, CancellationToken token);

    private const int Rate = 16_000;
    private static readonly WaveFormat Format = new(Rate, 16, 1);

    private readonly Processor? processor;
    private readonly string? libraryPath;
    private readonly int mode;
    private readonly long maxWorkingBytes;

    internal ArchiveEchoCancellation(Processor processor, long maxWorkingBytes = MaxWorkingBytes)
        : this(processor, null, Native.FullMode, maxWorkingBytes) { }

    private ArchiveEchoCancellation(Processor? processor, string? libraryPath, int mode, long maxWorkingBytes)
    {
        this.processor = processor;
        this.libraryPath = libraryPath;
        this.mode = mode;
        this.maxWorkingBytes = maxWorkingBytes;
    }

    /// The native DLL ships beside HuiYi.exe. Missing or unloadable means fall back to the original mix.
    internal static ArchiveEchoCancellation Bundled { get; } =
        FromLibrary(Path.Combine(AppContext.BaseDirectory, "huiyi_aec.dll"));

    internal static ArchiveEchoCancellation FromLibrary(string libraryPath, int mode = Native.FullMode,
        long maxWorkingBytes = MaxWorkingBytes) => new(null, libraryPath, mode, maxWorkingBytes);

    internal static bool WithinBudget(long frames, long maxWorkingBytes = MaxWorkingBytes) =>
        frames > 0 && maxWorkingBytes > 0 && frames <= maxWorkingBytes / 6;

    internal static TimeSpan TimeoutFor(long frames) => TimeSpan.FromSeconds(2 + 0.03 * frames / Rate);

    internal static bool HasInProgressMarker(string recordingsDirectory)
    {
        try
        {
            return Directory.Exists(recordingsDirectory) &&
                Directory.EnumerateFiles(recordingsDirectory, "*" + MarkerSuffix).Any();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Startup housekeeping for the live-recordings folder. Normally it is dropped (a kept recording
    /// outlives the app only if it crashed). If the app stopped during native echo reduction,
    /// keep the raw tracks and turn echo reduction off. The folder is moved aside
    /// so a later start does not clear it either.
    internal static bool PrepareRecordingsOnStartup(string recordingsDirectory, AppSettings settings,
        out bool settingChanged)
    {
        settingChanged = false;
        if (!HasInProgressMarker(recordingsDirectory))
        {
            try { if (Directory.Exists(recordingsDirectory)) Directory.Delete(recordingsDirectory, true); } catch { }
            return false;
        }
        if (settings.ReduceArchiveEcho)
        {
            settings.ReduceArchiveEcho = false;
            settingChanged = true;
        }
        var recovered = $"{recordingsDirectory}.recovered-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            if (Directory.Exists(recordingsDirectory) && !Directory.Exists(recovered))
                Directory.Move(recordingsDirectory, recovered);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Log.Debug($"audio: archive echo recovered recordings could not be moved ({e.GetType().Name})"); }
        Log.Debug(settingChanged
            ? "audio: archive echo interrupted last run; kept raw recordings and turning echo reduction off"
            : "audio: archive echo interrupted last run; kept raw recordings");
        return true;
    }

    private static string? MarkerPath(string?[] tracks)
    {
        var source = tracks.FirstOrDefault(p => !string.IsNullOrEmpty(p));
        if (string.IsNullOrEmpty(source)) return null;
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source))!,
            Path.GetFileNameWithoutExtension(source) + MarkerSuffix);
    }

    private static bool WriteMarker(string? path)
    {
        if (path == null) return false;
        try
        {
            using var marker = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void RemoveMarker(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Log.Debug($"audio: archive echo marker cleanup failed ({e.GetType().Name})"); }
    }

    /// After a successful fallback save, a detached native call no longer puts the recording at risk.
    internal static void MarkArchiveSaved(string?[] tracks)
    {
        if (MarkerPath(tracks) is { } marker) RemoveMarker(marker);
    }

    internal bool Mix(string?[] tracks, string output, CancellationToken shutdown)
    {
        var clock = Stopwatch.StartNew();
        var category = "";
        var staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $"aec-{Guid.NewGuid():N}");
        try
        {
            var result = TryMix(tracks, output, staging, shutdown);
            category = result.ToString();
            if (result == Result.Applied) return true;
        }
        catch (OperationCanceledException)
        { category = (shutdown.IsCancellationRequested ? Result.Cancelled : Result.TimedOut).ToString(); }
        catch (Exception e) { category = e.GetType().Name; }
        finally
        {
            Log.Debug($"audio: archive echo {category} ({clock.ElapsedMilliseconds} ms)");
            try { Directory.Delete(staging, recursive: true); }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Log.Debug($"audio: archive echo cleanup failed ({e.GetType().Name})"); }
        }

        // Cancellation skips the optional stage, not the user's recording.
        return AudioArchive.MixWavsToMonoPcm16(tracks, output);
    }

    private Result TryMix(string?[] tracks, string output, string staging, CancellationToken shutdown)
    {
        shutdown.ThrowIfCancellationRequested();
        if (libraryPath != null && !File.Exists(libraryPath)) return Result.MissingLibrary;
        if (tracks.Length != 2 || tracks.Any(p => !File.Exists(p))) return Result.EmptyTrack;
        using var render = new WaveFileReader(tracks[0]!);
        using var mic = new WaveFileReader(tracks[1]!);
        var renderFrames = Frames(render);
        var micFrames = Frames(mic);
        if (renderFrames == 0 || micFrames == 0) return Result.EmptyTrack;
        var frames = Math.Max(renderFrames, micFrames);
        if (frames > int.MaxValue) return Result.InvalidInput;
        // Estimate the three full-length PCM16 buffers before allocating the first one.
        if (!WithinBudget(frames, maxWorkingBytes)) return Result.OverBudget;
        var count = (int)frames;
        // Timeout scales with duration and has no short ceiling: a 45-minute meeting needs minutes,
        // not 30 s. Shutdown cancels even this wait and saves the unprocessed mix.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        budget.CancelAfter(TimeoutFor(frames));
        var token = budget.Token;
        Directory.CreateDirectory(staging);
        var renderPath = Path.Combine(staging, "render.wav");
        if (!Stage(render, renderPath, renderFrames, frames, token, out var renderPcm)) return Result.SilentRender;
        Stage(mic, null, micFrames, frames, token, out var micPcm);
        if (renderPcm == null || micPcm == null || micPcm.Length != count || renderPcm.Length != count)
            return Result.InvalidInput;

        var process = processor ?? ((r, m, t) => ProcessLibrary(libraryPath!, r, m, mode));
        // Run the native call on a worker so cancellation or timeout can stop waiting. The DLL
        // stays loaded (never freed mid-call); a late result is discarded and the original mix wins.
        var work = Task.Run(() => Execute(process, renderPcm, micPcm, MarkerPath(tracks), token), token);
        var (result, clean) = work.WaitAsync(token).GetAwaiter().GetResult();
        token.ThrowIfCancellationRequested();
        if (result != Result.Applied) return result;
        if (clean == null || clean.Length != count) return Result.InvalidOutput;
        var cleanPath = Path.Combine(staging, "clean-mic.wav");
        using (var writer = new Pcm16WavWriter(cleanPath, Rate))
            writer.WritePcm16(MemoryMarshal.AsBytes(clean.AsSpan()));
        return AudioArchive.MixWavsToMonoPcm16([renderPath, cleanPath], output) ? Result.Applied : Result.InvalidOutput;
    }

    private static (Result Result, short[]? Clean) Execute(Processor process, short[] render, short[] mic,
        string? marker, CancellationToken token)
    {
        if (token.IsCancellationRequested) return (Result.Cancelled, null);
        // Arm recovery before loading or calling the DLL. Keep it armed until the worker actually returns,
        // even if the archiver has stopped waiting and is writing the original mix instead.
        if (marker == null || !WriteMarker(marker)) return (Result.MarkerUnavailable, null);
        try
        {
            token.ThrowIfCancellationRequested();
            return process(render, mic, token);
        }
        catch (OperationCanceledException) { return (Result.Cancelled, null); }
        catch (Exception) { return (Result.DllError, null); }
        finally { RemoveMarker(marker); }
    }

    private static (Result Result, short[]? Clean) ProcessLibrary(string libraryPath, short[] render, short[] mic, int mode)
    {
        if (render.Length == 0 || mic.Length != render.Length) return (Result.InvalidInput, null);
        Native.ProcessFn function;
        try { function = Native.Get(libraryPath); }
        catch (Exception e) when (e is not OutOfMemoryException) { return (Result.LoadFailed, null); }
        var output = new short[render.Length];
        if (Native.Call(function, mode, render, mic, output) != 0) return (Result.DllError, null);
        return (Result.Applied, output);
    }

    private static long Frames(WaveFileReader reader)
    {
        var format = reader.WaveFormat;
        return (long)Math.Round(reader.Length / format.BlockAlign * (double)Rate / format.SampleRate,
            MidpointRounding.AwayFromZero);
    }

    private static bool Stage(WaveFileReader reader, string? path, long sourceFrames, long frames, CancellationToken token,
        out short[]? pcm)
    {
        pcm = new short[(int)frames];
        using var writer = path == null ? null : new Pcm16WavWriter(path, Rate);
        var bytes = new byte[8192];
        var values = new float[bytes.Length / 2];
        ISampleProvider? converted = null;
        if (!reader.WaveFormat.Equals(Format))
        {
            converted = reader.ToSampleProvider();
            if (converted.WaveFormat.Channels > 1) converted = new Mono(converted, values.Length);
            if (converted.WaveFormat.SampleRate != Rate) converted = new WdlResamplingSampleProvider(converted, Rate);
        }

        var audible = false;
        for (long pos = 0; pos < frames;)
        {
            token.ThrowIfCancellationRequested();
            var count = (int)Math.Min(values.Length, frames - pos);
            var sourceCount = (int)Math.Clamp(sourceFrames - pos, 0, count);
            int written = 0;
            if (sourceCount > 0)
            {
                if (converted == null)
                {
                    written = reader.Read(bytes, 0, sourceCount * 2) / 2;
                    if (written != sourceCount) throw new InvalidDataException("Truncated PCM track");
                }
                else
                {
                    written = converted.Read(values, 0, sourceCount);
                    for (var i = 0; i < written; i++)
                    {
                        var sample = (short)Math.Clamp(MathF.Round(values[i] * 32768f), short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), sample);
                    }
                }
                // Ignore digital silence (including a one-LSB rounding residue).
                for (var i = 0; !audible && i < written; i++)
                    audible = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)) is > 1 or < -1;
            }
            // Cap both conversions at their duration and pad only at the ends, never in front.
            Array.Clear(bytes, written * 2, (count - written) * 2);
            writer?.WritePcm16(bytes.AsSpan(0, count * 2));
            MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, count * 2)).CopyTo(pcm.AsSpan((int)pos, count));
            pos += count;
        }
        return audible;
    }

    private sealed class Mono(ISampleProvider source, int blockFrames) : ISampleProvider
    {
        private readonly float[] buffer = new float[blockFrames * source.WaveFormat.Channels];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] output, int offset, int count)
        {
            var channels = source.WaveFormat.Channels;
            var total = 0;
            while (total < count)
            {
                var got = source.Read(buffer, 0, Math.Min(buffer.Length, (count - total) * channels)) / channels;
                if (got == 0) break;
                for (var i = 0; i < got; i++)
                {
                    float sum = 0;
                    for (var ch = 0; ch < channels; ch++) sum += buffer[i * channels + ch];
                    output[offset + total + i] = sum / channels;
                }
                total += got;
            }
            return total;
        }
    }

    // huiyi_aec.dll exports one C entry point (tools/EchoAec/EchoDll.cpp):
    // int huiyi_aec_process(int32 mode, const int16_t* render, const int16_t* mic, int32 samples, int16_t* clean).
    internal static class Native
    {
        internal const int FullMode = 1; // EchoAecMode in tools/EchoAec/Aec3.h: linear = 0, full = 1.
        private const string EntryPoint = "huiyi_aec_process";
        private static readonly Dictionary<string, ProcessFn> Functions = new(StringComparer.OrdinalIgnoreCase);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        internal delegate int ProcessFn(int mode, IntPtr render, IntPtr mic, int samples, IntPtr clean);

        internal static ProcessFn Get(string libraryPath)
        {
            lock (Functions)
            {
                if (Functions.TryGetValue(libraryPath, out var existing)) return existing;
                return Functions[libraryPath] = Resolve(libraryPath);
            }
        }

        private static ProcessFn Resolve(string path)
        {
            // Load once and never free: a timed-out or cancelled wait may leave a native call running.
            if (!NativeLibrary.TryLoad(path, out var handle))
                throw new DllNotFoundException($"Cannot load {Path.GetFileName(path)}");
            try
            {
                var export = NativeLibrary.GetExport(handle, EntryPoint);
                return Marshal.GetDelegateForFunctionPointer<ProcessFn>(export);
            }
            catch
            {
                NativeLibrary.Free(handle);
                throw;
            }
        }

        internal static int Call(ProcessFn function, int mode, short[] render, short[] mic, short[] clean)
        {
            // The ABI carries one sample count, so all three buffers must be non-empty and equal.
            if (render.Length == 0 || mic.Length != render.Length || clean.Length != render.Length) return -1;
            GCHandle renderHandle = default, micHandle = default, cleanHandle = default;
            try
            {
                renderHandle = GCHandle.Alloc(render, GCHandleType.Pinned);
                micHandle = GCHandle.Alloc(mic, GCHandleType.Pinned);
                cleanHandle = GCHandle.Alloc(clean, GCHandleType.Pinned);
                return function(mode, renderHandle.AddrOfPinnedObject(), micHandle.AddrOfPinnedObject(),
                    render.Length, cleanHandle.AddrOfPinnedObject());
            }
            finally
            {
                if (cleanHandle.IsAllocated) cleanHandle.Free();
                if (micHandle.IsAllocated) micHandle.Free();
                if (renderHandle.IsAllocated) renderHandle.Free();
            }
        }
    }
}
