using System.Text.Json;

namespace HuiYi;

public readonly record struct GlossaryContext(string? Template, string? Project);

public enum GlossaryWriteResult { Saved, Empty, Conflict, InvalidProject, Failed, ConfirmationRequired, ProjectDisabled, GlobalDisabled, GlobalTemplateLimited, SourceRemovalFailed, GlobalSpellingConflict }

/// An effective entry, with its library (null: global), original group and template restriction.
public sealed record EffectiveTerm(GlossaryTerm Term, string? Project, string Group, bool TemplateLimited);

/// The terms a meeting uses and the global entries hidden by a project entry of the same spelling.
public sealed record GlossaryScopeView(IReadOnlyList<EffectiveTerm> Terms, IReadOnlyList<EffectiveTerm> Hidden);

public sealed partial class Glossary
{
    private readonly Func<string, bool>? projectExists;
    private Dictionary<string, List<GlossaryTerm>> projects = [];
    private bool projectsUnreadable;
    private string ProjectsPath => Path.ChangeExtension(path, ".projects.json");

    private string? ValidProject(string? id) => id != null && projectExists?.Invoke(id) == true ? id : null;

    private void LoadProjects()
    {
        try
        {
            if (File.Exists(ProjectsPath))
                projects = JsonSerializer.Deserialize<Dictionary<string, List<GlossaryTerm>>>(File.ReadAllText(ProjectsPath), Json.Options) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            projectsUnreadable = true;
            Log.Debug($"glossary: projects unreadable ({e.GetType().Name})");
        }
    }

    public IReadOnlyList<GlossaryTerm> TermsIn(string? project)
    {
        if (project == null) return Terms;
        if (ValidProject(project) == null) return [];
        lock (gate) return projects.TryGetValue(project, out var list) ? list.Select(t => t.Clone()).ToList() : [];
    }

    // Keep an unrelated global term even when one of its aliases is taken by the project.
    private List<GlossaryTerm> Effective(string? template, string? project) => MergeScopes(
        terms.Where(t => Active(t, template)),
        project != null && projects.TryGetValue(project, out var list) ? list : []);

    /// A snapshot of the effective terms and their origins; hidden entries are not update targets.
    public GlossaryScopeView ScopeView(string? template, string? project)
    {
        project = ValidProject(project);
        lock (gate)
        {
            var scoped = project != null && projects.TryGetValue(project, out var stored) ? stored : [];
            var view = new List<EffectiveTerm>();
            var hidden = new List<EffectiveTerm>();
            foreach (var (term, inProject, shadowed) in MergeEntries(terms.Where(t => Active(t, template)), scoped, includeHidden: true))
            {
                var entry = new EffectiveTerm(term, inProject ? project : null, term.Group, !inProject && IsTemplateLimited(term));
                (shadowed ? hidden : view).Add(entry);
            }
            return new(view, hidden);
        }
    }

    /// The full stored entry. Effective entries may have aliases trimmed and must not be written back.
    public GlossaryTerm? Original(string? project, string termId)
    {
        if (project != null && ValidProject(project) == null) return null;
        lock (gate) return WorkingList(project).Find(t => t.Id == termId)?.Clone();
    }

    /// All stored entries in the library that use the spelling as a name or a misheard spelling.
    public IReadOnlyList<GlossaryTerm> Claimants(string? project, string spelling, string? exceptId = null)
    {
        if (project != null && ValidProject(project) == null) return [];
        spelling = spelling.Trim();
        if (spelling.Length == 0) return [];
        lock (gate) return WorkingList(project)
            .Where(t => t.Id != exceptId && (SameText(t.Text, spelling) || t.Misheard.Contains(spelling, StringComparer.OrdinalIgnoreCase)))
            .Select(t => t.Clone()).ToList();
    }

    /// Review writes through the same observed-entry check as the editor. Validate the destination
    /// and the effective views while the write lock is held, so a concurrent sync cannot claim an alias
    /// between that check and the write.
    internal GlossaryWriteResult SaveReview(string? project, GlossaryTerm draft, GlossaryTerm? observed,
        IReadOnlyList<GlossaryContext> contexts)
    {
        var target = observed == null ? null : new CandidateTermLink(project, observed.Id);
        var additions = draft.Misheard.Where(h => observed == null || !observed.Misheard.Contains(h, StringComparer.OrdinalIgnoreCase));
        var spellings = observed == null ? additions.Prepend(draft.Text) : additions;
        return SaveInCore(project, draft, observed, prepare: observed == null, validate: () =>
            contexts.All(context =>
            {
                var view = ScopeView(context.Template, context.Project);
                if (target != null && !view.Terms.Any(entry => entry.Project == target.Project && entry.Term.Id == target.TermId)) return false;
                return GlossaryReview.Claims(this, view, project, spellings, target).Count == 0;
            }));
    }

