using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuiYi;

/// One word the user wants heard, written and translated their way: a person's name, a product,
/// an in-house term the recognizer gets wrong.
public sealed class GlossaryTerm
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    /// How it is written ("伊丽静", "Kubernetes", "网关").
    public string Text { get; set; } = "";
    /// What the recognizer writes instead ("毕丽静", "伊利静"): always replaced.
    public List<string> Misheard { get; set; } = [];
    /// Its fixed translation per language code ("en" → "gateway").
    public Dictionary<string, string> Translations { get; set; } = [];
    public string Note { get; set; } = "";
    /// Only the listed misheard spellings are replaced, never sound-alikes.
    public bool ExactOnly { get; set; }
    public bool Enabled { get; set; } = true;
    /// A word list of its own ("支付项目", "医疗"): a group can be limited to some notes templates'
    /// meetings. Empty: 通用, every meeting.
    public string Group { get; set; } = "";

    public GlossaryTerm Clone() => new()
    {
        Id = Id, Text = Text, Misheard = [.. Misheard], Translations = new(Translations), Note = Note,
        ExactOnly = ExactOnly, Enabled = Enabled, Group = Group,
    };

    /// "gateway；ja=ゲートウェイ": a bare value is English, others carry their language code.
    public static Dictionary<string, string> ParseTranslations(string s)
    {
        var d = new Dictionary<string, string>();
        foreach (var part in s.Split([';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = Regex.Match(part, @"^([a-zA-Z]{2,3}(?:-[A-Za-z]{2,4})?)\s*[=＝:：]\s*(.+)$");
            if (m.Success) d[m.Groups[1].Value.ToLowerInvariant()] = m.Groups[2].Value.Trim();
            else d["en"] = part;
        }
        return d;
    }

    public static string FormatTranslations(Dictionary<string, string> d) =>
        string.Join("; ", d.OrderBy(kv => kv.Key == "en" ? 0 : 1).ThenBy(kv => kv.Key)
            .Select(kv => kv.Key == "en" ? kv.Value : $"{kv.Key}={kv.Value}"));

    public static List<string> ParseList(string s) =>
        s.Split([',', '，', '、', '|', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct().ToList();

    /// Its translation for a target language ("en-US" finds "en").
    public string? TranslationFor(string target)
    {
        if (Translations.Count == 0 || target.Length == 0) return null;
        var t = target.ToLowerInvariant();
        if (Translations.TryGetValue(t, out var v)) return v;
        var head = t.Split('-')[0];
        return Translations.FirstOrDefault(kv => kv.Key.Split('-')[0] == head).Value;
    }
}

/// The user's glossary, kept in %APPDATA%\HuiYi\glossary.json for every meeting. Recognized text is
/// corrected against it (TermFixer), translations keep its spellings and fixed translations, and
/// notes are written with its words. Thread-safe.
public sealed partial class Glossary
{
    private readonly object gate = new();
    private readonly string path;
    private List<GlossaryTerm> terms = [];
    private long globalRevision;
    private bool globalUnreadable;
    /// Per group, the notes templates whose meetings use it (none listed: every meeting).
    private Dictionary<string, List<string>> scopes = [];
    /// Correctors per template and project, built on first use.
    private readonly Dictionary<(string?, string?), TermFixer> fixers = [];
    public event Action? Changed;

    /// The template of the meeting being heard now (the app sets it); groups limited to other
    /// templates stay out of corrections, translations and notes.
    public Func<string?> CurrentTemplate { get; set; } = () => null;

    public Glossary(string? path = null, Func<string, bool>? projectExists = null)
    {
        this.path = path ?? Path.Combine(Paths.Roaming, "glossary.json");
        this.projectExists = projectExists;
        Load();
        LoadProjects();
    }

    private string ScopesPath => Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-groups.json");

    /// The groups in use, in the order first met.
    public IReadOnlyList<string> Groups { get { lock (gate) return terms.Select(t => t.Group).Where(g => g.Length > 0).Distinct().ToList(); } }

    /// The templates a group is limited to (empty: every meeting).
    public IReadOnlyList<string> TemplatesOf(string group) { lock (gate) return scopes.TryGetValue(group, out var l) ? [.. l] : []; }

    public bool SetTemplates(string group, IEnumerable<string> templateIds)
    {
        lock (gate)
        {
            var list = templateIds.Distinct().ToList();
            var next = new Dictionary<string, List<string>>(scopes);
            if (list.Count == 0 || terms.All(t => t.Group != group)) next.Remove(group); else next[group] = list;
            if (globalUnreadable) return false;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                Write(ScopesPath, JsonSerializer.Serialize(next, Json.Options));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Debug($"glossary: template scope write failed ({e.GetType().Name})");
                return false;
            }
            scopes = next;
            globalRevision++;
            fixers.Clear();
        }
        Changed?.Invoke();
        return true;
    }

    /// Whether a term counts in a meeting with this template.
    private bool Active(GlossaryTerm t, string? template) =>
        t.Enabled && (t.Group.Length == 0 || !scopes.TryGetValue(t.Group, out var only) || only.Count == 0
                      || (template != null && only.Contains(template)));

    private TermFixer FixerFor(string? template, string? project = null)
    {
        project = ValidProject(project);
        lock (gate)
        {
            var key = (template, project);
            if (!fixers.TryGetValue(key, out var f)) fixers[key] = f = new TermFixer(Effective(template, project));
            return f;
        }
    }

    public IReadOnlyList<GlossaryTerm> Terms { get { lock (gate) return terms.Select(t => t.Clone()).ToList(); } }

    private void Load()
    {
        try
        {
            if (File.Exists(path))
                terms = JsonSerializer.Deserialize<List<GlossaryTerm>>(File.ReadAllText(path), Json.Options) ?? [];
            if (File.Exists(ScopesPath))
                scopes = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(ScopesPath), Json.Options) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            globalUnreadable = true;
            Log.Debug($"glossary: global data unreadable ({e.GetType().Name})");
        }
    }

    private void Commit()
    {
        globalRevision++;
        fixers.Clear();
        if (globalUnreadable) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Write(path, JsonSerializer.Serialize(terms, Json.Options));
            // Scopes of groups no term uses any more are forgotten.
            foreach (var g in scopes.Keys.Where(g => terms.All(t => t.Group != g)).ToList()) scopes.Remove(g);
            Write(ScopesPath, JsonSerializer.Serialize(scopes, Json.Options));
        }
        catch (Exception e) { Log.Debug($"glossary: can't save {e.Message}"); }
    }

    private static void Write(string file, string json)
    {
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, file, true);
    }

    /// Adds or replaces a term (by id; a new term with the same text merges into the old one).
    public void Save(GlossaryTerm term)
    {
        term = term.Clone();
        term.Text = term.Text.Trim();
        term.Misheard = term.Misheard.Select(m => m.Trim()).Where(m => m.Length > 0 && m != term.Text).Distinct().ToList();
        if (term.Text.Length == 0) return;
        lock (gate)
        {
            var at = terms.FindIndex(t => t.Id == term.Id);
            if (at < 0) at = terms.FindIndex(t => t.Text == term.Text);
            if (at >= 0) { term.Id = terms[at].Id; terms[at] = term; }
            else terms.Add(term);
            Commit();
        }
        Changed?.Invoke();
    }

    /// Learns a spelling: the term gains the misheard spellings it lacks, or is added. From the
    /// transcript ("改正并加入词库") and from the AI's notes ("加入词库").
    public void Learn(string text, IEnumerable<string> misheard, string note = "")
    {
        text = text.Trim();
        if (text.Length == 0) return;
        var heard = misheard.Select(m => m.Trim()).Where(m => m.Length > 0 && m != text).Distinct().ToList();
        lock (gate)
        {
            var known = terms.FirstOrDefault(t => t.Text == text);
            if (known == null) terms.Add(new GlossaryTerm { Text = text, Misheard = heard, Note = note.Trim() });
            else
            {
                foreach (var m in heard) if (!known.Misheard.Contains(m)) known.Misheard.Add(m);
                if (known.Note.Length == 0) known.Note = note.Trim();
                known.Enabled = true;
            }
            // A spelling learned as right is no longer anyone's misheard one.
            foreach (var t in terms) if (t.Text != text) t.Misheard.Remove(text);
            Commit();
        }
        Changed?.Invoke();
    }

    /// Whether the glossary already has this spelling with all these misheard ones.
    public bool Knows(string text, IEnumerable<string> misheard)
    {
        lock (gate)
            return terms.FirstOrDefault(t => t.Text == text) is { } known && misheard.All(m => m == text || known.Misheard.Contains(m));
    }

    public void Remove(string id)
    {
        lock (gate)
        {
            if (terms.RemoveAll(t => t.Id == id) == 0) return;
            Commit();
        }
        Changed?.Invoke();
    }

    /// Thread-safe snapshot of terms and group template scopes for cloud sync.
    public (List<GlossaryTerm> Terms, Dictionary<string, List<string>> Scopes) ExportSnapshot() => ExportSnapshot(out _);

    internal (List<GlossaryTerm> Terms, Dictionary<string, List<string>> Scopes) ExportSnapshot(out long revision)
    {
        lock (gate)
        {
            revision = globalRevision;
            return (
                terms.Select(t => t.Clone()).ToList(),
                scopes.ToDictionary(kv => kv.Key, kv => kv.Value.ToList())
            );
        }
    }

    /// Replaces terms and group scopes with a merged cloud sync snapshot.
    public void ApplySynced(IEnumerable<GlossaryTerm> syncedTerms, IReadOnlyDictionary<string, List<string>> syncedScopes)
    {
        lock (gate) ApplySyncedCore(syncedTerms, syncedScopes);
        Changed?.Invoke();
    }

    // A network result can only replace the global state from which it was merged.
    internal bool TryApplySynced(long revision, Sync.SyncGlossaryPayload? merged)
    {
        lock (gate)
        {
            if (revision != globalRevision) return false;
            if (merged == null) return true;
            ApplySyncedCore(merged.Terms, merged.Scopes);
        }
        Changed?.Invoke();
        return true;
    }

    private void ApplySyncedCore(IEnumerable<GlossaryTerm> syncedTerms, IReadOnlyDictionary<string, List<string>> syncedScopes)
    {
        terms = syncedTerms.Select(t => t.Clone()).Where(t => !string.IsNullOrWhiteSpace(t.Text)).ToList();
        scopes = syncedScopes.ToDictionary(kv => kv.Key, kv => kv.Value.Distinct().ToList());
        Commit();
    }

    /// How often `part` occurs in `text` (not overlapping).
    public static int CountOf(string text, string part)
    {
        if (part.Length == 0) return 0;
        int n = 0, at = 0;
        while ((at = text.IndexOf(part, at, StringComparison.Ordinal)) >= 0) { n++; at += part.Length; }
        return n;
    }

    /// Recognized text with the glossary's spellings (for the current meeting's template).
    public string Fix(string text) => FixerFor(CurrentTemplate()).Fix(text).Text;
    public (string Text, IReadOnlyList<TermFix> Fixes) FixWithDetails(string text) => FixerFor(CurrentTemplate()).Fix(text);
    public (string Text, IReadOnlyList<TermFix> Fixes) FixWithDetails(string text, string? template, string? project = null) => FixerFor(template, project).Fix(text);

    /// Words that sound close to a term but not close enough to be replaced ("犯成" for 帆船):
    /// what the AI check looks at.
    public IReadOnlyList<(string Heard, string Term)> Suspects(string text, string? template, string? project = null) => FixerFor(template, project).Suspects(text);

    /// The terms active for this template (all of them, enabled).
    public List<GlossaryTerm> ActiveTerms(string? template, string? project = null)
    {
        project = ValidProject(project);
        lock (gate) return Effective(template, project);
    }

    /// The active terms that occur in `text` (by their spelling), longest first.
    public List<GlossaryTerm> In(string text) => In(text, CurrentTemplate());

    public List<GlossaryTerm> In(string text, string? template, string? project = null) =>
        ActiveTerms(template, project).Where(t => t.Text.Length > 0 && text.Contains(t.Text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.Text.Length).ToList();

    /// For the AI translator, one hint per term in the text: its fixed translation ("网关 → gateway");
    /// else the meaning from another language's translation; else that it is a name to render the
    /// same way every time. Never "keep this spelling": the model then left 伊丽静 in Chinese in an
    /// English subtitle, and 压测 in Chinese in a Japanese one (2026-11-14, deepseek-chat).
    public List<string> Hints(string text, string target, GlossaryContext? context = null) =>
        In(text, context is { } c ? c.Template : CurrentTemplate(), context?.Project).Select(t => t.TranslationFor(target) is { } tr ? $"{t.Text} → {tr}"
            : t.Translations.Values.FirstOrDefault() is { } meaning ? $"{t.Text} (means \"{meaning}\": translate it with that meaning)"
            : t.Text.Any(Pinyin.IsHan) && !(target.StartsWith("zh") || target.StartsWith("ja"))
                ? $"{t.Text} (a name or term: never leave Chinese characters in the translation — spell a name in pinyin, translate a term; the same way every time)"
                : $"{t.Text} (a name or term: write it the same way every time, in the target language's script)").ToList();

    /// For a translator that takes no instructions (Google): each term with a fixed translation for
    /// the target is put in already translated, so it comes back as written.
    public string Pretranslate(string text, string target, GlossaryContext? context = null)
    {
        foreach (var t in In(text, context is { } c ? c.Template : CurrentTemplate(), context?.Project))
            if (t.TranslationFor(target) is { } tr) text = Replace(text, t.Text, tr);
        return text;
    }

    /// For the notes: every active term the transcript mentions — spelled right, or still the way
    /// it was misheard (a meeting recorded before the term was added, a sound-alike), then with how
    /// the transcript writes it, so the notes use the right spelling.
    public List<string> ForNotes(string transcript, string? template, string? project = null)
    {
        var active = ActiveTerms(template, project);
        var heard = new TermFixer(active).Fix(transcript).Fixes.GroupBy(f => f.To)
            .ToDictionary(g => g.Key, g => g.Select(f => f.From).Distinct().ToList());
        return active.Where(t => transcript.Contains(t.Text, StringComparison.OrdinalIgnoreCase) || heard.ContainsKey(t.Text))
            .OrderByDescending(t => heard.ContainsKey(t.Text)).ThenByDescending(t => t.Text.Length).Take(40)
            .Select(t =>
            {
                var parts = new List<string>();
                if (t.Note.Length > 0) parts.Add(t.Note);
                if (heard.TryGetValue(t.Text, out var as_)) parts.Add("the transcript writes it " + string.Join(" / ", as_));
                return parts.Count > 0 ? $"{t.Text} ({string.Join("; ", parts)})" : t.Text;
            }).ToList();
    }

    private static string Replace(string text, string from, string to)
    {
        if (TermFixer.IsLatin(from))
            return Regex.Replace(text, @"(?<![A-Za-z0-9])" + Regex.Escape(from) + @"(?![A-Za-z0-9])", to.Replace("$", "$$"), RegexOptions.IgnoreCase);
        return text.Replace(from, to);
    }

    // ── import / export: one term per line ──
    //   正确写法<TAB>常被听成（用 | 分隔）<TAB>译法<TAB>说明    (lines starting with # are comments)
    //   "正确写法=常被听成1|常被听成2" also works, and a line with only the spelling.

    public string Export()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 会译词库：正确写法<TAB>常被听成（| 分隔）<TAB>译法（gateway; ja=ゲートウェイ）<TAB>说明<TAB>分组");
        lock (gate)
            foreach (var t in terms)
                sb.AppendLine(string.Join('\t', t.Text, string.Join('|', t.Misheard), GlossaryTerm.FormatTranslations(t.Translations),
                    t.Note.Replace('\t', ' ').Replace('\n', ' '), t.Group));
        return sb.ToString();
    }

    /// Reads exported lines into the glossary: new spellings are added, known ones gain the
    /// misheard spellings and translations they did not have. Returns (added, updated).
    public (int Added, int Updated) Import(string text)
    {
        int added = 0, updated = 0;
        lock (gate)
        {
            var next = terms.Select(t => t.Clone()).ToList();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r').Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                string[] cols = line.Contains('\t') ? line.Split('\t')
                    : line.Split('=', 2) is { Length: 2 } eq ? [eq[0], eq[1]] : [line];
                var spelling = cols[0].Trim();
                if (spelling.Length == 0) continue;
                var misheard = cols.Length > 1 ? GlossaryTerm.ParseList(cols[1]) : [];
                var tr = cols.Length > 2 ? GlossaryTerm.ParseTranslations(cols[2]) : [];
                var note = cols.Length > 3 ? cols[3].Trim() : "";
                var group = cols.Length > 4 ? cols[4].Trim() : "";
                var known = next.FirstOrDefault(t => t.Text == spelling);
                if (known == null)
                {
                    next.Add(new GlossaryTerm { Text = spelling, Misheard = misheard.Where(m => m != spelling).ToList(), Translations = tr, Note = note, Group = group });
                    added++;
                    continue;
                }
                var before = JsonSerializer.Serialize(known, Json.Options);
                foreach (var m in misheard) if (m != spelling && !known.Misheard.Contains(m)) known.Misheard.Add(m);
                foreach (var kv in tr) known.Translations.TryAdd(kv.Key, kv.Value);
                if (known.Note.Length == 0) known.Note = note;
                if (known.Group.Length == 0) known.Group = group;
                if (JsonSerializer.Serialize(known, Json.Options) != before) updated++;
            }
            if (added + updated > 0 && !PersistList(null, next))
                throw new IOException("The glossary could not be saved.");
        }
        if (added + updated > 0) Changed?.Invoke();
        return (added, updated);
    }
}

