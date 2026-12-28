using HuiYi;
using Xunit;

namespace HuiYi.Tests;

public class GlossaryCandidatesTests
{
    private static Glossary MakeGlossary(params GlossaryTerm[] terms)
    {
        var g = new Glossary(Path.Combine(Path.GetTempPath(), "huiyi-cand-" + Guid.NewGuid().ToString("N") + ".json"));
        foreach (var t in terms) g.Save(t);
        return g;
    }

    private static Session Meeting(string id, params NoteTerm[] terms) =>
        new() { Id = id, Notes = new MeetingNotes { Terms = [.. terms] } };

    [Fact]
    public void ReviewDeduplicatesSourcesAndAliasesWithinEachProjectAndRanksCorrectionsFirst()
    {
        var review = new GlossaryReview(Path.Combine(Path.GetTempPath(), "huiyi-review-" + Guid.NewGuid().ToString("N") + ".json"));
        var sessions = new[]
        {
            Meeting("a1", new NoteTerm { Name = " Gateway ", Heard = ["gateway", " Gate way "] },
                new NoteTerm { Name = "GATEWAY", Note = "入口服务", Heard = ["GATE WAY"] }, new NoteTerm { Name = "API" }),
            Meeting("a2", new NoteTerm { Name = "gateway", Heard = ["getaway"] }, new NoteTerm { Name = "API" }),
            Meeting("b1", new NoteTerm { Name = "gateway" }),
        };
        var candidates = review.CollectCandidates(sessions, s => new("weekly", s.Id[..1]), MakeGlossary(), new HashSet<string>());
        Assert.Collection(candidates,
            candidate =>
            {
                Assert.Equal("Gateway", candidate.Name);
                Assert.Equal("a", candidate.Project);
                Assert.Equal("入口服务", candidate.Note);
                Assert.Equal(["Gate way", "getaway"], candidate.Heard);
                Assert.Equal(["a1", "a2"], candidate.Sources.Select(source => source.Session));
            },
            candidate => Assert.Equal("API", candidate.Name),
            candidate =>
            {
                Assert.Equal("b", candidate.Project);
                Assert.Equal("b1", Assert.Single(candidate.Sources).Session);
            });
    }

    [Fact]
    public void ATermSeenInTwoMeetingsIsOneCandidateWithBothSpellingsAndACount()
    {
        var sessions = new[]
        {
            Meeting("a", new NoteTerm { Name = "压测", Note = "压力测试", Heard = ["鸭测"] }),
            Meeting("b", new NoteTerm { Name = "压测", Heard = ["鸭册"] }),
        };
        var c = Assert.Single(GlossaryCandidates.Collect(sessions, MakeGlossary(), new HashSet<string>()));
        Assert.Equal("压测", c.Name);
        Assert.Equal("压力测试", c.Note);
        Assert.Equal(["鸭测", "鸭册"], c.Heard);
        Assert.Equal(2, c.Meetings);
    }

    [Fact]
    public void LegacyCollectorKeepsCaseSensitiveSpellingsButCombinesTermNames()
    {
        var sessions = new[]
        {
            Meeting("a", new NoteTerm { Name = "Gateway", Heard = ["Gateway", "gateway", "gate way"] }),
            Meeting("b", new NoteTerm { Name = "GATEWAY", Heard = ["GATEWAY", "GATE WAY", "gate way"] }),
        };

        var candidate = Assert.Single(GlossaryCandidates.Collect(sessions, MakeGlossary(), new HashSet<string>()));
        Assert.Equal("Gateway", candidate.Name);
        Assert.Equal(["gateway", "gate way", "GATE WAY"], candidate.Heard);
        Assert.Equal(2, candidate.Meetings);
    }

    [Fact]
    public void TermsTheGlossaryAlreadyKnowsAreLeftOut()
    {
        var g = MakeGlossary(new GlossaryTerm { Text = "压测", Misheard = ["鸭测"] }, new GlossaryTerm { Text = "网关" });
        var sessions = new[]
        {
            Meeting("a", new NoteTerm { Name = "压测", Heard = ["鸭测"] }, new NoteTerm { Name = "网关" },
                new NoteTerm { Name = "Kubernetes" }),
        };
        var names = GlossaryCandidates.Collect(sessions, g, new HashSet<string>()).Select(c => c.Name).ToList();
        Assert.Equal(["Kubernetes"], names);
    }

    [Fact]
    public void AKnownTermWithANewMisheardSpellingIsStillOffered()
    {
        var g = MakeGlossary(new GlossaryTerm { Text = "压测", Misheard = ["鸭测"] });
        var sessions = new[] { Meeting("a", new NoteTerm { Name = "压测", Heard = ["鸭册"] }) };
        var c = Assert.Single(GlossaryCandidates.Collect(sessions, g, new HashSet<string>()));
        Assert.Equal(["鸭册"], c.Heard);
    }

    [Fact]
    public void DismissedTermsStayOutAndCorrectedSpellingsComeFirst()
    {
        var sessions = new[]
        {
            Meeting("a", new NoteTerm { Name = "排期" }, new NoteTerm { Name = "压测", Heard = ["鸭测"] }, new NoteTerm { Name = "灰度" }),
            Meeting("b", new NoteTerm { Name = "排期" }),
        };
        var list = GlossaryCandidates.Collect(sessions, MakeGlossary(), new HashSet<string> { "灰度" });
        Assert.Equal(["压测", "排期"], list.Select(c => c.Name).ToList());
    }

    [Fact]
    public void DismissedNamesPersist()
    {
        var file = Path.Combine(Path.GetTempPath(), "huiyi-dismissed-" + Guid.NewGuid().ToString("N") + ".json");
        new GlossaryDismissed(file).Add(["灰度"]);
        Assert.Contains("灰度", new GlossaryDismissed(file).Names);
    }
}
