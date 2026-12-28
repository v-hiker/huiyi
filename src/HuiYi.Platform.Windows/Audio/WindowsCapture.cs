using HuiYi.Localization;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;

namespace HuiYi.Audio;

/// Coordinates debounced audio endpoint switching, stale-callback suppression, and transient-error retries
/// without running COM or audio stop/start calls on Core Audio notification callback threads.
internal sealed class AudioDeviceSwitchCoordinator : IDisposable
{
    private readonly Func<string?> resolveDesiredDeviceId;
    private readonly Func<int, bool> openAttempt;
    private readonly Action stopCurrent;
    private readonly int debounceMs;
    private readonly int[] retryDelaysMs;
    private readonly Action<string>? log;
    private readonly object gate = new();

    private bool running;
    private int switchGen;
    private int activeCaptureToken;
    private string? currentDeviceId;
    private CancellationTokenSource? pendingCts;

    public AudioDeviceSwitchCoordinator(
        Func<string?> resolveDesiredDeviceId,
        Func<int, bool> openAttempt,
        Action stopCurrent,
        int debounceMs = 250,
        int[]? retryDelaysMs = null,
        Action<string>? log = null)
    {
        this.resolveDesiredDeviceId = resolveDesiredDeviceId;
        this.openAttempt = openAttempt;
        this.stopCurrent = stopCurrent;
        this.debounceMs = Math.Max(0, debounceMs);
        this.retryDelaysMs = retryDelaysMs ?? [500, 1000, 2000, 3000];
        this.log = log;
    }

    public string? CurrentDeviceId { get { lock (gate) return currentDeviceId; } }

    public int StartAndBeginSession()
    {
        lock (gate)
        {
            running = true;
            switchGen++;
            activeCaptureToken++;
            currentDeviceId = null;
            CancelPendingLocked();
            return activeCaptureToken;
        }
    }

    public void MarkOpened(int token, string? deviceId)
    {
        lock (gate)
        {
            if (running && token == activeCaptureToken)
                currentDeviceId = deviceId;
        }
    }

    public bool IsCurrentCapture(int token)
    {
        lock (gate) return running && token == activeCaptureToken;
    }

    /// Safe to invoke directly from Core Audio's IMMNotificationClient COM callback thread.
    public void NotifyDeviceChanged(int? overrideDelayMs = null) =>
        ScheduleSwitch(overrideDelayMs ?? debounceMs, forceReopen: false);

    public void NotifyCaptureStopped(int stoppedCaptureToken, int delayMs = 500)
    {
        CancellationTokenSource cts;
        int gen;
        lock (gate)
        {
            if (!running || stoppedCaptureToken != activeCaptureToken) return;
            CancelPendingLocked();
            gen = ++switchGen;
            cts = new CancellationTokenSource();
            pendingCts = cts;
        }
        _ = Task.Run(() => RunSwitchAsync(gen, Math.Max(0, delayMs), forceReopen: true, cts.Token));
    }

    private void ScheduleSwitch(int delayMs, bool forceReopen)
    {
        CancellationTokenSource cts;
        int gen;
        lock (gate)
        {
            if (!running) return;
            CancelPendingLocked();
            gen = ++switchGen;
            cts = new CancellationTokenSource();
            pendingCts = cts;
        }
        _ = Task.Run(() => RunSwitchAsync(gen, Math.Max(0, delayMs), forceReopen, cts.Token));
    }

    private async Task RunSwitchAsync(int gen, int delayMs, bool forceReopen, CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!IsActiveGeneration(gen)) return;

        if (!forceReopen)
        {
            string? desired;
            try { desired = resolveDesiredDeviceId(); }
            catch (Exception e)
            {
                log?.Invoke($"audio-switch: resolve failed ({e.Message})");
                return;
            }
            if (!IsActiveGeneration(gen)) return;
            if (string.IsNullOrEmpty(desired) || string.Equals(desired, CurrentDeviceId, StringComparison.OrdinalIgnoreCase))
                return;
        }

        int newToken;
        lock (gate)
        {
            if (!running || gen != switchGen) return;
            activeCaptureToken++;
            currentDeviceId = null;
            newToken = activeCaptureToken;
        }

