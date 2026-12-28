using System.Text.Json;
using HuiYi.Localization;

namespace HuiYi;

public sealed record SpeakerMergeChoice(int Voice, int Number, string? Name, int Lines, double Seconds)
{
    public string Label => SpeakerLabels.Format(Number, Name, SpeakerDisplayMode.NameWithNumber,
        number => L.F("发言人 {0}", number));
    public string Detail => L.F("{0} 行 · {1}", Lines, TranscriptExport.Clock(Seconds));
}

public sealed partial class SessionStore
{
    private SpeakerMergeUndo? speakerMergeUndo;

    private sealed record SpeakerMergeUndo(Session Meeting, int From, TranscriptLine[] Moved,
        (TranscriptLine Line, string Speaker, int? Voice)[] Assignments,
        Dictionary<string, string>? NamesBefore, Dictionary<string, string>? NamesAfter,
        Dictionary<string, VoiceGuess>? GuessesBefore, Dictionary<string, VoiceGuess>? GuessesAfter,
        Dictionary<string, float[]>? VectorsBefore, Dictionary<string, float[]>? VectorsAfter,
        MeetingNotes? NotesBefore, MeetingNotes? NotesAfter, string? RewrittenNotes);

    // Established numbers stay the same. A detected voice with only one substantive line can
    // still be merged even if it hasn't acquired a normal display number in the transcript.
    public static SpeakerMergeChoice[] SpeakerMergeChoices(Session session, SpeakerDisplayMode displayMode)
    {
        var numbers = SpeakerLabels.VoiceNumbers(session);
        var names = SpeakerLabels.Names(session);
        var next = numbers.Count;
        return session.Lines.Where(l => l.Speaker == "them" && l.Voice.HasValue).GroupBy(l => l.Voice!.Value)
            .Select(group =>
            {
                var number = numbers.TryGetValue(group.Key, out var shown) ? shown : ++next;
                var name = displayMode == SpeakerDisplayMode.NumberOnly ? null : names.GetValueOrDefault(number);
                return new SpeakerMergeChoice(group.Key, number, name, group.Count(), group.Sum(l => Math.Max(0, (l.End ?? l.T) - l.T)));
            }).OrderByDescending(c => c.Lines).ThenBy(c => c.Number).ToArray();
    }

    /// Uses the normal meeting mutation path and retains only the most recent explicit merge in memory.
    public bool MergeArchivedVoices(string id, int from, int into) => MutateIfChanged(id, s =>
    {
        if (LiveId == id || from == into || !s.Lines.Any(l => IsVoice(l, into))) return false;
        var moved = s.Lines.Where(l => IsVoice(l, from)).ToArray();
        if (moved.Length == 0) return false;

        var names = CloneMergeMap(s.VoiceNames);
        var guesses = CloneMergeMap(s.VoiceGuesses);
        var vectors = CloneMergeMap(s.VoiceVectors);
        var notes = s.Notes;
        SpeakerLabels.MergeVoice(s, from, into);
        s.HasExplicitVoiceMerge = true;
        // Todo completion edits notes in place. Capture the rewritten content if undo would replace it.
        var rewrittenNotes = ReferenceEquals(notes, s.Notes) ? null : JsonSerializer.Serialize(s.Notes, Json.Options);
        speakerMergeUndo = new(s, from, moved,
            s.Lines.Select(l => (l, l.Speaker, l.Voice)).ToArray(), names, CloneMergeMap(s.VoiceNames),
            guesses, CloneMergeMap(s.VoiceGuesses), vectors, CloneMergeMap(s.VoiceVectors),
            notes, s.Notes, rewrittenNotes);
        return true;
    });

    internal bool MergeLiveVoices(string id, int from, int into)
    {
        var notify = MergeLiveVoicesDeferred(id, from, into, out var changed);
        if (changed) notify?.Invoke();
        return changed;
    }

    internal Action? MergeLiveVoicesDeferred(string id, int from, int into, out bool changed) =>
        MutateIfChangedDeferred(id, s =>
        {
            if (LiveId != id || from == into || !s.Lines.Any(l => IsVoice(l, from)) ||
                !s.Lines.Any(l => IsVoice(l, into))) return false;
            SpeakerLabels.MergeVoice(s, from, into);
            s.HasExplicitVoiceMerge = true;
            return true;
        }, out changed);

    public bool CanUndoVoiceMerge(string id)
    {
        lock (gate) return VoiceMergeToUndo(id) != null;
    }

    public bool UndoVoiceMerge(string id) => MutateIfChanged(id, s =>
    {
        if (VoiceMergeToUndo(id) is not { } undo) return false;
        foreach (var line in undo.Moved) line.Voice = undo.From;
        s.VoiceNames = undo.NamesBefore;
        s.VoiceGuesses = undo.GuessesBefore;
        s.VoiceVectors = undo.VectorsBefore;
        s.Notes = undo.NotesBefore;
        speakerMergeUndo = null;
        return true;
    });

    // Avoid undoing a later speaker edit or overwriting a new set of notes. Text, stars and titles
    // are not restored; they can be edited independently without losing those changes on undo.
    private SpeakerMergeUndo? VoiceMergeToUndo(string id)
    {
        if (speakerMergeUndo is not { } undo || undo.Meeting.Id != id || LiveId == id || !sessions.Contains(undo.Meeting)) return null;
        var s = undo.Meeting;
        if (s.Lines.Count != undo.Assignments.Length ||
            !s.Lines.Zip(undo.Assignments).All(x => ReferenceEquals(x.First, x.Second.Line) &&
                x.First.Speaker == x.Second.Speaker && x.First.Voice == x.Second.Voice) ||
            !SameMergeMap(s.VoiceNames, undo.NamesAfter) || !SameMergeMap(s.VoiceGuesses, undo.GuessesAfter) ||
            !SameMergeMap(s.VoiceVectors, undo.VectorsAfter) ||
            !ReferenceEquals(s.Notes, undo.NotesAfter) ||
            (undo.RewrittenNotes is { } rewritten && rewritten != JsonSerializer.Serialize(s.Notes, Json.Options))) return null;
        return undo;
    }

    private static bool IsVoice(TranscriptLine line, int voice) => line.Speaker == "them" && line.Voice == voice;
    private static Dictionary<string, T>? CloneMergeMap<T>(Dictionary<string, T>? value) => value == null ? null : new(value, value.Comparer);
    private static bool SameMergeMap<T>(Dictionary<string, T>? left, Dictionary<string, T>? right) =>
        left == null || right == null ? left == right : left.Count == right.Count &&
        left.All(x => right.TryGetValue(x.Key, out var value) && EqualityComparer<T>.Default.Equals(x.Value, value));
}
