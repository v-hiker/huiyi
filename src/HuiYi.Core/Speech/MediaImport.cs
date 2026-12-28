using HuiYi.Audio;

namespace HuiYi.Speech;

public static class MediaImport
{
    /// Recognizes speech from a platform-provided finite 16 kHz mono audio source.
    /// When `saveAudioWavPath` is provided, side-taps the decoded 16 kHz mono PCM16 audio into that
    /// WAV file and keeps it only on successful recognition (incomplete files are deleted on error,
    /// cancellation, or empty recognition).
    public static Task<Session> Recognize(string title, double duration, IFiniteAudioSource source,
        ISpeechRecognizer recognizer, ModelStore models, bool distinguishVoices, IProgress<double>? progress, CancellationToken token,
        string? saveAudioWavPath = null) =>
        Recognize(title, duration, source, recognizer, models, distinguishVoices, progress, token, saveAudioWavPath,
            allowUnknownDuration: false);

    internal static async Task<Session> Recognize(string title, double duration, IFiniteAudioSource source,
        ISpeechRecognizer recognizer, ModelStore models, bool distinguishVoices, IProgress<double>? progress, CancellationToken token,
        string? saveAudioWavPath, bool allowUnknownDuration)
    {
        ArgumentNullException.ThrowIfNull(source);
        token.ThrowIfCancellationRequested();
        if (duration <= 0 && !allowUnknownDuration) throw new MediaImportException(MediaFailure.NoAudioTrack);
        using var prints = distinguishVoices ? new Voiceprints(models) : null;
        var tagger = new SpeakerTagger(() => prints);
        var result = new Session
        {
            Title = title, Renamed = true,
            StartedAt = DateTime.UtcNow, HasAudio = false
        };
        // Container metadata duration (e.g., Android MediaExtractor KeyDuration on VBR MP3/AAC/AMR)
        // can severely under-report the real audio length. Treat `duration` as a progress estimate only;
        // never drop recognized speech past it, and finalize EndedAt from the actual decoded audio length.
        var estimatedDuration = Math.Max(0, duration);
        result.EndedAt = result.StartedAt.AddSeconds(estimatedDuration);
        // The offline worker finishes before we close the WAV writer, including on failure or cancellation.
        using var audioTap = AudioTap.TryCreate(saveAudioWavPath);
        using var engine = new ListenEngine(recognizer, models);
        string? failure = null;
        void OnFailed(string message) { failure = message; source.Stop(); engine.CancelInput(); }
        void OnAudio(int _, float[] samples)
        {
            audioTap?.Write(samples);
            if (estimatedDuration > 0)
                progress?.Report(Math.Min(0.99, engine.FedSeconds / estimatedDuration));
        }
        engine.Failed += OnFailed;
        source.Finished += engine.CompleteInput;
        engine.Audio += OnAudio;
        tagger.Merged += (from, into) =>
        {
            foreach (var line in result.Lines.Where(l => l.Voice == from)) line.Voice = into;
        };
        if (prints != null)
            engine.Turns = (samples, heard) => new TurnFinder(prints.Embed, tagger.Nearest).Points(samples, heard.SentenceEnds());
        engine.Final += segment =>
        {
            token.ThrowIfCancellationRequested();
            result.Lines.Add(new TranscriptLine
            {
                Id = Guid.NewGuid().ToString("N"),
                T = Math.Max(0, segment.Start),
                End = Math.Max(segment.Start, segment.End),
                Src = segment.Text, SrcLang = segment.Lang, Fixes = segment.Fixes?.ToList(),
                Voice = segment.Samples != null && SpeakerLabels.Substantive(segment.Text) ? tagger.Voice(segment.Samples) : null
            });
        };
        try
        {
            engine.Start(source);
            using var registration = token.Register(() => { source.Stop(); engine.CancelInput(); });
            await engine.Completion.ConfigureAwait(false);
        }
        finally
        {
            source.Finished -= engine.CompleteInput;
            engine.Failed -= OnFailed;
            engine.Audio -= OnAudio;
            engine.Stop();
            await engine.StopCompletion.ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
        if (failure != null) throw new InvalidOperationException(failure);
        if (result.Lines.Count == 0) throw new MediaImportException(MediaFailure.NoSpeech);
        if (prints != null)
        {
            var vectors = new Dictionary<string, float[]>();
            foreach (var voice in result.Lines.Where(l => l.Voice != null).Select(l => l.Voice!.Value).Distinct())
                if (tagger.CentroidOf(voice) is { Length: > 0 } vec)
                    vectors[voice.ToString()] = vec;
            if (vectors.Count > 0) result.VoiceVectors = vectors;
        }
        // File sources append ~2 s of trailing silence for VAD flush; prefer actual decoded length over header estimate.
        var lastSegmentEnd = result.Lines.Max(l => l.End ?? l.T);
        var actualDuration = ResolveImportedDuration(estimatedDuration, engine.FedSeconds, lastSegmentEnd);
        result.EndedAt = result.StartedAt.AddSeconds(actualDuration);
        // Flush and close the RIFF header before returning so callers can immediately archive or read the WAV.
        audioTap?.Complete();
        progress?.Report(1);
        return result;
    }

    /// Computes final imported meeting duration from actual decoded audio and speech timestamps
    /// rather than trusting container header metadata (which can under-report VBR MP3/AAC/AMR files).
    internal static double ResolveImportedDuration(double estimatedDuration, double fedSeconds, double lastSegmentEnd)
    {
        var decodedSeconds = fedSeconds > 2.2 ? fedSeconds - 2.0 : fedSeconds;
        var baseDuration = decodedSeconds > 0 ? decodedSeconds : Math.Max(0, estimatedDuration);
        return Math.Max(Math.Max(0, lastSegmentEnd), baseDuration);
    }

    /// Detects partially-cached streaming videos (such as WeChat sparse MP4 caches where only the
    /// initial ~1 min was buffered and the remaining tail decodes as pure digital silence).
    public static bool LooksPartiallyCached(double totalSeconds, double activeSeconds, double lastActiveSeconds) =>
        totalSeconds >= 90.0
        && activeSeconds > 0.5
        && totalSeconds - lastActiveSeconds >= 60.0
        && activeSeconds / totalSeconds < 0.60;

    /// Side-taps 16 kHz mono samples into a PCM16 WAV file during media import.
    /// Keeps the finalized file only after `Complete()`; otherwise closes the handle and deletes it.
    internal sealed class AudioTap : IDisposable
    {
        private readonly object gate = new();
        private readonly string path;
        private readonly Pcm16WavWriter writer;
        private bool completed;
        private bool disposed;

        private AudioTap(string path, int sampleRate)
        {
            this.path = path;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            try
            {
                writer = new Pcm16WavWriter(path, sampleRate);
            }
            catch
            {
                TryDelete(path);
                throw;
            }
        }

        public static AudioTap? TryCreate(string? saveAudioWavPath, int sampleRate = Recognizer.SampleRate) =>
            string.IsNullOrWhiteSpace(saveAudioWavPath) ? null : new AudioTap(saveAudioWavPath, sampleRate);

        public void Write(float[] samples)
        {
            if (samples == null || samples.Length == 0) return;
            lock (gate)
            {
                if (disposed || completed) return;
                writer.Write(samples);
            }
        }

        public void Complete()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                try
                {
                    writer.Dispose();
                    completed = true;
                }
                catch
                {
                    TryDelete(path);
                    throw;
                }
            }
        }

        public void Dispose()
        {
            var shouldDelete = false;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                shouldDelete = !completed;
                try { writer.Dispose(); }
                catch { }
            }
            if (shouldDelete) TryDelete(path);
        }

        private static void TryDelete(string filePath)
        {
            try
            {
                if (File.Exists(filePath)) File.Delete(filePath);
            }
            catch { }
        }
    }
}
