using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HuiYi;

/// 整理稿 (issue #61): the transcript made readable — fillers, stutters and broken sentences gone —
/// with every fact as said. Between 逐字稿 (everything, raw) and 纪要 (compressed). Not in Cicada's format.
public sealed class CleanTranscript
{
    public List<CleanParagraph> Paragraphs { get; set; } = [];
    /// How many transcript lines it was written from: fewer than the meeting has now means it is behind.
    public int Covered { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// One speaker's consecutive lines, cleaned. The paragraph's bounds are ours, never the AI's, so a
/// speaker or a timestamp can't be lost or moved.
public sealed class CleanParagraph
{
    /// The transcript lines it was written from, in order (their ids): the speaker, 回听 and 原文 come from these.
    public List<string> Lines { get; set; } = [];
    /// Seconds from the start: its first line's.
    public double T { get; set; }
    public string Text { get; set; } = "";
    /// True when the original text was kept: the AI left it out or changed a number in it.
    public bool? Kept { get; set; }
    /// Words that look misheard but the glossary didn't cover: shown for the user to check, never fixed silently.
    public List<CleanFlag>? Flags { get; set; }
}

public sealed class CleanFlag
{
    /// The words as they stand in the paragraph's text.
    public string Text { get; set; } = "";
    /// Why it looks wrong / what it might be.
    public string Note { get; set; } = "";
}

/// Splitting the transcript into paragraphs, the request, and the checks on the reply.
public static class CleanupPrompt
{
    /// A pause this long starts a new paragraph even for the same speaker.
    public const double PauseSeconds = 30;
    /// A paragraph grows to about this many characters, then the next line starts another.
    public const int ParagraphChars = 600;
    /// The transcript's share of one request: the reply is about as long, so smaller than the notes'.
    public const int ChunkChars = 6000;

    public sealed record Group(List<TranscriptLine> Lines)
    {
        public string Text => Join(Lines.Select(l => l.Src));
    }

    /// Consecutive lines of one speaker, cut at long pauses and at about `ParagraphChars`.
    public static List<Group> Paragraphs(IReadOnlyList<TranscriptLine> lines)
    {
        var groups = new List<Group>();
        List<TranscriptLine>? current = null;
        string? who = null;
        var chars = 0;
        double lastEnd = 0;
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l.Src)) continue;
            var key = l.Speaker == "me" ? "me" : $"them:{l.Voice?.ToString() ?? "?"}";
            if (current == null || key != who || l.T - lastEnd > PauseSeconds || chars + l.Src.Length > ParagraphChars && chars > 0)
            {
                current = [];
                groups.Add(new Group(current));
                who = key;
                chars = 0;
            }
            current.Add(l);
            chars += l.Src.Length;
            lastEnd = l.End ?? l.T;
        }
        return groups;
    }

    /// Paragraphs into requests of about `ChunkChars` of transcript each.
    public static List<List<int>> Chunks(IReadOnlyList<Group> groups)
    {
        var chunks = new List<List<int>>();
        var current = new List<int>();
        var chars = 0;
        for (var i = 0; i < groups.Count; i++)
        {
            var len = groups[i].Text.Length + 20;
            if (current.Count > 0 && chars + len > ChunkChars)
            {
                chunks.Add(current);
                current = [];
                chars = 0;
            }
            current.Add(i);
            chars += len;
        }
        if (current.Count > 0) chunks.Add(current);
        return chunks;
    }

    /// Lines of a paragraph as one text: CJK lines run on, Latin ones get a space.
    public static string Join(IEnumerable<string> parts)
    {
        var sb = new StringBuilder();
        foreach (var raw in parts)
        {
            var p = raw.Trim();
            if (p.Length == 0) continue;
            if (sb.Length > 0 && IsLatinEdge(sb[^1]) && IsLatinEdge(p[0])) sb.Append(' ');
            sb.Append(p);
        }
        return sb.ToString();
    }

    private static bool IsLatinEdge(char c) => c < 0x2E80 && !char.IsWhiteSpace(c);

    public static string Build(IReadOnlyList<Group> groups, IReadOnlyList<int> chunk, Func<TranscriptLine, string> who, IReadOnlyList<string> glossary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You turn a meeting's speech-recognition transcript into a clean, readable text (整理稿). It sits between the raw transcript and the meeting notes: as complete as the transcript, as readable as written prose.");
        sb.AppendLine();
        sb.AppendLine("Rules for each paragraph:");
        sb.AppendLine("- Remove filler words and verbal tics (嗯, 啊, 呃, 那个, 就是说, 然后呢, 对吧, um, uh, you know, like…), but keep words that carry meaning in context (然后 for sequence, 就是 for an explanation).");
        sb.AppendLine("- Merge sentences broken by pauses; delete meaningless repetitions (这个这个这个方案 → 这个方案), but keep a repetition the speaker used for emphasis.");
        sb.AppendLine("- Re-punctuate by meaning. Keep each sentence's mood: a question stays a question.");
        sb.AppendLine("- Never change, round or 'correct' facts: numbers, dates, amounts, names, decisions, owners, deadlines stay exactly as said. Add nothing that was not said; draw no conclusions for the speaker; do not summarise or shorten beyond removing fillers and repetitions.");
        sb.AppendLine("- Keep the language the paragraph was spoken in. Never translate.");
        sb.AppendLine("- Each paragraph is one speaker: never move words between paragraphs, never merge or split paragraphs.");
        sb.AppendLine("- When a word looks misrecognised and the glossary does not cover it, keep it as it is and flag it: give the exact words as they stand in your text and a short note (in the paragraph's language) of what it may be. Flag only real doubts, at most a few per paragraph.");
        if (glossary.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("The user's glossary — always write these exactly so; a word that sounds like one of them is that word: " + string.Join("; ", glossary));
        }
        sb.AppendLine();
        sb.AppendLine("Reply with JSON only: {\"paragraphs\":[{\"id\":<number>,\"text\":\"<cleaned text>\",\"flags\":[{\"text\":\"<words>\",\"note\":\"<why>\"}]}]} — one entry for every paragraph below, same ids, flags omitted when none.");
        sb.AppendLine();
        sb.AppendLine("Paragraphs:");
        foreach (var i in chunk)
            sb.AppendLine($"[P{i + 1} {who(groups[i].Lines[0])}] {groups[i].Text}");
        return sb.ToString();
    }

    /// The reply's paragraphs by id; null when it is not the JSON asked for.
    public static Dictionary<int, (string Text, List<CleanFlag> Flags)>? Parse(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        if (JsonMend.Object(raw[start..(end + 1)], out _) is not { } obj || obj["paragraphs"] is not JsonArray items) return null;
        var outp = new Dictionary<int, (string, List<CleanFlag>)>();
        foreach (var item in items.OfType<JsonObject>())
        {
            var id = item["id"] switch
            {
                JsonValue v when v.TryGetValue<int>(out var n) => n,
                JsonValue v when v.TryGetValue<string>(out var s) && int.TryParse(s.TrimStart('P', 'p'), out var n) => n,
                _ => 0,
            };
            if (id <= 0 || item["text"] is not JsonValue tv || !tv.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text)) continue;
            var flags = new List<CleanFlag>();
            if (item["flags"] is JsonArray fs)
                foreach (var f in fs.OfType<JsonObject>())
                    if (f["text"]?.GetValue<string>() is { Length: > 0 } ft)
                        flags.Add(new CleanFlag { Text = ft.Trim(), Note = (f["note"]?.GetValue<string>() ?? "").Trim() });
            outp[id] = (text.Trim(), flags);
        }
        return outp;
    }

    private static readonly Regex Digits = new(@"\d+(?:[.,:：/]\d+)*", RegexOptions.Compiled);

    /// The cleaned text may be used for this original: it keeps every number exactly (none dropped,
    /// changed or made up) and was not cut down to a summary.
    public static bool Faithful(string original, string cleaned)
    {
        static List<string> Numbers(string s) => Digits.Matches(s).Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
        if (!Numbers(original).SequenceEqual(Numbers(cleaned))) return false;
        // Fillers and repeats rarely make more than half a paragraph; less than that left is a summary.
        return original.Length < 24 || cleaned.Length >= original.Length * 0.4;
    }

    /// One paragraph from a reply's entry, or the original text kept when the entry is missing or unfaithful.
    public static CleanParagraph Paragraph(Group g, (string Text, List<CleanFlag> Flags)? reply)
    {
        var original = g.Text;
        var p = new CleanParagraph { Lines = g.Lines.Select(l => l.Id).ToList(), T = g.Lines[0].T };
        if (reply is { } r && Faithful(original, r.Text))
        {
            p.Text = r.Text;
            var flags = r.Flags.Where(f => r.Text.Contains(f.Text, StringComparison.Ordinal)).Take(5).ToList();
            p.Flags = flags.Count > 0 ? flags : null;
        }
        else
        {
            p.Text = original;
            p.Kept = true;
        }
        return p;
    }
}

