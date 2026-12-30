using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HuiYi;

/// Meeting notes kept with the session (session.json › notes). Written by the AI while the meeting
/// runs and rewritten once over the whole transcript when it ends, in the shape a template asks for.
/// `Conclusions` and `Todos` stay filled as well, so the record keeps Cicada's format.
public sealed class MeetingNotes
{
    public string? Title { get; set; }
    public string Summary { get; set; } = "";
    public List<NoteTopic> Topics { get; set; } = [];
    public List<NoteItem> Conclusions { get; set; } = [];
    public List<NoteItem> Todos { get; set; } = [];
    public List<NoteTerm> Terms { get; set; } = [];
    /// Meeting-wide sections in template order, as written. Per-topic sections belong to each topic.
    public List<NoteSection>? Sections { get; set; }
    public string? TemplateId { get; set; }
    /// The effective layout used to generate these notes, for live updates only.
    public string? TemplateLayout { get; set; }
    public int Covered { get; set; }
    // Optional for sessions written before line provenance was tracked. Never logged.
    public string? TranscriptFingerprint { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public bool Final { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Summary.Length == 0 && Topics.Count == 0 && Terms.Count == 0 && Parts().All(s => s.Items.Count == 0);

    /// The parts to show, in order: the template's, or decisions and to-dos for older notes.
    public List<NoteSection> Parts()
    {
        if (Sections is { Count: > 0 }) return Sections;
        // The flat compatibility lists also carry per-topic items; do not render them again at the end.
        if (TemplateLayout != null || Topics.Any(t => t.Sections != null)) return [];
        return
        [
            new() { Key = "conclusions", Title = "已经定下的", Style = "check", Items = Conclusions },
            new() { Key = "todos", Title = "待办事项", Style = "todo", Items = Todos },
        ];
    }

    public IEnumerable<NoteSection> AllParts() => Topics.SelectMany(t => t.Sections ?? []).Concat(Parts());
}

public sealed class NoteSection
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Style { get; set; } = "dot";
    // Explicit metadata for configurable columns; null preserves legacy export and todo behavior.
    public bool? Owner { get; set; }
    public bool? Due { get; set; }
    public List<NoteItem> Items { get; set; } = [];
}

public sealed class NoteTopic
{
    public double Start { get; set; }
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Points { get; set; } = [];
    public Fishbone? Fishbone { get; set; }
    public List<double?>? PointTimes { get; set; }
    public List<List<int>>? PointEvidenceLines { get; set; }
    public int? FirstLine { get; set; }
    public List<int>? EvidenceLines { get; set; }
    public List<NoteSection>? Sections { get; set; }

    public double? PointTime(int i) => PointTimes != null && i < PointTimes.Count ? PointTimes[i] : null;
}

public sealed class Fishbone
{
    public string Question { get; set; } = "";
    public List<FishboneBranch> Branches { get; set; } = [];
}

public sealed class FishboneBranch
{
    public string Label { get; set; } = "";
    public string Detail { get; set; } = "";
    public double? T { get; set; }
    public int Support { get; set; }
    public List<int>? EvidenceLines { get; set; }
}

public sealed class NoteItem
{
    /// Stable identifier for action items so completion toggles survive speaker merges and sync merges (omitted when null).
    public string? Id { get; set; }
    public string Text { get; set; } = "";
    public string? Owner { get; set; }
    /// The deadline from the meeting, or null when none was stated.
    public string? Due { get; set; }
    public int Support { get; set; }
    public double? T { get; set; }
    /// Original transcript line numbers cited for this item.
    public List<int>? EvidenceLines { get; set; }
    /// User completion check for action items (omitted from JSON when false/null to stay Cicada-compatible).
    public bool? Done { get; set; }
    /// UTC timestamp of the last completion toggle (check or uncheck) for field-level LWW sync merges (omitted when null).
    public DateTime? DoneAt { get; set; }
}

public sealed class NoteTerm
{
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
    public List<string> Heard { get; set; } = [];

    /// Corrected spellings first: what a reader can't work out alone.
    public static List<NoteTerm> Ordered(IEnumerable<NoteTerm> terms)
    {
        var list = terms.ToList();
        return list.Where(t => t.Heard.Count > 0).Concat(list.Where(t => t.Heard.Count == 0)).ToList();
    }
}

/// The notes prompt (shaped by a template) and the lenient parser. The approach (content in the
/// system message, evidence ids checked against the transcript, one topic at a time) follows
/// Cicada's Notes.swift.
public static partial class NotesPrompt
{
    private const int MaxTopicPoints = 4;
    internal const string DiscussionRetry = "\nThe previous response omitted topic discussion. Return a topics array ([] if there are no substantive topics). Give each topic a one-sentence overview and up to four distinct points supported by original L lines. Keep the original topic ids and evidence. Preserve distinct discussion points or cite their original lines in a combined point. When more than four points compete, prioritize the most important ones, including significant new developments. Use [] for points only when there are no supported points.\n";
    internal sealed record DiscussionIssue(string Code, string Detail, string? RetryHint = null);
    private static readonly string[] Weekdays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];

    /// "2026年11月4日（周三）14:05", the meeting's start as the AI should date things from.
    public static string When(DateTime localStart) =>
        $"{localStart:yyyy年M月d日}（{Weekdays[(int)localStart.DayOfWeek]}）{localStart:HH:mm}";

