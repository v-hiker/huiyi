using System.Text.Json;
using HuiYi.Sync;
using Xunit;

namespace HuiYi.Tests;

public class CleanupTests
{
    private static TranscriptLine Line(string id, double t, string text, int? voice = 1, string speaker = "them", double? end = null) =>
        new() { Id = id, T = t, End = end ?? t + 3, Src = text, Speaker = speaker, Voice = voice };

    [Fact]
    public void ParagraphsFollowTheSpeakerAndBreakAtLongPauses()
    {
        var groups = CleanupPrompt.Paragraphs([
            Line("a", 0, "嗯那个我们先看一下"),
            Line("b", 4, "进度的话就是"),
            Line("c", 8, "好的", voice: 2),
            Line("d", 11, "我补充一句", speaker: "me", voice: null),
            Line("e", 60, "过了很久又说", speaker: "me", voice: null),
            Line("f", 64, "   "),
        ]);
        Assert.Equal([["a", "b"], ["c"], ["d"], ["e"]], groups.Select(g => g.Lines.Select(l => l.Id).ToList()).ToList());
        Assert.Equal("嗯那个我们先看一下进度的话就是", groups[0].Text);
    }

    [Fact]
    public void LongTalkIsSplitIntoReadableParagraphs()
    {
        var lines = Enumerable.Range(0, 10).Select(i => Line($"l{i}", i * 5, new string('说', 150))).ToList();
        var groups = CleanupPrompt.Paragraphs(lines);
        Assert.True(groups.Count > 1);
        Assert.All(groups, g => Assert.True(g.Text.Length <= CleanupPrompt.ParagraphChars));
        Assert.Equal(10, groups.Sum(g => g.Lines.Count));
    }

    [Fact]
    public void LatinLinesAreJoinedWithASpaceAndChineseRunOn() =>
        Assert.Equal("we ship on Friday.然后再看", CleanupPrompt.Join(["we ship", "on Friday.", "然后再看"]));

    [Fact]
    public void RequestsAreBoundedAndKeepEveryParagraphOnce()
    {
        var lines = Enumerable.Range(0, 60).Select(i => Line($"l{i}", i * 40, new string('话', 400), voice: i % 2)).ToList();
        var groups = CleanupPrompt.Paragraphs(lines);
        var chunks = CleanupPrompt.Chunks(groups);
        Assert.True(chunks.Count > 1);
        Assert.Equal(Enumerable.Range(0, groups.Count), chunks.SelectMany(c => c));
        Assert.All(chunks, c => Assert.True(c.Sum(i => groups[i].Text.Length) <= CleanupPrompt.ChunkChars));
    }

    [Fact]
    public void PromptNamesSpeakersByNumberAndCarriesTheGlossary()
    {
        var groups = CleanupPrompt.Paragraphs([Line("a", 0, "江松说上线定在21号"), Line("b", 5, "我同意", speaker: "me", voice: null)]);
        var prompt = CleanupPrompt.Build(groups, [0, 1], l => l.Speaker == "me" ? "我" : "发言人1", ["江充 (the transcript writes it 江松)"]);
        Assert.Contains("[P1 发言人1] 江松说上线定在21号", prompt);
        Assert.Contains("[P2 我] 我同意", prompt);
        Assert.Contains("江充 (the transcript writes it 江松)", prompt);
        Assert.Contains("Never translate", prompt);
    }

    [Fact]
    public void RepliesAreReadEvenWhenSlightlyBroken()
    {
        var parsed = CleanupPrompt.Parse("""
            好的：
            {"paragraphs":[{"id":1,"text":"我们先看一下进度。","flags":[{"text":"江松","note":"可能是江充"}]},{"id":"P2","text":"好的。"},{"id":3,"text":""},]}
            """);
        Assert.NotNull(parsed);
        Assert.Equal("我们先看一下进度。", parsed![1].Text);
        Assert.Equal("江松", Assert.Single(parsed[1].Flags).Text);
        Assert.Equal("好的。", parsed[2].Text);
        Assert.False(parsed.ContainsKey(3));
        Assert.Null(CleanupPrompt.Parse("抱歉，我无法完成"));
    }

    [Theory]
    [InlineData("嗯那个上线日期是12月21号，预算300万", "上线日期是12月21号，预算300万。", true)]
    [InlineData("上线日期是12月21号", "上线日期是12月22号。", false)]
    [InlineData("预算大概是300万左右吧", "预算约三百万。", false)]
    [InlineData("我们就是说这个这个这个方案呢其实我觉得还是可以的然后大家再看看有没有别的问题", "方案可行。", false)]
    [InlineData("对", "对。", true)]
    public void NumbersAreNeverChangedAndNothingIsSummarised(string original, string cleaned, bool faithful) =>
        Assert.Equal(faithful, CleanupPrompt.Faithful(original, cleaned));

