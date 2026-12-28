using Android.Content;
using Android.Content.Res;
using Android.Media;
using Android.OS;
using Android.Provider;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speech;
using Encoding = Android.Media.Encoding;
using Uri = Android.Net.Uri;

namespace HuiYi.App.Platform;

/// Opens local audio or video documents via MediaExtractor + MediaCodec and streams
/// 16 kHz mono float audio chunks into HuiYi's offline recognition pipeline.
public sealed class AndroidMediaDecoder
{
    private const int Pcm24BitPackedEncodingValue = 21; // AudioFormat.ENCODING_PCM_24BIT_PACKED (API 31+)
    private const int Pcm32BitEncodingValue = 22;       // AudioFormat.ENCODING_PCM_32BIT (API 31+)
    private const long CodecTimeoutUs = 1_000;
    private const int MaxEosDrainTimeouts = 10_000;     // 10s guard after input EOS

    private AndroidMediaDecoder() { }

    /// Resolves a user-facing title from OpenableColumns.DisplayName (stripping file extension).
    public static string ResolveTitle(Context context, Uri uri)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(uri);

        string? displayName = null;
        try
        {
            using var cursor = context.ContentResolver?.Query(
                uri,
                [IOpenableColumns.DisplayName],
                null,
                null,
                null);
            if (cursor != null && cursor.MoveToFirst())
            {
                var col = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (col >= 0 && !cursor.IsNull(col))
                    displayName = cursor.GetString(col);
            }
        }
        catch
        {
            // Fall back to file URI path or default localized title.
        }

        if (string.IsNullOrWhiteSpace(displayName)
            && string.Equals(uri.Scheme, ContentResolver.SchemeFile, StringComparison.OrdinalIgnoreCase))
        {
            displayName = uri.Path;
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            var stripped = Path.GetFileNameWithoutExtension(displayName.Trim());
            if (!string.IsNullOrWhiteSpace(stripped))
                return stripped.Trim();
        }

