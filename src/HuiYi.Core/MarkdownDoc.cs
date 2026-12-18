using System.Text;
using System.Text.RegularExpressions;

namespace HuiYi;

/// Inline span inside a parsed Markdown block.
public abstract record MdInline;
public sealed record MdText(string Value) : MdInline;
public sealed record MdBold(string Value) : MdInline;
public sealed record MdItalic(string Value) : MdInline;
public sealed record MdBoldItalic(string Value) : MdInline;
public sealed record MdStrike(string Value) : MdInline;
public sealed record MdCode(string Value) : MdInline;
public sealed record MdLink(string Label, string Url) : MdInline;
public sealed record MdLineBreak() : MdInline;

/// Block element of a parsed Markdown document for native WPF / Avalonia rendering.
public abstract record MdBlock;
public sealed record MdHeading(int Level, IReadOnlyList<MdInline> Inlines, int LineIndex = 0) : MdBlock;
public sealed record MdParagraph(IReadOnlyList<MdInline> Inlines) : MdBlock;
public sealed record MdBulletItem(IReadOnlyList<MdInline> Inlines, int Indent) : MdBlock;
public sealed record MdNumberedItem(string Number, IReadOnlyList<MdInline> Inlines, int Indent) : MdBlock;
public sealed record MdTaskItem(bool Checked, int LineIndex, IReadOnlyList<MdInline> Inlines, int Indent) : MdBlock;
public sealed record MdQuote(IReadOnlyList<MdInline> Inlines) : MdBlock;
public sealed record MdCodeBlock(string Language, string Code) : MdBlock;
public sealed record MdTable(IReadOnlyList<IReadOnlyList<MdInline>> Headers, IReadOnlyList<IReadOnlyList<IReadOnlyList<MdInline>>> Rows) : MdBlock;
public sealed record MdDivider() : MdBlock;

/// Zero-dependency Markdown parser tuned for meeting notes, outlines, and teleprompter scripts.
public static partial class MarkdownDoc
{
    [GeneratedRegex(@"^(#{1,4})\s+(.+?)\s*#*$")]
    private static partial Regex HeadingRx();

    [GeneratedRegex(@"^(\s*)(?:[-*+]|•)\s+\[([ xX])\]\s*(.*)$")]
    private static partial Regex TaskRx();

    [GeneratedRegex(@"^(\s*)(?:[-*+]|•)\s+(.+)$")]
    private static partial Regex BulletRx();

    [GeneratedRegex(@"^(\s*)(\d+)[.)]\s+(.+)$")]
    private static partial Regex NumberedRx();

    [GeneratedRegex(@"^(\*{3,}|-{3,}|_{3,})\s*$")]
    private static partial Regex DividerRx();

    [GeneratedRegex(@"^\|?\s*:?-{1,}:?\s*(\|\s*:?-{1,}:?\s*)+\|?\s*$")]
    private static partial Regex TableSepRx();

    public static IReadOnlyList<MdBlock> Parse(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return [];
        var rawLines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var blocks = new List<MdBlock>();
        var i = 0;

        while (i < rawLines.Length)
        {
            var line = rawLines[i];
            var trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                i++;
                continue;
            }

            // Fenced code block (``` or ~~~)
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                var fence = trimmed[..3];
                var lang = trimmed[3..].Trim();
                var sb = new StringBuilder();
                i++;
                while (i < rawLines.Length)
                {
                    if (rawLines[i].Trim().StartsWith(fence, StringComparison.Ordinal))
                    {
                        i++;
                        break;
                    }
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(rawLines[i]);
                    i++;
                }
                blocks.Add(new MdCodeBlock(lang, sb.ToString()));
                continue;
            }

            // Divider
            if (DividerRx().IsMatch(trimmed))
            {
                blocks.Add(new MdDivider());
                i++;
                continue;
            }

            // Heading (# .. ####)
            if (HeadingRx().Match(trimmed) is { Success: true } hm)
            {
                blocks.Add(new MdHeading(hm.Groups[1].Value.Length, ParseInlines(hm.Groups[2].Value), i));
                i++;
                continue;
            }

