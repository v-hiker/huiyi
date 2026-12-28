using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace HuiYi;

/// One aggregated action item surfaced across all meetings in the Global Todo Center.
public sealed record TodoEntry(
    string SessionId,
    string SessionTitle,
    DateTime MeetingStartedAt,
    string? GroupId,
    string GroupName,
    string Text,
    string? Owner,
    string? Due,
    DateTime? DueDate,
    bool Done,
    double? T);

/// Cross-meeting action item aggregator, date resolver, and RFC 5545 (.ics) calendar exporter.
public static partial class TodoCenter
{
    public static bool IsTodoSection(NoteSection section) =>
        string.Equals(section.Style, "todo", StringComparison.OrdinalIgnoreCase)
        || section.Owner == null && string.Equals(section.Key, "todos", StringComparison.OrdinalIgnoreCase);

    /// The key two copies of one action item share: trimmed text, owner and due ("" for a missing one). The same rule as
    /// SessionStore.SetTodoDone's match, so an item found here can be marked done by its text.
    public static string ItemKey(string? text, string? owner, string? due) =>
        $"{(text ?? "").Trim()}|{owner?.Trim() ?? ""}|{due?.Trim() ?? ""}";

    internal static IEnumerable<NoteItem> RawItems(MeetingNotes notes) => notes.AllParts()
        .Where(s => IsTodoSection(s) && s.Items != notes.Todos).SelectMany(s => s.Items).Concat(notes.Todos);

    /// A meeting's action items without repeats: todo-style sections first, then `Todos`. Notes usually hold every item
    /// twice (NotesEngine points `Todos` at the todos section, and after a reload they are separate copies), so items with
    /// the same ItemKey count once; the first copy is kept, and it is done when any copy is. Blank items are left out.
    /// The results are new objects with trimmed text, owner and due (null when blank): changing them changes nothing.
    public static List<NoteItem> Items(MeetingNotes notes)
    {
        var raw = RawItems(notes);

        var items = new List<NoteItem>();
        var byKey = new Dictionary<string, NoteItem>(StringComparer.Ordinal);
        foreach (var item in raw)
        {
            var text = (item.Text ?? "").Trim();
            if (text.Length == 0) continue;
            var key = ItemKey(text, item.Owner, item.Due);
            if (byKey.TryGetValue(key, out var first))
            {
                if (string.IsNullOrWhiteSpace(first.Id) && !string.IsNullOrWhiteSpace(item.Id)) first.Id = item.Id;
                if (item.DoneAt is { } ts && (first.DoneAt == null || ts > first.DoneAt.Value))
                {
                    first.Done = item.Done == true ? true : null;
                    first.DoneAt = ts;
                }
                else if (first.DoneAt == null && item.DoneAt == null && item.Done == true)
                {
                    first.Done = true;
                }
                continue;
            }
            var copy = new NoteItem
            {
                Id = string.IsNullOrWhiteSpace(item.Id) ? null : item.Id,
                Text = text,
                Owner = string.IsNullOrWhiteSpace(item.Owner) ? null : item.Owner.Trim(),
                Due = string.IsNullOrWhiteSpace(item.Due) ? null : item.Due.Trim(),
                Support = item.Support,
                T = item.T,
                Done = item.Done == true ? true : null,
                DoneAt = item.DoneAt,
            };
            byKey[key] = copy;
            items.Add(copy);
        }
        return items;
    }

    /// Aggregates deduplicated action items across meetings (unfinished first, nearest due date first, then newest meeting).
    public static List<TodoEntry> Collect(SessionStore store, bool includeArchived = false)
    {
        var groupNames = store.Groups.ToDictionary(g => g.Id, g => g.Name, StringComparer.Ordinal);
        var list = new List<TodoEntry>();

        foreach (var s in store.All)
        {
            if (!includeArchived && store.IsArchived(s.Id)) continue;
            if (s.Notes == null) continue;

            var gid = store.GroupOf(s.Id);
            var gName = gid != null && groupNames.TryGetValue(gid, out var gn) ? gn : "";
            var localStart = s.StartedAt.ToLocalTime();

            foreach (var item in Items(s.Notes))
            {
                var dueDate = ParseDueDate(item.Due, localStart);
                list.Add(new TodoEntry(
                    s.Id,
                    s.DisplayTitle,
                    s.StartedAt,
                    gid,
                    gName,
                    item.Text,
                    item.Owner,
                    item.Due,
                    dueDate,
                    item.Done == true,
                    item.T));
            }
        }

        return list
            .OrderBy(t => t.Done)
            .ThenBy(t => t.DueDate.HasValue ? 0 : 1)
            .ThenBy(t => t.DueDate ?? DateTime.MaxValue)
            .ThenByDescending(t => t.MeetingStartedAt)
            .ToList();
    }

