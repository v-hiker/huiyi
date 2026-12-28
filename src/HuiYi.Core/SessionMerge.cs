using System.Globalization;
using System.Text.RegularExpressions;

namespace HuiYi;

/// One source meeting included in a merge operation (ordered chronologically).
public sealed record SessionMergeSource(string Id, string Title, DateTime StartedAt, DateTime? EndedAt, int LineCount)
{
    /// Whether a local archive exists, independently of synced metadata.
    public bool HasLocalAudio { get; init; }
}

/// One resulting speaker in a merged meeting preview.
public sealed record MergedSpeakerSummary(int MergedVoiceId, string? DisplayName, int SourceFragments, bool AutoUnified);

/// Read-only preview computed before merging multiple interrupted meetings.
public sealed record SessionMergePreview(
    IReadOnlyList<SessionMergeSource> Sources,
    string SuggestedTitle,
    int TotalLines,
    int MatchedSpeakerCount,
    int TotalSpeakers,
    IReadOnlyList<MergedSpeakerSummary> Speakers)
{
    /// Whether the total inter-meeting silence exceeds the audio merge limit.
    public bool AudioGapLimitExceeded { get; init; }
}

/// One manually entered or template-parsed transcript entry to insert into an existing meeting.
public sealed record TranscriptInsertEntry(
    double T,
    string Src,
    string Speaker = "them",
    int? Voice = null,
    string? NewSpeakerName = null,
    string? Dst = null);

/// Parses user-entered timestamps and single/multi-line gap-fill transcript templates.
public static partial class TranscriptInsert
{
    [GeneratedRegex(@"^\s*(?:\[(\d{1,2}:\d{2}(?::\d{2})?)\]|(\d{1,2}:\d{2}(?::\d{2})?))\s+(.+)$")]
    private static partial Regex LeadingClockRegex();

    [GeneratedRegex(@"^\s*([^\s:：]{1,24})\s*[:：]\s*(.+)$")]
    private static partial Regex SpeakerPrefixRegex();

    /// Parses "MM:SS", "HH:MM:SS", or plain seconds into non-negative seconds; returns `fallbackSeconds` on blank/invalid input.
    public static double ParseTimestamp(string? raw, double fallbackSeconds)
    {
        var clean = raw?.Trim() ?? "";
        if (clean.Length == 0) return Math.Max(0, fallbackSeconds);
        if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) && double.IsFinite(secs))
            return Math.Max(0, secs);
        var parts = clean.Split(':');
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
            && m >= 0 && s >= 0 && double.IsFinite(s))
        {
            return m * 60.0 + s;
        }
        if (parts.Length == 3
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m3)
            && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s3)
            && h >= 0 && m3 >= 0 && s3 >= 0 && double.IsFinite(s3))
        {
            return h * 3600.0 + m3 * 60.0 + s3;
        }
        return Math.Max(0, fallbackSeconds);
    }

    /// Parses single or multi-line text into chronologically ordered transcript entries.
    /// Supports optional `[MM:SS]` / `MM:SS` timestamps and `发言人: 内容` prefixes when `parseSpeakerPrefix` is true.
    public static List<TranscriptInsertEntry> Parse(
        string? rawText,
        double startT,
        string defaultSpeaker = "them",
        int? defaultVoice = null,
        string? defaultNewSpeakerName = null,
        bool parseSpeakerPrefix = true)
    {
        var result = new List<TranscriptInsertEntry>();
        if (string.IsNullOrWhiteSpace(rawText)) return result;

        var currentT = Math.Max(0, startT);
        var lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var raw in lines)
        {
            var text = raw.Trim();
            if (text.Length == 0) continue;

            var t = currentT;
            var clockMatch = LeadingClockRegex().Match(text);
            if (clockMatch.Success)
            {
                var clockText = clockMatch.Groups[1].Success ? clockMatch.Groups[1].Value : clockMatch.Groups[2].Value;
                t = ParseTimestamp(clockText, currentT);
                text = clockMatch.Groups[3].Value.Trim();
                if (text.Length == 0) continue;
                currentT = Math.Max(currentT, t);
            }

            var speaker = string.Equals(defaultSpeaker, "me", StringComparison.OrdinalIgnoreCase) ? "me" : "them";
            int? voice = speaker == "me" ? null : defaultVoice;
            string? newName = speaker == "me" ? null : (string.IsNullOrWhiteSpace(defaultNewSpeakerName) ? null : defaultNewSpeakerName.Trim());

            if (parseSpeakerPrefix)
            {
                var spMatch = SpeakerPrefixRegex().Match(text);
                if (spMatch.Success)
                {
                    var label = spMatch.Groups[1].Value.Trim();
                    var body = spMatch.Groups[2].Value.Trim();
                    // Avoid misparsing URLs like "https://..." or plain times.
                    if (body.Length > 0 && !body.StartsWith("//", StringComparison.Ordinal))
                    {
                        text = body;
                        if (string.Equals(label, "我", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(label, "me", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(label, "自己", StringComparison.OrdinalIgnoreCase))
                        {
                            speaker = "me";
                            voice = null;
                            newName = null;
                        }
                        else
                        {
                            speaker = "them";
                            voice = null;
                            newName = label;
                        }
                    }
                }
            }

            result.Add(new TranscriptInsertEntry(Math.Round(t, 2), text, speaker, voice, newName));
            currentT = Math.Round(t + 1.0, 2);
        }

        return result;
    }
}