/// A correction made to recognized text: `From` at `At` became `To`.
public sealed record TermFix(string From, string To, int At);

/// Corrects recognized text against the glossary, in one pass so a correction is never corrected
/// again: first the misheard spellings the user listed (and, for Latin words, any letter case),
/// then Chinese sound-alikes — a run of characters read like a term but written otherwise. Two-
/// character terms must sound exactly the same (tones aside); longer ones may differ the way
/// speakers and recognizers blur Mandarin (z/zh, c/ch, s/sh, n/l, -n/-ng).
public sealed class TermFixer
{
    private sealed record Rule(string From, string To);
    private readonly List<Rule> exact;          // longest first
    private readonly List<(string Text, string[][] Sounds, bool Loose)> alike;   // longest first

    public TermFixer(IEnumerable<GlossaryTerm> terms)
    {
        var on = terms.Where(t => t.Enabled && t.Text.Trim().Length > 0).ToList();
        exact = on.SelectMany(t => t.Misheard.Where(m => m.Length > 0 && m != t.Text).Select(m => new Rule(m, t.Text))
                    // A Latin term in another case ("kubernetes", "KUBERNETES") is still that term.
                    .Concat(IsLatin(t.Text) ? [new Rule(t.Text, t.Text)] : []))
            .OrderByDescending(r => r.From.Length).ToList();
        alike = on.Where(t => !t.ExactOnly && t.Text.Length >= 2 && t.Text.All(Pinyin.IsHan))
            .Select(t => (t.Text, t.Text.Select(c => Pinyin.Of(c)).ToArray(), t.Text.Length >= 3))
            .Where(x => x.Item2.All(s => s.Length > 0))
            .OrderByDescending(x => x.Text.Length).ToList();
        spellings = on.Select(t => t.Text).ToHashSet();
    }

