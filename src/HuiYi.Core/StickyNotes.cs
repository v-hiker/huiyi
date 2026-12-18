using System.Text.Json;
using System.Text.RegularExpressions;
using HuiYi.Localization;

namespace HuiYi;

/// One independent sticky note tab kept locally outside meetings and cloud sync.
public sealed class StickyNote
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    /// Explicit user title; when empty, derived from the first heading or non-empty line of Content.
    public string Title { get; set; } = "";
    public string Content { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public string DisplayTitle(int fallbackIndex)
    {
        if (!string.IsNullOrWhiteSpace(Title)) return Title.Trim();
        var derived = StickyNoteStore.DeriveTitle(Content);
        return string.IsNullOrEmpty(derived) ? L.F("便签 {0}", fallbackIndex) : derived;
    }
}

/// Persisted state of the standalone Meeting Sticky Notes window (`sticky-notes.json`).
public sealed class StickyNotesState
{
    public List<StickyNote> Notes { get; set; } = [];
    public string? ActiveId { get; set; }
    /// Hidden from screen sharing, screenshots, and screen recordings by default.
    public bool HideFromCaptures { get; set; } = true;
    public bool Topmost { get; set; } = true;
    /// Legacy field retained for JSON compatibility; null ThemeOverride follows the global app theme.
    public bool DarkTheme { get; set; } = true;
    /// Optional per-window theme override (null = follow global Day/Night theme; cleared when global theme changes).
    public bool? ThemeOverride { get; set; }
    public bool EffectiveDark(bool appIsDark) => ThemeOverride ?? appIsDark;
    public bool Preview { get; set; }
    public bool TocOpen { get; set; }
    public double Opacity { get; set; } = 0.96;
    public double FontSize { get; set; } = 14;
    public double Width { get; set; } = 460;
    public double Height { get; set; } = 560;
    public double? Left { get; set; }
    public double? Top { get; set; }

    public static double ClampOpacity(double value) =>
        Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? 0.96 : value, 0.10, 1.0);

    public static double ClampFontSize(double value) =>
        Math.Clamp(double.IsNaN(value) || double.IsInfinity(value) ? 14 : value, 12, 22);
}

/// Local-only persistence for the standalone stealth Markdown sticky notes window.
/// Never writes note content into logs, meeting records, or cloud sync snapshots.
public sealed partial class StickyNoteStore
{
    [GeneratedRegex(@"^(\s*(?:[-*+]|•)\s+\[)([ xX])(\])")]
    private static partial Regex TaskLineRx();

    private readonly string path;
    public StickyNotesState State { get; private set; }

    public StickyNoteStore(string? roamingFolder = null)
    {
        var dir = roamingFolder ?? Paths.Roaming;
        path = Path.Combine(dir, "sticky-notes.json");
        State = Load();
    }

    public StickyNote Active
    {
        get
        {
            EnsureAtLeastOne();
            return State.Notes.FirstOrDefault(n => n.Id == State.ActiveId) ?? State.Notes[0];
        }
    }

    private StickyNotesState Load()
    {
        StickyNotesState? loaded = null;
        try
        {
            if (File.Exists(path))
                loaded = JsonSerializer.Deserialize<StickyNotesState>(File.ReadAllText(path), Json.Options);
        }
        catch (Exception e)
        {
            Log.Debug($"sticky-notes: unreadable ({e.GetType().Name}), using defaults");
        }
        var state = loaded ?? new StickyNotesState();
        state.Notes ??= [];
        state.Opacity = StickyNotesState.ClampOpacity(state.Opacity);
        state.FontSize = StickyNotesState.ClampFontSize(state.FontSize);
        if (state.Width < 340 || double.IsNaN(state.Width)) state.Width = 460;
        if (state.Height < 320 || double.IsNaN(state.Height)) state.Height = 560;
        State = state;
        EnsureAtLeastOne();
        return state;
    }

    private void EnsureAtLeastOne()
    {
        if (State.Notes.Count == 0)
            State.Notes.Add(new StickyNote());
        if (State.ActiveId == null || State.Notes.All(n => n.Id != State.ActiveId))
            State.ActiveId = State.Notes[0].Id;
    }

    public StickyNote AddNote(string title = "", string content = "")
    {
        var note = new StickyNote
        {
            Title = title.Trim(),
            Content = content,
            UpdatedAt = DateTime.UtcNow,
        };
        State.Notes.Add(note);
        State.ActiveId = note.Id;
        Save();
        return note;
    }

    public void Select(string id)
    {
        if (State.Notes.All(n => n.Id != id)) return;
        State.ActiveId = id;
        Save();
    }

    public void Rename(string id, string newTitle)
    {
        var note = State.Notes.FirstOrDefault(n => n.Id == id);
        if (note == null) return;
        note.Title = newTitle.Trim();
        note.UpdatedAt = DateTime.UtcNow;
        Save();
    }

    public void UpdateContent(string id, string content, bool saveNow = true)
    {
        var note = State.Notes.FirstOrDefault(n => n.Id == id);
        if (note == null) return;
        if (note.Content == content) return;
        note.Content = content;
        note.UpdatedAt = DateTime.UtcNow;
        if (saveNow) Save();
    }

    /// Removes a note tab. If it is the last remaining note, clears its content instead so one tab stays ready.
    public void Remove(string id)
    {
        var idx = State.Notes.FindIndex(n => n.Id == id);
        if (idx < 0) return;
        if (State.Notes.Count == 1)
        {
            State.Notes[0].Title = "";
            State.Notes[0].Content = "";
            State.Notes[0].UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            State.Notes.RemoveAt(idx);
            if (State.ActiveId == id)
                State.ActiveId = State.Notes[Math.Min(idx, State.Notes.Count - 1)].Id;
        }
        Save();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(State, Json.Options));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e)
        {
            Log.Debug($"sticky-notes: save failed ({e.GetType().Name})");
        }
    }

    /// Extracts a short tab label from the first non-empty Markdown line.
    public static string DeriveTitle(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return "";
        foreach (var raw in content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("---", StringComparison.Ordinal))
                continue;
            line = line.TrimStart('#', '>', '-', '*', '+', '•', ' ');
            if (line.StartsWith("[ ] ", StringComparison.Ordinal) || line.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                line = line[4..].Trim();
            line = line.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "").Trim();
            if (line.Length == 0) continue;
            return line.Length <= 14 ? line : line[..14] + "…";
        }
        return "";
    }

    /// Toggles `- [ ]` <-> `- [x]` on the given 0-based line while preserving original line endings.
    public static string ToggleTaskCheckbox(string content, int lineIndex)
    {
        if (string.IsNullOrEmpty(content) || lineIndex < 0) return content;
        var eol = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = content.Replace("\r\n", "\n").Split('\n');
        if (lineIndex >= lines.Length) return content;
        var m = TaskLineRx().Match(lines[lineIndex]);
        if (!m.Success) return content;
        var next = m.Groups[2].Value is "x" or "X" ? " " : "x";
        lines[lineIndex] = m.Groups[1].Value + next + m.Groups[3].Value + lines[lineIndex][m.Length..];
        return string.Join(eol, lines);
    }
}