public sealed partial class SessionStore
{
    private const float MergeVoiceSimThreshold = 0.65f;
    private static readonly TimeSpan MaximumMergeGap = TimeSpan.FromHours(2);

    /// Re-opens an ended meeting as the active live session so recording continues into the same record.
    public Session Resume(string id) => Resume(id, null);

    internal Session Resume(string id, Action<Session>? onBound)
    {
        Session resumed;
        lock (gate)
        {
            if (LiveId != null)
                throw new InvalidOperationException("Another meeting is already active.");
            var s = sessions.FirstOrDefault(x => x.Id == id)
                ?? throw new ArgumentException("Unknown meeting.", nameof(id));
            s.EndedAt = null;
            LiveId = s.Id;
            liveGlossaryProject = organization.Sessions.GetValueOrDefault(s.Id)?.GroupId;
            dirty.Add(s.Id);
            resumed = s;
        }
        onBound?.Invoke(resumed);
        SaveNow(resumed.Id);
        Changed?.Invoke();
        return resumed;
    }

    /// Inserts one or more manually entered / gap-fill transcript lines into a meeting in chronological order.
    public int InsertLines(string id, IReadOnlyList<TranscriptInsertEntry> entries)
    {
        if (entries == null || entries.Count == 0) return 0;
        var inserted = 0;
        lock (gate)
        {
            var s = sessions.FirstOrDefault(x => x.Id == id);
            if (s == null) return 0;

            foreach (var entry in entries)
            {
                var cleanSrc = entry.Src?.Trim() ?? "";
                if (cleanSrc.Length == 0) continue;

                var speaker = string.Equals(entry.Speaker, "me", StringComparison.OrdinalIgnoreCase) ? "me" : "them";
                int? voice = null;
                if (speaker == "them")
                {
                    var trimmedName = entry.NewSpeakerName?.Trim() ?? "";
                    if (entry.Voice is { } explicitVoice)
                    {
                        voice = explicitVoice;
                        if (trimmedName.Length > 0)
                        {
                            s.VoiceNames ??= new();
                            s.VoiceNames[explicitVoice.ToString(CultureInfo.InvariantCulture)] = trimmedName;
                        }
                    }
                    else if (trimmedName.Length > 0)
                    {
                        if (SpeakerLabels.NamedAlike(s, -1, trimmedName) is { } existing)
                        {
                            voice = existing;
                        }
                        else
                        {
                            voice = SpeakerLabels.NextVoiceId(s);
                            s.VoiceNames ??= new();
                            s.VoiceNames[voice.Value.ToString(CultureInfo.InvariantCulture)] = trimmedName;
                        }
                    }
                }

                var cleanDst = string.IsNullOrWhiteSpace(entry.Dst) ? null : entry.Dst.Trim();
                var line = new TranscriptLine
                {
                    Id = Guid.NewGuid().ToString("N")[..12],
                    T = Math.Max(0, Math.Round(entry.T, 2)),
                    Speaker = speaker,
                    Voice = voice,
                    Src = cleanSrc,
                    Dst = cleanDst,
                    SrcLang = "auto",
                    DstLang = "zh-CN",
                };

                var at = s.Lines.Count;
                while (at > 0 && s.Lines[at - 1].T > line.T) at--;
                s.Lines.Insert(at, line);
                inserted++;
            }

            if (inserted > 0)
            {
                if (s.EndedAt != null && s.Lines.Count > 0)
                {
                    var lastEnd = s.StartedAt.AddSeconds(s.Lines[^1].End ?? s.Lines[^1].T);
                    if (lastEnd > s.EndedAt.Value) s.EndedAt = lastEnd;
                }
                dirty.Add(id);
            }
        }

        if (inserted > 0)
        {
            SaveNow(id);
            Changed?.Invoke();
        }
        return inserted;
    }

