using System.Text;

namespace HuiYi;

public sealed partial class SessionStore
{
    public string? GroupExportFolder(string groupId)
    {
        lock (gate) return organization.ExportFolders?.GetValueOrDefault(groupId);
    }

    public void SetGroupExportFolder(string groupId, string? folder) => ChangeOrganization(next =>
    {
        RequireGroup(next, groupId);
        if (folder == null) next.ExportFolders?.Remove(groupId);
        else (next.ExportFolders ??= [])[groupId] = Path.GetFullPath(folder);
    });
}

public static class SessionGroupExport
{
    public static string FileName(Session session) => session.SuggestedFileName(".md");

    /// Export ownership is tracked in the local meeting folder, and the marker protects files
    /// users have put in place of a previously exported file. Neither is part of session.json.
    public static bool TryWrite(Session session, string meetingFolder, string folder, SpeakerDisplayMode speakerDisplay)
    {
        // No notes body means there is no new automatic export; leave any previous file alone.
        if (!TranscriptExport.HasNotesBody(session.Notes)) return true;

        try
        {
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
            var indexPath = Path.Combine(meetingFolder, "group-export-paths.json");
            var exports = File.Exists(indexPath)
                ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(indexPath)) ?? []
                : [];
            var key = OperatingSystem.IsWindows() ? folder.ToUpperInvariant() : folder;
            // Only manage exports written with the new scheme. Keep existing date-first files, even
            // if the same title produces a new suggestion that happens to match an old filename.
            var marker = $"<!-- HuiYi meeting {Convert.ToBase64String(Encoding.UTF8.GetBytes(session.Id))} title-date -->";
            var oldName = exports.GetValueOrDefault(key);
            var name = FileName(session);
            var oldPath = oldName != null && Path.GetFileName(oldName) == oldName && oldName.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(folder, oldName) : null;
            if (oldPath != null && !Owns(oldPath, marker)) oldPath = null;

            string target;
            if (oldPath != null && MeetingFileName.MatchesSuggestion(oldName!, name))
                target = oldPath;
            else
            {
                target = Path.Combine(folder, name);
                for (var n = 2; File.Exists(target) || Directory.Exists(target); n++)
                    target = Path.Combine(folder, MeetingFileName.Numbered(name, n));
            }

            var markdown = marker + Environment.NewLine + Environment.NewLine + TranscriptExport.Markdown(session, speakerDisplay);
            // Rename in place first. A failure to write leaves the previous export intact.
            if (oldPath != null && oldPath != target)
            {
                File.Move(oldPath, target);
                try { SaveIndex(); }
                catch { File.Move(target, oldPath); throw; }
            }
            else if (oldPath == null) SaveIndex();
            AtomicWrite(target, markdown, replace: oldPath != null);
            return true;

            void SaveIndex()
            {
                exports[key] = Path.GetFileName(target);
                AtomicWrite(indexPath, System.Text.Json.JsonSerializer.Serialize(exports), replace: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException or System.Security.SecurityException)
        {
            Log.Debug($"group export: {e.GetType().Name}");
            return false;
        }
    }

    private static bool Owns(string path, string marker)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
        using var reader = File.OpenText(path);
        var first = new char[marker.Length];
        return reader.ReadBlock(first, 0, first.Length) == first.Length && first.AsSpan().SequenceEqual(marker) && reader.Peek() is '\r' or '\n';
    }

    private static void AtomicWrite(string path, string text, bool replace)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".huiyi-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (var writer = new StreamWriter(stream)) writer.Write(text);
            File.Move(temporary, path, overwrite: replace);
        }
        finally
        {
            stream.Dispose();
            try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
