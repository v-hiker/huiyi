using System.Text.Json;

namespace HuiYi;

/// A term the AI's notes picked out of past meetings that the glossary does not have yet: the
/// spelling, what the transcript wrote instead, and in how many meetings it came up.
public sealed record GlossaryCandidate(string Name, string Note, IReadOnlyList<string> Heard, int Meetings);

/// Gathers glossary candidates after the fact, so the user confirms a whole batch in one go instead
/// of adding words one by one from each meeting. Reads only what the notes already hold (their
/// 名词 cards); nothing is sent anywhere.
public static class GlossaryCandidates
{
    /// New terms across `sessions`, corrected spellings first, then the most often met. Terms the
    /// glossary already knows (with all their misheard spellings) and those the user dismissed are left out.
    public static List<GlossaryCandidate> Collect(IEnumerable<Session> sessions, Glossary glossary, IReadOnlySet<string> dismissed)
    {
        var known = glossary.Terms.Select(t => t.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var terms = from session in sessions
                    from term in session.Notes?.Terms ?? []
                    let name = term.Name.Trim()
                    where name.Length > 0 && !dismissed.Contains(name)
                    select new TermReviewCandidate(name, term.Note.Trim(), term.Heard.Select(h => h.Trim())
                        .Where(h => h.Length > 0 && h != name).ToList(), null, [GlossaryReview.Source(session.Id, null, name)]);
        return terms.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            // The legacy collector keeps case variants in heard spellings; review rows deduplicate them.
            .Select(group => GlossaryReview.Aggregate(group, StringComparer.Ordinal))
            .Where(c => c.Heard.Count > 0 ? !glossary.Knows(c.Name, c.Heard) : !known.Contains(c.Name))
            .Select(c => new GlossaryCandidate(c.Name, c.Note, c.Heard, c.Sources.Count))
            .OrderByDescending(c => c.Heard.Count > 0).ThenByDescending(c => c.Meetings).ThenBy(c => c.Name, StringComparer.CurrentCulture)
            .ToList();
    }
}

/// Candidates the user said no to, kept beside the glossary so they are not offered again.
public sealed class GlossaryDismissed
{
    private readonly object gate = new();
    private readonly string path;
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

    public GlossaryDismissed(string? path = null)
    {
        this.path = path ?? Path.Combine(Paths.Roaming, "glossary-dismissed.json");
        try
        {
            if (File.Exists(this.path))
                foreach (var n in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(this.path), Json.Options) ?? [])
                    names.Add(n);
        }
        catch (Exception e) { Log.Debug($"glossary: dismissed list unreadable ({e.GetType().Name})"); }
    }

    public IReadOnlySet<string> Names { get { lock (gate) return names.ToHashSet(StringComparer.OrdinalIgnoreCase); } }

    public void Add(IEnumerable<string> dismissed)
    {
        lock (gate)
        {
            foreach (var n in dismissed) names.Add(n);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(names.Order().ToList(), Json.Options));
                File.Move(tmp, path, true);
            }
            catch (Exception e) { Log.Debug($"glossary: can't save dismissed list ({e.GetType().Name})"); }
        }
    }
}

public sealed record CandidateSource(string Session, string? Project, string Name);
public sealed record CandidateTermLink(string? Project, string TermId);
public sealed record ReviewSource(CandidateSource Key, string? Template, IReadOnlyList<string> Heard);
public sealed record TermReviewCandidate(string Name, string Note, IReadOnlyList<string> Heard, string? Project,
    IReadOnlyList<CandidateSource> Sources);

/// What a review row is: a word the glossary lacks, or one it has (perhaps only partly), or one that
/// could be an entry already there. Only New and NewMisheard are additions; nothing is written until
/// the user confirms a row.
public enum TermReviewStatus
{
    /// A spelling the glossary's effective view does not have.
    New,
    /// The glossary has it with every spelling the notes wrote; shown folded, never counted.
    Known,
    /// The glossary has the spelling but lacks some of these misheard ones: append to that entry.
    NewMisheard,
    /// A spelling close to an entry already there (an alias, a separator variant, a look-alike name):
    /// offered as a comparison only, never preselected.
    Similar,
    /// The same spelling sits in the target library in a state that must not be written over (disabled,
    /// or limited to other notes templates): the user opens that entry instead.
    Conflict,
}

