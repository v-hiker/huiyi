using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuiYi.Speech;

public sealed class SonioxRecognizer : CloudSpeechRecognizer
{
    public const string DefaultModel = "stt-rt-v6";
    public const string KeyId = "asr-soniox";
    private static readonly HttpMessageInvoker Connection = new(new SocketsHttpHandler { AllowAutoRedirect = false });
    public static readonly Uri Endpoint = new("wss://stt-rt.soniox.com/transcribe-websocket");
    private readonly Uri endpoint;
    private readonly string key;
    private readonly string model;
    private readonly string[]? languageHints;
    private readonly Func<SonioxContext?>? context;

    public SonioxRecognizer(string key, string model, string? language = null, Func<SonioxContext?>? context = null,
        ISpeechRecognizer? fallback = null, Action<bool>? failed = null, TimeSpan? timeout = null)
        : this(Endpoint, key, model, language, context, fallback, failed, timeout) { }

    internal SonioxRecognizer(Uri endpoint, string key, string model, string? language, Func<SonioxContext?>? context,
        ISpeechRecognizer? fallback, Action<bool>? failed, TimeSpan? timeout)
        : base("soniox", fallback, failed, timeout)
    {
        this.endpoint = endpoint;
        this.key = key;
        this.model = model;
        var hints = (language ?? "").Split(',').Select(LanguageHint).OfType<string>().Distinct().ToArray();
        languageHints = hints.Length == 0 ? null : hints;
        this.context = context;
    }

    public override SpeechCapabilities Capabilities => SpeechCapabilities.Metered | SpeechCapabilities.WordTimestamps;

    private protected override async Task<Recognized> RequestAsync(float[] samples, CancellationToken token, SpeechVocabulary? glossary)
    {
        using var socket = CreateSocket();
        await Connect(socket, token).ConfigureAwait(false);
        var config = JsonSerializer.SerializeToUtf8Bytes(new StartMessage(model, languageHints,
            glossary == null ? context?.Invoke() : SonioxContext.Build(glossary.Terms)));
        var reading = ReadFinal(socket, token);
        var sending = SendAudio(socket, config, samples, token);
        try
        {
            // A successful sender still needs the finished response. A failed side must not wait
            // for the other side to time out; the socket supports one concurrent read and write.
            var first = await Task.WhenAny(sending, reading).ConfigureAwait(false);
            await first.ConfigureAwait(false);
            await sending.ConfigureAwait(false);
            return await reading.ConfigureAwait(false);
        }
        catch
        {
            var rejected = reading.Exception?.InnerException as CloudRequestException;
            socket.Abort();
            try { await Task.WhenAll(sending, reading).ConfigureAwait(false); }
            catch { /* Observe both tasks; report the initial fault or already-received service error. */ }
            if (rejected != null) throw rejected;
            throw;
        }
    }

