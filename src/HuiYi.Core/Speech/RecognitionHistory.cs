namespace HuiYi.Speech;

/// A sample-indexed ring. A consumer must not see overwritten samples or samples that were
/// never decoded. One worker appends; the other may read an overlapping playback window.
internal sealed class RecognitionHistory(int capacity)
{
    private readonly float[] samples = new float[capacity];
    private readonly Queue<(long From, long To)> gaps = new();
    private readonly object gate = new();
    private long end;

    public void Append(long start, float[] chunk)
    {
        lock (gate)
        {
            if (start > end) gaps.Enqueue((end, start));
            end = start + chunk.Length;
            var oldest = end - samples.Length;
            while (gaps.TryPeek(out var gap) && gap.To <= oldest) gaps.Dequeue();
            for (var at = Math.Max(start, oldest); at < end; at++)
                samples[at % samples.Length] = chunk[at - start];
        }
    }

    public float[]? Read(long from, long to, int minimum = 1)
    {
        lock (gate)
        {
            to = Math.Min(end, to);
            if (from < Math.Max(0, end - samples.Length) || to - from < minimum) return null;
            foreach (var gap in gaps)
            {
                if (gap.From >= to) break;
                if (gap.To > from) return null;
            }
            var copy = new float[to - from];
            for (var i = 0; i < copy.Length; i++) copy[i] = samples[(from + i) % samples.Length];
            return copy;
        }
    }
}
