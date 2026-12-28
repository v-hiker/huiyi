using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HuiYi.Localization;

namespace HuiYi;

/// One recognized line. Field names match Cicada's session.json so records stay interchangeable.
public sealed class TranscriptLine
{
    public string Id { get; set; } = "";
    /// Seconds from the start of the session.
    public double T { get; set; }
    /// "them" (system audio) or "me" (microphone).
    public string Speaker { get; set; } = "them";
    public string Src { get; set; } = "";
    public string? Dst { get; set; }
    public string SrcLang { get; set; } = "auto";
    public string DstLang { get; set; } = "zh-CN";
    public int? Voice { get; set; }
    /// Seconds from the start of the session at which the line ended (not in Cicada's format).
    public double? End { get; set; }
    /// Words the user's glossary corrected in `Src` (not in Cicada's format; absent when none).
    public List<LineFix>? Fixes { get; set; }
    /// Marked by the user as a highlight during or after the meeting (omitted when false/null).
    public bool? Starred { get; set; }

    // Recognition review can edit an existing line in place while notes are in flight.
    internal TranscriptLine ForNotes() => (TranscriptLine)MemberwiseClone();
    internal bool SameNotesInput(TranscriptLine other) =>
        Id == other.Id && Src == other.Src && T == other.T && Speaker == other.Speaker
        && Voice == other.Voice && Starred == other.Starred;
}

/// A word the glossary corrected in a line: recognized as `From`, written `To`.
public sealed class LineFix
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";

    /// The corrections still visible in the final text (cleanup may have dropped a piece), one per pair.
    public static List<LineFix>? Kept(IReadOnlyList<TermFix>? fixes, string text)
    {
        if (fixes == null) return null;
        var kept = fixes.Where(f => f.To.Length > 0 && text.Contains(f.To))
            .Select(f => (f.From, f.To)).Distinct().Select(p => new LineFix { From = p.From, To = p.To }).ToList();
        return kept.Count > 0 ? kept : null;
    }

    /// Both lists together, without repeats.
    public static List<LineFix>? Merge(List<LineFix>? a, IReadOnlyList<LineFix>? b)
    {
        if (b == null || b.Count == 0) return a;
        var all = (a ?? []).Concat(b).GroupBy(f => (f.From, f.To)).Select(g => g.First()).ToList();
        return all.Count > 0 ? all : null;
    }
}

/// One screen capture attached to a meeting (stored locally under the meeting folder's snapshots/).
public sealed class MeetingSnapshot
{
    public string Id { get; set; } = "";
    /// Seconds since the start of the meeting when the screenshot was taken.
    public double T { get; set; }
    public string FileName { get; set; } = "";
    /// Optional AI vision description or user caption fused into AI meeting notes.
    public string? Caption { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public sealed class Session
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public List<TranscriptLine> Lines { get; set; } = [];
    public bool HasAudio { get; set; }
    public MeetingNotes? Notes { get; set; }
    /// 整理稿 (not in Cicada's format; absent until written).
    public CleanTranscript? Cleaned { get; set; }
    public bool? Renamed { get; set; }
    /// UTC timestamp of the last explicit title rename, enabling field-level LWW merge during sync (omitted when null).
    public DateTime? TitleUpdatedAt { get; set; }
    /// The notes template picked for this meeting; nil follows the default.
    public string? TemplateId { get; set; }
    /// Names the user gave voices, keyed by voice id. An empty name means "not the AI's guess": the
    /// voice shows as 发言人 N.
    public Dictionary<string, string>? VoiceNames { get; set; }
    /// Names the AI read from the conversation, keyed by voice id; shown until the user says otherwise.
    public Dictionary<string, VoiceGuess>? VoiceGuesses { get; set; }
    /// Per-meeting speaker display override; null follows AppSettings.SpeakerDisplay.
    public SpeakerDisplayMode? SpeakerDisplay { get; set; }
    /// Personal scratchpad notes jotted by the user during or after the meeting; prioritized by AI notes.
    public string? UserNotes { get; set; }
    /// Normalized speaker voiceprint centroids keyed by voice id (embedding vectors only, never audio),
    /// enabling post-meeting enrollment into the global VoiceLibrary.
    public Dictionary<string, float[]>? VoiceVectors { get; set; }
    /// Screen captures / PPT slides attached during or after the meeting (omitted when null).
    public List<MeetingSnapshot>? Snapshots { get; set; }

    // A manual merge takes precedence over automatic speaker review queued in this process.
    internal bool HasExplicitVoiceMerge { get; set; }

    /// Times are stored in UTC: a live meeting is measured against UtcNow (against local Now it ran 8 h long in China).
    [JsonIgnore] public TimeSpan Duration => (EndedAt ?? DateTime.UtcNow).ToUniversalTime() - StartedAt.ToUniversalTime();

    // Older records did not always save Renamed. Only the full default-title pattern is generated.
    private static readonly Regex LegacyDefaultTitle = new(@"\A会议 (?:[0-9]{4}年)?[0-9]{1,2}月[0-9]{1,2}日 [0-9]{1,2}:[0-9]{2}\z");
    private bool HasStoredTitle => !string.IsNullOrWhiteSpace(Title) && !LegacyDefaultTitle.IsMatch(Title);
    [JsonIgnore] internal bool UsesNotesTitle => !(Renamed ?? HasStoredTitle);

    /// The title shown alongside the meeting's separately displayed date.
    [JsonIgnore] public string DisplayTitle => DisplayTitleFor(L.Language);

    public string DisplayTitleFor(string language)
    {
        if (!UsesNotesTitle && !string.IsNullOrWhiteSpace(Title)) return Title;
        if (UsesNotesTitle && !string.IsNullOrWhiteSpace(Notes?.Title)) return Notes.Title;
        return HasStoredTitle ? Title : L.For(language, "未命名会议");
    }

    public string SuggestedFileName(string extension) => SuggestedFileName(extension, null);

    public string SuggestedFileName(string extension, string? suffix) =>
        MeetingFileName.Create(StartedAt, DisplayTitle, string.IsNullOrWhiteSpace(suffix) ? extension : $"_{suffix.Trim()}{extension}");

    public static string DefaultTitle(DateTime date) => "会议 " + date.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
}

/// Dates as Swift's `.iso8601` strategy writes and reads them: UTC, whole seconds, "Z".
public sealed class Iso8601Converter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTime.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new Iso8601Converter(), new JsonStringEnumConverter() },
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

