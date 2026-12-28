namespace HuiYi;

internal enum MergeMode { Full, Compact, Partitioned }

internal static class NotesMergePlanner
{
    // Heuristics for how much the model would have to reproduce, not token limits.
    private const int MaxTopics = 8;
    private const int MaxChars = 6000;

    internal static MergeMode Choose(int topics, int chars)
    {
        if (topics == 0 || topics <= MaxTopics && chars <= MaxChars) return MergeMode.Full;
        if (topics <= 2 * MaxTopics && chars <= 2 * MaxChars) return MergeMode.Compact;
        return MergeMode.Partitioned;
    }

    // Never split a point from its citations. An oversized topic travels alone.
    internal static IEnumerable<string> Groups(IEnumerable<NoteTopic> topics)
    {
        var group = new List<NoteTopic>();
        foreach (var topic in topics.OrderBy(t => t.FirstLine))
        {
            if (group.Count == MaxTopics || group.Count > 0 &&
                NotesPrompt.DiscussionContext(group.Append(topic)).Length > MaxChars)
            {
                yield return NotesPrompt.DiscussionContext(group);
                group.Clear();
            }
            group.Add(topic);
        }
        if (group.Count > 0) yield return NotesPrompt.DiscussionContext(group);
    }
}
