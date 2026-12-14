using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HuiYi;

/// Static metadata for a supported cloud voice-cloning provider.
public sealed record VoiceCloneProviderInfo(
    string Id,
    string Name,
    string[] Models,
    string DefaultBaseUrl,
    string KeyUrl,
    bool NeedsSampleText);

/// Supported cloud voice-cloning providers ("我的声音") for Windows simultaneous interpretation.
public static class VoiceCloneProvider
{
    public const string SiliconFlow = "siliconflow";
    public const string Bailian = "bailian";
    public const string MiniMax = "minimax";

    /// Default ~10-second Chinese reading prompt used when enrolling a reference voice sample.
    public const string DefaultSampleText =
        "你好，欢迎参加今天的会议。接下来我会用清晰平稳的语速介绍项目进展与核心安排，谢谢大家。";

    public static readonly VoiceCloneProviderInfo[] All =
    [
        new(
            SiliconFlow,
            "硅基流动",
            ["FunAudioLLM/CosyVoice2-0.5B", "IndexTeam/IndexTTS-2"],
            "https://api.siliconflow.cn/v1",
            "https://cloud.siliconflow.cn/account/ak",
            NeedsSampleText: true),
        new(
            Bailian,
            "阿里云百炼",
            ["qwen3-tts-vc", "MiniMax/speech-2.8-turbo", "MiniMax/speech-2.8-hd"],
            "https://dashscope.aliyuncs.com",
            "https://bailian.console.aliyun.com/",
            NeedsSampleText: false),
        new(
            MiniMax,
            "MiniMax",
            ["speech-2.8-turbo", "speech-2.8-hd"],
            "https://api.minimaxi.com/v1",
            "https://platform.minimaxi.com/",
            NeedsSampleText: false),
    ];

    public static VoiceCloneProviderInfo Find(string? id) =>
        All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// Standalone DPAPI key identifier stored under %APPDATA%\HuiYi\keys\voice-clone-<provider>.key.
    public static string KeyId(string provider) => $"voice-clone-{Find(provider).Id}";

    /// True when the selected Bailian model routes through Alibaba Cloud Model Studio's MiniMax voice API.
    public static bool IsBailianMiniMaxModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && model.Trim().StartsWith("MiniMax/", StringComparison.OrdinalIgnoreCase);

    /// Storage slot in `VoiceCloneSettings.VoiceIds`: separates Bailian MiniMax voices from Qwen voices.
    public static string VoiceSlotKey(string provider, string? model)
    {
        var id = Find(provider).Id;
        return id == Bailian && IsBailianMiniMaxModel(model) ? $"{Bailian}:minimax" : id;
    }
}

/// Persisted voice-cloning preferences in settings.json. Never stores API keys.
public sealed class VoiceCloneSettings
{
    public bool Enabled { get; set; }
    public string Provider { get; set; } = VoiceCloneProvider.SiliconFlow;
    public Dictionary<string, string> Models { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> VoiceIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ModelFor(string provider)
    {
        var info = VoiceCloneProvider.Find(provider);
        if (Models != null && TryGetCaseInsensitive(Models, info.Id, out var model) && !string.IsNullOrWhiteSpace(model))
            return model.Trim();
        return info.Models[0];
    }

    public string? VoiceIdFor(string provider) => VoiceIdFor(provider, ModelFor(provider));

    public string? VoiceIdFor(string provider, string? model)
    {
        var slot = VoiceCloneProvider.VoiceSlotKey(provider, model);
        if (VoiceIds != null && TryGetCaseInsensitive(VoiceIds, slot, out var voiceId) && !string.IsNullOrWhiteSpace(voiceId))
            return voiceId.Trim();
        return null;
    }

    public void SetModel(string provider, string? model)
    {
        var info = VoiceCloneProvider.Find(provider);
        Models ??= new(StringComparer.OrdinalIgnoreCase);
        RemoveCaseInsensitive(Models, info.Id);
        var trimmed = model?.Trim();
        if (!string.IsNullOrEmpty(trimmed)) Models[info.Id] = trimmed;
    }

    public void SetVoiceId(string provider, string? voiceId) => SetVoiceId(provider, voiceId, ModelFor(provider));

    public void SetVoiceId(string provider, string? voiceId, string? model)
    {
        var slot = VoiceCloneProvider.VoiceSlotKey(provider, model);
        VoiceIds ??= new(StringComparer.OrdinalIgnoreCase);
        RemoveCaseInsensitive(VoiceIds, slot);
        var trimmed = voiceId?.Trim();
        if (!string.IsNullOrEmpty(trimmed)) VoiceIds[slot] = trimmed;
    }

    private static bool TryGetCaseInsensitive(Dictionary<string, string> dict, string key, out string? value)
    {
        if (dict.TryGetValue(key, out value)) return true;
        foreach (var (k, v) in dict)
        {
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                value = v;
                return true;
            }
        }
        value = null;
        return false;
    }

    private static void RemoveCaseInsensitive(Dictionary<string, string> dict, string key)
    {
        var toRemove = dict.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in toRemove) dict.Remove(k);
    }
}

/// Resolved API key and base URL for a voice-cloning provider.
public sealed record VoiceCloneResolvedCredentials(string Key, string BaseUrl, bool ReusedFromAi);

