using System.Text;
using System.Text.RegularExpressions;

namespace HuiYi;

public sealed record QaTurn(string Question, string Answer, DateTime At);

public sealed record QaQuickPrompt(string LabelKey, string PromptKey);

/// Grounded AI Q&A over a single meeting or across a group of meetings.
/// Every AI call goes through <see cref="AiClient.Chat"/> (no max_tokens, platform thinking-off,
/// content in the system message, instruction in the user message).
public static class MeetingQa
{
    public const int MaxSingleContextChars = 42_000;
    public const int MaxGroupContextChars = 42_000;
    private const int MaxHistoryTurns = 4;

    public static readonly IReadOnlyList<QaQuickPrompt> QuickPrompts =
    [
        new("写跟进邮件", "根据本次会议内容，写一封简洁专业的会后跟进邮件，包含核心结论、下一步行动项、负责人与时间节点。"),
        new("提炼争议与风险", "梳理本次会议中各方的主要分歧、待澄清问题和潜在风险，并标明相关发言人与时间点。"),
        new("按发言人总结", "按不同发言人分别总结各自的核心观点、关注重点与承诺事项。"),
        new("核对数字与时间", "列出本次会议中提到的所有具体数字、预算、指标、版本号与截止日期。"),
    ];

    public static string BuildSingleContext(
        Session session,
        string question,
        IReadOnlyList<QaTurn>? history,
        SpeakerDisplayMode defaultDisplay)
    {
        var mode = SpeakerLabels.DisplayModeOf(session, defaultDisplay);
        var numbers = SpeakerLabels.Numbers(session);
        var names = mode == SpeakerDisplayMode.NumberOnly
            ? new Dictionary<int, string>()
            : SpeakerLabels.Names(session);
        var start = session.StartedAt.ToLocalTime();

        var sb = new StringBuilder();
        sb.AppendLine("You are HuiYi's meeting Q&A assistant. Answer strictly based on the provided meeting record, user notes, and transcript.");
        sb.AppendLine("If a detail is not mentioned in the record, state clearly that it was not discussed instead of guessing.");
        sb.AppendLine("Cite real clock times (HH:mm) and speakers when helpful. Answer in the same language as the user's question unless the user asks for another language.");
        sb.AppendLine();
        sb.AppendLine($"Meeting: {session.DisplayTitle}");
        sb.AppendLine($"Started: {NotesPrompt.When(start)}");

        if (!string.IsNullOrWhiteSpace(session.UserNotes))
        {
            sb.AppendLine();
            sb.AppendLine("User's personal notes (high priority):");
            sb.AppendLine(session.UserNotes.Trim());
        }

        if (session.Notes is { IsEmpty: false } rawNotes)
        {
            var formatted = SpeakerLabels.FormatNotes(rawNotes, names, mode);
            if (!string.IsNullOrWhiteSpace(formatted.Summary))
            {
                sb.AppendLine();
                sb.AppendLine("Meeting summary:");
                sb.AppendLine(formatted.Summary);
            }
        }

        sb.AppendLine();
        sb.AppendLine("Transcript (★ marks user-starred highlights):");

        var formattedLines = new List<string>(session.Lines.Count);
        for (var i = 0; i < session.Lines.Count; i++)
        {
            var l = session.Lines[i];
            var who = SpeakerLabels.Who(l, numbers, names, mode);
            var star = l.Starred == true ? "★ " : "";
            var lineText = $"{star}[{NotesPrompt.ClockAt(start, l.T)} {who}] {l.Src}";
            if (!string.IsNullOrWhiteSpace(l.Dst) && !string.Equals(l.Dst, l.Src, StringComparison.Ordinal))
                lineText += $" ({l.Dst})";
            formattedLines.Add(lineText);
        }

        var budget = Math.Max(4_000, MaxSingleContextChars - sb.Length - 2_000);
        var totalChars = formattedLines.Sum(x => x.Length + 1);
        if (totalChars <= budget)
        {
            foreach (var row in formattedLines) sb.AppendLine(row);
        }
        else
        {
            // Compact very long transcripts by prioritizing starred lines, keyword-matched lines, and boundary context.
            var tokens = ExtractKeywords(question);
            var selected = new HashSet<int>();
            for (var i = 0; i < Math.Min(12, formattedLines.Count); i++) selected.Add(i);
            for (var i = Math.Max(0, formattedLines.Count - 12); i < formattedLines.Count; i++) selected.Add(i);
            for (var i = 0; i < session.Lines.Count; i++)
            {
                if (session.Lines[i].Starred == true)
                {
                    selected.Add(i);
                    if (i > 0) selected.Add(i - 1);
                    if (i + 1 < session.Lines.Count) selected.Add(i + 1);
                }
            }

            var scored = new List<(int Index, int Score)>();
            for (var i = 0; i < formattedLines.Count; i++)
            {
                if (selected.Contains(i)) continue;
                var score = ScoreText(formattedLines[i], tokens);
                if (score > 0) scored.Add((i, score));
            }
            scored.Sort((a, b) => b.Score.CompareTo(a.Score));

            var used = selected.Sum(i => formattedLines[i].Length + 1);
            foreach (var (idx, _) in scored)
            {
                var add = formattedLines[idx].Length + 1;
                if (used + add > budget) break;
                selected.Add(idx);
                used += add;
            }

            var ordered = selected.OrderBy(i => i).ToList();
            var prev = -1;
            foreach (var idx in ordered)
            {
                if (prev >= 0 && idx > prev + 1) sb.AppendLine("…");
                sb.AppendLine(formattedLines[idx]);
                prev = idx;
            }
        }

        AppendHistory(sb, history);
        return sb.ToString();
    }