    private ClientWebSocket CreateSocket()
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(model)
            || key.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new CloudRequestException("missing_configuration", retryable: false);
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {key}");
        socket.Options.CollectHttpResponseDetails = true;
        return socket;
    }

    private async Task Connect(ClientWebSocket socket, CancellationToken token)
    {
        try { await socket.ConnectAsync(endpoint, Connection, token).ConfigureAwait(false); }
        catch (WebSocketException) when ((int)socket.HttpStatusCode is >= 300 and <= 599)
        {
            var status = (int)socket.HttpStatusCode;
            throw new CloudRequestException("http_error", status, CloudRequestException.TransientStatus(status));
        }
    }

    internal async Task<ClientWebSocket> OpenStream(Func<SpeechVocabulary>? vocabulary,
        Func<IReadOnlyList<string>>? recent, CancellationToken token)
    {
        var socket = CreateSocket();
        socket.Options.KeepAliveInterval = Timeout.InfiniteTimeSpan;
        try
        {
            byte[] start;
            try
            {
                var glossary = vocabulary?.Invoke();
                var seed = SonioxContext.ForStream(glossary, glossary == null ? context?.Invoke() : null, recent?.Invoke() ?? []);
                start = JsonSerializer.SerializeToUtf8Bytes(new StartMessage(model, languageHints, seed), SonioxContext.StreamJson);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new CloudRequestException(e.GetType().Name, retryable: false);
            }
            await Connect(socket, token).ConfigureAwait(false);
            await socket.SendAsync(start.AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task SendAudio(ClientWebSocket socket, byte[] config, float[] samples, CancellationToken token)
    {
        await socket.SendAsync(config.AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        const int chunk = Recognizer.SampleRate;
        var pcm = new byte[chunk * 2];
        for (var offset = 0; offset < samples.Length; offset += chunk)
        {
            var count = Math.Min(chunk, samples.Length - offset);
            CloudSpeechAudio.WritePcm16(samples.AsSpan(offset, count), pcm);
            await socket.SendAsync(pcm.AsMemory(0, count * 2), WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
        }
        // An empty binary message counts as audio. Only the empty text message finishes the stream.
        await socket.SendAsync(ReadOnlyMemory<byte>.Empty, WebSocketMessageType.Text, true, token).ConfigureAwait(false);
    }

    private static async Task<Recognized> ReadFinal(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        var text = new StringBuilder();
        var words = new List<string>();
        var times = new List<float>();
        var languages = new Dictionary<string, int>(StringComparer.Ordinal);
        while (true)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult frame;
            do
            {
                frame = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (frame.MessageType == WebSocketMessageType.Close) throw new CloudRequestException("closed_before_finished");
                if (frame.MessageType != WebSocketMessageType.Text || message.Length + frame.Count > 1024 * 1024)
                    throw new CloudRequestException("invalid_frame");
                message.Write(buffer, 0, frame.Count);
            } while (!frame.EndOfMessage);

            var response = JsonSerializer.Deserialize<Response>(message.GetBuffer().AsSpan(0, (int)message.Length))
                ?? throw new CloudRequestException("invalid_response");
            if (response.ErrorCode is { } status)
            {
                throw ServiceError(response.ErrorType, status);
            }
            foreach (var word in response.Tokens ?? [])
            {
                if (!word.IsFinal || word.Text is null or "<end>" or "<fin>" || word.TranslationStatus == "translation") continue;
                text.Append(word.Text);
                words.Add(word.Text);
                if (word.StartMs is { } start) times.Add(start / 1000f);
                if (word.Language is { } lang) languages[lang] = languages.GetValueOrDefault(lang) + word.Text.Count(char.IsLetter);
            }
            if (!response.Finished) continue;
            var value = text.ToString().Trim();
            var langCode = languages.OrderByDescending(pair => pair.Value).FirstOrDefault().Key;
            var timed = words.Count > 0 && words.Count == times.Count;
            return new(value, RecognizedLanguage(langCode, value), timed ? [.. words] : null, timed ? [.. times] : null);
        }
    }

    internal static CloudRequestException ServiceError(string? type, int status) => type switch
    {
        "insufficient_balance" or "organization_balance_exhausted" or "organization_monthly_budget_exhausted"
            or "project_monthly_budget_exhausted" => new(type, status, retryable: false, CloudQuotaFailure.Exhausted),
        "limit_exceeded" or "rate_limit_exceeded" or "max_concurrent_connections_reached"
            or "max_concurrent_requests_reached" => new(type, status, quota: CloudQuotaFailure.Throttled),
        "invalid_request" or "model_not_available" or "unauthenticated" or "permission_denied"
            or "service_unavailable" or "internal_error" or "request_timeout" or "max_duration_reached" =>
            new(type, status, type == "max_duration_reached" || CloudRequestException.TransientStatus(status)),
        _ => new("service_error", status, CloudRequestException.TransientStatus(status)),
    };

    private sealed record StartMessage(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("language_hints"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? LanguageHints,
        [property: JsonPropertyName("context"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SonioxContext? Context)
    {
        [JsonPropertyName("audio_format")] public string AudioFormat => "pcm_s16le";
        [JsonPropertyName("sample_rate")] public int SampleRate => Recognizer.SampleRate;
        [JsonPropertyName("num_channels")] public int Channels => 1;
        [JsonPropertyName("enable_language_identification")] public bool IdentifyLanguage => true;
    }

    private sealed record Response(
        [property: JsonPropertyName("tokens")] Token[]? Tokens,
        [property: JsonPropertyName("finished")] bool Finished,
        [property: JsonPropertyName("error_code")] int? ErrorCode,
        [property: JsonPropertyName("error_type")] string? ErrorType);

    private sealed record Token(
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("is_final")] bool IsFinal,
        [property: JsonPropertyName("start_ms")] int? StartMs,
        [property: JsonPropertyName("language")] string? Language,
        [property: JsonPropertyName("translation_status")] string? TranslationStatus);
}
