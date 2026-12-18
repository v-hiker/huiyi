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
        IProgress<FfmpegImportStage>? ffmpegStages = null)
    {
        string? directory = null;
        var tempWav = keepAudio ? Path.Combine(Path.GetTempPath(), $"HuiYi-import-audio-{Guid.NewGuid():N}.wav") : null;
        try
        {
            stage?.Invoke(ImportStage.PreparingModels);
            if (!await EnsureEngines()) throw new ModelsNotReadyException();
            ct.ThrowIfCancellationRequested();
            var path = input;
            string? title = null;
            if (remote)
            {
                stage?.Invoke(ImportStage.Downloading);
                directory = Path.Combine(Path.GetTempPath(), "HuiYi-import-" + Guid.NewGuid().ToString("N"));
                var downloaded = await VideoDownload.Download(input, directory, ct);
                path = downloaded.Path;
                title = downloaded.Title;
            }
            stage?.Invoke(ImportStage.Recognizing);
            var session = await Task.Run(() => WindowsMediaImport.Recognize(path, Recognizer!, Models,
                Settings.SpeakerVoices, progress, ct, tempWav, remote ? null : ffmpegConsent, ffmpegStages));
            if (title != null) session.Title = title;
            session.TemplateId = Settings.DefaultTemplateId;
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
            var folder = Store.SessionFolder(id);
            var archived = await Task.Run(() => WindowsAudioArchive.CompressToLocalArchive(folder, [wav]));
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
