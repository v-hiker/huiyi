using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HuiYi.Localization;

namespace HuiYi.Speech;

public static class RemoteAsrProtocols
{
    public const string DeepSeek = "deepseek";
    public const string OpenAi = "openai";
    public const string Bailian = "bailian";

    public static string Normalize(string? protocol)
    {
        var clean = protocol?.Trim();
        if (string.Equals(clean, DeepSeek, StringComparison.OrdinalIgnoreCase)) return DeepSeek;
        if (string.Equals(clean, Bailian, StringComparison.OrdinalIgnoreCase)) return Bailian;
        return OpenAi;
    }
}

public sealed record RemoteAsrModelOption(string Id, string LabelKey);

public sealed record RemoteAsrPreset(
    string Id,
    string NameKey,
    string Protocol,
    string DefaultBaseUrl,
    string DefaultModel,
    bool RequiresKey,
    RemoteAsrModelOption[] Models);

public static class RemoteAsrPresets
{
    public const string DeepSeek = "deepseek";
    public const string Bailian = "bailian";
    public const string SiliconFlow = "siliconflow";
    public const string Groq = "groq";
    public const string OpenAi = "openai";
    public const string Custom = "custom";

    public static readonly RemoteAsrPreset[] All =
    [
        new(DeepSeek, "DeepSeek ASR", RemoteAsrProtocols.DeepSeek, "https://api.deepseek.com", "", true, []),
        new(Bailian, "阿里云百炼（Qwen3-ASR）", RemoteAsrProtocols.Bailian, "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen3-asr-flash", true,
        [
            new("qwen3-asr-flash", "qwen3-asr-flash（默认 · 极速多语）"),
        ]),
        new(SiliconFlow, "硅基流动（SenseVoice）", RemoteAsrProtocols.OpenAi, "https://api.siliconflow.cn/v1", "FunAudioLLM/SenseVoiceSmall", true,
        [
            new("FunAudioLLM/SenseVoiceSmall", "FunAudioLLM/SenseVoiceSmall（默认 · 极速多语）"),
            new("TeleAI/TeleSpeechASR", "TeleAI/TeleSpeechASR（中文语音转写）"),
        ]),
        new(Groq, "Groq（Whisper Turbo）", RemoteAsrProtocols.OpenAi, "https://api.groq.com/openai/v1", "whisper-large-v3-turbo", true,
        [
            new("whisper-large-v3-turbo", "whisper-large-v3-turbo（默认 · 极速多语）"),
            new("whisper-large-v3", "whisper-large-v3（最高精度）"),
        ]),
        new(OpenAi, "OpenAI Transcribe", RemoteAsrProtocols.OpenAi, "https://api.openai.com/v1", "gpt-4o-mini-transcribe", true,
        [
            new("gpt-4o-mini-transcribe", "gpt-4o-mini-transcribe（默认 · 轻量高性价比）"),
            new("gpt-4o-transcribe", "gpt-4o-transcribe（高精度）"),
            new("gpt-transcribe", "gpt-transcribe（最新文件转写）"),
            new("whisper-1", "whisper-1（经典兼容）"),
        ]),
        new(Custom, "OpenAI 兼容 / 自建服务", RemoteAsrProtocols.OpenAi, "http://127.0.0.1:8000/v1", "whisper-1", false,
        [
            new("whisper-1", "whisper-1（通用默认）"),
            new("Systran/faster-whisper-large-v3", "Systran/faster-whisper-large-v3（faster-whisper）"),
            new("FunAudioLLM/SenseVoiceSmall", "FunAudioLLM/SenseVoiceSmall（SenseVoice）"),
            new("whisper-large-v3-turbo", "whisper-large-v3-turbo（Whisper Turbo）"),
        ]),
    ];