        return L.T("导入音视频");
    }

    /// Decodes the entire audio track into a 16 kHz mono 16-bit PCM WAV file at full native speed
    /// and immediately releases MediaCodec, MediaExtractor, and the source file descriptor before ASR
    /// begins. This prevents OEM hardware codecs from stalling behind SenseVoice or dropping frames.
    public static (string Title, double Duration, double ActiveSeconds, double LastActiveSeconds) DecodeToWav(
        Context context,
        Uri uri,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(uri);
        var appContext = context.ApplicationContext ?? context;
        var resolver = appContext.ContentResolver
            ?? throw new InvalidOperationException(L.T("文件没有可识别的音轨"));
        var title = ResolveTitle(appContext, uri);
        var afd = resolver.OpenAssetFileDescriptor(uri, "r");
        if (afd != null) return DecodeToWav(afd, title, outputWavPath, token);
        var fd = resolver.OpenFileDescriptor(uri, "r")
            ?? throw new FileNotFoundException("Unable to open selected document descriptor.");
        return DecodeToWav(fd, title, outputWavPath, token);
    }

    public static (string Title, double Duration, double ActiveSeconds, double LastActiveSeconds) DecodeToWav(
        AssetFileDescriptor afd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(afd);
        return DecodeToWavCore(afd, fd: null, title, outputWavPath, token);
    }

    public static (string Title, double Duration, double ActiveSeconds, double LastActiveSeconds) DecodeToWav(
        ParcelFileDescriptor fd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(fd);
        return DecodeToWavCore(afd: null, fd, title, outputWavPath, token);
    }

    public static (string Title, double Duration, double ActiveSeconds, double LastActiveSeconds) DecodeToWav(
        string filePath,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fd = ParcelFileDescriptor.Open(new Java.IO.File(filePath), ParcelFileMode.ReadOnly)
            ?? throw new FileNotFoundException("Unable to open local media file.", filePath);
        return DecodeToWavCore(afd: null, fd, title, outputWavPath, token);
    }

    /// Fully decodes a track to 16 kHz mono PCM16 WAV for Soniox async file transcription,
    /// enforcing SonioxAsyncClient.MaximumSeconds before and during decoding.
    public static int ExtractSonioxWave(string filePath, string outputWavPath, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fd = ParcelFileDescriptor.Open(new Java.IO.File(filePath), ParcelFileMode.ReadOnly)
            ?? throw new FileNotFoundException("Unable to open local media file.", filePath);
        return ExtractSonioxWaveCore(afd: null, fd, Path.GetFileNameWithoutExtension(filePath), outputWavPath, token).SampleCount;
    }

    public static (string Title, int SampleCount) ExtractSonioxWave(
        Context context,
        Uri uri,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(uri);
        var appContext = context.ApplicationContext ?? context;
        var resolver = appContext.ContentResolver
            ?? throw new MediaImportException(MediaFailure.NoAudioTrack);
        var title = ResolveTitle(appContext, uri);
        var afd = resolver.OpenAssetFileDescriptor(uri, "r");
        if (afd != null) return ExtractSonioxWaveCore(afd, fd: null, title, outputWavPath, token);
        var fd = resolver.OpenFileDescriptor(uri, "r")
            ?? throw new FileNotFoundException("Unable to open selected document descriptor.");
        return ExtractSonioxWaveCore(afd: null, fd, title, outputWavPath, token);
    }

    public static (string Title, int SampleCount) ExtractSonioxWave(
        AssetFileDescriptor afd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(afd);
        return ExtractSonioxWaveCore(afd, fd: null, title, outputWavPath, token);
    }

    public static (string Title, int SampleCount) ExtractSonioxWave(
        ParcelFileDescriptor fd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(fd);
        return ExtractSonioxWaveCore(afd: null, fd, title, outputWavPath, token);
    }

    private static (string Title, int SampleCount) ExtractSonioxWaveCore(
        AssetFileDescriptor? afd,
        ParcelFileDescriptor? fd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputWavPath);
        token.ThrowIfCancellationRequested();

        string resolvedTitle;
        double headerDuration;
        IFiniteAudioSource source;
        try
        {
            (resolvedTitle, headerDuration, source) = OpenCore(afd, fd, title);
        }
        catch (InvalidOperationException)
        {
            throw new MediaImportException(MediaFailure.NoAudioTrack);
        }

        if (headerDuration > SonioxAsyncClient.MaximumSeconds)
        {
            source.Dispose();
            throw new SonioxFileException(SonioxFileFailure.DurationLimit);
        }

        var dir = Path.GetDirectoryName(outputWavPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? failure = null;
        var limitExceeded = false;
        long totalSamples = 0;
        const long maxSamples = (long)SonioxAsyncClient.MaximumSeconds * Recognizer.SampleRate;

        try
        {
            using (source)
            using (var writer = new Pcm16WavWriter(outputWavPath, Recognizer.SampleRate))
            {
                void OnSamples(float[] chunk)
                {
                    if (chunk.Length == 0 || token.IsCancellationRequested || limitExceeded) return;
                    if (chunk.Length > maxSamples - totalSamples)
                    {
                        limitExceeded = true;
                        source.Stop();
                        done.TrySetResult();
                        return;
                    }
                    writer.Write(chunk);
                    totalSamples += chunk.Length;
                }
                void OnFailed(string msg) { failure = msg; done.TrySetResult(); }
                void OnFinished() => done.TrySetResult();

                source.Samples += OnSamples;
                source.Failed += OnFailed;
                source.Finished += OnFinished;
                try
                {
                    if (source is AndroidMediaFileSource mediaSource)
                        mediaSource.AppendTrailingSilence = false;
                    using var reg = token.Register(() =>
                    {
                        source.Stop();
                        done.TrySetCanceled(token);
                    });
                    source.Start();
                    done.Task.GetAwaiter().GetResult();
                }
                finally
                {
                    source.Samples -= OnSamples;
                    source.Failed -= OnFailed;
                    source.Finished -= OnFinished;
                }
            }

            token.ThrowIfCancellationRequested();
            if (limitExceeded) throw new SonioxFileException(SonioxFileFailure.DurationLimit);
            if (failure != null) throw new InvalidOperationException(failure);
            if (totalSamples <= 0) throw new MediaImportException(MediaFailure.NoAudioTrack);

            Log.Debug($"media-decoder: soniox wav ready total={totalSamples / (double)Recognizer.SampleRate:F1}s");
            return (resolvedTitle, checked((int)totalSamples));
        }
        catch
        {
            try { if (File.Exists(outputWavPath)) File.Delete(outputWavPath); } catch { }
            throw;
        }
    }

    private static (string Title, double Duration, double ActiveSeconds, double LastActiveSeconds) DecodeToWavCore(
        AssetFileDescriptor? afd,
        ParcelFileDescriptor? fd,
        string title,
        string outputWavPath,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputWavPath);
        token.ThrowIfCancellationRequested();

        var (resolvedTitle, _, source) = OpenCore(afd, fd, title);
        var dir = Path.GetDirectoryName(outputWavPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? failure = null;
        long totalSamples = 0;
        long activeSamples = 0;
        long lastActiveSamples = 0;

        try
        {
            using (source)
            using (var writer = new Pcm16WavWriter(outputWavPath, Recognizer.SampleRate))
            {
                void OnSamples(float[] chunk)
                {
                    if (chunk.Length == 0 || token.IsCancellationRequested) return;
                    writer.Write(chunk);
                    totalSamples += chunk.Length;
                    // Track non-silent samples (~>-50 dB) for diagnostics and sparse-cache detection.
                    for (var i = 0; i < chunk.Length; i++)
                    {
                        if (Math.Abs(chunk[i]) > 0.003f)
                        {
                            activeSamples += chunk.Length;
                            lastActiveSamples = totalSamples;
                            break;
                        }
                    }
                }
                void OnFailed(string msg) { failure = msg; done.TrySetResult(); }
                void OnFinished() => done.TrySetResult();

                source.Samples += OnSamples;
                source.Failed += OnFailed;
                source.Finished += OnFinished;
                try
                {
                    if (source is AndroidMediaFileSource mediaSource)
                        mediaSource.AppendTrailingSilence = false;
                    using var reg = token.Register(() =>
                    {
                        source.Stop();
                        done.TrySetCanceled(token);
                    });
                    source.Start();
                    done.Task.GetAwaiter().GetResult();
                }
                finally
                {
                    source.Samples -= OnSamples;
                    source.Failed -= OnFailed;
                    source.Finished -= OnFinished;
                }
            }

            token.ThrowIfCancellationRequested();
            if (failure != null) throw new InvalidOperationException(failure);
            if (totalSamples <= 0) throw new InvalidOperationException(L.T("文件没有可识别的音轨"));

            var actualSec = totalSamples / (double)Recognizer.SampleRate;
            var activeSec = activeSamples / (double)Recognizer.SampleRate;
            var lastActiveSec = lastActiveSamples / (double)Recognizer.SampleRate;
            Log.Debug($"media-decoder: wav ready total={actualSec:F1}s active={activeSec:F1}s lastActive={lastActiveSec:F1}s");
            return (resolvedTitle, actualSec, activeSec, lastActiveSec);
        }
        catch
        {
            try { if (File.Exists(outputWavPath)) File.Delete(outputWavPath); } catch { }
            throw;
        }
    }

    /// Prefers Android's reference software audio decoder (c2.android.* / OMX.google.*) for offline
    /// transcription: software audio decoding runs >100x faster than real time and avoids vendor DSP bugs.
    private static MediaCodec CreateAudioDecoder(string mime)
    {
        try
        {
            var list = new MediaCodecList(MediaCodecListKind.RegularCodecs);
            string? preferred = null;
            foreach (var codecInfo in list.GetCodecInfos() ?? [])
            {
                if (codecInfo.IsEncoder) continue;
                var name = codecInfo.Name ?? "";
                var isGoogleSw = name.StartsWith("c2.android.", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("OMX.google.", StringComparison.OrdinalIgnoreCase);
                if (!isGoogleSw) continue;
                foreach (var type in codecInfo.GetSupportedTypes() ?? [])
                {
                    if (string.Equals(type, mime, StringComparison.OrdinalIgnoreCase))
                    {
                        preferred = name;
                        break;
                    }
                }
                if (preferred != null) break;
            }
            if (preferred != null)
            {
                Log.Debug($"media-decoder: using sw codec {preferred}");
                return MediaCodec.CreateByCodecName(preferred);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"media-decoder: sw codec lookup skipped ({ex.GetType().Name})");
        }
        return MediaCodec.CreateDecoderByType(mime);
    }

    /// Probes the first audio track from `uri` and returns its display title, duration in seconds,
    /// and a finite 16 kHz mono float audio source. Throws InvalidOperationException if no audio track exists.
    public static (string Title, double Duration, IFiniteAudioSource Source) Open(Context context, Uri uri)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(uri);

        var appContext = context.ApplicationContext ?? context;
        var resolver = appContext.ContentResolver
            ?? throw new InvalidOperationException(L.T("文件没有可识别的音轨"));

        var title = ResolveTitle(appContext, uri);
        var afd = resolver.OpenAssetFileDescriptor(uri, "r");
        if (afd != null) return Open(afd, title);
        var fd = resolver.OpenFileDescriptor(uri, "r")
            ?? throw new FileNotFoundException("Unable to open selected document descriptor.");
        return Open(fd, title);
    }

    /// Probes the first audio track from a pre-opened `AssetFileDescriptor` (taking ownership of `afd`).
    public static (string Title, double Duration, IFiniteAudioSource Source) Open(AssetFileDescriptor afd, string title)
    {
        ArgumentNullException.ThrowIfNull(afd);
        return OpenCore(afd, fd: null, title);
    }

    /// Probes the first audio track from a pre-opened `ParcelFileDescriptor` (taking ownership of `fd`
    /// and closing it on error or source disposal). Used for external share intents so temporary URI
    /// grants captured on the Activity survive background handoff on OEM ROMs.
    public static (string Title, double Duration, IFiniteAudioSource Source) Open(ParcelFileDescriptor fd, string title)
    {
        ArgumentNullException.ThrowIfNull(fd);
        return OpenCore(afd: null, fd, title);
    }

    private static (string Title, double Duration, IFiniteAudioSource Source) OpenCore(
        AssetFileDescriptor? afd,
        ParcelFileDescriptor? fd,
        string title)
    {
        var resolvedTitle = string.IsNullOrWhiteSpace(title) ? L.T("导入音视频") : title.Trim();
        AssetFileDescriptor? ownedAfd = afd;
        ParcelFileDescriptor? ownedFd = fd;
        MediaExtractor? extractor = null;
        MediaFormat? selectedFormat = null;
        string? selectedMime = null;
        var selectedTrack = -1;

        try
        {
            var nativeFd = (ownedAfd?.FileDescriptor ?? ownedFd?.FileDescriptor)
                ?? throw new IOException("Invalid native file descriptor.");
            var startOffset = ownedAfd?.StartOffset ?? 0L;
            var declaredLength = ownedAfd?.DeclaredLength ?? AssetFileDescriptor.UnknownLength;

            extractor = new MediaExtractor();
            try
            {
                if (startOffset > 0 || declaredLength > 0)
                    extractor.SetDataSource(nativeFd, startOffset, declaredLength > 0 ? declaredLength : long.MaxValue);
                else
                    extractor.SetDataSource(nativeFd);
            }
            catch (Java.Lang.Exception ex)
            {
                Log.Debug($"media-decoder: extractor SetDataSource failed ({ex.GetType().Name})");
                throw new InvalidOperationException(L.T("文件没有可识别的音轨"), ex);
            }

            var trackCount = extractor.TrackCount;
            for (var i = 0; i < trackCount; i++)
            {
                var trackFormat = extractor.GetTrackFormat(i);
                var mime = trackFormat.GetString(MediaFormat.KeyMime);
                if (!string.IsNullOrWhiteSpace(mime)
                    && mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                {
                    selectedTrack = i;
                    selectedFormat = trackFormat;
                    selectedMime = mime;
                    break;
                }
                trackFormat.Dispose();
            }

            if (selectedTrack < 0 || selectedFormat == null || string.IsNullOrWhiteSpace(selectedMime))
                throw new InvalidOperationException(L.T("文件没有可识别的音轨"));

            var durationSec = selectedFormat.ContainsKey(MediaFormat.KeyDuration)
                ? selectedFormat.GetLong(MediaFormat.KeyDuration) / 1_000_000.0
                : 0.0;
            var retrieverDurationSec = ProbeDurationViaRetriever(nativeFd, startOffset, declaredLength);
            if (retrieverDurationSec > durationSec) durationSec = retrieverDurationSec;
            // Some streaming/raw AAC/AMR/MP3 files omit header duration; keep a small positive estimate
            // for progress reporting and let MediaImport determine the true duration from decoded samples.
            if (durationSec <= 0) durationSec = 1.0;

            extractor.SelectTrack(selectedTrack);

            var sampleRate = ReadPositiveInt(selectedFormat, MediaFormat.KeySampleRate, Recognizer.SampleRate);
            var channelCount = ReadPositiveInt(selectedFormat, MediaFormat.KeyChannelCount, 1);
            var (bitsPerSample, isFloat) = ReadPcmFormat(selectedFormat, defaultBits: 16, defaultFloat: false);

            Log.Debug($"media-decoder: opened {selectedMime} {sampleRate}Hz {channelCount}ch header={durationSec:F1}s");

            var source = new AndroidMediaFileSource(
                ownedAfd,
                ownedFd,
                extractor,
                selectedFormat,
                selectedMime,
                sampleRate,
                channelCount,
                bitsPerSample,
                isFloat);

            // Ownership transferred to AndroidMediaFileSource.
            ownedAfd = null;
            ownedFd = null;
            extractor = null;
            selectedFormat = null;

            return (resolvedTitle, durationSec, source);
        }
        catch
        {
            try { selectedFormat?.Dispose(); } catch { }
            try { extractor?.Release(); } catch { }
            try { extractor?.Dispose(); } catch { }
            try { ownedAfd?.Close(); } catch { }
            try { ownedAfd?.Dispose(); } catch { }
            try { ownedFd?.Close(); } catch { }
            try { ownedFd?.Dispose(); } catch { }
            throw;
        }
    }

    private static double ProbeDurationViaRetriever(Java.IO.FileDescriptor nativeFd, long startOffset, long declaredLength)
    {
        MediaMetadataRetriever? retriever = null;
        try
        {
            retriever = new MediaMetadataRetriever();
            if (startOffset > 0 || declaredLength > 0)
                retriever.SetDataSource(nativeFd, startOffset, declaredLength > 0 ? declaredLength : long.MaxValue);
            else
                retriever.SetDataSource(nativeFd);
            var raw = retriever.ExtractMetadata(MetadataKey.Duration);
            return long.TryParse(raw, out var ms) && ms > 0 ? ms / 1000.0 : 0.0;
        }
        catch
        {
            return 0.0;
        }
        finally
        {
            try { retriever?.Release(); } catch { }
            try { retriever?.Dispose(); } catch { }
        }
    }

    private static int ReadPositiveInt(MediaFormat format, string key, int fallback)
    {
        if (!format.ContainsKey(key)) return fallback;
        var val = format.GetInteger(key);
        return val > 0 ? val : fallback;
    }

    private static (int BitsPerSample, bool IsFloat) ReadPcmFormat(
        MediaFormat format,
        int defaultBits,
        bool defaultFloat)
    {
        if (!format.ContainsKey(MediaFormat.KeyPcmEncoding))
            return (defaultBits, defaultFloat);

        var raw = format.GetInteger(MediaFormat.KeyPcmEncoding);
        var enc = (Encoding)raw;
        if (enc == Encoding.PcmFloat) return (32, true);
        if (enc == Encoding.Pcm16bit) return (16, false);
        if (enc == Encoding.Pcm8bit) return (8, false);
        if (raw == Pcm24BitPackedEncodingValue) return (24, false);
        if (raw == Pcm32BitEncodingValue) return (32, false);
        return (defaultBits, defaultFloat);
    }

    private sealed class AndroidMediaFileSource(
        AssetFileDescriptor? afd,
        ParcelFileDescriptor? fd,
        MediaExtractor extractor,
        MediaFormat format,
        string mime,
        int sampleRate,
        int channelCount,
        int bitsPerSample,
        bool isFloat) : IFiniteAudioSource
    {
        public bool CanWait => true;
        public bool AppendTrailingSilence { get; set; } = true;
        public event Action<float[]>? Samples;
        public event Action<string>? Failed;
        public event Action? Finished;

        private readonly object lifecycleGate = new();
        private readonly CancellationTokenSource cts = new();
        private AssetFileDescriptor? afd = afd;
        private ParcelFileDescriptor? fd = fd;
        private MediaExtractor? extractor = extractor;
        private MediaFormat? format = format;
        private Task? workerTask;
        private bool started;
        private bool disposed;

        public void Start()
        {
            lock (lifecycleGate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (started) return;
                started = true;
                var token = cts.Token;
                workerTask = Task.Run(() => DecodeLoop(token));
            }
        }

        public void Stop()
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            Task? running;
            lock (lifecycleGate)
            {
                if (disposed) return;
                disposed = true;
                running = workerTask;
            }

            Stop();

            if (running == null)
            {
                ReleaseExtractorAndFd();
                try { cts.Dispose(); } catch { }
            }
            else if (Looper.MainLooper?.IsCurrentThread != true)
            {
                try { running.Wait(5000); } catch { }
                if (running.IsCompleted)
                {
                    try { cts.Dispose(); } catch { }
                }
            }
        }

        private void DecodeLoop(CancellationToken token)
        {
            MediaCodec? codec = null;
            MediaCodec.BufferInfo? info = null;
            var codecStarted = false;

            try
            {
                if (extractor == null || format == null || (afd == null && fd == null))
                    throw new InvalidOperationException(L.T("文件没有可识别的音轨"));

                codec = CreateAudioDecoder(mime);
                codec.Configure(format, surface: null, crypto: null, flags: MediaCodecConfigFlags.None);
                codec.Start();
                codecStarted = true;

                var currentRate = sampleRate;
                var currentChannels = channelCount;
                var currentBits = bitsPerSample;
                var currentFloat = isFloat;
                var resampler = new Resampler(currentRate);

                info = new MediaCodec.BufferInfo();
                var pcmScratch = Array.Empty<byte>();
                var inputDone = false;
                var outputDone = false;
                var eosTimeouts = 0;
                long inputFrames = 0;
                long decodedSamples16k = 0;

                while (!outputDone && !token.IsCancellationRequested)
                {
                    var fedInput = false;
                    while (!inputDone && !token.IsCancellationRequested)
                    {
                        var inIdx = codec.DequeueInputBuffer(0);
                        if (inIdx < 0) break;
                        using var inputBuffer = codec.GetInputBuffer(inIdx);
                        if (inputBuffer == null)
                        {
                            // Never mistake a transient null input buffer for stream EOF.
                            codec.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.None);
                            break;
                        }
                        fedInput = true;
                        inputBuffer.Clear();
                        var sampleSize = extractor.ReadSampleData(inputBuffer, 0);
                        if (sampleSize < 0)
                        {
                            codec.QueueInputBuffer(inIdx, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                            inputDone = true;
                            break;
                        }
                        var pts = extractor.SampleTime;
                        if (pts < 0) pts = 0;
                        codec.QueueInputBuffer(inIdx, 0, sampleSize, pts, MediaCodecBufferFlags.None);
                        inputFrames++;
                        extractor.Advance();
                    }

                    var waitUs = fedInput ? 0L : CodecTimeoutUs;
                    while (!outputDone && !token.IsCancellationRequested)
                    {
                        var outIdx = codec.DequeueOutputBuffer(info, waitUs);
                        waitUs = 0;

                        if (outIdx == (int)MediaCodecInfoState.TryAgainLater)
                        {
                            if (inputDone && ++eosTimeouts >= MaxEosDrainTimeouts)
                                throw new TimeoutException("MediaCodec timed out waiting for output EOS.");
                            break;
                        }

                        eosTimeouts = 0;

                        if (outIdx == (int)MediaCodecInfoState.OutputFormatChanged)
                        {
                            using var newFormat = codec.OutputFormat;
                            UpdateOutputFormat(
                                newFormat,
                                ref currentRate,
                                ref currentChannels,
                                ref currentBits,
                                ref currentFloat,
                                ref resampler);
                            continue;
                        }

                        if (outIdx == (int)MediaCodecInfoState.OutputBuffersChanged)
                            continue;

                        if (outIdx < 0)
                            continue;

                        float[]? resampled = null;
                        var isEos = (info.Flags & MediaCodecBufferFlags.EndOfStream) != 0;
                        try
                        {
                            if ((info.Flags & MediaCodecBufferFlags.CodecConfig) == 0 && info.Size > 0)
                            {
                                using var outBuf = codec.GetOutputBuffer(outIdx);
                                if (outBuf != null)
                                {
                                    resampled = DecodeOutputPcm(
                                        outBuf,
                                        info.Offset,
                                        info.Size,
                                        currentChannels,
                                        currentBits,
                                        currentFloat,
                                        resampler,
                                        ref pcmScratch);
                                }
                            }
                        }
                        finally
                        {
                            // Always release the codec output buffer before invoking Samples, which may block
                            // on ListenEngine's bounded queue while SenseVoice decodes on mobile CPU.
                            codec.ReleaseOutputBuffer(outIdx, false);
                        }

                        if (resampled is { Length: > 0 })
                        {
                            decodedSamples16k += resampled.Length;
                            Samples?.Invoke(resampled);
                        }

                        if (isEos)
                        {
                            outputDone = true;
                            break;
                        }
                    }
                }

                if (outputDone && !token.IsCancellationRequested)
                {
                    Log.Debug($"media-decoder: finished decoded={decodedSamples16k / (double)Recognizer.SampleRate:F1}s frames={inputFrames}");
                    if (AppendTrailingSilence)
                    {
                        // Append 2 seconds of silence so ListenEngine flushes the final sentence.
                        for (var i = 0; i < 20 && !token.IsCancellationRequested; i++)
                        {
                            Samples?.Invoke(new float[Recognizer.SampleRate / 10]);
                        }
                    }
                    if (!token.IsCancellationRequested)
                    {
                        Finished?.Invoke();
                    }
                }
            }
            catch (System.OperationCanceledException)
            {
                // Stopped or disposed before EOF.
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                {
                    Log.Debug($"media-decoder: decode failed ({ex.GetType().Name})");
                    Failed?.Invoke(L.T("无法解码该音视频文件"));
                }
            }
            finally
            {
                try { info?.Dispose(); } catch { }
                if (codec != null)
                {
                    if (codecStarted)
                    {
                        try { codec.Stop(); } catch { }
                    }
                    try { codec.Release(); } catch { }
                    try { codec.Dispose(); } catch { }
                }
                ReleaseExtractorAndFd();
            }
        }

        private static float[]? DecodeOutputPcm(
            Java.Nio.ByteBuffer outBuf,
            int offset,
            int size,
            int channels,
            int bits,
            bool floatPcm,
            Resampler resampler,
            ref byte[] scratch)
        {
            var capacity = outBuf.Capacity();
            if (offset < 0 || size <= 0 || offset >= capacity) return null;
            var readable = Math.Min(size, capacity - offset);
            if (readable <= 0) return null;

            if (scratch.Length < readable)
                scratch = new byte[readable];

            outBuf.Clear();
            outBuf.Limit(offset + readable);
            outBuf.Position(offset);
            outBuf.Get(scratch, 0, readable);

            var span = scratch.AsSpan(0, readable);
            var mono = ConvertToMonoFloat(span, channels, bits, floatPcm);
            if (mono.Length == 0) return null;

            for (var i = 0; i < mono.Length; i++)
            {
                var v = mono[i];
                if (!float.IsFinite(v)) mono[i] = 0f;
                else if (v > 1f) mono[i] = 1f;
                else if (v < -1f) mono[i] = -1f;
            }

            var resampled = resampler.Process(mono);
            return resampled.Length > 0 ? resampled : null;
        }

        private static float[] ConvertToMonoFloat(ReadOnlySpan<byte> buffer, int channels, int bits, bool floatPcm)
        {
            if (channels <= 0) return [];
            if ((bits == 16 && !floatPcm) || bits == 32)
                return Resampler.ToMonoFloat(buffer, channels, bits, floatPcm);

            if (bits == 8 && !floatPcm)
            {
                var frames = buffer.Length / channels;
                var mono = new float[frames];
                for (var f = 0; f < frames; f++)
                {
                    float sum = 0;
                    var row = f * channels;
                    for (var c = 0; c < channels; c++)
                        sum += (buffer[row + c] - 128) / 128f;
                    mono[f] = sum / channels;
                }
                return mono;
            }

            if (bits == 24 && !floatPcm)
            {
                var frames = buffer.Length / 3 / channels;
                var mono = new float[frames];
                for (var f = 0; f < frames; f++)
                {
                    float sum = 0;
                    for (var c = 0; c < channels; c++)
                    {
                        var idx = (f * channels + c) * 3;
                        int sample = buffer[idx] | (buffer[idx + 1] << 8) | ((sbyte)buffer[idx + 2] << 16);
                        sum += sample / 8388608f;
                    }
                    mono[f] = sum / channels;
                }
                return mono;
            }

            throw new NotSupportedException($"Unsupported decoded audio format {channels} ch {bits}-bit {(floatPcm ? "float" : "pcm")}");
        }

        private static void UpdateOutputFormat(
            MediaFormat? newFormat,
            ref int currentRate,
            ref int currentChannels,
            ref int currentBits,
            ref bool currentFloat,
            ref Resampler resampler)
        {
            if (newFormat == null) return;

            var nextRate = ReadPositiveInt(newFormat, MediaFormat.KeySampleRate, currentRate);
            var nextChannels = ReadPositiveInt(newFormat, MediaFormat.KeyChannelCount, currentChannels);
            var (nextBits, nextFloat) = ReadPcmFormat(newFormat, currentBits, currentFloat);

            if (nextRate != currentRate)
            {
                currentRate = nextRate;
                resampler = new Resampler(currentRate);
            }
            currentChannels = nextChannels;
            currentBits = nextBits;
            currentFloat = nextFloat;
        }

        private void ReleaseExtractorAndFd()
        {
            MediaFormat? localFormat;
            MediaExtractor? localExtractor;
            AssetFileDescriptor? localAfd;
            ParcelFileDescriptor? localFd;

            lock (lifecycleGate)
            {
                localFormat = format;
                format = null;
                localExtractor = extractor;
                extractor = null;
                localAfd = afd;
                afd = null;
                localFd = fd;
                fd = null;
            }

            try { localFormat?.Dispose(); } catch { }
            try { localExtractor?.Release(); } catch { }
            try { localExtractor?.Dispose(); } catch { }
            try { localAfd?.Close(); } catch { }
            try { localAfd?.Dispose(); } catch { }
            try { localFd?.Close(); } catch { }
            try { localFd?.Dispose(); } catch { }
        }
    }
}
