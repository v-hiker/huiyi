using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HuiYi;

public static partial class NotesPrompt
{
    private static void AppendConfigurableRules(StringBuilder p, NoteTemplate template, string language, DateTime start)
    {
        var topic = template.TopicSections();
        var meeting = template.MeetingSections();
        static string Columns(IEnumerable<TemplateSection> sections) => string.Join(", ", sections.Select(s =>
            $"{JsonSerializer.Serialize(s.Key)}: [{{\"text\": \"short item\", \"evidence\": [\"L7\"]" +
            (s.Owner ? ", \"owner\": null" : "") + (s.Due ? ", \"due\": null" : "") +
            (s.Style == "todo" ? ", \"accepted\": true" : "") + "}]"));
        var shape = new List<string> { "\"title\": \"short meeting title\"" };
        if (template.Summary) shape.Add("\"summary\": \"at most 3 short sentences for the whole meeting\"");
        if (template.Topics)
        {
            shape.Add("\"topics\": [{\"title\": \"short topic title\", \"id\": \"L3\", \"evidence\": [\"L3\"], " + DiscussionShape +
                (topic.Count == 0 ? "" : $", \"sections\": {{{Columns(topic)}}}") + "}]");
        }
        if (meeting.Count > 0) shape.Add($"\"sections\": {{{Columns(meeting)}}}");
        if (template.Terms) shape.Add("\"terms\": [{\"name\": \"correct spelling\", \"note\": \"who or what\", \"heard\": [\"misheard form\"]}]");
        p.Append("\n\nReturn the full notes as one JSON object. Use only this shape:\n{\n " + string.Join(",\n ", shape) + "\n}\n");
        if (!string.IsNullOrWhiteSpace(template.Focus)) p.Append($"- Focus: {template.Focus}\n");
        if (template.Topics)
        {
            p.Append("- Order topics by their first substantive discussion. Merge later returns to the same issue into its original topic; same titles alone do not imply the same issue.\n");
            AppendDiscussionRules(p);
        }
        else p.Append("- Do not output topics.\n");
        if (topic.Count > 0) p.Append("- Fill these columns only in topics[].sections, once per relevant topic:\n");
        AppendColumns(topic);
        if (meeting.Count > 0) p.Append("- Fill these columns only in the root sections, once for the whole meeting after the timeline:\n");
        AppendColumns(meeting);
        void AppendColumns(IEnumerable<TemplateSection> sections)
        {
            foreach (var section in sections)
                p.Append($"  - {section.Key} ({section.Title}): {section.Instruction}. Omit the column if it has no supported items.\n");
        }
        if (template.Sections.Any(s => s.Style == "todo"))
            p.Append("- For to-do columns, include only specific actions someone explicitly accepted. Set accepted to true only when the cited transcript lines establish acceptance. An unassigned request, suggestion or proposed action is not a task. Include each action only once across topic and meeting-wide columns.\n");
        if (template.Sections.Any(s => s.Owner)) p.Append("- owner: use only the name or label of the actual assignee stated or clearly identified in the transcript; otherwise null. Never guess.\n");
        if (template.Sections.Any(s => s.Due))
            p.Append($"- due: resolve stated deadlines against the meeting date {start:yyyy-MM-dd}. Keep any stated clock time. Use null if no deadline was stated; never invent one.\n");
        p.Append("- Keep previously cited items in their original columns unless new evidence corrects them. Cite original L line ids for each topic and each item. Do not turn suggestions into decisions, invent dates or names, or add unsupported facts.\n");
        if (template.Terms) p.Append("- terms: once for the whole meeting; prioritize misheard names, then unfamiliar names and terminology. At most 10 entries.\n");
        p.Append($"- Write in {language}; keep term names in the transcript's spelling. Use [] for an empty topic or term list, and {{}} for an empty sections object. No markdown or text outside the JSON.");
    }

    private static string[] CitationIds(List<int>? ids) => ids?.Select(id => $"L{id}").ToArray() ?? [];