    public static string BuildGroupContext(
        IReadOnlyList<Session> sessions,
        string groupName,
        string question,
        IReadOnlyList<QaTurn>? history,
        SpeakerDisplayMode defaultDisplay)
    {
        var tokens = ExtractKeywords(question);
        var ranked = sessions
            .Select(s =>
            {
                var score = ScoreText(s.DisplayTitle, tokens) * 3
                    + ScoreText(s.UserNotes, tokens) * 3
                    + ScoreText(s.Notes?.Summary, tokens) * 2
                    + s.Lines.Sum(l => Math.Min(2, ScoreText(l.Src, tokens) + ScoreText(l.Dst, tokens)));
                return (Session: s, Score: score);
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Session.StartedAt)
            .Take(8)
            .OrderByDescending(x => x.Session.StartedAt)
            .Select(x => x.Session)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"You are HuiYi's cross-meeting Q&A assistant for group \"{groupName}\" ({sessions.Count} meetings total, showing up to {ranked.Count} most relevant).");
        sb.AppendLine("Answer strictly based on these records. Always cite the meeting title and date in brackets like 【11月30日 项目周会】 when referencing facts.");
        sb.AppendLine("If something was not discussed in any meeting, say so clearly.");
        sb.AppendLine();

        var perMeetingBudget = Math.Max(1800, (MaxGroupContextChars - 3000) / Math.Max(1, ranked.Count));
        foreach (var s in ranked)
        {
            var mode = SpeakerLabels.DisplayModeOf(s, defaultDisplay);
            var numbers = SpeakerLabels.Numbers(s);
            var names = mode == SpeakerDisplayMode.NumberOnly ? new Dictionary<int, string>() : SpeakerLabels.Names(s);
            var start = s.StartedAt.ToLocalTime();

            var chunk = new StringBuilder();
            chunk.AppendLine($"=== 【{start:M月d日} {s.DisplayTitle}】 ({NotesPrompt.When(start)}) ===");
            if (!string.IsNullOrWhiteSpace(s.UserNotes))
                chunk.AppendLine("User notes: " + s.UserNotes.Trim());
            if (s.Notes is { IsEmpty: false } rawNotes)
            {
                var n = SpeakerLabels.FormatNotes(rawNotes, names, mode);
                if (!string.IsNullOrWhiteSpace(n.Summary))
                    chunk.AppendLine("Summary: " + n.Summary);
                foreach (var topic in n.Topics)
                    AppendSections(topic.Sections ?? [], topic.Title + " / ");
                AppendSections(n.Parts(), "");

                void AppendSections(IEnumerable<NoteSection> sections, string prefix)
                {
                    foreach (var part in sections.Where(p => p.Items.Count > 0))
                        chunk.AppendLine(prefix + part.Title + ": " + string.Join("; ", part.Items.Take(6).Select(i =>
                            i.Text + (string.IsNullOrWhiteSpace(i.Owner) ? "" : $"({i.Owner})"))));
                }
            }

            // Add starred lines and keyword-matched transcript excerpts within per-meeting budget.
            var candidates = s.Lines
                .Select((l, idx) => (Line: l, Index: idx, Score: (l.Starred == true ? 10 : 0) + ScoreText(l.Src, tokens) + ScoreText(l.Dst, tokens)))
                .Where(x => x.Score > 0 || s.Notes is null or { IsEmpty: true })
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Index)
                .Take(16)
                .OrderBy(x => x.Index);

            foreach (var c in candidates)
            {
                var who = SpeakerLabels.Who(c.Line, numbers, names, mode);
                var row = $"[{NotesPrompt.ClockAt(start, c.Line.T)} {who}] {c.Line.Src}";
                if (chunk.Length + row.Length + 2 > perMeetingBudget) break;
                chunk.AppendLine(row);
            }
            chunk.AppendLine();
            if (sb.Length + chunk.Length > MaxGroupContextChars - 2000) break;
            sb.Append(chunk);
        }