    /// A moment of the meeting as a real clock time: the start plus seconds in ("14:05").
    public static string ClockAt(DateTime localStart, double seconds) =>
        localStart.AddSeconds(seconds).ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Build(MeetingNotes notes, IReadOnlyList<TranscriptLine> lines, int from, string language, bool final,
        IReadOnlyDictionary<int, string>? names = null, NoteTemplate? template = null, DateTime? meetingStart = null, string? transcript = null, string? userNotes = null)
    {
        template ??= NoteTemplates.BuiltIn[0];
        var start = (meetingStart ?? DateTime.Now).ToLocalTime();
        var numbers = SpeakerLabels.Numbers(lines);
        names ??= new Dictionary<int, string>();
        string Line(int i)
        {
            var l = lines[i];
            // A named voice goes as its name: notes then say "George" rather than 发言人2.
            var who = l.Speaker == "me" ? "你"
                : numbers.TryGetValue(l.Id, out var n) ? (names.TryGetValue(n, out var nm) ? nm : $"发言人{n}")
                : numbers.Count == 0 ? "对方" : "未识别";
            var star = l.Starred == true ? " ★" : "";
            return $"[L{i + 1}{star} {TranscriptExport.Clock(l.T)} {who}] {l.Src}";
        }
        var context = Math.Max(0, from - 2);
        var p = new StringBuilder();
        p.Append($"You keep notes for a meeting {(final ? "that has just ended. Rewrite them from the whole transcript" : "that is still going on. Update them with the new lines")}.\n");
        p.Append($"The meeting started {When(start)} (local time). Notes template: {template.Name}.\n");
        p.Append($"Write the notes in {language}. Return JSON only.\n\n");
        if (!final) p.Append($"Current notes (JSON):\n{(notes.IsEmpty ? "{}" : Context(notes, template, lines))}\n\n");
        if (context < from)
            p.Append("Already covered (context only):\n" + string.Join("\n", Enumerable.Range(context, from - context).Select(Line)) + "\n\n");
        p.Append($"{(final ? "Transcript" : "New lines")} (id, mm:ss since the start, speaker 对方=the other side / 你=me / a name or 发言人N=one person on the other side, told apart by voice and possibly wrong / 未识别=someone on the other side not identified, text). Speech recognition makes mistakes, often in names: correct them from context, and write a public figure's name as the news spells it.\n");
        p.Append(transcript ?? string.Join("\n", Enumerable.Range(from, lines.Count - from).Select(Line)));
        var hasStarred = lines.Skip(from).Any(l => l.Starred == true);
        if (hasStarred)
            p.Append("\n\nUser highlights: lines marked with ★ were starred by the user as important. Always capture those points accurately in the notes, decisions, or action items.");
        if (!string.IsNullOrWhiteSpace(userNotes))
            p.Append($"\n\nUser's own scratchpad notes (HIGH PRIORITY — preserve and integrate these points, questions, and follow-ups while staying grounded in the transcript):\n{userNotes.Trim()}");
        if (template.Configurable)
        {
            AppendConfigurableRules(p, template, language, start);
            return p.ToString();
        }
        if (template.Topics)
        {
            if (final && lines.Count > 0)
            {
                var span = lines[^1].T - lines[0].T;
                var most = Math.Max(1, Math.Min(8, (int)(span / 180) + 1));
                p.Append($"\n\nThis meeting ran {TranscriptExport.Clock(span)}: use at most {most} topic{(most == 1 ? "" : "s")}.");
            }
            else if (!final && notes.Topics.Count > 0 && lines.Count > 0 && lines[^1].T - notes.Topics[^1].Start < 120)
            {
                var c = notes.Topics[^1];
                p.Append($"\n\nThe current topic \"{c.Title}\" started at {TranscriptExport.Clock(c.Start)}, under 2 minutes ago: do not start a new topic in this update; add the new lines to it.");
            }
            else if (!final && notes.Topics.Count == 0)
            {
                p.Append("\n\nThese are the first lines: make one topic.");
            }
        }

        var owner = numbers.Count == 0 ? "\"对方\" or \"你\" or null"
            : "the person's label from the transcript (a name like \"George\", or \"发言人2\"), \"你\", or null when unclear";
        var due = "a real date resolved against the meeting date, like \"11月6日（周三）\" or \"11月30日前\", or null when no deadline was said";

        // The shape: title and summary, then the template's parts.
        p.Append("\n\nReturn the full notes as one JSON object with exactly these keys:\n");
        p.Append("{\"title\": \"the meeting's name: what it is about, a few words\",\n");
        p.Append($" \"summary\": \"{(template.Topics ? "2-3 sentences on the whole meeting so far" : "3-5 sentences on the whole meeting so far")}\",\n");
        if (template.Topics)
            p.Append(" \"topics\": [{\"start\": seconds, \"title\": \"short title\", \"id\": \"L3\", \"evidence\": [\"L3\"], " + DiscussionShape + "}],\n");
        foreach (var s in template.Sections)
        {
            var fields = "\"text\": \"...\"" + (s.Owner ? $", \"owner\": {owner}" : "") + (s.Due ? $", \"due\": {due}" : "") + ", \"evidence\": [\"L7\"]";
            p.Append($" \"{s.Key}\": [{{{fields}}}],\n");
        }
        if (template.Terms)
            p.Append(" \"terms\": [{\"name\": \"correct spelling\", \"note\": \"who or what, a few words\", \"heard\": [\"how it was misrecognised\"]}],\n");
        p.Length -= 2;
        p.Append("}\n");

        p.Append("Rules (be brief: these notes are read at a glance during the meeting):\n");
        if (template.Focus.Length > 0) p.Append($"- Focus: {template.Focus}\n");
        p.Append("- title: a name for the whole meeting, like a calendar entry (at most 12 Chinese characters or 6 words; no date, no quotes, not \"会议\" alone). Keep the current title unless the meeting's subject has clearly changed.\n");
        p.Append($"- summary: at most {(template.Topics ? 3 : 5)} short sentences.\n");
        if (template.Topics)
        {
            p.Append($"- Topics in time order, at most 8 in total. A topic is a stretch of the meeting, usually 3-10 minutes, not a single remark: start a new one only when the subject clearly changes and the current topic started at least 2 minutes before the newest line{(final ? "" : "; add at most one new topic per update")}. Otherwise add to the current one, and merge small neighbouring topics. Keep earlier topics as they are unless new lines correct them. The last topic is the one being discussed now.\n");
            AppendDiscussionRules(p);
        }
        foreach (var s in template.Sections)
            p.Append($"- {s.Key} ({s.Title}): {s.Instruction}. At most 8 items, each one short line; [] when the meeting said nothing for it.\n");
        if (template.Sections.Any(s => s.Owner))
            p.Append("- owner: only someone the transcript names or clearly implies; never guess.\n");
        p.Append($"- Dates and times: whenever an item mentions when (a deadline, a milestone, the next meeting, \"tomorrow\", \"周三前\", \"下周一\", \"月底\"), write it as a real date resolved against the meeting date {start:yyyy年M月d日}（{Weekdays[(int)start.DayOfWeek]}）, e.g. \"11月6日（周三）\"; keep a clock time if one was said (\"11月6日 15:00\"). Never leave a relative word alone, and never invent a date that was not said.\n");
        p.Append("- Every topic, point and item needs evidence: the ids of the lines that say it. Never state anything the transcript does not say.\n");
        if (template.Terms)
            p.Append("- terms: at most 10 in total, replacing less useful ones rather than adding: first names the transcript misspells (heard), then the people, places and jargon a reader would not know. Leave out what everyone knows unless it was misheard. name is the correct spelling in the transcript's language; heard lists only the wrong forms the transcript used; note is a few words.\n");
        p.Append($"- Write the meeting title and every summary, title, point and item in {language}, even when the transcript is in another language. Only term names keep the transcript's spelling.\n");
        p.Append("- Write about what was said, never about the transcript or recognition quality.\n");
        p.Append("- Use empty arrays when there is nothing. No markdown, no text outside the JSON.");
        return p.ToString();
    }

