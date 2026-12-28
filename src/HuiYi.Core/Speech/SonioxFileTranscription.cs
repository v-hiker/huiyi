namespace HuiYi.Speech;

internal sealed record SonioxFileDiagnostics(int OverlappingTokenPairs, double MaximumMergedAnchorSeconds);

/// Transcribes one fully decoded audio track, with the same WAV available for optional local replay.
public static class SonioxFileTranscription
{
    public static async Task<Session> RunAsync(string title, Func<string, CancellationToken, Task<int>> prepareAudio,
        SonioxAsyncClient client, Func<bool> confirmUpload, string? language,
        SpeechVocabulary? vocabulary, IProgress<SonioxFileProgress>? progress, CancellationToken token,
        string? saveAudioWavPath = null)
    {
        token.ThrowIfCancellationRequested();
        if (!confirmUpload()) throw new OperationCanceledException(token);
        token.ThrowIfCancellationRequested();

        var started = DateTime.UtcNow;
        var wav = saveAudioWavPath ?? Path.Combine(Path.GetTempPath(), $"huiyi-soniox-{Guid.NewGuid():N}.wav");
        var keep = false;
        try
        {
            var count = await prepareAudio(wav, token).ConfigureAwait(false);
            if (count <= 0) throw new MediaImportException(MediaFailure.NoAudioTrack);
            var seconds = count / (double)Recognizer.SampleRate;
            Stream OpenAudio() => new FileStream(wav, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var words = await client.RecognizeAsync(OpenAudio, new FileInfo(wav).Length, seconds,
                language, vocabulary, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var lines = MakeLines(words, count, vocabulary, token);
            if (lines.Count == 0) throw new SonioxFileException(SonioxFileFailure.NoText);
            keep = saveAudioWavPath != null;
            return new Session
            {
                Title = title, Renamed = true,
                StartedAt = started, EndedAt = started.AddSeconds(seconds), Lines = [.. lines],
            };
        }
        finally
        {
            if (!keep)
            {
                try { File.Delete(wav); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { Log.Debug($"soniox async: temporary audio cleanup failed ({e.GetType().Name})"); }
            }
        }
    }

    internal static IReadOnlyList<TranscriptLine> MakeLines(IReadOnlyList<SonioxFileToken> tokens, int sampleCount,
        SpeechVocabulary? vocabulary, CancellationToken token = default, Action<SonioxFileDiagnostics>? diagnostics = null)
    {
        // Soniox piece text already carries its spaces. Only delimit at a change of speaker;
        // TimedLines, not the wire adapter, owns all sentence/pause boundaries inside each turn.
        var lines = new List<TranscriptLine>();
        var overlappingPairs = 0;
        var maxMergedSpan = 0;
        int? previousWordEndMs = null;
        var runs = new List<(string? Speaker, List<SonioxFileToken> Tokens)>();
        foreach (var piece in tokens)
        {
            if (piece?.Text is not { Length: > 0 } text || text is "<end>" or "<fin>" || piece.TranslationStatus == "translation") continue;
            if (diagnostics != null && IsTimed(piece))
            {
                if (piece.StartMs < previousWordEndMs) overlappingPairs++;
                previousWordEndMs = piece.EndMs;
            }
            if (runs.Count == 0 || piece.Speaker != null && text.Any(char.IsLetterOrDigit) && piece.Speaker != runs[^1].Speaker)
                runs.Add((piece.Speaker, []));
            runs[^1].Tokens.Add(piece);
        }
        var occupied = runs.Select(run => ParseSpeaker(run.Speaker)).OfType<int>().ToHashSet();
        var aliases = new Dictionary<string, int>(StringComparer.Ordinal);
        int NextVoice()
        {
            var next = 0;
            while (!occupied.Add(next)) next++;
            return next;
        }
        var nextStarts = new int[runs.Count];
        var next = sampleCount;
        for (var i = runs.Count - 1; i >= 0; i--)
        {
            nextStarts[i] = next;
            var first = runs[i].Tokens.FirstOrDefault(IsTimed);
            if (first != null) next = ToSample(first.StartMs!.Value, sampleCount);
        }
        var previousEnd = 0;
        for (var i = 0; i < runs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (speaker, pieces) = runs[i];
            if (!pieces.Any(Readable)) continue;
            var voice = ParseSpeaker(speaker);
            if (voice == null && speaker != null)
            {
                if (!aliases.TryGetValue(speaker, out var id)) aliases.Add(speaker, id = NextVoice());
                voice = id;
            }
            var anchors = Align(pieces, previousEnd, nextStarts[i], sampleCount, ref maxMergedSpan);
            if (anchors.Count == 0)
            {
                // No room to replay an overlapping turn; don't manufacture a one-sample line.
                var gap = nextStarts[i] - previousEnd;
                if (gap < 2 || pieces.Any(IsTimed)) continue;
                var end = previousEnd + Math.Min(Rate, gap / 2);
                var text = string.Concat(pieces.Select(p => p.Text));
                AddLine(TimedLines.WholeTurn(text, previousEnd, end, vocabulary), DominantLanguage(pieces, text), voice, lines);
                previousEnd = end;
                continue;
            }

            MakeTurnLines(pieces, anchors, voice, vocabulary, token, lines);
            previousEnd = anchors[^1].To;
        }
        diagnostics?.Invoke(new(overlappingPairs, maxMergedSpan / (double)Rate));
        return lines;
    }

    private const int Rate = Recognizer.SampleRate;
    private const int MaxMergedSamples = 30 * Rate;

    private sealed record Anchor(int First, int Last, int From, int To);
    private static bool Readable(SonioxFileToken token) => token.Text!.Any(char.IsLetterOrDigit);
    private static bool IsTimed(SonioxFileToken token) => token.StartMs is >= 0 && token.EndMs > token.StartMs && Readable(token);
    private static int ToSample(int ms, int maximum) => (int)Math.Min(maximum, (long)ms * (Rate / 1000));

    private static List<Anchor> Align(List<SonioxFileToken> pieces, int runStart, int nextStart, int sampleCount, ref int maxMergedSpan)
    {
        var anchors = new List<Anchor>();
        // Preserve word boundaries across small overlaps; de-duplicate overlapping subword clocks.
        for (var i = 0; i < pieces.Count; i++)
        {
            if (!IsTimed(pieces[i])) continue;
            var from = Math.Max(runStart, ToSample(pieces[i].StartMs!.Value, sampleCount));
            var to = ToSample(pieces[i].EndMs!.Value, sampleCount);
            if (to <= from) continue;
            if (anchors.Count > 0 && from < anchors[^1].To)
            {
                var last = anchors[^1];
                var overlap = Math.Min(last.To, to) - from;
                var merged = Math.Max(to, last.To) - last.From;
                var subword = i == last.Last + 1 && IsSubwordSplit(pieces[last.Last].Text![^1], pieces[i].Text![0]);
                if (merged <= MaxMergedSamples && (subword || overlap * 2L > Math.Min(to - from, last.To - last.From)))
                {
                    anchors[^1] = last with { Last = i, To = Math.Max(last.To, to) };
                    maxMergedSpan = Math.Max(maxMergedSpan, merged);
                    continue;
                }
                from = last.To;
            }
            if (to > from) anchors.Add(new(i, i, from, to));
        }
        if (anchors.Count == 0) return anchors;

        // Fill gaps with evenly spaced clocks for text-only and zero-duration tokens. If they
        // share a boundary with another clock, keep the text with its nearest timed anchor.
        var aligned = new List<Anchor>(anchors.Count);
        var missing = new List<int>();
        var begin = 0;
        for (var a = 0; a <= anchors.Count; a++)
        {
            var upper = a < anchors.Count ? anchors[a].First : pieces.Count;
            var from = aligned.Count > 0 ? aligned[^1].To : runStart;
            var to = a < anchors.Count ? anchors[a].From : nextStart;
            missing.Clear();
            for (var i = begin; i < upper; i++) if (Readable(pieces[i])) missing.Add(i);
            if (missing.Count > 0)
            {
                if (to - from >= missing.Count)
                {
                    // Do not stretch trailing/leading unclocked words across minutes of silence.
                    var slack = (long)missing.Count * (Rate / 4);
                    if (a == 0) from = (int)Math.Max(from, to - slack);
                    if (a == anchors.Count) to = (int)Math.Min(to, from + slack);
                    for (var i = 0; i < missing.Count; i++)
                        aligned.Add(new(missing[i], missing[i], from + (int)((long)(to - from) * i / missing.Count),
                            from + (int)((long)(to - from) * (i + 1) / missing.Count)));
                }
                else if (aligned.Count == 0)
                    anchors[a] = anchors[a] with { First = missing[0] };
                else
                    aligned[^1] = aligned[^1] with { Last = missing[^1] };
            }
            if (a >= anchors.Count) break;
            aligned.Add(anchors[a]);
            begin = anchors[a].Last + 1;
        }
        return aligned;
    }

    private static bool IsCjk(char c) => c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '鿿'
        or >= '가' and <= '힯';

    internal static bool IsSubwordSplit(char before, char after) =>
        char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after) && !IsCjk(before) && !IsCjk(after);

    private static void MakeTurnLines(List<SonioxFileToken> pieces, List<Anchor> anchors, int? voice,
        SpeechVocabulary? vocabulary, CancellationToken token, List<TranscriptLine> lines)
    {
        var offsets = new int[pieces.Count + 1];
        for (var i = 0; i < pieces.Count; i++) offsets[i + 1] = offsets[i] + pieces[i].Text!.Length;
        var text = string.Concat(pieces.Select(p => p.Text));
        var timed = anchors.Select(a => new TimedPiece(offsets[a.First], offsets[a.Last + 1], a.From, a.To)).ToArray();
        var at = 0;
        foreach (var part in TimedLines.Split(text, timed, vocabulary, token))
        {
            token.ThrowIfCancellationRequested();
            var fromAnchor = at;
            while (at < anchors.Count && anchors[at].From < part.ToSample) at++;
            var lineLanguage = DominantLanguage(pieces.GetRange(anchors[fromAnchor].First,
                anchors[at - 1].Last - anchors[fromAnchor].First + 1), part.Text);
            AddLine(part, lineLanguage, voice, lines);
        }
    }

    private static void AddLine(TimedLine part, string language, int? voice, List<TranscriptLine> lines)
    {
        if (!part.Text.Any(char.IsLetterOrDigit)) return;
        lines.Add(new TranscriptLine
        {
            Id = Guid.NewGuid().ToString("N"), T = part.FromSample / (double)Rate,
            End = part.ToSample / (double)Rate, Voice = voice, Src = part.Text,
            SrcLang = language, Fixes = part.Fixes,
        });
    }

    private static int? ParseSpeaker(string? value) => int.TryParse(value, System.Globalization.NumberStyles.None,
        System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : null;

    private static string DominantLanguage(IEnumerable<SonioxFileToken> pieces, string text)
    {
        var hint = pieces.Where(p => CloudSpeechRecognizer.LanguageHint(p.Language) != null)
            .GroupBy(p => p.Language!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Sum(p => p.Text!.Count(char.IsLetter)))
            .Select(group => group.Key).FirstOrDefault();
        return CloudSpeechRecognizer.RecognizedLanguage(hint, text);
    }

}
