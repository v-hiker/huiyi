using NAudio.MediaFoundation;
using NAudio.Wave;

namespace HuiYi;

/// Windows compressed local audio archiver (AAC .m4a ~48 kbps, ~21 MB/hour via Windows Media Foundation)
/// and lightweight seekable playback engine for click-to-replay transcript verification.
public static class WindowsAudioArchive
{
    private static bool mfInitialized;
    private static readonly object MfGate = new();

    /// Mixes channel WAVs and compresses them into `<sessionFolder>/audio.m4a` (falls back to `audio.wav` if AAC unavailable).
    public static string? CompressToLocalArchive(string sessionFolder, string?[] wavPaths)
    {
        Directory.CreateDirectory(sessionFolder);
        var tempWav = Path.Combine(sessionFolder, "audio.tmp.wav");
        try
        {
            if (!AudioArchive.MixWavsToMonoPcm16(wavPaths, tempWav)) return null;
            var m4aPath = Path.Combine(sessionFolder, "audio.m4a");
            try
            {
                EnsureMediaFoundation();
                using var reader = new WaveFileReader(tempWav);
                // 48 kbps mono AAC gives crystal-clear voice quality at ~21 MB/hour.
                MediaFoundationEncoder.EncodeToAac(reader, m4aPath, desiredBitRate: 48_000);
                if (File.Exists(m4aPath) && new FileInfo(m4aPath).Length > 128)
                    return m4aPath;
            }
            catch (Exception ex)
            {
                Log.Debug($"audio: AAC encode unavailable ({ex.GetType().Name}), keeping WAV fallback");
                try { if (File.Exists(m4aPath)) File.Delete(m4aPath); } catch { }
            }

            var wavOut = Path.Combine(sessionFolder, "audio.wav");
            File.Move(tempWav, wavOut, overwrite: true);
            return wavOut;
        }
        finally
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
        }
    }

    public sealed record AudioTrimResult(bool Success, string? AudioPath, bool RemovedAll, string? ErrorMessage = null);

    /// Trims locally archived audio at `cutoffSeconds` (or deletes all local audio when `cutoffSeconds <= 0.1`).
    public static AudioTrimResult TrimAfter(string sessionFolder, double cutoffSeconds, CancellationToken token = default)
    {
        var files = AudioArchive.FindAudioFiles(sessionFolder).ToList();
        if (files.Count == 0)
            return new(false, null, false, "未找到本地录音文件");

        if (cutoffSeconds <= 0.1)
        {
            AudioArchive.DeleteAudioFiles(sessionFolder);
            return new(true, null, RemovedAll: true);
        }

        var primary = files[0];
        var tempWav = Path.Combine(sessionFolder, "audio.trim.tmp.wav");
        var tempM4a = Path.Combine(sessionFolder, "audio.trim.tmp.m4a");
        try
        {
            if (primary.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                if (!AudioArchive.TrimWavAfter(primary, tempWav, cutoffSeconds) || !File.Exists(tempWav) || new FileInfo(tempWav).Length <= 44)
                    return new(false, null, false, "截断 WAV 录音失败");
                File.Move(tempWav, primary, overwrite: true);
                DeleteOtherAudioFiles(sessionFolder, primary);
                return new(true, primary, RemovedAll: false);
            }

            if (primary.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase))
            {
                using var ff = HuiYi.Speech.WindowsFfmpeg.Default.TryOpenExistingAsync(token).GetAwaiter().GetResult();
                if (ff != null && HuiYi.Speech.WindowsFfmpeg.TrimCopyAsync(ff, primary, tempM4a, cutoffSeconds, token).GetAwaiter().GetResult()
                    && File.Exists(tempM4a) && new FileInfo(tempM4a).Length > 128)
                {
                    File.Move(tempM4a, primary, overwrite: true);
                    DeleteOtherAudioFiles(sessionFolder, primary);
                    return new(true, primary, RemovedAll: false);
                }
            }

            EnsureMediaFoundation();
            var finalTarget = string.Empty;
            var encodedM4a = false;
            var encodedWav = false;
            var nothingToCut = false;
            try
            {
                using var reader = new MediaFoundationReader(primary);
                var totalSec = reader.TotalTime.TotalSeconds;
                if (totalSec > 0 && cutoffSeconds >= totalSec - 0.05)
                {
                    nothingToCut = true;
                }
                else
                {
                    var bounded = new BoundedWaveProvider(reader, cutoffSeconds, token);
                    IWaveProvider pcmProvider = reader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat
                        ? new WaveFloatTo16Provider(bounded)
                        : bounded;
                    MediaFoundationEncoder.EncodeToAac(pcmProvider, tempM4a, desiredBitRate: 48_000);
                    encodedM4a = File.Exists(tempM4a) && new FileInfo(tempM4a).Length > 128;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is not IOException && ex is not UnauthorizedAccessException)
            {
                Log.Debug($"audio: AAC trim fallback ({ex.GetType().Name})");
                try { if (File.Exists(tempM4a)) File.Delete(tempM4a); } catch { }
                using var reader = new MediaFoundationReader(primary);
                var bounded = new BoundedWaveProvider(reader, cutoffSeconds, token);
                IWaveProvider pcmProvider = reader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat
                    ? new WaveFloatTo16Provider(bounded)
                    : bounded;
                WaveFileWriter.CreateWaveFile(tempWav, pcmProvider);
                encodedWav = File.Exists(tempWav) && new FileInfo(tempWav).Length > 44;
            }

            if (nothingToCut)
                return new(true, primary, RemovedAll: false);

            if (encodedM4a)
            {
                finalTarget = Path.Combine(sessionFolder, "audio.m4a");
                File.Move(tempM4a, finalTarget, overwrite: true);
                DeleteOtherAudioFiles(sessionFolder, finalTarget);
                return new(true, finalTarget, RemovedAll: false);
            }

            if (encodedWav)
            {
                finalTarget = Path.Combine(sessionFolder, "audio.wav");
                File.Move(tempWav, finalTarget, overwrite: true);
                DeleteOtherAudioFiles(sessionFolder, finalTarget);
                return new(true, finalTarget, RemovedAll: false);
            }

            return new(false, null, false, "截断本地录音失败");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"audio: trim locked ({ex.GetType().Name})");
            return new(false, null, false, "录音文件正被其他程序占用，请关闭后重试。");
        }
        finally
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            try { if (File.Exists(tempM4a)) File.Delete(tempM4a); } catch { }
        }
    }

    private static void DeleteOtherAudioFiles(string sessionFolder, string keepPath)
    {
        foreach (var candidate in AudioArchive.FindAudioFiles(sessionFolder).ToList())
        {
            if (string.Equals(candidate, keepPath, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(candidate); } catch { }
        }
    }

    private sealed class BoundedWaveProvider(IWaveProvider source, double maxSeconds, CancellationToken token) : IWaveProvider
    {
        private readonly long maxBytes = ComputeMaxBytes(source.WaveFormat, maxSeconds);
        private long bytesRead;

        public WaveFormat WaveFormat => source.WaveFormat;

        public int Read(byte[] buffer, int offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (bytesRead >= maxBytes) return 0;
            var allowed = (int)Math.Min(count, maxBytes - bytesRead);
            var n = source.Read(buffer, offset, allowed);
            if (n > 0) bytesRead += n;
            return n;
        }

        private static long ComputeMaxBytes(WaveFormat format, double seconds)
        {
            if (seconds <= 0 || format.AverageBytesPerSecond <= 0 || format.BlockAlign <= 0) return 0;
            var raw = (long)Math.Floor(seconds * format.AverageBytesPerSecond);
            return raw - (raw % format.BlockAlign);
        }
    }

    private static void EnsureMediaFoundation()
    {
        lock (MfGate)
        {
            if (mfInitialized) return;
            MediaFoundationApi.Startup();
            mfInitialized = true;
        }
    }
}