/// Writes a meeting's 整理稿 with the AI, one meeting at a time.
public sealed class CleanupEngine
{
    public enum State { Idle, Working, Failed }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(180);
    private const int Attempts = 2;

    private readonly AiClient ai;
    private readonly SessionStore store;
    private readonly object gate = new();
    private readonly Queue<string> queue = new();

    public State Status { get; private set; } = State.Idle;
    /// The meeting being written now (null: none).
    public string? WorkingId { get; private set; }
    /// Requests done / all requests, for the one being written.
    public int Done { get; private set; }
    public int Total { get; private set; }
    public string? LastFailedId { get; private set; }
    /// What went wrong, for the user (never transcript text or a key).
    public string? LastError { get; private set; }
    public event Action? Changed;

    public Glossary? Terms { get; set; }
    public Func<bool> UseGlossary { get; set; } = () => true;
    public Func<Session, string?> GlossaryProject { get; set; } = _ => null;
    public Func<Session, string?> Template { get; set; } = _ => null;

    public CleanupEngine(AiClient ai, SessionStore store)
    {
        this.ai = ai;
        this.store = store;
    }

    public bool IsQueued(string id)
    {
        lock (gate) return WorkingId == id || queue.Contains(id);
    }

    /// Writes (or writes again) a meeting's 整理稿; a meeting already waiting is not added twice.
    public void Generate(string id)
    {
        lock (gate)
        {
            if (WorkingId == id || queue.Contains(id)) return;
            if (LastFailedId == id) { LastFailedId = null; LastError = null; }
            if (ai.HasKey && ai.State == AiClient.KeyState.Invalid) ai.Refresh();
            if (WorkingId != null)
            {
                queue.Enqueue(id);
                Changed?.Invoke();
                return;
            }
            WorkingId = id;
        }
        _ = Task.Run(() => Run(id));
    }