    private readonly HashSet<string> spellings;

    public static bool IsLatin(string s) => s.Any(char.IsAsciiLetter) && !s.Any(Pinyin.IsHan);

    public (string Text, IReadOnlyList<TermFix> Fixes) Fix(string text)
    {
        if (text.Length == 0 || (exact.Count == 0 && alike.Count == 0)) return (text, []);
        var sounds = text.Select(c => Pinyin.IsHan(c) ? Pinyin.Of(c) : []).ToArray();
        var sb = new StringBuilder(text.Length + 8);
        var fixes = new List<TermFix>();
        var i = 0;
        while (i < text.Length)
        {
            var hit = Exact(text, i) ?? Alike(text, sounds, i);
            if (hit is { } h)
            {
                var from = text.Substring(i, h.Length);
                if (from != h.To) fixes.Add(new TermFix(from, h.To, sb.Length));
                sb.Append(h.To);
                i += h.Length;
                continue;
            }
            sb.Append(text[i]);
            i++;
        }
        return (sb.ToString(), fixes);
    }

    /// Runs that sound close to a term but were not replaced: a two-character term with the
    /// common blurs, or a longer one with one character off. Each window is reported once.
    public IReadOnlyList<(string Heard, string Term)> Suspects(string text)
    {
        var found = new List<(string, string)>();
        if (alike.Count == 0 || text.Length == 0) return found;
        var sounds = text.Select(c => Pinyin.IsHan(c) ? Pinyin.Of(c) : []).ToArray();
        foreach (var (term, termSounds, _) in alike)
        {
            var n = term.Length;
            for (var i = 0; i + n <= text.Length; i++)
            {
                var window = text.Substring(i, n);
                if (window == term || spellings.Contains(window)) continue;
                // Per character: alike (loosely the same sound), near (same initial or final), or off.
                int alikeCount = 0, near = 0, off = 0;
                for (var k = 0; k < n; k++)
                {
                    if (sounds[i + k].Length == 0) { off = 9; break; }
                    if (Pinyin.Alike(sounds[i + k], termSounds[k], true)) alikeCount++;
                    else if (Pinyin.Near(sounds[i + k], termSounds[k])) near++;
                    else off++;
                }
                // Every character at least near, and at most one of them only near.
                var close = off == 0 && near <= 1 && alikeCount >= 1;
                if (close && !found.Contains((window, term))) found.Add((window, term));
            }
        }
        return found;
    }

