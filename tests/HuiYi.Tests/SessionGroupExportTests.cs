namespace HuiYi.Tests;

public sealed class SessionGroupExportTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "HuiYi-group-export-" + Guid.NewGuid().ToString("N"));
    private static Session Meeting(string id, string title) => new()
    {
        Id = id, Title = title, StartedAt = new DateTime(2026, 8, 1, 12, 0, 0, DateTimeKind.Local),
        EndedAt = new DateTime(2026, 8, 1, 12, 15, 0, DateTimeKind.Local),
        Notes = new MeetingNotes { Final = true, Summary = "Initial notes" },
    };

    [Fact]
    public void FilenameUsesLocalDateAndSanitizedTitle()
    {
        var session = Meeting("a", "会议 8月1日 12:00");
        session.Notes!.Title = "项目:甲/乙?";
        Assert.Equal("项目甲乙_2026-08-01.md", SessionGroupExport.FileName(session));
        session.Renamed = true;
        session.Title = "用户标题...";
        Assert.Equal("用户标题_2026-08-01.md", SessionGroupExport.FileName(session));
    }

    [Fact]
    public void ReexportReplacesOwnedFileAndRenamesItWithoutTouchingOtherFiles()
    {
        var session = Meeting("a", "Plan");
        var other = Meeting("b", "Plan");
        var meeting = Directory.CreateDirectory(Path.Combine(root, session.Id)).FullName;
        var otherMeeting = Directory.CreateDirectory(Path.Combine(root, other.Id)).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var userFile = Path.Combine(folder, "Plan_2026-08-01.md");
        File.WriteAllText(userFile, "User file");

        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.True(SessionGroupExport.TryWrite(other, otherMeeting, folder, SpeakerDisplayMode.Name));
        var ownedPath = Path.Combine(folder, "Plan_2026-08-01 (2).md");
        session.Notes!.Summary = "Revised notes";
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Contains(TranscriptExport.Markdown(session), File.ReadAllText(ownedPath));
        Assert.Equal(3, Directory.GetFiles(folder).Length);

        session.Title = "New name";
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.False(File.Exists(ownedPath));
        Assert.Contains("Revised notes", File.ReadAllText(Path.Combine(folder, "New name_2026-08-01.md")));
        Assert.Equal("User file", File.ReadAllText(userFile));
        Assert.Contains("Initial notes", File.ReadAllText(Path.Combine(folder, "Plan_2026-08-01 (3).md")));
    }

    [Fact]
    public void TermsOnlyNotesDoNotCreateOrReplaceAnAutomaticExport()
    {
        var session = Meeting("a", "Plan");
        var meeting = Directory.CreateDirectory(Path.Combine(root, session.Id)).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var index = Path.Combine(meeting, "group-export-paths.json");
        var notes = session.Notes!;
        notes.Summary = "";
        notes.Terms.Add(new() { Name = "HuiYi", Note = "会议助手", Heard = ["会意"] });
        session.Lines.Add(new() { Src = "逐字稿正文" });

        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.False(File.Exists(index));

        notes.Summary = "Approved notes";
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        var path = Assert.Single(Directory.GetFiles(folder));
        var markdown = File.ReadAllText(path);
        var ownership = File.ReadAllText(index);
        Assert.Contains("Approved notes", markdown);
        Assert.DoesNotContain("人名与术语", markdown);
        Assert.DoesNotContain("会意", markdown);

        session.Title = "New name";
        notes.Summary = "";
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Equal(path, Assert.Single(Directory.GetFiles(folder)));
        Assert.Equal(markdown, File.ReadAllText(path));
        Assert.Equal(ownership, File.ReadAllText(index));
    }

    [Fact]
    public void ReexportPreservesTheIndexedLegacyFileAndWritesTheNewName()
    {
        var meeting = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var session = Meeting("a", "Plan");
        const string legacyName = "2026-08-01 Plan.md";
        const string legacyContent = "<!-- HuiYi meeting YQ== -->\n\nLegacy content";
        var legacy = Path.Combine(folder, legacyName);
        File.WriteAllText(legacy, legacyContent);
        var key = OperatingSystem.IsWindows() ? folder.ToUpperInvariant() : folder;
        File.WriteAllText(Path.Combine(meeting, "group-export-paths.json"),
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [key] = legacyName }));

        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        session.Notes!.Summary = "Latest notes";
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Equal(legacyContent, File.ReadAllText(legacy));
        Assert.Contains("Latest notes", File.ReadAllText(Path.Combine(folder, "Plan_2026-08-01.md")));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public void UserReplacementOfOwnedFileIsPreserved()
    {
        var meeting = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "project")).FullName;
        var session = Meeting("a", "Plan");
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        var path = Path.Combine(folder, SessionGroupExport.FileName(session));
        File.WriteAllText(path, "User replacement");
        Assert.True(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Equal("User replacement", File.ReadAllText(path));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public void MissingOrUnwritableFolderReturnsFailure()
    {
        var meeting = Directory.CreateDirectory(Path.Combine(root, "a")).FullName;
        var folder = Path.Combine(root, "project");
        var session = Meeting("a", "Plan");
        Assert.False(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.False(Directory.Exists(folder));
        File.WriteAllText(folder, "Blocks creation of the export");
        Assert.False(SessionGroupExport.TryWrite(session, meeting, folder, SpeakerDisplayMode.Name));
        Assert.Equal("Blocks creation of the export", File.ReadAllText(folder));
    }

    [Fact]
    public void BindingStaysLocalAndSurvivesOrganizationSyncAndRestart()
    {
        var store = new SessionStore(root);
        var group = store.CreateGroup("Project");
        var folder = Path.Combine(root, "project");
        store.SetGroupExportFolder(group.Id, folder);
        var synced = store.ExportOrganizationSnapshot();
        store.ApplyOrganizationSnapshot(synced.Groups, synced.Sessions);
        var loaded = new SessionStore(root);
        Assert.Equal(folder, loaded.GroupExportFolder(group.Id));
        loaded.SetGroupExportFolder(group.Id, null);
        Assert.Null(new SessionStore(root).GroupExportFolder(group.Id));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
