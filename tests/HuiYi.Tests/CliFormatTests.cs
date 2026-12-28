using System.Text.Json;
using HuiYi.Cli;

namespace HuiYi.Tests;

public sealed class CliFormatTests
{
    private const string Odd = "\"引号\" \n 换行 😀";

    private static Session Odds() => new()
    {
        Id = "20261201-100000-aaaa", Title = "t", StartedAt = DateTime.UtcNow, EndedAt = DateTime.UtcNow,
        Lines = [new TranscriptLine { Id = "l0", Src = Odd, T = 1.0 }],
    };

    [Fact]
    public void JsonAndSrtSurviveOddText()
    {
        var json = CliFormat.Transcript(Odds(), "json");
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(Odd, doc.RootElement[0].GetProperty("text").GetString());

        var srt = CliFormat.Transcript(Odds(), "srt");
        Assert.StartsWith("1\n00:00:01,000 --> ", srt);
        Assert.Contains("\"引号\"   换行 😀", srt);
    }

    [Fact]
    public void JsonKeepsCjkReadable() => Assert.Contains("中文", CliFormat.Json(new { Name = "中文" }));

    [Fact]
    public void NotesRenderTodoBoxes()
    {
        var s = Odds();
        s.Notes = new MeetingNotes { Summary = "摘要", Todos = [new() { Text = "写报告", Owner = "小王", Done = true }] };
        var md = CliFormat.Notes(s, "md");
        Assert.Contains("[x] 写报告（小王）", md);
        Assert.Equal("", CliFormat.Notes(Odds(), "md"));
    }

    [Fact]
    public void MarkdownAndTextKeepBodyAndCustomSectionWithoutProofreadingTerms()
    {
        var s = Odds();
        s.Lines[0].Voice = 7;
        s.VoiceNames = new() { ["7"] = "王敏" };
        s.Notes = new MeetingNotes
        {
            Summary = "发言人1确认了安排。",
            Sections =
            [
                new() { Title = "待办事项", Style = "todo", Items = [new() { Text = "写报告", Owner = "李佳" }] },
                new() { Title = "人名与术语", Items = [new() { Text = "自定义栏目内容" }] },
            ],
            Terms = [new() { Name = "HuiYi", Note = "会议助手", Heard = ["会意"] }],
        };

        var markdown = TranscriptExport.Markdown(s);
        Assert.Contains("王敏**", markdown); // Speaker label in the transcript, not just the name in the notes.
        foreach (var export in new[] { markdown, CliFormat.Notes(s, "md"), CliFormat.Notes(s, "txt") })
        {
            Assert.Contains("王敏确认了安排", export);
            Assert.Contains("李佳", export);
            Assert.Single(export.Split('\n'), line => line.Contains("人名与术语"));
            Assert.Contains("自定义栏目内容", export);
            Assert.DoesNotContain("HuiYi", export);
            Assert.DoesNotContain("会议助手", export);
            Assert.DoesNotContain("会意", export);
        }
    }

    [Fact]
    public void TermsOnlyNotesHaveNoTextBodyAndKeepTheirJsonAfterReload()
    {
        var root = Directory.CreateTempSubdirectory("huiyi-export-notes-");
        try
        {
            var store = new SessionStore(root.FullName);
            var s = store.Begin();
            store.Mutate(s.Id, x => x.Lines.Add(new() { Src = "逐字稿正文" }));
            store.End();
            store.SetNotes(s.Id, new() { Terms = [new() { Name = "HuiYi", Note = "会议助手", Heard = ["会意"] }] });
            store.Flush();

            var loaded = new SessionStore(root.FullName).Snapshot(s.Id)!;
            Assert.False(loaded.Notes!.IsEmpty);
            Assert.Empty(CliFormat.Notes(loaded, "md"));
            Assert.Empty(CliFormat.Notes(loaded, "txt"));
            var saved = Assert.Single(loaded.Notes.Terms);
            Assert.Equal("HuiYi", saved.Name);
            Assert.Equal("会议助手", saved.Note);
            Assert.Equal("会意", Assert.Single(saved.Heard));
            using var doc = JsonDocument.Parse(CliFormat.Notes(loaded, "json"));
            var term = Assert.Single(doc.RootElement.GetProperty("terms").EnumerateArray());
            Assert.Equal(saved.Name, term.GetProperty("name").GetString());
            Assert.Equal(saved.Note, term.GetProperty("note").GetString());
            Assert.Equal(saved.Heard[0], term.GetProperty("heard")[0].GetString());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void TermsOnlyNotesDoNotBlockTranscriptOrCleanedMarkdown()
    {
        var s = new Session { StartedAt = DateTime.UtcNow, Notes = new() { Terms = [new() { Name = "会译" }] } };
        Assert.False(TranscriptExport.CanExportMarkdown(s));
        Assert.Empty(TranscriptExport.Markdown(s));

        s.Cleaned = new() { Paragraphs = [new() { Text = "整理稿正文" }] };
        Assert.True(TranscriptExport.CanExportMarkdown(s));
        Assert.Contains("整理稿正文", TranscriptExport.Cleaned(s, markdown: false));
        s.Lines.Add(new() { Src = "逐字稿正文" });
        var markdown = TranscriptExport.Markdown(s);
        Assert.DoesNotContain("## 纪要", markdown);
        Assert.Contains("整理稿正文", markdown);
        Assert.Contains("逐字稿正文", markdown);
    }

    [Fact]
    public void MeetingRowIsTabSeparated()
    {
        var row = CliFormat.MeetingRow(Odds(), new SessionGroup("g", "周会"));
        Assert.Equal(5, row.Split('\t').Length);
        Assert.Contains("周会", row);
    }
}