/// Cloud voice-cloning protocol client for SiliconFlow, Alibaba Cloud Bailian (DashScope), and MiniMax.
/// Streams 24 kHz mono 16-bit little-endian PCM chunks without logging keys or text.
public sealed class VoiceCloneClient
{
    private static readonly HttpClient DefaultHttp = AiClient.CreateDefaultHttpClient();

    private readonly HttpClient http;

    internal TimeSpan EnrollTimeout { get; set; } = TimeSpan.FromSeconds(60);
    internal TimeSpan SynthesizeTimeout { get; set; } = TimeSpan.FromSeconds(45);

    public VoiceCloneClient(HttpClient? http = null) => this.http = http ?? DefaultHttp;

    /// Resolves credentials for `provider`: standalone `voice-clone-<provider>` key takes priority;
    /// otherwise falls back to a configured AI service with the matching `Preset` and its BaseUrl.
    public static VoiceCloneResolvedCredentials? ResolveCredentials(AppSettings? settings, string provider)
    {
        var info = VoiceCloneProvider.Find(provider);
        if (AIKey.Read(VoiceCloneProvider.KeyId(info.Id)) is { } standaloneKey)
            return new VoiceCloneResolvedCredentials(standaloneKey, info.DefaultBaseUrl, ReusedFromAi: false);

        if (settings?.Providers is not { Count: > 0 } providers)
            return null;

        // Prefer the active AI service when it matches the requested preset and has a saved key.
        AiProvider? matched = null;
        string? matchedKey = null;
        if (settings.ActiveProvider() is { } active
            && active.Preset.Equals(info.Id, StringComparison.OrdinalIgnoreCase)
            && AIKey.Read(active.Id) is { } activeKey)
        {
            matched = active;
            matchedKey = activeKey;
        }
        else
        {
            foreach (var candidate in providers)
            {
                if (!candidate.Preset.Equals(info.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (AIKey.Read(candidate.Id) is { } key)
                {
                    matched = candidate;
                    matchedKey = key;
                    break;
                }
            }
        }

        if (matched == null || matchedKey == null) return null;

        var resolvedBase = info.Id == VoiceCloneProvider.Bailian
            ? ExtractOrigin(matched.BaseUrl, info.DefaultBaseUrl)
            : NormalizeBaseUrl(matched.BaseUrl, info.DefaultBaseUrl);

        return new VoiceCloneResolvedCredentials(matchedKey, resolvedBase, ReusedFromAi: true);
    }

    /// Uploads a reference audio sample to clone the user's voice and returns the provider-specific voice_id / URI.
    public Task<string> EnrollAsync(
        string provider,
        string apiKey,
        string baseUrl,
        string model,
        byte[] audioBytes,
        string fileName,
        string? sampleText = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new AiException(AiFailure.NoKey);
        if (audioBytes == null || audioBytes.Length == 0)
            throw new ArgumentException("Voice sample audio is empty.", nameof(audioBytes));

        var info = VoiceCloneProvider.Find(provider);
        var resolvedModel = string.IsNullOrWhiteSpace(model) ? info.Models[0] : model.Trim();
        var safeFileName = SafeAsciiFileName(fileName);

        return info.Id switch
        {
            VoiceCloneProvider.SiliconFlow => EnrollSiliconFlowAsync(
                apiKey, NormalizeBaseUrl(baseUrl, info.DefaultBaseUrl), resolvedModel, audioBytes, safeFileName, sampleText, ct),
            VoiceCloneProvider.Bailian => EnrollBailianAsync(
                apiKey, ExtractOrigin(baseUrl, info.DefaultBaseUrl), resolvedModel, audioBytes, safeFileName, sampleText, ct),
            VoiceCloneProvider.MiniMax => EnrollMiniMaxAsync(
                apiKey, NormalizeBaseUrl(baseUrl, info.DefaultBaseUrl), audioBytes, safeFileName, ct),
            _ => throw new NotSupportedException($"Unsupported voice clone provider: {provider}"),
        };
    }

    /// Streams synthesized speech as 24 kHz mono 16-bit PCM chunks (always 2-byte even aligned).
    public IAsyncEnumerable<byte[]> SynthesizeAsync(
        string provider,
        string apiKey,
        string baseUrl,
        string model,
        string voiceId,
        string text,
        string? language = null,
        double speed = 1.0,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(voiceId))
            throw new AiException(AiFailure.NoKey);

        var info = VoiceCloneProvider.Find(provider);
        var resolvedModel = string.IsNullOrWhiteSpace(model) ? info.Models[0] : model.Trim();
        var clampedSpeed = Math.Round(Math.Clamp(speed, 0.5, 2.0), 2);

        return info.Id switch
        {
            VoiceCloneProvider.SiliconFlow => SynthesizeSiliconFlowAsync(
                apiKey, NormalizeBaseUrl(baseUrl, info.DefaultBaseUrl), resolvedModel, voiceId, text, clampedSpeed, ct),
            VoiceCloneProvider.Bailian => SynthesizeBailianAsync(
                apiKey, ExtractOrigin(baseUrl, info.DefaultBaseUrl), resolvedModel, voiceId, text, language, clampedSpeed, ct),
            VoiceCloneProvider.MiniMax => SynthesizeMiniMaxAsync(
                apiKey, NormalizeBaseUrl(baseUrl, info.DefaultBaseUrl), resolvedModel, voiceId, text, clampedSpeed, ct),
            _ => throw new NotSupportedException($"Unsupported voice clone provider: {provider}"),
        };
    }

    /// Strips a RIFF/WAVE header by locating the `data` chunk (tolerating extra JUNK/LIST chunks and
    /// streaming 0 / 0xFFFFFFFF data sizes). Non-RIFF bytes are returned as-is.
    public static byte[] StripWavHeader(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return [];
        if (bytes.Length < 12
            || bytes[0] != (byte)'R' || bytes[1] != (byte)'I' || bytes[2] != (byte)'F' || bytes[3] != (byte)'F'
            || bytes[8] != (byte)'W' || bytes[9] != (byte)'A' || bytes[10] != (byte)'V' || bytes[11] != (byte)'E')
        {
            return bytes;
        }

        var pos = 12;
        while (pos + 8 <= bytes.Length)
        {
            var isData = bytes[pos] == (byte)'d'
                && bytes[pos + 1] == (byte)'a'
                && bytes[pos + 2] == (byte)'t'
                && bytes[pos + 3] == (byte)'a';
            var chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(pos + 4, 4));
            var dataStart = pos + 8;
            var available = bytes.Length - dataStart;

            if (isData)
            {
                if (available <= 0) return [];
                var length = chunkSize == 0 || chunkSize > (uint)available ? available : (int)chunkSize;
                return bytes.AsSpan(dataStart, length).ToArray();
            }

            if (chunkSize > (uint)available) break;
            var pad = (int)(chunkSize & 1);
            var next = dataStart + (int)chunkSize + pad;
            if (next <= pos || next > bytes.Length) break;
            pos = next;
        }

        return [];
    }