    private const string DiscussionShape = "\"summary\": \"one sentence\", \"points\": [{\"text\": \"key point\", \"evidence\": [\"L4\"]}]";

    private static void AppendDiscussionRules(StringBuilder p)
    {
        p.Append("- Always provide topics (use [] if there are no substantive topics). Use the first substantive L line as the topic id and keep it on a return to the same issue.\n");
        p.Append($"- For each topic, write a one-sentence overview followed by at most {MaxTopicPoints} distinct, short discussion points. Prioritize facts, options, disagreements, suggestions and significant changes. Keep the discussion separate from the columns without repeating their entries or adding filler. Cite the original L lines for each point; use [] if there are none.\n");
        p.Append("- Preserve supported points when updating a topic. Combine points only if the new wording retains their facts and original citations. When the topic is full, significant new developments may replace less important points.\n");
    }

    /// Whether the notes' own words are in `language`: Chinese, Japanese and Korean need a fair
    /// share of CJK, other languages must not be mostly CJK.
    public static bool Written(MeetingNotes notes, string language)
    {
        var text = notes.Summary + string.Concat(notes.Topics.Select(t => t.Title));
        if (text.Length < 8 || notes.TemplateLayout != null || notes.Topics.Any(t => t.Sections != null) || notes.Parts().Any(s => s.Owner != null))
            text += string.Concat(notes.AllParts().SelectMany(s => s.Items).Select(i => i.Text)
                .Concat(notes.Topics.SelectMany(t => t.Points)).Take(5));
        var (cjk, letters) = Languages.CjkShare(text);
        if (letters == 0) return true;
        var wantsCjk = new[] { "Chinese", "Japanese", "Korean" }.Any(language.Contains);
        return wantsCjk ? cjk * 5 >= letters : cjk * 2 < letters;
    }

    /// Reads notes and checks evidence ids against the transcript.
    public static MeetingNotes? Parse(string raw, IReadOnlyList<double> times, double startedAt, NoteTemplate? template = null) =>
        Parse(raw, times, template ?? NoteTemplates.BuiltIn[0], out bool _);

    internal static MeetingNotes? Parse(string raw, IReadOnlyList<double> times, NoteTemplate template,
        out bool incompleteDiscussion, bool allowEmptyPart = false, IReadOnlySet<int>? transcriptPart = null)
    {
        var parsed = Parse(raw, times, template, out DiscussionIssue? issue, allowEmptyPart, transcriptPart);
        incompleteDiscussion = issue != null;
        return parsed;
    }