public enum TermSimilarity
{
    /// The name is already one of that entry's misheard spellings.
    Alias,
    /// The same word written with different separators or case ("CI/CD" and "CICD").
    Variant,
    /// A name that only sounds or looks close ("云孝" for "云效").
    Name,
    /// The same spelling exists but is disabled.
    Disabled,
    /// The same spelling exists as a global entry its group's notes templates exclude here.
    TemplateLimited,
    Ambiguous,
}

public sealed record SimilarTerm(string? Project, string TermId, string Text, TermSimilarity Why)
{
    public CandidateTermLink Link => new(Project, TermId);
}

/// One review row, resolved against the effective glossary for its meeting: where its difference
/// belongs, what it would add, and what it resembles. `TargetTerm` is the entry as stored (not the
/// trimmed effective view), so saving appends to the original instead of overwriting it.
public sealed record TermReviewItem(TermReviewCandidate Candidate, TermReviewStatus Status, CandidateTermLink? Target,
    GlossaryTerm? TargetTerm, IReadOnlyList<SimilarTerm> Similar, string? Template)
{
    /// The library this row would write to: its target's (which may be global), else the meeting group's.
    public string? Project => Target != null ? Target.Project : Candidate.Project;

    /// Only the two kinds of addition count as pending: what is already there is folded, what is only
    /// similar is a comparison.
    public bool Pending => Status is TermReviewStatus.New or TermReviewStatus.NewMisheard;

    public bool Manual { get; init; }
    public IReadOnlyList<ReviewSource> Inputs { get; init; } = [];
    public IReadOnlyList<string> Additions { get; init; } = Candidate.Heard;

    /// A global entry answers for every meeting, so its changes need to say so.
    public bool GlobalImpact => Project == null;
}

/// Local review history, separate from both the notes and the synchronized glossary. Keeps the
/// associations the user made (a word already saved, or only linked to an entry), the words they
/// ignored, and decides for each candidate what it is against the effective glossary.
public sealed class GlossaryReview
{
    private readonly object gate = new();
    private readonly string path;
    private ReviewState state = new();
    private bool unreadable;
    public event Action? Changed;

    private sealed record Association(CandidateSource Source, CandidateTermLink Target, string? Fingerprint = null);

    /// The words the user said no to. A fingerprint of the misheard spellings offered then: the same
    /// difference stays quiet, a new one asks again.
    private sealed record Ignore(CandidateSource Source, string Fingerprint);

    /// Preserve older name-only dismissals alongside the new spelling-specific rules.
    private sealed record ReviewState
    {
        public List<Association> Links { get; init; } = [];
        public List<CandidateSource> Dismissed { get; init; } = [];
        public List<Ignore> Ignored { get; init; } = [];
    }

    public GlossaryReview(string? path = null)
    {
        this.path = Path.GetFullPath(path ?? Path.Combine(Paths.Roaming, "glossary-review.json"));
        try
        {
            if (File.Exists(this.path) && JsonSerializer.Deserialize<ReviewState>(File.ReadAllText(this.path), Json.Options) is { } saved)
                state = new()
                {
                    Links = saved.Links ?? [],
                    Dismissed = saved.Dismissed ?? [],
                    Ignored = saved.Ignored ?? [],
                };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            unreadable = true;
            Log.Debug($"glossary: review unreadable ({e.GetType().Name})");
        }
    }

    /// Stored association, even if its target is no longer effective in the source meeting.
    public (CandidateTermLink Link, GlossaryTerm Term)? Linked(CandidateSource source, Glossary glossary)
    {
        CandidateTermLink? link;
        lock (gate) link = state.Links.Find(a => a.Source == source)?.Target;
        return link != null && glossary.Original(link.Project, link.TermId) is { } term
            ? (link, term) : null;
    }

    /// Records where a word now lives. `accepted` are the misheard spellings the user saw when they
    /// accepted it: those stay quiet, a spelling not in that set asks again. Null is a link written
    /// without spellings (an older version), which covers whatever the row was made with.
    public bool Record(IEnumerable<CandidateSource> sources, CandidateTermLink link, IReadOnlyList<string>? accepted = null) =>
        Record(sources.Select(key => new Association(key, link, accepted == null ? null : Fingerprint(accepted))));