        try { stopCurrent(); }
        catch (Exception e) { log?.Invoke($"audio-switch: stop failed ({e.Message})"); }

        if (!IsActiveGeneration(gen) || ct.IsCancellationRequested) return;
        if (TryOpenSafely(newToken)) return;

        foreach (var retryDelay in retryDelaysMs)
        {
            try { await Task.Delay(retryDelay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            lock (gate)
            {
                if (!running || gen != switchGen || ct.IsCancellationRequested) return;
                activeCaptureToken++;
                currentDeviceId = null;
                newToken = activeCaptureToken;
            }

            if (TryOpenSafely(newToken)) return;
        }
        // Keep running=true so a subsequent device-change notification can still recover.
    }

    private bool TryOpenSafely(int token)
    {
        try { return openAttempt(token); }
        catch (Exception e)
        {
            log?.Invoke($"audio-switch: open failed ({e.Message})");
            return false;
        }
    }

    private bool IsActiveGeneration(int gen)
    {
        lock (gate) return running && gen == switchGen;
    }

    private void CancelPendingLocked()
    {
        var old = pendingCts;
        pendingCts = null;
        if (old == null) return;
        try { old.Cancel(); } catch { }
        try { old.Dispose(); } catch { }
    }

    public void Stop()
    {
        lock (gate)
        {
            running = false;
            switchGen++;
            activeCaptureToken++;
            currentDeviceId = null;
            CancelPendingLocked();
        }
    }

    public void Dispose() => Stop();
}

/// NAudio <see cref="WaveFormat"/> conversion helpers for Windows capture and decoding.
public static class WaveFormatExtensions
{
    public static float[] ToMonoFloat(this WaveFormat format, byte[] buffer, int bytes) =>
        Resampler.ToMonoFloat(buffer.AsSpan(0, bytes), format.Channels, format.BitsPerSample, IsFloat(format));

    public static bool IsFloat(WaveFormat format) =>
        format.Encoding == WaveFormatEncoding.IeeeFloat
        || (format is WaveFormatExtensible { SubFormat: var sf } && sf == NAudio.MediaFoundation.AudioSubtypes.MFAudioFormat_Float);
}

/// What the PC plays: WASAPI loopback on the default output device. Automatically follows default
/// output device switches via Core Audio endpoint notifications as well as endpoint invalidation.
public sealed class LoopbackSource : IAudioSource
{
    public event Action<float[]>? Samples;
    public event Action<string>? Failed;

    private readonly object captureGate = new();
    private readonly AudioDeviceSwitchCoordinator coordinator;
    private readonly EndpointNotifier notifier;
    private MMDeviceEnumerator? notifierEnumerator;
    private WasapiLoopbackCapture? capture;

    public LoopbackSource()
    {
        coordinator = new AudioDeviceSwitchCoordinator(
            ResolveDesiredRenderId,
            token => OpenCapture(token, isInitial: false),
            StopCurrentCapture,
            log: Log.Debug);
        notifier = new EndpointNotifier(coordinator);
    }

    public void Start()
    {
        Stop();
        try
        {
            notifierEnumerator = new MMDeviceEnumerator();
            notifierEnumerator.RegisterEndpointNotificationCallback(notifier);
        }
        catch (Exception e)
        {
            Log.Debug($"loopback: notification register failed ({e.Message})");
            try { notifierEnumerator?.Dispose(); } catch { }
            notifierEnumerator = null;
        }
        var token = coordinator.StartAndBeginSession();
        OpenCapture(token, isInitial: true);
    }