    internal static MeetingNotes? Parse(string raw, IReadOnlyList<double> times, NoteTemplate template,
        out DiscussionIssue? discussionIssue, bool allowEmptyPart = false, IReadOnlySet<int>? transcriptPart = null)
    {
        discussionIssue = null;
        var a = raw.IndexOf('{');
        var b = raw.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        // A bracket out of place is put right here rather than asking again (issue #4).
        var root = JsonMend.Object(raw[a..(b + 1)], out var mended);
        if (root == null) return null;
        // JsonNode parses lazily. A duplicate key can throw ArgumentException only when
        // the first property is read. Reject that reply before consuming any of its fields.
        try { Materialize(root); }
        catch (ArgumentException)
        {
            discussionIssue = new("duplicate_json_key", "ambiguous object",
                "Return each JSON property only once per object. Combine repeated arrays under one key.\n");
            return null;
        }

        static void Materialize(JsonNode? node)
        {
            if (node is JsonObject obj)
                foreach (var pair in obj) Materialize(pair.Value);
            else if (node is JsonArray array)
                foreach (var child in array) Materialize(child);
        }
        if (mended != null) Log.Debug($"notes: reply JSON mended ({mended}, {raw.Length} chars)");

        static string Str(JsonNode? v) => v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s.Trim() : "";
        string ChunkRange() => transcriptPart is { Count: > 0 } part ? $"L{part.Min()}-L{part.Max()}" : $"L1-L{times.Count}";
        List<int> LineNumbers(JsonNode? v, bool discussion = false)
        {
            var set = new HashSet<int>();
            if (v is not JsonArray arr) return [];
            foreach (var x in arr)
            {
                var id = Str(x).Trim('[', ']', ' ', '\t');
                if (template.Configurable && !id.StartsWith("L", StringComparison.OrdinalIgnoreCase)) continue;
                var digits = template.Configurable ? id.AsSpan(1) : id.AsSpan(id.TakeWhile(c => !char.IsDigit(c)).Count());
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= times.Count
                    && (!discussion || transcriptPart == null || transcriptPart.Contains(n))) set.Add(n);
            }
            return set.Order().ToList();
        }
        var topicSections = template.TopicSections();
        var meetingSections = template.MeetingSections();
        bool SectionShape(JsonNode? node, List<TemplateSection> expected, List<TemplateSection> other)
        {
            if (node == null) return expected.Count == 0;
            return node is JsonObject columns && !other.Any(s => columns.ContainsKey(s.Key)) && expected.All(s =>
                !columns.TryGetPropertyValue(s.Key, out var value) || value is JsonArray entries && entries.All(x => x is JsonObject));
        }
        if (template.Topics && root["topics"] is not JsonArray)
        {
            discussionIssue = new("topics_missing", "field=topics");
            return null;
        }
        var n = new MeetingNotes
        {
            Summary = !template.Configurable || template.Summary ? Str(root["summary"]) : "",
            TemplateId = template.Id,
            TemplateLayout = template.Configurable ? Layout(template, topicSections, meetingSections) : null,
        };
        var title = Str(root["title"]).Trim('"', '“', '”', '「', '」', '《', '》');
        n.Title = title.Length == 0 ? null : title;
        var topicIndex = 0;
        foreach (var tn in template.Topics ? root["topics"] as JsonArray ?? [] : [])
        {
            topicIndex++;
            if (tn is not JsonObject t)
            {
                discussionIssue = new("topic_fields_missing", $"topic={topicIndex} missing=object");
                return null;
            }
            var topicTitle = Str(t["title"]);
            var overview = Str(t["summary"]);
            var entries = t["points"] as JsonArray;
            if (topicTitle.Length == 0 || overview.Length == 0 || entries == null)
            {
                var missing = new List<string>(3);
                if (topicTitle.Length == 0) missing.Add("title");
                if (overview.Length == 0) missing.Add("summary");
                if (entries == null) missing.Add("points");
                var missingText = string.Join(",", missing);
                discussionIssue = new("topic_fields_missing", $"topic={topicIndex} missing={missingText}",
                    $"Topic #{topicIndex} is missing required field(s): {missingText}. Include a non-empty title, a one-sentence summary, and a points array ([] if none).\n");
                return null;
            }
            var points = new List<string>();
            var pointEvidence = new List<List<int>>();
            foreach (var point in entries.OfType<JsonObject>())
            {
                var text = Str(point["text"]);
                var cited = LineNumbers(point["evidence"], discussion: true);
                if (text.Length == 0 || cited.Count == 0) continue;
                points.Add(text);
                pointEvidence.Add(cited);
            }
            var rawTopicRefs = (t["evidence"] as JsonArray)?.Count ?? 0;
            var topicEvidence = LineNumbers(t["evidence"], discussion: true);
            // Fall back to valid point citations when a model only cited individual points.
            if (topicEvidence.Count == 0)
                topicEvidence = pointEvidence.SelectMany(ids => ids).Distinct().Order().ToList();
            if (topicEvidence.Count == 0)
            {
                var range = ChunkRange();
                discussionIssue = new("topic_evidence_missing", $"topic={topicIndex} raw={rawTopicRefs} valid=0 range={range}",
                    transcriptPart != null
                        ? $"Topic #{topicIndex} has no valid evidence id in this transcript chunk. Cite only single L line ids within {range} (e.g. [\"L{transcriptPart.Min()}\"]).\n"
                        : $"Topic #{topicIndex} has no valid evidence id. Cite single L line ids from the transcript within {range}.\n");
                return null;
            }
            if (entries.Count > 0 && points.Count == 0)
            {
                var range = ChunkRange();
                discussionIssue = new("point_evidence_missing", $"topic={topicIndex} raw={entries.Count} valid=0 range={range}",
                    transcriptPart != null
                        ? $"Topic #{topicIndex} points have no valid evidence id in this transcript chunk. Cite only single L line ids within {range}, or return [] if no points are supported.\n"
                        : $"Topic #{topicIndex} points have no valid evidence id. Cite single L line ids from the transcript within {range}, or return [] if no points are supported.\n");
                return null;
            }
            if (template.Configurable && !SectionShape(t["sections"], topicSections, meetingSections)) return null;
            var first = topicEvidence[0];
            // An explicit id can refer back to an earlier discussion, but a batch fragment only knows its own lines.
            var id = Str(t["id"]).Trim('[', ']', ' ', '\t');
            if (id.StartsWith("L", StringComparison.OrdinalIgnoreCase) && int.TryParse(id.AsSpan(1), NumberStyles.None,
                CultureInfo.InvariantCulture, out var origin) && origin >= 1 && origin <= first
                && (transcriptPart == null || transcriptPart.Contains(origin))) first = origin;
            n.Topics.Add(new NoteTopic
            {
                Start = times[first - 1], FirstLine = first, EvidenceLines = topicEvidence, Title = topicTitle, Summary = overview,
                Points = points, PointEvidenceLines = pointEvidence,
                Sections = template.Configurable ? ReadSections(t["sections"] as JsonObject, topicSections) : null,
            });
        }
        if (template.Configurable)
        {
            if (template.Summary && (root["summary"] is not JsonValue summary || !summary.TryGetValue<string>(out _))
                || template.Terms && root["terms"] is not JsonArray
                || !SectionShape(root["sections"], meetingSections, topicSections)) return null;
            if (!template.Topics && root["topics"] is JsonArray ignoredTopics && ignoredTopics.OfType<JsonObject>().Any(t =>
                t["sections"] is JsonObject columns && meetingSections.Any(s => columns.ContainsKey(s.Key)))) return null;
        }
        List<NoteItem> Items(JsonArray? entries, TemplateSection section)
        {
            var list = new List<NoteItem>();
            foreach (var x in entries ?? [])
            {
                // Plain strings are fine too: some models flatten simple lists.
                if (x is JsonValue)
                {
                    var plain = Str(x);
                    if (!template.Configurable && plain.Length > 0) list.Add(new NoteItem { Text = plain });
                    continue;
                }
                if (x is not JsonObject i) continue;
                var text = Str(i["text"]);
                var owner = !template.Configurable || section.Owner ? Str(i["owner"]) : "";
                var due = !template.Configurable || section.Due ? Str(i["due"]) : "";
                var evidence = LineNumbers(i["evidence"]);
                if (template.Configurable && (evidence.Count == 0 || section.Style == "todo" &&
                    (i["accepted"] is not JsonValue accepted || !accepted.TryGetValue<bool>(out var yes) || !yes))) continue;
                if (text.Length > 0)
                    list.Add(new NoteItem
                    {
                        Text = text, Owner = owner.Length == 0 || owner == "null" ? null : owner,
                        Due = due.Length == 0 || due == "null" ? null : due,
                        Support = evidence.Count, T = evidence.Count == 0 ? null : times[evidence[0] - 1],
                        EvidenceLines = evidence.Count > 0 ? evidence : null,
                    });
            }
            return list;
        }
        List<NoteSection> ReadSections(JsonObject? source, IEnumerable<TemplateSection> sections) => sections.Select(s => new NoteSection
        {
            Key = s.Key, Title = s.Title, Style = s.Style,
            Owner = template.Configurable ? s.Owner : null, Due = template.Configurable ? s.Due : null,
            Items = Items(source?[s.Key] as JsonArray, s),
        }).Where(s => !template.Configurable || s.Items.Count > 0).ToList();

