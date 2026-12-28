using System.IO;
using HuiYi.Speech;

namespace HuiYi.App;

/// The steps of importing or transcribing media, for whoever shows progress (the import window's status line).
public enum ImportStage
{
    PreparingModels,
    Downloading,
    Recognizing,
    SavingAudio,
}

public sealed partial class AppModel
{
    /// Imports a media file (or, with `remote`, a video link) as a new meeting and returns its id. `stage` is called inline,
    /// on the caller's context, as each step starts; `progress` goes from 0 to 1 while recognizing. The temporary files are
    /// removed whatever happens. Errors may mention private file paths, so callers log only the exception type.
    public async Task<string> ImportMedia(string input, bool remote, bool keepAudio, Action<ImportStage>? stage,
        IProgress<double> progress, CancellationToken ct, Func<long, CancellationToken, Task<bool>>? ffmpegConsent = null,
        IProgress<FfmpegImportStage>? ffmpegStages = null, Func<bool>? sonioxConsent = null,
        IProgress<SonioxFileProgress>? sonioxProgress = null)
    {
        string? directory = null;
        var tempWav = keepAudio ? Path.Combine(Path.GetTempPath(), $"HuiYi-import-audio-{Guid.NewGuid():N}.wav") : null;
        string? title = null;
        async Task<string> ResolveInput()
        {
            if (!remote) return input;
            stage?.Invoke(ImportStage.Downloading);
            directory = Path.Combine(Path.GetTempPath(), "HuiYi-import-" + Guid.NewGuid().ToString("N"));
            var downloaded = await VideoDownload.Download(input, directory, ct);
            title = downloaded.Title;
            return downloaded.Path;
        }

        try
        {
            var templateId = Settings.DefaultTemplateId;
            Session session;
            // Only the import window can authorize this paid upload; non-interactive callers keep their existing route.
            if (Settings.UseSonioxAsr && sonioxConsent != null)
            {
                var key = AIKey.Read(SonioxRecognizer.KeyId);
                if (string.IsNullOrWhiteSpace(key)) throw new SonioxFileException(SonioxFileFailure.Configuration);
                var template = TemplateFor(null).Id;
                var vocabulary = Settings.GlossaryOn ? new SpeechVocabulary(Glossary.ActiveTerms(template, null),
                    text => Glossary.FixWithDetails(text, template, null)) : null;
                async Task<int> PrepareAudio(string wav, CancellationToken token)
                {
                    var path = await ResolveInput();
                    sonioxProgress?.Report(new(SonioxFileStage.Preparing));
                    return await Task.Run(() => WindowsMediaImport.ExtractSonioxWave(path, wav, progress, token,
                        remote ? null : ffmpegConsent, ffmpegStages), token);
                }
                session = await SonioxFileTranscription.RunAsync(remote ? "" : Path.GetFileNameWithoutExtension(input), PrepareAudio,
                    new SonioxAsyncClient(key), sonioxConsent, Settings.SonioxAsrLanguage, vocabulary, sonioxProgress, ct, tempWav);
            }
            else
            {
                stage?.Invoke(ImportStage.PreparingModels);
                if (!await EnsureEngines()) throw new ModelsNotReadyException();
                ct.ThrowIfCancellationRequested();
                var path = await ResolveInput();
                stage?.Invoke(ImportStage.Recognizing);
                session = await Task.Run(() => WindowsMediaImport.Recognize(path, Recognizer!, Models,
                    Settings.SpeakerVoices, progress, ct, tempWav, remote ? null : ffmpegConsent, ffmpegStages));
            }
            if (title != null) session.Title = title;
            session.TemplateId = templateId;
            ct.ThrowIfCancellationRequested();
            var id = await Task.Run(() => Store.Import(session));
            if (tempWav != null && File.Exists(tempWav))
            {
                stage?.Invoke(ImportStage.SavingAudio);
                await ArchiveImportedAudio(id, tempWav);
            }
            return id;
        }
        finally
        {
            try { if (tempWav != null && File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            if (directory != null) { try { Directory.Delete(directory, true); } catch { } }
        }
    }

    /// Keeps the imported audio with the meeting. A failure never blocks the already imported meeting; private paths stay
    /// out of the log.
    private async Task ArchiveImportedAudio(string id, string wav)
    {
        try
        {
            var archived = await Task.Run(() => Store.ArchiveRecording(id, [wav], WindowsAudioArchive.CompressToLocalArchive));
            if (!string.IsNullOrEmpty(archived))
                Store.SetHasAudio(id, true);
            else
                Log.Debug("import: audio archive skipped (empty)");
        }
        catch (Exception ex)
        {
            Log.Debug($"import: audio archive skipped ({ex.GetType().Name})");
        }
    }

    /// Recognizes a file into a meeting that is not saved anywhere. `progress` goes from 0 to 1.
    public async Task<Session> TranscribeFile(string file, IProgress<double> progress, CancellationToken ct)
    {
        if (!await EnsureEngines()) throw new ModelsNotReadyException();
        ct.ThrowIfCancellationRequested();
        var session = await Task.Run(() => WindowsMediaImport.Recognize(file, Recognizer!, Models,
            Settings.SpeakerVoices, progress, ct, null));
        session.TemplateId = Settings.DefaultTemplateId;
        return session;
    }
}