            // Table: current line has pipes and next line is a separator row
            if (line.Contains('|') && i + 1 < rawLines.Length && TableSepRx().IsMatch(rawLines[i + 1].Trim()))
            {
                var headers = SplitTableRow(line).Select(ParseInlines).ToList();
                var rows = new List<IReadOnlyList<IReadOnlyList<MdInline>>>();
                i += 2;
                while (i < rawLines.Length)
                {
                    var rowLine = rawLines[i];
                    if (string.IsNullOrWhiteSpace(rowLine) || !rowLine.Contains('|')) break;
                    var cells = SplitTableRow(rowLine);
                    // Pad or trim to header count for clean grid alignment.
                    while (cells.Count < headers.Count) cells.Add("");
                    if (cells.Count > headers.Count) cells = cells.Take(headers.Count).ToList();
                    rows.Add(cells.Select(ParseInlines).ToList());
                    i++;
                }
                blocks.Add(new MdTable(headers, rows));
                continue;
            }

            // Blockquote (> ...)
            if (trimmed.StartsWith('>'))
            {
                var quoteInlines = new List<MdInline>();
                while (i < rawLines.Length && rawLines[i].TrimStart().StartsWith('>'))
                {
                    var q = rawLines[i].TrimStart()[1..];
                    if (q.StartsWith(' ')) q = q[1..];
                    if (quoteInlines.Count > 0) quoteInlines.Add(new MdLineBreak());
                    quoteInlines.AddRange(ParseInlines(q));
                    i++;
                }
                blocks.Add(new MdQuote(quoteInlines));
                continue;
            }

            // Task list item (- [ ] / - [x])
            if (TaskRx().Match(line) is { Success: true } tm)
            {
                var indent = IndentLevel(tm.Groups[1].Value);
                var isChecked = tm.Groups[2].Value is "x" or "X";
                blocks.Add(new MdTaskItem(isChecked, i, ParseInlines(tm.Groups[3].Value), indent));
                i++;
                continue;
            }

            // Bullet list item
            if (BulletRx().Match(line) is { Success: true } bm)
            {
                var indent = IndentLevel(bm.Groups[1].Value);
                blocks.Add(new MdBulletItem(ParseInlines(bm.Groups[2].Value), indent));
                i++;
                continue;
            }

            // Ordered list item
            if (NumberedRx().Match(line) is { Success: true } nm)
            {
                var indent = IndentLevel(nm.Groups[1].Value);
                blocks.Add(new MdNumberedItem(nm.Groups[2].Value, ParseInlines(nm.Groups[3].Value), indent));
                i++;
                continue;
            }