        n.Sections = template.Configurable ? ReadSections(root["sections"] as JsonObject, meetingSections) : ReadSections(root, template.Sections);
        FinishTopics(n, template, times);
        foreach (var x in template.Terms || !template.Configurable ? root["terms"] as JsonArray ?? [] : [])
        {
            if (x is not JsonObject t) continue;
            var name = Str(t["name"]);
            if (name.Length == 0) continue;
            var heard = (t["heard"] as JsonArray ?? []).Select(Str).Where(h => h.Length > 0 && h != name).ToList();
            n.Terms.Add(new NoteTerm { Name = name, Note = Str(t["note"]), Heard = heard });
        }
        // The model keeps every term it ever had: bound the glossary, keeping the misheard ones.
        if (n.Terms.Count > 20) n.Terms = NoteTerm.Ordered(n.Terms).Take(20).ToList();
        // An explicit empty timeline is valid. Callers still protect any previous notes.
        return !n.IsEmpty || template.Topics || allowEmptyPart && template.Configurable ? n : null;
    }

    // Normalization combines points and column items in place. Never mutate a cached child
    // or import older meeting-wide actions when recovering a rejected merge.
    internal static void RestoreTimeline(MeetingNotes result, IEnumerable<NoteTopic> children,
        NoteTemplate template, IReadOnlyList<double> times)
    {
        var copy = JsonSerializer.SerializeToUtf8Bytes(children.ToArray());
        result.Topics = JsonSerializer.Deserialize<List<NoteTopic>>(copy)!;
        FinishTopics(result, template, times);
    }

    private static void FinishTopics(MeetingNotes n, NoteTemplate template, IReadOnlyList<double> times)
    {
        NormalizeTopics(n, template.TopicSections(), times, template.Configurable);
        n.Conclusions = template.Configurable ? n.AllParts().Where(s => s.Style == "check").SelectMany(s => s.Items).ToList()
            : n.Sections!.FirstOrDefault(s => s.Key == "conclusions")?.Items ?? [];
        n.Todos = template.Configurable ? n.AllParts().Where(TodoCenter.IsTodoSection).SelectMany(s => s.Items).ToList()
            : n.Sections!.FirstOrDefault(s => s.Key == "todos")?.Items ?? [];
    }

    /// A legacy column can echo an item without evidence. Topic times always come from citations.
    public static void CarryTimes(MeetingNotes old, MeetingNotes next)
    {
        if (next.TemplateLayout != null) return; // Configurable notes carry checked evidence, not text-matched times.
        var items = new Dictionary<string, double>();
        foreach (var i in old.Parts().SelectMany(s => s.Items))
            if (i.T is { } t && !items.ContainsKey(i.Text)) items[i.Text] = t;
        foreach (var i in next.Parts().SelectMany(s => s.Items))
            if (items.TryGetValue(i.Text, out var t)) i.T = i.T is { } x ? Math.Min(x, t) : t;
    }
}

/// Keeps the live session's notes up to date: every ~45 s with new speech, one AI call sends the
/// current notes plus the new lines and gets the whole updated notes back as JSON. A failed or odd
/// reply never replaces good notes. UI-free; the notes window listens to `Changed`.
public sealed class NotesEngine
{
    public enum State { Idle, Updating, NoKey, InvalidKey, RateLimited, Failed }

    /// With no token limit a long reply takes longer to write: DeepSeek took 15 s for 3300 tokens.
    private static readonly TimeSpan NotesTimeout = TimeSpan.FromSeconds(180);

    private string? batchCacheKey;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, NotesBatch.CachedReply> batchCache = new();

    public MeetingNotes Notes { get; private set; } = new();
    public State Status { get; private set; } = State.Idle;
    public string? ShownId { get; private set; }
    public string? GeneratingId { get; private set; }
    /// Session id of the most recent failed notes generation, cleared once another generation starts or succeeds.
    public string? LastFailedId { get; private set; }
    /// Human-readable error description for the most recent failure (never contains secrets or transcript text).
    public string? LastError { get; private set; }
    public event Action? Changed;
    public Func<string, Task>? OnFinalNotes { get; set; }

