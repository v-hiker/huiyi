namespace HuiYi;

public sealed partial class SessionStore
{
    private readonly object audioSaveGate = new();
    private readonly HashSet<Task> audioSaves = [];
    private readonly HashSet<string> redoTracks = [];
    private bool discardingRedoTracks;

    internal Task TrackRecordingSave(Func<Task> save) => TrackRecordingSave(Task.Run(save));

    internal Task TrackRecordingSave(Task task)
    {
        lock (audioSaveGate) audioSaves.Add(task);
        _ = task.ContinueWith(_ => { lock (audioSaveGate) audioSaves.Remove(task); },
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    /// Includes completed meetings whose listener has already been replaced. Does not wait for speaker correction.
    public async Task WaitRecordingSavesAsync()
    {
        while (true)
        {
            Task[] active;
            lock (audioSaveGate) active = [.. audioSaves];
            if (active.Length == 0) return;
            try { await Task.WhenAll(active).ConfigureAwait(false); }
            catch (Exception e) { Log.Debug($"audio: saving failed ({e.GetType().Name})"); }
        }
    }

    internal bool RetainRedoTracks(string?[] tracks)
    {
        lock (audioSaveGate)
        {
            if (discardingRedoTracks) return false;
            foreach (var path in tracks) if (path != null) redoTracks.Add(path);
            return true;
        }
    }

    internal void DeleteRecordingTracks(string?[] tracks)
    {
        foreach (var path in tracks)
        {
            if (path == null) continue;
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Log.Debug($"audio: temporary track cleanup failed ({e.GetType().Name})"); }
            lock (audioSaveGate) redoTracks.Remove(path);
        }
    }

    /// At exit, remove temporary sources without waiting for the correction using them.
    public void DiscardRedoTracks()
    {
        string[] paths;
        lock (audioSaveGate)
        {
            discardingRedoTracks = true;
            paths = [.. redoTracks];
        }
        DeleteRecordingTracks(paths);
    }

    /// Stage the single archive outside the meeting folder, then publish under the meeting's current title
    /// only if the meeting still exists. Keeps incomplete files out of playback and avoids overwriting older recordings.
    public string? WriteRecordingArchive(string id, string?[] tracks, Func<string, string?[], string?> create)
    {
        var source = tracks.FirstOrDefault(p => p != null);
        var stagingRoot = source != null && Path.GetDirectoryName(source) is { Length: > 0 } dir ? dir : root;
        var staging = Path.Combine(stagingRoot, $".recording-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            var produced = create(staging, tracks);
            if (string.IsNullOrEmpty(produced)
                || !AudioArchive.FindAudioFiles(staging).Contains(Path.GetFullPath(produced), StringComparer.OrdinalIgnoreCase))
                return null;
            lock (gate)
            {
                var folder = Folder(id);
                if (Get(id) is not { } session || !Directory.Exists(folder)) return null;
                var target = AudioArchive.AvailableTitledFile(folder, session.SuggestedFileName(Path.GetExtension(produced)));
                File.Move(produced, target);
                return target;
            }
        }
        finally
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { Log.Debug($"audio: archive staging cleanup failed ({e.GetType().Name})"); }
        }
    }

    /// Alias kept for callers using PR #73's name.
    public string? ArchiveRecording(string id, string?[] tracks, Func<string, string?[], string?> encode) =>
        WriteRecordingArchive(id, tracks, encode);

    internal string? KeepFallbackRecording(string id, string?[] tracks) => WriteRecordingArchive(id, tracks, (dir, inputs) =>
    {
        var wav = Path.Combine(dir, "audio.wav");
        return AudioArchive.MixWavsToMonoPcm16(inputs, wav) ? wav : null;
    });

    // Only rename a single recording that matches the previous suggestion. Legacy fixed names,
    // custom filenames and ambiguous sets of recordings keep their current names.
    private void RenameRecording(Session session, string previousTitle)
    {
        if (session.DisplayTitle == previousTitle) return;
        try
        {
            var folder = Folder(session.Id);
            var paths = AudioArchive.FindAudioFiles(folder).Where(path => MeetingFileName.MatchesSuggestion(
                Path.GetFileName(path), MeetingFileName.Create(session.StartedAt, previousTitle, Path.GetExtension(path))))
                .Take(2).ToArray();
            if (paths is not [var path]) return;
            var suggested = session.SuggestedFileName(Path.GetExtension(path));
            if (MeetingFileName.MatchesSuggestion(Path.GetFileName(path), suggested)) return;
            File.Move(path, AudioArchive.AvailableTitledFile(folder, suggested));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A player or another program may hold the file open. Keep it playable at its old path.
            Log.Debug($"audio: recording rename skipped ({e.GetType().Name})");
        }
    }
}
