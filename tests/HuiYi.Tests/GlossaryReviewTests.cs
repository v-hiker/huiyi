namespace HuiYi.Tests;

/// The review pipeline: one decision shared by the meeting's 名词 card, 整理术语 and 从会议里找词, and the
/// saves that follow it (new word, append to an entry as stored, or only link). Scope behaviour comes
/// from Glossary.ScopeView; these tests pin how the review reads and writes it.
public sealed class GlossaryReviewTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "huiyi-review-" + Guid.NewGuid().ToString("N"));
    private readonly SessionStore store;
    private readonly Glossary glossary;
    private readonly GlossaryReview review;
    private readonly SessionGroup alpha, beta;

    public GlossaryReviewTests()
    {
        Directory.CreateDirectory(root);
        store = new SessionStore(Path.Combine(root, "sessions"));
        alpha = store.CreateGroup("alpha");
        beta = store.CreateGroup("beta");
        glossary = new Glossary(Path.Combine(root, "glossary.json"), store.HasGroup);
        review = new GlossaryReview(Path.Combine(root, "review.json"));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private static Session Meeting(string id, params NoteTerm[] terms) =>
        new() { Id = id, Notes = new MeetingNotes { Terms = [.. terms] } };

    private List<TermReviewItem> Batch(string? project, params NoteTerm[] terms) =>
        review.Collect(terms.Select((t, i) => Meeting($"a{i}", t)), _ => new("weekly", project), glossary, new HashSet<string>());

    private int nextSession;

    private TermReviewItem? One(string? project, NoteTerm term, string template = "weekly", string? session = null) =>
        review.Resolve(session ?? $"m{nextSession++}", term, new GlossaryContext(template, project), glossary);

    [Fact]
    public void AWordCountedInAProjectIsNotOfferedAgainThereButIsStillNewElsewhere()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "云效", Misheard = ["云校"] }));
        Assert.Empty(Batch(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云校"] }));
        var other = One(beta.Id, new NoteTerm { Name = "云效" });
        Assert.Equal(TermReviewStatus.New, other!.Status);
        Assert.Equal(beta.Id, other.Project);
        // UnGrouped meetings see only global entries, so the project's word is new here too.
        var global = One(null, new NoteTerm { Name = "云效" });
        Assert.Equal(TermReviewStatus.New, global!.Status);
        Assert.Null(global.Project);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneMeetingCanSaveGloballyAndOnlyNewMishearingsComeBack(bool manual)
    {
        var term = new NoteTerm { Name = "航标平台", Heard = ["航标平抬"] };
        var item = One(alpha.Id, term, session: "one")! with { Manual = manual };
        Assert.Equal(alpha.Id, item.Project);
        var saved = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.Create), term.Name, term.Heard,
            load: _ => (new("weekly", alpha.Id), term));
        Assert.Equal(ReviewSaveStatus.Saved, saved.Status);
        Assert.Empty(glossary.TermsIn(alpha.Id));

        var reopened = new Glossary(Path.Combine(root, "glossary.json"), store.HasGroup);
        var history = new GlossaryReview(Path.Combine(root, "review.json"));
        Assert.Empty(history.Collect([Meeting("one", term)], _ => new("weekly", alpha.Id), reopened, new HashSet<string>()));
        Assert.Equal(TermReviewStatus.Known, history.Resolve("one", term, new("weekly", alpha.Id), reopened)!.Status);
        term.Heard.Add("航保平台");
        var extra = history.Resolve("one", term, new("weekly", alpha.Id), reopened)!;
        Assert.Equal(TermReviewStatus.NewMisheard, extra.Status);
        Assert.Equal(new CandidateTermLink(null, saved.TermId!), extra.Target);
        Assert.Equal(["航保平台"], extra.Additions);
    }

    [Fact]
    public void AProjectEntryHidesTheGlobalOneAndTheHiddenCopyIsNeverTheTarget()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, new() { Text = "网关", Misheard = ["global alias"], Note = "global note" }));
        var scoped = new GlossaryTerm { Text = "网关", Misheard = ["scoped alias"], Note = "alpha note" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, scoped));
        var item = One(alpha.Id, new NoteTerm { Name = "网关", Heard = ["another alias"] })!;
        Assert.Equal(TermReviewStatus.NewMisheard, item.Status);
        Assert.Equal((alpha.Id, scoped.Id), (item.Target!.Project, item.Target.TermId));
        Assert.Equal("alpha note", item.TargetTerm!.Note);
        // The hidden global entry is reported apart, so nothing updates it by mistake.
        var view = glossary.ScopeView("weekly", alpha.Id);
        Assert.Equal("global note", Assert.Single(view.Hidden).Term.Note);
        Assert.Null(Assert.Single(view.Hidden).Project);
        Assert.DoesNotContain(view.Terms, t => t.Term.Text == "网关" && t.Project == null);
    }

    [Fact]
    public void AnAliasAnotherEntryHoldsIsAConflictNotASecondSpelling()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "云效", Misheard = ["云孝"] }));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "云孝" }));
        // A new word whose misheard spelling another entry answers to: nothing may be added.
        var item = One(alpha.Id, new NoteTerm { Name = "云孝平台", Heard = ["云孝"] })!;
        Assert.Equal(TermReviewStatus.Conflict, item.Status);
        Assert.Contains(item.Similar, s => s.Text == "云孝");
        Assert.Contains(item.Similar, s => s.Text == "云效");
        // A plain new word with no such clash stays new.
        Assert.Equal(TermReviewStatus.New, One(alpha.Id, new NoteTerm { Name = "云孝平台" })!.Status);
    }

    [Fact]
    public void ATemplateLimitedGlobalEntryBlocksTheSameNameAndStaysOutOfOtherTemplates()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, new() { Text = "医疗", Group = "health" }));
        Assert.True(glossary.SetTemplates("health", ["medical"]));
        // In another template the word does not count, but writing a second copy of it would be a trap.
        var blocked = One(null, new NoteTerm { Name = "医疗", Heard = ["医料"] }, template: "weekly")!;
        Assert.Equal(TermReviewStatus.Conflict, blocked.Status);
        Assert.Equal(TermSimilarity.TemplateLimited, blocked.Similar[0].Why);
        // In the template it is limited to, the word counts and nothing is offered.
        var known = One(null, new NoteTerm { Name = "医疗" }, template: "medical")!;
        Assert.Equal(TermReviewStatus.Known, known.Status);
    }

    [Fact]
    public void UngroupedMeetingsUseOnlyGlobalWordsAndOtherGroupsStayApart()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "仅甲组" }));
        Assert.Equal(TermReviewStatus.New, One(null, new NoteTerm { Name = "仅甲组" })!.Status);
        var other = One(beta.Id, new NoteTerm { Name = "仅甲组" })!;
        Assert.Equal(TermReviewStatus.New, other.Status);
        Assert.Equal(beta.Id, other.Project);
        // In the group it belongs to, it is there and is not offered.
        Assert.Empty(Batch(alpha.Id, new NoteTerm { Name = "仅甲组" }));
    }

    [Fact]
    public void AChangedExplanationOrTranslationIsNotADifferenceToReview()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, new()
        {
            Text = "压测", Misheard = ["鸭测"], Note = "old note", Translations = new() { ["en"] = "load test" },
        }));
        var item = One(null, new NoteTerm { Name = "压测", Note = "new note", Heard = ["鸭测"] })!;
        Assert.Equal(TermReviewStatus.Known, item.Status);
        Assert.False(item.Pending);
        Assert.Empty(Batch(null, new NoteTerm { Name = "压测", Note = "new note", Heard = ["鸭测"] }));
    }

    [Fact]
    public void TheSameWordFromSeveralMeetingsIsOneRowAndAKnownOneIsFolded()
    {
        var rows = review.Collect([Meeting("a1", new NoteTerm { Name = "压测", Heard = ["鸭测"] }),
                Meeting("a2", new NoteTerm { Name = "压测", Heard = ["鸭册"] }), Meeting("a3", new NoteTerm { Name = "压测" })],
            _ => new("weekly", alpha.Id), glossary, new HashSet<string>());
        var row = Assert.Single(rows);
        Assert.Equal(TermReviewStatus.New, row.Status);
        Assert.Equal(["鸭测", "鸭册"], row.Candidate.Heard);
        Assert.Equal(3, row.Candidate.Sources.Count);
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "压测", Misheard = ["鸭测", "鸭册"] }));
        Assert.Empty(review.Collect([Meeting("a1", new NoteTerm { Name = "压测", Heard = ["鸭测"] })],
            _ => new("weekly", alpha.Id), glossary, new HashSet<string>()));
        // includeKnown lists it folded rather than pending.
        var shown = review.Collect([Meeting("a1", new NoteTerm { Name = "压测", Heard = ["鸭测"] })],
            _ => new("weekly", alpha.Id), glossary, new HashSet<string>(), includeKnown: true);
        Assert.Equal(TermReviewStatus.Known, Assert.Single(shown).Status);
    }

    [Fact]
    public void SimilarNamesAreComparedButNeverTurnIntoAPendingRow()
    {
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, new() { Text = "Kubernetes" }));
        var near = One(null, new NoteTerm { Name = "Kubernetis" })!;
        Assert.Equal(TermReviewStatus.Similar, near.Status);
        Assert.Equal(TermSimilarity.Name, Assert.Single(near.Similar).Why);
        Assert.Empty(Batch(null, new NoteTerm { Name = "Kubernetis" }));
        // The separator variant is the same word written differently.
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, new() { Text = "CI/CD" }));
        Assert.Equal(TermSimilarity.Variant, Assert.Single(One(null, new NoteTerm { Name = "CICD" })!.Similar).Why);
        // Short words never match loosely: "AB" and "API" stand alone.
        Assert.Empty(One(null, new NoteTerm { Name = "AB" })!.Similar);
        Assert.Empty(One(null, new NoteTerm { Name = "API" })!.Similar);
    }

    [Fact]
    public void AnEntryTheNotesAlreadyUseAsAnAliasIsOnlyLinked()
    {
        var entry = new GlossaryTerm { Text = "云效", Misheard = ["云孝"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, entry));
        var item = One(alpha.Id, new NoteTerm { Name = "云孝" }, session: "linked")!;
        Assert.Equal(TermReviewStatus.Similar, item.Status);
        Assert.Equal(TermSimilarity.Alias, Assert.Single(item.Similar).Why);
        var linked = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.LinkOnly, alpha.Id, item.Similar[0].Link), "云孝", []);
        Assert.Equal(ReviewSaveStatus.Linked, linked.Status);
        var terms = glossary.TermsIn(alpha.Id);
        Assert.Equal(("云效", "云孝"), (Assert.Single(terms).Text, Assert.Single(terms).Misheard.Single()));
        // The link is what stops the row coming back; the glossary was not touched by linking.
        Assert.Equal(TermReviewStatus.Known, One(alpha.Id, new NoteTerm { Name = "云孝" }, session: "linked")!.Status);
    }

    [Fact]
    public void ANewMisheardSpellingOnALinkedWordComesBackAndAppendsWithoutLosingAttributes()
    {
        var entry = new GlossaryTerm
        {
            Text = "云效", Misheard = ["云孝"], Note = "kept", ExactOnly = true,
            Translations = new() { ["en"] = "Yunxiao" },
        };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, entry));
        var first = One(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云孝"] }, session: "linked")!;
        Assert.Equal(TermReviewStatus.Known, first.Status);
        var linked = GlossaryReviewSave.Apply(glossary, review, first,
            new(ReviewAction.LinkOnly, alpha.Id, first.Target), "云效", []);
        Assert.Equal(ReviewSaveStatus.Linked, linked.Status);
        var again = One(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云孝", "云啸"] }, session: "linked")!;
        Assert.Equal(TermReviewStatus.NewMisheard, again.Status);
        Assert.Equal(["云啸"], again.Additions);
        var result = GlossaryReviewSave.Apply(glossary, review, again,
            new(ReviewAction.Append, alpha.Id, again.Target, again.TargetTerm), "云效", again.Candidate.Heard);
        Assert.Equal(ReviewSaveStatus.Saved, result.Status);
        var saved = Assert.Single(glossary.TermsIn(alpha.Id));
        Assert.Equal(("kept", true, true, "Yunxiao"),
            (saved.Note, saved.Enabled, saved.ExactOnly, saved.Translations["en"]));
        Assert.Equal(new[] { "云孝", "云啸" }, saved.Misheard);
    }

    [Fact]
    public void CancellingWritesNothingAndIgnoringSilencesOnlyTheDifferenceShown()
    {
        var term = new NoteTerm { Name = "压测", Heard = ["鸭测"] };
        var rows = review.Collect([Meeting("a1", term)], _ => new("weekly", alpha.Id), glossary, new HashSet<string>());
        Assert.Equal(TermReviewStatus.New, Assert.Single(rows).Status);
        Assert.Equal(0, glossary.Terms.Count + glossary.TermsIn(alpha.Id).Count);
        Assert.True(review.Dismiss(rows));
        Assert.Empty(review.Collect([Meeting("a1", term)], _ => new("weekly", alpha.Id), glossary, new HashSet<string>()));
        // A new misheard spelling is a new difference: it asks again.
        var bigger = review.Collect([Meeting("a1", new NoteTerm { Name = "压测", Heard = ["鸭测", "鸭册"] })],
            _ => new("weekly", alpha.Id), glossary, new HashSet<string>());
        Assert.Equal(TermReviewStatus.New, Assert.Single(bigger).Status);
        Assert.Equal(0, glossary.Terms.Count + glossary.TermsIn(alpha.Id).Count);
        // Ignored rules survive a reopen.
        Assert.Empty(new GlossaryReview(Path.Combine(root, "review.json")).Collect([Meeting("a1", term)],
            _ => new("weekly", alpha.Id), glossary, new HashSet<string>()));
    }

    [Fact]
    public void AnOvertakenEntryIsRefusedRatherThanOverwritten()
    {
        var term = new GlossaryTerm { Text = "压测", Misheard = ["鸭测"], Note = "before" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, term));
        var item = One(alpha.Id, new NoteTerm { Name = "压测", Heard = ["鸭测", "鸭册"] })!;
        var observed = item.TargetTerm!;
        // Another save lands first (a second window, a sync).
        var elsewhere = glossary.TermsIn(alpha.Id).Single(t => t.Id == term.Id);
        elsewhere.Note = "changed elsewhere";
        Assert.Equal(GlossaryWriteResult.Saved,
            glossary.SaveIn(alpha.Id, elsewhere, glossary.TermsIn(alpha.Id).Single(t => t.Id == term.Id)));
        var result = GlossaryReviewSave.Apply(glossary, review, item,
            new(ReviewAction.Append, alpha.Id, item.Target, observed), "压测", item.Candidate.Heard);
        // The entry as shown differs from the stored one, so nothing is written without a fresh look.
        Assert.Equal(ReviewSaveStatus.NeedsConfirmation, result.Status);
        var kept = Assert.Single(glossary.TermsIn(alpha.Id));
        Assert.Equal(("changed elsewhere", "鸭测"), (kept.Note, kept.Misheard.Single()));
        // Confirming on the refreshed row appends to the entry as it now is.
        var confirm = GlossaryReviewSave.Apply(glossary, review, result.Fresh!,
            new(ReviewAction.Append, alpha.Id, result.Fresh!.Target, result.Fresh!.TargetTerm), "压测", result.Fresh!.Candidate.Heard);
        Assert.Equal(ReviewSaveStatus.Saved, confirm.Status);
        var appended = Assert.Single(glossary.TermsIn(alpha.Id));
        Assert.Equal(("changed elsewhere", "鸭测|鸭册"), (appended.Note, string.Join('|', appended.Misheard)));
    }

    [Fact]
    public void AppendCannotUseADifferentEntryAsTheObservedSnapshot()
    {
        var intended = new GlossaryTerm { Text = "网关" };
        var other = new GlossaryTerm { Text = "路由" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, intended));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, other));
        var item = One(alpha.Id, new() { Name = intended.Text, Heard = ["网管"] })!;

        var result = GlossaryReviewSave.Apply(glossary, review, item,
            new(ReviewAction.Append, Target: item.Target, Observed: other), intended.Text, item.Additions);

        Assert.Equal(ReviewSaveStatus.Conflict, result.Status);
        Assert.All(glossary.TermsIn(alpha.Id), term => Assert.Empty(term.Misheard));
        Assert.Null(review.Linked(Assert.Single(item.Candidate.Sources), glossary));
    }

    [Fact]
    public void AWordThatAppearedWhileTheWindowWasOpenAsksForConfirmation()
    {
        var item = One(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云校"] })!;
        Assert.Equal(TermReviewStatus.New, item.Status);
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "云效", Misheard = ["云校"] }));
        var result = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.Create, alpha.Id), "云效", ["云校"]);
        Assert.Equal(ReviewSaveStatus.NeedsConfirmation, result.Status);
        Assert.Equal(TermReviewStatus.Known, result.Fresh!.Status);
        Assert.Single(glossary.TermsIn(alpha.Id));
    }

    [Fact]
    public void ALostAssociationLeavesTheSavedWordToLinkOnRetry()
    {
        var item = One(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云校"] }, session: "lost")!;
        var blocked = Path.Combine(root, "review.json") + ".tmp";
        Directory.CreateDirectory(blocked);
        try
        {
            var result = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.Create, alpha.Id), "云效", ["云校"]);
            Assert.Equal(ReviewSaveStatus.TermSavedLinkFailed, result.Status);
            Assert.Single(glossary.TermsIn(alpha.Id));
        }
        finally { Directory.Delete(blocked); }
        // Retrying only records the association: a second create would be a duplicate. The word is there
        // with every spelling, so the row is no longer an addition; the window retries through its saved link.
        var again = One(alpha.Id, new NoteTerm { Name = "云效", Heard = ["云校"] }, session: "lost")!;
        Assert.Equal(TermReviewStatus.Known, again.Status);
        Assert.Single(glossary.TermsIn(alpha.Id));
        var linked = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.LinkOnly, Target: again.Target), "", [],
            load: _ => (new("weekly", alpha.Id), new() { Name = "云效", Heard = ["云校"] }), retryLink: true);
        Assert.Equal(ReviewSaveStatus.Linked, linked.Status);
        Assert.Single(glossary.TermsIn(alpha.Id));
        var cold = new GlossaryReview(Path.Combine(root, "review.json"));
        Assert.Equal(again.Target, cold.Linked(Assert.Single(item.Candidate.Sources), glossary)!.Value.Link);
    }

    [Fact]
    public void ANewWordGoesToTheChosenLibraryAndIsStillNewInTheOtherOne()
    {
        var item = One(alpha.Id, new NoteTerm { Name = "云效" })!;
        Assert.Equal(ReviewSaveStatus.Saved,
            GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.Create, beta.Id), "云效", []).Status);
        Assert.Single(glossary.TermsIn(beta.Id));
        Assert.Empty(glossary.TermsIn(alpha.Id));
        Assert.Empty(glossary.Terms);
        Assert.Equal(TermReviewStatus.New, One(null, new NoteTerm { Name = "云效" })!.Status);
    }

    [Fact]
    public void ASaveKeepsTheOriginalEntryWholeInsteadOfTheTrimmedView()
    {
        // A global word with an alias a project entry reserves: the effective view trims it, the save must not.
        var global = new GlossaryTerm { Text = "网关", Misheard = ["shared", "own"], Note = "global", ExactOnly = true };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "网关", Misheard = ["shared"] }));
        var item = One(null, new NoteTerm { Name = "网关", Heard = ["own", "fresh"] })!;
        Assert.Equal(TermReviewStatus.NewMisheard, item.Status);
        Assert.Equal(["fresh"], item.Additions);
        var result = GlossaryReviewSave.Apply(glossary, review, item,
            new(ReviewAction.Append, null, item.Target, item.TargetTerm), "网关", item.Candidate.Heard);
        Assert.Equal(ReviewSaveStatus.Saved, result.Status);
        var saved = Assert.Single(glossary.Terms);
        // The reserved alias is still on the original entry: the view only trimmed its copy.
        Assert.Equal(new[] { "shared", "own", "fresh" }, saved.Misheard);
        Assert.Equal(("global", true), (saved.Note, saved.ExactOnly));
    }

    [Fact]
    public void RecheckingARowAnswersWithTheCurrentGlossary()
    {
        var item = One(alpha.Id, new NoteTerm { Name = "云效" })!;
        Assert.Equal(TermReviewStatus.New, item.Status);
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "云效" }));
        Assert.Equal(TermReviewStatus.Known, Assert.Single(review.Recheck(item, glossary)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectAliasCannotBeAppendedToOrCountedAsCoveredByGlobal(bool alreadyInGlobal)
    {
        var global = new GlossaryTerm { Text = "Gateway", Misheard = alreadyInGlobal ? ["gate voice"] : [] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "ProjectGate", Misheard = ["gate voice"] }));
        var item = One(alpha.Id, new() { Name = "Gateway", Heard = ["gate voice"] })!;
        Assert.Equal(TermReviewStatus.Conflict, item.Status);
        Assert.Contains(item.Similar, s => s.Project == alpha.Id && s.Text == "ProjectGate");
        Assert.Equal(global.Misheard, Assert.Single(glossary.Terms).Misheard);
    }

    [Fact]
    public void GlobalUpdateUsesEffectiveAliasesAndKeepsTheUntrimmedOriginal()
    {
        var global = new GlossaryTerm { Text = "Gateway", Misheard = ["project alias"], Group = "legacy", Note = "original",
            ExactOnly = true, Translations = new() { ["ja"] = "ゲートウェイ" } };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.True(glossary.SetTemplates("legacy", ["weekly"]));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, new() { Text = "ProjectGate", Misheard = ["project alias"] }));
        var item = One(alpha.Id, new() { Name = "Gateway", Heard = ["new alias"], Note = "model note" })!;
        Assert.Equal((TermReviewStatus.NewMisheard, null, true), (item.Status, item.Project, item.GlobalImpact));
        Assert.Equal(ReviewSaveStatus.Saved, GlossaryReviewSave.Apply(glossary, review, item,
            new(ReviewAction.Append, Target: item.Target, Observed: item.TargetTerm), global.Text, item.Additions).Status);
        var saved = Assert.Single(glossary.Terms);
        Assert.Equal((global.Id, global.Group, global.Note, true, true), (saved.Id, saved.Group, saved.Note, saved.Enabled, saved.ExactOnly));
        Assert.Equal(global.Translations, saved.Translations);
        Assert.Equal(["project alias", "new alias"], saved.Misheard);
        Assert.Single(glossary.TermsIn(alpha.Id));
    }

    [Fact]
    public void ExistingGlobalAssociationCannotOverrideNewProjectSpelling()
    {
        var global = new GlossaryTerm { Text = "云效" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        var before = One(alpha.Id, new() { Name = global.Text, Heard = ["云校"] }, session: "old")!;
        Assert.True(review.Record(before, before.Target!));
        var scoped = new GlossaryTerm { Text = global.Text };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(alpha.Id, scoped));
        var cold = new GlossaryReview(Path.Combine(root, "review.json"));
        var after = cold.Resolve("old", new() { Name = global.Text, Heard = ["云孝"] }, new("weekly", alpha.Id), glossary)!;
        Assert.Equal(new CandidateTermLink(alpha.Id, scoped.Id), after.Target);
        var stale = GlossaryReviewSave.Apply(glossary, cold, before, new(ReviewAction.Append, Target: before.Target, Observed: before.TargetTerm),
            global.Text, before.Additions);
        Assert.Equal(ReviewSaveStatus.NeedsConfirmation, stale.Status);
        Assert.Empty(Assert.Single(glossary.Terms).Misheard);
    }

    [Theory]
    [InlineData(false, "occupied alias", "new word")]
    [InlineData(true, "occupied alias", "new word")]
    [InlineData(true, "new alias", "occupied alias")]
    public void EditedDraftIsValidatedAgainstItsActualDestination(bool global, string alias, string text)
    {
        var destination = global ? null : alpha.Id;
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(destination, new() { Text = "Owner", Misheard = ["occupied alias"] }));
        var item = One(alpha.Id, new() { Name = "Candidate", Heard = ["free alias"] })!;
        var result = GlossaryReviewSave.Apply(glossary, review, item, new(ReviewAction.Create, destination), text, [alias]);
        Assert.Equal(ReviewSaveStatus.Conflict, result.Status);
        Assert.Equal("Owner", Assert.Single(glossary.TermsIn(destination)).Text);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("template")]
    [InlineData("notes")]
    [InlineData("explanation")]
    [InlineData("delete")]
    public void EverySourceIsRecheckedBeforeBatchWrite(string operation)
    {
        var a = Meeting("a", new NoteTerm() { Name = "压测", Heard = ["鸭测"] });
        var b = Meeting("b", new NoteTerm() { Name = "压测", Heard = ["鸭册"] });
        var shown = Assert.Single(review.Collect([a, b], s => new(s.Id == "a" ? "weekly" : "monthly", alpha.Id), glossary, new HashSet<string>()));
        Assert.Equal(2, shown.Inputs.Count);
        var result = GlossaryReviewSave.Apply(glossary, review, shown, new(ReviewAction.Create, alpha.Id), "压测", shown.Additions,
            load: source => source.Key.Session == "a" ? (new("weekly", alpha.Id), a.Notes!.Terms[0]) : operation switch
            {
                "move" => (new("monthly", beta.Id), b.Notes!.Terms[0]),
                "template" => (new("weekly", alpha.Id), b.Notes!.Terms[0]),
                "notes" => (new("monthly", alpha.Id), new NoteTerm { Name = "压测", Heard = ["鸭册", "鸭测测"] }),
                "explanation" => (new("monthly", alpha.Id), new NoteTerm { Name = "压测", Heard = ["鸭册"], Note = "updated" }),
                _ => null,
            });
        Assert.Equal(ReviewSaveStatus.NeedsConfirmation, result.Status);
        Assert.Empty(glossary.TermsIn(alpha.Id));
        Assert.NotEmpty(result.Refreshed!);
    }

    [Fact]
    public void EmptyDismissalAndEmptyAssociationStillAllowLaterDifferences()
    {
        var ignored = One(alpha.Id, new() { Name = "灰度" })!;
        Assert.True(review.Dismiss([ignored]));
        Assert.Null(One(alpha.Id, new() { Name = "灰度" }));
        Assert.Equal(TermReviewStatus.New, One(alpha.Id, new() { Name = "灰度", Heard = ["灰杜"] })!.Status);

        var term = new GlossaryTerm { Text = "CI/CD" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, term));
        var item = One(alpha.Id, new() { Name = "CICD" }, session: "linked")!;
        Assert.Equal(TermReviewStatus.Similar, item.Status);
        Assert.Equal(ReviewSaveStatus.Linked, GlossaryReviewSave.Apply(glossary, review, item,
            new(ReviewAction.LinkOnly, Target: item.Similar.Single().Link), "", []).Status);
        Assert.Empty(Assert.Single(glossary.Terms).Misheard);
        var cold = new GlossaryReview(Path.Combine(root, "review.json"));
        var fresh = cold.Resolve("linked", new() { Name = "CICD", Heard = ["CICeeD"] }, new("weekly", alpha.Id), glossary)!;
        Assert.Equal(TermReviewStatus.NewMisheard, fresh.Status);
        Assert.Equal(["CICeeD"], fresh.Additions);
        Assert.Equal(term.Id, fresh.Target!.TermId);
    }

}