    /// The language notes are written in (English name).
    public Func<string> Language = () => "Simplified Chinese";
    /// The user's glossary: notes use its spellings.
    public Glossary? Terms { get; set; }
    public Func<bool> UseGlossary { get; set; } = () => true;
    public Func<Session, string?> GlossaryProject { get; set; } = _ => null;

    /// The template a meeting's notes follow: the one picked for it, else the default.
    public Func<Session, NoteTemplate> Template = _ => NoteTemplates.BuiltIn[0];
    /// Speaker display mode for a meeting; when NumberOnly, names are kept out of AI notes prompts too.
    public Func<Session, SpeakerDisplayMode> SpeakerDisplay = s => s.SpeakerDisplay ?? SpeakerDisplayMode.Name;

    /// 开会时实时整理纪要: off, nothing goes to the AI while the meeting runs (the notes come once at
    /// the end, or when asked for).
    public Func<bool> Live = () => true;

    private readonly AiClient ai;
    private readonly SessionStore store;
    private readonly object stateGate = new();
    private string? sessionId;
    private Timer? timer;
    private int inFlight;
    private string? pendingFinal;
    private TaskCompletionSource? idleTcs;
    private DateTime lastAttempt = DateTime.MinValue;
    /// Live updates failed in a row (reset by one that works).
    private int failures;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(45);

    public bool IsBusy
    {
        get { lock (stateGate) return inFlight == 1 || pendingFinal != null; }
    }

