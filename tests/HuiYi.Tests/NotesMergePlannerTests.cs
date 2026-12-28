using System.Text.Json;
using HuiYi;

namespace HuiYi.Tests;

public class NotesMergePlannerTests
{
    [Theory]
    [InlineData(0, 20000, "Full")]
    [InlineData(8, 6000, "Full")]
    [InlineData(9, 1000, "Compact")]
    [InlineData(1, 6001, "Compact")]
    [InlineData(16, 12000, "Compact")]
    [InlineData(17, 1000, "Partitioned")]
    [InlineData(1, 12001, "Partitioned")]
    public void ChoosesBeforeSending(int count, int chars, string expected) =>
        Assert.Equal(expected, NotesMergePlanner.Choose(count, chars).ToString());

    [Fact]
    public void GroupsRespectSizeAndKeepAnOversizedTopicWhole()
    {
        var groups = NotesMergePlanner.Groups(new[] { 3, 2, 1 }.Select(i => new NoteTopic
        {
            FirstLine = i, EvidenceLines = [i], Summary = new string('a', i == 3 ? 6500 : 3200),
        })).ToList();
        Assert.Equal(3, groups.Count);
        Assert.Contains("L1", groups[0]);
        Assert.Contains("L2", groups[1]);
        Assert.Contains(new string('a', 6500), groups[2]);
    }

    [Theory]
    [InlineData(9, 0)]
    [InlineData(17, 3)]
    [InlineData(27, 4)]
    [InlineData(17, 3, true)]
    public async Task PlansBeforeFirstMergeAndRestoresEveryCitation(int count, int groups, bool truncate = false)
    {
        var lines = Enumerable.Range(1, count + 1).Select(i => new TranscriptLine
        {
            Id = i.ToString(), T = i * 30, Src = i > count ? new string('x', 30000) : "Plan",
        }).ToList();
        var topics = Enumerable.Range(1, count).Select(i => new
        {
            id = $"L{i}", title = $"Subject {i}", summary = "Overview",
            points = new[] { new { text = $"Detail {i}", evidence = new[] { $"L{i}" } } },
            evidence = new[] { $"L{i}" },
        });
        var todos = new[] { new { text = "Send report", evidence = new[] { "L1" } } };
        var leaf = JsonSerializer.Serialize(new { summary = "Planning", topics, todos });
        var seen = new List<string>();
        var finals = 0;
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            prompt =>
            {
                if (!prompt.StartsWith("Summarize this discussion group"))
                    return Task.FromResult(prompt.Contains("[L1 ") ? leaf : """{"summary":"Other","topics":[]}""");
                using var doc = JsonDocument.Parse(prompt.Split('\n', 2)[1]);
                var batch = doc.RootElement.GetProperty("topics");
                Assert.InRange(batch.GetArrayLength(), 1, 8);
                seen.AddRange(batch.EnumerateArray().Select(t => t.GetProperty("id").GetString()!));
                if (truncate && seen.Count == 8) throw new AiException(AiFailure.Parse) { OutputTruncated = true };
                return Task.FromResult("""{"summary":"Group digest"}""");
            }, finalChat: prompt =>
            {
                finals++;
                Assert.StartsWith("Merge only meeting-level fields", prompt);
                Assert.Contains("Send report", prompt);
                if (groups > 0)
                {
                    Assert.Equal(truncate, prompt.Contains("Detail 1"));
                    Assert.Equal(truncate ? groups - 1 : groups, prompt.Split("Group digest").Length - 1);
                }
                return Task.FromResult(JsonSerializer.Serialize(new { summary = "Meeting", topics = Array.Empty<object>(), todos }));
            });
        Assert.Equal(1, finals);
        Assert.Equal(Enumerable.Range(1, groups == 0 ? 0 : count).Select(i => $"L{i}"), seen);
        Assert.Equal(Enumerable.Range(1, count), result.Topics.Select(t => Assert.Single(Assert.Single(t.PointEvidenceLines!))));
        Assert.Equal(1, Assert.Single(Assert.Single(result.Todos).EvidenceLines!));
    }
}