    /// Computes a chronologically ordered merge preview including anti-collision speaker alignment.
    public SessionMergePreview ComputeMergePreview(IReadOnlyList<string> sessionIds)
    {
        List<Session> ordered;
        lock (gate)
        {
            ordered = ResolveMergeSourcesLocked(sessionIds);
        }
        var plan = BuildSpeakerMergePlan(ordered);
        var sources = ordered.Select(s => new SessionMergeSource(s.Id, s.DisplayTitle, s.StartedAt, s.EndedAt, s.Lines.Count)
        {
            HasLocalAudio = AudioArchive.FindAudioFileForMerge(Folder(s.Id)) != null,
        }).ToList();
        var summaries = plan.Buckets.Select(b => new MergedSpeakerSummary(
            b.MergedVoiceId,
            b.ResolvedName,
            b.SourceFragmentCount,
            b.SourceFragmentCount > 1)).ToList();

        return new SessionMergePreview(
            sources,
            ordered[0].DisplayTitle,
            ordered.Sum(s => s.Lines.Count),
            summaries.Count(x => x.AutoUnified),
            summaries.Count,
            summaries)
        {
            AudioGapLimitExceeded = ExceedsAudioGapLimit(ordered),
        };
    }

    /// Irreversibly merges 2+ ended meetings in chronological order into a single meeting record,
    /// preserving real wall-clock timestamps, snapshots, user notes, and anti-collision speaker alignment.
    public Session MergeSessions(IReadOnlyList<string> sessionIds, string? title = null) =>
        MergeSessions(sessionIds, title, audioMerger: null).Session;

