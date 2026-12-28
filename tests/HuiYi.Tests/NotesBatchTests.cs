using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HuiYi;

namespace HuiYi.Tests;

public class NotesBatchTests
{
    [Fact]
    public async Task LongSingleLineIsCompleteAndRequestsAreBounded()
    {
        var source = string.Concat(Enumerable.Range(0, 10000).Select(i => $"唯一{i:D5}😀"));
        var lines = new List<TranscriptLine> { new() { Id = "a", T = 1234, Src = source } };
        var prompts = new List<string>();
        var active = 0;
        var peak = 0;
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            async p =>
            {
                var count = Interlocked.Increment(ref active);
                lock (prompts) { peak = Math.Max(peak, count); prompts.Add(p); }
                await Task.Delay(10);
                Interlocked.Decrement(ref active);
                return "{\"summary\":\"Meeting summary\",\"topics\":[]}";
            });
        Assert.NotNull(result);
        Assert.Equal(2, peak);
        Assert.All(prompts, p => Assert.True(p.Length <= NotesBatch.MaxPromptChars));
        var extracted = prompts.Where(p => !p.Contains("Ordered partial notes (JSON)")).Select(p =>
        {
            var start = p.IndexOf("[L1 ", StringComparison.Ordinal);
            start = p.IndexOf("] ", start, StringComparison.Ordinal) + 2;
            var end = p.IndexOf("\n\nThis meeting ran", start, StringComparison.Ordinal);
            return p[start..end];
        });
        Assert.Equal(source, string.Concat(extracted.OrderBy(x => source.IndexOf(x, StringComparison.Ordinal))));
    }
    [Fact]
    public async Task HierarchyKeepsOrderEvidenceDateAndEveryTemplateSection()
    {
        var lines = Enumerable.Range(0, 18).Select(i => new TranscriptLine
        {
            Id = i.ToString(), Voice = 4, T = 600 + i * 300, Src = $"marker{i:D2} speaker words " + new string('x', 9000)
        }).ToList();
        var template = NoteTemplates.Find("weekly", []);
        var start = new DateTime(2026, 11, 4, 14, 0, 0, DateTimeKind.Local);
        var merges = 0;
        var result = await NotesBatch.Generate(lines, "English", new Dictionary<int, string> { [1] = "Alice" }, template, start,
            async prompt =>
            {
                Assert.True(prompt.Length <= NotesBatch.MaxPromptChars);
                Assert.Contains("2026年11月4日（周三）14:00", prompt);
                foreach (var section in template.Sections) Assert.Contains($"\"{section.Key}\": [", prompt);
                List<int> ids;
                if (prompt.Contains("Ordered partial notes (JSON)"))
                {
                    Interlocked.Increment(ref merges);
                    ids = System.Text.RegularExpressions.Regex.Matches(prompt, "order-(\\d+(?:,\\d+)*)")
                        .SelectMany(m => m.Groups[1].Value.Split(',').Select(int.Parse)).ToList();
                    Assert.Equal(ids.OrderBy(i => i), ids);
                    Assert.Contains("never rebase times", prompt);
                }
                else
                {
                    Assert.Contains("Alice]", prompt);
                    ids = System.Text.RegularExpressions.Regex.Matches(prompt, "marker(\\d+)")
                        .Select(m => int.Parse(m.Groups[1].Value)).ToList();
                    // Finish earlier chunks later to exercise result ordering independently of completion order.
                    // A continuation-only chunk can have no marker of its own.
                    await Task.Delay(ids.FirstOrDefault() % 2 == 0 ? 20 : 1);
                }
                return "{\"summary\":\"Meeting order-" + string.Join(",", ids) +
                    "\",\"topics\":[],\"todos\":[{\"text\":\"Deliver report\",\"owner\":\"Alice\",\"due\":\"11月6日\",\"evidence\":[\"L18\"]}]}";
            });
        Assert.True(merges >= 3);
        Assert.Equal("Meeting order-" + string.Join(",", Enumerable.Range(0, 18)), result.Summary);
        Assert.Equal(lines[17].T, result.Todos[0].T);
        Assert.Equal("Alice", result.Todos[0].Owner);
        Assert.Equal(template.Sections.Select(s => s.Key), result.Sections!.Select(s => s.Key));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("language")]
    [InlineData("discussion")]
    [InlineData("timeout")]
    public async Task RetriesUnusableResultsAndTransientFailures(string failure)
    {
        var calls = 0;
        var result = await NotesBatch.Generate([new() { Src = "A decision" }], "English", null,
            NoteTemplates.BuiltIn[0], DateTime.UtcNow, prompt =>
            {
                if (++calls == 1)
                {
                    if (failure == "timeout") throw new AiException(AiFailure.Timeout);
                    return Task.FromResult(failure switch
                    {
                        "language" => "{\"summary\":\"这是完全中文的会议纪要内容\",\"topics\":[]}",
                        "discussion" => "{\"summary\":\"Meeting summary\"}",
                        _ => "invalid"
                    });
                }
                if (failure == "discussion") Assert.Contains(NotesPrompt.DiscussionRetry.Trim(), prompt);
                return Task.FromResult("{\"summary\":\"Valid meeting summary\",\"topics\":[]}");
            });
        Assert.Equal(2, calls);
        Assert.Equal("Valid meeting summary", result.Summary);
    }

    [Theory]
    [InlineData(AiFailure.InvalidKey)]
    [InlineData(AiFailure.NoKey)]
    [InlineData(AiFailure.RateLimited)]
    public async Task DoesNotMultiplyAuthenticationOrClientRateLimitRetries(AiFailure failure)
    {
        var calls = 0;
        var exception = await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate([new() { Src = "Decision" }],
            "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow, _ =>
            {
                calls++;
                throw new AiException(failure);
            }));
        Assert.Equal(failure, exception.Failure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OversizedTemplateFailsBeforeSending()
    {
        var template = new NoteTemplate { Focus = new string('x', 25000) };
        var calls = 0;
        await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate([new() { Src = "Decision" }],
            "English", null, template, DateTime.UtcNow, _ => { calls++; return Task.FromResult("{}"); }));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task NearLimitRepliesRemainBoundedAtEveryMergeLevel()
    {
        var merges = 0;
        await NotesBatch.Generate([new() { Src = new string('x', 350000) }], "English", null,
            NoteTemplates.BuiltIn[0], DateTime.UtcNow, prompt =>
            {
                Assert.True(prompt.Length <= NotesBatch.MaxPromptChars);
                if (prompt.Contains("Ordered partial notes (JSON)")) Interlocked.Increment(ref merges);
                return Task.FromResult("{\"summary\":\"" + new string('x', 5900) + "\",\"topics\":[]}");
            });
        Assert.True(merges >= 10);
    }

    [Fact]
    public async Task EveryBuiltInTemplateFitsAndRetainsItsSections()
    {
        foreach (var template in NoteTemplates.BuiltIn)
        {
            var result = await NotesBatch.Generate([new() { Src = "A meeting decision" }], "English", null,
                template, DateTime.UtcNow, prompt =>
                {
                    Assert.True(prompt.Length <= NotesBatch.MaxPromptChars);
                    foreach (var section in template.Sections) Assert.Contains($"\"{section.Key}\": [", prompt);
                    return Task.FromResult("{\"summary\":\"Meeting summary\",\"topics\":[]}");
                });
            Assert.Equal(template.Sections.Select(s => s.Key), result.Sections!.Select(s => s.Key));
        }
    }

    [Fact]
    public async Task LegacyMergeGetsOnlyValidatedDiscussionAndNotAnUnrequestedFishbone()
    {
        var lines = new TranscriptLine[]
        {
            new() { Id = "one", T = 30, Src = new string('x', 42000) },
            new() { Id = "two", T = 170, Src = new string('y', 42000) },
        };
        var merges = 0;
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow, prompt =>
        {
            Assert.DoesNotContain("fishbone", prompt);
            Assert.DoesNotContain("Outside fragment", prompt);
            var topics = new JsonArray();
            if (prompt.Contains("Ordered partial notes (JSON)"))
            {
                Interlocked.Increment(ref merges);
                foreach (var child in prompt.Split('\n').Where(s => s.StartsWith("{\"title\":") && s.EndsWith('}')))
                    foreach (var topic in JsonNode.Parse(child)!["topics"]!.AsArray()) topics.Add(topic!.DeepClone());
            }
            else
            {
                var ids = Regex.Matches(prompt, @"\[L([12]) ").Select(m => m.Groups[1].Value).Distinct().ToList();
                foreach (var id in ids)
                {
                    var points = new JsonArray(new JsonObject { ["text"] = $"Discuss option {id}", ["evidence"] = new JsonArray($"L{id}") });
                    if (ids.Count == 1) points.Add(new JsonObject
                    {
                        ["text"] = "Outside fragment", ["evidence"] = new JsonArray(id == "1" ? "L2" : "L1"),
                    });
                    topics.Add(new JsonObject
                    {
                        ["title"] = "Review", ["id"] = $"L{id}", ["summary"] = $"They reviewed option {id}.",
                        ["evidence"] = new JsonArray($"L{id}"), ["points"] = points,
                        ["fishbone"] = new JsonObject { ["question"] = "Do not echo me" },
                    });
                }
            }
            return Task.FromResult(new JsonObject { ["summary"] = "Meeting summary", ["topics"] = topics }.ToJsonString());
        });
        Assert.True(merges >= 2);
        Assert.Equal([30d, 170d], result.Topics.Select(topic => topic.Start));
        for (var i = 0; i < result.Topics.Count; i++)
        {
            var topic = result.Topics[i];
            Assert.Equal($"Discuss option {i + 1}", Assert.Single(topic.Points));
            Assert.Equal([i + 1], Assert.Single(topic.PointEvidenceLines!));
            Assert.Equal(lines[i].T, topic.PointTime(0));
            Assert.Null(topic.Fishbone);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergePreservesTheAvailablePointsUpToTheLimit(bool overCapacity)
    {
        var lines = Enumerable.Range(1, 7).Select(i => new TranscriptLine
        {
            Id = $"line{i}", T = i * 60, Src = i == 4 ? new string('x', 30000) : $"Discussion line {i}",
        }).ToList();
        static Task<string> Reply(string id, string[] evidence, params (string Text, string[] Evidence)[] points) =>
            Task.FromResult(JsonSerializer.Serialize(new
            {
                summary = "Meeting summary",
                topics = new[] { new
                {
                    title = "Rollout plan", id, evidence, summary = "They weighed rollout options.",
                    points = points.Select(p => new { text = p.Text, evidence = p.Evidence }),
                } },
            }));
        var approval = ("Confirm approval", new[] { "L1" });
        var repeat = ("confirm   approval", new[] { "L5" });
        var capacity = ("Reserve additional capacity", new[] { "L2" });
        var test = ("Test the rollback script", new[] { "L3" });
        var monitor = ("Set up alerting", new[] { "L6" });
        var handover = ("Agree who will own the handover", new[] { "L7" });
        var rounds = new List<string>();
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow, prompt =>
        {
            if (prompt.Contains("[L1 ")) return Reply("L1", ["L1"], approval, capacity, test);
            Assert.Contains("[L5 ", prompt);
            return overCapacity ? Reply("L5", ["L5"], repeat, monitor, handover) : Reply("L5", ["L5"], repeat);
        }, finalChat: prompt =>
        {
            rounds.Add(prompt);
            if (rounds.Count == 1)
            {
                var approvalTogether = ("Confirm approval", new[] { "L1", "L5" });
                return overCapacity ? Reply("L1", ["L1", "L5"], approvalTogether, capacity, test)
                    : Reply("L1", ["L1", "L5"], approvalTogether);
            }
            return overCapacity ? Reply("L1", ["L1", "L5"], capacity, test, monitor, handover)
                : Reply("L1", ["L1", "L5"], ("Confirm approval and capacity, then test rollback", ["L1", "L2", "L3", "L5"]));
        });
        Assert.Collection(rounds,
            prompt => Assert.DoesNotContain("previous response omitted topic discussion", prompt),
            prompt => Assert.Contains("previous response omitted topic discussion", prompt));
        var topic = Assert.Single(result.Topics);
        Assert.Equal([1, 5], topic.EvidenceLines);
        if (overCapacity)
        {
            Assert.Equal([capacity.Item1, test.Item1, monitor.Item1, handover.Item1], topic.Points);
            Assert.Equal([120d, 180d, 360d, 420d], topic.PointTimes);
        }
        else
        {
            Assert.Equal("Confirm approval and capacity, then test rollback", Assert.Single(topic.Points));
            Assert.Equal([1, 2, 3, 5], Assert.Single(topic.PointEvidenceLines!));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestoreUsesTheSameVerifiedDiscussionAsFinalValidation(bool compact)
    {
        var lines = Enumerable.Range(1, 12).Select(i => new TranscriptLine
        {
            Id = i.ToString(), T = i * 30, Src = i == 12 ? new string('x', 30000) : "Plan",
        }).ToList();
        var template = NoteTemplates.BuiltIn[0];
        const string leaf = """
            {"summary":"Planning","topics":[{"id":"L10","title":"Launch","summary":"Schedule",
            "points":[],"evidence":["L10"]}]}
            """;
        const string empty = """{"summary":"Meeting summary","topics":[]}""";
        var saved = NotesPrompt.Parse(leaf.Replace("[\"L10\"]", "[\"L10\",\"L11\"]"),
            lines.Select(l => l.T).ToArray(), 0, template)!;
        saved.Covered = lines.Count;
        saved.Topics[0].Sections = [new() { Key = "old", Items = [new() { Text = "Obsolete" }] }];
        var attempts = 0;
        var result = await NotesBatch.Generate(lines, "English", null, template, DateTime.UtcNow,
            p => Task.FromResult(p.Contains("[L10 ") ? leaf : empty),
            finalChat: p =>
            {
                attempts++;
                if (compact && attempts == 1) throw new AiException(AiFailure.Parse) { OutputTruncated = true };
                return Task.FromResult(empty);
            }, previous: saved);
        Assert.Equal(compact ? 2 : 3, attempts);
        var topic = Assert.Single(result.Topics);
        Assert.Equal([10, 11], topic.EvidenceLines);
        Assert.Null(topic.Sections);
        Assert.Single(saved.Topics[0].Sections!);
        Assert.NotSame(saved.Topics[0].EvidenceLines, topic.EvidenceLines);
    }

    [Fact]
    public async Task FinalMergeUsesPreviouslyVerifiedDiscussionEvenWhenAMapPartMissesIt()
    {
        var transcript = new[] { "Rollout plan", "Start with one region.", "Test rollback by Friday.", "Staffing update.", new string('x', 30000) };
        var lines = transcript.Select((text, i) => new TranscriptLine { Id = $"line{i + 1}", T = i * 60, Src = text }).ToList();
        var template = NoteTemplates.BuiltIn[0];
        const string earlier = """
            {"summary":"Earlier overview","topics":[{"id":"L1","title":"Rollout","summary":"Reviewed the pilot.","evidence":["L1"],
            "points":[{"text":"Start in one region","evidence":["L2"]}]}],"todos":[{"text":"Previous staffing action","evidence":["L4"]}]}
            """;
        const string part = """
            {"summary":"Rollout meeting","topics":[{"id":"L1","title":"Rollout","summary":"Reviewed how to roll out.","evidence":["L1"],
            "points":[{"text":"Test rollback by Friday","evidence":["L3"]}]}]}
            """;
        var previous = NotesPrompt.Parse(earlier, lines.Select(line => line.T).ToList(), 0, template)!;
        previous.Covered = 4;
        var finalPrompts = new List<string>();
        var result = await NotesBatch.Generate(lines, "English", null, template, DateTime.UtcNow, prompt =>
        {
            Assert.DoesNotContain("Earlier verified discussion", prompt);
            return Task.FromResult(prompt.Contains("[L1 ") ? part : "{\"topics\":[]}");
        }, finalChat: prompt =>
        {
            finalPrompts.Add(prompt);
            Assert.Contains("Earlier verified discussion (JSON)", prompt);
            Assert.Contains("\"text\":\"Start in one region\",\"evidence\":[\"L2\"]", prompt);
            Assert.DoesNotContain("Previous staffing action", prompt);
            if (finalPrompts.Count == 1) return Task.FromResult(part);
            var merged = JsonNode.Parse(part)!;
            var points = merged["topics"]![0]!["points"]!.AsArray();
            points.Add(JsonNode.Parse("""{"text":"Start in one region","evidence":["L2"]}"""));
            if (finalPrompts.Count == 2) points.Add(JsonNode.Parse("""{"text":"Staffing update","evidence":["L4"]}"""));
            return Task.FromResult(merged.ToJsonString());
        }, previous: previous);
        Assert.Collection(finalPrompts,
            prompt => Assert.DoesNotContain("previous response omitted topic discussion", prompt),
            prompt => Assert.Contains("previous response omitted topic discussion", prompt),
            prompt => Assert.Contains("previous response omitted topic discussion", prompt));
        var topic = Assert.Single(result.Topics);
        Assert.Equal(["Start in one region", "Test rollback by Friday"], topic.Points);
        Assert.Equal([60d, 120d], topic.PointTimes);
        Assert.Empty(result.Todos);
    }

    [Fact]
    public void AnUnchangedPointCanOnlyPreserveItsOwnFactEvenWithSharedEvidence()
    {
        const string reply = """
            {"topics":[{"id":"L1","title":"Rollout","summary":"Reviewed the rollout.","evidence":["L1"],"points":POINTS}]}
            """;
        const string pilot = """{"text":"Start with a small pilot","evidence":["L1"]}""";
        const string rollback = """{"text":"Verify rollback by Friday","evidence":["L1"]}""";
        const string combined = """{"text":"Pilot in one region, and test rollback before the weekend","evidence":["L1"]}""";
        static MeetingNotes Parse(string points) => NotesPrompt.Parse(reply.Replace("POINTS", $"[{points}]"), [60], 0)!;
        var previous = Parse(pilot + "," + rollback);
        Assert.False(NotesPrompt.KeepsDiscussion(previous.Topics, Parse(pilot)));
        Assert.True(NotesPrompt.KeepsDiscussion(previous.Topics, Parse(combined)));
    }

    [Fact]
    public async Task OversizedSpeakerNameFailsBeforeSending()
    {
        var lines = Enumerable.Range(0, 2).Select(i => new TranscriptLine
        {
            Id = i.ToString(), Voice = 1, Src = "Speaker says something"
        }).ToList();
        var calls = 0;
        await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate(lines, "English",
            new Dictionary<int, string> { [1] = new string('x', 25000) }, NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            _ => { calls++; return Task.FromResult("{}"); }));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task PartNotesLongerThanAskedAreUsedAsTheyCame()
    {
        // Issue #4: DeepSeek wrote every part's notes 6600–7500 characters long; refused, the whole
        // notes failed. Now each is used at once, and the merge takes both however long they are.
        var attempts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        var rootCalls = 0;
        var result = await NotesBatch.Generate([new() { Src = string.Concat(Enumerable.Range(0, 12000).Select(i => $"{i:D5}")) }], "English", null,
            NoteTemplates.BuiltIn[0], DateTime.UtcNow, prompt =>
            {
                if (!prompt.Contains("Ordered partial notes (JSON)")) Assert.True(prompt.Length <= NotesBatch.MaxPromptChars);
                attempts.AddOrUpdate(prompt, 1, (_, count) => count + 1);
                return Task.FromResult("{\"summary\":\"" + new string('x', 12500) + prompt.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture) + "\",\"topics\":[]}");
            }, finalChat: prompt =>
            {
                rootCalls++;
                Assert.True(prompt.Length > NotesBatch.MaxPromptChars);
                Assert.Equal(2, prompt.Split(new string('x', 12500)).Length - 1);
                return Task.FromResult("{\"summary\":\"" + new string('x', 16000) + "\",\"topics\":[]}");
            });
        Assert.Equal(16000, result.Summary.Length);
        Assert.Equal(1, rootCalls);
        Assert.All(attempts.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public void ParseReportsSpecificDiscussionFailureAndValidChunkRange()
    {
        var template = NoteTemplates.BuiltIn[0];
        var times = Enumerable.Range(0, 10).Select(i => (double)(i * 30)).ToArray();
        var chunk = new HashSet<int> { 5, 6, 7 };

        // Topic missing summary reports topic_fields_missing naming summary.
        var noSummary = """{"topics":[{"title":"Pilot","evidence":["L5"],"points":[]}]}""";
        Assert.Null(NotesPrompt.Parse(noSummary, times, template, out NotesPrompt.DiscussionIssue? summaryIssue, allowEmptyPart: true, transcriptPart: chunk));
        Assert.NotNull(summaryIssue);
        Assert.Equal("topic_fields_missing", summaryIssue!.Code);
        Assert.Contains("summary", summaryIssue.Detail);
        Assert.Contains("summary", summaryIssue.RetryHint!);

        // Out-of-chunk evidence on points reports point_evidence_missing with chunk L range.
        var outOfChunk = """{"topics":[{"title":"Pilot","summary":"Reviewed rollout.","evidence":["L5"],"points":[{"text":"Check","evidence":["L2"]}]}]}""";
        Assert.Null(NotesPrompt.Parse(outOfChunk, times, template, out NotesPrompt.DiscussionIssue? rangeIssue, allowEmptyPart: true, transcriptPart: chunk));
        Assert.NotNull(rangeIssue);
        Assert.Equal("point_evidence_missing", rangeIssue!.Code);
        Assert.Contains("L5-L7", rangeIssue.Detail);
        Assert.Contains("L5-L7", rangeIssue.RetryHint!);

        // Missing topic.evidence falls back to valid in-chunk point citations even for configurable templates.
        var custom = template.CopyAsMine("Custom");
        var pointOnlyEv = """{"summary":"Overview","terms":[],"topics":[{"title":"Pilot","summary":"Reviewed rollout.","points":[{"text":"Check","evidence":["[L6]"]}]}],"sections":{}}""";
        var parsed = NotesPrompt.Parse(pointOnlyEv, times, custom, out NotesPrompt.DiscussionIssue? okIssue, allowEmptyPart: true, transcriptPart: chunk);
        Assert.NotNull(parsed);
        Assert.Null(okIssue);
        Assert.Equal([6], Assert.Single(parsed!.Topics).EvidenceLines);
    }

    [Fact]
    public void DuplicateNestedKeysAreRejectedWithoutLoggingTheirValues()
    {
        const string raw = """{"topics":[{"title":"private","title":"other"}]}""";
        var parsed = NotesPrompt.Parse(raw, [0d], NoteTemplates.BuiltIn[0], out NotesPrompt.DiscussionIssue? issue);
        Assert.Null(parsed);
        Assert.Equal("duplicate_json_key", issue!.Code);
        Assert.DoesNotContain("private", issue.Detail);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergeCompletesPartialEvidenceOrRecoversOmittedTimeline(bool omit)
    {
        var lines = Enumerable.Range(1, 4).Select(i => new TranscriptLine
        {
            Id = i.ToString(), T = i * 60, Src = i == 4 ? new string('x', 30000) : "Planning",
        }).ToList();
        const string source = """
            {"summary":"Planning","topics":[{"id":"L1","title":"Launch","summary":"Schedule agreed.",
            "evidence":["L1","L2","L3"],"points":[{"text":"Start Friday","evidence":["L2"]}]}]}
            """;
        const string empty = """{"summary":"Meeting summary","topics":[]}""";
        var merges = 0;
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<string, NotesBatch.CachedReply>();
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            p => Task.FromResult(p.Contains("[L1 ") ? source : empty),
            finalChat: p =>
            {
                if (++merges > 1) Assert.Contains("L1, L2, L3", p);
                return Task.FromResult(omit ? empty : source.Replace("[\"L1\",\"L2\",\"L3\"]", "[\"L1\",\"L3\"]"));
            }, cache: cache);

        Assert.Equal(omit ? 3 : 1, merges);
        var topic = Assert.Single(result.Topics);
        Assert.Equal([1, 2, 3], topic.EvidenceLines);
        Assert.Equal([2], Assert.Single(topic.PointEvidenceLines!));
        Assert.NotSame(Assert.Single(cache.Values.SelectMany(c => c.Notes.Topics)), topic);
        if (omit) Assert.Equal("Meeting summary", result.Summary);
    }

    [Fact]
    public async Task UnrelatedEvidenceCannotReplaceSourceCitations()
    {
        var lines = new TranscriptLine[]
        {
            new() { Id = "a", Src = "Launch" },
            new() { Id = "b", T = 60, Src = new string('x', 30000) },
        };
        const string source = """{"summary":"Meeting","topics":[{"id":"L1","title":"Launch","summary":"Plan","points":[],"evidence":["L1"]}]}""";
        var attempts = 0;
        await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate(lines, "English", null,
            NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            p => Task.FromResult(p.Contains("[L1 ") ? source : """{"summary":"Other","topics":[]}"""),
            finalChat: p =>
            {
                attempts++;
                return Task.FromResult(source.Replace("[\"L1\"]", "[\"L1\",\"L2\"]"));
            }));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task OnlyPairsAreMergedAndOnlyTheRootUsesFinalChat()
    {
        var maps = 0;
        var pairs = 0;
        var roots = 0;
        const string answer = """{"summary":"Meeting summary","topics":[]}""";
        await NotesBatch.Generate([new() { Id = "a", Src = new string('x', 110000) }],
            "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow, p =>
            {
                if (p.Contains("Ordered partial notes (JSON)")) Interlocked.Increment(ref pairs);
                else Interlocked.Increment(ref maps);
                return Task.FromResult(answer);
            }, finalChat: p =>
            {
                roots++;
                return Task.FromResult(answer);
            });
        Assert.True(maps >= 5);
        Assert.Equal(1, roots);
        Assert.Equal(maps - 1, pairs + roots);
    }

    [Fact]
    public async Task ExhaustedPointRetriesRestoreAllFourOriginalCitations()
    {
        var lines = Enumerable.Range(1, 5).Select(i => new TranscriptLine
        {
            Id = i.ToString(), T = i * 60, Src = i == 5 ? new string('x', 30000) : "Planning",
        }).ToList();
        static string Answer(int count) => JsonSerializer.Serialize(new
        {
            summary = "Launch plan", topics = new[] { new
            {
                id = "L1", title = "Launch", summary = "Reviewed the schedule.", evidence = new[] { "L1" },
                points = Enumerable.Range(1, count).Select(i => new { text = $"Step {i}", evidence = new[] { $"L{i}" } }),
            } },
        });
        var attempts = 0;
        var result = await NotesBatch.Generate(lines, "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow,
            p => Task.FromResult(p.Contains("[L1 ") ? Answer(4) : """{"summary":"Other","topics":[]}"""),
            finalChat: p =>
            {
                attempts++;
                if (attempts > 1) Assert.Contains("3/4 preserved", p);
                return Task.FromResult(Answer(3));
            });
        Assert.Equal(3, attempts);
        var topic = Assert.Single(result.Topics);
        Assert.Equal(4, topic.Points.Count);
        Assert.Equal([1, 2, 3, 4], topic.PointEvidenceLines!.SelectMany(ids => ids));
    }

    [Fact]
    public async Task RetryAfterMergeFailureReusesValidatedChunkReplies()
    {
        var lines = new List<TranscriptLine>
        {
            new() { Id = "a", T = 0, Src = "PART_A " + new string('x', 14000) },
            new() { Id = "b", T = 60, Src = "PART_B " + new string('y', 14000) },
        };
        var template = NoteTemplates.BuiltIn[0];
        var cache = new System.Collections.Concurrent.ConcurrentDictionary<string, NotesBatch.CachedReply>();
        var mapCalls = 0;
        var mergeCalls = 0;
        var failMerge = true;

        string Answer(string prompt)
        {
            if (prompt.Contains("Ordered partial notes (JSON)"))
            {
                Interlocked.Increment(ref mergeCalls);
                return failMerge
                    ? "invalid"
                    : """{"summary":"Merged","topics":[{"id":"L1","title":"Topic","summary":"Overview.","evidence":["L1","L2"],"points":[{"text":"Point L1","evidence":["L1"]},{"text":"Point L2","evidence":["L2"]}]}]}""";
            }
            Interlocked.Increment(ref mapCalls);
            var id = Regex.Matches(prompt, @"\[L(\d+) ").Select(m => "L" + m.Groups[1].Value).First();
            return $$"""{"summary":"Part","topics":[{"id":"{{id}}","title":"Topic","summary":"Overview.","evidence":["{{id}}"],"points":[{"text":"Point {{id}}","evidence":["{{id}}"]}]}]}""";
        }

        var start = new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
        await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate(
            lines, "English", null, template, start,
            prompt => Task.FromResult(Answer(prompt)),
            cache: cache));
        Assert.Equal(2, mapCalls);
        Assert.Equal(3, mergeCalls);
        Assert.Equal(2, cache.Count);

        failMerge = false;
        var merged = await NotesBatch.Generate(
            lines, "English", null, template, start,
            prompt => Task.FromResult(Answer(prompt)),
            cache: cache);
        Assert.Equal(2, mapCalls);
        Assert.Equal(4, mergeCalls);
        Assert.Equal("Merged", merged.Summary);
        Assert.Single(merged.Topics);
    }

    [Fact]
    public async Task FailedLeafStopsOtherWorkerIncludingPendingRetries()
    {
        var calls = 0;
        var firstCalls = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsAsync<AiException>(() => NotesBatch.Generate([new() { Src = new string('x', 300000) }],
            "English", null, NoteTemplates.BuiltIn[0], DateTime.UtcNow, async _ =>
            {
                var call = Interlocked.Increment(ref calls);
                if (call == 2)
                {
                    await release.Task;
                    await Task.Delay(50);
                    return "invalid";
                }
                if (Interlocked.Increment(ref firstCalls) == 3) release.TrySetResult();
                return "invalid";
            }));
        // The failing part's three tries and the other part's one: its retry is never sent.
        Assert.Equal(4, calls);
    }

}

[Collection("AI key store")]
public sealed class NotesBatchIntegrationTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "huiyi-notes-" + Guid.NewGuid().ToString("N"));
    private readonly string roaming = Paths.Roaming;
    private readonly System.Net.HttpListener listener;
    private readonly AiClient client;
    private readonly List<string> prompts = [];
    private Func<string, string> reply = _ => "{\"summary\":\"Meeting summary\",\"topics\":[]}";
    private readonly List<DateTime> starts = [];
    private readonly List<int?> tokenLimits = [];
    private int active;
    private int peak;
    private int responseDelay;
    private Func<string, string> finishReason = _ => "stop";
    private const string Good = "{\"summary\":\"Meeting summary\",\"topics\":[],\"todos\":[{\"text\":\"Deliver report\",\"evidence\":[\"L2\"]}]}";

    public NotesBatchIntegrationTests()
    {
        Paths.Roaming = Path.Combine(folder, "keys");
        listener = TestHttpListener.Start(out var prefix, host: "localhost");
        var provider = new AiProvider { Preset = "custom", BaseUrl = prefix + "v1", Model = "test" };
        AIKey.Save(provider.Id, "test-key");
        client = new AiClient { Provider = () => provider };
        client.Refresh();
        _ = Serve();
    }

    private async Task Serve()
    {
        while (listener.IsListening)
        {
            System.Net.HttpListenerContext context;
            try { context = await listener.GetContextAsync(); } catch { return; }
            _ = Respond(context);
        }
    }

    private async Task Respond(System.Net.HttpListenerContext context)
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse(await new StreamReader(context.Request.InputStream).ReadToEndAsync())!;
        var prompt = body["messages"]![0]!["content"]!.GetValue<string>();
        var current = Interlocked.Increment(ref active);
        lock (prompts)
        {
            prompts.Add(prompt);
            starts.Add(DateTime.UtcNow);
            tokenLimits.Add(body["max_tokens"]?.GetValue<int>());
            peak = Math.Max(peak, current);
        }
        await Task.Delay(responseDelay);
        var content = reply(prompt);
        var response = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content }, finish_reason = finishReason(content) } }
        });
        var bytes = System.Text.Encoding.UTF8.GetBytes(response);
        context.Response.ContentType = "application/json";
        await context.Response.OutputStream.WriteAsync(bytes);
        Interlocked.Decrement(ref active);
        context.Response.Close();
    }

    public void Dispose()
    {
        listener.Stop();
        Paths.Roaming = roaming;
        // SessionStore's delayed writer may still be draining, keep its temporary folder isolated.
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TruncatedMergeRequestsOnlyMeetingFieldsAndRestoresDiscussion(bool custom)
    {
        var template = NoteTemplates.BuiltIn[0].Clone();
        template.Terms = false;
        if (custom)
        {
            template = template.CopyAsMine("Review");
            template.Sections.Add(new TemplateSection { Key = "risks", Title = "Risks", Placement = NoteSectionPlacement.Topic });
        }
        const string action = """[{"text":"Send report","owner":"Sam","due":"Friday","evidence":["L1"],"accepted":true}]""";
        string Answer(bool leaf)
        {
            var row = new JsonObject
            {
                ["id"] = "L1", ["title"] = "Review", ["summary"] = "Reviewed the launch.",
                ["evidence"] = new JsonArray("L1"), ["points"] = new JsonArray(),
            };
            if (custom) row["sections"] = JsonNode.Parse("""{"risks":[{"text":"Weather","evidence":["L1"]}]}""");
            var body = new JsonObject { ["summary"] = "Launch summary", ["topics"] = leaf ? new JsonArray(row) : new JsonArray() };
            if (custom) body["sections"] = new JsonObject { ["todos"] = JsonNode.Parse(action) };
            else body["todos"] = JsonNode.Parse(action);
            return body.ToJsonString();
        }
        var calls = 0;
        reply = _ => ++calls == 1 ? "truncated" : Answer(false);
        finishReason = text => text == "truncated" ? "length" : "stop";
        var result = await NotesBatch.Generate([new() { Id = "a", Src = new string('x', 30000) }],
            "English", null, template, DateTime.UtcNow, _ => Task.FromResult(Answer(true)),
            finalChat: p => client.Chat(p, "Merge", AiClient.Priority.Notes, json: true));
        Assert.Equal(2, calls);
        var rules = prompts[1].Split("Ordered partial notes (JSON)")[0];
        Assert.StartsWith("Merge only meeting-level fields", rules);
        Assert.Contains("\"topics\": []", rules);
        Assert.Contains("\"todos\"", rules);
        Assert.DoesNotContain("\"points\"", rules);
        Assert.DoesNotContain("\"risks\"", rules);
        Assert.DoesNotContain("\"terms\"", rules);
        Assert.DoesNotContain("Rewrite them from the whole transcript", rules);
        Assert.All(tokenLimits, limit => Assert.Null(limit));
        var topic = Assert.Single(result.Topics);
        Assert.Equal([1], topic.EvidenceLines);
        if (custom) Assert.Equal("Weather", Assert.Single(Assert.Single(topic.Sections!).Items).Text);
        var task = Assert.Single(result.Todos);
        Assert.Equal("Sam", task.Owner);
        Assert.Equal("Friday", task.Due);
        Assert.Equal([1], task.EvidenceLines);
    }

    [Theory]
    [InlineData("length")]
    [InlineData("missing-action")]
    [InlineData("missing-summary")]
    public async Task FailedCompactMergePreservesStoredNotes(string failure)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = new string('x', 30000) }];
        var old = new MeetingNotes { Summary = "Original summary" };
        session.Notes = old;
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        const string part = """
            {"summary":"Review","topics":[{"id":"L1","title":"Plan","summary":"Plan","points":[],"evidence":["L1"]}],
             "todos":[{"text":"Send report","evidence":["L1"]}]}
            """;
        reply = p => !p.Contains("Ordered partial notes (JSON)") ? part
            : !p.StartsWith("Merge only meeting-level fields") || failure == "length" ? "truncated"
            : failure == "missing-action" ? """{"summary":"Merged","topics":[]}"""
            : """{"topics":[],"todos":[{"text":"Send report","evidence":["L1"]}]}""";
        finishReason = text => text == "truncated" ? "length" : "stop";
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Failed, engine.Status);
        Assert.Same(old, engine.Notes);
        Assert.Same(old, store.Get(session.Id)!.Notes);
        Assert.Equal(3, prompts.Count(p => p.Contains("Ordered partial notes (JSON)")));
        Assert.Equal(2, prompts.Count(p => p.StartsWith("Merge only meeting-level fields")));
    }

    [Theory]
    [InlineData("unchanged", true)]
    [InlineData("append", true)]
    [InlineData("split", false)]
    [InlineData("edit", false)]
    [InlineData("reorder", false)]
    [InlineData("legacy", false)]
    public async Task HistoricalEvidenceRequiresTheSameTranscriptPrefix(string change, bool keep)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "one", Src = "Proposal" }, new() { Id = "two", T = 30, Src = "Review" }];
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        const string initial = """
            {"summary":"Planning","topics":[{"id":"L1","title":"Launch","summary":"Schedule",
            "points":[],"evidence":["L1","L2"]}]}
            """;
        reply = _ => initial;
        await engine.Update(session.Id, true);
        Assert.NotNull(engine.Notes.TranscriptFingerprint);
        var old = JsonSerializer.Deserialize<MeetingNotes>(JsonSerializer.Serialize(engine.Notes, Json.Options), Json.Options)!;
        session.Notes = old;
        engine.Show(session.Id);
        switch (change)
        {
            case "append": session.Lines.Add(new() { Id = "three", Src = "Follow-up" }); break;
            case "split": session.Lines.Insert(1, new() { Id = "inserted", Src = "Separate speaker" }); break;
            case "edit": session.Lines[1].Src = "Cancelled"; break;
            case "reorder": session.Lines.Reverse(); break;
            case "legacy": old.TranscriptFingerprint = null; break;
        }
        prompts.Clear();
        reply = p => p.Contains("Earlier verified discussion") ? initial : """{"summary":"New summary","topics":[]}""";
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Idle, engine.Status);
        Assert.Equal(keep ? 2 : 1, prompts.Count);
        Assert.Equal(keep, engine.Notes.Topics.Count > 0);
        Assert.Equal([1, 2], Assert.Single(old.Topics).EvidenceLines);
    }

    [Fact]
    public async Task EditedTranscriptCannotBeOverwrittenByAnInFlightReply()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "one", Src = "Proposal" }];
        var saved = new MeetingNotes { Summary = "Previous summary" };
        session.Notes = saved;
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        reply = _ =>
        {
            store.Mutate(session.Id, s => s.Lines[0].Src = "Corrected");
            return """{"summary":"Stale result","topics":[]}""";
        };
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Failed, engine.Status);
        Assert.Same(saved, session.Notes);
        Assert.Same(saved, engine.Notes);
    }

    [Fact]
    public async Task NoteRequestsUseOnlyTheMeetingProjectsTerms()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var a = store.CreateGroup("Alpha project");
        var b = store.CreateGroup("Beta project");
        var glossary = new Glossary(Path.Combine(folder, "glossary.json"), store.HasGroup);
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(a.Id, new() { Text = "AlphaTerm", Misheard = ["shared alias"] }));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(b.Id, new() { Text = "BetaTerm", Misheard = ["shared alias"] }));
        var engine = new NotesEngine(client, store)
        {
            Language = () => "English",
            Terms = glossary,
            GlossaryProject = s => store.GroupOf(s.Id),
        };
        foreach (var group in new[] { a, b })
        {
            var session = store.Begin(group.Id);
            session.Lines = [new() { Id = "a", Src = "We discussed the shared alias at the meeting." }];
            store.End();
            await engine.Update(session.Id, true);
        }
        Assert.Collection(prompts,
            p => { Assert.Contains("AlphaTerm", p); Assert.DoesNotContain("BetaTerm", p); },
            p => { Assert.Contains("BetaTerm", p); Assert.DoesNotContain("AlphaTerm", p); });
    }

    [Fact]
    public async Task RealClientOverlapsTwoRequestsWhilePreservingStartGate()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = new string('中', 80000) }];
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        responseDelay = 600;
        reply = _ => Good;
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Idle, engine.Status);
        Assert.Equal(2, peak);
        Assert.True(starts.Count >= 5);
        for (var i = 1; i < starts.Count; i++)
            Assert.True((starts[i] - starts[i - 1]).TotalMilliseconds >= 180);
        // No token limit on notes: at 2000 tokens a 4500-character Chinese reply was cut off mid-JSON
        // and every part failed (issue #4). The prompt still asks for 4500 characters.
        Assert.All(tokenLimits, n => Assert.Null(n));
        Assert.All(prompts.Take(prompts.Count - 1), p => Assert.Contains("under 4500 characters", p));
    }

    [Fact]
    public async Task OversizedTemplatePreservesOriginalNotesWithoutRequest()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Src = new string('x', 30000) }];
        var old = new MeetingNotes { Summary = "Original summary" };
        session.Notes = old;
        var engine = new NotesEngine(client, store)
        {
            Language = () => "English",
            Template = _ => new NoteTemplate { Focus = new string('x', 25000) }
        };
        engine.Show(session.Id);
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Failed, engine.Status);
        Assert.Same(old, engine.Notes);
        Assert.Same(old, store.Get(session.Id)!.Notes);
        Assert.Empty(prompts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedChunkKeepsStoredAndShownNotes(bool final)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = new string('x', 25000) },
            new() { Id = "b", T = 60, Src = "FAIL_THIS_CHUNK" + new string('y', 20000) }];
        var old = new MeetingNotes { Summary = "Original summary", Covered = 0 };
        session.Notes = old;
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        reply = p => p.Contains("FAIL_THIS_CHUNK") ? "invalid" : Good;
        await engine.Update(session.Id, final);
        Assert.Equal(NotesEngine.State.Failed, engine.Status);
        Assert.Same(old, engine.Notes);
        Assert.Same(old, store.Get(session.Id)!.Notes);
        Assert.Equal(0, old.Covered);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnusableMergeKeepsPreviousNotesAfterSuccessfulChunks(bool omitVerifiedItems)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = new string('x', 30000) }];
        var old = new MeetingNotes { Summary = "Original summary" };
        session.Notes = old;
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        if (omitVerifiedItems)
        {
            var template = NoteTemplates.BuiltIn[0].CopyAsMine("Meeting actions");
            engine.Template = _ => template;
            const string withoutActions = """
                {"summary":"New summary","topics":[{"title":"Release plan","summary":"A pilot is planned.","points":[],"evidence":["L1"]}],"sections":{},"terms":[]}
                """;
            const string withActions = """
                {"summary":"New summary","topics":[{"title":"Release plan","summary":"A pilot is planned.","points":[],"evidence":["L1"]}],"sections":{
                    "todos":[{"text":"Send the release report","owner":"Alice","accepted":true,"evidence":["L1"]}]
                },"terms":[]}
                """;
            reply = p => p.Contains("Ordered partial notes (JSON)") ? withoutActions : withActions;
        }
        else reply = p => p.Contains("Ordered partial notes (JSON)") ? "invalid" : Good;
        await engine.Update(session.Id, true);
        Assert.Equal(NotesEngine.State.Failed, engine.Status);
        Assert.Same(old, engine.Notes);
        Assert.Same(old, store.Get(session.Id)!.Notes);
        var merges = prompts.Where(p => p.Contains("Ordered partial notes (JSON)")).ToArray();
        Assert.Equal(3, merges.Length);
        if (omitVerifiedItems) Assert.Contains("previous response omitted verified items", merges[1]);
    }

    [Theory]
    [InlineData("topics", false)]
    [InlineData("summary", false)]
    [InlineData("points", true)]
    public async Task ShortFinalRetriesMissingDiscussionAndKeepsNotesIfRepairFails(string missing, bool exhaust)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "one", T = 30, Src = "The pilot group requested a smaller rollout." }];
        var template = new NoteTemplate { Configurable = true, Summary = false, Terms = false,
            Sections = [new() { Key = "conclusions", Title = "Decisions", Style = "check" }] };
        var old = exhaust ? new MeetingNotes { Summary = "Original notes", Covered = 1 } : null;
        session.Notes = old;
        const string valid = """
            {"topics":[{"title":"Pilot","evidence":["L1"],"summary":"They reviewed the rollout size.",
              "points":[{"text":"A smaller rollout was requested","evidence":["L1"]}],
              "sections":{"conclusions":[{"text":"Pilot only","evidence":["L1"]}]}}]}
            """;
        var incomplete = JsonNode.Parse(valid)!.AsObject();
        if (missing == "topics") incomplete.Remove(missing);
        else incomplete["topics"]![0]!.AsObject().Remove(missing);
        reply = p => !exhaust && p.Contains("previous response omitted topic discussion") ? valid : incomplete.ToJsonString();
        var engine = new NotesEngine(client, store) { Language = () => "English", Template = _ => template };
        engine.Show(session.Id);
        await engine.Update(session.Id, final: true);
        Assert.Collection(prompts,
            p => Assert.DoesNotContain("previous response omitted topic discussion", p),
            p => Assert.Contains("previous response omitted topic discussion", p));
        if (exhaust)
        {
            Assert.Equal(NotesEngine.State.Failed, engine.Status);
            Assert.Same(old, store.Get(session.Id)!.Notes);
            Assert.Same(old, engine.Notes);
        }
        else
        {
            Assert.Equal(NotesEngine.State.Idle, engine.Status);
            var topic = Assert.Single(engine.Notes.Topics);
            Assert.Equal("They reviewed the rollout size.", topic.Summary);
            Assert.Equal(30, topic.PointTime(0));
            Assert.Single(topic.Sections!);
            Assert.Empty(engine.Notes.Summary);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveUpdateReplacesAnOldPointOnlyForDistinctNewEvidence(bool newEvidence)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = Enumerable.Range(1, 5).Select(i => new TranscriptLine
        {
            Id = $"line{i}", T = i * 60, Src = $"Rollout fact {i}.",
        }).ToList();
        var template = new NoteTemplate { Configurable = true, Summary = false, Terms = false,
            Sections = [new() { Key = "risks", Title = "Risks" }] };
        static string Reply(IEnumerable<int> ids) => JsonSerializer.Serialize(new
        {
            topics = new[] { new
            {
                title = "Pilot", id = "L1", evidence = new[] { "L1" }, summary = "They reviewed the rollout.",
                points = ids.Select(i => new { text = $"Rollout fact {i}", evidence = new[] { $"L{i}" } }),
                sections = new { risks = new[] { new { text = "Limited capacity", evidence = new[] { "L1" } } } },
            } },
        });
        var old = NotesPrompt.Parse(Reply([1, 2, 3, 4]), session.Lines.Select(line => line.T).ToList(), 0, template)!;
        old.Covered = 4;
        session.Notes = old;
        var engine = new NotesEngine(client, store) { Language = () => "English", Template = _ => template };
        engine.Show(session.Id);
        // A point with the same old text is not a new fact even when it cites a new line.
        reply = _ => newEvidence ? Reply([2, 3, 4, 5]) : Reply([2, 3, 4]).Replace("[\"L4\"]", "[\"L4\",\"L5\"]");
        await engine.Update(session.Id, final: false);
        var prompt = Assert.Single(prompts);
        Assert.Contains("\"summary\":\"They reviewed the rollout.\"", prompt);
        Assert.Contains("\"text\":\"Rollout fact 1\",\"evidence\":[\"L1\"]", prompt);
        Assert.Contains("\"sections\":{\"risks\":[", prompt);
        if (newEvidence)
        {
            Assert.Equal(NotesEngine.State.Idle, engine.Status);
            var topic = Assert.Single(engine.Notes.Topics);
            Assert.Equal([120d, 180d, 240d, 300d], topic.PointTimes);
            Assert.Equal(5, engine.Notes.Covered);
        }
        else
        {
            Assert.Equal(NotesEngine.State.Failed, engine.Status);
            Assert.Same(old, store.Get(session.Id)!.Notes);
            Assert.Same(old, engine.Notes);
        }
    }

    [Fact]
    public async Task EmptyConfiguredResultKeepsThePreviousDraft()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = "Planning discussion" }];
        var old = new MeetingNotes { Summary = "Original summary" };
        session.Notes = old;
        var template = new NoteTemplate { Configurable = true, Summary = false, Topics = false, Terms = false,
            Sections = [new() { Key = "decisions", Title = "Decisions", Placement = NoteSectionPlacement.Meeting }] };
        var engine = new NotesEngine(client, store) { Language = () => "English", Template = _ => template };
        engine.Show(session.Id);
        reply = _ => """{"title":"Empty draft","sections":{}}""";
        await engine.Update(session.Id, final: true);
        Assert.Single(prompts);
        Assert.Same(old, engine.Notes);
        Assert.Same(old, store.Get(session.Id)!.Notes);
    }

    [Fact]
    public async Task OversizedLiveAccumulationRebuildsAllLinesWithinBudget()
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = "Earlier decision", T = 300 }, new() { Id = "b", Src = "New decision", T = 900 }];
        session.Notes = new MeetingNotes { Summary = new string('x', 40000), Covered = 1 };
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        reply = _ => Good;
        await engine.Update(session.Id, false);
        Assert.Equal(NotesEngine.State.Idle, engine.Status);
        Assert.All(prompts, p => Assert.True(p.Length <= NotesBatch.MaxPromptChars));
        Assert.Contains("Earlier decision", prompts[0]);
        Assert.Equal(900, engine.Notes.Todos[0].T);
        Assert.Equal(2, engine.Notes.Covered);
        Assert.False(engine.Notes.Final);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortMeetingsKeepOriginalSingleRequest(bool final)
    {
        var store = new SessionStore(Path.Combine(folder, "sessions"));
        var session = store.Begin();
        session.Lines = [new() { Id = "a", Src = "Earlier", T = 30 }, new() { Id = "b", Src = "Later", T = 90 }];
        var old = new MeetingNotes { Summary = "Previous summary", Covered = 1 };
        session.Notes = old;
        var expected = NotesPrompt.Build(final ? new MeetingNotes() : old, session.Lines, final ? 0 : 1,
            "English", final, template: NoteTemplates.BuiltIn[0], meetingStart: session.StartedAt);
        var engine = new NotesEngine(client, store) { Language = () => "English" };
        engine.Show(session.Id);
        reply = _ => Good;
        await engine.Update(session.Id, final);
        Assert.Equal(expected, Assert.Single(prompts));
        Assert.Equal(NotesEngine.State.Idle, engine.Status);
        Assert.Equal(final, engine.Notes.Final);
    }
}