    private static JsonObject TopicContext(NoteTopic topic) => new()
    {
        ["title"] = topic.Title,
        ["id"] = topic.FirstLine is { } id ? $"L{id}" : null,
        ["evidence"] = JsonSerializer.SerializeToNode(CitationIds(topic.EvidenceLines), Json.Options),
        ["summary"] = topic.Summary,
        ["points"] = JsonSerializer.SerializeToNode(topic.Points.Select((text, i) =>
            new { text, evidence = CitationIds(topic.PointEvidenceLines?.ElementAtOrDefault(i)) }), Json.Options),
    };

    internal static string DiscussionContext(IEnumerable<NoteTopic> topics) => new JsonObject
    {
        ["topics"] = new JsonArray(topics.Select(TopicContext).ToArray()),
    }.ToJsonString(Json.Options);

    internal static string Context(MeetingNotes notes, NoteTemplate template, IReadOnlyList<TranscriptLine> lines,
        bool includeTopics = true)
    {
        Dictionary<double, int>? byTime = null;
        string[] Evidence(List<int>? ids, double? time)
        {
            if (ids != null) return CitationIds(ids);
            if (time is not { } t) return [];
            if (byTime == null)
            {
                byTime = [];
                for (var i = 0; i < lines.Count; i++) byTime.TryAdd(lines[i].T, i + 1);
            }
            return byTime.TryGetValue(t, out var id) ? [$"L{id}"] : [];
        }
        var topic = template.TopicSections();
        var meeting = template.MeetingSections();
        JsonObject Sections(IEnumerable<NoteSection> parts, IEnumerable<TemplateSection> columns)
        {
            var selected = new JsonObject();
            foreach (var s in columns)
            {
                if (parts.FirstOrDefault(x => x.Key == s.Key && x.Style == s.Style) is not { } part) continue;
                selected[s.Key] = JsonSerializer.SerializeToNode(part.Items.Select(i => new
                {
                    text = i.Text, evidence = Evidence(i.EvidenceLines, i.T), owner = s.Owner ? i.Owner : null,
                    due = s.Due ? i.Due : null, accepted = s.Style == "todo" ? true : (bool?)null,
                }), Json.Options);
            }
            return selected;
        }
        var current = new JsonObject { ["title"] = notes.Title };
        if (!template.Configurable || template.Summary) current["summary"] = notes.Summary;
        if (includeTopics && template.Topics)
            current["topics"] = new JsonArray(notes.Topics.Select(t =>
            {
                var node = TopicContext(t);
                if (!template.Configurable) node["start"] = t.Start;
                else if (topic.Count > 0) node["sections"] = Sections(t.Sections ?? [], topic);
                return node;
            }).ToArray());
        if (template.Configurable && meeting.Count > 0) current["sections"] = Sections(notes.Parts(), meeting);
        else if (!template.Configurable)
            foreach (var part in notes.Parts())
                current[part.Key] = JsonSerializer.SerializeToNode(part.Items.Select(i => new
                {
                    text = i.Text, owner = i.Owner, due = i.Due, evidence = CitationIds(i.EvidenceLines),
                }), Json.Options);
        if (template.Terms) current["terms"] = JsonSerializer.SerializeToNode(notes.Terms, Json.Options);
        return current.ToJsonString(Json.Options);
    }

    private static string Layout(NoteTemplate template, List<TemplateSection> topic, List<TemplateSection> meeting, bool? oldFishbone = null) =>
        JsonSerializer.Serialize(new
        {
            template.Summary, template.Topics, Fishbone = oldFishbone, template.Terms,
            topic = topic.Select(s => s.Key), meeting = meeting.Select(s => s.Key),
        }, Json.Options);