    private bool OpenCapture(int token, bool isInitial)
    {
        WasapiLoopbackCapture? cap = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                throw new InvalidOperationException("No active default playback device.");
            var device = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string deviceId;
            string name;
            try
            {
                deviceId = device.ID;
                name = device.FriendlyName;
                // WasapiLoopbackCapture takes ownership of `device` and disposes it in cap.Dispose().
                cap = new WasapiLoopbackCapture(device);
            }
            catch
            {
                if (cap == null) try { device.Dispose(); } catch { }
                throw;
            }

            var format = cap.WaveFormat;
            var resampler = new Resampler(format.SampleRate);
            cap.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded == 0 || !coordinator.IsCurrentCapture(token)) return;
                var mono = format.ToMonoFloat(e.Buffer, e.BytesRecorded);
                Samples?.Invoke(resampler.Process(mono));
            };
            cap.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Log.Debug($"loopback: stopped {e.Exception.Message}");
                coordinator.NotifyCaptureStopped(token, 500);
            };

            lock (captureGate)
            {
                if (!coordinator.IsCurrentCapture(token))
                {
                    cap.Dispose();
                    return false;
                }
                capture = cap;
            }

            cap.StartRecording();
            coordinator.MarkOpened(token, deviceId);
            Log.Debug(isInitial
                ? $"loopback: {format.SampleRate} Hz {format.Channels} ch {format.Encoding} on {name}"
                : $"loopback: switched to {name} ({format.SampleRate} Hz {format.Channels} ch {format.Encoding})");
            return true;
        }
        catch (Exception e)
        {
            if (cap != null)
            {
                lock (captureGate)
                {
                    if (ReferenceEquals(capture, cap)) capture = null;
                }
                try { cap.Dispose(); } catch { }
            }
            Log.Debug($"loopback: {(isInitial ? "start" : "reopen")} failed {e.Message}");
            if (isInitial) Failed?.Invoke(L.T("无法采集系统声音：") + e.Message);
            return false;
        }
    }

    private static string? ResolveDesiredRenderId()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            if (!en.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return null;
            using var device = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            return device.ID;
        }
        catch
        {
            return null;
        }
    }

    private void StopCurrentCapture()
    {
        WasapiLoopbackCapture? old;
        lock (captureGate)
        {
            old = capture;
            capture = null;
        }
        if (old == null) return;
        try { old.StopRecording(); } catch { }
        try { old.Dispose(); } catch { }
    }

    public void Stop()
    {
        coordinator.Stop();
        var en = notifierEnumerator;
        notifierEnumerator = null;
        if (en != null)
        {
            try { en.UnregisterEndpointNotificationCallback(notifier); } catch { }
            try { en.Dispose(); } catch { }
        }
        StopCurrentCapture();
    }

    public void Dispose()
    {
        Stop();
        coordinator.Dispose();
    }

    private sealed class EndpointNotifier(AudioDeviceSwitchCoordinator coordinator) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if (newState == DeviceState.Active && coordinator.CurrentDeviceId == null)
                coordinator.NotifyDeviceChanged();
        }

        public void OnDeviceAdded(string pwstrDeviceId) { }
        public void OnDeviceRemoved(string deviceId) { }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render && (role == Role.Multimedia || role == Role.Console))
                coordinator.NotifyDeviceChanged();
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
    }
}

/// The microphone (default capture device, or one chosen by endpoint id). Automatically follows
/// default capture device switches and re-plugged preferred microphones via Core Audio notifications.
public sealed class MicSource : IAudioSource
{
    public event Action<float[]>? Samples;
    public event Action<string>? Failed;

    private readonly Func<string?> pick;
    private readonly object captureGate = new();
    private readonly AudioDeviceSwitchCoordinator coordinator;
    private readonly EndpointNotifier notifier;
    private MMDeviceEnumerator? notifierEnumerator;
    private WasapiCapture? capture;

    public MicSource(string? deviceId = null) : this(() => deviceId) { }

    public MicSource(Func<string?> pick)
    {
        this.pick = pick;
        coordinator = new AudioDeviceSwitchCoordinator(
            ResolveDesiredMicId,
            token => OpenCapture(token, isInitial: false),
            StopCurrentCapture,
            log: Log.Debug);
        notifier = new EndpointNotifier(coordinator);
    }

    public void Start()
    {
        Stop();
        try
        {
            notifierEnumerator = new MMDeviceEnumerator();
            notifierEnumerator.RegisterEndpointNotificationCallback(notifier);
        }
        catch (Exception e)
        {
            Log.Debug($"mic: notification register failed ({e.Message})");
            try { notifierEnumerator?.Dispose(); } catch { }
            notifierEnumerator = null;
        }
        var token = coordinator.StartAndBeginSession();
        OpenCapture(token, isInitial: true);
    }