    public bool Record(TermReviewItem item, CandidateTermLink link) => Record(item.Inputs.Count == 0
        ? item.Candidate.Sources.Select(key => new Association(key, link, Fingerprint(item.Candidate.Heard)))
        : item.Inputs.Select(source => new Association(source.Key, link, Fingerprint(source.Heard))));

    private bool Record(IEnumerable<Association> associations)
    {
        var updates = associations.DistinctBy(a => a.Source).ToList();
        if (updates.Count == 0) return true;
        lock (gate)
        {
            var keys = updates.Select(a => a.Source).ToHashSet();
            if (!Write(state with { Links = [.. state.Links.Where(a => !keys.Contains(a.Source)), .. updates] })) return false;
        }
        Changed?.Invoke();
        return true;
    }

    public bool Retarget(CandidateTermLink from, CandidateTermLink to)
    {
        List<Association> next;
        lock (gate)
        {
            if (!state.Links.Any(a => a.Target == from)) return true;
            next = state.Links.Select(a => a.Target == from ? a with { Target = to } : a).ToList();
            if (!Write(state with { Links = next })) return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// Ignores the difference each row shows now; a later, larger difference asks again.
    public bool Dismiss(IEnumerable<TermReviewItem> items) => Dismiss(items.Select(i => i.Candidate));

    public bool Dismiss(IEnumerable<TermReviewCandidate> candidates)
    {
        List<Ignore> next;
        lock (gate)
        {
            var rules = state.Ignored.ToList();
            foreach (var c in candidates)
            {
                var rule = new Ignore(Source("", c.Project, c.Name), Fingerprint(c.Heard));
                if (!rules.Contains(rule)) rules.Add(rule);
            }
            next = rules;
            if (!Write(state with { Ignored = next })) return false;
        }
        Changed?.Invoke();
        return true;
    }

    /// The rows a meeting's card, 整理术语 and 从会议里找词 all show. `includeKnown` also lists what the
    /// glossary already has, folded away from the pending rows.
    public List<TermReviewItem> Collect(IEnumerable<Session> sessions, Func<Session, GlossaryContext> contextFor,
        Glossary glossary, IReadOnlySet<string> legacyDismissed, bool includeKnown = false, bool includeComparisons = false)
    {
        var views = new Dictionary<(string?, string?), GlossaryScopeView>();
        GlossaryScopeView View(GlossaryContext c)
        {
            if (!views.TryGetValue((c.Template, c.Project), out var view)) views[(c.Template, c.Project)] = view = glossary.ScopeView(c.Template, c.Project);
            return view;
        }
        var items = new List<TermReviewItem>();
        foreach (var session in sessions)
        {
            var context = contextFor(session);
            foreach (var term in ReviewTerms(session.Notes))
            {
                if (string.IsNullOrWhiteSpace(term.Name)) continue;
                var name = term.Name.Trim();
                if (context.Project == null && legacyDismissed.Contains(name)) continue;
                // The batch lists only what would be added; a meeting's own sheet also shows what is
                // already there, what is blocked, and what only resembles an entry.
                if (Resolve(session.Id, term, context, glossary, View(context)) is { } item && (includeKnown || item.Pending || (includeComparisons && item.Status != TermReviewStatus.Known)))
                    items.Add(item);
            }
        }
        return Aggregate(items);
    }

    public static IEnumerable<NoteTerm> ReviewTerms(MeetingNotes? notes) => (notes?.Terms ?? [])
        .Where(t => !string.IsNullOrWhiteSpace(t.Name)).GroupBy(t => t.Name.Trim(), StringComparer.OrdinalIgnoreCase)
        .Select(group => new NoteTerm
        {
            Name = group.Key,
            Note = group.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Note))?.Note ?? "",
            Heard = group.SelectMany(t => t.Heard).ToList(),
        });

    /// Collect just the candidates when the resolution details are not needed.
    public List<TermReviewCandidate> CollectCandidates(IEnumerable<Session> sessions, Func<Session, GlossaryContext> contextFor,
        Glossary glossary, IReadOnlySet<string> legacyDismissed, bool includeKnown = false) =>
        Collect(sessions, contextFor, glossary, legacyDismissed, includeKnown).Select(i => i.Candidate).ToList();