    private (int Length, string To)? Exact(string text, int i)
    {
        foreach (var r in exact)
        {
            if (i + r.From.Length > text.Length) continue;
            if (IsLatin(r.From))
            {
                if (string.Compare(text, i, r.From, 0, r.From.Length, StringComparison.OrdinalIgnoreCase) != 0) continue;
                // Whole words only: "API" inside "rapid" or "APIs" is not the term.
                if (i > 0 && char.IsAsciiLetterOrDigit(text[i - 1])) continue;
                var end = i + r.From.Length;
                if (end < text.Length && char.IsAsciiLetterOrDigit(text[end])) continue;
                return (r.From.Length, r.To);
            }
            if (string.CompareOrdinal(text, i, r.From, 0, r.From.Length) == 0) return (r.From.Length, r.To);
        }
        return null;
    }

    private (int Length, string To)? Alike(string text, string[][] sounds, int i)
    {
        foreach (var (term, termSounds, loose) in alike)
        {
            var n = term.Length;
            if (i + n > text.Length) continue;
            var window = text.Substring(i, n);
            if (window == term) return (n, term);
            // Another term of the user's, written right: leave it.
            if (spellings.Contains(window)) continue;
            var ok = true;
            for (var k = 0; k < n && ok; k++)
                ok = sounds[i + k].Length > 0 && Pinyin.Alike(sounds[i + k], termSounds[k], loose);
            if (ok) return (n, term);
        }
        return null;
    }
}