    /// Waits until all active and queued notes updates complete.
    public async Task WaitIdleAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        while (true)
        {
            Task? waitTask;
            lock (stateGate)
            {
                waitTask = idleTcs?.Task;
            }
            if (waitTask == null) return;
            await waitTask.WaitAsync(ct);
        }
    }

    public NotesEngine(AiClient ai, SessionStore store)
    {
        this.ai = ai;
        this.store = store;
    }

    /// Names for the translation glossary: "江充 (heard as 江松, 江冲)".
    public IReadOnlyList<string> Glossary => GlossaryFrom(Notes);

    public static IReadOnlyList<string> GlossaryFrom(MeetingNotes? notes) => (notes?.Terms ?? []).Take(30)
        .Select(t => t.Heard.Count == 0 ? $"{t.Name} ({t.Note})" : $"{t.Name} ({t.Note}; misheard as {string.Join(", ", t.Heard)})").ToList();

    public void Begin(string id)
    {
        sessionId = id;
        ShownId = id;
        Notes = store.Get(id)?.Notes ?? new MeetingNotes();
        Status = ai.HasKey ? State.Idle : State.NoKey;
        lastAttempt = DateTime.Now;
        failures = 0;
        timer?.Dispose();
        timer = new Timer(_ => Tick(), null, 5000, 5000);
        Changed?.Invoke();
    }

    public void Finish()
    {
        timer?.Dispose();
        timer = null;
        var id = sessionId;
        sessionId = null;
        if (id != null) _ = Update(id, final: true);
    }

    internal void Abort(string id)
    {
        if (sessionId != id) return;
        timer?.Dispose();
        timer = null;
        sessionId = null;
        if (ShownId == id)
        {
            ShownId = null;
            Notes = new MeetingNotes();
        }
    }

    public void Show(string id)
    {
        ShownId = id;
        Notes = store.Get(id)?.Notes ?? new MeetingNotes();
        Changed?.Invoke();
    }

    public void Generate(string id)
    {
        // A manual click should always retry even if an earlier outage/exhausted balance cached KeyState.Invalid.
        if (ai.HasKey && ai.State == AiClient.KeyState.Invalid)
            ai.Refresh();
        _ = Update(id, final: true);
    }

    public void UpdateNow()
    {
        if (sessionId is { } id) _ = Update(id, final: false);
    }

    private void Tick()
    {
        if (Status is State.NoKey or State.InvalidKey && ai.Usable) Status = State.Idle;
        if (Status == State.Idle && !ai.HasKey) { Status = State.NoKey; Changed?.Invoke(); }
        var id = sessionId;
        if (id == null || IsBusy || !Live()) return;
        var s = store.Get(id);
        if (s == null || s.Lines.Count <= Notes.Covered) return;
        // First notes as soon as there is something to say, then every 45 s. After failures (a slow
        // or overloaded service timing out) wait longer each time, up to 5 minutes, so the service
        // isn't kept busy with requests that will time out too.
        var backoff = failures == 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(300, Interval.TotalSeconds * Math.Pow(2, failures - 1)));
        var due = (Notes.IsEmpty ? s.Lines.Count >= 3 || DateTime.Now - lastAttempt > TimeSpan.FromSeconds(20)
                                 : DateTime.Now - lastAttempt >= Interval)
                  && DateTime.Now - lastAttempt >= backoff;
        if (due) _ = Update(id, final: false);
    }

    public Task Update(string id, bool final)
    {
        var queuedWhileBusy = false;
        lock (stateGate)
        {
            if (inFlight == 1)
            {
                // Never drop the end-of-meeting pass: queue it.
                if (final) { pendingFinal = id; GeneratingId = id; queuedWhileBusy = true; }
            }
            else
            {
                inFlight = 1;
                idleTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        if (queuedWhileBusy)
        {
            Changed?.Invoke();
            return Task.CompletedTask;
        }
        return RunUpdateAsync(id, final);
    }

    private static string Fingerprint(IEnumerable<TranscriptLine> lines)
    {
        var source = lines.Select(l => new { l.Id, l.Src, l.T, l.Speaker, l.Voice, l.Starred });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(source)));
    }

    private async Task RunUpdateAsync(string id, bool final)
    {
        try
        {
            var session = store.Get(id);
            if (session == null || session.Lines.Count == 0)
            {
                if (final)
                {
                    Status = State.Failed;
                    LastFailedId = id;
                    LastError = HuiYi.Localization.L.T("这场会议还没有对话内容");
                }
                return;
            }
            if (!ai.HasKey)
            {
                Status = State.NoKey;
                if (final)
                {
                    LastFailedId = id;
                    LastError = HuiYi.Localization.L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。");
                }
                return;
            }
            lastAttempt = DateTime.Now;
            Status = State.Updating;
            if (final)
            {
                GeneratingId = id;
                if (LastFailedId == id) { LastFailedId = null; LastError = null; }
            }
            Changed?.Invoke();

            var lines = store.NotesSnapshot(id);
            var fingerprint = Fingerprint(lines);
            var template = Template(session);
            var saved = id == ShownId ? Notes : session.Notes;
            // An edited template starts from the transcript, not notes in a different layout.
            var previous = saved is { IsEmpty: false } && (saved.TemplateId ?? NoteTemplates.DefaultId) == template.Id
                && (template.Configurable ? NotesPrompt.FitsTemplate(saved, template) : saved.TemplateLayout == null)
                ? saved : new MeetingNotes();
            // L numbers are positional. A split, reorder or same-length edit can invalidate them.
            var history = saved is { IsEmpty: false } ? "template_changed" : "none";
            if (!previous.IsEmpty)
            {
                var count = previous.Covered;
                if (count <= 0 || count > lines.Count) history = "coverage_changed";
                else if (previous.TranscriptFingerprint == null)
                    history = final || previous.Final ? "unverified" : "legacy_live";
                else
                {
                    var prefix = count == lines.Count ? fingerprint : Fingerprint(lines.Take(count));
                    history = previous.TranscriptFingerprint == prefix ? "verified" : "prefix_changed";
                }
                if (history is not ("verified" or "legacy_live")) previous = new MeetingNotes();
            }
            Log.Debug($"notes: start final={final} lines={lines.Count} covered={saved?.Covered ?? 0} history={history} prior_topics={previous.Topics.Count}");
            var based = final ? new MeetingNotes() : previous;
            // Before discussion was required, a topic might have only columns or no original citations.
            // Give the model the transcript again when the stored notes cannot supply that context.
            var needsTranscript = template.Topics && based.Topics.Any(t => t.Summary.Length == 0 || t.FirstLine == null);
            var from = needsTranscript ? 0 : Math.Min(based.Covered, lines.Count);
            var lang = Language();
            var displayMode = SpeakerDisplay(session);
            // When a meeting is set to anonymous (NumberOnly), keep speaker names out of the AI notes prompt too.
            var names = displayMode == SpeakerDisplayMode.NumberOnly
                ? new Dictionary<int, string>()
                : SpeakerLabels.Names(new Session { Lines = lines, VoiceNames = session.VoiceNames, VoiceGuesses = session.VoiceGuesses });
            var started = DateTime.Now;
            // Avoid constructing an unbounded live prompt from accumulated notes or transcript.
            var estimate = lines.Skip(Math.Max(0, from - 2)).Sum(l => (long)l.Src.Length + 100)
                + (final ? 0 : JsonSerializer.Serialize(based, Json.Options).Length);
            // The user's glossary: the words this meeting mentions, written their way.
            var mine = UseGlossary() ? Terms?.ForNotes(string.Join("\n", lines.Select(l => l.Src)), template.Id, GlossaryProject(session)) ?? [] : [];
            var glossary = mine.Count == 0 ? ""
                : "\n\nThe user's glossary — always write these exactly so; a word that sounds like one of them is that word: " + string.Join("; ", mine);
            var userNotesParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(session.UserNotes))
                userNotesParts.Add(session.UserNotes.Trim());
            if (session.Snapshots is { Count: > 0 })
            {
                var described = session.Snapshots
                    .Where(x => !string.IsNullOrWhiteSpace(x.Caption))
                    .OrderBy(x => x.T)
                    .Select(x => $"[{TranscriptExport.Clock(x.T)} 画面截图] {x.Caption!.Trim()}")
                    .ToList();
                if (described.Count > 0)
                    userNotesParts.Add("会议截图要点（多模态识图）：\n" + string.Join("\n", described));
            }
            var mergedUserNotes = userNotesParts.Count > 0 ? string.Join("\n\n", userNotesParts) : null;
            var userNotesExtra = mergedUserNotes == null ? ""
                : $"\n\nUser's own scratchpad notes (HIGH PRIORITY — preserve and integrate these points, questions, and follow-ups while staying grounded in the transcript):\n{mergedUserNotes}";
            var prompt = estimate <= NotesBatch.MaxPromptChars
                ? NotesPrompt.Build(based, lines, from, lang, final, names, template, session.StartedAt, userNotes: mergedUserNotes) + glossary : null;
            MeetingNotes? next = null;
            var notesTimeout = ai.Current?.Info.NotesTimeout ?? NotesTimeout;
            if (prompt == null || prompt.Length > NotesBatch.MaxPromptChars)
            {
                var currentKey = $"{id}|{template.Id}|{lang}|{ai.Current?.Id}|{ai.Current?.Model}|{fingerprint}|{glossary.GetHashCode()}|{userNotesExtra.GetHashCode()}";
                if (batchCacheKey != currentKey)
                {
                    if (!batchCache.IsEmpty) Log.Debug($"notes: cache invalidated entries={batchCache.Count} reason=input_or_settings_changed");
                    batchCache.Clear();
                    batchCacheKey = currentKey;
                }
                next = await NotesBatch.Generate(lines, lang, names, template, session.StartedAt,
                    // No token limit: notes are used however long they come. A limit cut long replies off
                    // mid-JSON, and a cut-off reply is no notes at all (issue #4).
                    p => ai.Chat(p + glossary + userNotesExtra, $"Update the notes. Write them in {lang}. Keep the entire JSON under 4500 characters.",
                        AiClient.Priority.Notes, json: true, maxTokens: null, timeout: notesTimeout),
                    finalChat: p => ai.Chat(p + glossary + userNotesExtra, $"Update the notes. Write them in {lang}.",
                        AiClient.Priority.Notes, json: true, maxTokens: null, timeout: notesTimeout),
                    previous: previous,
                    cache: batchCache);
                batchCache.Clear();
                batchCacheKey = null;
            }
            else
            {
                var times = lines.Select(l => l.T).ToList();
                var discussion = template.Topics ? NotesPrompt.VerifiedDiscussion(previous).ToList() : [];
                var retryHint = "";
                for (var attempt = 1; attempt <= (final ? 2 : 1); attempt++)
                {
                    var raw = await ai.Chat(prompt + retryHint, $"Update the notes. Write them in {lang}.", AiClient.Priority.Notes,
                        json: true, maxTokens: null, timeout: notesTimeout);
                    var parsed = NotesPrompt.Parse(raw, times, template, out NotesPrompt.DiscussionIssue? parseIssue);
                    var keepIssue = parsed != null ? NotesPrompt.CheckDiscussion(discussion, parsed, previous.Covered) : null;
                    if (parseIssue != null || keepIssue != null)
                    {
                        var issue = parseIssue ?? keepIssue!;
                        Log.Debug($"notes: single reply not used ({raw.Length} chars, {issue.Code} ({issue.Detail}), attempt {attempt})");
                        retryHint = NotesPrompt.DiscussionRetry + (issue.RetryHint ?? "");
                        if (final && discussion.Count > 0)
                            retryHint += "Earlier verified discussion (JSON):\n" + NotesPrompt.DiscussionContext(discussion) + "\n";
                        continue;
                    }
                    if (parsed == null) break;
                    if (NotesPrompt.Written(parsed, lang)) { next = parsed; break; }
                    Log.Debug($"notes: reply not in {lang} (attempt {attempt}), dropped");
                }
            }
            if (next == null || next.IsEmpty && saved is { IsEmpty: false })
            {
                Log.Debug("notes: no usable reply, kept the previous notes");
                Status = State.Failed;
                if (final)
                {
                    LastFailedId = id;
                    LastError = HuiYi.Localization.L.T("AI 返回内容未能解析为有效纪要，请重试或切换模型");
                }
                if (!final) failures++;
                return;
            }
            if (!final) failures = 0;
            NotesPrompt.CarryTimes(based, next);
            if (next.Title == null) next.Title = (id == ShownId ? Notes : session.Notes)?.Title;
            next.Covered = lines.Count;
            next.UpdatedAt = DateTime.UtcNow;
            next.Final = final;
            next.TranscriptFingerprint = fingerprint;
            if (!store.TrySetNotes(id, next, lines))
            {
                Log.Debug($"notes: discarded stale result final={final} input_lines={lines.Count} current_lines={store.Get(id)?.Lines.Count ?? 0}");
                throw new AiException(AiFailure.Parse);
            }
            if (id == ShownId) Notes = next;
            if (final && !next.IsEmpty && OnFinalNotes is { } onFinalNotes)
                await onFinalNotes(id);
            Status = State.Idle;
            if (LastFailedId == id) { LastFailedId = null; LastError = null; }
            Log.Debug($"notes: {(final ? "final" : "live")} update {lines.Count - from} new lines → {next.Topics.Count} topics in {(int)(DateTime.Now - started).TotalSeconds} s");
        }
        catch (AiException e)
        {
            Status = e.Failure switch
            {
                AiFailure.InvalidKey => State.InvalidKey,
                AiFailure.RateLimited => State.RateLimited,
                AiFailure.NoKey => State.NoKey,
                _ => State.Failed,
            };
            if (final)
            {
                LastFailedId = id;
                LastError = FormatNotesError(e);
            }
            if (!final) failures++;
            Log.Debug($"notes: update failed {e.Failure}" + (final ? "" : $" ({failures} in a row)"));
        }
        catch (Exception e)
        {
            Status = State.Failed;
            if (final)
            {
                LastFailedId = id;
                LastError = HuiYi.Localization.L.T("生成纪要时发生异常，请重试");
            }
            if (!final) failures++;
            Log.Debug($"notes: update failed {e.GetType().Name}");
        }
        finally
        {
            TaskCompletionSource? completedTcs = null;
            string? nextId = null;
            lock (stateGate)
            {
                if (final && GeneratingId == id) GeneratingId = null;
                if (pendingFinal is { } queued)
                {
                    pendingFinal = null;
                    nextId = queued;
                    GeneratingId = queued;
                    // Keep inFlight = 1 and idleTcs active across the handoff so WaitIdleAsync never sees an idle gap.
                }
                else
                {
                    inFlight = 0;
                    completedTcs = idleTcs;
                    idleTcs = null;
                }
            }
            try
            {
                Changed?.Invoke();
            }
            finally
            {
                if (nextId != null) _ = RunUpdateAsync(nextId, final: true);
                else completedTcs?.TrySetResult();
            }
        }
    }

    private static string FormatNotesError(AiException e) => e.Failure switch
    {
        AiFailure.NoKey => HuiYi.Localization.L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"),
        AiFailure.InvalidKey => HuiYi.Localization.L.T("AI 服务的 API Key 无效或余额不足，请在「设置 › AI 服务」检查"),
        AiFailure.Forbidden => AiClient.FormatForbiddenError(e.Detail),
        AiFailure.RateLimited => HuiYi.Localization.L.T("请求太多，稍后再试"),
        AiFailure.Timeout => HuiYi.Localization.L.T("AI 生成纪要超时，请检查网络或切换模型后重试"),
        AiFailure.Network => HuiYi.Localization.L.T("无法连接 AI 服务，请检查网络或代理设置"),
        AiFailure.Http => HuiYi.Localization.L.F("AI 服务返回错误（{0}），请检查模型配置或额度", e.Message),
        _ => HuiYi.Localization.L.T("AI 返回内容未能解析为有效纪要，请重试或切换模型"),
    };
}