    internal static bool FitsTemplate(MeetingNotes notes, NoteTemplate template)
    {
        var topic = template.TopicSections();
        var meeting = template.MeetingSections();
        static bool Fits(IEnumerable<NoteSection> parts, IEnumerable<TemplateSection> expected) => parts.All(p =>
            expected.Any(s => s.Key == p.Key && s.Title == p.Title && s.Style == p.Style && s.Owner == p.Owner && s.Due == p.Due));
        // An old layout can differ only in its retired option. Keep its verified discussion and columns.
        return (notes.TemplateLayout == Layout(template, topic, meeting)
            || notes.TemplateLayout == Layout(template, topic, meeting, false)
            || template.Topics && notes.TemplateLayout == Layout(template, topic, meeting, true))
            && Fits(notes.Parts(), meeting) && notes.Topics.All(t => Fits(t.Sections ?? [], topic));
    }

    internal static string FactText(string? value) => value == null ? "" :
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    internal static (string Text, string Owner, string Due) ItemIdentity(NoteItem item) =>
        (FactText(item.Text), FactText(item.Owner), FactText(item.Due));

    // A later fragment may have started the same issue before it knew the earlier topic id.
    internal static bool SameTopic(NoteTopic source, NoteTopic result) => source.FirstLine == result.FirstLine
        || result.FirstLine < source.FirstLine && source.EvidenceLines!.All(result.EvidenceLines!.Contains);

    internal static IEnumerable<NoteTopic> VerifiedDiscussion(MeetingNotes? notes) =>
        (notes?.Topics ?? []).Where(t => t.FirstLine != null && t.EvidenceLines is { Count: > 0 });

    internal static bool KeepsDiscussion(IEnumerable<NoteTopic> previous, MeetingNotes result, int? previouslyCovered = null) =>
        CheckDiscussion(previous, result, previouslyCovered) == null;

    internal static DiscussionIssue? CheckDiscussion(IEnumerable<NoteTopic> previous, MeetingNotes result, int? previouslyCovered = null)
    {
        var sourcesByTopic = new Dictionary<NoteTopic, List<NoteTopic>>();
        foreach (var source in previous)
        {
            var candidates = result.Topics.Where(t => SameTopic(source, t)
                && source.EvidenceLines!.All(t.EvidenceLines!.Contains)).ToList();
            var candidate = candidates.FirstOrDefault(t => t.FirstLine == source.FirstLine) ?? candidates.FirstOrDefault();
            if (candidate == null)
            {
                var topicId = source.FirstLine is { } fl ? $"L{fl}" : "?";
                var sameId = result.Topics.FirstOrDefault(t => t.FirstLine == source.FirstLine);
                var expected = source.EvidenceLines!;
                var missing = expected.Except(sameId?.EvidenceLines ?? []).ToList();
                return new("merge_topic_dropped",
                    $"topic={topicId} required_ev={expected.Count} same_id={sameId != null} missing_ev={missing.Count}",
                    $"Keep source topic {topicId} with all of these topic-level evidence ids: {string.Join(", ", CitationIds(expected))}. "
                    + $"Missing under this id: {string.Join(", ", CitationIds(missing))}. Do not move them only to points.\n");
            }
            if (!sourcesByTopic.TryGetValue(candidate, out var sources)) sourcesByTopic[candidate] = sources = [];
            sources.Add(source);
        }
        foreach (var group in sourcesByTopic)
        {
            if (CheckPoints(group.Value, group.Key, previouslyCovered) is { } issue) return issue;
        }
        return null;
    }

    private static IEnumerable<(string Text, List<int> Evidence)> DistinctPoints(IEnumerable<NoteTopic> topics) =>
        topics.SelectMany(t => t.Points.Select((text, i) => (Text: text, Evidence: t.PointEvidenceLines?.ElementAtOrDefault(i))))
            .Where(p => p.Evidence is { Count: > 0 })
            .GroupBy(p => FactText(p.Text))
            .Select(same => (same.First().Text, same.SelectMany(p => p.Evidence!).Distinct().Order().ToList()));