    public static List<GlossaryTerm> MergeScopes(IEnumerable<GlossaryTerm> global, IEnumerable<GlossaryTerm> project) =>
        MergeEntries(global, project).Select(entry => entry.Term).ToList();

    private static IEnumerable<(GlossaryTerm Term, bool InProject, bool Hidden)> MergeEntries(
        IEnumerable<GlossaryTerm> global, IEnumerable<GlossaryTerm> project, bool includeHidden = false)
    {
        var scoped = project.Where(t => t.Enabled).ToList();
        var names = scoped.Select(t => t.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reserved = scoped.SelectMany(t => t.Misheard.Append(t.Text)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var term in scoped) yield return (term.Clone(), true, false);
        foreach (var term in global.Where(t => t.Enabled))
        {
            var hidden = names.Contains(term.Text);
            if (hidden && !includeHidden) continue;
            var clone = term.Clone();
            if (!hidden) clone.Misheard.RemoveAll(reserved.Contains);
            yield return (clone, false, hidden);
        }
    }

    public bool LegacyTermApplies(GlossaryTerm term, string? template)
    {
        lock (gate) return Active(term, template);
    }

    /// Whether this global entry is restricted to particular notes templates, regardless of Enabled.
    public bool TemplateRestricted(GlossaryTerm term)
    {
        lock (gate) return IsTemplateLimited(term);
    }

    private bool IsTemplateLimited(GlossaryTerm term) =>
        term.Group.Length > 0 && scopes.TryGetValue(term.Group, out var templates) && templates.Count > 0;

    public static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// A Windows editor writes an explicit scope. A new entry never replaces another by spelling.
    /// When editing, the observed entry guards against a concurrent save or sync.
    public GlossaryWriteResult SaveIn(string? project, GlossaryTerm draft, GlossaryTerm? observed = null) =>
        SaveInCore(project, draft, observed, prepare: true);

    private GlossaryWriteResult SaveInCore(string? project, GlossaryTerm draft, GlossaryTerm? observed, bool prepare, Func<bool>? validate = null)
    {
        if (project != null && ValidProject(project) == null) return GlossaryWriteResult.InvalidProject;
        var term = prepare ? PrepareTerm(draft, project) : draft.Clone();
        if (term.Text.Length == 0) return GlossaryWriteResult.Empty;
        lock (gate)
        {
            var list = WorkingList(project);
            var at = list.FindIndex(t => t.Id == term.Id);
            if (observed == null ? at >= 0 : at < 0 || !SameEntry(list[at], observed)) return GlossaryWriteResult.Conflict;
            // Legacy global files may already contain case variants; editing the existing spelling is safe.
            if ((at < 0 || list[at].Text != term.Text) && list.Any(t => t.Id != term.Id && SameText(t.Text, term.Text)))
                return GlossaryWriteResult.Conflict;
            if (validate != null && !validate()) return GlossaryWriteResult.Conflict;
            if (at >= 0) list[at] = term; else list.Add(term);
            if (!PersistList(project, list)) return GlossaryWriteResult.Failed;
        }
        Changed?.Invoke();
        return GlossaryWriteResult.Saved;
    }

    public GlossaryWriteResult LearnIn(string? project, string text, IEnumerable<string> misheard, string note = "")
    {
        if (project != null && ValidProject(project) == null) return GlossaryWriteResult.InvalidProject;
        text = text.Trim();
        if (text.Length == 0) return GlossaryWriteResult.Empty;
        var heard = misheard.Select(m => m.Trim()).Where(m => m.Length > 0 && !SameText(m, text)).ToList();
        lock (gate)
        {
            var list = WorkingList(project).Select(t => t.Clone()).ToList();
            var known = list.FirstOrDefault(t => t.Text == text) ?? list.FirstOrDefault(t => SameText(t.Text, text));
            if (known == null) list.Add(known = new GlossaryTerm { Text = text });
            foreach (var alias in heard)
                if (!known.Misheard.Contains(alias, StringComparer.OrdinalIgnoreCase)) known.Misheard.Add(alias);
            if (known.Note.Length == 0) known.Note = note.Trim();
            known.Enabled = true;
            foreach (var other in list.Where(t => t != known)) other.Misheard.RemoveAll(m => SameText(m, text));
            if (!PersistList(project, list)) return GlossaryWriteResult.Failed;
        }
        Changed?.Invoke();
        return GlossaryWriteResult.Saved;
    }

    public bool KnowsIn(string? project, string text, IEnumerable<string> misheard) =>
        TermsIn(project).Any(t => t.Enabled && SameText(t.Text, text.Trim()) &&
            misheard.All(m => SameText(m, text) || t.Misheard.Contains(m, StringComparer.OrdinalIgnoreCase)));

    public GlossaryWriteResult DeleteIn(string? project, GlossaryTerm observed)
    {
        if (project != null && ValidProject(project) == null) return GlossaryWriteResult.InvalidProject;
        lock (gate)
        {
            var list = WorkingList(project);
            if (list.RemoveAll(t => t.Id == observed.Id && SameEntry(t, observed)) == 0) return GlossaryWriteResult.Conflict;
            if (!PersistList(project, list)) return GlossaryWriteResult.Failed;
        }
        Changed?.Invoke();
        return GlossaryWriteResult.Saved;
    }

    public GlossaryWriteResult PromotionEligibility(GlossaryTerm source, GlossaryTerm? global)
    {
        lock (gate) return PromotionEligibilityCore(source, global);
    }

    private GlossaryWriteResult PromotionEligibilityCore(GlossaryTerm source, GlossaryTerm? global)
    {
        if (!source.Enabled) return GlossaryWriteResult.ProjectDisabled;
        if (global is { Enabled: false }) return GlossaryWriteResult.GlobalDisabled;
        if (global != null && IsTemplateLimited(global)) return GlossaryWriteResult.GlobalTemplateLimited;

        // Check only newly introduced spellings. A merge need not repair conflicts already in the target.
        var added = global == null ? source.Misheard.Prepend(source.Text)
            : source.Misheard.Except(global.Misheard.Prepend(global.Text), StringComparer.OrdinalIgnoreCase);
        var spellings = added.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (terms.Any(t => t.Id != global?.Id && (spellings.Contains(t.Text) || t.Misheard.Any(spellings.Contains))))
            return GlossaryWriteResult.GlobalSpellingConflict;
        return GlossaryWriteResult.Saved;
    }

    /// The exact source and destination entries at the point a move stopped after writing the destination.
    public sealed class PendingMove
    {
        internal readonly string? From, To;
        internal readonly GlossaryTerm Source, Target;

        internal PendingMove(string? from, string? to, GlossaryTerm source, GlossaryTerm target)
        {
            From = from;
            To = to;
            Source = source.Clone();
            Target = target.Clone();
        }
    }

    public (GlossaryWriteResult Result, string? TargetId) MoveTerm(string termId, string? fromProject, string? toProject,
        GlossaryTerm? observed = null, GlossaryTerm? draft = null, GlossaryTerm? confirmedTarget = null) =>
        MoveTerm(termId, fromProject, toProject, out _, observed, draft, confirmedTarget);

    /// Write the destination first. If removal fails, return the snapshots needed to retry only that step.
    public (GlossaryWriteResult Result, string? TargetId) MoveTerm(string termId, string? fromProject, string? toProject,
        out PendingMove? pending, GlossaryTerm? observed = null, GlossaryTerm? draft = null, GlossaryTerm? confirmedTarget = null)
    {
        pending = null;
        if ((fromProject != null && ValidProject(fromProject) == null) || (toProject != null && ValidProject(toProject) == null))
            return (GlossaryWriteResult.InvalidProject, null);
        GlossaryWriteResult result;
        string targetId;
        lock (gate)
        {
            var source = WorkingList(fromProject);
            var entry = source.FirstOrDefault(t => t.Id == termId);
            if (entry == null || observed != null && !SameEntry(entry, observed)) return (GlossaryWriteResult.Conflict, null);
            if (fromProject == toProject) return (GlossaryWriteResult.Saved, entry.Id);
            var moved = PrepareTerm(draft ?? entry, toProject);
            if (moved.Text.Length == 0) return (GlossaryWriteResult.Empty, null);
            moved.Id = entry.Id;
            moved.Group = "";
            var target = WorkingList(toProject);
            var matches = target.Where(t => SameText(t.Text, moved.Text)).ToList();
            if (matches.Count > 1) return (GlossaryWriteResult.Conflict, null);
            var existing = matches.FirstOrDefault();
            if (toProject == null)
            {
                var eligibility = PromotionEligibilityCore(moved, existing);
                if (eligibility != GlossaryWriteResult.Saved) return (eligibility, null);
                // A previous global copy of this project term may have a cloud deletion marker.
                if (existing == null) moved.Id = Guid.NewGuid().ToString("N")[..12];
            }
            if (existing != null && confirmedTarget == null) return (GlossaryWriteResult.ConfirmationRequired, null);
            if (confirmedTarget != null && (existing == null || !SameEntry(existing, confirmedTarget))) return (GlossaryWriteResult.Conflict, null);
            if (target.Any(t => t.Id == moved.Id && t != existing)) return (GlossaryWriteResult.Conflict, null);
            var written = moved;
            if (existing != null)
            {
                written = existing.Clone();
                written.Misheard = written.Misheard.Concat(moved.Misheard).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var translation in moved.Translations) written.Translations.TryAdd(translation.Key, translation.Value);
                if (written.Note.Length == 0) written.Note = moved.Note;
                target[target.IndexOf(existing)] = written;
            }
            else target.Add(written);
            if (!PersistList(toProject, target)) return (GlossaryWriteResult.Failed, null);
            targetId = written.Id;
            source.Remove(entry);
            result = PersistList(fromProject, source) ? GlossaryWriteResult.Saved : GlossaryWriteResult.SourceRemovalFailed;
            if (result == GlossaryWriteResult.SourceRemovalFailed) pending = new(fromProject, toProject, entry, written);
        }
        Changed?.Invoke();
        return (result, targetId);
    }