/// One folder per meeting under %APPDATA%\HuiYi\Sessions\<id>\session.json. Thread-safe; the
/// live session is saved at most every 2 s.
public sealed partial class SessionStore
{
    private readonly object gate = new();
    private readonly List<Session> sessions = [];
    private readonly string root;
    private Timer? saveTimer;
    private readonly HashSet<string> dirty = [];

    public string? LiveId { get; private set; }
    public event Action? Changed;

    public SessionStore(string? rootFolder = null)
    {
        root = rootFolder ?? Paths.Sessions;
        Directory.CreateDirectory(root);
        Load();
        LoadOrganization();
    }

    public string Folder(string id) => Path.Combine(root, id);

    public IReadOnlyList<Session> All
    {
        get { lock (gate) return sessions.ToList(); }
    }

    public Session? Get(string id)
    {
        lock (gate) return sessions.FirstOrDefault(s => s.Id == id);
    }

    /// A copy of a meeting's lines, safe to read while the live meeting keeps adding to it.
    public List<TranscriptLine> LinesOf(string id)
    {
        lock (gate) return sessions.FirstOrDefault(s => s.Id == id)?.Lines.ToList() ?? [];
    }

    private void Load()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LoadAll();
        Log.Debug($"store: {sessions.Count} meetings, {sessions.Sum(s => s.Lines.Count)} lines loaded in {watch.ElapsedMilliseconds} ms");
    }

    private void LoadAll()
    {
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            try
            {
                var file = Path.Combine(dir, "session.json");
                if (!File.Exists(file)) continue;
                var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(file), Json.Options);
                if (s == null) continue;
                s.EndedAt ??= s.Lines.Count > 0 ? s.StartedAt.AddSeconds(s.Lines[^1].T + 5) : s.StartedAt;
                sessions.Add(s);
            }
            catch (Exception e)
            {
                Log.Debug($"store: could not read {Path.GetFileName(dir)}: {e.GetType().Name}");
            }
        }
        sessions.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
    }

    public Session Begin() => Begin(null);

    public Session Begin(string? groupId) => Begin(groupId, null);

    internal Session Begin(string? groupId, Action<Session>? onBound)
    {
        var now = DateTime.UtcNow;
        var s = new Session
        {
            // Include a 4-hex suffix so two devices starting a meeting in the same second never collide during cloud sync.
            Id = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4],
            Title = Session.DefaultTitle(now),
            StartedAt = now,
        };
        lock (gate)
        {
            // Two meetings in one second: keep ids unique.
            while (sessions.Any(x => x.Id == s.Id)) s.Id += "b";
            Directory.CreateDirectory(Folder(s.Id));
            try { BindNewMeeting(s.Id, groupId); }
            catch
            {
                Directory.Delete(Folder(s.Id));
                throw;
            }
            sessions.Insert(0, s);
            LiveId = s.Id;
            liveGlossaryProject = groupId;
        }
        onBound?.Invoke(s);
        Changed?.Invoke();
        return s;
    }

    /// `at`: when the meeting really ended, for one that ended by itself after a hang-up or silence.
    public void End(DateTime? at = null)
    {
        string? id;
        lock (gate)
        {
            id = LiveId;
            LiveId = null;
            liveGlossaryProject = null;
            var s = id == null ? null : sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return;
            var now = DateTime.UtcNow;
            s.EndedAt = at is { } a ? new DateTime(Math.Min(now.Ticks, Math.Max(s.StartedAt.Ticks, a.ToUniversalTime().Ticks)), DateTimeKind.Utc) : now;
            if (s.Lines.Count == 0)
            {
                // Nothing was said: don't keep an empty meeting around.
                sessions.Remove(s);
                try { Directory.Delete(Folder(s.Id), true); } catch { }
                id = null;
                try { RemoveOrganization(s.Id); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    // Ending capture must still notify listeners if sidecar cleanup needs a retry.
                    Log.Debug($"store: organization cleanup failed {error.GetType().Name}");
                }
            }
        }
        if (id != null) SaveNow(id);
        Changed?.Invoke();
    }

    public void Mutate(string id, Action<Session> change) => MutateDeferred(id, change)?.Invoke();

    // Commit a line with its run state, but notify subscribers outside the listener's lock.
    internal Action? MutateDeferred(string id, Action<Session> change) =>
        MutateIfChangedDeferred(id, s => { change(s); return true; }, out _);

    internal bool MutateIfChanged(string id, Func<Session, bool> change)
    {
        var notify = MutateIfChangedDeferred(id, change, out var changed);
        if (changed) notify?.Invoke();
        return changed;
    }

    internal Action? MutateIfChangedDeferred(string id, Func<Session, bool> change, out bool changed)
    {
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null || !change(s))
            {
                changed = false;
                return null;
            }
            dirty.Add(id);
            changed = true;
        }
        ScheduleSave();
        return Changed;
    }

    internal void RollbackStart(string id, Session? before)
    {
        lock (gate)
        {
            if (LiveId != id) return;
            LiveId = null;
            liveGlossaryProject = null;
            var at = sessions.FindIndex(s => s.Id == id);
            if (at < 0) return;
            if (before != null)
            {
                sessions[at] = before;
                dirty.Add(id);
            }
            else
            {
                sessions.RemoveAt(at);
                dirty.Remove(id);
                try { Directory.Delete(Folder(id), recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { Log.Debug($"store: failed start folder cleanup ({e.GetType().Name})"); }
                try { RemoveOrganization(id); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
                { Log.Debug($"store: failed start organization cleanup ({e.GetType().Name})"); }
            }
        }
        if (before != null) SaveNow(id);
        Changed?.Invoke();
    }

    public void SetNotes(string id, MeetingNotes notes) => TrySetNotes(id, notes, null);

    internal List<TranscriptLine> NotesSnapshot(string id)
    {
        lock (gate) return sessions.FirstOrDefault(s => s.Id == id)?.Lines.Select(l => l.ForNotes()).ToList() ?? [];
    }

    internal bool TrySetNotes(string id, MeetingNotes notes, IReadOnlyList<TranscriptLine>? input)
    {
        EnsureTodoIds(notes);
        return MutateIfChanged(id, s =>
        {
            // Validate and publish under the same lock. Live meetings may append new lines.
            if (input != null)
            {
                if (s.Lines.Count < input.Count || (notes.Final && s.EndedAt != null && s.Lines.Count != input.Count))
                    return false;
                for (var i = 0; i < input.Count; i++)
                    if (!s.Lines[i].SameNotesInput(input[i])) return false;
            }
            var previousTitle = s.DisplayTitle;
            s.Notes = notes;
            if (notes.Final && s.UsesNotesTitle && s.EndedAt != null)
                RenameRecording(s, previousTitle);
            return true;
        });
    }

    public void SetCleaned(string id, CleanTranscript? cleaned) => Mutate(id, s => s.Cleaned = cleaned);

    /// The notes template for one meeting (nil: the default).
    public void SetTemplate(string id, string? templateId) => Mutate(id, s => s.TemplateId = templateId);

    /// Per-meeting speaker display mode override (null: follow AppSettings.SpeakerDisplay).
    public void SetSpeakerDisplay(string id, SpeakerDisplayMode? mode) => Mutate(id, s => s.SpeakerDisplay = mode);

    /// Toggles highlight star on a transcript line and persists the session immediately.
    public bool ToggleLineStar(string id, string lineId)
    {
        var nowStarred = false;
        var changed = false;
        Mutate(id, s =>
        {
            var line = s.Lines.FirstOrDefault(l => l.Id == lineId);
            if (line == null) return;
            nowStarred = line.Starred != true;
            line.Starred = nowStarred ? true : null;
            changed = true;
        });
        if (changed) SaveNow(id);
        return nowStarred;
    }

    /// Toggles completion state on a meeting's action item (syncing both Todos and todo-style Sections) and saves immediately.
    /// The item becomes done unless some copy of it already is; returns whether it is done now (false when not found).
    public bool ToggleTodoDone(string id, string text, string? owner, string? due)
    {
        var key = TodoCenter.ItemKey(text, owner, due);
        var anyDone = Get(id)?.Notes is { } notes && TodoCopies(notes, key).Any(t => t.Done == true);
        return SetTodoDone(id, text, owner, due, !anyDone) && !anyDone;
    }

    /// Marks every copy of a meeting's action item (in Todos and in todo-style Sections, matched by TodoCenter.ItemKey)
    /// done or not done, and saves at once when something changed. False when the meeting has no such item. Setting
    /// the state it already has changes nothing.
    public bool SetTodoDone(string id, string text, string? owner, string? due, bool done)
    {
        var key = TodoCenter.ItemKey(text, owner, due);
        var found = false;
        var changed = false;
        Mutate(id, s =>
        {
            if (s.Notes == null) return;
            var copies = TodoCopies(s.Notes, key).ToList();
            if (copies.Count == 0) return;
            found = true;
            var stableId = copies.Select(c => c.Id).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                ?? Guid.NewGuid().ToString("N")[..12];
            var prevDoneAt = copies.Where(c => c.DoneAt.HasValue).Select(c => c.DoneAt!.Value).DefaultIfEmpty().Max();
            var stamp = MonotonicUtcSecond(prevDoneAt == default ? null : prevDoneAt);
            foreach (var t in copies)
            {
                if (string.IsNullOrWhiteSpace(t.Id)) t.Id = stableId;
                if ((t.Done == true) == done) continue;
                t.Done = done ? true : null;
                t.DoneAt = stamp;
                changed = true;
            }
            if (changed)
            {
                // Keep all duplicate copies (Todos + todo-style Sections) aligned on both Done and DoneAt.
                foreach (var t in copies)
                {
                    t.Done = done ? true : null;
                    t.DoneAt = stamp;
                }
            }
        });
        if (changed) SaveNow(id);
        return found;
    }

    /// Assigns a stable ID to every todo item lacking one, keeping matching copies across Todos and todo-style Sections aligned.
    internal static void EnsureTodoIds(MeetingNotes? notes)
    {
        if (notes == null) return;
        var all = TodoCenter.RawItems(notes).ToList();
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in all)
        {
            var key = TodoCenter.ItemKey(item.Text, item.Owner, item.Due);
            if (!string.IsNullOrWhiteSpace(item.Id)) byKey.TryAdd(key, item.Id);
        }
        foreach (var item in all)
        {
            if (!string.IsNullOrWhiteSpace(item.Id)) continue;
            var key = TodoCenter.ItemKey(item.Text, item.Owner, item.Due);
            if (!byKey.TryGetValue(key, out var assigned))
            {
                assigned = Guid.NewGuid().ToString("N")[..12];
                byKey[key] = assigned;
            }
            item.Id = assigned;
        }
    }

    /// Whole-second UTC timestamp strictly advancing past `previous` so rapid toggles stay ordered after ISO-8601 serialization.
    internal static DateTime MonotonicUtcSecond(DateTime? previous)
    {
        var raw = DateTime.UtcNow;
        var now = new DateTime(raw.Year, raw.Month, raw.Day, raw.Hour, raw.Minute, raw.Second, DateTimeKind.Utc);
        if (previous is { } prev)
        {
            var p = prev.ToUniversalTime();
            var prevSec = new DateTime(p.Year, p.Month, p.Day, p.Hour, p.Minute, p.Second, DateTimeKind.Utc);
            if (now <= prevSec) return prevSec.AddSeconds(1);
        }
        return now;
    }

    /// Every object in the notes that is a copy of the action item with `key`; one object may be listed twice when
    /// Todos and the todos section are the same list.
    private static IEnumerable<NoteItem> TodoCopies(MeetingNotes notes, string key)
    {
        return TodoCenter.RawItems(notes).Where(t => TodoCenter.ItemKey(t.Text, t.Owner, t.Due) == key);
    }

    /// Returns the local directory path for meeting `id` (for resolving attached snapshots or local recordings).
    public string SessionFolder(string id) => Folder(id);

    /// Saves a meeting screenshot image into `<session>/snapshots/<file>` and records metadata immediately.
    public MeetingSnapshot? AddSnapshot(string id, double t, byte[] imageBytes, string ext = ".png", string? caption = null)
    {
        if (imageBytes == null || imageBytes.Length == 0) return null;
        var cleanExt = string.IsNullOrWhiteSpace(ext) ? ".png" : (ext.StartsWith('.') ? ext : "." + ext);
        var snapId = Guid.NewGuid().ToString("N")[..10];
        var fileName = $"{snapId}{cleanExt.ToLowerInvariant()}";
        var dir = Path.Combine(Folder(id), "snapshots");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, fileName), imageBytes);

        var entry = new MeetingSnapshot
        {
            Id = snapId,
            T = Math.Max(0, Math.Round(t, 2)),
            FileName = fileName,
            Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim(),
            CreatedAt = DateTime.UtcNow,
        };
        var added = false;
        Mutate(id, s =>
        {
            s.Snapshots ??= [];
            s.Snapshots.Add(entry);
            added = true;
        });
        if (!added) return null;
        SaveNow(id);
        return entry;
    }

    public void SetSnapshotCaption(string id, string snapshotId, string? caption)
    {
        var changed = false;
        Mutate(id, s =>
        {
            var hit = s.Snapshots?.FirstOrDefault(x => x.Id == snapshotId);
            if (hit == null) return;
            hit.Caption = string.IsNullOrWhiteSpace(caption) ? null : caption.Trim();
            changed = true;
        });
        if (changed) SaveNow(id);
    }

    public void RemoveSnapshot(string id, string snapshotId)
    {
        string? fileName = null;
        Mutate(id, s =>
        {
            if (s.Snapshots == null) return;
            var hit = s.Snapshots.FirstOrDefault(x => x.Id == snapshotId);
            if (hit == null) return;
            fileName = hit.FileName;
            s.Snapshots.Remove(hit);
            if (s.Snapshots.Count == 0) s.Snapshots = null;
        });
        if (fileName != null)
        {
            SaveNow(id);
            try { File.Delete(Path.Combine(Folder(id), "snapshots", fileName)); } catch { }
        }
    }

    /// Drain recording saves from every meeting controller, including ones replaced on an engine reload.
    public void WaitRecordingArchives() => WaitRecordingSavesAsync().GetAwaiter().GetResult();

    /// Marks whether a locally archived audio file is available for click-to-replay verification.
    public void SetHasAudio(string id, bool hasAudio)
    {
        Mutate(id, s => s.HasAudio = hasAudio);
        SaveNow(id);
    }

    /// Saves personal scratchpad notes for a meeting (blank clears the field).
    public void SetUserNotes(string id, string? notes)
    {
        Mutate(id, s =>
        {
            var clean = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
            s.UserNotes = clean;
        });
        SaveNow(id);
    }

    public void Rename(string id, string title) => Mutate(id, s =>
    {
        var previousTitle = s.DisplayTitle;
        s.Title = title.Trim();
        s.Renamed = true;
        s.TitleUpdatedAt = MonotonicUtcSecond(s.TitleUpdatedAt);
        RenameRecording(s, previousTitle);
    });

    /// The user named a voice ("" = plain 发言人 N, turning down the AI's guess).
    public void SetVoiceName(string id, int voice, string name) => Mutate(id, s =>
    {
        s.VoiceNames ??= new();
        s.VoiceNames[voice.ToString()] = name.Trim();
    });

    /// Reassigns a single transcript line to another speaker ("me", an existing voice id, or a newly
    /// created named speaker when `voice` is null and `newSpeakerName` is provided). Returns true if changed.
    public bool ReassignLineSpeaker(string id, string lineId, string speaker, int? voice, string? newSpeakerName = null)
    {
        var changed = false;
        Mutate(id, s =>
        {
            var line = s.Lines.FirstOrDefault(l => l.Id == lineId);
            if (line == null) return;
            var targetSpeaker = string.Equals(speaker, "me", StringComparison.OrdinalIgnoreCase) ? "me" : "them";
            int? targetVoice = null;
            if (targetSpeaker == "them")
            {
                var trimmedName = newSpeakerName?.Trim() ?? "";
                if (voice is { } existingVoice)
                {
                    targetVoice = existingVoice;
                    if (trimmedName.Length > 0)
                    {
                        s.VoiceNames ??= new();
                        s.VoiceNames[existingVoice.ToString()] = trimmedName;
                    }
                }
                else if (trimmedName.Length > 0)
                {
                    // Reuse existing speaker if the typed name matches one already in this meeting.
                    if (SpeakerLabels.NamedAlike(s, -1, trimmedName) is { } existing)
                    {
                        targetVoice = existing;
                    }
                    else
                    {
                        targetVoice = SpeakerLabels.NextVoiceId(s);
                        s.VoiceNames ??= new();
                        s.VoiceNames[targetVoice.Value.ToString()] = trimmedName;
                    }
                }
            }
            if (line.Speaker == targetSpeaker && line.Voice == targetVoice) return;
            line.Speaker = targetSpeaker;
            line.Voice = targetVoice;
            changed = true;
        });
        if (changed) SaveNow(id);
        return changed;
    }

    /// Updates a single transcript line's source text (and optionally translation), clearing stale
    /// glossary highlight spans when `Src` changes. Rejects blank `Src` and skips disk writes on no-op.
    public bool UpdateLineText(string id, string lineId, string src, string? dst = null)
    {
        if (string.IsNullOrWhiteSpace(lineId)) return false;
        var cleanSrc = src?.Trim() ?? "";
        if (cleanSrc.Length == 0) return false;
        var changed = false;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            var line = s?.Lines.FirstOrDefault(l => l.Id == lineId);
            if (line == null) return false;
            if (!string.Equals(line.Src, cleanSrc, StringComparison.Ordinal))
            {
                line.Src = cleanSrc;
                // Source text was edited manually; old glossary fix spans no longer match.
                line.Fixes = null;
                changed = true;
            }
            if (dst != null)
            {
                var cleanDst = dst.Trim();
                var nextDst = cleanDst.Length == 0 ? null : cleanDst;
                if (!string.Equals(line.Dst, nextDst, StringComparison.Ordinal))
                {
                    line.Dst = nextDst;
                    changed = true;
                }
            }
            if (changed) dirty.Add(id);
        }
        if (!changed) return false;
        SaveNow(id);
        Changed?.Invoke();
        return true;
    }

    /// Removes a single transcript line by id and persists immediately when removed.
    public bool DeleteLine(string id, string lineId)
    {
        if (string.IsNullOrWhiteSpace(lineId)) return false;
        var removed = false;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return false;
            removed = s.Lines.RemoveAll(l => l.Id == lineId) > 0;
            if (removed) dirty.Add(id);
        }
        if (!removed) return false;
        SaveNow(id);
        Changed?.Invoke();
        return true;
    }

    /// Returns the lines at or after `cutoffSeconds`, or starting at `fromLineId` when present so
    /// two lines sharing the exact same timestamp keep earlier lines intact.
    public static List<TranscriptLine> LinesAtOrAfter(IReadOnlyList<TranscriptLine> lines, double cutoffSeconds, string? fromLineId = null)
    {
        if (!string.IsNullOrWhiteSpace(fromLineId))
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (string.Equals(lines[i].Id, fromLineId, StringComparison.Ordinal))
                    return lines.Skip(i).ToList();
            }
        }
        var minT = Math.Max(0, cutoffSeconds) - 1e-6;
        return lines.Where(l => l.T >= minT).ToList();
    }

    /// Removes multiple transcript lines by id in one atomic save and notification.
    public int DeleteLines(string id, IEnumerable<string> lineIds)
    {
        var set = lineIds.Where(x => !string.IsNullOrWhiteSpace(x)).ToHashSet(StringComparer.Ordinal);
        if (set.Count == 0) return 0;
        var removed = 0;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return 0;
            removed = s.Lines.RemoveAll(l => set.Contains(l.Id));
            if (removed > 0) dirty.Add(id);
        }
        if (removed == 0) return 0;
        SaveNow(id);
        Changed?.Invoke();
        return removed;
    }

    /// Removes transcript lines at or after `cutoffSeconds` (or from `fromLineId`), optionally
    /// shortening `EndedAt` to match the cutoff (never shorter than remaining lines).
    public int DeleteLinesAfter(string id, double cutoffSeconds, string? fromLineId = null, bool shortenEndedAt = false)
    {
        var removed = 0;
        var endedChanged = false;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return 0;
            var targets = LinesAtOrAfter(s.Lines, cutoffSeconds, fromLineId);
            if (targets.Count > 0)
            {
                var set = targets.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
                removed = s.Lines.RemoveAll(l => set.Contains(l.Id));
            }
            if (shortenEndedAt && id != LiveId && s.EndedAt != null)
            {
                var minAllowed = s.Lines.Count > 0
                    ? Math.Max(Math.Max(0, cutoffSeconds), s.Lines.Max(l => l.End ?? l.T))
                    : Math.Max(0, cutoffSeconds);
                var targetEnd = s.StartedAt.ToUniversalTime().AddSeconds(minAllowed);
                if (targetEnd < s.EndedAt.Value.ToUniversalTime() - TimeSpan.FromSeconds(0.5))
                {
                    s.EndedAt = targetEnd;
                    endedChanged = true;
                }
            }
            if (removed > 0 || endedChanged) dirty.Add(id);
        }
        if (removed == 0 && !endedChanged) return 0;
        SaveNow(id);
        Changed?.Invoke();
        return removed;
    }

    /// Shortens a finished meeting's `EndedAt` when local audio is trimmed, without cutting below remaining lines.
    public bool ShortenEndedAt(string id, double maxDurationSeconds)
    {
        var changed = false;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null || id == LiveId || s.EndedAt == null) return false;
            var minAllowed = s.Lines.Count > 0
                ? Math.Max(Math.Max(0, maxDurationSeconds), s.Lines.Max(l => l.End ?? l.T))
                : Math.Max(0, maxDurationSeconds);
            var targetEnd = s.StartedAt.ToUniversalTime().AddSeconds(minAllowed);
            if (targetEnd < s.EndedAt.Value.ToUniversalTime() - TimeSpan.FromSeconds(0.5))
            {
                s.EndedAt = targetEnd;
                dirty.Add(id);
                changed = true;
            }
        }
        if (!changed) return false;
        SaveNow(id);
        Changed?.Invoke();
        return true;
    }

    /// Stores a guessed speaker name (e.g. from the global voiceprint library) unless overridden by user.
    public void SetVoiceGuess(string id, int voice, VoiceGuess guess) => Mutate(id, s =>
    {
        s.VoiceGuesses ??= new();
        s.VoiceGuesses[voice.ToString()] = guess;
    });

    /// Stores the latest normalized voiceprint centroid for `voice` (never raw audio).
    public void SetVoiceVector(string id, int voice, float[] vector)
    {
        var norm = VoiceLibrary.Normalize(vector);
        if (norm == null) return;
        Mutate(id, s =>
        {
            s.VoiceVectors ??= new();
            s.VoiceVectors[voice.ToString()] = norm;
        });
    }

    /// A snapshot of a meeting safe to read on any thread (lines copied).
    public Session? Snapshot(string id)
    {
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            return s == null ? null : new Session
            {
                Id = s.Id, Title = s.Title, StartedAt = s.StartedAt, EndedAt = s.EndedAt, Lines = s.Lines.ToList(),
                HasAudio = s.HasAudio, Notes = s.Notes, Cleaned = s.Cleaned, Renamed = s.Renamed, TitleUpdatedAt = s.TitleUpdatedAt, TemplateId = s.TemplateId,
                VoiceNames = s.VoiceNames == null ? null : new(s.VoiceNames),
                VoiceGuesses = s.VoiceGuesses == null ? null : new(s.VoiceGuesses),
                SpeakerDisplay = s.SpeakerDisplay,
                UserNotes = s.UserNotes,
                VoiceVectors = s.VoiceVectors == null ? null : s.VoiceVectors.ToDictionary(kv => kv.Key, kv => (float[])kv.Value.Clone()),
                Snapshots = s.Snapshots?.Select(x => new MeetingSnapshot
                {
                    Id = x.Id, T = x.T, FileName = x.FileName, Caption = x.Caption, CreatedAt = x.CreatedAt,
                }).ToList(),
            };
        }
    }

    public void Delete(string id)
    {
        var removed = false;
        try
        {
            lock (gate)
            {
                RequireSession(id);
                if (LiveId == id) throw new InvalidOperationException("The live meeting cannot be deleted.");
                // Resolve the known meeting before touching any path or sidecar entry.
                var folder = Folder(id);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                sessions.RemoveAll(s => s.Id == id);
                dirty.Remove(id);
                removed = true;
                RemoveOrganization(id);
            }
        }
        finally
        {
            if (removed) Changed?.Invoke();
        }
    }

    /// Inserts or replaces a completed meeting from cloud sync while preserving its exact ID.
    /// Never overwrites an active live meeting.
    public bool UpsertSynced(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(session.Id) || session.EndedAt == null || session.Lines.Count == 0)
            return false;
        if (session.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || session.Id.Contains('/') || session.Id.Contains('\\'))
            return false;

        var copy = JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(session, Json.Options), Json.Options)!;
        var json = JsonSerializer.Serialize(copy, Json.Options);
        lock (gate)
        {
            if (LiveId == copy.Id) return false;
            Directory.CreateDirectory(Folder(copy.Id));
            var file = Path.Combine(Folder(copy.Id), "session.json");
            File.WriteAllText(file + ".tmp", json);
            File.Move(file + ".tmp", file, true);
            sessions.RemoveAll(s => s.Id == copy.Id);
            sessions.Add(copy);
            sessions.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));
            dirty.Remove(copy.Id);
        }
        Changed?.Invoke();
        return true;
    }

    /// Removes a meeting deleted on another synced device; ignores missing or currently live meetings.
    public bool DeleteSynced(string id)
    {
        var removed = false;
        lock (gate)
        {
            if (LiveId == id) return false;
            if (!sessions.Any(s => s.Id == id)) return false;
            var folder = Folder(id);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            sessions.RemoveAll(s => s.Id == id);
            dirty.Remove(id);
            RemoveOrganization(id);
            removed = true;
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    private void ScheduleSave()
    {
        lock (gate)
        {
            saveTimer ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
            saveTimer.Change(2000, Timeout.Infinite);
        }
    }

    public void Flush()
    {
        string[] ids;
        lock (gate)
        {
            ids = dirty.ToArray();
            dirty.Clear();
        }
        foreach (var id in ids) SaveNow(id);
    }

    public void SaveNow(string id)
    {
        string json;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return;
            json = JsonSerializer.Serialize(s, Json.Options);
            dirty.Remove(id);
        }
        try
        {
            Directory.CreateDirectory(Folder(id));
            var file = Path.Combine(Folder(id), "session.json");
            // Write then swap, so a crash mid-save never leaves half a file.
            File.WriteAllText(file + ".tmp", json);
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception e)
        {
            Log.Debug($"store: save failed {e.GetType().Name}");
        }
    }
}