    /// One note term against the effective glossary: the same answer the batch gives, so a card opened
    /// on an old meeting shows what is still missing there. Null when the user already ignored this difference.
    public TermReviewItem? Resolve(string sessionId, NoteTerm term, GlossaryContext context, Glossary glossary,
        GlossaryScopeView? view = null, bool respectIgnored = true, bool useAssociation = true)
    {
        var name = term.Name.Trim();
        if (name.Length == 0) return null;
        var heard = term.Heard.Select(h => h.Trim()).Where(h => h.Length > 0 && !Glossary.SameText(h, name))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var key = Source(sessionId, context.Project, name);
        if (respectIgnored && Ignored(key, heard)) return null;

        TermReviewItem Item(TermReviewStatus status, CandidateTermLink? target, GlossaryTerm? original,
            IReadOnlyList<SimilarTerm> similar, IReadOnlyList<string>? additions = null) => new(
            new TermReviewCandidate(name, term.Note.Trim(), heard, context.Project, [key]),
            status, target, original, similar, context.Template)
            { Inputs = [new(key, context.Template, heard)], Additions = additions ?? heard };

        view ??= glossary.ScopeView(context.Template, context.Project);
        var same = view.Terms.Where(t => Glossary.SameText(t.Term.Text, name)).ToList();
        if (same.Count > 1)
            return Item(TermReviewStatus.Conflict, null, null,
                same.Select(t => new SimilarTerm(t.Project, t.Term.Id, t.Term.Text, TermSimilarity.Ambiguous)).ToList());

        var association = useAssociation ? AssociationFor(key) : null;
        var linked = association == null ? null : view.Terms.FirstOrDefault(t =>
            t.Term.Id == association.Target.TermId && t.Project == association.Target.Project);
        // A project same-name hit takes precedence over an older global association.
        if (same.FirstOrDefault() is { Project: not null } && linked?.Project == null) linked = null;
        if ((linked ?? same.FirstOrDefault()) is { } match)
        {
            var target = new CandidateTermLink(match.Project, match.Term.Id);
            var missing = heard.Where(h => !Glossary.SameText(h, match.Term.Text) &&
                !match.Term.Misheard.Contains(h, StringComparer.OrdinalIgnoreCase)).ToList();
            var taken = Claims(glossary, view, match.Project, missing, target);
            if (taken.Count > 0) return Item(TermReviewStatus.Conflict, target, null, taken, missing);
            if (linked != null)
                missing = association!.Fingerprint == null ? [] : missing.Except(Parts(association.Fingerprint), StringComparer.OrdinalIgnoreCase).ToList();
            var original = glossary.Original(match.Project, match.Term.Id);
            return missing.Count == 0 ? Item(TermReviewStatus.Known, target, original, [], [])
                : Item(TermReviewStatus.NewMisheard, target, original, [], missing);
        }

        if ((Blocked(context, name, glossary) ?? (context.Project == null ? null : Blocked(context with { Project = null }, name, glossary))) is { } blocked)
            return Item(TermReviewStatus.Conflict, null, null, [blocked]);

        var similar = view.Terms.Select(t => (Entry: t, Why: Why(t.Term, name)))
            .Where(x => x.Why != null)
            .Select(x => new SimilarTerm(x.Entry.Project, x.Entry.Term.Id, x.Entry.Term.Text, x.Why!.Value))
            .Distinct().OrderBy(s => s.Why).ThenBy(s => s.Text, StringComparer.CurrentCulture).Take(3).ToList();
        // A spelling another entry of the same library already answers to: adding it here would make the
        // corrector pick either, so the user merges or renames instead.
        var claimed = Claims(glossary, view, context.Project, heard, null);
        if (claimed.Count > 0) return Item(TermReviewStatus.Conflict, null, null, [.. claimed, .. similar]);
        return similar.Count > 0
            ? Item(TermReviewStatus.Similar, null, null, similar)
            : Item(TermReviewStatus.New, null, null, []);
    }