    private static DiscussionIssue? CheckPoints(IEnumerable<NoteTopic> sources, NoteTopic result, int? previouslyCovered)
    {
        var known = DistinctPoints(sources).ToDictionary(p => FactText(p.Text), p => p.Evidence);
        var returned = DistinctPoints([result]).ToDictionary(p => FactText(p.Text), p => p.Evidence);
        var changed = returned.Where(p => !known.ContainsKey(p.Key)).ToList();
        // Only a distinct point with evidence from new transcript lines can displace an old point in a live update.
        var additions = previouslyCovered is { } covered ? changed.Count(p => p.Value.Exists(id => id > covered)) : 0;
        var needed = Math.Min(known.Count, MaxTopicPoints - additions);
        // A rewritten point can combine facts backed by the same line. An unchanged point preserves only itself.
        var combinedEvidence = changed.SelectMany(p => p.Value).ToHashSet();
        var kept = known.Count(p => returned.TryGetValue(p.Key, out var ids) && p.Value.Any(ids.Contains)
            || p.Value.Any(combinedEvidence.Contains));
        if (kept >= needed) return null;
        var topicId = result.FirstLine is { } fl ? $"L{fl}" : "?";
        return new("merge_points_dropped", $"topic={topicId} known={known.Count} needed={needed} kept={kept} ret={returned.Count}",
            $"Topic {topicId} dropped validated discussion points ({kept}/{needed} preserved). Keep distinct points with their original evidence ids (or cite those lines in a combined point).\n");
    }

    private static void NormalizeTopics(MeetingNotes notes, IReadOnlyList<TemplateSection> topicSections,
        IReadOnlyList<double> times, bool configurable)
    {
        // The first evidence line is the topic identity. Identical titles can describe separate issues.
        var ordered = notes.Topics.OrderBy(t => t.FirstLine).GroupBy(t => t.FirstLine);
        var topics = new List<NoteTopic>();
        foreach (var group in ordered)
        {
            var first = group.OrderBy(t => t.EvidenceLines![0]).First();
            first.EvidenceLines = group.SelectMany(t => t.EvidenceLines!).Distinct().Order().ToList();
            // If the model returns too many points, keep its priorities, then display them in time order.
            var points = DistinctPoints(group).Take(MaxTopicPoints)
                .Select(p => (p.Text, p.Evidence, Time: (double?)times[p.Evidence[0] - 1]))
                .OrderBy(p => p.Time).ThenBy(p => p.Evidence[0]).ToList();
            first.Points = points.Select(p => p.Text).ToList();
            first.PointTimes = points.Count == 0 ? null : points.Select(p => p.Time).ToList();
            first.PointEvidenceLines = points.Count == 0 ? null : points.Select(p => p.Evidence).ToList();
            if (configurable)
            {
                var byKey = group.SelectMany(t => t.Sections ?? []).ToLookup(s => s.Key);
                first.Sections = topicSections.Where(s => byKey.Contains(s.Key)).Select(s =>
                {
                    var columns = byKey[s.Key].ToList();
                    var column = columns[0];
                    column.Items = columns.SelectMany(c => c.Items).ToList();
                    return column;
                }).ToList();
            }
            topics.Add(first);
        }
        notes.Topics = topics;
        if (!configurable) return;
        var todos = new Dictionary<(string Text, string Owner, string Due), NoteItem>();
        foreach (var part in notes.AllParts())
        {
            var seen = TodoCenter.IsTodoSection(part) ? todos : new Dictionary<(string Text, string Owner, string Due), NoteItem>();
            var items = new List<NoteItem>();
            foreach (var item in part.Items.OrderBy(i => i.T))
            {
                var key = ItemIdentity(item);
                if (seen.TryAdd(key, item)) items.Add(item);
                else
                {
                    var prior = seen[key];
                    prior.EvidenceLines = prior.EvidenceLines!.Union(item.EvidenceLines!).Order().ToList();
                    prior.Support = prior.EvidenceLines.Count;
                    if (item.T is { } time && (prior.T == null || time < prior.T)) prior.T = time;
                }
            }
            part.Items = items.OrderBy(i => i.T).ToList();
        }
        notes.Sections!.RemoveAll(s => s.Items.Count == 0);
        foreach (var topic in notes.Topics) topic.Sections!.RemoveAll(s => s.Items.Count == 0);
    }
}