    private bool OpenCapture(int token, bool isInitial)
    {
        WasapiCapture? cap = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            var device = SelectCaptureDevice(en, pick());
            if (device == null)
                throw new InvalidOperationException("No active microphone device.");

            string deviceId;
            string name;
            try
            {
                deviceId = device.ID;
                name = device.FriendlyName;
                // WasapiCapture takes ownership of `device` and disposes it in cap.Dispose().
                cap = new WasapiCapture(device, true, 20);
            }
            catch
            {
                if (cap == null) try { device.Dispose(); } catch { }
                throw;
            }

            var format = cap.WaveFormat;
            var resampler = new Resampler(format.SampleRate);
            cap.DataAvailable += (_, e) =>
            {
                if (e.BytesRecorded == 0 || !coordinator.IsCurrentCapture(token)) return;
                Samples?.Invoke(resampler.Process(format.ToMonoFloat(e.Buffer, e.BytesRecorded)));
            };
            cap.RecordingStopped += (_, e) =>
            {
                if (e.Exception != null) Log.Debug($"mic: stopped {e.Exception.Message}");
                coordinator.NotifyCaptureStopped(token, 1000);
            };

            lock (captureGate)
            {
                if (!coordinator.IsCurrentCapture(token))
                {
                    cap.Dispose();
                    return false;
                }
                capture = cap;
            }

            cap.StartRecording();
            coordinator.MarkOpened(token, deviceId);
            Log.Debug(isInitial
                ? $"mic: {format.SampleRate} Hz {format.Channels} ch on {name}"
                : $"mic: switched to {name} ({format.SampleRate} Hz {format.Channels} ch)");
            return true;
        }
        catch (Exception e)
        {
            if (cap != null)
            {
                lock (captureGate)
                {
                    if (ReferenceEquals(capture, cap)) capture = null;
                }
                try { cap.Dispose(); } catch { }
            }
            Log.Debug($"mic: {(isInitial ? "start" : "reopen")} failed {e.Message}");
            if (isInitial) Failed?.Invoke(L.T("无法打开麦克风：") + e.Message);
            return false;
        }
    }

    private string? ResolveDesiredMicId()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var device = SelectCaptureDevice(en, pick());
            return device?.ID;
        }
        catch
        {
            return null;
        }
    }

    private static MMDevice? SelectCaptureDevice(MMDeviceEnumerator en, string? preferredId)
    {
        if (!string.IsNullOrEmpty(preferredId))
        {
            MMDevice? matched = null;
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                if (matched == null && string.Equals(d.ID, preferredId, StringComparison.OrdinalIgnoreCase))
                    matched = d;
                else
                    try { d.Dispose(); } catch { }
            }
            if (matched != null) return matched;
        }
        return en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
            ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)
            : null;
    }

    private void StopCurrentCapture()
    {
        WasapiCapture? old;
        lock (captureGate)
        {
            old = capture;
            capture = null;
        }
        if (old == null) return;
        try { old.StopRecording(); } catch { }
        try { old.Dispose(); } catch { }
    }

    public void Stop()
    {
        coordinator.Stop();
        var en = notifierEnumerator;
        notifierEnumerator = null;
        if (en != null)
        {
            try { en.UnregisterEndpointNotificationCallback(notifier); } catch { }
            try { en.Dispose(); } catch { }
        }
        StopCurrentCapture();
    }

    public void Dispose()
    {
        Stop();
        coordinator.Dispose();
    }

    private sealed class EndpointNotifier(AudioDeviceSwitchCoordinator coordinator) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            if (newState == DeviceState.Active)
                coordinator.NotifyDeviceChanged();
        }

        public void OnDeviceAdded(string pwstrDeviceId) => coordinator.NotifyDeviceChanged();
        public void OnDeviceRemoved(string deviceId) { }

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Capture && (role == Role.Communications || role == Role.Multimedia || role == Role.Console))
                coordinator.NotifyDeviceChanged();
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key) { }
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