    /// Merges ended meetings and their local recordings using the supplied platform stitcher.
    /// A failed stitch aborts the merge before the sources can be removed, even when they would be kept.
    public (Session Session, MergeAudioStatus Audio) MergeSessions(IReadOnlyList<string> sessionIds,
        string? title, IMeetingAudioMerger? audioMerger, bool keepSources = false)
    {
        List<Session> ordered;
        lock (gate) ordered = ResolveMergeSourcesLocked(sessionIds);

        var plan = BuildSpeakerMergePlan(ordered);
        var first = ordered[0];
        var mergedId = first.StartedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
            + "-" + Guid.NewGuid().ToString("N")[..4];
        lock (gate)
        {
            while (sessions.Any(x => x.Id == mergedId)) mergedId += "m";
        }

        var cleanTitle = string.IsNullOrWhiteSpace(title) ? first.DisplayTitle : title.Trim();
        var endedAt = ordered.Max(s => (s.EndedAt ?? s.StartedAt).ToUniversalTime());
        var merged = new Session
        {
            Id = mergedId,
            Title = cleanTitle,
            Renamed = true,
            StartedAt = first.StartedAt.ToUniversalTime(),
            EndedAt = endedAt,
            HasAudio = false,
            Notes = null,
            TemplateId = ordered.Select(s => s.TemplateId).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
            SpeakerDisplay = ordered.Select(s => s.SpeakerDisplay).FirstOrDefault(m => m != null),
        };

        var usedLineIds = new HashSet<string>(StringComparer.Ordinal);
        var userNotesParts = new List<string>();
        var snapshots = new List<MeetingSnapshot>();
        var mergedFolder = Folder(merged.Id);
        Directory.CreateDirectory(mergedFolder);

        foreach (var src in ordered)
        {
            var offsetSec = Math.Max(0, (src.StartedAt.ToUniversalTime() - merged.StartedAt).TotalSeconds);
            foreach (var l in src.Lines)
            {
                var lineId = !string.IsNullOrWhiteSpace(l.Id) && usedLineIds.Add(l.Id)
                    ? l.Id
                    : Guid.NewGuid().ToString("N")[..12];
                usedLineIds.Add(lineId);

                int? mappedVoice = null;
                if (l.Speaker != "me" && l.Voice is { } v && plan.Mapping.TryGetValue((src.Id, v), out var targetV))
                    mappedVoice = targetV;

                merged.Lines.Add(new TranscriptLine
                {
                    Id = lineId,
                    T = Math.Round(offsetSec + Math.Max(0, l.T), 2),
                    End = l.End is { } e ? Math.Round(offsetSec + Math.Max(0, e), 2) : null,
                    Speaker = l.Speaker,
                    Src = l.Src,
                    Dst = l.Dst,
                    SrcLang = l.SrcLang,
                    DstLang = l.DstLang,
                    Voice = mappedVoice,
                    Fixes = l.Fixes?.Select(f => new LineFix { From = f.From, To = f.To }).ToList(),
                    Starred = l.Starred,
                });
            }

            if (!string.IsNullOrWhiteSpace(src.UserNotes))
                userNotesParts.Add(src.UserNotes.Trim());

            if (src.Snapshots is { Count: > 0 })
            {
                var srcSnapDir = Path.Combine(Folder(src.Id), "snapshots");
                var dstSnapDir = Path.Combine(mergedFolder, "snapshots");
                foreach (var snap in src.Snapshots)
                {
                    var srcFile = Path.Combine(srcSnapDir, snap.FileName);
                    if (!File.Exists(srcFile)) continue;
                    Directory.CreateDirectory(dstSnapDir);
                    var newSnapId = Guid.NewGuid().ToString("N")[..10];
                    var ext = Path.GetExtension(snap.FileName);
                    var newFileName = $"{newSnapId}{(string.IsNullOrEmpty(ext) ? ".png" : ext.ToLowerInvariant())}";
                    File.Copy(srcFile, Path.Combine(dstSnapDir, newFileName), overwrite: true);
                    snapshots.Add(new MeetingSnapshot
                    {
                        Id = newSnapId,
                        T = Math.Round(offsetSec + Math.Max(0, snap.T), 2),
                        FileName = newFileName,
                        Caption = snap.Caption,
                        CreatedAt = snap.CreatedAt,
                    });
                }
            }
        }

        merged.Lines.Sort((a, b) => a.T.CompareTo(b.T));
        if (merged.Lines.Count > 0)
        {
            var lastLineEnd = merged.StartedAt.AddSeconds(merged.Lines[^1].End ?? merged.Lines[^1].T);
            if (lastLineEnd > merged.EndedAt) merged.EndedAt = lastLineEnd;
        }
        if (userNotesParts.Count > 0) merged.UserNotes = string.Join("\n\n---\n\n", userNotesParts);
        if (snapshots.Count > 0) merged.Snapshots = snapshots.OrderBy(s => s.T).ToList();

        // Populate merged speaker names, AI guesses, and averaged voiceprint centroids.
        foreach (var bucket in plan.Buckets)
        {
            var key = bucket.MergedVoiceId.ToString(CultureInfo.InvariantCulture);
            if (bucket.ExplicitName != null)
            {
                merged.VoiceNames ??= new();
                merged.VoiceNames[key] = bucket.ExplicitName;
            }
            else if (bucket.Guess != null)
            {
                merged.VoiceGuesses ??= new();
                merged.VoiceGuesses[key] = bucket.Guess;
            }
            if (bucket.Centroid != null)
            {
                merged.VoiceVectors ??= new();
                merged.VoiceVectors[key] = bucket.Centroid;
            }
        }

        MergeAudioStatus audio;
        var targetFile = Path.Combine(mergedFolder, "session.json");
        var sourceIds = ordered.Select(s => s.Id).ToList();
        try
        {
            audio = PrepareMergedAudio(ordered, merged, mergedFolder, audioMerger);
            merged.HasAudio = audio == MergeAudioStatus.Included;
            var json = System.Text.Json.JsonSerializer.Serialize(merged, Json.Options);
            File.WriteAllText(targetFile + ".tmp", json);
        }
        catch
        {
            DiscardMergedFolder(mergedFolder);
            throw;
        }

        lock (gate)
        {
            try
            {
                // A source may have been deleted or resumed while the recording was being stitched.
                ResolveMergeSourcesLocked(sourceIds);
                File.Move(targetFile + ".tmp", targetFile);
            }
            catch
            {
                DiscardMergedFolder(mergedFolder);
                throw;
            }

            var inheritedGroupId = organization.Sessions.GetValueOrDefault(first.Id)?.GroupId;
            var inheritedArchived = ordered.All(s => organization.Sessions.GetValueOrDefault(s.Id)?.Archived == true);
            if (keepSources) sourceIds.Clear();
            sessions.Add(merged);
            sessions.Sort((a, b) => b.StartedAt.CompareTo(a.StartedAt));

            foreach (var oldId in sourceIds)
            {
                sessions.RemoveAll(s => s.Id == oldId);
                dirty.Remove(oldId);
                var oldFolder = Folder(oldId);
                if (Directory.Exists(oldFolder))
                {
                    try { Directory.Delete(oldFolder, true); }
                    catch (Exception ex) { Log.Debug($"merge: cleanup failed for {oldId} ({ex.GetType().Name})"); }
                }
            }

            try
            {
                var nextOrg = CopyOrganization();
                foreach (var oldId in sourceIds) nextOrg.Sessions.Remove(oldId);
                if (inheritedGroupId != null || inheritedArchived)
                    nextOrg.Sessions[merged.Id] = new OrganizationEntry(inheritedGroupId, inheritedArchived);
                SaveOrganization(nextOrg);
            }
            catch (Exception ex)
            {
                Log.Debug($"merge: organization update failed ({ex.GetType().Name})");
            }
        }

        Changed?.Invoke();
        return (merged, audio);
    }