/// Lightweight seekable local audio player backed by NAudio (supports .m4a and .wav).
public sealed class LocalAudioPlayer : IDisposable
{
    private WaveOutEvent? output;
    private AudioFileReader? reader;
    private string? loadedPath;

    public event Action? StateChanged;

    public string? LoadedPath => loadedPath;
    public bool IsLoaded => reader != null;
    public bool IsPlaying => output?.PlaybackState == PlaybackState.Playing;
    public double PositionSeconds => reader?.CurrentTime.TotalSeconds ?? 0;
    public double DurationSeconds => reader?.TotalTime.TotalSeconds ?? 0;

    public bool Load(string path)
    {
        if (string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase) && reader != null)
            return true;
        Unload();
        if (!File.Exists(path)) return false;
        try
        {
            reader = new AudioFileReader(path);
            output = new WaveOutEvent();
            output.PlaybackStopped += (_, _) => StateChanged?.Invoke();
            output.Init(reader);
            loadedPath = path;
            StateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: load failed ({ex.GetType().Name})");
            Unload();
            return false;
        }
    }

    public void PlayFrom(string path, double seconds)
    {
        if (!Load(path)) return;
        Seek(seconds);
        Play();
    }

    public void Seek(double seconds)
    {
        if (reader == null) return;
        var clamped = Math.Clamp(seconds, 0, Math.Max(0, reader.TotalTime.TotalSeconds - 0.05));
        reader.CurrentTime = TimeSpan.FromSeconds(clamped);
    }

    public void Play()
    {
        if (output == null || reader == null) return;
        if (reader.CurrentTime >= reader.TotalTime - TimeSpan.FromMilliseconds(150))
            reader.CurrentTime = TimeSpan.Zero;
        output.Play();
        StateChanged?.Invoke();
    }

    public void Pause()
    {
        output?.Pause();
        StateChanged?.Invoke();
    }

    public void Toggle()
    {
        if (IsPlaying) Pause();
        else Play();
    }

    public void Unload()
    {
        loadedPath = null;
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        try { reader?.Dispose(); } catch { }
        output = null;
        reader = null;
    }

    public void Dispose() => Unload();
}