    /// Retry removal without writing the destination again or deleting a changed source entry.
    public GlossaryWriteResult FinishMove(PendingMove pending)
    {
        if ((pending.From != null && ValidProject(pending.From) == null) || (pending.To != null && ValidProject(pending.To) == null))
            return GlossaryWriteResult.InvalidProject;
        lock (gate)
        {
            var source = WorkingList(pending.From);
            var entry = source.Find(t => t.Id == pending.Source.Id && SameEntry(t, pending.Source));
            var target = WorkingList(pending.To).Find(t => t.Id == pending.Target.Id && SameEntry(t, pending.Target));
            if (entry == null || target == null) return GlossaryWriteResult.Conflict;
            if (pending.To == null && IsTemplateLimited(target)) return GlossaryWriteResult.GlobalTemplateLimited;
            source.Remove(entry);
            if (!PersistList(pending.From, source)) return GlossaryWriteResult.SourceRemovalFailed;
        }
        Changed?.Invoke();
        return GlossaryWriteResult.Saved;
    }

    public (GlossaryWriteResult Global, GlossaryWriteResult Project) Promote(string project, GlossaryTerm source,
        GlossaryTerm? observedGlobal, bool confirmed)
    {
        if (ValidProject(project) == null) return (GlossaryWriteResult.InvalidProject, GlossaryWriteResult.InvalidProject);
        if (!confirmed) return (GlossaryWriteResult.ConfirmationRequired, GlossaryWriteResult.ConfirmationRequired);
        var (result, _) = MoveTerm(source.Id, project, null, source, confirmedTarget: observedGlobal);
        if (result == GlossaryWriteResult.SourceRemovalFailed) return (GlossaryWriteResult.Saved, GlossaryWriteResult.Failed);
        if (result == GlossaryWriteResult.ConfirmationRequired) result = GlossaryWriteResult.Conflict;
        return (result, result);
    }