        AppendHistory(sb, history);
        return sb.ToString();
    }

    public static Task<string> AskSessionAsync(
        AiClient ai,
        Session session,
        string question,
        IReadOnlyList<QaTurn>? history = null,
        SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name,
        CancellationToken ct = default)
    {
        var q = (question ?? "").Trim();
        if (q.Length == 0) throw new ArgumentException("Question cannot be empty.", nameof(question));
        var systemContext = BuildSingleContext(session, q, history, defaultDisplay);
        return ai.Chat(systemContext, q, AiClient.Priority.Notes, json: false, maxTokens: null,
            timeout: TimeSpan.FromSeconds(90), ct: ct, temperature: 0.3);
    }

    public static Task<string> AskGroupAsync(
        AiClient ai,
        IReadOnlyList<Session> sessions,
        string groupName,
        string question,
        IReadOnlyList<QaTurn>? history = null,
        SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name,
        CancellationToken ct = default)
    {
        var q = (question ?? "").Trim();
        if (q.Length == 0) throw new ArgumentException("Question cannot be empty.", nameof(question));
        var systemContext = BuildGroupContext(sessions, groupName, q, history, defaultDisplay);
        return ai.Chat(systemContext, q, AiClient.Priority.Notes, json: false, maxTokens: null,
            timeout: TimeSpan.FromSeconds(90), ct: ct, temperature: 0.3);
    }

    private static void AppendHistory(StringBuilder sb, IReadOnlyList<QaTurn>? history)
    {
        if (history == null || history.Count == 0) return;
        sb.AppendLine();
        sb.AppendLine("Recent Q&A history:");
        foreach (var turn in history.TakeLast(MaxHistoryTurns))
        {
            sb.AppendLine($"Q: {turn.Question}");
            var ans = turn.Answer.Length > 1200 ? turn.Answer[..1200] + "…" : turn.Answer;
            sb.AppendLine($"A: {ans}");
        }
    }

    private static List<string> ExtractKeywords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var list = new List<string>();
        foreach (Match m in Regex.Matches(text, @"[\p{IsCJKUnifiedIdeographs}]{2,}|[A-Za-z0-9_.-]{2,}"))
        {
            var v = m.Value.Trim();
            if (v.Length >= 2) list.Add(v);
            // Also index 2-char bigrams for long Chinese phrases so partial matches score well.
            if (v.Length >= 4 && v[0] >= 0x4E00 && v[0] <= 0x9FFF)
            {
                for (var i = 0; i + 2 <= Math.Min(v.Length, 12); i += 2)
                    list.Add(v.Substring(i, 2));
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private static int ScoreText(string? text, List<string> tokens)
    {
        if (string.IsNullOrEmpty(text) || tokens.Count == 0) return 0;
        var score = 0;
        foreach (var t in tokens)
            if (text.Contains(t, StringComparison.OrdinalIgnoreCase)) score++;
        return score;
    }
}