/// Toneless pinyin for Chinese characters (mozillazg/pinyin-data, MIT), loaded on first use.
public static class Pinyin
{
    private static readonly Lazy<Dictionary<char, string[]>> Table = new(Load);

    public static bool IsHan(char c) => c is >= '㐀' and <= '䶿' or >= '一' and <= '鿿';

    /// All readings of a character, most common first; empty when not a known character.
    public static string[] Of(char c) => Table.Value.TryGetValue(c, out var r) ? r : [];

    /// Whether any reading of one matches any reading of the other; `loose` forgives the
    /// common blurs (zh/z ch/c sh/s, l/n, -ng/-n).
    public static bool Alike(string[] a, string[] b, bool loose)
    {
        foreach (var x in a)
            foreach (var y in b)
                if (x == y || (loose && Loose(x) == Loose(y))) return true;
        return false;
    }

    private static readonly string[] Initials = ["zh", "ch", "sh", "b", "p", "m", "f", "d", "t", "n", "l", "g", "k", "h", "j", "q", "x", "r", "z", "c", "s", "y", "w"];

    /// A syllable's initial and final ("chuan" → "ch", "uan").
    public static (string Initial, string Final) Split(string s)
    {
        var i = Initials.FirstOrDefault(s.StartsWith) ?? "";
        return (i, s[i.Length..]);
    }