            // Paragraph: preserve single line breaks so pasted outlines keep their shape.
            var paraInlines = new List<MdInline>();
            while (i < rawLines.Length)
            {
                var cur = rawLines[i];
                var ct = cur.Trim();
                if (ct.Length == 0
                    || ct.StartsWith("```", StringComparison.Ordinal)
                    || ct.StartsWith("~~~", StringComparison.Ordinal)
                    || ct.StartsWith('>')
                    || DividerRx().IsMatch(ct)
                    || HeadingRx().IsMatch(ct)
                    || TaskRx().IsMatch(cur)
                    || BulletRx().IsMatch(cur)
                    || NumberedRx().IsMatch(cur)
                    || (cur.Contains('|') && i + 1 < rawLines.Length && TableSepRx().IsMatch(rawLines[i + 1].Trim())))
                {
                    break;
                }
                if (paraInlines.Count > 0) paraInlines.Add(new MdLineBreak());
                paraInlines.AddRange(ParseInlines(cur));
                i++;
            }
            if (paraInlines.Count > 0) blocks.Add(new MdParagraph(paraInlines));
        }

        return blocks;
    }

    private static int IndentLevel(string spaces)
    {
        var cols = 0;
        foreach (var ch in spaces) cols += ch == '\t' ? 4 : 1;
        return Math.Clamp(cols / 2, 0, 4);
    }

    private static List<string> SplitTableRow(string line)
    {
        var s = line.Trim();
        if (s.StartsWith('|')) s = s[1..];
        if (s.EndsWith('|') && !s.EndsWith(@"\|", StringComparison.Ordinal)) s = s[..^1];
        var cells = new List<string>();
        var cur = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == '|')
            {
                cur.Append('|');
                i++;
            }
            else if (s[i] == '|')
            {
                cells.Add(cur.ToString().Trim());
                cur.Clear();
            }
            else
            {
                cur.Append(s[i]);
            }
        }
        cells.Add(cur.ToString().Trim());
        return cells;
    }

    /// Flattens parsed inline spans into plain text (useful for table-of-contents labels).
    public static string PlainText(IReadOnlyList<MdInline> inlines)
    {
        if (inlines.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var item in inlines)
        {
            switch (item)
            {
                case MdText t: sb.Append(t.Value); break;
                case MdBold b: sb.Append(b.Value); break;
                case MdItalic it: sb.Append(it.Value); break;
                case MdBoldItalic bi: sb.Append(bi.Value); break;
                case MdStrike st: sb.Append(st.Value); break;
                case MdCode c: sb.Append(c.Value); break;
                case MdLink l: sb.Append(l.Label); break;
                case MdLineBreak: sb.Append(' '); break;
            }
        }
        return sb.ToString().Trim();
    }

    /// Parses inline formatting spans without dropping unmatched delimiter characters.
    public static IReadOnlyList<MdInline> ParseInlines(string text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var result = new List<MdInline>();
        var plain = new StringBuilder();
        var i = 0;

        void Flush()
        {
            if (plain.Length == 0) return;
            result.Add(new MdText(plain.ToString()));
            plain.Clear();
        }

        while (i < text.Length)
        {
            var c = text[i];

            // Inline code: `...`
            if (c == '`')
            {
                var close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    Flush();
                    result.Add(new MdCode(text[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }

            // Link: [label](https://...)
            if (c == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        var label = text[(i + 1)..closeBracket];
                        var url = text[(closeBracket + 2)..closeParen].Trim();
                        if (IsSafeHttpUrl(url))
                        {
                            Flush();
                            result.Add(new MdLink(label, url));
                            i = closeParen + 1;
                            continue;
                        }
                    }
                }
            }

            // Bold + italic: ***...***
            if (MatchDelim(text, i, "***", out var biEnd))
            {
                Flush();
                result.Add(new MdBoldItalic(text[(i + 3)..biEnd]));
                i = biEnd + 3;
                continue;
            }

            // Bold: **...** or __...__
            if (MatchDelim(text, i, "**", out var bEnd))
            {
                Flush();
                result.Add(new MdBold(text[(i + 2)..bEnd]));
                i = bEnd + 2;
                continue;
            }
            if (MatchDelim(text, i, "__", out var b2End))
            {
                Flush();
                result.Add(new MdBold(text[(i + 2)..b2End]));
                i = b2End + 2;
                continue;
            }

            // Strikethrough: ~~...~~
            if (MatchDelim(text, i, "~~", out var sEnd))
            {
                Flush();
                result.Add(new MdStrike(text[(i + 2)..sEnd]));
                i = sEnd + 2;
                continue;
            }

            // Italic: *...* (require non-space right after opening * so math like "2 * 3" stays plain)
            if (c == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                var close = text.IndexOf('*', i + 1);
                if (close > i + 1 && !char.IsWhiteSpace(text[close - 1]))
                {
                    Flush();
                    result.Add(new MdItalic(text[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }

            plain.Append(c);
            i++;
        }

        Flush();
        return result;
    }

    private static bool MatchDelim(string text, int start, string delim, out int end)
    {
        end = -1;
        if (!text.AsSpan(start).StartsWith(delim, StringComparison.Ordinal)) return false;
        var after = start + delim.Length;
        if (after >= text.Length || char.IsWhiteSpace(text[after])) return false;
        var close = text.IndexOf(delim, after, StringComparison.Ordinal);
        if (close <= after || char.IsWhiteSpace(text[close - 1])) return false;
        end = close;
        return true;
    }

    public static bool IsSafeHttpUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