    /// Both the raw target library and the meeting's effective view can reserve a spelling.
    internal static List<SimilarTerm> Claims(Glossary glossary, GlossaryScopeView view, string? project,
        IEnumerable<string> spellings, CandidateTermLink? except) => spellings.SelectMany(h =>
            glossary.Claimants(project, h, except?.Project == project ? except?.TermId : null)
                .Select(c => new SimilarTerm(project, c.Id, c.Text, TermSimilarity.Alias))
                .Concat(view.Terms.Where(t => (t.Project != except?.Project || t.Term.Id != except?.TermId) &&
                    (Glossary.SameText(t.Term.Text, h) || t.Term.Misheard.Contains(h, StringComparer.OrdinalIgnoreCase)))
                    .Select(t => new SimilarTerm(t.Project, t.Term.Id, t.Term.Text, TermSimilarity.Alias))))
            .Distinct().ToList();

    public List<TermReviewItem> Recheck(TermReviewItem item, Glossary glossary) => Aggregate(item.Inputs.Select(source =>
        Resolve(source.Key.Session, new NoteTerm { Name = item.Candidate.Name, Note = item.Candidate.Note, Heard = [.. source.Heard] },
            new(source.Template, source.Key.Project), glossary, respectIgnored: false, useAssociation: !item.Manual))
        .OfType<TermReviewItem>().Select(fresh => item.Manual ? fresh with { Manual = true } : fresh));

    private Association? AssociationFor(CandidateSource key)
    {
        lock (gate) return state.Links.FirstOrDefault(a => a.Source == key);
    }

    /// The same spelling, present in the target library but not in the effective view.
    private static SimilarTerm? Blocked(GlossaryContext context, string name, Glossary glossary)
    {
        var entry = glossary.TermsIn(context.Project).FirstOrDefault(t => Glossary.SameText(t.Text, name));
        if (entry == null) return null;
        if (!entry.Enabled) return new(context.Project, entry.Id, entry.Text, TermSimilarity.Disabled);
        return context.Project == null && !glossary.LegacyTermApplies(entry, context.Template)
            ? new(null, entry.Id, entry.Text, TermSimilarity.TemplateLimited)
            : null;
    }

    /// Why `name` resembles an entry: an alias it already has, the same word with other separators, or
    /// a name that only sounds or looks close. Short words never match loosely.
    private static TermSimilarity? Why(GlossaryTerm term, string name)
    {
        if (term.Text.Length == 0 || Glossary.SameText(term.Text, name)) return null;
        if (term.Misheard.Contains(name, StringComparer.OrdinalIgnoreCase)) return TermSimilarity.Alias;
        if (SeparatorVariant(term.Text, name)) return TermSimilarity.Variant;
        if (NearName(term.Text, name)) return TermSimilarity.Name;
        return null;
    }