    private async Task Run(string id)
    {
        while (true)
        {
            await Write(id);
            lock (gate)
            {
                if (queue.Count == 0)
                {
                    WorkingId = null;
                    break;
                }
                id = queue.Dequeue();
                WorkingId = id;
            }
        }
        Changed?.Invoke();
    }

    private async Task Write(string id)
    {
        var started = DateTime.Now;
        try
        {
            var session = store.Get(id);
            var lines = store.LinesOf(id);
            if (session == null || lines.Count == 0)
            {
                Fail(id, HuiYi.Localization.L.T("这场会议还没有对话内容"));
                return;
            }
            if (!ai.HasKey)
            {
                Fail(id, HuiYi.Localization.L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"));
                return;
            }
            var groups = CleanupPrompt.Paragraphs(lines);
            var chunks = CleanupPrompt.Chunks(groups);
            Status = State.Working;
            Done = 0;
            Total = chunks.Count;
            Changed?.Invoke();

            // Speakers go to the AI as numbers only: names add nothing to cleaning and stay on this computer.
            var numbers = SpeakerLabels.Numbers(lines, session.VoiceNames);
            string Who(TranscriptLine l) => l.Speaker == "me" ? "我" : numbers.TryGetValue(l.Id, out var n) ? $"发言人{n}" : "发言人";
            var glossary = UseGlossary()
                ? Terms?.ForNotes(string.Join("\n", lines.Select(l => l.Src)), Template(session), GlossaryProject(session)) ?? []
                : [];
            var replies = new Dictionary<int, (string, List<CleanFlag>)>();
            foreach (var chunk in chunks)
            {
                var prompt = CleanupPrompt.Build(groups, chunk, Who, glossary);
                Dictionary<int, (string, List<CleanFlag>)>? parsed = null;
                for (var attempt = 1; attempt <= Attempts && parsed == null; attempt++)
                {
                    var raw = await ai.Chat(prompt, "Clean up these paragraphs. Reply with the JSON only.", AiClient.Priority.Notes,
                        json: true, maxTokens: null, timeout: Timeout);
                    parsed = CleanupPrompt.Parse(raw);
                    if (parsed == null) Log.Debug($"cleanup: reply not readable (attempt {attempt})");
                }
                if (parsed == null) throw new AiException(AiFailure.Parse);
                foreach (var i in chunk)
                    if (parsed.TryGetValue(i + 1, out var r)) replies[i] = r;
                Done++;
                Changed?.Invoke();
            }
            var clean = new CleanTranscript
            {
                Paragraphs = groups.Select((g, i) => CleanupPrompt.Paragraph(g, replies.TryGetValue(i, out var r) ? r : null)).ToList(),
                Covered = lines.Count,
                UpdatedAt = DateTime.UtcNow,
            };
            store.SetCleaned(id, clean);
            Status = State.Idle;
            Log.Debug($"cleanup: {lines.Count} lines → {clean.Paragraphs.Count} paragraphs ({clean.Paragraphs.Count(p => p.Kept == true)} kept as said) in {(int)(DateTime.Now - started).TotalSeconds} s");
        }
        catch (AiException e)
        {
            Fail(id, e.Failure switch
            {
                AiFailure.NoKey => HuiYi.Localization.L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"),
                AiFailure.InvalidKey => HuiYi.Localization.L.T("AI 服务的 API Key 无效或余额不足，请在「设置 › AI 服务」检查"),
                AiFailure.Forbidden => AiClient.FormatForbiddenError(e.Detail),
                AiFailure.RateLimited => HuiYi.Localization.L.T("请求太多，稍后再试"),
                AiFailure.Timeout => HuiYi.Localization.L.T("AI 生成整理稿超时，请检查网络或切换模型后重试"),
                AiFailure.Network => HuiYi.Localization.L.T("无法连接 AI 服务，请检查网络或代理设置"),
                AiFailure.Http => HuiYi.Localization.L.F("AI 服务返回错误（{0}），请检查模型配置或额度", e.Message),
                _ => HuiYi.Localization.L.T("AI 返回内容未能解析为有效整理稿，请重试或切换模型"),
            });
            Log.Debug($"cleanup: failed {e.Failure}");
        }
        catch (Exception e)
        {
            Fail(id, HuiYi.Localization.L.T("生成整理稿时发生异常，请重试"));
            Log.Debug($"cleanup: failed {e.GetType().Name}");
        }
    }

    private void Fail(string id, string message)
    {
        Status = State.Failed;
        LastFailedId = id;
        LastError = message;
        Changed?.Invoke();
    }
}
