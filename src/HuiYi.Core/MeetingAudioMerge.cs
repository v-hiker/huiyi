namespace HuiYi;

/// A local recording and its real elapsed start time in the merged meeting.
public sealed record MeetingAudioPart(string Path, double WallOffsetSeconds);

/// Stages a platform archive so the store can publish it before removing the sources.
public interface IMeetingAudioMerger
{
    /// Writes and returns an archive at the staging path with a platform-selected extension.
    /// Playback follows the same elapsed time as the transcript, including gaps.
    string Merge(IReadOnlyList<MeetingAudioPart> parts, double durationSeconds, string stagedBasePath);
}

/// The outcome of preparing local audio for the merged meeting.
public enum MergeAudioStatus { Omitted, Included, Missing, GapLimitExceeded }
