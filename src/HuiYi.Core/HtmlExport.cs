using System.Net;
using HuiYi.Localization;

namespace HuiYi;

/// A standalone meeting record. All user and model output is plain text, including Markdown.
public static class HtmlExport
{
    // A null folder means text only. Never resolve an attachment relative to the working directory.
    public static byte[] Create(Session s, SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name, string? sessionFolder = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new StreamWriter(buffer)) Write(writer, s, defaultDisplay, sessionFolder);
        return buffer.ToArray();
    }

    public static void Write(TextWriter html, Session s, SpeakerDisplayMode defaultDisplay, string? sessionFolder)
    {
        if (!TranscriptExport.CanExportMarkdown(s)) return;

        var start = s.StartedAt.ToLocalTime();
        var mode = SpeakerLabels.DisplayModeOf(s, defaultDisplay);
        var names = SpeakerLabels.Names(s);
        var numbers = SpeakerLabels.Numbers(s);
        string At(double seconds) => NotesPrompt.ClockAt(start, seconds);
        string Numbered(int n) => L.F("发言人 {0}", n);
        static string E(string? text) => WebUtility.HtmlEncode(text) ?? "";

        var imagePolicy = sessionFolder == null ? "" : " img-src data:;";
        html.WriteLine($$"""
            <!doctype html>
            <html lang="{{E(L.Language)}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline';{{imagePolicy}}">
            <title>{{E(s.DisplayTitle)}}</title>
            <style>{{Styles}}</style>
            </head>
            <body>
            <h1>{{E(s.DisplayTitle)}}</h1>
            """);

        var minutes = (int)Math.Round(s.Duration.TotalMinutes);
        var duration = minutes < 1 ? L.T("不到 1 分钟") : L.F("{0} 分钟", minutes);
        var meta = L.F("{0:yyyy年M月d日 HH:mm} · 时长 {1} · {2} 句{3}", start, duration, s.Lines.Count, "");
        html.WriteLine($"<header><div>{E(meta)}</div>");
        var voices = SpeakerLabels.VoiceNumbers(s);
        if (voices.Count > 0)
        {
            var preview = voices.Values.Order().Take(3).Select(n => SpeakerLabels.Format(n, names.GetValueOrDefault(n), mode, Numbered));
            var extra = voices.Count > 3 ? $" +{voices.Count - 3}" : "";
            html.WriteLine($"<div>{E(L.F("发言人 · {0} 人", voices.Count))}　<span>{E(string.Join(" · ", preview))}{extra}</span></div>");
        }
        html.WriteLine("</header>");

        // Native radio controls keep the standalone file keyboard accessible without scripts.
        var views = new List<(string Id, string Title)>();
        if (TranscriptExport.HasNotesBody(s.Notes) || !string.IsNullOrWhiteSpace(s.UserNotes) || s.Snapshots is { Count: > 0 })
            views.Add(("notes", L.T("纪要")));
        if (s.Cleaned is { Paragraphs.Count: > 0 }) views.Add(("clean", L.T("整理稿")));
        if (s.Lines.Count > 0) views.Add(("lines", L.T("逐字稿")));
        foreach (var view in views)
            html.WriteLine($"<input type=radio name=view id={view.Id} aria-controls=panel-{view.Id}{(view == views[0] ? " checked" : "")}>");
        html.WriteLine("<nav>");
        foreach (var view in views) html.WriteLine($"<label for={view.Id}>{E(view.Title)}</label>");
        html.WriteLine("</nav>");

        void StartView(string id, string title) =>
            html.WriteLine($"<section class={id} id=panel-{id}><h2>{E(title)}</h2>");
        void Card(string title, int? count = null, string style = "") =>
            html.WriteLine($"<div class='card {style}'><h3>{E(title)}{(count == null ? "" : $"<small>{count}</small>")}</h3>");
        string Time(double? t) => t.HasValue ? $"<time>{E(At(t.Value))}</time>" : "";

        void Paragraph(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) html.WriteLine($"<p>{E(text)}</p>");
        }

        void Sections(IEnumerable<NoteSection> sections, int level)
        {
            foreach (var part in sections.Where(p => p.Items.Count > 0))
            {
                var title = part.Owner == null ? L.T(part.Title) : part.Title;
                if (level == 3) Card(title, part.Items.Count);
                else html.WriteLine($"<h4>{E(title)}<small>{part.Items.Count}</small></h4>");
                var style = part.Style is "check" or "todo" or "warn" ? part.Style : "dot";
                html.WriteLine($"<ul class={style}>");
                foreach (var item in part.Items)
                {
                    var todo = part.Style == "todo";
                    var mark = todo ? (item.Done == true ? "☑ " : "☐ ") : "";
                    html.Write($"<li><span>{mark}{E(item.Text)}");
                    if ((!todo || part.Owner != false) && !string.IsNullOrWhiteSpace(item.Owner))
                        html.Write($" · {E(item.Owner)}");
                    if ((!todo || part.Due != false) && !string.IsNullOrWhiteSpace(item.Due))
                        html.Write($" · <span class=due>{E(item.Due)}</span>");
                    html.WriteLine($"</span>{Time(item.T)}</li>");
                }
                html.WriteLine("</ul>");
                if (level == 3) html.WriteLine("</div>");
            }
        }

        var hasNotes = views.Any(v => v.Id == "notes");
        if (hasNotes) StartView("notes", L.T("纪要"));
        if (s.Notes is { } written && TranscriptExport.HasNotesBody(written))
        {
            var notes = SpeakerLabels.FormatNotes(written, names, mode, Numbered);
            if (!string.IsNullOrWhiteSpace(notes.Summary))
            {
                Card(L.T("概要"), style: "overview");
                Paragraph(notes.Summary);
                html.WriteLine("</div>");
            }
            if (notes.Topics.Count > 0) Card(L.T("议题"), notes.Topics.Count);
            foreach (var topic in notes.Topics)
            {
                html.WriteLine($"<div class=topic>{Time(topic.Start)}<div><strong>{E(topic.Title)}</strong>");
                Paragraph(topic.Summary);
                if (topic.Points.Count > 0)
                {
                    html.WriteLine("<ul>");
                    for (int i = 0; i < topic.Points.Count; i++)
                    {
                        html.WriteLine($"<li><span>{E(topic.Points[i])}</span>{Time(topic.PointTime(i))}</li>");
                    }
                    html.WriteLine("</ul>");
                }
                if (topic.Fishbone is { } fishbone)
                {
                    Paragraph(L.T("原因分析") + " · " + fishbone.Question);
                    foreach (var branch in fishbone.Branches) Paragraph(branch.Label + " · " + branch.Detail);
                }
                Sections(topic.Sections ?? [], 4);
                html.WriteLine("</div></div>");
            }
            if (notes.Topics.Count > 0) html.WriteLine("</div>");
            Sections(notes.Parts(), 3);
        }

        if (!string.IsNullOrWhiteSpace(s.UserNotes))
        {
            Card(L.T("我的笔记"));
            Paragraph(s.UserNotes);
            html.WriteLine("</div>");
        }
        if (s.Snapshots is { Count: > 0 })
        {
            Card(L.T("会议截图"), s.Snapshots.Count);
            foreach (var snap in s.Snapshots.OrderBy(x => x.T))
            {
                html.WriteLine($"<article><time>{E(At(snap.T))}</time>{E(snap.FileName)}");
                if (sessionFolder != null && ImageData(sessionFolder, s.Id, snap.FileName) is { } data)
                {
                    html.Write("<img alt=\"");
                    html.Write(E(snap.FileName));
                    html.Write("\" src=\"");
                    html.Write(data);
                    html.WriteLine("\">");
                }
                Paragraph(snap.Caption);
                html.WriteLine("</article>");
            }
            html.WriteLine("</div>");
        }
        if (hasNotes) html.WriteLine("</section>");

        void StartLine(double t, string who, bool starred = false) =>
            html.WriteLine($"<article><time>{E(At(t))}</time><strong>{(starred ? "★ " : "")}{E(who)}</strong>");

        if (s.Cleaned is { Paragraphs.Count: > 0 })
        {
            StartView("clean", L.T("整理稿"));
            html.WriteLine("<div class=card>");
            foreach (var p in s.Cleaned.Paragraphs)
            {
                StartLine(p.T, TranscriptExport.CleanedWho(s, p, numbers, names, mode, Numbered, L.T("我"), L.T("发言人")));
                Paragraph(p.Text);
                foreach (var flag in p.Flags ?? [])
                    Paragraph(L.F("待确认：{0}", flag.Text) + (flag.Note.Length > 0 ? " — " + flag.Note : ""));
                html.WriteLine("</article>");
            }
            html.WriteLine("</div></section>");
        }
        if (s.Lines.Count > 0)
        {
            StartView("lines", L.T("逐字稿"));
            html.WriteLine("<div class=card>");
            foreach (var line in s.Lines)
            {
                StartLine(line.T, SpeakerLabels.Who(line, numbers, names, mode, Numbered, L.T("我"), L.T("发言人")), line.Starred == true);
                Paragraph(line.Src);
                if (!string.IsNullOrWhiteSpace(line.Dst)) html.WriteLine($"<p class=\"translation\">{E(line.Dst)}</p>");
                html.WriteLine("</article>");
            }
            html.WriteLine("</div></section>");
        }
        html.WriteLine("</body></html>");
    }

    // Imported metadata is untrusted. Only read a direct, non-linked file in this meeting's snapshots folder.
    private static string? ImageData(string folder, string id, string name)
    {
        static bool SafeName(string value) => !string.IsNullOrWhiteSpace(value) &&
            value is not "." and not ".." && value.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
            !value.EndsWith('.') && !value.EndsWith(' ');

        if (!SafeName(id) || !SafeName(name) || Path.GetFileName(folder) != id) return null;
        try
        {
            var dir = Path.Combine(folder, "snapshots");
            var path = Path.Combine(dir, name);
            if (new DirectoryInfo(folder).LinkTarget != null || new DirectoryInfo(dir).LinkTarget != null ||
                new FileInfo(path).LinkTarget != null) return null;

            // Desktop captures are PNG, Android photos are JPEG. Never embed markup as an image.
            var bytes = File.ReadAllBytes(path);
            string mime;
            if (bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..]) mime = "image/png";
            else if (bytes is [0xff, 0xd8, 0xff, ..]) mime = "image/jpeg";
            else return null;
            return $"data:{mime};base64," + Convert.ToBase64String(bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Synced meetings can have captions without the local attachment.
            return null;
        }
    }

    private const string Styles = """
        :root { --ink:#1e2235; --accent:#4f5bd5; --muted:#646b80; --line:#e2e5ee; --ground:#f5f6fa }
        * { box-sizing:border-box }
        body { margin:auto; padding:22px clamp(16px,2.4vw,38px) 48px; max-width:1480px;
               background:var(--ground); color:var(--ink); overflow-wrap:anywhere;
               font:16px/1.65 "Segoe UI","Microsoft YaHei","PingFang SC",system-ui,sans-serif }
        h1,h2,h3,h4,p,ul { margin:0; padding:0 }
        h1 { font-size:1.65rem; line-height:1.4; margin-bottom:8px }
        header { display:flex; justify-content:space-between; gap:5px 20px; flex-wrap:wrap;
                 color:var(--muted); font-size:.92rem; margin-bottom:10px }
        header span { color:#7c8396 }
        nav { display:flex; position:sticky; top:0; z-index:1; padding:12px 0 14px; background:var(--ground) }
        label { padding:5px 16px; text-align:center; border:3px solid #eceef5; border-width:3px 1px;
                background:#eceef5; color:var(--muted); font-size:.92rem; cursor:pointer }
        label:first-child { border-left-width:3px; border-radius:7px 0 0 7px }
        label:last-child { border-right-width:3px; border-radius:0 7px 7px 0 }
        label:hover { color:var(--accent) }
        input { position:absolute; width:1px; height:1px; clip-path:inset(50%) }
        #notes:checked ~ nav [for=notes], #clean:checked ~ nav [for=clean], #lines:checked ~ nav [for=lines] {
            background:white; color:var(--ink); border-radius:7px; font-weight:600 }
        #notes:focus-visible ~ nav [for=notes], #clean:focus-visible ~ nav [for=clean],
        #lines:focus-visible ~ nav [for=lines] { outline:2px solid var(--accent) }
        section, section > h2 { display:none }
        #notes:checked ~ .notes, #clean:checked ~ .clean, #lines:checked ~ .lines { display:block }
        .card { margin-bottom:14px; padding:16px 24px 19px; border:1px solid var(--line);
                border-radius:8px; background:white }
        .overview { background:#ebedfd; border:0; border-left:4px solid var(--accent) }
        h3,h4 { font-size:.96rem; color:var(--accent); margin-bottom:10px }
        h4 { margin-top:12px }
        small,time { font-size:.87rem; font-weight:400; color:#7b8295; font-variant-numeric:tabular-nums }
        small { margin-left:20px }
        p,li span { white-space:pre-wrap }
        p+p,li+li,ul { margin-top:7px }
        li { display:grid; grid-template-columns:20px minmax(0,1fr) auto; column-gap:11px }
        li::before { content:""; background:var(--accent); width:7px; height:7px;
                     border-radius:50%; justify-self:center; margin-top:10px }
        .check li::before,.warn li::before { content:""; background:#20ab7e; color:white;
            font:bold 14px/19px system-ui; text-align:center; width:19px; height:19px; margin-top:4px }
        .check li { position:relative }
        .check li::after { content:""; position:absolute; left:7px; top:8px; width:4px; height:8px;
                           border:solid white; border-width:0 2px 2px 0; transform:rotate(45deg) }
        .warn li::before { content:"!"; background:#b76a19 }
        .todo li { grid-template-columns:minmax(0,1fr) auto }
        .due { display:inline-block; max-width:100%; color:var(--muted) }
        .todo li::before { display:none }
        time { white-space:nowrap; padding-top:2px }
        .topic { display:grid; grid-template-columns:58px minmax(0,1fr); gap:14px; position:relative }
        .topic+.topic { margin-top:20px }
        .topic > time { align-self:start; background:#edeffd; color:var(--accent); text-align:center;
                        border-radius:6px; padding:2px 0 }
        .topic:not(:last-child)::before { content:""; position:absolute; left:28px;
                    top:32px; bottom:-15px; border-left:2px solid #e5e8fa }
        .topic p { color:var(--muted); margin-top:5px }
        article+article { border-top:1px solid var(--line); padding-top:14px; margin-top:14px }
        article time { float:right; margin-left:12px }
        article strong { color:var(--accent); font-size:.95rem }
        .translation { color:var(--muted); margin-top:3px }
        img { display:block; max-width:100%; height:auto; margin:12px auto; border-radius:6px }
        @media (max-width:600px) {
            body { padding:16px 12px; font-size:15px }
            h1 { font-size:1.35rem }
            label { padding:5px 10px; min-width:0 }
            .card { padding:14px }
            .topic { display:block }
            .topic > time { display:inline-block; padding:0 7px; margin-bottom:6px }
            .topic::before { display:none }
            li { column-gap:6px }
        }
        @media print {
            body { background:white; padding:0; font-size:11pt }
            nav,input { display:none }
            section,section > h2 { display:block }
            h2,h3,h4 { break-after:avoid; margin:10px 0 }
            .card { padding:8px 0; border:0 }
            section + section { break-before:page }
            article,li,img { break-inside:avoid }
            li::before { print-color-adjust:exact }
            img { max-height:80vh; object-fit:contain }
        }
        """;
}