    public static RemoteAsrPreset Find(string? id) =>
        All.FirstOrDefault(p => p.Id.Equals(id?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

/// Remote ASR settings saved in settings.json; the API key lives ONLY in AIKey under `KeyId`.
public sealed class RemoteAsrSettings
{
    public const string KeyId = "remote-asr";

    public string Provider { get; set; } = RemoteAsrPresets.DeepSeek;
    public string Protocol { get; set; } = RemoteAsrProtocols.DeepSeek;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Model { get; set; } = "";
    public string Language { get; set; } = "auto";
    public int TimeoutSeconds { get; set; } = 15;
    public bool FallbackToLocal { get; set; } = true;

    public int EffectiveTimeoutSeconds() => Math.Clamp(TimeoutSeconds, 5, 60);

    public RemoteAsrSettings Clone() => new()
    {
        Provider = Provider,
        Protocol = Protocol,
        BaseUrl = BaseUrl,
        Model = Model,
        Language = Language,
        TimeoutSeconds = TimeoutSeconds,
        FallbackToLocal = FallbackToLocal,
    };

    public bool HasValidEndpoint()
    {
        var endpoint = RemoteAsrRecognizer.ResolveEndpoint(BaseUrl, Protocol);
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https";
    }

    public bool IsConfigured()
    {
        if (!HasValidEndpoint()) return false;
        var preset = RemoteAsrPresets.Find(Provider);
        if (!preset.RequiresKey) return true;
        return !string.IsNullOrWhiteSpace(AIKey.Read(KeyId));
    }
}

public sealed record RemoteAsrTestResult(bool Ok, string Message, long ElapsedMs);

/// Sends VAD-segmented 16 kHz mono 16-bit PCM WAV clips to a configured remote ASR endpoint
/// (DeepSeek `/v1/tools/asr` or OpenAI-compatible `/audio/transcriptions`), keeping local CPU
/// usage minimal and optionally falling back to an on-device Recognizer on transient failures.
public sealed class RemoteAsrRecognizer : ISpeechRecognizer
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly Regex SenseVoiceTagRegex = new(@"<\|[^|>]+\|>", RegexOptions.Compiled);
    private static readonly Regex LeadingNoiseEmojiRegex = new(
        @"^[\s\uFE0F\u200D]*(?:[\uD83C-\uDBFF][\uDC00-\uDFFF]|[\u2600-\u27BF])[\s\uFE0F\u200D]*",
        RegexOptions.Compiled);
    private static readonly Regex TrailingNoiseEmojiRegex = new(
        @"[\s\uFE0F\u200D]*(?:[\uD83C-\uDBFF][\uDC00-\uDFFF]|[\u2600-\u27BF])[\s\uFE0F\u200D]*$",
        RegexOptions.Compiled);

    private readonly RemoteAsrSettings settings;
    private readonly Func<string?> keyReader;
    private readonly Func<Recognizer?>? localFallbackFactory;
    private readonly Action<string>? onRemoteFailure;
    private readonly HttpClient http;
    private readonly object fallbackGate = new();
    private Recognizer? fallbackRecognizer;
    private bool fallbackFailed;
    private DateTime lastFailureNoticeUtc = DateTime.MinValue;
    private bool disposed;

    public AsrModel Model => AsrModel.SenseVoice;
    public bool IsRemote => true;
    public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }

    public RemoteAsrRecognizer(
        RemoteAsrSettings settings,
        Func<Recognizer?>? localFallbackFactory = null,
        Action<string>? onRemoteFailure = null,
        Func<string?>? keyReader = null,
        HttpClient? httpClient = null)
    {
        this.settings = settings.Clone();
        this.localFallbackFactory = localFallbackFactory;
        this.onRemoteFailure = onRemoteFailure;
        this.keyReader = keyReader ?? (() => AIKey.Read(RemoteAsrSettings.KeyId));
        http = httpClient ?? SharedHttp;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var ver = typeof(RemoteAsrRecognizer).Assembly.GetName().Version?.ToString(3) ?? "0.6.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"HuiYi/{ver}");
        return client;
    }

    public static string ResolveEndpoint(string? baseUrl, string? protocol)
    {
        var clean = (baseUrl ?? "").Trim().TrimEnd('/');
        if (clean.Length == 0) return "";
        var proto = RemoteAsrProtocols.Normalize(protocol);
        if (proto == RemoteAsrProtocols.DeepSeek)
        {
            if (clean.EndsWith("/tools/asr", StringComparison.OrdinalIgnoreCase)) return clean;
            if (clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return clean + "/tools/asr";
            return clean + "/v1/tools/asr";
        }
        if (proto == RemoteAsrProtocols.Bailian)
        {
            if (clean.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return clean;
            if (clean.EndsWith("/compatible-mode/v1", StringComparison.OrdinalIgnoreCase)
                || clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                return clean + "/chat/completions";
            return clean + "/compatible-mode/v1/chat/completions";
        }
        else
        {
            if (clean.EndsWith("/audio/transcriptions", StringComparison.OrdinalIgnoreCase)) return clean;
            if (clean.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return clean + "/audio/transcriptions";
            return clean + "/v1/audio/transcriptions";
        }
    }

    /// Encodes 16 kHz mono float PCM samples [-1, 1] into a standard 16-bit PCM WAV byte array in memory.
    public static byte[] EncodePcm16Wav(float[] samples, int sampleRate = Recognizer.SampleRate)
    {
        var dataBytes = samples.Length * 2;
        var wav = new byte[44 + dataBytes];
        Encoding.ASCII.GetBytes("RIFF", 0, 4, wav, 0);
        BitConverter.TryWriteBytes(wav.AsSpan(4, 4), 36 + dataBytes);
        Encoding.ASCII.GetBytes("WAVEfmt ", 0, 8, wav, 8);
        BitConverter.TryWriteBytes(wav.AsSpan(16, 4), 16);
        BitConverter.TryWriteBytes(wav.AsSpan(20, 2), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(22, 2), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(24, 4), sampleRate);
        BitConverter.TryWriteBytes(wav.AsSpan(28, 4), sampleRate * 2);
        BitConverter.TryWriteBytes(wav.AsSpan(32, 2), (short)2);
        BitConverter.TryWriteBytes(wav.AsSpan(34, 2), (short)16);
        Encoding.ASCII.GetBytes("data", 0, 4, wav, 36);
        BitConverter.TryWriteBytes(wav.AsSpan(40, 4), dataBytes);

        var pos = 44;
        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            if (!float.IsFinite(s)) s = 0f;
            var v = (short)Math.Clamp(MathF.Round(s * 32767f), short.MinValue, short.MaxValue);
            wav[pos++] = (byte)(v & 0xFF);
            wav[pos++] = (byte)((v >> 8) & 0xFF);
        }
        return wav;
    }

    /// Strips SenseVoice audio-event/emotion tags and decorative boundary emojis (e.g. "🎼...😊")
    /// emitted by cloud SenseVoice endpoints such as SiliconFlow.
    public static string CleanRemoteText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var text = SenseVoiceTagRegex.Replace(raw, "").Trim();
        // Strip repeated leading/trailing audio-event emojis without touching real CJK/Latin text.
        for (var i = 0; i < 4; i++)
        {
            var next = LeadingNoiseEmojiRegex.Replace(text, "");
            next = TrailingNoiseEmojiRegex.Replace(next, "");
            if (next.Length == text.Length) break;
            text = next.Trim();
        }
        return text;
    }

    internal static string? NormalizeLanguageHint(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = raw.Trim().ToLowerInvariant();
        return clean switch
        {
            "auto" => null,
            "chinese" or "mandarin" or "zh" or "zh-cn" or "zh-hans" => "zh",
            "cantonese" or "yue" => "yue",
            "english" or "en" or "en-us" or "en-gb" => "en",
            "japanese" or "ja" or "jp" => "ja",
            "korean" or "ko" or "kr" => "ko",
            "french" or "fr" => "fr",
            "german" or "de" => "de",
            "spanish" or "es" => "es",
            "russian" or "ru" => "ru",
            _ => clean.Split('-')[0],
        };
    }

    public Recognized Recognize(float[] samples)
    {
        if (disposed || samples.Length < Recognizer.SampleRate / 10 || !samples.Any(v => Math.Abs(v) > 1e-5f))
            return new Recognized("", "");

        try
        {
            return RecognizeRemoteAsync(samples, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Debug($"remote-asr: transcribe failed ({ex.GetType().Name})");
            if (settings.FallbackToLocal && TryRecognizeFallback(samples, out var localResult))
            {
                NotifyRemoteFailureOnce(L.T("远程语音识别暂时不可用，已自动回退本机模型"));
                return localResult;
            }
            NotifyRemoteFailureOnce(L.T("远程语音识别请求失败，请检查网络或配置"));
            return new Recognized("", "");
        }
    }

    /// One-shot async remote transcription used by background refinement after local ASR finishes an utterance.
    /// Returns null on empty/unconfigured/failed requests so live local captions are never disrupted.
    public static async Task<Recognized?> TranscribeOnceAsync(
        RemoteAsrSettings config,
        float[] samples,
        Func<string, (string Text, IReadOnlyList<TermFix>? Fixes)>? fix = null,
        Func<string?>? keyReader = null,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        if (config == null || !config.IsConfigured() || samples == null || samples.Length < Recognizer.SampleRate / 4)
            return null;
        if (!samples.Any(v => Math.Abs(v) > 1e-5f)) return null;

        var endpoint = ResolveEndpoint(config.BaseUrl, config.Protocol);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out _)) return null;

        try
        {
            var wavBytes = EncodePcm16Wav(samples);
            var (text, rawLang) = await SendAsync(
                http ?? SharedHttp,
                endpoint,
                config.Protocol,
                config.Model,
                config.Language,
                (keyReader ?? (() => AIKey.Read(RemoteAsrSettings.KeyId)))(),
                wavBytes,
                TimeSpan.FromSeconds(config.EffectiveTimeoutSeconds()),
                ct).ConfigureAwait(false);

            var cleaned = CleanRemoteText(text);
            if (cleaned.Length == 0) return null;

            var forcedLang = NormalizeLanguageHint(config.Language);
            var langHint = NormalizeLanguageHint(rawLang) ?? forcedLang;
            var lang = Languages.FromRecognizer(langHint, cleaned, multilingual: true);
            if (lang == "zh-CN" && !string.Equals(config.Language, "zh-TW", StringComparison.OrdinalIgnoreCase))
                cleaned = HeardText.ToSimplified(cleaned);

            IReadOnlyList<TermFix>? fixes = null;
            if (fix != null && cleaned.Length > 0)
            {
                try { (cleaned, fixes) = fix(cleaned); }
                catch (Exception e) { Log.Debug($"glossary: fix failed {e.Message}"); }
            }
            return new Recognized(cleaned, lang, null, null, fixes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug($"remote-asr: refine failed ({ex.GetType().Name})");
            return null;
        }
    }

    private async Task<Recognized> RecognizeRemoteAsync(float[] samples, CancellationToken ct)
    {
        var endpoint = ResolveEndpoint(settings.BaseUrl, settings.Protocol);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out _))
            throw new InvalidOperationException("Invalid remote ASR endpoint.");

        var wavBytes = EncodePcm16Wav(samples);
        var (text, rawLang) = await SendAsync(
            http,
            endpoint,
            settings.Protocol,
            settings.Model,
            settings.Language,
            keyReader(),
            wavBytes,
            TimeSpan.FromSeconds(settings.EffectiveTimeoutSeconds()),
            ct).ConfigureAwait(false);

        var cleaned = CleanRemoteText(text);
        if (cleaned.Length == 0) return new Recognized("", "");

        var forcedLang = NormalizeLanguageHint(settings.Language);
        var langHint = NormalizeLanguageHint(rawLang) ?? forcedLang;
        var lang = Languages.FromRecognizer(langHint, cleaned, multilingual: true);
        if (lang == "zh-CN" && !string.Equals(settings.Language, "zh-TW", StringComparison.OrdinalIgnoreCase))
            cleaned = HeardText.ToSimplified(cleaned);

        IReadOnlyList<TermFix>? fixes = null;
        if (Fix != null && cleaned.Length > 0)
        {
            try { (cleaned, fixes) = Fix(cleaned); }
            catch (Exception e) { Log.Debug($"glossary: fix failed {e.Message}"); }
        }
        return new Recognized(cleaned, lang, null, null, fixes);
    }

    private static Task<(string Text, string? Language)> SendAsync(
        HttpClient client,
        string endpoint,
        string protocol,
        string? model,
        string? language,
        string? apiKey,
        byte[] wavBytes,
        TimeSpan timeout,
        CancellationToken ct) =>
        RemoteAsrProtocols.Normalize(protocol) == RemoteAsrProtocols.Bailian
            ? SendBailianChatAsync(client, endpoint, model, language, apiKey, wavBytes, timeout, ct)
            : SendMultipartAsync(client, endpoint, protocol, model, language, apiKey, wavBytes, timeout, ct);

    private static async Task<(string Text, string? Language)> SendBailianChatAsync(
        HttpClient client,
        string endpoint,
        string? model,
        string? language,
        string? apiKey,
        byte[] wavBytes,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var modelName = string.IsNullOrWhiteSpace(model) ? "qwen3-asr-flash" : model.Trim();
        var langCode = NormalizeLanguageHint(language);
        var asrOptions = new Dictionary<string, object> { ["enable_itn"] = true };
        if (!string.IsNullOrEmpty(langCode))
            asrOptions["language"] = langCode;

        var payload = new Dictionary<string, object>
        {
            ["model"] = modelName,
            ["messages"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["role"] = "user",
                    ["content"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["type"] = "input_audio",
                            ["input_audio"] = new Dictionary<string, string>
                            {
                                ["data"] = "data:audio/wav;base64," + Convert.ToBase64String(wavBytes),
                            },
                        },
                    },
                },
            },
            ["stream"] = false,
            ["extra_body"] = new Dictionary<string, object>
            {
                ["asr_options"] = asrOptions,
            },
        };

