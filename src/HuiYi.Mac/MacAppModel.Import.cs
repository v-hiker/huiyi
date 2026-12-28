using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Mac;

/// The steps of importing media, for whoever shows progress (the import window's status line).
public enum ImportStage
{
    PreparingModels,
    Downloading,
    Recognizing,
    SavingAudio,
}

public sealed partial class MacAppModel
{
    /// Imports a media file (or, with `remote`, a video link) as a new meeting and returns its id. `stage` is called inline,
    /// on the caller's context, as each step starts; `progress` goes from 0 to 1 while recognizing. The temporary files are
    /// removed whatever happens. Errors may mention private file paths, so callers log only the exception type.
    public async Task<string> ImportMedia(string input, bool remote, bool keepAudio, Action<ImportStage>? stage,
        IProgress<double> progress, CancellationToken ct, Func<Task<bool>>? sonioxConsent = null,
        IProgress<SonioxFileProgress>? sonioxProgress = null)
    {
        string? directory = null;
        var tempWav = keepAudio ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"HuiYi-import-audio-{Guid.NewGuid():N}.wav") : null;
        string? title = null;
        async Task<string> ResolveInput()
        {
            if (!remote) return input;
            stage?.Invoke(ImportStage.Downloading);
            directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HuiYi-import-" + Guid.NewGuid().ToString("N"));
            var downloaded = await MacVideoDownload.Download(input, directory, ct);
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
                ct.ThrowIfCancellationRequested();
                if (!await sonioxConsent()) throw new OperationCanceledException(ct);
                ct.ThrowIfCancellationRequested();
                var template = TemplateFor(null).Id;
                var vocabulary = Settings.GlossaryOn ? new SpeechVocabulary(Glossary.ActiveTerms(template, null),
                    text => Glossary.FixWithDetails(text, template, null)) : null;
                async Task<int> PrepareAudio(string wav, CancellationToken token)
                {
                    var path = await ResolveInput();
                    sonioxProgress?.Report(new(SonioxFileStage.Preparing));
                    return await Task.Run(() => MacMediaImport.ExtractSonioxWave(path, wav, token), token);
                }
                session = await SonioxFileTranscription.RunAsync(remote ? "" : Path.GetFileNameWithoutExtension(input), PrepareAudio,
                    new SonioxAsyncClient(key), () => true, Settings.SonioxAsrLanguage, vocabulary, sonioxProgress, ct, tempWav);
            }
            else
            {
                stage?.Invoke(ImportStage.PreparingModels);
                if (!await EnsureEngines()) throw new ModelsNotReadyException();
                ct.ThrowIfCancellationRequested();
                var path = await ResolveInput();
                stage?.Invoke(ImportStage.Recognizing);
                session = await Task.Run(() => MacMediaImport.Recognize(path, Recognizer!, Models,
                    Settings.SpeakerVoices, progress, ct, tempWav), ct);
            }
            if (title != null) session.Title = title;
            session.TemplateId = templateId;
            ct.ThrowIfCancellationRequested();
            var id = await Task.Run(() => Store.Import(session));
            Log.Debug($"import: {session.Lines.Count} lines");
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
            var archived = await Task.Run(() => Store.ArchiveRecording(id, [wav], MacAudioArchive.CompressToLocalArchive));
            if (!string.IsNullOrEmpty(archived)) Store.SetHasAudio(id, true);
        }
        catch (Exception e)
        {
            Log.Debug($"import: audio archive skipped ({e.GetType().Name})");
        }
    }

    /// Recognizes a file into a meeting that is not saved anywhere. `progress` goes from 0 to 1.
    public async Task<Session> TranscribeFile(string file, IProgress<double> progress, CancellationToken ct)
    {
        if (!await EnsureEngines()) throw new ModelsNotReadyException();
        ct.ThrowIfCancellationRequested();
        var session = await Task.Run(() => MacMediaImport.Recognize(file, Recognizer!, Models,
            Settings.SpeakerVoices, progress, ct, null), ct);
        session.TemplateId = Settings.DefaultTemplateId;
        return session;
    }
}