    /// Sounds near: the common readings share the initial, blurs forgiven (成 cheng / 船 chuan,
    /// 拉 la / 娜 na). Only the first reading: rare ones (式 te) and shared finals (碗 wan / 谈 tan)
    /// flagged ordinary words on a two-hour test transcript.
    public static bool Near(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0) return false;
        var (xi, _) = Split(Loose(a[0]));
        var (yi, _) = Split(Loose(b[0]));
        return xi.Length > 0 && xi == yi;
    }

    public static string Loose(string s)
    {
        if (s.StartsWith("zh")) s = "z" + s[2..];
        else if (s.StartsWith("ch")) s = "c" + s[2..];
        else if (s.StartsWith("sh")) s = "s" + s[2..];
        else if (s.StartsWith('l')) s = "n" + s[1..];
        if (s.EndsWith("ng") && !s.EndsWith("ong")) s = s[..^1];
        return s;
    }

    private static Dictionary<char, string[]> Load()
    {
        var d = new Dictionary<char, string[]>(30000);
        using var stream = typeof(Pinyin).Assembly.GetManifestResourceStream("HuiYi.pinyin.txt");
        if (stream == null) return d;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
            if (line.Length > 1) d[line[0]] = line[1..].Split(',');
        return d;
    }
}

/// The optional AI check (设置 › 词库): a line with words that sound close to a glossary term goes
/// to the AI, which only judges, word by word, whether the word as written fits the sentence. The
/// words it says don't fit are replaced here with the term. Asking it to rewrite the line instead,
/// it changed 巨大的反弹 (a backlash) into 巨大的访谈 even when told that exact case was right
/// (deepseek-chat, 2026-11-14); as a yes/no judgement it kept it.
public static class GlossaryAiCheck
{
    public static string Prompt(string line, IReadOnlyList<(string Heard, string Term)> suspects, IEnumerable<GlossaryTerm> terms)
    {
        // Each candidate as the whole line before and after: a window cut by sound can straddle two
        // words (采访他 holds 访他), so a word asked about alone looks wrong when the line is fine.
        var names = terms.Select(t => t.Note.Length > 0 ? $"{t.Text} ({t.Note})" : t.Text).Take(60);
        var items = suspects.Select((s, i) => $"{i + 1}. as heard: {line}\n   changed:  {Replace1(line, s.Heard, s.Term)}");
        return "A line of a meeting transcript from speech recognition, which sometimes writes a glossary term as another word that sounds alike.\n"
               + "The user's glossary: " + string.Join("; ", names) + "\n"
               + "These candidates were picked only because a few syllables sound alike; in real meetings nine in ten are NOT mishearings, "
               + "just ordinary words that happen to sound a little like a term. "
               + "For each pair below, answer misheard = true ONLY if you are certain the speaker said the glossary term: the line as heard is nonsense there "
               + "and the changed line is obviously what was meant. Otherwise misheard = false.\n"
               + string.Join("\n", items) + "\n"
               + "Reply with JSON only: {\"words\":[{\"n\":1,\"misheard\":false}, ...]}";
    }

