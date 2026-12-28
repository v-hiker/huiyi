using System.Buffers.Binary;
using NAudio.CoreAudioApi;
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
    public static string? CompressToLocalArchive(string sessionFolder, string?[] wavPaths) =>
        CompressToLocalArchive(sessionFolder, wavPaths, reduceEcho: false, CancellationToken.None, null);

    internal static string? CompressMeetingArchive(string sessionFolder, string?[] wavPaths, AppSettings settings,
        CancellationToken shutdown, ArchiveEchoCancellation? echo = null)
    {
        var reduceEcho = settings.ReduceArchiveEcho;
        var archive = CompressToLocalArchive(sessionFolder, wavPaths, reduceEcho, shutdown, echo);
        if (archive != null && reduceEcho) ArchiveEchoCancellation.MarkArchiveSaved(wavPaths);
        return archive;
    }

    private static string? CompressToLocalArchive(string sessionFolder, string?[] wavPaths, bool reduceEcho,
        CancellationToken shutdown, ArchiveEchoCancellation? echo)
    {
        Directory.CreateDirectory(sessionFolder);
        var tempWav = Path.Combine(sessionFolder, "audio.tmp.wav");
        var tempM4a = Path.Combine(sessionFolder, "audio.tmp.m4a");
        try
        {
            if (!MixTracks(tempWav, wavPaths, reduceEcho, shutdown, echo)) return null;
            var m4aPath = Path.Combine(sessionFolder, "audio.m4a");
            try
            {
                EnsureMediaFoundation();
                using (var reader = new WaveFileReader(tempWav))
                {
                    // 48 kbps mono AAC gives crystal-clear voice quality at ~21 MB/hour.
                    MediaFoundationEncoder.EncodeToAac(reader, tempM4a, desiredBitRate: 48_000);
                }
                if (File.Exists(tempM4a) && new FileInfo(tempM4a).Length > 128)
                {
                    File.Move(tempM4a, m4aPath, overwrite: true);
                    return m4aPath;
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"audio: AAC encode unavailable ({ex.GetType().Name}), keeping WAV fallback");
                try { if (File.Exists(tempM4a)) File.Delete(tempM4a); } catch { }
            }

            var wavOut = Path.Combine(sessionFolder, "audio.wav");
            File.Move(tempWav, wavOut, overwrite: true);
            return wavOut;
        }
        finally
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            try { if (File.Exists(tempM4a)) File.Delete(tempM4a); } catch { }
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
                finalTarget = TrimTargetPath(sessionFolder, primary, ".m4a");
                File.Move(tempM4a, finalTarget, overwrite: true);
                DeleteOtherAudioFiles(sessionFolder, finalTarget);
                return new(true, finalTarget, RemovedAll: false);
            }

            if (encodedWav)
            {
                finalTarget = TrimTargetPath(sessionFolder, primary, ".wav");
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

    private static string TrimTargetPath(string sessionFolder, string primary, string extension)
    {
        if (string.Equals(Path.GetExtension(primary), extension, StringComparison.OrdinalIgnoreCase))
            return primary;
        var fileName = Path.GetFileName(primary);
        if (MeetingFileName.HasDateSuffix(fileName))
            return Path.ChangeExtension(primary, extension);
        return Path.Combine(sessionFolder, "audio" + extension);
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

    /// Places local recordings on the merged wall-clock timeline and encodes the archive once.
    public sealed class MeetingMerger : IMeetingAudioMerger
    {
        private static readonly WaveFormat ArchiveFormat = new(16_000, 16, 1);
        private readonly Action<string, string> encodeAac;
        private readonly Func<WaveStream, WaveFormat, MediaFoundationResampler> resample;

        /// Uses Windows Media Foundation for encoding and for recordings that need conversion.
        public MeetingMerger() : this(EncodeAac, Resample) { }

        internal MeetingMerger(Action<string, string> encodeAac,
            Func<WaveStream, WaveFormat, MediaFoundationResampler> resample)
        {
            this.encodeAac = encodeAac;
            this.resample = resample;
        }

        /// Stages AAC when encoding succeeds; otherwise keeps the already written PCM WAV.
        public string Merge(IReadOnlyList<MeetingAudioPart> parts, double durationSeconds, string stagedBasePath)
        {
            var wav = stagedBasePath + ".wav";
            var m4a = stagedBasePath + ".m4a";
            using (var output = new WaveFileWriter(wav, ArchiveFormat))
                Stitch(parts, durationSeconds, output);

            try
            {
                encodeAac(wav, m4a);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Debug($"merge: AAC unavailable ({ex.GetType().Name}), keeping WAV fallback");
                try { File.Delete(m4a); }
                catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                { Log.Debug($"merge: m4a cleanup skipped ({delEx.GetType().Name})"); }
                return wav;
            }
            try { File.Delete(wav); }
            catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
            { Log.Debug($"merge: wav cleanup skipped ({delEx.GetType().Name})"); }
            return m4a;
        }

        private static void EncodeAac(string wav, string m4a)
        {
            EnsureMediaFoundation();
            using var pcm = new WaveFileReader(wav);
            MediaFoundationEncoder.EncodeToAac(pcm, m4a, desiredBitRate: 48_000);
            using var encoded = new MediaFoundationReader(m4a);
            if (encoded.TotalTime <= TimeSpan.Zero) throw new InvalidDataException("Missing merged audio");
        }

        private static MediaFoundationResampler Resample(WaveStream input, WaveFormat format)
        {
            EnsureMediaFoundation();
            return new MediaFoundationResampler(input, format);
        }

        private void Stitch(IReadOnlyList<MeetingAudioPart> parts, double seconds, WaveFileWriter output)
        {
            const int frameBytes = sizeof(short);
            var blockFrames = ArchiveFormat.SampleRate;
            var buffer = new byte[blockFrames * frameBytes];
            var silence = new byte[buffer.Length];
            var mix = new int[blockFrames];
            var offsets = parts.Select(p => ToFrames(p.WallOffsetSeconds)).ToArray();
            var finalFrame = Math.Max(ToFrames(seconds), offsets[^1]);
            // Part starts are chronological; open listeners only when their first frame is due.
            var playing = new List<Track>();
            var next = 0;
            try
            {
                // Capture can finish shortly after EndedAt. Keep those samples without moving the meeting end.
                for (long position = 0; position < finalFrame || next < parts.Count || playing.Count > 0;)
                {
                    while (next < parts.Count && offsets[next] == position)
                        playing.Add(OpenTrack(parts[next++].Path));
                    var boundary = next < parts.Count ? offsets[next] : long.MaxValue;
                    if (position < finalFrame) boundary = Math.Min(boundary, finalFrame);
                    var frames = (int)Math.Min(blockFrames, boundary - position);
                    var bytes = frames * frameBytes;
                    var framesToWrite = (int)Math.Clamp(finalFrame - position, 0, frames);
                    if (playing.Count == 0) output.Write(silence, 0, framesToWrite * frameBytes);
                    else
                    {
                        Array.Clear(mix, 0, frames);
                        for (var i = playing.Count - 1; i >= 0; i--)
                        {
                            var track = playing[i];
                            var read = track.Read(buffer, bytes);
                            framesToWrite = Math.Max(framesToWrite, read / frameBytes);
                            for (var j = 0; j < read / frameBytes; j++)
                                mix[j] += BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(j * frameBytes));
                            if (read == bytes) continue;
                            track.Dispose();
                            playing.RemoveAt(i);
                        }
                        for (var i = 0; i < framesToWrite; i++)
                        {
                            var sample = (short)Math.Clamp(mix[i], short.MinValue, short.MaxValue);
                            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * frameBytes), sample);
                        }
                        output.Write(buffer, 0, framesToWrite * frameBytes);
                    }
                    position += frames;
                }
            }
            finally
            {
                foreach (var track in playing) track.Dispose();
            }
        }

        private static long ToFrames(double seconds) => (long)Math.Round(seconds * ArchiveFormat.SampleRate);

        private Track OpenTrack(string path)
        {
            var input = OpenRecording(path);
            try
            {
                var format = input.WaveFormat;
                if (format is WaveFormatExtensible extensible) format = extensible.ToStandardWaveFormat();
                // The recorder and WAV fallback already use PCM16; do not start Media Foundation for those inputs.
                return new Track(input, format.Equals(ArchiveFormat) ? null : resample(input, ArchiveFormat));
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        private sealed class Track(WaveStream input, MediaFoundationResampler? converted) : IDisposable
        {
            private bool heard;

            public int Read(byte[] buffer, int count)
            {
                IWaveProvider source = converted is null ? input : converted;
                var total = 0;
                while (total < count)
                {
                    var read = source.Read(buffer, total, count - total);
                    if (read == 0) break;
                    if (read % ArchiveFormat.BlockAlign != 0) throw new InvalidDataException("Incomplete PCM frame");
                    total += read;
                }
                if (!heard && total == 0) throw new InvalidDataException("Missing audio track");
                heard = true;
                return total;
            }

            public void Dispose()
            {
                converted?.Dispose();
                input.Dispose();
            }
        }

        private static WaveStream OpenRecording(string path)
        {
            if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                return new WaveFileReader(path);
            EnsureMediaFoundation();
            return new MediaFoundationReader(path);
        }
    }

    private static bool MixTracks(string outputWav, string?[] wavPaths, bool reduceEcho, CancellationToken shutdown,
        ArchiveEchoCancellation? echo) =>
        reduceEcho
            ? (echo ?? ArchiveEchoCancellation.Bundled).Mix(wavPaths, outputWav, shutdown)
            : AudioArchive.MixWavsToMonoPcm16(wavPaths, outputWav);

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
/// Binds the OS playback device lazily on Play() and releases it on Pause()/Unload() so Bluetooth
/// headset mode changes and default-device switches never leave a silent or dead audio handle.
public sealed class LocalAudioPlayer : IDisposable
{
    private const string LoadErrorText = "无法加载本场本地录音，请稍后重试。";
    private const string PlayErrorText = "无法播放本场录音，请检查系统播放设备后重试。";

    private readonly object gate = new();
    private IWavePlayer? output;
    private AudioFileReader? reader;
    private string? loadedPath;

    public event Action? StateChanged;

    public string? LastError { get; private set; }
    public void ClearError() { lock (gate) LastError = null; }

    public string? LoadedPath { get { lock (gate) return loadedPath; } }
    public bool IsLoaded { get { lock (gate) return reader != null; } }
    public bool IsPlaying { get { lock (gate) return output?.PlaybackState == PlaybackState.Playing; } }
    public double PositionSeconds { get { lock (gate) return reader?.CurrentTime.TotalSeconds ?? 0; } }
    public double DurationSeconds { get { lock (gate) return reader?.TotalTime.TotalSeconds ?? 0; } }

    public bool Load(string path)
    {
        IWavePlayer? oldOutput = null;
        AudioFileReader? oldReader = null;
        lock (gate)
        {
            if (string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase) && reader != null)
                return true;
            oldOutput = DetachOutputLocked();
            oldReader = reader;
            reader = null;
            loadedPath = null;
            LastError = null;
        }
        DisposePlayer(oldOutput);
        try { oldReader?.Dispose(); } catch { }

        if (!File.Exists(path)) return false;
        try
        {
            var opened = new AudioFileReader(path);
            lock (gate)
            {
                reader = opened;
                loadedPath = path;
                LastError = null;
            }
            StateChanged?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: load failed ({ex.GetType().Name})");
            lock (gate) LastError = LoadErrorText;
            return false;
        }
    }

    public bool PlayFrom(string path, double seconds)
    {
        if (!Load(path)) return false;
        Seek(seconds);
        return Play();
    }

    public void Seek(double seconds)
    {
        IWavePlayer? staleOutput = null;
        lock (gate)
        {
            if (reader == null) return;
            var clamped = Math.Clamp(seconds, 0, Math.Max(0, reader.TotalTime.TotalSeconds - 0.05));
            try
            {
                reader.CurrentTime = TimeSpan.FromSeconds(clamped);
            }
            catch (Exception ex) when (loadedPath != null)
            {
                Log.Debug($"audio: seek reopen ({ex.GetType().Name})");
                staleOutput = DetachOutputLocked();
                try { reader.Dispose(); } catch { }
                try
                {
                    reader = new AudioFileReader(loadedPath);
                    var nextClamped = Math.Clamp(seconds, 0, Math.Max(0, reader.TotalTime.TotalSeconds - 0.05));
                    reader.CurrentTime = TimeSpan.FromSeconds(nextClamped);
                }
                catch (Exception reopenEx)
                {
                    Log.Debug($"audio: seek failed ({reopenEx.GetType().Name})");
                    reader = null;
                    LastError = LoadErrorText;
                }
            }
        }
        DisposePlayer(staleOutput);
    }

    public bool Play()
    {
        IWavePlayer? oldOutput = null;
        var started = false;
        lock (gate)
        {
            if (reader == null && loadedPath != null && File.Exists(loadedPath))
            {
                try { reader = new AudioFileReader(loadedPath); }
                catch (Exception ex) { Log.Debug($"audio: reopen failed ({ex.GetType().Name})"); }
            }
            if (reader == null)
            {
                LastError = LoadErrorText;
                return false;
            }
            if (output?.PlaybackState == PlaybackState.Playing)
                return true;

            if (reader.CurrentTime >= reader.TotalTime - TimeSpan.FromMilliseconds(150))
                reader.CurrentTime = TimeSpan.Zero;

            LastError = null;
            oldOutput = DetachOutputLocked();

            started = TryStartOutputLocked(reader);
            if (!started && loadedPath != null)
            {
                var pos = reader.CurrentTime;
                try { reader.Dispose(); } catch { }
                reader = null;
                try
                {
                    reader = new AudioFileReader(loadedPath);
                    var clamped = Math.Clamp(pos.TotalSeconds, 0, Math.Max(0, reader.TotalTime.TotalSeconds - 0.05));
                    reader.CurrentTime = TimeSpan.FromSeconds(clamped);
                    started = TryStartOutputLocked(reader);
                }
                catch (Exception ex)
                {
                    Log.Debug($"audio: play recovery failed ({ex.GetType().Name})");
                    reader = null;
                }
            }

            if (!started)
                LastError = PlayErrorText;
        }
        DisposePlayer(oldOutput);
        StateChanged?.Invoke();
        return started;
    }

    public void Pause()
    {
        IWavePlayer? oldOutput;
        lock (gate)
        {
            oldOutput = DetachOutputLocked();
        }
        DisposePlayer(oldOutput);
        StateChanged?.Invoke();
    }

    public bool Toggle()
    {
        if (IsPlaying)
        {
            Pause();
            return true;
        }
        return Play();
    }

    public void Unload()
    {
        IWavePlayer? oldOutput;
        AudioFileReader? oldReader;
        lock (gate)
        {
            loadedPath = null;
            LastError = null;
            oldOutput = DetachOutputLocked();
            oldReader = reader;
            reader = null;
        }
        DisposePlayer(oldOutput);
        try { oldReader?.Dispose(); } catch { }
    }

    public void Dispose() => Unload();

    private IWavePlayer? DetachOutputLocked()
    {
        var old = output;
        output = null;
        return old;
    }

    private bool TryStartOutputLocked(AudioFileReader target)
    {
        // Prefer WASAPI Shared so Windows handles Bluetooth / default playback device routing and resampling cleanly.
        WasapiOut? wasapi = null;
        try
        {
            wasapi = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, latency: 100);
            wasapi.PlaybackStopped += OnPlaybackStopped;
            wasapi.Init(target);
            output = wasapi;
            wasapi.Play();
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: WASAPI playback fallback ({ex.GetType().Name})");
            output = null;
            try { wasapi?.Dispose(); } catch { }
        }

        WaveOutEvent? waveOut = null;
        try
        {
            waveOut = new WaveOutEvent();
            waveOut.PlaybackStopped += OnPlaybackStopped;
            waveOut.Init(target);
            output = waveOut;
            waveOut.Play();
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: WaveOut playback failed ({ex.GetType().Name})");
            output = null;
            try { waveOut?.Dispose(); } catch { }
            return false;
        }
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        IWavePlayer? stopped;
        lock (gate)
        {
            if (!ReferenceEquals(sender, output)) return;
            stopped = output;
            output = null;
            if (e.Exception != null)
            {
                LastError = PlayErrorText;
                Log.Debug($"audio: playback stopped ({e.Exception.GetType().Name})");
            }
        }
        try { stopped?.Dispose(); } catch { }
        StateChanged?.Invoke();
    }

    private static void DisposePlayer(IWavePlayer? player)
    {
        if (player == null) return;
        try { player.Stop(); } catch { }
        try { player.Dispose(); } catch { }
    }
}