    private static void DiscardMergedFolder(string mergedFolder)
    {
        try { Directory.Delete(mergedFolder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Log.Debug($"merge: new meeting cleanup failed ({e.GetType().Name})"); }
    }

    private MergeAudioStatus PrepareMergedAudio(List<Session> ordered, Session merged, string mergedFolder,
        IMeetingAudioMerger? audioMerger)
    {
        if (audioMerger == null) return MergeAudioStatus.Omitted;
        if (ExceedsAudioGapLimit(ordered)) return MergeAudioStatus.GapLimitExceeded;
        var parts = new List<MeetingAudioPart>(ordered.Count);
        foreach (var source in ordered)
        {
            var recording = AudioArchive.FindAudioFileForMerge(Folder(source.Id));
            if (recording == null) return MergeAudioStatus.Missing;
            parts.Add(new(recording, (source.StartedAt.ToUniversalTime() - merged.StartedAt).TotalSeconds));
        }
        try
        {
            var sourceTimestamp = File.GetLastWriteTimeUtc(parts[^1].Path);
            var duration = (merged.EndedAt!.Value - merged.StartedAt).TotalSeconds;
            var staged = audioMerger.Merge(parts, duration, Path.Combine(mergedFolder, "audio.merge-tmp"));
            File.SetLastWriteTimeUtc(staged, sourceTimestamp);
            File.Move(staged, AudioArchive.AvailableTitledFile(mergedFolder, merged.SuggestedFileName(Path.GetExtension(staged))));
            return MergeAudioStatus.Included;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Debug($"merge: recording stitch failed ({e.GetType().Name})");
            throw new IOException("Could not stitch the original recordings.", e);
        }
    }

    private static bool ExceedsAudioGapLimit(IReadOnlyList<Session> ordered)
    {
        var coveredUntil = ordered[0].StartedAt.ToUniversalTime();
        var gap = TimeSpan.Zero;
        foreach (var source in ordered)
        {
            var start = source.StartedAt.ToUniversalTime();
            if (start > coveredUntil) gap += start - coveredUntil;
            var end = (source.EndedAt ?? source.StartedAt).ToUniversalTime();
            if (end > coveredUntil) coveredUntil = end;
            if (gap > MaximumMergeGap) return true;
        }
        return false;
    }

    private List<Session> ResolveMergeSourcesLocked(IReadOnlyList<string> sessionIds)
    {
        if (sessionIds == null) throw new ArgumentNullException(nameof(sessionIds));
        var distinct = sessionIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count < 2)
            throw new ArgumentException("At least two distinct meetings are required to merge.", nameof(sessionIds));

        var resolved = new List<Session>(distinct.Count);
        foreach (var id in distinct)
        {
            if (LiveId == id)
                throw new InvalidOperationException("Cannot merge a currently live meeting.");
            var s = sessions.FirstOrDefault(x => x.Id == id)
                ?? throw new ArgumentException("Unknown meeting.", nameof(sessionIds));
            resolved.Add(s);
        }
        resolved.Sort((a, b) => a.StartedAt.CompareTo(b.StartedAt));
        return resolved;
    }

    private sealed class SpeakerMergeBucket
    {
        public required int MergedVoiceId { get; init; }
        public string? ExplicitName { get; set; }
        public VoiceGuess? Guess { get; set; }
        public float[]? Centroid { get; set; }
        public int CentroidCount { get; set; }
        public HashSet<string> Sessions { get; } = new(StringComparer.Ordinal);

        public string? ResolvedName =>
            !string.IsNullOrWhiteSpace(ExplicitName) ? ExplicitName : Guess?.Name;

        public int SourceFragmentCount => Sessions.Count;

