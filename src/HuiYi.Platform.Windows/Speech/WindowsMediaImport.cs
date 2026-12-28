using System.ComponentModel;
using System.Runtime.InteropServices;
using HuiYi.Audio;
using NAudio.Wave;

namespace HuiYi.Speech;

public enum FfmpegImportStage { Downloading, Extracting, Recognizing }

/// Windows media import backed by Media Foundation, with an optional fallback for local files.
public static class WindowsMediaImport
{
    internal static bool IsDecoderError(Exception error) => error is COMException or NotSupportedException
        or InvalidDataException or InvalidOperationException or FormatException or Win32Exception;

    /// Fully decodes a track before any cloud request. No VAD, audio padding, or partial upload.
    public static Task<int> ExtractSonioxWave(string path, string wav, IProgress<double>? progress, CancellationToken token,
        Func<long, CancellationToken, Task<bool>>? consent, IProgress<FfmpegImportStage>? stages) =>
        ExtractSonioxWave(path, wav, progress, token, consent, stages, () => new MediaFoundationReader(path));

    internal static async Task<int> ExtractSonioxWave(string path, string wav, IProgress<double>? progress, CancellationToken token,
        Func<long, CancellationToken, Task<bool>>? consent, IProgress<FfmpegImportStage>? stages, Func<WaveStream> openNative)
    {
        token.ThrowIfCancellationRequested();
        try { return WriteWave(); }
        catch (Exception error) when (IsDecoderError(error) && consent != null && File.Exists(path))
        {
            // No audio has left the device: it is safe to discard a partially decoded local WAV.
            token.ThrowIfCancellationRequested();
            File.Delete(wav);
        }
        using (var executable = await WindowsFfmpeg.Default.EnsureAsync(consent,
            () => stages?.Report(FfmpegImportStage.Downloading), progress, token).ConfigureAwait(false))
        {
            stages?.Report(FfmpegImportStage.Extracting);
            await WindowsFfmpeg.ExtractAsync(executable, path, wav, token).ConfigureAwait(false);
        }
        WaveFileReader extracted;
        try { extracted = new WaveFileReader(wav); }
        catch (Exception error) when (error is InvalidDataException or FormatException)
        {
            throw new MediaImportException(MediaFailure.FfmpegExtraction);
        }
        using (extracted)
        {
            SonioxAsyncClient.CheckDuration(extracted.TotalTime.TotalSeconds);
            return checked((int)(extracted.Length / extracted.WaveFormat.BlockAlign));
        }

        int WriteWave()
        {
            using var reader = openNative();
            SonioxAsyncClient.CheckDuration(reader.TotalTime.TotalSeconds);
            var format = reader.WaveFormat;
            var resampler = new Resampler(format.SampleRate);
            var buffer = new byte[Math.Max(1, format.SampleRate / 10) * format.BlockAlign];
            using var writer = new Pcm16WavWriter(wav);
            var samples = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var bytes = reader.Read(buffer, 0, buffer.Length);
                if (bytes == 0) break;
                var mono = resampler.Process(format.ToMonoFloat(buffer, bytes));
                if (mono.Length > SonioxAsyncClient.MaximumSeconds * Recognizer.SampleRate - samples)
                    throw new SonioxFileException(SonioxFileFailure.DurationLimit);
                writer.Write(mono);
                samples += mono.Length;
            }
            if (samples == 0) throw new MediaImportException(MediaFailure.NoAudioTrack);
            return samples;
        }
    }

    public static Task<Session> Recognize(string path, ISpeechRecognizer recognizer, ModelStore models,
        bool distinguishVoices, IProgress<double>? progress, CancellationToken token, string? saveAudioWavPath = null) =>
        Recognize(path, recognizer, models, distinguishVoices, progress, token, saveAudioWavPath, null, null);

    public static Task<Session> Recognize(string path, ISpeechRecognizer recognizer, ModelStore models,
        bool distinguishVoices, IProgress<double>? progress, CancellationToken token, string? saveAudioWavPath,
        Func<long, CancellationToken, Task<bool>>? consent, IProgress<FfmpegImportStage>? stages) =>
        Recognize(path, recognizer, models, distinguishVoices, progress, token, saveAudioWavPath, consent, stages,
            () => new MediaFoundationReader(path));

    internal static async Task<Session> Recognize(string path, ISpeechRecognizer recognizer, ModelStore models,
        bool distinguishVoices, IProgress<double>? progress, CancellationToken token, string? saveAudioWavPath,
        Func<long, CancellationToken, Task<bool>>? consent, IProgress<FfmpegImportStage>? stages, Func<WaveStream> openNative, WindowsFfmpeg? ffmpeg = null)
    {
        token.ThrowIfCancellationRequested();
        var allowFallback = consent != null;
        using var native = new FileSource(path, realTime: false) { OpenReader = openNative, DetectDecoderFailure = true };
        double? duration = null;
        try
        {
            using var reader = openNative();
            duration = reader.TotalTime.TotalSeconds;
        }
        catch (Exception error) when (allowFallback && IsDecoderError(error) && File.Exists(path)) { }

        if (duration is { } estimate)
        {
            try { return await RecognizeSource(native, estimate, allowUnknownDuration: true).ConfigureAwait(false); }
            catch (InvalidOperationException) when (native.DecoderFailed && native.AudioSubmitted)
            {
                // Audio already handed to the engine may have been sent to a remote recognizer.
                token.ThrowIfCancellationRequested();
                throw new MediaImportException(MediaFailure.NativeDecodeInterrupted);
            }
            catch (InvalidOperationException) when (native.DecoderFailed && allowFallback && File.Exists(path)) { }
            catch (InvalidOperationException) when (native.DecoderFailed && !native.AudioSubmitted && estimate <= 0)
            {
                token.ThrowIfCancellationRequested();
                throw new MediaImportException(MediaFailure.NoAudioTrack);
            }
        }

        token.ThrowIfCancellationRequested();
        progress?.Report(0);
        var temp = Directory.CreateTempSubdirectory("huiyi-decode-");
        try
        {
            var wave = Path.Combine(temp.FullName, "audio.wav");
            using (var executable = await (ffmpeg ?? WindowsFfmpeg.Default).EnsureAsync(consent,
                () => stages?.Report(FfmpegImportStage.Downloading), progress, token).ConfigureAwait(false))
            {
                stages?.Report(FfmpegImportStage.Extracting);
                await WindowsFfmpeg.ExtractAsync(executable, path, wave, token).ConfigureAwait(false);
            }
            double waveDuration;
            using (var reader = new WaveFileReader(wave)) waveDuration = reader.TotalTime.TotalSeconds;
            using var fallback = new FileSource(wave, realTime: false) { OpenReader = () => new WaveFileReader(wave) };
            progress?.Report(0);
            stages?.Report(FfmpegImportStage.Recognizing);
            return await RecognizeSource(fallback, waveDuration).ConfigureAwait(false);
        }
        finally { try { temp.Delete(recursive: true); } catch { } }

        async Task<Session> RecognizeSource(FileSource source, double seconds, bool allowUnknownDuration = false)
        {
            try
            {
                return await MediaImport.Recognize(Path.GetFileNameWithoutExtension(path), seconds, source, recognizer, models,
                    distinguishVoices, progress, token, saveAudioWavPath, allowUnknownDuration).ConfigureAwait(false);
            }
            finally
            {
                source.Stop();
                // On cancellation, the recognizer may finish before the decoder has closed the WAV.
                await source.Completion.ConfigureAwait(false);
            }
        }
    }
}