    /// Parses common Chinese and ISO due-date strings ("11月6日（周三）", "2026-12-05", "12/05") relative to the meeting's local date.
    public static DateTime? ParseDueDate(string? due, DateTime referenceLocal)
    {
        if (string.IsNullOrWhiteSpace(due)) return null;
        var s = due.Trim();

        var iso = IsoDateRegex().Match(s);
        if (iso.Success
            && int.TryParse(iso.Groups[1].Value, out var y)
            && int.TryParse(iso.Groups[2].Value, out var m)
            && int.TryParse(iso.Groups[3].Value, out var d)
            && TryBuildDate(y, m, d, out var isoDt))
            return isoDt;

        var cn = CnDateRegex().Match(s);
        if (cn.Success
            && int.TryParse(cn.Groups[1].Value, out var cm)
            && int.TryParse(cn.Groups[2].Value, out var cd))
        {
            var year = referenceLocal.Year;
            if (TryBuildDate(year, cm, cd, out var dt))
            {
                // Roll to next year if e.g. a Dec meeting mentions Jan 5.
                if (dt < referenceLocal.Date.AddDays(-60) && TryBuildDate(year + 1, cm, cd, out var nextYear))
                    return nextYear;
                return dt;
            }
        }

        var slash = SlashDateRegex().Match(s);
        if (slash.Success
            && int.TryParse(slash.Groups[1].Value, out var sm)
            && int.TryParse(slash.Groups[2].Value, out var sd))
        {
            var year = referenceLocal.Year;
            if (TryBuildDate(year, sm, sd, out var dt))
            {
                if (dt < referenceLocal.Date.AddDays(-60) && TryBuildDate(year + 1, sm, sd, out var nextYear))
                    return nextYear;
                return dt;
            }
        }

        return null;
    }

    private static bool TryBuildDate(int year, int month, int day, out DateTime dt)
    {
        dt = default;
        if (year is < 2000 or > 2100 || month is < 1 or > 12 || day is < 1 or > 31) return false;
        if (day > DateTime.DaysInMonth(year, month)) return false;
        dt = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
        return true;
    }

    /// Exports action items as an RFC 5545 iCalendar (.ics) file compatible with Outlook, Windows, Apple, and Android calendars.
    public static string ExportIcs(IEnumerable<TodoEntry> items, string calendarName = "HuiYi Todos")
    {
        var sb = new StringBuilder();
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//HuiYi//Meeting Todos//ZH\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");
        sb.Append("X-WR-CALNAME:").Append(EscapeIcs(calendarName)).Append("\r\n");

        foreach (var item in items)
        {
            var startDate = (item.DueDate ?? item.MeetingStartedAt.ToLocalTime().Date.AddDays(1)).Date;
            var endDate = startDate.AddDays(1);
            var uidSeed = $"{item.SessionId}|{item.Text}|{item.Owner}|{item.Due}";
            var uidHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uidSeed))).ToLowerInvariant()[..16];

            var summary = string.IsNullOrWhiteSpace(item.Owner)
                ? item.Text
                : $"[{item.Owner}] {item.Text}";

            var descParts = new List<string> { $"来源会议：{item.SessionTitle}" };
            if (!string.IsNullOrWhiteSpace(item.Owner)) descParts.Add($"负责人：{item.Owner}");
            if (!string.IsNullOrWhiteSpace(item.Due)) descParts.Add($"截止：{item.Due}");
            if (!string.IsNullOrWhiteSpace(item.GroupName)) descParts.Add($"分组：{item.GroupName}");

            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append("UID:huiyi-todo-").Append(uidHash).Append("@huiyi.local\r\n");
            sb.Append("DTSTAMP:").Append(stamp).Append("\r\n");
            sb.Append("DTSTART;VALUE=DATE:").Append(startDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("DTEND;VALUE=DATE:").Append(endDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append("\r\n");
            sb.Append("SUMMARY:").Append(EscapeIcs(summary)).Append("\r\n");
            sb.Append("DESCRIPTION:").Append(EscapeIcs(string.Join("\n", descParts))).Append("\r\n");
            sb.Append("STATUS:").Append(item.Done ? "COMPLETED" : "CONFIRMED").Append("\r\n");
            sb.Append("END:VEVENT\r\n");
        }

        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    private static string EscapeIcs(string value) =>
        value.Replace("\\", "\\\\")
             .Replace(";", "\\;")
             .Replace(",", "\\,")
             .Replace("\r\n", "\\n")
             .Replace("\n", "\\n");

    [GeneratedRegex(@"(\d{4})[-/年](\d{1,2})[-/月](\d{1,2})")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(\d{1,2})\s*月\s*(\d{1,2})\s*[日号]?")]
    private static partial Regex CnDateRegex();

    [GeneratedRegex(@"(?<!\d)(\d{1,2})/(\d{1,2})(?!\d)")]
    private static partial Regex SlashDateRegex();
}
