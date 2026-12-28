using System.Threading.Channels;
using HuiYi.Speech;

namespace HuiYi.Audio;

/// A meeting's bounded handoff from capture to its recording writer. A disk fault stops just the
/// recording; a partial recording must not be used for replay or speaker correction.
internal sealed class LiveRecordingQueue
{
    internal interface ISink : IDisposable
    {
        void Write(int channel, float[] samples);
    }

    private readonly record struct Chunk(int Channel, float[] Samples);
    // At most 30 seconds of pending data for two channels, also bounded by item count.
    private const int MaxPendingSamples = 2 * 30 * Recognizer.SampleRate;
    private readonly Channel<Chunk> queue = Channel.CreateBounded<Chunk>(new BoundedChannelOptions(8192)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = true,
    });
    private readonly int sampleLimit;
    private int pendingSamples;
    private Exception? failure;

    public LiveRecordingQueue(ISink sink, int sampleLimit = MaxPendingSamples)
    {
        this.sampleLimit = sampleLimit;
        Completion = Task.Run(() => WriteAll(sink));
    }

    public Task<Exception?> Completion { get; }
    public Exception? Failure => Volatile.Read(ref failure);

    // Called by the serialized capture handoff; never waits for the writer or invokes a subscriber.
    public void Enqueue(int channel, float[] samples)
    {
        if (samples.Length == 0 || Failure != null) return;
        if (samples.Length <= sampleLimit - Volatile.Read(ref pendingSamples))
        {
            Interlocked.Add(ref pendingSamples, samples.Length);
            // Audio's recognition subscribers see its array; keep a separate recording-owned copy.
            if (queue.Writer.TryWrite(new Chunk(channel, (float[])samples.Clone()))) return;
            Interlocked.Add(ref pendingSamples, -samples.Length);
        }
        Fail(new IOException("Live recording queue full"));
    }

    public void CompleteInput() => queue.Writer.TryComplete();

    private void Fail(Exception error)
    {
        Interlocked.CompareExchange(ref failure, error, null);
        CompleteInput();
    }

    private async Task<Exception?> WriteAll(ISink sink)
    {
        try
        {
            using (sink)
                await foreach (var chunk in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    sink.Write(chunk.Channel, chunk.Samples);
                    Interlocked.Add(ref pendingSamples, -chunk.Samples.Length);
                }
        }
        catch (Exception error)
        {
            Fail(error);
            while (queue.Reader.TryRead(out _)) { }
        }
        var result = Failure;
        if (result != null) Log.Debug($"meeting: live recording failed ({result.GetType().Name})" +
            (result.Message == "Live recording queue full" ? ": queue full" : ""));
        return result;
    }
}