    [Fact]
    public void AnUnfaithfulOrMissingReplyKeepsWhatWasSaid()
    {
        var g = CleanupPrompt.Paragraphs([Line("a", 12, "嗯上线是21号"), Line("b", 15, "对吧")])[0];
        var changed = CleanupPrompt.Paragraph(g, ("上线是22号。", []));
        Assert.Equal("嗯上线是21号对吧", changed.Text);
        Assert.True(changed.Kept);
        Assert.Equal(["a", "b"], changed.Lines);
        Assert.Equal(12, changed.T);

        var missing = CleanupPrompt.Paragraph(g, null);
        Assert.True(missing.Kept);

        var good = CleanupPrompt.Paragraph(g, ("上线是21号，对吧？", [new CleanFlag { Text = "21号", Note = "确认日期" }, new CleanFlag { Text = "不在文中", Note = "x" }]));
        Assert.Null(good.Kept);
        Assert.Equal("上线是21号，对吧？", good.Text);
        Assert.Equal("21号", Assert.Single(good.Flags!).Text);
    }

    private static Session Meeting() => new()
    {
        Id = "m1",
        Title = "周会",
        StartedAt = new DateTime(2026, 12, 16, 6, 0, 0, DateTimeKind.Utc),
        EndedAt = new DateTime(2026, 12, 16, 6, 30, 0, DateTimeKind.Utc),
        Lines = [Line("a", 0, "嗯上线是21号"), Line("b", 5, "好的", speaker: "me", voice: null)],
        VoiceNames = new() { ["1"] = "Daniel" },
        Cleaned = new CleanTranscript
        {
            Paragraphs =
            [
                new CleanParagraph { Lines = ["a"], T = 0, Text = "上线是21号。", Flags = [new CleanFlag { Text = "21号", Note = "确认日期" }] },
                new CleanParagraph { Lines = ["b"], T = 5, Text = "好的。" },
            ],
            Covered = 2,
            UpdatedAt = new DateTime(2026, 12, 16, 7, 0, 0, DateTimeKind.Utc),
        },
    };

    [Fact]
    public void ExportsCarryTheCleanedTextWithSpeakersAndTimes()
    {
        var s = Meeting();
        var md = TranscriptExport.Markdown(s);
        Assert.Contains("## 整理稿", md);
        Assert.True(md.IndexOf("## 整理稿", StringComparison.Ordinal) < md.IndexOf("## 逐字稿", StringComparison.Ordinal));
        Assert.Contains("Daniel**", md);
        Assert.Contains("> 待确认：21号 — 确认日期", md);

        var text = TranscriptExport.Cleaned(s, markdown: false);
        Assert.Contains("周会 · 整理稿", text);
        Assert.Contains("Daniel", text);
        Assert.Contains("我", text);
        Assert.DoesNotContain("**", text);
        Assert.Equal("", TranscriptExport.Cleaned(new Session { Lines = s.Lines }));
    }

    [Fact]
    public void SavedAndReadBackInCamelCase()
    {
        var json = JsonSerializer.Serialize(Meeting(), Json.Options);
        Assert.Contains("\"cleaned\":{\"paragraphs\":[{\"lines\":[\"a\"]", json);
        Assert.DoesNotContain("\"kept\"", json);
        var back = JsonSerializer.Deserialize<Session>(json, Json.Options)!;
        Assert.Equal("上线是21号。", back.Cleaned!.Paragraphs[0].Text);
        Assert.Null(JsonSerializer.Deserialize<Session>("""{"id":"x","lines":[]}""", Json.Options)!.Cleaned);
    }

    [Fact]
    public void StoreCopiesKeepTheCleanedText()
    {
        var root = Path.Combine(Path.GetTempPath(), "huiyi-cleanup-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SessionStore(root);
            var id = store.Begin().Id;
            store.Mutate(id, s => s.Lines.Add(Line("a", 0, "嗯上线是21号")));
            store.End();
            store.SetCleaned(id, Meeting().Cleaned);
            Assert.Equal("上线是21号。", store.Snapshot(id)!.Cleaned!.Paragraphs[0].Text);
            Assert.Contains("## 整理稿", TranscriptExport.Markdown(store.Snapshot(id)!));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void SyncKeepsTheNewerCleanedText()
    {
        var local = Meeting();
        var remote = Meeting();
        remote.Cleaned!.Paragraphs[1].Text = "好的，没问题。";
        remote.Cleaned.UpdatedAt = local.Cleaned!.UpdatedAt.AddMinutes(5);
        Assert.Equal("好的，没问题。", SyncEngine.MergeSessions(local, remote, preferLocal: true).Cleaned!.Paragraphs[1].Text);

        remote.Cleaned.UpdatedAt = local.Cleaned.UpdatedAt.AddMinutes(-5);
        Assert.Equal("好的。", SyncEngine.MergeSessions(local, remote, preferLocal: true).Cleaned!.Paragraphs[1].Text);

        local.Cleaned = null;
        Assert.NotNull(SyncEngine.MergeSessions(local, remote, preferLocal: true).Cleaned);
    }
}
