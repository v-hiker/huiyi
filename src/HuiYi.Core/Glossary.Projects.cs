using System.Text.Json;

namespace HuiYi;

public readonly record struct GlossaryContext(string? Template, string? Project);

public enum GlossaryWriteResult { Saved, Empty, Conflict, InvalidProject, Failed, ConfirmationRequired, ProjectDisabled, GlobalDisabled, GlobalTemplateLimited, SourceRemovalFailed }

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

    public static List<GlossaryTerm> MergeScopes(IEnumerable<GlossaryTerm> global, IEnumerable<GlossaryTerm> project)
    {
        var scoped = project.Where(t => t.Enabled).Select(t => t.Clone()).ToList();
        var names = scoped.Select(t => t.Text).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reserved = scoped.SelectMany(t => t.Misheard.Append(t.Text)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var t in global.Where(t => t.Enabled && !names.Contains(t.Text)))
        {
            var clone = t.Clone();
            clone.Misheard.RemoveAll(reserved.Contains);
            scoped.Add(clone);
        }
        return scoped;
    }

    public bool LegacyTermApplies(GlossaryTerm term, string? template)
    {
        lock (gate) return Active(term, template);
    }

    public static bool SameText(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// A Windows editor writes an explicit scope. A new entry never replaces another by spelling.
    /// When editing, the observed entry guards against a concurrent save or sync.
    public GlossaryWriteResult SaveIn(string? project, GlossaryTerm draft, GlossaryTerm? observed = null)
    {
        if (project != null && ValidProject(project) == null) return GlossaryWriteResult.InvalidProject;
        var term = PrepareTerm(draft, project);
        if (term.Text.Length == 0) return GlossaryWriteResult.Empty;
        lock (gate)
        {
            var list = WorkingList(project);
            var at = list.FindIndex(t => t.Id == term.Id);
            if (observed == null ? at >= 0 : at < 0 || !Unchanged(list[at], observed)) return GlossaryWriteResult.Conflict;
            // Legacy global files may already contain case variants; editing the existing spelling is safe.
            if ((at < 0 || list[at].Text != term.Text) && list.Any(t => t.Id != term.Id && SameText(t.Text, term.Text)))
                return GlossaryWriteResult.Conflict;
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
            if (list.RemoveAll(t => t.Id == observed.Id && Unchanged(t, observed)) == 0) return GlossaryWriteResult.Conflict;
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
        if (global is { Group.Length: > 0 } && scopes.TryGetValue(global.Group, out var templates) && templates.Count > 0)
            return GlossaryWriteResult.GlobalTemplateLimited;
        return GlossaryWriteResult.Saved;
    }

    /// Write the target before removing the original. A failed removal leaves both copies for retry.
    public (GlossaryWriteResult Result, string? TargetId) MoveTerm(string termId, string? fromProject, string? toProject,
        GlossaryTerm? observed = null, GlossaryTerm? draft = null, GlossaryTerm? confirmedTarget = null)
    {
        if ((fromProject != null && ValidProject(fromProject) == null) || (toProject != null && ValidProject(toProject) == null))
            return (GlossaryWriteResult.InvalidProject, null);
        GlossaryWriteResult result;
        string targetId;
        lock (gate)
        {
            var source = WorkingList(fromProject);
            var entry = source.FirstOrDefault(t => t.Id == termId);
            if (entry == null || observed != null && !Unchanged(entry, observed)) return (GlossaryWriteResult.Conflict, null);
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
            if (confirmedTarget != null && (existing == null || !Unchanged(existing, confirmedTarget))) return (GlossaryWriteResult.Conflict, null);
            if (target.Any(t => t.Id == moved.Id && t != existing)) return (GlossaryWriteResult.Conflict, null);
            if (existing != null)
            {
                var merged = existing.Clone();
                merged.Misheard = merged.Misheard.Concat(moved.Misheard).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var translation in moved.Translations) merged.Translations.TryAdd(translation.Key, translation.Value);
                if (merged.Note.Length == 0) merged.Note = moved.Note;
                target[target.IndexOf(existing)] = merged;
            }
            else target.Add(moved);
            if (!PersistList(toProject, target)) return (GlossaryWriteResult.Failed, null);
            targetId = existing?.Id ?? moved.Id;
            source.Remove(entry);
            result = PersistList(fromProject, source) ? GlossaryWriteResult.Saved : GlossaryWriteResult.SourceRemovalFailed;
        }
        Changed?.Invoke();
        return (result, targetId);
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

    private static bool Unchanged(GlossaryTerm current, GlossaryTerm observed) =>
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