        public void AddCentroid(float[]? vec)
        {
            if (vec == null || vec.Length == 0) return;
            var norm = VoiceLibrary.Normalize(vec);
            if (norm == null) return;
            if (Centroid == null || Centroid.Length != norm.Length)
            {
                Centroid = norm;
                CentroidCount = 1;
                return;
            }
            var sum = new float[norm.Length];
            for (var i = 0; i < norm.Length; i++)
                sum[i] = Centroid[i] * CentroidCount + norm[i];
            Centroid = VoiceLibrary.Normalize(sum) ?? Centroid;
            CentroidCount++;
        }
    }

    private sealed record SpeakerMergePlan(
        Dictionary<(string SessionId, int Voice), int> Mapping,
        List<SpeakerMergeBucket> Buckets);

    /// Anti-collision speaker alignment across interrupted meeting fragments:
    /// 1. Same non-empty speaker name (user-assigned or AI-guessed) unifies across fragments.
    /// 2. Matching normalized voiceprints (cosine >= 0.65) unify when names do not conflict.
    /// 3. Unmatched speakers from different fragments always receive distinct IDs (never mixed up).
    private static SpeakerMergePlan BuildSpeakerMergePlan(IReadOnlyList<Session> ordered)
    {
        var mapping = new Dictionary<(string SessionId, int Voice), int>();
        var buckets = new List<SpeakerMergeBucket>();

        foreach (var s in ordered)
        {
            var voices = new SortedSet<int>();
            foreach (var l in s.Lines)
                if (l.Speaker != "me" && l.Voice is { } v) voices.Add(v);
            if (s.VoiceNames != null)
                foreach (var k in s.VoiceNames.Keys)
                    if (int.TryParse(k, out var v)) voices.Add(v);

            foreach (var v in voices)
            {
                var key = v.ToString(CultureInfo.InvariantCulture);
                string? explicitName = null;
                if (s.VoiceNames != null && s.VoiceNames.TryGetValue(key, out var rawExplicit) && !string.IsNullOrWhiteSpace(rawExplicit))
                    explicitName = rawExplicit.Trim();
                VoiceGuess? guess = null;
                if (s.VoiceGuesses != null && s.VoiceGuesses.TryGetValue(key, out var rawGuess) && !string.IsNullOrWhiteSpace(rawGuess?.Name))
                    guess = rawGuess;
                float[]? vec = null;
                if (s.VoiceVectors != null && s.VoiceVectors.TryGetValue(key, out var rawVec) && rawVec is { Length: > 0 })
                    vec = VoiceLibrary.Normalize(rawVec);

                var resolvedName = explicitName ?? guess?.Name?.Trim();
                SpeakerMergeBucket? target = null;

                // Priority 1: match an existing bucket from an earlier fragment with the exact same name.
                if (!string.IsNullOrEmpty(resolvedName))
                {
                    target = buckets.FirstOrDefault(b =>
                        !b.Sessions.Contains(s.Id)
                        && !string.IsNullOrEmpty(b.ResolvedName)
                        && string.Equals(b.ResolvedName, resolvedName, StringComparison.OrdinalIgnoreCase));
                }

                // Priority 2: match by voiceprint cosine similarity when neither side has conflicting names.
                if (target == null && vec != null)
                {
                    float bestSim = -1f;
                    foreach (var b in buckets)
                    {
                        if (b.Sessions.Contains(s.Id)) continue;
                        if (b.Centroid == null || b.Centroid.Length != vec.Length) continue;
                        if (!string.IsNullOrEmpty(resolvedName) && !string.IsNullOrEmpty(b.ResolvedName)
                            && !string.Equals(b.ResolvedName, resolvedName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        float dot = 0f;
                        for (var i = 0; i < vec.Length; i++) dot += vec[i] * b.Centroid[i];
                        if (dot >= MergeVoiceSimThreshold && dot > bestSim)
                        {
                            bestSim = dot;
                            target = b;
                        }
                    }
                }

                if (target == null)
                {
                    target = new SpeakerMergeBucket { MergedVoiceId = buckets.Count };
                    buckets.Add(target);
                }

                target.Sessions.Add(s.Id);
                if (explicitName != null && target.ExplicitName == null) target.ExplicitName = explicitName;
                if (guess != null && target.Guess == null) target.Guess = guess;
                target.AddCentroid(vec);
                mapping[(s.Id, v)] = target.MergedVoiceId;
            }
        }

        return new SpeakerMergePlan(mapping, buckets);
    }
}