    private static GlossaryTerm PrepareTerm(GlossaryTerm draft, string? project)
    {
        var term = draft.Clone();
        term.Text = term.Text.Trim();
        term.Note = term.Note.Trim();
        term.Misheard = term.Misheard.Select(m => m.Trim()).Where(m => m.Length > 0 && !SameText(m, term.Text))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (project != null) term.Group = "";
        return term;
    }

    internal static bool SameEntry(GlossaryTerm current, GlossaryTerm observed) =>
        JsonSerializer.Serialize(current, Json.Options) == JsonSerializer.Serialize(observed, Json.Options);

    private List<GlossaryTerm> WorkingList(string? project) => project == null ? [.. terms]
        : projects.TryGetValue(project, out var list) ? [.. list] : [];

    private bool PersistList(string? project, List<GlossaryTerm> list)
    {
        if (project == null ? globalUnreadable : projectsUnreadable) return false;
        try
        {
            var file = project == null ? path : ProjectsPath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (project == null)
            {
                Write(file, JsonSerializer.Serialize(list, Json.Options));
                terms = list;
                globalRevision++;
            }
            else
            {
                var next = new Dictionary<string, List<GlossaryTerm>>(projects);
                if (list.Count == 0) next.Remove(project); else next[project] = list;
                Write(file, JsonSerializer.Serialize(next, Json.Options));
                projects = next;
            }
            fixers.Clear();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"glossary: scoped write failed ({e.GetType().Name})");
            return false;
        }
    }
}
