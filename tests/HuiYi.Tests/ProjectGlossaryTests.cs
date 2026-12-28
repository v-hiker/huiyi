namespace HuiYi.Tests;

public sealed class ProjectGlossaryTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "huiyi-project-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    [Fact]
    public void CandidateIdentitySurvivesRenameAndColdReloadWithoutLinkingOtherProjects()
    {
        var glossaryPath = Path.Combine(root, "glossary.json");
        var reviewPath = Path.Combine(root, "review.json");
        var glossary = new Glossary(glossaryPath, _ => true);
        var review = new GlossaryReview(reviewPath);
        Session Meeting(string id) => new() { Id = id, Notes = new() { Terms = [new() { Name = "Original", Heard = ["remove me"] }] } };
        var sessions = new[] { Meeting("a"), Meeting("b"), Meeting("c") };
        GlossaryContext Context(Session s) => new("weekly", s.Id == "c" ? null : s.Id);
        var legacy = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Original" };
        var candidates = review.CollectCandidates(sessions, Context, glossary, legacy);
        Assert.Equal(2, candidates.Count);
        var a = candidates.Single(c => c.Project == "a");
        var edited = new GlossaryTerm { Text = "Edited", Misheard = [] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, edited));
        Assert.True(review.Record(a.Sources, new(null, edited.Id)));
        var cold = new GlossaryReview(reviewPath);
        glossary = new(glossaryPath, _ => true);
        var link = cold.Linked(Assert.Single(a.Sources), glossary)!.Value;
        Assert.Equal("Edited", link.Term.Text);
        Assert.Empty(link.Term.Misheard);
        Assert.Equal("Original", sessions[0].Notes!.Terms[0].Name);
        Assert.Equal("b", Assert.Single(cold.CollectCandidates(sessions, Context, glossary, legacy)).Project);
        Assert.True(cold.Dismiss([candidates.Single(c => c.Project == "b")]));
        Assert.Equal("a", Assert.Single(new GlossaryReview(reviewPath).CollectCandidates([Meeting("a2"), Meeting("b2")],
            s => new("weekly", s.Id[..1]), glossary, legacy)).Project);
    }

    [Fact]
    public async Task ConcurrentScopesKeepLegacyTemplateGateAndOnlyGlobalEntriesReachExportAndSync()
    {
        var store = new SessionStore(Path.Combine(root, "sessions"));
        var a = store.CreateGroup("alpha");
        var b = store.CreateGroup("beta");
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, store.HasGroup);
        glossary.Save(new() { Text = "Shared", Misheard = ["voice", "sharedAlias"], Translations = new() { ["ja"] = "共通" } });
        glossary.Save(new() { Text = "Legacy", Group = "legacy" });
        glossary.SetTemplates("legacy", ["weekly"]);
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(a.Id, new() { Text = "Alpha", Misheard = ["voice"], Translations = new() { ["ja"] = "甲" } }));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(b.Id, new() { Text = "Beta", Misheard = ["voice"], Translations = new() { ["ja"] = "乙" } }));
        foreach (var project in new[] { a.Id, b.Id })
            Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(project, new() { Text = "Shared", Misheard = ["scopedAlias"] }));
        var live = store.Begin(a.Id);
        Assert.Equal(a.Id, store.GroupOf(live.Id));
        var cold = new Glossary(file, store.HasGroup);
        await Task.WhenAll(new[] { (a.Id, "Alpha", "甲"), (b.Id, "Beta", "乙") }.Select(project => Task.Run(() =>
        {
            var (id, expected, translation) = project;
            for (var i = 0; i < 10; i++)
            {
                Assert.Equal(expected + " Shared", cold.FixWithDetails("VOICE scopedAlias", "weekly", id).Text);
                Assert.Equal(translation, cold.Pretranslate(expected, "ja", new("weekly", id)));
                Assert.Contains(cold.ForNotes("voice", "weekly", id), term => term.StartsWith(expected));
                Assert.Equal(new[] { expected, "Shared", "Legacy" }, cold.ActiveTerms("weekly", id).Select(t => t.Text));
                Assert.Equal($"{expected} → {translation}", Assert.Single(cold.Hints(expected, "ja", new("weekly", id))));
            }
        })));
        Assert.Equal("Shared Shared", cold.FixWithDetails("voice sharedAlias", "weekly").Text);
        Assert.DoesNotContain(cold.ActiveTerms("other", a.Id), t => t.Text == "Legacy");
        Assert.DoesNotContain("Alpha", cold.Export());
        Assert.Equal("voice", Assert.Single(cold.ExportSnapshot().Terms.Where(t => t.Text == "Shared")).Misheard[0]);
        cold.ApplySynced(cold.Terms, cold.ExportSnapshot().Scopes);
        Assert.Equal("Alpha", cold.FixWithDetails("voice", "weekly", a.Id).Text);
        store.RenameGroup(a.Id, "new alpha");
        Assert.Equal("Alpha", cold.FixWithDetails("voice", "weekly", a.Id).Text);
        store.DeleteGroup(b.Id);
        Assert.Equal("Shared", cold.FixWithDetails("voice", "weekly", b.Id).Text);
        Assert.Empty(cold.TermsIn(b.Id));
        Assert.Equal(GlossaryWriteResult.InvalidProject, cold.SaveIn(b.Id, new() { Text = "Rejected" }));
        Assert.Throws<ArgumentException>(() => store.Begin(b.Id));
    }

    [Fact]
    public void ScopeViewSeparatesHiddenTermsAndPreservesStoredAliases()
    {
        var glossary = new Glossary(Path.Combine(root, "glossary.json"), id => id == "p");
        var shadowed = new GlossaryTerm { Text = "SHARED", Group = "legacy", Misheard = ["shadowed voice"] };
        var kept = new GlossaryTerm { Text = "Kept", Misheard = ["relay", "kept voice"] };
        var project = new GlossaryTerm { Id = shadowed.Id, Text = "Shared", Misheard = ["RELAY"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, shadowed));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, kept));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", project));
        Assert.True(glossary.SetTemplates("legacy", ["weekly"]));

        var view = glossary.ScopeView("weekly", "p");
        Assert.Collection(view.Terms,
            entry => Assert.Equal((project.Id, "p", "", false), (entry.Term.Id, entry.Project, entry.Group, entry.TemplateLimited)),
            entry =>
            {
                Assert.Null(entry.Project);
                Assert.Equal(kept.Id, entry.Term.Id);
                Assert.Equal(["kept voice"], entry.Term.Misheard);
            });
        var hidden = Assert.Single(view.Hidden);
        Assert.Equal((shadowed.Id, null, "legacy", true), (hidden.Term.Id, hidden.Project, hidden.Group, hidden.TemplateLimited));
        Assert.Equal(shadowed.Misheard, hidden.Term.Misheard);
        Assert.Equal(glossary.ActiveTerms("weekly", "p").Select(term => term.Text), view.Terms.Select(entry => entry.Term.Text));
        Assert.Empty(glossary.ScopeView("other", "p").Hidden);
        Assert.True(glossary.TemplateRestricted(shadowed));
        Assert.Empty(glossary.ScopeView("weekly", "missing").Hidden);
        Assert.Null(glossary.Original("missing", kept.Id));
        var original = glossary.Original(null, kept.Id)!;
        Assert.Equal(kept.Misheard, original.Misheard);
        original.Misheard.Clear();
        Assert.Equal(kept.Id, Assert.Single(glossary.Claimants(null, " RELAY ")).Id);
        Assert.Empty(glossary.Claimants(null, "relay", kept.Id));
        Assert.Equal(project.Id, Assert.Single(glossary.Claimants("p", "shared")).Id);
    }

    [Fact]
    public void PromotionRequiresObservedConflictAndLeavesProjectIfGlobalWriteFails()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id == "p");
        var local = new GlossaryTerm { Text = "Term", Misheard = ["project alias"] };
        var global = new GlossaryTerm { Text = "Term", Misheard = ["global alias"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", local));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.Promote("p", local, null, confirmed: true).Global);
        var current = global.Clone();
        current.Note = "updated elsewhere";
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, current, global));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.Promote("p", local, global, confirmed: true).Global);
        var blocked = file + ".tmp";
        Directory.CreateDirectory(blocked);
        Assert.Equal(GlossaryWriteResult.Failed, glossary.Promote("p", local, current, confirmed: true).Global);
        Assert.Equal(local.Misheard, Assert.Single(glossary.TermsIn("p")).Misheard);
        Assert.Equal(global.Misheard, Assert.Single(glossary.Terms).Misheard);
        Directory.Delete(blocked);
        Assert.Equal((GlossaryWriteResult.Saved, GlossaryWriteResult.Saved), glossary.Promote("p", local, current, confirmed: true));
        var reopened = new Glossary(file, id => id == "p");
        Assert.Empty(reopened.TermsIn("p"));
        Assert.Equal(["global alias", "project alias"], Assert.Single(reopened.Terms).Misheard);
        Assert.Equal(current.Note, Assert.Single(reopened.Terms).Note);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PromotionCannotIntroduceAnAliasOwnedByAnotherGlobalTerm(bool merge, bool aliasIsOtherTermsName)
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id is "a" or "b");
        var atlas = new GlossaryTerm { Text = "Atlas", Misheard = ["already shared"], Translations = new() { ["en"] = "Global Atlas" } };
        if (merge) Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, atlas));
        var beacon = aliasIsOtherTermsName
            ? new GlossaryTerm { Text = "relayx", Misheard = ["already shared"] }
            : new GlossaryTerm { Text = "Beacon", Misheard = ["relayx", "already shared"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, beacon));
        var source = new GlossaryTerm {
            Text = "Atlas", Misheard = ["RelayX", "atlasx", "already shared"], Translations = new() { ["en"] = "Project Atlas" }
        };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("a", source));

        Assert.Equal(GlossaryWriteResult.GlobalSpellingConflict, glossary.PromotionEligibility(source, merge ? atlas : null));
        var (blocked, target) = glossary.MoveTerm(source.Id, "a", null, source, confirmedTarget: merge ? atlas : null);
        Assert.Equal((GlossaryWriteResult.GlobalSpellingConflict, null), (blocked, target));
        var reopened = new Glossary(file, id => id is "a" or "b");
        Assert.Equal(source.Misheard, Assert.Single(reopened.TermsIn("a")).Misheard);
        Assert.Equal(beacon.Misheard, reopened.Original(null, beacon.Id)!.Misheard);
        Assert.Equal("Atlas", reopened.FixWithDetails("relayx", null, "a").Text);
        Assert.Equal(beacon.Text, reopened.FixWithDetails("relayx", null, "b").Text);
        if (merge) Assert.Equal(atlas.Misheard, reopened.Original(null, atlas.Id)!.Misheard);
        else Assert.Single(reopened.Terms);

        var draft = source.Clone();
        draft.Misheard = merge ? ["atlasx", "already shared"] : ["atlasx"];
        var (saved, id) = reopened.MoveTerm(source.Id, "a", null, source, draft, merge ? atlas : null);
        Assert.Equal(GlossaryWriteResult.Saved, saved);
        Assert.Empty(reopened.TermsIn("a"));
        Assert.NotNull(id);
        if (merge) Assert.Equal(atlas.Id, id);
        Assert.Equal("Atlas", reopened.FixWithDetails("atlasx", null, "b").Text);
        Assert.Equal(beacon.Text, reopened.FixWithDetails("relayx", null, "b").Text);
    }

    [Fact]
    public void PromotionCannotUseAnotherGlobalTermsAliasAsItsName()
    {
        var glossary = new Glossary(Path.Combine(root, "glossary.json"), id => id == "p");
        var global = new GlossaryTerm { Text = "Beacon", Misheard = ["relayx"], Enabled = false };
        var source = new GlossaryTerm { Text = "RelayX" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", source));
        Assert.Equal((GlossaryWriteResult.GlobalSpellingConflict, null), glossary.MoveTerm(source.Id, "p", null));
        Assert.Equal(source.Id, Assert.Single(glossary.TermsIn("p")).Id);
        Assert.Equal(global.Id, Assert.Single(glossary.Terms).Id);
    }

    [Fact]
    public void PromotionRequiresConsentAndDoesNotReplaceRestrictedTerms()
    {
        var glossary = new Glossary(Path.Combine(root, "glossary.json"), id => id == "p");
        var source = new GlossaryTerm { Text = "Term", Misheard = ["local alias"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", source));
        Assert.Equal(GlossaryWriteResult.ConfirmationRequired, glossary.Promote("p", source, null, confirmed: false).Global);
        Assert.Empty(glossary.Terms);
        var global = new GlossaryTerm { Text = source.Text, Group = "legacy", Enabled = false };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, global));
        Assert.Equal(GlossaryWriteResult.GlobalDisabled, glossary.Promote("p", source, global, confirmed: true).Global);
        var enabled = global.Clone();
        enabled.Enabled = true;
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, enabled, global));
        Assert.True(glossary.SetTemplates("legacy", ["weekly"]));
        Assert.Equal(GlossaryWriteResult.GlobalTemplateLimited, glossary.Promote("p", source, enabled, confirmed: true).Global);
        Assert.Equal(source.Id, Assert.Single(glossary.TermsIn("p")).Id);
        Assert.Empty(Assert.Single(glossary.Terms).Misheard);
        Assert.Empty(glossary.ActiveTerms("other"));
        var disabledSource = new GlossaryTerm { Text = "Disabled", Enabled = false };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", disabledSource));
        Assert.Equal(GlossaryWriteResult.ProjectDisabled, glossary.Promote("p", disabledSource, null, confirmed: true).Global);
    }

    [Theory]
    [InlineData(null, "a")]
    [InlineData("a", null)]
    [InlineData("a", "b")]
    public void MovePersistsTheSameTermInItsNewScope(string? from, string? to)
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id is "a" or "b");
        var word = new GlossaryTerm { Text = "Original", Misheard = ["alias"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(from, word));
        Assert.Equal((GlossaryWriteResult.InvalidProject, null), glossary.MoveTerm(word.Id, from, "removed"));
        Assert.Equal(word.Id, Assert.Single(glossary.TermsIn(from)).Id);
        var draft = word.Clone();
        draft.Text = "Edited";
        var (result, targetId) = glossary.MoveTerm(word.Id, from, to, word, draft);
        Assert.Equal(GlossaryWriteResult.Saved, result);
        var reopened = new Glossary(file, id => id is "a" or "b");
        Assert.Empty(reopened.TermsIn(from));
        var saved = Assert.Single(reopened.TermsIn(to));
        Assert.Equal((targetId, "Edited"), (saved.Id, saved.Text));
        if (to == null) Assert.NotEqual(word.Id, saved.Id);
        else Assert.Equal(word.Id, saved.Id);
        Assert.Equal(new[] { "alias" }, saved.Misheard);
    }

    [Fact]
    public void MoveRespectsConfirmationAndCanRetrySourceRemovalWithoutDuplicatingTheMerge()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id == "a");
        var source = new GlossaryTerm { Text = "Term", Note = "source", Misheard = ["old alias"], Translations = new() { ["en"] = "source", ["ja"] = "追加" } };
        var target = new GlossaryTerm { Text = "term", Note = "target", Misheard = ["existing alias"], Translations = new() { ["en"] = "target" } };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, source));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("a", target));
        Assert.Equal((GlossaryWriteResult.ConfirmationRequired, null), glossary.MoveTerm(source.Id, null, "a"));
        Assert.Equal(new[] { "existing alias" }, Assert.Single(glossary.TermsIn("a")).Misheard);
        Directory.CreateDirectory(file + ".tmp");
        Assert.Equal((GlossaryWriteResult.SourceRemovalFailed, target.Id), glossary.MoveTerm(source.Id, null, "a", out var pending, confirmedTarget: target));
        Assert.NotNull(pending);
        var partial = new Glossary(file, id => id == "a");
        Assert.Equal(source.Id, Assert.Single(partial.Terms).Id);
        var merged = Assert.Single(partial.TermsIn("a"));
        Assert.Equal((target.Id, "target", "target", "追加"), (merged.Id, merged.Note, merged.Translations["en"], merged.Translations["ja"]));
        Assert.Equal(new[] { "existing alias", "old alias" }, merged.Misheard);
        Directory.Delete(file + ".tmp");
        // A removal retry succeeds even when the destination cannot be written again.
        Directory.CreateDirectory(Path.ChangeExtension(file, ".projects.json") + ".tmp");
        Assert.Equal(GlossaryWriteResult.Saved, partial.FinishMove(pending));
        Assert.Equal(GlossaryWriteResult.Conflict, partial.FinishMove(pending));
        var reopened = new Glossary(file, id => id == "a");
        Assert.Empty(reopened.Terms);
        Assert.Equal(merged.Misheard, Assert.Single(reopened.TermsIn("a")).Misheard);
    }

    [Fact]
    public void RetryingPromotionKeepsTheNewGlobalId()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id == "a");
        var source = new GlossaryTerm { Text = "Term", Misheard = ["alias"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("a", source));
        var blocked = Path.ChangeExtension(file, ".projects.json") + ".tmp";
        Directory.CreateDirectory(blocked);
        var (result, targetId) = glossary.MoveTerm(source.Id, "a", null, out var pending);
        Assert.Equal(GlossaryWriteResult.SourceRemovalFailed, result);
        Assert.NotNull(pending);
        var partial = new Glossary(file, id => id == "a");
        var written = Assert.Single(partial.Terms);
        Assert.Equal(targetId, written.Id);
        Assert.NotEqual(source.Id, written.Id);
        Assert.Equal(source.Id, Assert.Single(partial.TermsIn("a")).Id);
        Assert.Equal(GlossaryWriteResult.ConfirmationRequired, partial.MoveTerm(source.Id, "a", null).Result);
        Directory.Delete(blocked);
        Assert.Equal(GlossaryWriteResult.Saved, partial.FinishMove(pending));
        Assert.Empty(partial.TermsIn("a"));
        Assert.Equal(source.Misheard, Assert.Single(partial.Terms).Misheard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovalRetryDoesNotDeleteWhenEitherEntryChanged(bool changeTarget)
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, id => id == "a");
        var source = new GlossaryTerm { Text = "Term" };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, source));
        Directory.CreateDirectory(file + ".tmp");
        Assert.Equal(GlossaryWriteResult.SourceRemovalFailed, glossary.MoveTerm(source.Id, null, "a", out var pending).Result);
        Assert.NotNull(pending);
        Directory.Delete(file + ".tmp");
        var scope = changeTarget ? "a" : null;
        var observed = Assert.Single(glossary.TermsIn(scope));
        var changed = observed.Clone();
        changed.Note = "Edited elsewhere";
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(scope, changed, observed));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.FinishMove(pending));
        var reopened = new Glossary(file, id => id == "a");
        Assert.Equal((source.Id, changeTarget ? "" : changed.Note), Assert.Single(reopened.Terms.Select(t => (t.Id, t.Note))));
        Assert.Equal((source.Id, changeTarget ? changed.Note : ""), Assert.Single(reopened.TermsIn("a").Select(t => (t.Id, t.Note))));
    }

    [Fact]
    public void LiveMeetingKeepsItsGroupAndDoesNotOverwriteOtherGroups()
    {
        var sessions = Path.Combine(root, "sessions");
        var store = new SessionStore(sessions);
        var a = store.CreateGroup("A");
        var b = store.CreateGroup("B");
        Assert.Throws<ArgumentException>(() => store.Begin("unknown"));
        Assert.Null(store.LiveId);
        var session = store.Begin(a.Id);
        Assert.Equal(a.Id, store.GroupOf(session.Id));
        Assert.Throws<InvalidOperationException>(() => store.MoveToGroup(session.Id, b.Id));
        Assert.Throws<InvalidOperationException>(() => store.CreateGroup("new and move", session.Id));
        store.ApplyOrganizationSnapshot(store.Groups, new Dictionary<string, (string?, bool)> { [session.Id] = (b.Id, true) });
        Assert.Equal(a.Id, store.GroupOf(session.Id));
        Assert.False(store.IsArchived(session.Id));
        Assert.Throws<InvalidOperationException>(() => store.ApplyOrganizationSnapshot([b], new Dictionary<string, (string?, bool)>()));
        Assert.Equal(a.Id, new SessionStore(sessions).ExportOrganizationSnapshot().Sessions[session.Id].GroupId);
        session.Lines.Add(new() { Src = "synthetic meeting" });
        store.End();
        store.MoveToGroup(session.Id, b.Id);
        Assert.Equal(b.Id, store.GroupOf(session.Id));
        store.Resume(session.Id);
        Assert.Throws<InvalidOperationException>(() => store.MoveToGroup(session.Id, a.Id));
        Assert.Throws<InvalidOperationException>(() => store.CreateGroup("new while resumed", session.Id));
        store.ApplyOrganizationSnapshot(store.Groups, new Dictionary<string, (string?, bool)> { [session.Id] = (a.Id, true) });
        Assert.Equal(b.Id, store.GroupOf(session.Id));
        Assert.False(store.IsArchived(session.Id));
        Assert.Throws<InvalidOperationException>(() => store.ApplyOrganizationSnapshot([a], new Dictionary<string, (string?, bool)>()));
        store.End();
        store.MoveToGroup(session.Id, a.Id);
        Assert.Equal(a.Id, store.GroupOf(session.Id));
        Assert.Equal(new[] { a.Id, b.Id }, store.Groups.Select(g => g.Id));
    }

    [Fact]
    public void MeetingLearningUsesOnlyItsScopeAndReportsWriteFailure()
    {
        var file = Path.Combine(root, "glossary.json");
        var store = new SessionStore(Path.Combine(root, "sessions"));
        var project = store.CreateGroup("A");
        var glossary = new Glossary(file, store.HasGroup);
        glossary.Save(new() { Text = "Term", Misheard = ["heard globally"] });
        Assert.False(glossary.KnowsIn(project.Id, "Term", ["heard globally"]));
        var meeting = store.Begin(project.Id);
        Assert.True(store.TryGroupOf(meeting.Id, out var scope));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.LearnIn(scope, "Term", ["heard in A"]));
        Assert.Equal(GlossaryWriteResult.Saved, glossary.LearnIn(scope, "Correct already", []));
        Directory.CreateDirectory(Path.ChangeExtension(file, ".projects.json") + ".tmp");
        Assert.Equal(GlossaryWriteResult.Failed, glossary.LearnIn(scope, "Term", ["unsaved alias"]));
        Assert.Equal(GlossaryWriteResult.InvalidProject, glossary.LearnIn("deleted", "Rejected", []));
        var reopened = new Glossary(file, store.HasGroup);
        Assert.Equal(new[] { "heard globally" }, Assert.Single(reopened.Terms).Misheard);
        Assert.True(reopened.KnowsIn(scope, "Term", ["heard in A"]));
        Assert.False(reopened.KnowsIn(scope, "Term", ["unsaved alias"]));
        Assert.True(reopened.KnowsIn(scope, "Correct already", []));
        Assert.False(reopened.KnowsIn(null, "Correct already", []));
        Assert.False(store.TryGroupOf("missing", out _));
    }

    [Fact]
    public void FailedImportAndTemplateWritesKeepOriginalDataAndCache()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file);
        glossary.Save(new() { Text = "Original", Misheard = ["old alias"], Group = "legacy" });
        Assert.True(glossary.SetTemplates("legacy", ["weekly"]));
        Assert.Equal("Original", glossary.FixWithDetails("old alias", "weekly").Text);
        var changes = 0;
        glossary.Changed += () => changes++;
        Directory.CreateDirectory(file + ".tmp");
        Assert.Throws<IOException>(() => glossary.Import("Original\tnew alias\nNew term"));
        Directory.CreateDirectory(Path.Combine(root, "glossary-groups.json.tmp"));
        Assert.False(glossary.SetTemplates("legacy", ["other"]));
        Assert.Equal(0, changes);
        Assert.Equal("new alias", glossary.FixWithDetails("new alias", "weekly").Text);
        Assert.Equal("Original", glossary.FixWithDetails("old alias", "weekly").Text);
        Assert.Equal("old alias", glossary.FixWithDetails("old alias", "other").Text);
        foreach (var version in new[] { glossary, new Glossary(file) })
        {
            Assert.Equal(new[] { "old alias" }, Assert.Single(version.Terms).Misheard);
            Assert.Equal(new[] { "weekly" }, version.TemplatesOf("legacy"));
        }
    }

    [Fact]
    public void LegacyCaseVariantsCanBeEditedWithoutAllowingNewConflicts()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file);
        var upper = new GlossaryTerm { Text = "API" };
        var lower = new GlossaryTerm { Text = "api" };
        glossary.Save(upper);
        glossary.Save(lower);
        var update = upper.Clone();
        update.Note = "keep the original spelling";
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn(null, update, upper));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.SaveIn(null, new() { Text = "Api" }));
        var renamed = lower.Clone();
        renamed.Text = "Api";
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.SaveIn(null, renamed, lower));
        var reopened = new Glossary(file);
        Assert.Equal(("API", update.Note), reopened.Terms.Where(t => t.Id == upper.Id).Select(t => (t.Text, t.Note)).Single());
        Assert.Equal("api", reopened.Terms.Single(t => t.Id == lower.Id).Text);
    }

    [Fact]
    public void FailedWritesAndStaleEditsDoNotReplaceExistingTerms()
    {
        var file = Path.Combine(root, "glossary.json");
        var glossary = new Glossary(file, _ => true);
        var term = new GlossaryTerm { Text = "Term", Misheard = ["old"] };
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", term));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.SaveIn("p", new() { Text = "term" }));
        var stale = term.Clone();
        term.Note = "updated";
        Assert.Equal(GlossaryWriteResult.Saved, glossary.SaveIn("p", term, stale));
        Assert.Equal(GlossaryWriteResult.Conflict, glossary.SaveIn("p", stale, stale));
        Directory.CreateDirectory(Path.ChangeExtension(file, ".projects.json") + ".tmp");
        Assert.Equal(GlossaryWriteResult.Failed, glossary.DeleteIn("p", term));
        Assert.Equal(GlossaryWriteResult.Failed, glossary.SaveIn("p", new() { Text = "Unsaved" }));
        Assert.Equal("updated", Assert.Single(glossary.TermsIn("p")).Note);
        Assert.Equal("updated", Assert.Single(new Glossary(file, _ => true).TermsIn("p")).Note);
    }
}
