namespace HuiYi;

public enum ReviewAction { Create, Append, LinkOnly }

public sealed record ReviewChoice(ReviewAction Action, string? Project = null, CandidateTermLink? Target = null,
    GlossaryTerm? Observed = null);

public enum ReviewSaveStatus { Saved, Linked, TermSavedLinkFailed, NeedsConfirmation, Conflict, Empty, InvalidProject, Failed }

public sealed record ReviewSaveResult(ReviewSaveStatus Status, TermReviewItem? Fresh = null, string? Project = null,
    string? TermId = null, IReadOnlyList<TermReviewItem>? Refreshed = null);

public static class GlossaryReviewSave
{
    /// The loader returns the current notes and context for each original source. Transcript corrections
    /// supply their typed input instead of reading it from the notes, but still check the live context.
    public static ReviewSaveResult Apply(Glossary glossary, GlossaryReview review, TermReviewItem item,
        ReviewChoice choice, string text, IEnumerable<string> misheard, string note = "",
        Func<ReviewSource, (GlossaryContext Context, NoteTerm Term)?>? load = null, bool retryLink = false)
    {
        if (ChangedSinceShown(glossary, review, item, load, retryLink && choice.Action == ReviewAction.LinkOnly) is { } changed) return changed;

        var contexts = item.Inputs.Select(source => new GlossaryContext(source.Template, source.Key.Project)).Distinct().ToList();
        if (contexts.Count == 0) contexts.Add(new(item.Template, item.Candidate.Project));
        if (choice.Action == ReviewAction.LinkOnly)
        {
            if (choice.Target is not { } link || contexts.Any(context => !glossary.ScopeView(context.Template, context.Project).Terms
                .Any(t => t.Term.Id == link.TermId && t.Project == link.Project &&
                    (choice.Observed == null || Glossary.SameText(t.Term.Text, choice.Observed.Text)))))
                return new(ReviewSaveStatus.Conflict);
            return Record(review, item, link, wrote: false);
        }

        if (choice.Action == ReviewAction.Append)
        {
            if (choice.Target is not { } target || choice.Observed is not { } original || original.Id != target.TermId)
                return new(ReviewSaveStatus.Conflict);
            var additions = item.Status == TermReviewStatus.Similar ? misheard : item.Additions;
            var extra = Clean(additions, original.Text).Except(original.Misheard, StringComparer.OrdinalIgnoreCase).ToList();
            if (extra.Count == 0) return new(ReviewSaveStatus.Empty);
            var draft = original.Clone();
            draft.Misheard.AddRange(extra);
            var written = glossary.SaveReview(target.Project, draft, original, contexts);
            return written == GlossaryWriteResult.Saved ? Record(review, item, target, wrote: true) : Wrote(written);
        }

        text = text.Trim();
        if (text.Length == 0) return new(ReviewSaveStatus.Empty);
        var project = choice.Project;
        if (item.Status is not (TermReviewStatus.New or TermReviewStatus.Similar or TermReviewStatus.Conflict))
            return new(ReviewSaveStatus.Conflict);
        if (Glossary.SameText(text, item.Candidate.Name) && item.Similar.Any(s => s.Why is
                TermSimilarity.Disabled or TermSimilarity.TemplateLimited or TermSimilarity.Ambiguous))
            return new(ReviewSaveStatus.Conflict);
        var entry = new GlossaryTerm { Text = text, Misheard = Clean(misheard, text), Note = note.Trim() };
        var created = glossary.SaveReview(project, entry, null, contexts);
        return created == GlossaryWriteResult.Saved ? Record(review, item, new(project, entry.Id), wrote: true) : Wrote(created);
    }

    public static ReviewSaveResult? ChangedSinceShown(Glossary glossary, GlossaryReview review, TermReviewItem item,
        Func<ReviewSource, (GlossaryContext Context, NoteTerm Term)?>? load, bool retryLink = false)
    {
        var (items, changed) = Refresh(glossary, review, item, load);
        return changed || !retryLink && (items.Count != 1 || !Equivalent(item, items[0]))
            ? new(ReviewSaveStatus.NeedsConfirmation, items.FirstOrDefault(), Refreshed: items) : null;
    }

    private static (IReadOnlyList<TermReviewItem> Items, bool Changed) Refresh(Glossary glossary, GlossaryReview review,
        TermReviewItem item, Func<ReviewSource, (GlossaryContext Context, NoteTerm Term)?>? load)
    {
        if (load == null) return (item.Inputs.Count == 0 ? [item] : review.Recheck(item, glossary), false);
        var items = new List<TermReviewItem>();
        var changed = false;
        foreach (var source in item.Inputs)
        {
            if (load(source) is not { } current) { changed = true; continue; }
            if (current.Context != new GlossaryContext(source.Template, source.Key.Project) ||
                !SameSet(source.Heard, Clean(current.Term.Heard, current.Term.Name)) ||
                !Glossary.SameText(source.Key.Name, current.Term.Name.Trim())) changed = true;
            if (review.Resolve(source.Key.Session, current.Term, current.Context, glossary,
                    respectIgnored: !item.Manual, useAssociation: !item.Manual) is { } fresh)
                items.Add(item.Manual ? fresh with { Manual = true } : fresh);
        }
        return (GlossaryReview.Aggregate(items), changed);
    }

    private static bool Equivalent(TermReviewItem shown, TermReviewItem latest) =>
        shown.Status == latest.Status && shown.Target == latest.Target && SameSet(shown.Additions, latest.Additions) &&
        (shown.Manual || shown.Candidate.Note == latest.Candidate.Note) &&
        shown.Similar.ToHashSet().SetEquals(latest.Similar) &&
        (shown.TargetTerm == null ? latest.TargetTerm == null
            : latest.TargetTerm != null && Glossary.SameEntry(shown.TargetTerm, latest.TargetTerm));

    private static bool SameSet(IEnumerable<string> left, IEnumerable<string> right) =>
        left.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(right);

    private static List<string> Clean(IEnumerable<string> spellings, string text) => spellings.Select(m => m.Trim())
        .Where(m => m.Length > 0 && !Glossary.SameText(m, text)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static ReviewSaveResult Record(GlossaryReview review, TermReviewItem item, CandidateTermLink link, bool wrote) =>
        new(item.Manual || review.Record(item, link) ? wrote ? ReviewSaveStatus.Saved : ReviewSaveStatus.Linked
            : wrote ? ReviewSaveStatus.TermSavedLinkFailed : ReviewSaveStatus.Failed,
            Project: link.Project, TermId: link.TermId);

    private static ReviewSaveResult Wrote(GlossaryWriteResult result) => new(result switch
    {
        GlossaryWriteResult.Conflict => ReviewSaveStatus.Conflict,
        GlossaryWriteResult.Empty => ReviewSaveStatus.Empty,
        GlossaryWriteResult.InvalidProject => ReviewSaveStatus.InvalidProject,
        _ => ReviewSaveStatus.Failed,
    });
}
