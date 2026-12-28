using System.Text.RegularExpressions;

namespace HuiYi.Speech;

internal readonly record struct TimedPiece(int TextFrom, int TextTo, int FromSample, int ToSample);
internal sealed record TimedLine(string Text, int FromSample, int ToSample, List<LineFix>? Fixes);

/// Lays out an aligned speaker turn without changing its sample clock. Text between timed pieces,
/// such as punctuation, is kept with the preceding line (a numeric sign belongs to its number).
internal static class TimedLines
{
    private const int MaxLineSamples = 12 * Recognizer.SampleRate;
    private const int MaxCjkLineChars = 24;
    private const int MaxLatinLineChars = 84;
    private const int MinPauseSamples = Recognizer.SampleRate / 4;
    private static readonly Regex ProtectedText = new(
        @"[A-Za-z0-9_+%-]+(?:\.[A-Za-z0-9_+%-]+)*@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+|[-+−][0-9]+(?:\.[0-9]+)*|[0-9]+(?:\.[0-9]+)+",
        RegexOptions.CultureInvariant);

    internal static IEnumerable<TimedLine> Split(string text, TimedPiece[] pieces, SpeechVocabulary? vocabulary,
        CancellationToken token = default)
    {
        var starts = pieces.Select(piece => piece.TextFrom).ToArray();
        for (var i = 1; i < starts.Length; i++)
        {
            var start = starts[i];
            if (start > pieces[i - 1].TextTo && char.IsAsciiDigit(text[start]) && text[start - 1] is '-' or '+' or '−')
                starts[i]--;
        }
        var protectedSpans = ProtectedText.Matches(text);
        bool CanCut(int at)
        {
            if (SonioxFileTranscription.IsSubwordSplit(text[at - 1], text[at])) return false;
            var low = 0;
            var high = protectedSpans.Count - 1;
            while (low <= high)
            {
                var mid = low + (high - low) / 2;
                var span = protectedSpans[mid];
                if (at <= span.Index) high = mid - 1;
                else if (at >= span.Index + span.Length) low = mid + 1;
                else return false;
            }
            return true;
        }

        for (var first = 0; first < pieces.Length;)
        {
            token.ThrowIfCancellationRequested();
            var after = NextCut(first);
            yield return WholeTurn(text[(first == 0 ? 0 : starts[first])..(after == pieces.Length ? text.Length : starts[after])],
                pieces[first].FromSample, pieces[after - 1].ToSample, vocabulary);
            first = after;
        }

        int NextCut(int first)
        {
            var clause = -1;
            var pause = -1;
            var pauseGap = MinPauseSamples;
            for (var j = first; j + 1 < pieces.Length; j++)
            {
                if (!CanCut(starts[j + 1])) continue;
                var mark = starts[j + 1] - 1;
                while (mark >= starts[j] && (char.IsWhiteSpace(text[mark]) || text[mark] is '”' or '’' or '」' or '』' or ')' or '）' or '"')) mark--;
                if (mark >= starts[j])
                {
                    if (text[mark] is '。' or '？' or '！' or '?' or '!' or '.') return j + 1;
                    if (text[mark] is '，' or '、' or '；' or ',' or ';' or ':' or '：') clause = j + 1;
                }
                var gap = pieces[j + 1].FromSample - pieces[j].ToSample;
                if (gap > pauseGap) (pauseGap, pause) = (gap, j + 1);
                var maxChars = HeardText.IsCjk(text.AsSpan(starts[first], pieces[j].TextTo - starts[first]))
                    ? MaxCjkLineChars : MaxLatinLineChars;
                if (pieces[j].ToSample - pieces[first].FromSample < MaxLineSamples && pieces[j].TextTo - starts[first] < maxChars)
                    continue;
                return clause > first ? clause : pause > first ? pause : j + 1;
            }
            return pieces.Length;
        }
    }

    internal static TimedLine WholeTurn(string raw, int from, int to, SpeechVocabulary? vocabulary)
    {
        var text = HeardText.Clean(raw);
        // The shared cleaner strips a leading ASCII hyphen, including a number's sign.
        if (raw.AsSpan().TrimStart() is ['-', >= '0' and <= '9', ..]) text = "-" + text;
        if (text.Length == 0 || vocabulary == null) return new(text, from, to, null);
        try
        {
            var (fixedText, fixes) = vocabulary.Fix(text);
            return new(fixedText, from, to, LineFix.Kept(fixes, fixedText));
        }
        catch (Exception e)
        {
            Log.Debug($"asr: line glossary fix failed ({e.GetType().Name})");
            return new(text, from, to, null);
        }
    }
}