/// Plain text and Markdown exports of a meeting.
public static class TranscriptExport
{
    /// The built-in proofreading terms do not count as notes body in an export.
    public static bool HasNotesBody(MeetingNotes? notes) => notes != null &&
        (!string.IsNullOrWhiteSpace(notes.Summary) || notes.Topics.Count > 0 || notes.Parts().Any(part => part.Items.Count > 0));

    /// Preserve existing exports, but skip a file whose only content would have been the proofreading terms.
    public static bool CanExportMarkdown(Session s) =>
        s.Notes is not { Terms.Count: > 0 } || s.Lines.Count > 0 || s.Cleaned is { Paragraphs.Count: > 0 } ||
        !string.IsNullOrWhiteSpace(s.UserNotes) || s.Snapshots is { Count: > 0 } || HasNotesBody(s.Notes);

    public static string Clock(double t)
    {
        var s = Math.Max(0, (int)t);
        return s >= 3600 ? $"{s / 3600}:{s % 3600 / 60:00}:{s % 60:00}" : $"{s / 60:00}:{s % 60:00}";
    }

    /// Parses `mm:ss[.fff]` or `h:mm:ss[.fff]` (accepting full-width `：`) into non-negative seconds.
    public static bool TryParseClock(string? text, out double seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace('：', ':');
        var parts = normalized.Split(':');
        if (parts.Length is not (2 or 3)) return false;
        var hasHours = parts.Length == 3;
        var hours = 0;
        if (hasHours && (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours) || hours < 0))
            return false;
        var minIdx = hasHours ? 1 : 0;
        if (!int.TryParse(parts[minIdx], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) || minutes < 0)
            return false;
        if (hasHours && minutes >= 60) return false;
        if (!double.TryParse(parts[minIdx + 1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var sec)
            || !double.IsFinite(sec) || sec < 0 || sec >= 60)
            return false;
        seconds = hours * 3600.0 + minutes * 60.0 + sec;
        return double.IsFinite(seconds);
    }

