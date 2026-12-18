using HuiYi.Localization;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace HuiYi.Audio;

/// NAudio <see cref="WaveFormat"/> conversion helpers for Windows capture and decoding.
public static class WaveFormatExtensions
{
    public static float[] ToMonoFloat(this WaveFormat format, byte[] buffer, int bytes) =>
        Resampler.ToMonoFloat(buffer.AsSpan(0, bytes), format.Channels, format.BitsPerSample, IsFloat(format));

    public static bool IsFloat(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
        || (format is WaveFormatExtensible { SubFormat: var sf } && sf == NAudio.MediaFoundation.AudioSubtypes.MFAudioFormat_Float);
}

/// What the PC plays: WASAPI loopback on the default output device. Follows the default device
/// when it changes (headphones plugged in) by restarting.
public sealed class LoopbackSource : IAudioSource
{
    public event Action<float[]>? Samples;
    public event Action<string>? Failed;
    private WasapiLoopbackCapture? capture;
    private Resampler? resampler;
    private volatile bool running;

    public void Start()
    {
        running = true;
        Open();
    }

    private void Open()
    {
        try
        {
            capture = new WasapiLoopbackCapture();
            var format = capture.WaveFormat;
            resampler = new Resampler(format.SampleRate);
            Log.Debug($"loopback: {format.SampleRate} Hz {format.Channels} ch {format.Encoding} on {new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).FriendlyName}");
            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded == 0) return;
                var mono = format.ToMonoFloat(e.Buffer, e.BytesRecorded);
                Samples?.Invoke(resampler.Process(mono));
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Log.Debug($"loopback: stopped {e.Exception.Message}");
                if (running)
                {
                    // Device change or an error: reopen on the (new) default device.
                    Task.Delay(500).ContinueWith(_ => { if (running) Reopen(); });
                }
            };
            capture.StartRecording();
        }
        catch (Exception e)
        {
            Log.Debug($"loopback: start failed {e.Message}");
            Failed?.Invoke(L.T("无法采集系统声音：") + e.Message);
        }
    }

    private void Reopen()
    {
        try { capture?.Dispose(); } catch { }
        Open();
    }

    public void Stop()
    {
        running = false;
        try { capture?.StopRecording(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        capture?.Dispose();
    }
}

/// The microphone (default capture device, or one chosen by endpoint id). The device is picked
/// again whenever capture drops (a USB conference mic unplugged and back), like LoopbackSource.
public sealed class MicSource : IAudioSource
{
    public event Action<float[]>? Samples;
    public event Action<string>? Failed;
    private readonly Func<string?> pick;
    private WasapiCapture? capture;
    private volatile bool running;

    public MicSource(string? deviceId = null) : this(() => deviceId) { }
    public MicSource(Func<string?> pick) => this.pick = pick;

    public void Start()
    {
        running = true;
        Open();
    }

    private void Open()
    {
        try
        {
            var en = new MMDeviceEnumerator();
            var id = pick();
            var device = (id == null ? null
                : en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.ID == id))
                ?? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            capture = new WasapiCapture(device, true, 20);
            var format = capture.WaveFormat;
            var resampler = new Resampler(format.SampleRate);
            Log.Debug($"mic: {format.SampleRate} Hz {format.Channels} ch on {device.FriendlyName}");
            capture.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded == 0) return;
                Samples?.Invoke(resampler.Process(format.ToMonoFloat(e.Buffer, e.BytesRecorded)));
            };
            capture.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Log.Debug($"mic: stopped {e.Exception.Message}");
                if (running) Task.Delay(1000).ContinueWith(_ => { if (running) Reopen(); });
            };
            capture.StartRecording();
        }
        catch (Exception e)
        {
            Log.Debug($"mic: start failed {e.Message}");
            Failed?.Invoke(L.T("无法打开麦克风：") + e.Message);
        }
    }

    private void Reopen()
    {
        try { capture?.Dispose(); } catch { }
        Open();
    }

    public void Stop()
    {
        running = false;
        try { capture?.StopRecording(); } catch { }
    }

    public void Dispose()
    {
        Stop();
        capture?.Dispose();
    }
}

/// An audio file played through the pipeline at real speed (tests and the self-check), or as fast
/// as possible.
public sealed class FileSource(string path, bool realTime = true) : IFiniteAudioSource
{
    public bool CanWait => !realTime;
    public event Action<float[]>? Samples;
    public event Action<string>? Failed;
    public event Action? Finished;
    private CancellationTokenSource? cts;
    internal Func<WaveStream>? OpenReader { get; init; }
    internal bool DetectDecoderFailure { get; init; }
    internal bool DecoderFailed { get; private set; }
    internal bool AudioSubmitted { get; private set; }
    internal Task Completion { get; private set; } = Task.CompletedTask;

    public void Start()
    {
        cts = new CancellationTokenSource();
        var token = cts.Token;
        Completion = Task.Run(async () =>
        {
            try
            {
                using var reader = Decode(() => OpenReader?.Invoke() ?? new MediaFoundationReader(path));
                var format = reader.WaveFormat;
                var resampler = new Resampler(format.SampleRate);
                var chunk = new byte[format.AverageBytesPerSecond / 10 / format.BlockAlign * format.BlockAlign];
                int n;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double fed = 0;
                while (!token.IsCancellationRequested && (n = Decode(() => reader.Read(chunk, 0, chunk.Length))) > 0)
                {
                    var mono = Decode(() => format.ToMonoFloat(chunk, n));
                    var output = resampler.Process(mono);
                    if (output.Length > 0 && Samples is { } submit)
                    {
                        AudioSubmitted = true;
                        submit(output);
                    }
                    fed += (double)mono.Length / format.SampleRate;
                    if (realTime)
                    {
                        var ahead = fed - clock.Elapsed.TotalSeconds;
                        if (ahead > 0) await Task.Delay(TimeSpan.FromSeconds(ahead), token);
                    }
                }
                if (!AudioSubmitted && DetectDecoderFailure && !token.IsCancellationRequested)
                {
                    DecoderFailed = true;
                    throw new InvalidDataException(L.T("文件没有可识别的音轨"));
                }
                // A little silence so the last sentence ends.
                for (var i = 0; i < 20 && !token.IsCancellationRequested; i++)
                {
                    Samples?.Invoke(new float[1600]);
                    if (realTime) await Task.Delay(100, token);
                }
                Finished?.Invoke();
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                Failed?.Invoke(e.Message);
            }
        });
    }

    private T Decode<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception error) when (DetectDecoderFailure && HuiYi.Speech.WindowsMediaImport.IsDecoderError(error))
        {
            DecoderFailed = true;
            throw;
        }
    }

    public void Stop() => cts?.Cancel();
    public void Dispose() => Stop();
}
