using HuiYi.Cli;

namespace HuiYi.CommandLine;

/// One run of the tool: the parsed line, the data folder, and the commands that read it.
internal sealed partial class CliRun(CliParsed p, string roaming, string? dataGiven)
{
    private readonly CliParsed p = p;
    private readonly string roaming = roaming;
    private readonly string? dataGiven = dataGiven;
    private CliQuery? query;
    private CliQuery Query => query ??= new CliQuery(roaming);
    private bool AsJson => p.Has("json");

    private static void Out(string text) => StdOut.Line(text);

    private static string Time(DateTime t) =>
        t.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    private static string Iso(DateTime t) =>
        t.ToLocalTime().ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture);

    /// Runs one of the commands that read the data folder.
    public int RunRead()
    {
        // An empty listing would look like "no meetings": say why it is empty (a mistyped --data, a fresh install).
        if (p.Command is "list" or "search" or "todos" or "groups" && !Directory.Exists(roaming))
            Console.Error.WriteLine($"huiyi: no HuiYi data at {roaming}; open HuiYi once or pass --data");
        switch (p.Command)
        {
            case "list": return List();
            case "show": return Show();
            case "transcript": return Transcript();
            case "notes": return Notes();
            case "search": return Search();
            case "todos": return Todos();
            case "groups": return Groups();
            case "templates": return Templates();
            case "export": return Export();
            default: return Audio();
        }
    }

    private string NeedPositional(int index, string what)
    {
        if (p.Positional.Count <= index) throw new ExitException(CliExitCodes.Usage, $"missing {what} (try `huiyi {p.Command} --help`)");
        return p.Positional[index];
    }

    private int? IntOption(string name)
    {
        if (p.Value(name) is not { } text) return null;
        if (int.TryParse(text, out var n) && n >= 0) return n;
        throw new ExitException(CliExitCodes.Usage, $"--{name} must be a whole number");
    }

    private Session Meeting(string key)
    {
        var r = Query.Meeting(key);
        if (r.Value != null) return r.Value;
        if (r.Candidates.Count > 1)
        {
            foreach (var c in r.Candidates) Console.Error.WriteLine($"  {c.Id}\t{c.DisplayTitle}");
            throw new ExitException(CliExitCodes.NotFound, $"'{key}' matches {r.Candidates.Count} meetings; use a longer id");
        }
        throw new ExitException(CliExitCodes.NotFound, $"no meeting matches '{key}'");
    }

    private SessionGroup Group(string key)
    {
        var r = Query.Group(key);
        if (r.Value != null) return r.Value;
        if (r.Candidates.Count > 1)
        {
            foreach (var c in r.Candidates) Console.Error.WriteLine($"  {c.Id}\t{c.Name}");
            throw new ExitException(CliExitCodes.NotFound, $"'{key}' matches {r.Candidates.Count} groups");
        }
        throw new ExitException(CliExitCodes.NotFound, $"no group matches '{key}'");
    }

    private int List()
    {
        string? group = null;
        if (p.Value("group") is { } g) group = Group(g).Id;
        DateTime? since = null;
        if (p.Value("since") is { } text)
        {
            if (!DateTime.TryParseExact(text, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var day))
                throw new ExitException(CliExitCodes.Usage, "--since must look like 2026-01-31");
            since = day;
        }
        var filter = new CliFilter(group, p.Has("archived"), p.Has("all"), p.Value("search"), since, IntOption("limit"));
        var meetings = Query.Meetings(filter);
        if (AsJson)
        {
            var archived = Query.Meetings(new CliFilter(Archived: true)).Select(s => s.Id).ToHashSet();
            Out(CliFormat.Json(meetings.Select(s => new
            {
                s.Id, Title = s.DisplayTitle, StartedAt = Iso(s.StartedAt), DurationSeconds = (int)s.Duration.TotalSeconds,
                Group = Query.GroupFor(s)?.Name, HasNotes = s.Notes is { IsEmpty: false },
                HasAudio = s.HasAudio || Query.AudioFiles(s.Id).Count > 0,
                Archived = archived.Contains(s.Id),
            }).ToList()));
            return 0;
        }
        foreach (var s in meetings) Out(CliFormat.MeetingRow(s, Query.GroupFor(s)));
        return 0;
    }

    private int Show()
    {
        var s = Meeting(NeedPositional(0, "meeting id"));
        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var mode = SpeakerLabels.DisplayModeOf(s, SpeakerDisplayMode.Name);
        var speakers = s.Lines.Select(l => SpeakerLabels.Who(l, numbers, names, mode)).Where(x => x.Length > 0).Distinct().ToList();
        var group = Query.GroupFor(s)?.Name;
        var audio = Query.AudioFiles(s.Id);
        var archived = Query.Meetings(new CliFilter(Archived: true)).Any(m => m.Id == s.Id);
        var hasNotes = s.Notes is { IsEmpty: false };
        if (AsJson)
        {
            Out(CliFormat.Json(new
            {
                s.Id, Title = s.DisplayTitle, StartedAt = Iso(s.StartedAt), EndedAt = s.EndedAt is { } e ? Iso(e) : null,
                DurationSeconds = (int)s.Duration.TotalSeconds, Group = group, Archived = archived, s.TemplateId,
                Speakers = speakers, Lines = s.Lines.Count, HasNotes = hasNotes, Audio = audio,
            }));
            return 0;
        }
        Out($"id:        {s.Id}");
        Out($"title:     {s.DisplayTitle}");
        Out($"started:   {Time(s.StartedAt)}");
        if (s.EndedAt is { } end) Out($"ended:     {Time(end)}");
        Out($"duration:  {TranscriptExport.Clock(s.Duration.TotalSeconds)}");
        Out($"group:     {group ?? "-"}");
        Out($"archived:  {(archived ? "yes" : "no")}");
        Out($"template:  {s.TemplateId ?? "-"}");
        Out($"speakers:  {(speakers.Count > 0 ? string.Join(", ", speakers) : "-")}");
        Out($"lines:     {s.Lines.Count}");
        Out($"notes:     {(hasNotes ? "yes" : "no")}");
        foreach (var a in audio) Out($"audio:     {a}");
        return 0;
    }

    private string TranscriptFormat(string[] allowed, string fallback)
    {
        var f = (AsJson ? "json" : p.Value("format") ?? fallback).ToLowerInvariant();
        if (!allowed.Contains(f)) throw new ExitException(CliExitCodes.Usage, $"--format must be one of {string.Join(", ", allowed)}");
        return f;
    }

    private int Transcript()
    {
        var s = Meeting(NeedPositional(0, "meeting id"));
        var format = TranscriptFormat(["md", "txt", "srt", "vtt", "json"], "txt");
        StdOut.Write(CliFormat.Transcript(s, format));
        return 0;
    }

    private int Notes()
    {
        var s = Meeting(NeedPositional(0, "meeting id"));
        var format = TranscriptFormat(["md", "txt", "json"], "md");
        if (s.Notes is not { IsEmpty: false } notes) throw new ExitException(CliExitCodes.NotFound, $"meeting {s.Id} has no notes yet");
        if (format != "json" && !TranscriptExport.HasNotesBody(notes))
            throw new ExitException(CliExitCodes.NotFound, $"meeting {s.Id} has no notes body to export");
        StdOut.Write(CliFormat.Notes(s, format));
        return 0;
    }

    private int Search()
    {
        var hits = Query.Search(NeedPositional(0, "search text"), IntOption("limit") ?? 50);
        if (AsJson)
        {
            Out(CliFormat.Json(hits));
            return 0;
        }
        foreach (var h in hits) Out($"{h.MeetingId}\t[{TranscriptExport.Clock(h.T)}]\t{h.Speaker}\t{h.Text}");
        return 0;
    }

    private int Todos()
    {
        var id = p.Positional.Count > 0 ? Meeting(p.Positional[0]).Id : null;
        var items = Query.Todos(id, p.Has("all"));
        if (AsJson)
        {
            Out(CliFormat.Json(items));
            return 0;
        }
        foreach (var t in items)
        {
            var extra = new[] { t.Owner, t.Due }.Where(x => !string.IsNullOrEmpty(x));
            var tail = extra.Any() ? "\t" + string.Join(" ", extra) : "";
            Out($"{t.MeetingId}\t{t.Index}\t{(t.Done ? "[x]" : "[ ]")}\t{t.Text}{tail}");
        }
        return 0;
    }

    private int Groups()
    {
        var groups = Query.Groups();
        if (AsJson) Out(CliFormat.Json(groups.Select(g => new { g.Group.Id, g.Group.Name, Count = g.Count }).ToList()));
        else foreach (var g in groups) Out($"{g.Group.Id}\t{g.Group.Name}\t{g.Count}");
        return 0;
    }

    private int Templates()
    {
        var all = Query.Templates();
        if (AsJson) Out(CliFormat.Json(all.Select(t => new { t.Id, t.Name }).ToList()));
        else foreach (var t in all) Out($"{t.Id}\t{t.Name}");
        return 0;
    }

    private int Audio()
    {
        var s = Meeting(NeedPositional(0, "meeting id"));
        var files = Query.AudioFiles(s.Id);
        if (AsJson) Out(CliFormat.Json(files));
        else foreach (var f in files) Out(f);
        return 0;
    }

    private int Export()
    {
        var s = Meeting(NeedPositional(0, "meeting id"));
        var format = (p.Value("format") ?? "").ToLowerInvariant();
        string[] formats = ["md", "docx", "html", "html-images", "txt", "srt", "vtt", "json"];
        if (!formats.Contains(format)) throw new ExitException(CliExitCodes.Usage, $"--format must be one of {string.Join(", ", formats)}");
        var target = p.Value("o") ?? throw new ExitException(CliExitCodes.Usage, "export needs -o PATH");
        if ((format == "docx" && !WordExport.CanExport(s)) || (format is "md" or "html" or "html-images" && !TranscriptExport.CanExportMarkdown(s)) ||
            (format == "txt" && s.Lines.Count == 0 && s.Notes is { Terms.Count: > 0 } && !TranscriptExport.HasNotesBody(s.Notes)))
            throw new ExitException(CliExitCodes.NotFound, $"meeting {s.Id} has no content to export");
        byte[] bytes;
        if (format == "docx") bytes = WordExport.Create(s);
        else if (format is "html" or "html-images")
            bytes = HtmlExport.Create(s, sessionFolder: format == "html-images" ? Path.Combine(roaming, "Sessions", s.Id) : null);
        else if (format == "md") bytes = new System.Text.UTF8Encoding(false).GetBytes(TranscriptExport.Markdown(s));
        else bytes = new System.Text.UTF8Encoding(false).GetBytes(CliFormat.Transcript(s, format));
        var full = Path.GetFullPath(target);
        try
        {
            File.WriteAllBytes(full, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ExitException(CliExitCodes.Failed, $"could not write {full}: {e.Message}");
        }
        if (AsJson) Out(CliFormat.Json(new { Path = full, Format = format, Bytes = bytes.Length, MeetingId = s.Id }));
        else Out(full);
        return 0;
    }
}