    /// "CI/CD", "ci-cd" and "CICD" are one word written differently. Two letters are too broad to say so.
    internal static bool SeparatorVariant(string a, string b)
    {
        static string Fold(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var fa = Fold(a);
        return fa.Length >= 3 && fa.All(Pinyin.IsHan) == false && fa == Fold(b) && !Glossary.SameText(a, b);
    }

    /// A person's name one character off, or a Latin name one letter off: a comparison only.
    internal static bool NearName(string term, string name)
    {
        if (Glossary.SameText(term, name)) return false;
        if (term.Length != name.Length || term.Length < 2) return false;
        var han = term.All(Pinyin.IsHan) && name.All(Pinyin.IsHan);
        if (han)
        {
            // Two-character names must sound fully alike: at that length one differing syllable is a
            // different name far more often than a mishearing.
            int near = 0, alike = 0;
            for (var i = 0; i < term.Length; i++)
            {
                var a = Pinyin.Of(term[i]);
                var b = Pinyin.Of(name[i]);
                if (a.Length == 0 || b.Length == 0) return false;
                if (Pinyin.Alike(a, b, loose: true)) { alike++; continue; }
                if (Pinyin.Near(a, b) && ++near <= 1) continue;
                return false;
            }
            return alike >= 1 && (term.Length == 2 ? near == 0 : near <= 1);
        }
        // Latin names ("Alicia" / "Alicie"): one letter apart, and never for the three-letter words that
        // would match half the acronyms in a meeting.
        if (term.Length < 4 || !TermFixer.IsLatin(term) || !TermFixer.IsLatin(name)) return false;
        var different = 0;
        for (var i = 0; i < term.Length; i++)
            if (char.ToLowerInvariant(term[i]) != char.ToLowerInvariant(name[i]) && ++different > 1) return false;
        return different == 1;
    }

    internal static List<TermReviewItem> Aggregate(IEnumerable<TermReviewItem> items) => items
        .GroupBy(i => (i.Candidate.Project, i.Candidate.Name.ToUpperInvariant(), i.Status, i.Target,
            Matches: string.Join(";", i.Similar.Select(s => (s.Project ?? "") + ":" + s.TermId + ":" + s.Why).Order(StringComparer.Ordinal))))
        .Select(group =>
        {
            var first = group.First();
            var inputs = group.SelectMany(i => i.Inputs).GroupBy(i => (i.Key, i.Template))
                .Select(g => new ReviewSource(g.Key.Key, g.Key.Template, g.SelectMany(i => i.Heard)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList())).ToList();
            var candidate = Aggregate(group.Select(i => i.Candidate), StringComparer.OrdinalIgnoreCase);
            return first with { Candidate = candidate, Inputs = inputs,
                Additions = group.SelectMany(i => i.Additions).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
        })
        .OrderBy(i => i.Status switch
        {
            TermReviewStatus.NewMisheard => 0,
            TermReviewStatus.New => 1,
            TermReviewStatus.Conflict => 2,
            TermReviewStatus.Similar => 3,
            _ => 4,
        })
        .ThenByDescending(i => i.Additions.Count)
        .ThenByDescending(i => i.Candidate.Sources.Count)
        .ThenBy(i => i.Candidate.Name, StringComparer.CurrentCulture)
        .ToList();

    internal static TermReviewCandidate Aggregate(IEnumerable<TermReviewCandidate> group, StringComparer spellingComparer)
    {
        var rows = group.ToList();
        return new(rows[0].Name,
            rows.Select(c => c.Note).FirstOrDefault(note => note.Length > 0) ?? "",
            rows.SelectMany(c => c.Heard).Distinct(spellingComparer).ToList(),
            rows[0].Project, rows.SelectMany(c => c.Sources).Distinct().ToList());
    }

    public static GlossaryTerm? Known(NoteTerm term, GlossaryContext context, Glossary glossary) => glossary.TermsIn(context.Project)
        .FirstOrDefault(t => (context.Project != null ? t.Enabled : glossary.LegacyTermApplies(t, context.Template)) &&
            Glossary.SameText(t.Text, term.Name.Trim()) && term.Heard.All(h => string.IsNullOrWhiteSpace(h) ||
                Glossary.SameText(h.Trim(), t.Text) || t.Misheard.Contains(h.Trim(), StringComparer.OrdinalIgnoreCase)));

    public static CandidateSource Source(string session, string? project, string name) => new(session, project, name.Trim().ToUpperInvariant());

    private bool Ignored(CandidateSource key, IReadOnlyList<string> heard)
    {
        lock (gate)
        {
            var now = Parts(heard);
            // An older dismissal (a name only) still covers everything that name shows.
            if (state.Dismissed.Any(d => Covers(d, key))) return true;
            return state.Ignored.Any(i => Covers(i.Source, key) &&
                now.All(part => Parts(i.Fingerprint).Contains(part)));
        }
    }

    private static bool Covers(CandidateSource rule, CandidateSource key) =>
        Glossary.SameText(rule.Name, key.Name) && rule.Project == key.Project &&
        (rule.Session.Length == 0 || rule.Session == key.Session);

    private static string Fingerprint(IEnumerable<string> heard) => string.Join('|', Parts(heard));

    private static string[] Parts(IEnumerable<string> heard) => heard.Select(h => h.Trim().ToUpperInvariant())
        .Where(h => h.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    private static string[] Parts(string fingerprint) => fingerprint.Length == 0 ? []
        : fingerprint.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private bool Write(ReviewState next)
    {
        lock (gate)
        {
            if (unreadable) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json.Options));
                File.Move(tmp, path, true);
                state = next;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"glossary: review write failed ({e.GetType().Name})");
                return false;
            }
        }
    }
}
