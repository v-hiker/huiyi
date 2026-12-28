namespace HuiYi.Tests;

public sealed class SessionSpeakerMergeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("huiyi-speaker-merge-test-").FullName;

    [Fact]
    public void ArchivedMergeMovesAllLinesKeepsTargetNameAndCanBeUndoneOnce()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        Assert.False(store.MergeArchivedVoices(id, 20, 10));
        store.End();
        Assert.False(store.MergeArchivedVoices(id, 20, 30));
        Assert.True(store.MergeArchivedVoices(id, 20, 10));

        var merged = store.Snapshot(id)!;
        Assert.All(merged.Lines, line => Assert.Equal(10, line.Voice));
        Assert.DoesNotContain(20, SpeakerLabels.VoiceNumbers(merged).Keys);
        Assert.Equal("Daniel", Assert.Single(merged.VoiceNames!).Value);
        Assert.Equal("发言人1 负责回顾", merged.Notes!.Summary);
        var guess = Assert.Single(merged.VoiceGuesses!);
        Assert.Equal("10", guess.Key);
        Assert.Equal(new VoiceGuess("Target guess", "target"), guess.Value);

        store.Flush();
        var reloaded = new SessionStore(root);
        var saved = reloaded.Snapshot(id)!;
        Assert.All(saved.Lines, line => Assert.Equal(10, line.Voice));
        Assert.DoesNotContain(20, SpeakerLabels.VoiceNumbers(saved).Keys);
        Assert.Equal("Daniel", Assert.Single(saved.VoiceNames!).Value);
        Assert.Equal("发言人1 负责回顾", saved.Notes!.Summary);
        Assert.False(reloaded.CanUndoVoiceMerge(id));

        Assert.True(store.UpdateLineText(id, "fragment", "保留后续文字修改。"));
        Assert.True(store.CanUndoVoiceMerge(id));
        Assert.True(store.UndoVoiceMerge(id));
        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        var restored = store.Snapshot(id)!;
        Assert.Equal(new int?[] { 10, 10, 20 }, restored.Lines.Select(l => l.Voice));
        Assert.Equal("临时标签", restored.VoiceNames!["20"]);
        Assert.Equal("Daniel", restored.VoiceNames["10"]);
        Assert.Equal("发言人2 负责回顾", restored.Notes!.Summary);
        Assert.Equal("保留后续文字修改。", restored.Lines[2].Src);
        Assert.Equal(new VoiceGuess("Source guess", "source"), restored.VoiceGuesses!["20"]);
        Assert.Equal(new VoiceGuess("Target guess", "target"), restored.VoiceGuesses["10"]);
    }

    [Fact]
    public void UndoDoesNotOverwriteLaterSpeakerEdits()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        store.SetVoiceName(id, 10, "最新名字");
        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        Assert.Equal("最新名字", store.Snapshot(id)!.VoiceNames!["10"]);
    }

    [Fact]
    public void NotesGeneratedAfterMergingWithoutNotesBlockUndo()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store, withNotes: false);
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        Assert.True(store.CanUndoVoiceMerge(id));
        var notes = new MeetingNotes { Summary = "发言人1 负责回顾" };
        store.SetNotes(id, notes);

        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        var session = store.Snapshot(id)!;
        Assert.All(session.Lines, line => Assert.Equal(10, line.Voice));
        Assert.Equal(notes.Summary, session.Notes!.Summary);
    }

    [Fact]
    public void TodoCompletedInRewrittenNotesBlocksUndo()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        store.SetNotes(id, new MeetingNotes { Todos = [new NoteItem { Text = "跟进", Owner = "发言人2" }] });
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        Assert.True(store.CanUndoVoiceMerge(id));
        Assert.True(store.SetTodoDone(id, "跟进", "发言人1", null, true));

        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        Assert.True(Assert.Single(store.Snapshot(id)!.Notes!.Todos).Done);
    }

    [Theory]
    [InlineData("reassign")]
    [InlineData("delete")]
    [InlineData("sync")]
    public void LaterTranscriptChangesBlockUndo(string change)
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        Assert.True(store.CanUndoVoiceMerge(id));
        switch (change)
        {
            case "reassign": Assert.True(store.ReassignLineSpeaker(id, "fragment", "me", null)); break;
            case "delete": Assert.True(store.DeleteLine(id, "fragment")); break;
            case "sync":
                var original = store.Get(id);
                Assert.True(store.UpsertSynced(store.Snapshot(id)!));
                Assert.NotSame(original, store.Get(id));
                break;
        }
        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
    }

    [Fact]
    public void OnlyTheLatestMergeCanBeUndone()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        AddThirdVoice(store, id);
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        Assert.True(store.MergeArchivedVoices(id, 30, 10));
        Assert.True(store.UndoVoiceMerge(id));
        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        Assert.Equal(new int?[] { 10, 10, 10, 30 }, store.Snapshot(id)!.Lines.Select(l => l.Voice));
    }

    [Fact]
    public void ResumedMeetingBlocksArchivedMergeAndUndo()
    {
        var store = new SessionStore(root);
        var id = MakeMeeting(store);
        AddThirdVoice(store, id);
        store.End();
        Assert.True(store.MergeArchivedVoices(id, 20, 10));
        Assert.True(store.CanUndoVoiceMerge(id));
        store.Resume(id);

        Assert.Equal(id, store.LiveId);
        Assert.False(store.MergeArchivedVoices(id, 30, 10));
        Assert.False(store.CanUndoVoiceMerge(id));
        Assert.False(store.UndoVoiceMerge(id));
        Assert.Equal(new int?[] { 10, 10, 10, 30 }, store.Snapshot(id)!.Lines.Select(l => l.Voice));
    }

    private static void AddThirdVoice(SessionStore store, string id) => store.Mutate(id, s =>
        s.Lines.Add(new() { Id = "third-voice", Voice = 30, Src = "第三位发言人的测试逐字稿。" }));

    private static string MakeMeeting(SessionStore store, bool withNotes = true)
    {
        var id = store.Begin().Id;
        store.Mutate(id, s =>
        {
            s.Lines =
            [
                new() { Id = "one", Voice = 10, Src = "这是第一行测试逐字稿。" },
                new() { Id = "two", Voice = 10, Src = "这是第二行测试逐字稿。" },
                new() { Id = "fragment", Voice = 20, Src = "这是单行发言人。" },
            ];
            s.VoiceNames = new() { ["10"] = "Daniel", ["20"] = "临时标签" };
            s.VoiceGuesses = new() { ["10"] = new("Target guess", "target"), ["20"] = new("Source guess", "source") };
            if (withNotes) s.Notes = new() { Summary = "发言人2 负责回顾" };
        });
        return id;
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