        var json = JsonSerializer.Serialize(payload);
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        using var resp = await client.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new RemoteAsrHttpException(resp.StatusCode, ExtractErrorDetail(body));

        return ParseBailianChatResponse(body);
    }

    internal static (string Text, string? Language) ParseBailianChatResponse(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return ("", null);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return ("", null);
            var first = choices[0];
            if (!first.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
                return ("", null);

            var text = "";
            if (msg.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                text = content.GetString() ?? "";

            string? lang = null;
            if (msg.TryGetProperty("annotations", out var anns) && anns.ValueKind == JsonValueKind.Array)
            {
                foreach (var ann in anns.EnumerateArray())
                {
                    if (ann.ValueKind == JsonValueKind.Object
                        && ann.TryGetProperty("language", out var l)
                        && l.ValueKind == JsonValueKind.String)
                    {
                        lang = l.GetString();
                        break;
                    }
                }
            }
            return (text, lang);
        }
        catch (JsonException)
        {
            return ("", null);
        }
    }

    private static async Task<(string Text, string? Language)> SendMultipartAsync(
        HttpClient client,
        string endpoint,
        string protocol,
        string? model,
        string? language,
        string? apiKey,
        byte[] wavBytes,
        TimeSpan timeout,
        CancellationToken ct)
    {
        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        content.Add(fileContent, "file", "audio.wav");

        var proto = RemoteAsrProtocols.Normalize(protocol);
        if (proto == RemoteAsrProtocols.OpenAi)
        {
            if (!string.IsNullOrWhiteSpace(model))
                content.Add(new StringContent(model.Trim()), "model");
            var langCode = NormalizeLanguageHint(language);
            if (!string.IsNullOrEmpty(langCode))
                content.Add(new StringContent(langCode), "language");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        using var resp = await client.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new RemoteAsrHttpException(resp.StatusCode, ExtractErrorDetail(body));

        return ParseTranscriptionResponse(body);
    }

    internal static (string Text, string? Language) ParseTranscriptionResponse(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return ("", null);
        var trimmed = body.Trim();
        if (!trimmed.StartsWith('{')) return (trimmed, null);

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            var text = root.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String
                ? textEl.GetString() ?? ""
                : "";
            string? lang = null;
            if (root.TryGetProperty("language", out var langEl) && langEl.ValueKind == JsonValueKind.String)
                lang = langEl.GetString();
            return (text, lang);
        }
        catch (JsonException)
        {
            return (trimmed, null);
        }
    }

    private static string? ExtractErrorDetail(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString();
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var em) && em.ValueKind == JsonValueKind.String)
                    return em.GetString();
            }
            foreach (var key in new[] { "message", "msg", "detail" })
            {
                if (root.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                    return el.GetString();
            }
        }
        catch { }
        return null;
    }

    /// Probes the configured remote ASR endpoint with a short valid 16 kHz PCM WAV clip and reports latency.
    public static async Task<RemoteAsrTestResult> TestConnectionAsync(
        RemoteAsrSettings config,
        string? apiKey,
        CancellationToken ct = default,
        HttpClient? httpClient = null)
    {
        var endpoint = ResolveEndpoint(config.BaseUrl, config.Protocol);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return new RemoteAsrTestResult(false, L.T("请输入有效的远程 ASR 接口地址"), 0);

        var preset = RemoteAsrPresets.Find(config.Provider);
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(apiKey))
            return new RemoteAsrTestResult(false, L.T("请先填写远程 ASR 的 API Key"), 0);

        // Generate a 0.6 s 16 kHz mono WAV probe clip (gentle low-level tone so servers never reject empty audio).
        var probeSamples = new float[Recognizer.SampleRate * 6 / 10];
        for (var i = 0; i < probeSamples.Length; i++)
            probeSamples[i] = 0.01f * MathF.Sin(2f * MathF.PI * 440f * i / Recognizer.SampleRate);
        var wavBytes = EncodePcm16Wav(probeSamples);

        var sw = Stopwatch.StartNew();
        try
        {
            await SendAsync(
                httpClient ?? SharedHttp,
                endpoint,
                config.Protocol,
                config.Model,
                config.Language,
                apiKey,
                wavBytes,
                TimeSpan.FromSeconds(config.EffectiveTimeoutSeconds()),
                ct).ConfigureAwait(false);
            sw.Stop();
            return new RemoteAsrTestResult(true, L.F("连接成功（{0} ms）", sw.ElapsedMilliseconds), sw.ElapsedMilliseconds);
        }
        catch (RemoteAsrHttpException ex)
        {
            sw.Stop();
            var msg = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => L.T("API Key 无效或已过期"),
                HttpStatusCode.Forbidden => string.IsNullOrWhiteSpace(ex.Detail)
                    ? L.T("服务拒绝访问（403），请检查密钥权限或模型名称")
                    : L.F("服务拒绝访问（403）：{0}", ex.Detail),
                HttpStatusCode.NotFound => L.T("接口路径不存在（404），请检查接口地址与协议"),
                _ => L.F("远程 ASR 请求失败（HTTP {0}）", (int)(ex.StatusCode ?? 0)),
            };
            return new RemoteAsrTestResult(false, msg, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new RemoteAsrTestResult(false, L.T("远程 ASR 请求超时，请检查网络或调大超时时间"), sw.ElapsedMilliseconds);
        }
        catch (Exception)
        {
            sw.Stop();
            return new RemoteAsrTestResult(false, L.T("无法连接到远程 ASR 服务，请检查网络与地址"), sw.ElapsedMilliseconds);
        }
    }

    private bool TryRecognizeFallback(float[] samples, out Recognized result)
    {
        result = new Recognized("", "");
        if (localFallbackFactory == null) return false;
        Recognizer? local;
        lock (fallbackGate)
        {
            if (disposed || fallbackFailed) return false;
            if (fallbackRecognizer == null)
            {
                try
                {
                    fallbackRecognizer = localFallbackFactory();
                    if (fallbackRecognizer == null)
                    {
                        fallbackFailed = true;
                        return false;
                    }
                    fallbackRecognizer.Fix = Fix;
                }
                catch (Exception ex)
                {
                    fallbackFailed = true;
                    Log.Debug($"remote-asr: local fallback init failed ({ex.GetType().Name})");
                    return false;
                }
            }
            local = fallbackRecognizer;
        }
        local.Fix = Fix;
        result = local.Recognize(samples);
        return true;
    }

    private void NotifyRemoteFailureOnce(string message)
    {
        var now = DateTime.UtcNow;
        lock (fallbackGate)
        {
            if (now - lastFailureNoticeUtc < TimeSpan.FromSeconds(60)) return;
            lastFailureNoticeUtc = now;
        }
        try { onRemoteFailure?.Invoke(message); } catch { }
    }

    public void Dispose()
    {
        Recognizer? toDispose;
        lock (fallbackGate)
        {
            disposed = true;
            toDispose = fallbackRecognizer;
            fallbackRecognizer = null;
        }
        try { toDispose?.Dispose(); } catch { }
    }

    private sealed class RemoteAsrHttpException(HttpStatusCode statusCode, string? detail)
        : HttpRequestException($"HTTP {(int)statusCode}", null, statusCode)
    {
        public string? Detail { get; } = detail;
    }
}