    /// Maps HuiYi language codes ("zh-CN", "en", "ja"…) to DashScope `language_type` values.
    public static string MapDashScopeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "Auto";
        var primary = language.Trim().Split('-', '_')[0].ToLowerInvariant();
        return primary switch
        {
            "zh" or "yue" => "Chinese",
            "en" => "English",
            "ja" => "Japanese",
            "ko" => "Korean",
            "de" => "German",
            "fr" => "French",
            "ru" => "Russian",
            "pt" => "Portuguese",
            "es" => "Spanish",
            "it" => "Italian",
            _ => "Auto",
        };
    }

    // ── SiliconFlow ─────────────────────────────────────────────────────────────

    private async Task<string> EnrollSiliconFlowAsync(
        string apiKey,
        string baseUrl,
        string model,
        byte[] audioBytes,
        string fileName,
        string? sampleText,
        CancellationToken ct)
    {
        var customName = $"huiyi_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}_{Guid.NewGuid().ToString("N")[..6]}";
        var promptText = string.IsNullOrWhiteSpace(sampleText) ? VoiceCloneProvider.DefaultSampleText : sampleText.Trim();

        using var form = new MultipartFormDataContent();
        AddMultipartField(form, "model", model);
        AddMultipartField(form, "customName", customName);
        AddMultipartField(form, "text", promptText);
        AddMultipartFile(form, "file", fileName, audioBytes);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/uploads/audio/voice");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = form;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(EnrollTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.SiliconFlow, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.SiliconFlow);

        var root = await ParseJsonAsync(resp, ct, cts.Token);
        var uri = root["uri"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(uri)) throw new AiException(AiFailure.Parse);
        return uri.Trim();
    }

    private async IAsyncEnumerable<byte[]> SynthesizeSiliconFlowAsync(
        string apiKey,
        string baseUrl,
        string model,
        string voiceId,
        string text,
        double speed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = text,
            ["voice"] = voiceId,
            ["response_format"] = "pcm",
            ["sample_rate"] = 24000,
            ["stream"] = true,
        };
        if (Math.Abs(speed - 1.0) > 0.01) body["speed"] = speed;

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/audio/speech");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SynthesizeTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseHeadersRead, VoiceCloneProvider.SiliconFlow, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.SiliconFlow);

        // Buffer any odd trailing byte across network reads so downstream 16-bit PCM playback never misaligns.
        using var stream = await ReadAsStreamAsync(resp, ct, cts.Token);
        var buffer = new byte[4096];
        var hasCarry = false;
        byte carry = 0;

        int read;
        while ((read = await ReadStreamAsync(stream, buffer.AsMemory(0, buffer.Length), ct, cts.Token)) > 0)
        {
            var total = read + (hasCarry ? 1 : 0);
            var emitLen = total & ~1;
            if (emitLen > 0)
            {
                var chunk = new byte[emitLen];
                var offset = 0;
                if (hasCarry)
                {
                    chunk[0] = carry;
                    offset = 1;
                }
                Buffer.BlockCopy(buffer, 0, chunk, offset, emitLen - offset);
                hasCarry = (total & 1) == 1;
                if (hasCarry) carry = buffer[read - 1];
                yield return chunk;
            }
            else
            {
                carry = buffer[0];
                hasCarry = true;
            }
        }
    }

    // ── Alibaba Cloud Bailian (DashScope) ───────────────────────────────────────

    private async Task<string> EnrollBailianAsync(
        string apiKey,
        string origin,
        string model,
        byte[] audioBytes,
        string fileName,
        string? sampleText,
        CancellationToken ct)
    {
        if (VoiceCloneProvider.IsBailianMiniMaxModel(model))
            return await EnrollBailianMiniMaxAsync(apiKey, origin, model, audioBytes, fileName, sampleText, ct);

        var preferredName = $"huiyi_{Guid.NewGuid().ToString("N")[..8]}";
        var dataUri = $"data:{AudioMimeType(fileName)};base64,{Convert.ToBase64String(audioBytes)}";

        var body = new JsonObject
        {
            ["model"] = "qwen-voice-enrollment",
            ["input"] = new JsonObject
            {
                ["action"] = "create",
                ["target_model"] = model,
                ["preferred_name"] = preferredName,
                ["audio"] = new JsonObject { ["data"] = dataUri },
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/v1/services/audio/tts/customization");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(EnrollTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.Bailian);

        var root = await ParseJsonAsync(resp, ct, cts.Token);
        CheckDashScopeError(root);

        var output = root["output"];
        var voice = output?["voice"]?.GetValue<string>() ?? output?["voice_id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(voice)) throw new AiException(AiFailure.Parse);
        return voice.Trim();
    }

    private async Task<string> EnrollBailianMiniMaxAsync(
        string apiKey,
        string origin,
        string model,
        byte[] audioBytes,
        string fileName,
        string? sampleText,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(EnrollTimeout);

        // Step 1: obtain temporary DashScope OSS upload policy and upload local sample bytes.
        var ossUrl = await UploadDashScopeTempFileAsync(apiKey, origin, model, audioBytes, fileName, ct, cts.Token);

        // Step 2: enroll voice via DashScope multimodal-generation MiniMax voice_clone action.
        var voiceId = $"huiyi_v_{Guid.NewGuid().ToString("N")[..10]}";
        var previewText = string.IsNullOrWhiteSpace(sampleText) ? VoiceCloneProvider.DefaultSampleText : sampleText.Trim();
        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonObject
            {
                ["action"] = "voice_clone",
                ["voice_id"] = voiceId,
                ["audio_url"] = ossUrl,
                ["text"] = previewText,
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/v1/services/aigc/multimodal-generation/generation");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.TryAddWithoutValidation("X-DashScope-OssResourceResolve", "enable");
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var resp = await SendAsync(req, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.Bailian);

        var root = await ParseJsonAsync(resp, ct, cts.Token);
        CheckDashScopeError(root);
        if (root["output"] is { } output) CheckMiniMaxBaseResp(output);

        var returned = root["output"]?["voice_id"]?.GetValue<string>() ?? root["output"]?["voice"]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(returned) ? voiceId : returned.Trim();
    }

    private async Task<string> UploadDashScopeTempFileAsync(
        string apiKey,
        string origin,
        string model,
        byte[] audioBytes,
        string fileName,
        CancellationToken callerCt,
        CancellationToken linkedCt)
    {
        var policyUrl = $"{origin}/api/v1/uploads?action=getPolicy&model={Uri.EscapeDataString(model)}";
        using var policyReq = new HttpRequestMessage(HttpMethod.Get, policyUrl);
        policyReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var policyResp = await SendAsync(policyReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, callerCt, linkedCt);
        EnsureHttpSuccess(policyResp, VoiceCloneProvider.Bailian);

        var root = await ParseJsonAsync(policyResp, callerCt, linkedCt);
        CheckDashScopeError(root);
        var data = root["data"] ?? throw new AiException(AiFailure.Parse);

        var uploadHost = data["upload_host"]?.GetValue<string>()?.Trim();
        var uploadDir = data["upload_dir"]?.GetValue<string>()?.Trim() ?? "";
        var accessKeyId = data["oss_access_key_id"]?.GetValue<string>()?.Trim();
        var policy = data["policy"]?.GetValue<string>()?.Trim();
        var signature = data["signature"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrWhiteSpace(uploadHost)
            || string.IsNullOrWhiteSpace(accessKeyId)
            || string.IsNullOrWhiteSpace(policy)
            || string.IsNullOrWhiteSpace(signature)
            || !Uri.TryCreate(uploadHost, UriKind.Absolute, out var uploadUri)
            || (uploadUri.Scheme != Uri.UriSchemeHttp && uploadUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new AiException(AiFailure.Parse);
        }

        var key = string.IsNullOrEmpty(uploadDir)
            ? fileName
            : $"{uploadDir.TrimEnd('/')}/{fileName}";

        using var form = new MultipartFormDataContent();
        AddMultipartField(form, "OSSAccessKeyId", accessKeyId);
        AddMultipartField(form, "Signature", signature);
        AddMultipartField(form, "policy", policy);
        AddMultipartField(form, "key", key);
        if (data["x_oss_object_acl"]?.GetValue<string>() is { Length: > 0 } acl)
            AddMultipartField(form, "x-oss-object-acl", acl);
        if (data["x_oss_forbid_overwrite"]?.ToString() is { Length: > 0 } forbid)
            AddMultipartField(form, "x-oss-forbid-overwrite", forbid.ToLowerInvariant());
        AddMultipartField(form, "success_action_status", "200");
        AddMultipartFile(form, "file", fileName, audioBytes);

        using var uploadReq = new HttpRequestMessage(HttpMethod.Post, uploadUri);
        uploadReq.Content = form;

        using var uploadResp = await SendAsync(uploadReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, callerCt, linkedCt);
        EnsureHttpSuccess(uploadResp, VoiceCloneProvider.Bailian);

        return $"oss://{key}";
    }

    private async IAsyncEnumerable<byte[]> SynthesizeBailianAsync(
        string apiKey,
        string origin,
        string model,
        string voiceId,
        string text,
        string? language,
        double speed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        if (VoiceCloneProvider.IsBailianMiniMaxModel(model))
        {
            await foreach (var chunk in SynthesizeBailianMiniMaxAsync(apiKey, origin, model, voiceId, text, speed, ct))
                yield return chunk;
            yield break;
        }

        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonObject
            {
                ["text"] = text,
                ["voice"] = voiceId,
                ["language_type"] = MapDashScopeLanguage(language),
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/v1/services/aigc/multimodal-generation/generation");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.TryAddWithoutValidation("X-DashScope-SSE", "enable");
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SynthesizeTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseHeadersRead, VoiceCloneProvider.Bailian, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.Bailian);

        var emittedStreamAudio = false;
        string? fallbackUrl = null;
        var hasCarry = false;
        byte carry = 0;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
        {
            var root = await ParseJsonAsync(resp, ct, cts.Token);
            CheckDashScopeError(root);
            if (root["output"]?["audio"]?["data"]?.GetValue<string>() is { Length: > 0 } b64)
            {
                var aligned = AlignEven(Convert.FromBase64String(b64), ref hasCarry, ref carry);
                if (aligned.Length > 0)
                {
                    emittedStreamAudio = true;
                    yield return aligned;
                }
            }
            if (root["output"]?["audio"]?["url"]?.GetValue<string>() is { Length: > 0 } url)
                fallbackUrl = url;
        }
        else
        {
            using var reader = new StreamReader(await ReadAsStreamAsync(resp, ct, cts.Token));
            while (await ReadLineAsync(reader, ct, cts.Token) is { } line)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                string payload;
                if (trimmed.StartsWith("data:", StringComparison.Ordinal))
                {
                    payload = trimmed[5..].Trim();
                    if (payload.Length == 0 || payload == "[DONE]") continue;
                }
                else if (trimmed.StartsWith('{'))
                {
                    var rest = await ReadToEndAsync(reader, ct, cts.Token);
                    payload = trimmed + rest;
                }
                else
                {
                    continue;
                }

                JsonNode? obj;
                try { obj = JsonNode.Parse(payload); }
                catch { continue; }
                if (obj == null) continue;

                CheckDashScopeError(obj);
                var audio = obj["output"]?["audio"];
                if (audio?["data"]?.GetValue<string>() is { Length: > 0 } b64)
                {
                    var aligned = AlignEven(Convert.FromBase64String(b64), ref hasCarry, ref carry);
                    if (aligned.Length > 0)
                    {
                        emittedStreamAudio = true;
                        yield return aligned;
                    }
                }
                if (audio?["url"]?.GetValue<string>() is { Length: > 0 } url)
                    fallbackUrl = url;
            }
        }

        if (!emittedStreamAudio && !string.IsNullOrWhiteSpace(fallbackUrl))
        {
            if (!Uri.TryCreate(fallbackUrl.Trim(), UriKind.Absolute, out var fallbackUri)
                || (fallbackUri.Scheme != Uri.UriSchemeHttp && fallbackUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new AiException(AiFailure.Parse);
            }
            // Signed OSS URLs reject unexpected Authorization headers, so download cleanly without auth.
            using var getReq = new HttpRequestMessage(HttpMethod.Get, fallbackUri);
            using var wavResp = await SendAsync(getReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, ct, cts.Token);
            EnsureHttpSuccess(wavResp, VoiceCloneProvider.Bailian);
            var wavBytes = await ReadAsByteArrayAsync(wavResp, ct, cts.Token);
            var pcm = StripWavHeader(wavBytes);
            var evenLen = pcm.Length & ~1;
            if (evenLen > 0)
                yield return evenLen == pcm.Length ? pcm : pcm[..evenLen];
        }
    }

    private async IAsyncEnumerable<byte[]> SynthesizeBailianMiniMaxAsync(
        string apiKey,
        string origin,
        string model,
        string voiceId,
        string text,
        double speed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["input"] = new JsonObject
            {
                ["text"] = text,
                ["voice_setting"] = new JsonObject
                {
                    ["voice_id"] = voiceId,
                    ["speed"] = speed,
                    ["vol"] = 1.0,
                    ["pitch"] = 0,
                },
                ["audio_setting"] = new JsonObject
                {
                    ["sample_rate"] = 24000,
                    ["format"] = "pcm",
                    ["channel"] = 1,
                },
                ["output_format"] = "hex",
            },
            ["parameters"] = new JsonObject
            {
                ["stream_options"] = new JsonObject
                {
                    ["exclude_aggregated_audio"] = true,
                },
            },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{origin}/api/v1/services/aigc/multimodal-generation/generation");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.TryAddWithoutValidation("X-DashScope-SSE", "enable");
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SynthesizeTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseHeadersRead, VoiceCloneProvider.Bailian, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.Bailian);

        var receivedIncremental = false;
        string? fallbackUrl = null;
        var hasCarry = false;
        byte carry = 0;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
        {
            var root = await ParseJsonAsync(resp, ct, cts.Token);
            CheckDashScopeError(root);
            if (root["output"] is { } output)
            {
                CheckMiniMaxBaseResp(output);
                if (ExtractBailianMiniMaxAudio(output, ref receivedIncremental, ref fallbackUrl) is { Length: > 0 } raw)
                {
                    var aligned = AlignEven(raw, ref hasCarry, ref carry);
                    if (aligned.Length > 0) yield return aligned;
                }
            }
        }
        else
        {
            using var reader = new StreamReader(await ReadAsStreamAsync(resp, ct, cts.Token));
            while (await ReadLineAsync(reader, ct, cts.Token) is { } line)
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                string payload;
                if (trimmed.StartsWith("data:", StringComparison.Ordinal))
                {
                    payload = trimmed[5..].Trim();
                    if (payload.Length == 0 || payload == "[DONE]") continue;
                }
                else if (trimmed.StartsWith('{'))
                {
                    var rest = await ReadToEndAsync(reader, ct, cts.Token);
                    payload = trimmed + rest;
                }
                else
                {
                    continue;
                }

                JsonNode? obj;
                try { obj = JsonNode.Parse(payload); }
                catch { continue; }
                if (obj == null) continue;

                CheckDashScopeError(obj);
                if (obj["output"] is not { } output) continue;
                CheckMiniMaxBaseResp(output);
                if (ExtractBailianMiniMaxAudio(output, ref receivedIncremental, ref fallbackUrl) is { Length: > 0 } raw)
                {
                    var aligned = AlignEven(raw, ref hasCarry, ref carry);
                    if (aligned.Length > 0) yield return aligned;
                }
            }
        }

        if (!receivedIncremental && !string.IsNullOrWhiteSpace(fallbackUrl))
        {
            if (!Uri.TryCreate(fallbackUrl.Trim(), UriKind.Absolute, out var fallbackUri)
                || (fallbackUri.Scheme != Uri.UriSchemeHttp && fallbackUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new AiException(AiFailure.Parse);
            }
            using var getReq = new HttpRequestMessage(HttpMethod.Get, fallbackUri);
            using var wavResp = await SendAsync(getReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.Bailian, ct, cts.Token);
            EnsureHttpSuccess(wavResp, VoiceCloneProvider.Bailian);
            var wavBytes = await ReadAsByteArrayAsync(wavResp, ct, cts.Token);
            var pcm = StripWavHeader(wavBytes);
            var evenLen = pcm.Length & ~1;
            if (evenLen > 0)
                yield return evenLen == pcm.Length ? pcm : pcm[..evenLen];
        }
    }

    private static byte[]? ExtractBailianMiniMaxAudio(JsonNode output, ref bool receivedIncremental, ref string? fallbackUrl)
    {
        // DashScope MiniMax responses carry hex audio either under output.data.audio (sync/native shape)
        // or directly under output.audio (SSE chunk shape), or an OSS url when output_format=url.
        if (output["data"] is { } dataNode)
        {
            var status = dataNode["status"]?.GetValue<int>();
            var audioStr = dataNode["audio"]?.GetValue<string>()?.Trim();
            if (!string.IsNullOrEmpty(audioStr))
            {
                if (audioStr.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || audioStr.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    fallbackUrl = audioStr;
                    return null;
                }
                if (status == 2 && receivedIncremental) return null;
                var bytes = Convert.FromHexString(audioStr);
                if (bytes.Length == 0) return null;
                if (status != 2) receivedIncremental = true;
                return bytes;
            }
        }

        if (output["audio"] is JsonValue audioVal && audioVal.TryGetValue<string>(out var directAudio) && !string.IsNullOrWhiteSpace(directAudio))
        {
            var trimmed = directAudio.Trim();
            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                fallbackUrl = trimmed;
                return null;
            }
            var status = output["status"]?.GetValue<int>();
            if (status == 2 && receivedIncremental) return null;
            var bytes = Convert.FromHexString(trimmed);
            if (bytes.Length == 0) return null;
            if (status != 2) receivedIncremental = true;
            return bytes;
        }

        if (output["audio"] is JsonObject audioObj)
        {
            if (audioObj["url"]?.GetValue<string>() is { Length: > 0 } url) fallbackUrl = url;
            if (audioObj["data"]?.GetValue<string>() is { Length: > 0 } b64)
            {
                var bytes = Convert.FromBase64String(b64);
                if (bytes.Length > 0)
                {
                    receivedIncremental = true;
                    return bytes;
                }
            }
        }

        return null;
    }

    private static void CheckDashScopeError(JsonNode root)
    {
        var code = root["code"]?.ToString();
        if (string.IsNullOrWhiteSpace(code)) return;
        if (root["output"] != null) return;
        var msg = root["message"]?.ToString();
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(msg)
            ? $"百炼语音接口错误 ({code})"
            : $"百炼语音接口错误 ({code}): {msg}");
    }

    // ── MiniMax ─────────────────────────────────────────────────────────────────

    private async Task<string> EnrollMiniMaxAsync(
        string apiKey,
        string baseUrl,
        byte[] audioBytes,
        string fileName,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(EnrollTimeout);

        // Step 1: upload reference sample audio.
        JsonNode fileIdNode;
        using (var form = new MultipartFormDataContent())
        {
            AddMultipartField(form, "purpose", "voice_clone");
            AddMultipartFile(form, "file", fileName, audioBytes);

            using var uploadReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/files/upload");
            uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            uploadReq.Content = form;

            using var uploadResp = await SendAsync(uploadReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.MiniMax, ct, cts.Token);
            EnsureHttpSuccess(uploadResp, VoiceCloneProvider.MiniMax);

            var uploadRoot = await ParseJsonAsync(uploadResp, ct, cts.Token);
            CheckMiniMaxBaseResp(uploadRoot);
            fileIdNode = uploadRoot["file"]?["file_id"]?.DeepClone() ?? throw new AiException(AiFailure.Parse);
        }

        // Step 2: bind uploaded file_id to a new voice_id (starts with a letter, >= 8 chars).
        var voiceId = $"huiyi_v_{Guid.NewGuid().ToString("N")[..10]}";
        var cloneBody = new JsonObject
        {
            ["file_id"] = fileIdNode,
            ["voice_id"] = voiceId,
        };

        using var cloneReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/voice_clone");
        cloneReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        cloneReq.Content = new StringContent(cloneBody.ToJsonString(), Encoding.UTF8, "application/json");

        using var cloneResp = await SendAsync(cloneReq, HttpCompletionOption.ResponseContentRead, VoiceCloneProvider.MiniMax, ct, cts.Token);
        EnsureHttpSuccess(cloneResp, VoiceCloneProvider.MiniMax);

        var cloneRoot = await ParseJsonAsync(cloneResp, ct, cts.Token);
        CheckMiniMaxBaseResp(cloneRoot);
        return voiceId;
    }

    private async IAsyncEnumerable<byte[]> SynthesizeMiniMaxAsync(
        string apiKey,
        string baseUrl,
        string model,
        string voiceId,
        string text,
        double speed,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["text"] = text,
            ["stream"] = true,
            ["voice_setting"] = new JsonObject
            {
                ["voice_id"] = voiceId,
                ["speed"] = speed,
                ["vol"] = 1.0,
                ["pitch"] = 0,
            },
            ["audio_setting"] = new JsonObject
            {
                ["sample_rate"] = 24000,
                ["format"] = "pcm",
                ["channel"] = 1,
            },
            ["output_format"] = "hex",
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/t2a_v2");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(SynthesizeTimeout);
        using var resp = await SendAsync(req, HttpCompletionOption.ResponseHeadersRead, VoiceCloneProvider.MiniMax, ct, cts.Token);
        EnsureHttpSuccess(resp, VoiceCloneProvider.MiniMax);

        var receivedIncremental = false;
        var hasCarry = false;
        byte carry = 0;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (mediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
            && !mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
        {
            var root = await ParseJsonAsync(resp, ct, cts.Token);
            CheckMiniMaxBaseResp(root);
            if (ExtractMiniMaxAudio(root, ref receivedIncremental) is { Length: > 0 } raw)
            {
                var aligned = AlignEven(raw, ref hasCarry, ref carry);
                if (aligned.Length > 0) yield return aligned;
            }
            yield break;
        }

        using var reader = new StreamReader(await ReadAsStreamAsync(resp, ct, cts.Token));
        while (await ReadLineAsync(reader, ct, cts.Token) is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;

            string payload;
            if (trimmed.StartsWith("data:", StringComparison.Ordinal))
            {
                payload = trimmed[5..].Trim();
                if (payload.Length == 0 || payload == "[DONE]") continue;
            }
            else if (trimmed.StartsWith('{'))
            {
                var rest = await ReadToEndAsync(reader, ct, cts.Token);
                payload = trimmed + rest;
            }
            else
            {
                continue;
            }

            JsonNode? obj;
            try { obj = JsonNode.Parse(payload); }
            catch { continue; }
            if (obj == null) continue;

            CheckMiniMaxBaseResp(obj);
            if (ExtractMiniMaxAudio(obj, ref receivedIncremental) is { Length: > 0 } raw)
            {
                var aligned = AlignEven(raw, ref hasCarry, ref carry);
                if (aligned.Length > 0) yield return aligned;
            }
        }
    }

    private static byte[]? ExtractMiniMaxAudio(JsonNode obj, ref bool receivedIncremental)
    {
        var data = obj["data"];
        if (data == null) return null;
        var status = data["status"]?.GetValue<int>();
        var hex = data["audio"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(hex)) return null;

        // MiniMax streams incremental chunks with status == 1 and ends with status == 2 repeating the full audio.
        // Drop the status == 2 duplicate once any incremental chunk arrived; keep it only as a fallback.
        if (status == 2 && receivedIncremental) return null;

        var bytes = Convert.FromHexString(hex.Trim());
        if (bytes.Length == 0) return null;
        if (status != 2) receivedIncremental = true;
        return bytes;
    }

    private static void CheckMiniMaxBaseResp(JsonNode root)
    {
        var baseResp = root["base_resp"];
        if (baseResp == null) return;
        var codeNode = baseResp["status_code"];
        if (codeNode == null) return;
        var code = codeNode.GetValue<int>();
        if (code == 0) return;
        var msg = baseResp["status_msg"]?.GetValue<string>();
        throw new InvalidOperationException(string.IsNullOrWhiteSpace(msg)
            ? $"MiniMax 接口错误 ({code})"
            : $"MiniMax 接口错误 ({code}): {msg}");
    }

    // ── Shared helpers ──────────────────────────────────────────────────────────

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage req,
        HttpCompletionOption completion,
        string provider,
        CancellationToken callerCt,
        CancellationToken linkedCt)
    {
        try
        {
            return await http.SendAsync(req, completion, linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
        catch (HttpRequestException e)
        {
            Log.Debug($"voice-clone: {provider} network error {e.HttpRequestError}");
            throw new AiException(AiFailure.Network);
        }
    }

    private static void EnsureHttpSuccess(HttpResponseMessage resp, string provider)
    {
        if (resp.IsSuccessStatusCode) return;
        switch (resp.StatusCode)
        {
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                throw new AiException(AiFailure.InvalidKey);
            case HttpStatusCode.TooManyRequests:
                throw new AiException(AiFailure.RateLimited);
            default:
                Log.Debug($"voice-clone: {provider} HTTP {(int)resp.StatusCode}");
                throw new AiException(AiFailure.Http, (int)resp.StatusCode);
        }
    }

    private static async Task<JsonNode> ParseJsonAsync(HttpResponseMessage resp, CancellationToken callerCt, CancellationToken linkedCt)
    {
        var text = await ReadAsStringAsync(resp, callerCt, linkedCt);
        try
        {
            return JsonNode.Parse(text) ?? throw new AiException(AiFailure.Parse);
        }
        catch (JsonException)
        {
            throw new AiException(AiFailure.Parse);
        }
    }

    private static async Task<string> ReadAsStringAsync(HttpResponseMessage resp, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await resp.Content.ReadAsStringAsync(linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static async Task<Stream> ReadAsStreamAsync(HttpResponseMessage resp, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await resp.Content.ReadAsStreamAsync(linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static async Task<byte[]> ReadAsByteArrayAsync(HttpResponseMessage resp, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await resp.Content.ReadAsByteArrayAsync(linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static async ValueTask<int> ReadStreamAsync(Stream stream, Memory<byte> buffer, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await stream.ReadAsync(buffer, linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static async ValueTask<string?> ReadLineAsync(StreamReader reader, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await reader.ReadLineAsync(linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static async Task<string> ReadToEndAsync(StreamReader reader, CancellationToken callerCt, CancellationToken linkedCt)
    {
        try
        {
            return await reader.ReadToEndAsync(linkedCt);
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
    }

    private static byte[] AlignEven(byte[] input, ref bool hasCarry, ref byte carry)
    {
        if (input.Length == 0) return [];
        var total = input.Length + (hasCarry ? 1 : 0);
        var emitLen = total & ~1;
        if (emitLen == 0)
        {
            carry = input[0];
            hasCarry = true;
            return [];
        }
        if (!hasCarry && emitLen == input.Length) return input;

        var result = new byte[emitLen];
        var offset = 0;
        if (hasCarry)
        {
            result[0] = carry;
            offset = 1;
        }
        Buffer.BlockCopy(input, 0, result, offset, emitLen - offset);
        hasCarry = (total & 1) == 1;
        if (hasCarry) carry = input[^1];
        return result;
    }

    private static string NormalizeBaseUrl(string? value, string fallback)
    {
        var trimmed = value?.Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(trimmed)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return trimmed;
        }
        return fallback.TrimEnd('/');
    }

    private static string ExtractOrigin(string? value, string fallback)
    {
        var trimmed = value?.Trim();
        if (!string.IsNullOrEmpty(trimmed)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/');
        }
        return fallback.TrimEnd('/');
    }

    private static void AddMultipartField(MultipartFormDataContent form, string name, string value)
    {
        var content = new StringContent(value, Encoding.UTF8);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = $"\"{name}\"",
        };
        form.Add(content);
    }

    private static void AddMultipartFile(MultipartFormDataContent form, string name, string fileName, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(AudioMimeType(fileName));
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
        {
            Name = $"\"{name}\"",
            FileName = $"\"{fileName}\"",
        };
        form.Add(content);
    }

    private static string SafeAsciiFileName(string? fileName)
    {
        var raw = string.IsNullOrWhiteSpace(fileName) ? "sample.wav" : Path.GetFileName(fileName);
        var ext = Path.GetExtension(raw);
        if (string.IsNullOrEmpty(ext) || ext.Any(c => c > 127 || c == '"' || char.IsControl(c)))
            ext = ".wav";
        var stem = Path.GetFileNameWithoutExtension(raw);
        var cleanStem = new string(stem.Where(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-').ToArray());
        if (cleanStem.Length == 0) cleanStem = "sample";
        return cleanStem + ext.ToLowerInvariant();
    }

    private static string AudioMimeType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".m4a" => "audio/mp4",
            ".ogg" => "audio/ogg",
            ".flac" => "audio/flac",
            ".webm" => "audio/webm",
            _ => "audio/wav",
        };
}

/// Encodes mono floating-point audio into a standard 44-byte RIFF/WAVE PCM16 buffer.
public static class WavEncoder
{
    public static byte[] EncodePcm16Mono(ReadOnlySpan<float> samples, int sampleRate = 24000)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));

        const ushort channels = 1;
        const ushort bitsPerSample = 16;
        const ushort blockAlign = channels * (bitsPerSample / 8);
        var byteRate = sampleRate * blockAlign;
        var dataBytes = samples.Length * blockAlign;
        var wav = new byte[44 + dataBytes];
        var span = wav.AsSpan();

        // Standard 44-byte RIFF/WAVE PCM header (little-endian).
        "RIFF"u8.CopyTo(span[..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..8], (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(span[8..12]);
        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..20], 16u);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..22], 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..24], channels);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..28], (uint)sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..32], (uint)byteRate);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..34], blockAlign);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..36], bitsPerSample);
        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..44], (uint)dataBytes);

        for (var i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            var clamped = float.IsNaN(s) ? 0f : Math.Clamp(s, -1f, 1f);
            short pcm = clamped >= 1f
                ? short.MaxValue
                : clamped <= -1f
                    ? short.MinValue
                    : (short)Math.Clamp((int)MathF.Round(clamped >= 0f ? clamped * 32767f : clamped * 32768f), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], pcm);
        }

        return wav;
    }
}
