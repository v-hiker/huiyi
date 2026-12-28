using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuiYi.Cli;

/// Text, JSON, SRT, VTT and Markdown renderers for what the command-line tool prints.
public static class CliFormat
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// Indented camelCase JSON with CJK and emoji left readable.
    public static string Json(object value) => JsonSerializer.Serialize(value, JsonOptions);

    /// A transcript as `txt`, `md`, `srt`, `vtt` or `json`.
    public static string Transcript(Session s, string format)
    {
        switch (format.ToLowerInvariant())
        {
            case "md": return TranscriptExport.Markdown(s);
            case "srt": return TranscriptExport.Srt(s);
            case "vtt": return TranscriptExport.Vtt(s);
            case "json": return Json(TranscriptRows(s));
            case "txt": return TranscriptText(s);
            default: throw new ArgumentException($"Unknown transcript format: {format}", nameof(format));
        }
    }

    private static string Who(Session s, TranscriptLine l, Dictionary<string, int> numbers, Dictionary<int, string> names) =>
        SpeakerLabels.Who(l, numbers, names, SpeakerLabels.DisplayModeOf(s, SpeakerDisplayMode.Name));

    private static object TranscriptRows(Session s)
    {
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        return s.Lines.Select(l => new
        {
            l.Id, l.T, l.End, Speaker = Who(s, l, numbers, names), Text = l.Src, Translation = l.Dst, Starred = l.Starred,
        }).ToList();
    }

    private static string TranscriptText(Session s)
    {
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var sb = new StringBuilder();
        foreach (var l in s.Lines)
        {
            sb.Append('[').Append(TranscriptExport.Clock(l.T)).Append("] ").Append(Who(s, l, numbers, names)).Append(": ")
              .Append(l.Src).Append('\n');
            if (!string.IsNullOrEmpty(l.Dst)) sb.Append("    ").Append(l.Dst).Append('\n');
        }
        return sb.ToString();
    }

    /// A meeting's notes as `txt`, `md` or `json`. No body yields empty text; JSON keeps the proofreading terms.
    public static string Notes(Session s, string format)
    {
        var normalizedFormat = format.ToLowerInvariant();
        var notes = s.Notes is { IsEmpty: false } n && (normalizedFormat == "json" || TranscriptExport.HasNotesBody(n))
            ? SpeakerLabels.FormatNotes(n, SpeakerLabels.Names(s), SpeakerLabels.DisplayModeOf(s, SpeakerDisplayMode.Name))
            : null;
        switch (normalizedFormat)
        {
            case "json": return Json(notes ?? new MeetingNotes());
            case "md": return notes == null ? "" : NotesText(s, notes, markdown: true);
            case "txt": return notes == null ? "" : NotesText(s, notes, markdown: false);
            default: throw new ArgumentException($"Unknown notes format: {format}", nameof(format));
        }
    }

    private static string NotesText(Session s, MeetingNotes n, bool markdown)
    {
        var sb = new StringBuilder();
        var start = s.StartedAt.ToLocalTime();
        string At(double seconds) => NotesPrompt.ClockAt(start, seconds);
        string H(string text) => markdown ? $"## {text}" : $"【{text}】";
        sb.Append(markdown ? "# " : "").Append(s.DisplayTitle).Append("\n\n");
        if (n.Summary.Length > 0) sb.Append(H("摘要")).Append('\n').Append(n.Summary).Append("\n\n");
        if (n.Topics.Count > 0)
        {
            sb.Append(H("议题")).Append('\n');
            foreach (var t in n.Topics)
            {
                var head = $"{At(t.Start)} {t.Title}";
                var sections = t.Sections ?? [];
                if (markdown && sections.Count > 0) sb.Append("\n### ").Append(head).Append('\n');
                else sb.Append("- ").Append(markdown ? $"**{head}**" : head).Append('\n');
                if (!string.IsNullOrEmpty(t.Summary)) sb.Append("  ").Append(t.Summary).Append('\n');
                for (var i = 0; i < t.Points.Count; i++)
                {
                    sb.Append("  - ").Append(t.Points[i]);
                    if (t.PointTime(i) is { } time) sb.Append('（').Append(At(time)).Append('）');
                    sb.Append('\n');
                }
                if (t.Fishbone is { } fishbone)
                {
                    sb.Append("  - 原因分析：").Append(fishbone.Question).Append('\n');
                    foreach (var branch in fishbone.Branches)
                        sb.Append("    - ").Append(branch.Label).Append('：').Append(branch.Detail).Append('\n');
                }
                foreach (var part in sections.Where(p => p.Items.Count > 0))
                {
                    sb.Append(markdown ? $"\n#### {part.Title}" : $"  【{part.Title}】").Append('\n');
                    foreach (var i in part.Items)
                        sb.Append(markdown ? "" : "  ").Append(ItemLine(i, part.Style == "todo", markdown)).Append('\n');
                }
            }
            sb.Append('\n');
        }
        foreach (var part in n.Parts().Where(p => p.Items.Count > 0))
        {
            sb.Append(H(part.Title)).Append('\n');
            foreach (var i in part.Items) sb.Append(ItemLine(i, part.Style == "todo", markdown)).Append('\n');
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    private static string ItemLine(NoteItem i, bool todo, bool markdown)
    {
        var extra = new[] { i.Owner, i.Due }.Where(x => !string.IsNullOrEmpty(x)).ToList();
        var tail = extra.Count > 0 ? $"（{string.Join("，", extra)}）" : "";
        var box = "";
        if (todo && i.Done == true) box = "[x] ";
        else if (todo) box = "[ ] ";
        return $"- {box}{i.Text}{tail}";
    }

    /// One tab-separated row of a listing: id, start time, duration, group, title.
    public static string MeetingRow(Session s, SessionGroup? g)
    {
        var when = s.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var duration = TranscriptExport.Clock(s.Duration.TotalSeconds);
        return $"{s.Id}\t{when}\t{duration}\t{g?.Name ?? "-"}\t{OneLine(s.DisplayTitle)}";
    }

    private static string OneLine(string text) => text.Replace('\t', ' ').Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
}