    private static string Replace1(string text, string from, string to)
    {
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return at < 0 ? text : text[..at] + to + text[(at + from.Length)..];
    }

    /// The corrections the AI's verdicts allow: each suspect it judged not to fit becomes its term.
    public static List<LineFix>? Corrections(string reply, IReadOnlyList<(string Heard, string Term)> suspects)
    {
        try
        {
            var start = reply.IndexOf('{');
            var end = reply.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(reply[start..(end + 1)]);
            var fixes = new List<LineFix>();
            foreach (var w in doc.RootElement.GetProperty("words").EnumerateArray())
            {
                var n = w.GetProperty("n").GetInt32();
                if (n < 1 || n > suspects.Count) continue;
                // Only a clear "misheard": true changes the word.
                if (w.TryGetProperty("misheard", out var misheard) && misheard.ValueKind == System.Text.Json.JsonValueKind.True)
                {
                    var (heard, term) = suspects[n - 1];
                    if (!fixes.Any(f => f.From == heard)) fixes.Add(new LineFix { From = heard, To = term });
                }
            }
            return fixes.Count > 0 ? fixes : null;
        }
        catch (Exception) { return null; }
    }

    /// The AI's corrections, if every change it made turns a stretch into a glossary term; null when
    /// it changed anything else (or nothing). (For a reply that rewrites the line.)
    public static List<LineFix>? Accept(string before, string after, IEnumerable<string> termTexts)
    {
        after = after.Trim().Trim('"', '“', '”', '「', '」');
        if (after.Length == 0 || after == before) return null;
        var spellings = termTexts.Where(t => t.Length > 0).ToList();
        var fixes = new List<LineFix>();
        foreach (var (i1, i2, j1, j2) in Changes(before, after))
        {
            // The change must sit inside an occurrence of a term in the corrected line.
            var hit = spellings.SelectMany(t => Occurrences(after, t).Select(p => (Start: p, End: p + t.Length, Term: t)))
                .Where(o => o.Start <= j1 && j2 <= o.End).OrderBy(o => o.End - o.Start).FirstOrDefault();
            if (hit.Term == null) return null;
            // What was heard: the changed part plus the unchanged characters of the term around it.
            var from = before.Substring(i1 - (j1 - hit.Start), (i2 - i1) + (j1 - hit.Start) + (hit.End - j2));
            // A word for a word: dropping or adding words around the term is not a correction.
            if (Math.Abs(from.Length - hit.Term.Length) > 1) return null;
            if (!fixes.Any(f => f.From == from && f.To == hit.Term)) fixes.Add(new LineFix { From = from, To = hit.Term });
        }
        return fixes.Count > 0 ? fixes : null;
    }

    private static IEnumerable<int> Occurrences(string text, string part)
    {
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + 1, StringComparison.Ordinal))
            yield return at;
    }

    /// The differing stretches of two strings (by a longest common subsequence), as
    /// (before start, before end, after start, after end).
    public static List<(int, int, int, int)> Changes(string a, string b)
    {
        var n = a.Length; var m = b.Length;
        var l = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                l[i, j] = a[i] == b[j] ? l[i + 1, j + 1] + 1 : Math.Max(l[i + 1, j], l[i, j + 1]);
        var result = new List<(int, int, int, int)>();
        int x = 0, y = 0, sx = -1, sy = -1;
        while (x < n || y < m)
        {
            if (x < n && y < m && a[x] == b[y])
            {
                if (sx >= 0) { result.Add((sx, x, sy, y)); sx = -1; }
                x++; y++;
                continue;
            }
            if (sx < 0) { sx = x; sy = y; }
            if (y < m && (x == n || l[x, y + 1] >= l[x + 1, y])) y++; else x++;
        }
        if (sx >= 0) result.Add((sx, n, sy, m));
        return result;
    }
}
