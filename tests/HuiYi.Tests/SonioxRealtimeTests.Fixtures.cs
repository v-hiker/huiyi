using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed partial class SonioxRealtimeTests
{
    private const int Rate = Recognizer.SampleRate;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ReplyLimit = TimeSpan.FromSeconds(3);
    private static string? VadRoot => Environment.GetEnvironmentVariable("HUIYI_LOCAL_MODELS");

    public sealed class SonioxVadFactAttribute : FactAttribute
    {
        public SonioxVadFactAttribute()
        {
            if (VadRoot is not { Length: > 0 } root || !File.Exists(Path.Combine(root, "silero_vad.onnx")))
                Skip = "Set HUIYI_LOCAL_MODELS to a local directory containing silero_vad.onnx.";
        }
    }

    private static ModelStore VadModels() => new(VadRoot);

    private static HttpListener Listen(out Uri endpoint)
    {
        var listener = TestHttpListener.Start(out var address);
        endpoint = new UriBuilder(address) { Scheme = "ws" }.Uri;
        return listener;
    }

    private static SonioxRecognizer Soniox(Uri endpoint, ISpeechRecognizer? fallback = null, TimeSpan? timeout = null) =>
        new(endpoint, "fixture", SonioxRecognizer.DefaultModel, "en-US", null, fallback, null, timeout);

    private static async Task Until(Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? description = null)
    {
        var watch = Stopwatch.StartNew();
        while (!condition() && watch.Elapsed < Limit) await Task.Delay(10);
        Assert.True(condition(), $"Timed out waiting for {description}");
    }

    private static Task UntilDraft(Func<bool> ready, StreamSource source, DraftClock clock) => Until(() =>
    {
        if (ready()) return true;
        clock.Advance();
        source.Tick();
        return false;
    });

    private sealed class Local : ISpeechRecognizer
    {
        public int Count { get; private set; }
        public AsrModel Model => AsrModel.SenseVoice;
        public bool IsRemote => false;
        public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }
        public SpeechCapabilities Capabilities => SpeechCapabilities.WordTimestamps | SpeechCapabilities.RepeatedDecoding;
        public Recognized Recognize(float[] samples) { Count++; return new("local", "en"); }
        public void Dispose() { }
    }

    private sealed class DraftClock : TimeProvider
    {
        private long time;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref time);
        public void Advance() => Interlocked.Add(ref time, TimeSpan.TicksPerMillisecond * 250);
    }

    private sealed class StreamSource : IAudioSource
    {
        public event Action<float[]>? Samples;
        public event Action<string>? Failed { add { } remove { } }
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }

        public void Tick() => Samples?.Invoke(new float[1]);
        public void Silence(int blocks)
        {
            for (var i = 0; i < blocks; i++) Samples?.Invoke(new float[160]);
        }

        // A repeatable voiced signal recognized by local Silero; no recorded audio or device is needed.
        public void Speech(bool withSilence = true)
        {
            var noise = new Random(7);
            for (var block = 0; block < 200; block++)
            {
                var samples = new float[160];
                for (var i = 0; i < samples.Length; i++)
                {
                    var t = (samples.Length * block + i) / (double)Rate;
                    var envelope = 0.5 + 0.5 * Math.Sin(2 * Math.PI * 4 * t);
                    samples[i] = (float)(0.3 * envelope * (Math.Sin(2 * Math.PI * 130 * t)
                        + 0.5 * Math.Sin(2 * Math.PI * 260 * t) + 0.3 * Math.Sin(2 * Math.PI * 390 * t))
                        + (noise.NextDouble() - 0.5) * 0.02);
                }
                Samples?.Invoke(samples);
            }
            if (withSilence) Silence(200);
        }
    }

    private sealed class Wire(WebSocket socket) : IDisposable
    {
        public JsonElement Config { get; private set; }
        public int AudioBytes { get; private set; }
        public int ReceivedMs => AudioBytes * 1000 / (2 * Rate);

        public static async Task<Wire> Accept(HttpListener listener) => await Accept(await listener.GetContextAsync().WaitAsync(Limit));

        public static async Task<Wire> Accept(HttpListenerContext request)
        {
            Assert.Equal("Bearer fixture", request.Request.Headers["Authorization"]);
            var wire = new Wire((await request.AcceptWebSocketAsync(null).WaitAsync(Limit)).WebSocket);
            try
            {
                using var config = JsonDocument.Parse(await wire.ReadText());
                wire.Config = config.RootElement.Clone();
                return wire;
            }
            catch { wire.Dispose(); throw; }
        }

        public async Task<string> Control()
        {
            while (true)
            {
                var text = await ReadText();
                if (text.Length == 0) return "";
                using var control = JsonDocument.Parse(text);
                var type = control.RootElement.GetProperty("type").GetString()!;
                if (type != "ping") return type;
                await Send($$"""{"type":"pong","id":{{control.RootElement.GetProperty("id").GetInt32()}}}""");
            }
        }

        private async Task<byte[]> ReadText()
        {
            using var timeout = new CancellationTokenSource(Limit);
            var buffer = new byte[4096];
            using var message = new MemoryStream();
            while (true)
            {
                var frame = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
                if (frame.MessageType == WebSocketMessageType.Binary)
                {
                    AudioBytes += frame.Count;
                    continue;
                }
                Assert.Equal(WebSocketMessageType.Text, frame.MessageType);
                message.Write(buffer, 0, frame.Count);
                if (frame.EndOfMessage) return message.ToArray();
            }
        }

        public async ValueTask Send(string json)
        {
            using var timeout = new CancellationTokenSource(Limit);
            await socket.SendAsync(Encoding.UTF8.GetBytes(json).AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        }

        public ValueTask Draft(string text, string language) => Send(
            $$"""{"tokens":[{"text":{{JsonSerializer.Serialize(text)}},"is_final":false,"language":"{{language}}"}]}""");

        public ValueTask Marker(int ms, string? text = null, int startMs = 0, bool finished = false)
        {
            var word = text == null ? "" : $$"""{"text":{{JsonSerializer.Serialize(text)}},"is_final":true,"start_ms":{{startMs}},"end_ms":{{startMs + 50}},"language":"en"},""";
            return Send($$"""{"final_audio_proc_ms":{{ms}},"total_audio_proc_ms":{{ms}},"finished":{{(finished ? "true" : "false")}},"tokens":[{{word}}{"text":"<fin>","is_final":true}]}""");
        }

        public ValueTask ClipResult(string text) => Send(
            $$"""{"tokens":[{"text":{{JsonSerializer.Serialize(text)}},"is_final":true,"start_ms":800,"language":"en"}],"finished":true}""");

        public async Task Finish()
        {
            Assert.Equal("finalize", await Control());
            Assert.Equal("", await Control());
            await Marker(ReceivedMs, finished: true);
        }

        public void Abort() => socket.Abort();
        public void Dispose() => socket.Dispose();
    }
}