    public static string Markdown(Session s, SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name)
    {
        if (!CanExportMarkdown(s)) return "";

        var sb = new System.Text.StringBuilder();
        var start = s.StartedAt.ToLocalTime();
        var mode = SpeakerLabels.DisplayModeOf(s, defaultDisplay);
        // Every time is a real clock time: the meeting's start plus the seconds in.
        string At(double seconds) => NotesPrompt.ClockAt(start, seconds);
        sb.AppendLine($"# {s.DisplayTitle}");
        sb.AppendLine();
        var end = s.EndedAt?.ToLocalTime();
        sb.AppendLine($"{NotesPrompt.When(start)}{(end != null ? $" – {end:HH:mm}" : "")} · 时长 {Clock(s.Duration.TotalSeconds)}");
        sb.AppendLine();
        if (s.Notes is { } written && HasNotesBody(written))
        {
            var n = SpeakerLabels.FormatNotes(written, SpeakerLabels.Names(s), mode);
            sb.AppendLine("## 纪要");
            sb.AppendLine();
            if (n.Summary.Length > 0)
            {
                sb.AppendLine($"> {n.Summary}");
                sb.AppendLine();
            }
            if (n.Topics.Count > 0)
            {
                sb.AppendLine("### 议题");
                sb.AppendLine();
                foreach (var t in n.Topics)
                {
                    sb.AppendLine(t.Sections is { Count: > 0 } ? $"#### {At(t.Start)} {t.Title}" : $"**{At(t.Start)} {t.Title}**");
                    if (!string.IsNullOrEmpty(t.Summary)) sb.AppendLine($"{t.Summary}");
                    for (var i = 0; i < t.Points.Count; i++)
                        sb.AppendLine($"- {t.Points[i]}{(t.PointTime(i) is { } pt ? $"（{At(pt)}）" : "")}");
                    if (t.Fishbone is { } f)
                    {
                        sb.AppendLine($"- 原因分析：{f.Question}");
                        foreach (var b in f.Branches) sb.AppendLine($"  - {b.Label}：{b.Detail}");
                    }
                    sb.AppendLine();
                    WriteSections(t.Sections ?? [], "#####");
                }
            }
            WriteSections(n.Parts(), "###");

            void WriteSections(IEnumerable<NoteSection> sections, string heading)
            {
                foreach (var part in sections.Where(p => p.Items.Count > 0))
                {
                    sb.AppendLine($"{heading} {part.Title}");
                    sb.AppendLine();
                    string Evidence(NoteItem item) => part.Owner != null && item.T is { } t ? $"（{At(t)}）" : "";
                    if (part.Style == "todo")
                    {
                        var columns = new List<(string Title, Func<NoteItem, string?> Value)> { ("事项", i => i.Text + Evidence(i)) };
                        if (part.Owner != false) columns.Add(("负责人", i => i.Owner));
                        if (part.Due != false) columns.Add(("截止时间", i => i.Due));
                        sb.AppendLine($"| {string.Join(" | ", columns.Select(c => c.Title))} |");
                        sb.AppendLine($"|{string.Concat(columns.Select(_ => "---|"))}");
                        foreach (var item in part.Items)
                            sb.AppendLine($"| {string.Join(" | ", columns.Select(c => (c.Value(item) ?? "—").Replace("|", @"\|")))} |");
                    }
                    else
                    {
                        foreach (var item in part.Items)
                        {
                            var extra = new[] { item.Owner, item.Due }.Where(x => !string.IsNullOrEmpty(x)).ToList();
                            sb.AppendLine($"- {item.Text}{(extra.Count > 0 ? $"（{string.Join("，", extra)}）" : "")}{Evidence(item)}");
                        }
                    }
                    sb.AppendLine();
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(s.UserNotes))
        {
            sb.AppendLine("## 我的笔记");
            sb.AppendLine();
            sb.AppendLine(s.UserNotes.Trim());
            sb.AppendLine();
        }
        if (s.Snapshots is { Count: > 0 })
        {
            sb.AppendLine("## 会议截图");
            sb.AppendLine();
            foreach (var snap in s.Snapshots.OrderBy(x => x.T))
            {
                sb.AppendLine($"- **{At(snap.T)}** `snapshots/{snap.FileName}`");
                sb.AppendLine($"  ![{At(snap.T)}](snapshots/{snap.FileName})");
                if (!string.IsNullOrWhiteSpace(snap.Caption))
                    sb.AppendLine($"  > {snap.Caption.Replace("\n", "\n  > ")}");
            }
            sb.AppendLine();
        }
        if (s.Cleaned is { Paragraphs.Count: > 0 })
        {
            sb.AppendLine("## 整理稿");
            sb.AppendLine();
            AppendCleaned(sb, s, mode, markdown: true);
        }
        sb.AppendLine("## 逐字稿");
        sb.AppendLine();
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        foreach (var l in s.Lines)
        {
            var who = SpeakerLabels.Who(l, numbers, names, mode);
            var star = l.Starred == true ? "★ " : "";
            sb.AppendLine($"{star}**{At(l.T)} {who}** {l.Src}  ");
            if (!string.IsNullOrEmpty(l.Dst)) sb.AppendLine($"> {l.Dst}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// 整理稿 alone: Markdown, or plain text when `markdown` is false. Empty when none was written.
    public static string Cleaned(Session s, SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name, bool markdown = true)
    {
        var sb = new System.Text.StringBuilder();
        if (s.Cleaned is not { Paragraphs.Count: > 0 }) return "";
        var start = s.StartedAt.ToLocalTime();
        var end = s.EndedAt?.ToLocalTime();
        sb.AppendLine(markdown ? $"# {s.DisplayTitle} · 整理稿" : $"{s.DisplayTitle} · 整理稿");
        sb.AppendLine();
        sb.AppendLine($"{NotesPrompt.When(start)}{(end != null ? $" – {end:HH:mm}" : "")} · 时长 {Clock(s.Duration.TotalSeconds)}");
        sb.AppendLine();
        AppendCleaned(sb, s, SpeakerLabels.DisplayModeOf(s, defaultDisplay), markdown);
        return sb.ToString();
    }

    /// The speaker a 整理稿 paragraph shows: its first line's.
    public static string CleanedWho(Session s, CleanParagraph p, IReadOnlyDictionary<string, int> numbers, IReadOnlyDictionary<int, string> names,
        SpeakerDisplayMode mode, Func<int, string>? numbered = null, string? meLabel = null, string? fallbackLabel = null)
    {
        var first = p.Lines.Count > 0 ? s.Lines.FirstOrDefault(l => l.Id == p.Lines[0]) : null;
        return first == null ? (fallbackLabel ?? "发言人") : SpeakerLabels.Who(first, numbers, names, mode, numbered, meLabel, fallbackLabel);
    }

    private static void AppendCleaned(System.Text.StringBuilder sb, Session s, SpeakerDisplayMode mode, bool markdown)
    {
        var start = s.StartedAt.ToLocalTime();
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        foreach (var p in s.Cleaned!.Paragraphs)
        {
            var who = CleanedWho(s, p, numbers, names, mode);
            var at = NotesPrompt.ClockAt(start, p.T);
            sb.AppendLine(markdown ? $"**{at} {who}**  " : $"[{at}] {who}");
            sb.AppendLine(p.Text);
            if (p.Flags is { Count: > 0 } flags)
                foreach (var f in flags)
                    sb.AppendLine(markdown ? $"> 待确认：{f.Text}{(f.Note.Length > 0 ? $" — {f.Note}" : "")}" : $"  待确认：{f.Text}{(f.Note.Length > 0 ? $" — {f.Note}" : "")}");
            sb.AppendLine();
        }
    }

    public enum SubtitleTrack
    {
        Bilingual,
        SourceOnly,
        TranslationOnly,
    }

    /// Exports SubRip (.srt) subtitles with monotonic non-overlapping cue timestamps.
    public static string Srt(
        Session s,
        SubtitleTrack track = SubtitleTrack.Bilingual,
        bool includeSpeaker = false,
        SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name) =>
        BuildSubtitles(s, vtt: false, track, includeSpeaker, defaultDisplay);

    /// Exports WebVTT (.vtt) subtitles with monotonic non-overlapping cue timestamps.
    public static string Vtt(
        Session s,
        SubtitleTrack track = SubtitleTrack.Bilingual,
        bool includeSpeaker = false,
        SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name) =>
        BuildSubtitles(s, vtt: true, track, includeSpeaker, defaultDisplay);

    private static string BuildSubtitles(
        Session s,
        bool vtt,
        SubtitleTrack track,
        bool includeSpeaker,
        SpeakerDisplayMode defaultDisplay)
    {
        var sb = new System.Text.StringBuilder();
        if (vtt)
        {
            sb.Append("WEBVTT\n\n");
        }

        var lines = s.Lines.Where(l => !string.IsNullOrWhiteSpace(l.Src) || !string.IsNullOrWhiteSpace(l.Dst)).ToList();
        if (lines.Count == 0) return sb.ToString();

        var mode = SpeakerLabels.DisplayModeOf(s, defaultDisplay);
        var numbers = includeSpeaker ? SpeakerLabels.Numbers(s.Lines) : null;
        var names = includeSpeaker ? SpeakerLabels.Names(s) : null;

        var cueIndex = 0;
        var lastEnd = 0.0;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            var src = CleanCueLine(l.Src);
            var dst = CleanCueLine(l.Dst);

            var payload = new List<string>(2);
            switch (track)
            {
                case SubtitleTrack.SourceOnly:
                    if (src.Length > 0) payload.Add(src);
                    else if (dst.Length > 0) payload.Add(dst);
                    break;
                case SubtitleTrack.TranslationOnly:
                    if (dst.Length > 0) payload.Add(dst);
                    else if (src.Length > 0) payload.Add(src);
                    break;
                default:
                    if (src.Length > 0) payload.Add(src);
                    if (dst.Length > 0 && !string.Equals(dst, src, StringComparison.Ordinal)) payload.Add(dst);
                    break;
            }
            if (payload.Count == 0) continue;

            if (includeSpeaker && numbers != null && names != null)
            {
                var who = SpeakerLabels.Who(l, numbers, names, mode);
                if (!string.IsNullOrWhiteSpace(who)) payload[0] = $"{who}: {payload[0]}";
            }

            var start = Math.Max(0.0, l.T);
            if (start < lastEnd) start = lastEnd;

            double end;
            if (l.End is { } explicitEnd && explicitEnd > start + 0.2)
            {
                end = explicitEnd;
            }
            else
            {
                var estimate = Math.Clamp(payload[0].Length * 0.14, 1.5, 5.0);
                end = start + estimate;
            }

            if (i + 1 < lines.Count)
            {
                var nextStart = Math.Max(0.0, lines[i + 1].T);
                if (nextStart > start + 0.3 && end > nextStart)
                    end = nextStart;
            }
            if (end <= start + 0.2) end = start + 0.5;
            lastEnd = end;

            cueIndex++;
            if (!vtt) sb.Append(cueIndex).Append('\n');
            sb.Append(FormatSubtitleTime(start, vtt))
              .Append(" --> ")
              .Append(FormatSubtitleTime(end, vtt))
              .Append('\n');
            foreach (var row in payload)
                sb.Append(row).Append('\n');
            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string CleanCueLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace("-->", "->").Trim();
    }

    private static string FormatSubtitleTime(double seconds, bool vtt)
    {
        var totalMs = (long)Math.Round(Math.Max(0.0, seconds) * 1000.0, MidpointRounding.AwayFromZero);
        var ms = totalMs % 1000;
        var totalSec = totalMs / 1000;
        var sec = totalSec % 60;
        var min = (totalSec / 60) % 60;
        var hr = totalSec / 3600;
        var sep = vtt ? '.' : ',';
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{hr:00}:{min:00}:{sec:00}{sep}{ms:000}");
    }
}
