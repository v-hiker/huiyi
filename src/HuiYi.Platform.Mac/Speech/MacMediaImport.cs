using HuiYi.Audio;

namespace HuiYi.Speech;

/// 导入音视频 on the Mac: the file decoded once (MacMediaDecoder), its length known from the WAV, then
/// recognized by the Core's MediaImport as fast as it decodes (the Windows WindowsMediaImport).
public static class MacMediaImport
{
    /// Fully decodes a track to 16 kHz mono PCM16 WAV before any cloud request.
    /// Enforces Soniox's duration limit locally so oversized files are never uploaded.
    public static int ExtractSonioxWave(string path, string wav, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var decoded = MacMediaDecoder.ToWav16k(path);
        try
        {
            token.ThrowIfCancellationRequested();
            long dataBytes;
            using (var stream = new FileStream(decoded, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!MacAudioArchive.TryReadWavLayout(stream, out var isPcm16kMono, out _, out dataBytes) || !isPcm16kMono)
                    throw new MediaImportException(MediaFailure.Unreadable, Path.GetExtension(path));
            }
            var samples = dataBytes / sizeof(short);
            if (samples <= 0) throw new MediaImportException(MediaFailure.NoAudioTrack);
            if (samples > (long)SonioxAsyncClient.MaximumSeconds * Recognizer.SampleRate)
                throw new SonioxFileException(SonioxFileFailure.DurationLimit);
            var dir = Path.GetDirectoryName(wav);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Move(decoded, wav, overwrite: true);
            return checked((int)samples);
        }
        finally
        {
            try { if (File.Exists(decoded)) File.Delete(decoded); } catch { }
        }
    }

    public static async Task<Session> Recognize(string path, ISpeechRecognizer recognizer, ModelStore models,
        bool distinguishVoices, IProgress<double>? progress, CancellationToken token, string? saveAudioWavPath = null)
    {
        token.ThrowIfCancellationRequested();
        var wav = await Task.Run(() => MacMediaDecoder.ToWav16k(path), token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            using var source = new MacFileSource(wav, realTime: false);
            return await MediaImport.Recognize(Path.GetFileNameWithoutExtension(path), MacMediaDecoder.Seconds(wav), source,
                recognizer, models, distinguishVoices, progress, token, saveAudioWavPath).ConfigureAwait(false);
        }
        finally
        {
            try { File.Delete(wav); } catch { }
        }
    }
}
