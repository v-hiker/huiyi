using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HuiYi.Localization;

namespace HuiYi;

/// Platform-provided secret store for AI API keys.
public interface IKeyStore
{
    string? Read(string providerId);
    bool Save(string providerId, string key);
    void Remove(string providerId);
}

/// API keys, one per AI service, delegated to the platform's <see cref="Backend"/> (DPAPI on
/// Windows). Never in settings, logs or exports.
public static class AIKey
{
    private static readonly Dictionary<string, string?> Cache = new();
    private static IKeyStore? backend;

    /// Active key storage backend; assigning it clears the in-memory cache so keys never leak across backends.
    public static IKeyStore? Backend
    {
        get { lock (Cache) return backend; }
        set
        {
            lock (Cache)
            {
                backend = value;
                Cache.Clear();
            }
        }
    }

    public static string? Read(string providerId)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(providerId, out var hit)) return hit;
            string? key = null;
            if (backend is { } store)
            {
                try
                {
                    key = store.Read(providerId)?.Trim();
                    if (string.IsNullOrEmpty(key)) key = null;
                }
                catch
                {
                    Log.Debug("ai key: could not read a key");
                }
            }
            Cache[providerId] = key;
            return key;
        }
    }

    public static bool Save(string providerId, string key)
    {
        lock (Cache)
        {
            if (backend is not { } store) return false;
            try
            {
                if (!store.Save(providerId, key)) return false;
                Cache[providerId] = key;
                return true;
            }
            catch
            {
                Log.Debug("ai key: save failed");
                return false;
            }
        }
    }

    public static void Remove(string providerId)
    {
        lock (Cache)
        {
            if (backend is { } store)
            {
                try { store.Remove(providerId); } catch { }
            }
            Cache[providerId] = null;
        }
    }

    /// "sk-…3f9a" for display.
    public static string Masked(string key) => key.Length <= 8 ? "••••" : key[..3] + new string('•', 12) + key[^4..];
}

public enum AiFailure { NoKey, InvalidKey, Forbidden, RateLimited, Hijacked, Timeout, Http, Network, Parse }

public sealed class AiException(AiFailure failure, int code = 0, string? detail = null)
    : Exception($"ai: {failure}{(code > 0 ? $" {code}" : "")}")
{
    public AiFailure Failure { get; } = failure;
    internal bool OutputTruncated { get; init; }
    public int StatusCode { get; } = code;
    /// Short error message extracted from the provider's JSON error payload (for UI display; never logged).
    public string? Detail { get; } = detail;
}

/// The AI service in use (see `AiProvider`): any OpenAI-compatible chat completions API. Related clients share
/// one start gate in priority order (speak-back, translation, notes),
/// spaced as the platform needs (Ling allows ~2 a second). Deep thinking is turned off where the
/// platform has it, and the content goes in the system message with a fixed user instruction, which
/// keeps models translating and summarising instead of answering what was said.
public sealed class AiClient
{
    public enum Priority { Speak = 0, Translate = 1, Notes = 2 }
    public enum KeyState { None, Unchecked, Checking, Ok, Invalid, Unreachable }

    private static readonly string[] HijackPrefixes = ["根据现有检索证据", "暂未找到足够可靠的信息", "根据检索"];
    /// Default User-Agent sent on every AI HTTP request so gateways/WAFs that block empty UA accept HuiYi.
    public static string DefaultUserAgent { get; } = BuildDefaultUserAgent();
    private static readonly HttpClient SharedHttp = CreateDefaultHttpClient();
    private readonly HttpClient http;
    private readonly StartGate startGate;
    private readonly object checkGate = new();
    private int checkVersion;

    internal static HttpClient CreateDefaultHttpClient(HttpMessageHandler? handler = null)
    {
        var client = handler != null
            ? new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan }
            : new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(DefaultUserAgent);
        return client;
    }

    private static string BuildDefaultUserAgent()
    {
        var entry = Assembly.GetEntryAssembly()?.GetName();
        if (entry?.Name?.StartsWith("HuiYi", StringComparison.OrdinalIgnoreCase) == true && entry.Version is { } v
            && (v.Major > 0 || v.Minor > 0 || v.Build > 0))
        {
            return v.Build >= 0 ? $"HuiYi/{v.Major}.{v.Minor}.{v.Build}" : $"HuiYi/{v.Major}.{v.Minor}";
        }
        return "HuiYi/1.0";
    }

    /// The service in use, from settings; nil when none is set up.
    public Func<AiProvider?> Provider = () => null;
    /// Current app settings, used by voice cloning to resolve provider, model, voice_id and fallback AI credentials.
    public Func<AppSettings?> Settings = () => null;
    private VoiceCloneClient? voiceClone;
    internal VoiceCloneClient VoiceClone
    {
        get => voiceClone ??= new VoiceCloneClient(http);
        set => voiceClone = value;
    }

    public KeyState State { get; private set; } = KeyState.Unchecked;
    public double CheckSeconds { get; private set; }
    public string? CheckError { get; private set; }
    public DateTime? RateLimitedAt { get; private set; }
    public event Action? Changed;

    public AiProvider? Current => Provider() is { } p && p.BaseUrl.Length > 0 && p.Model.Length > 0 ? p : null;
    public string? Key => Current is { } p ? AIKey.Read(p.Id) : null;
    /// A service is set up and can be called (Ollama needs no key).
    public bool HasKey => Current is { } p && (p.Info.KeyOptional || AIKey.Read(p.Id) != null);
    public bool Usable => HasKey && State != KeyState.Invalid;
    public bool HasMingVoices => Current?.Info.HasMingVoices == true && Usable;
    /// True when cloud voice cloning ("我的声音") is enabled, has an enrolled voice_id, and resolves credentials.
    public bool CanUseVoiceClone
    {
        get
        {
            var settings = Settings();
            var vc = settings?.VoiceClone;
            if (vc is not { Enabled: true }) return false;
            var info = VoiceCloneProvider.Find(vc.Provider);
            return !string.IsNullOrWhiteSpace(vc.VoiceIdFor(info.Id))
                && VoiceCloneClient.ResolveCredentials(settings, info.Id) != null;
        }
    }
    /// "DeepSeek · deepseek-chat", for the UI.
    public string Describe => Current is { } p ? $"{p.Name} · {p.Model}" : "未设置";

    public AiClient() : this(null) { }

    internal AiClient(HttpClient? httpClient) : this(httpClient, new StartGate()) { }

    private AiClient(HttpClient? httpClient, StartGate startGate)
    {
        http = httpClient ?? SharedHttp;
        this.startGate = startGate;
        Refresh();
    }

    /// Share request scheduling, but keep the service and its validation status separate.
    public AiClient CreateSibling(Func<AiProvider?> provider)
    {
        var sibling = new AiClient(http, startGate) { Provider = provider };
        sibling.Refresh();
        return sibling;
    }

    /// The service or its key changed: start over from "not checked".
    public void Refresh()
    {
        lock (checkGate)
        {
            checkVersion++;
            State = !HasKey ? KeyState.None : KeyState.Unchecked;
            CheckError = null;
            CheckSeconds = 0;
        }
        Changed?.Invoke();
    }

    private void SetState(KeyState state, int version, string? error = null, double seconds = 0)
    {
        lock (checkGate)
        {
            if (version != checkVersion) return;
            State = state;
            CheckError = error;
            CheckSeconds = seconds;
        }
        Changed?.Invoke();
    }

    /// Checks the service with the cheapest possible request to its model.
    public async Task Check()
    {
        int version;
        AiProvider? p;
        lock (checkGate)
        {
            version = ++checkVersion;
            p = HasKey ? Current : null;
        }
        if (p == null) { SetState(KeyState.None, version); return; }
        SetState(KeyState.Checking, version);
        var started = DateTime.Now;
        var body = Body(p, new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "hi" }));
        await Acquire(Priority.Notes, p.Info.Spacing, default);
        try
        {
            if (version != Volatile.Read(ref checkVersion)) return;
            await Post(p, "chat/completions", body, TimeSpan.FromSeconds(20), stateVersion: version);
            SetState(KeyState.Ok, version, seconds: (DateTime.Now - started).TotalSeconds);
        }
        catch (AiException e) when (e.Failure == AiFailure.InvalidKey) { SetState(KeyState.Invalid, version); }
        catch (AiException e) when (e.Failure == AiFailure.Forbidden)
        {
            SetState(KeyState.Unreachable, version, FormatForbiddenError(e.Detail));
        }
        catch (AiException e) when (e.Failure == AiFailure.RateLimited) { SetState(KeyState.Ok, version); }
        catch (AiException e) when (e.Failure == AiFailure.Http)
        {
            // Often a wrong model name (404/400): keep the hint and append the server message when present.
            var status = e.StatusCode > 0 ? e.StatusCode.ToString() : e.Message[4..];
            var msg = e.Message.Contains("404") || e.Message.Contains("400")
                ? string.IsNullOrWhiteSpace(e.Detail)
                    ? "模型名可能不对，请检查或获取模型列表"
                    : $"模型名可能不对，请检查或获取模型列表（{status}：{e.Detail}）"
                : string.IsNullOrWhiteSpace(e.Detail)
                    ? $"服务返回错误（{status}）"
                    : $"服务返回错误（{status}）：{e.Detail}";
            SetState(KeyState.Unreachable, version, msg);
        }
        catch
        {
            SetState(KeyState.Unreachable, version, "连不上这个服务，请检查 Base URL、网络或代理");
        }
        finally { Release(); }
        Log.Debug($"ai: check {p.Preset} → {State}");
    }

    public static string FormatForbiddenError(string? detail) =>
        string.IsNullOrWhiteSpace(detail)
            ? L.T("服务拒绝访问（403），可能是客户端限制、地区或额度问题")
            : L.F("服务拒绝访问（403）：{0}", detail);

    /// Extracts a concise single-line message from common OpenAI / New API JSON error payloads.
    internal static string? ExtractErrorMessage(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            var root = JsonNode.Parse(body);
            string? raw = null;
            if (root is JsonObject obj)
            {
                if (obj["error"] is JsonObject errObj)
                    raw = TryReadString(errObj["message"]) ?? TryReadString(errObj["msg"]);
                raw ??= TryReadString(obj["error"])
                    ?? TryReadString(obj["message"])
                    ?? TryReadString(obj["msg"])
                    ?? TryReadString(obj["detail"]);
            }
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var compact = string.Join(" ", raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (compact.Length == 0) return null;
            return compact.Length > 140 ? compact[..140] + "…" : compact;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryReadString(JsonNode? node) =>
        node is JsonValue val && val.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    private static async Task<string?> TryReadErrorDetailAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            return ExtractErrorMessage(await resp.Content.ReadAsStringAsync(ct));
        }
        catch
        {
            return null;
        }
    }

    /// The models the service offers (GET /models), for picking one.
    public static Task<List<string>> ListModels(AiProvider p) => ListModels(p, SharedHttp);

    internal static async Task<List<string>> ListModels(AiProvider p, HttpClient httpClient)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseOf(p), "models"));
        if (AIKey.Read(p.Id) is { } key) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        ApplyCustomHeaders(req, p);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var resp = await httpClient.SendAsync(req, cts.Token);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new AiException(AiFailure.InvalidKey, 401);
        if (resp.StatusCode == HttpStatusCode.Forbidden)
            throw new AiException(AiFailure.Forbidden, 403, await TryReadErrorDetailAsync(resp, cts.Token));
        if (!resp.IsSuccessStatusCode) throw new AiException(AiFailure.Http, (int)resp.StatusCode);
        var root = JsonNode.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
        var list = (root?["data"] as JsonArray ?? root?["models"] as JsonArray ?? [])
            .Select(m => m?["id"]?.GetValue<string>() ?? m?["name"]?.GetValue<string>())
            .Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).Distinct().ToList();
        // Chat models first: leave out what is plainly for images, video, speech or embeddings.
        string[] other = ["image", "video", "embed", "rerank", "tts", "asr", "whisper", "dall-e", "seedream", "seedance", "speech",
            "audio", "vision-exp", "ocr", "bge", "kling", "happyhorse", "vidu", "tripo", "wan2", "wan3", "easydoc", "-custom",
            ":batch", "-batch", "moderation"];
        return list.Where(id => !other.Any(o => id.Contains(o, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static Uri BaseOf(AiProvider p) => new(p.Info.NormalizeBaseUrl(p.BaseUrl) + "/");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ModelsWithoutTemperature = new(StringComparer.OrdinalIgnoreCase);

    private static string ModelKey(AiProvider p) => $"{p.BaseUrl.Trim().TrimEnd('/')}|{p.Model.Trim()}";

    private static bool IsUnsupportedTemperatureError(AiException e) =>
        e.Failure == AiFailure.Http && e.StatusCode == 400 && !string.IsNullOrWhiteSpace(e.Detail)
        && e.Detail.Contains("temperature", StringComparison.OrdinalIgnoreCase)
        && (e.Detail.Contains("unsupported", StringComparison.OrdinalIgnoreCase)
            || e.Detail.Contains("not support", StringComparison.OrdinalIgnoreCase)
            || e.Detail.Contains("does not support", StringComparison.OrdinalIgnoreCase)
            || e.Detail.Contains("only the default", StringComparison.OrdinalIgnoreCase));

    private static void ApplyCustomHeaders(HttpRequestMessage req, AiProvider p)
    {
        foreach (var (name, value) in AiProvider.ParseHeaders(p.CustomHeaders))
        {
            req.Headers.Remove(name);
            req.Headers.TryAddWithoutValidation(name, value);
        }
    }

    private static JsonObject Body(AiProvider p, JsonArray messages, bool json = false, double temperature = 0.2)
    {
        // Never send max_tokens globally: reasoning/thinking models consume tokens before content and
        // any cap silently truncates JSON or translation replies. Always apply the platform's thinking-off switch.
        var body = new JsonObject
        {
            ["model"] = p.Model,
            ["messages"] = messages,
            ["stream"] = false,
        };
        if (!ModelsWithoutTemperature.ContainsKey(ModelKey(p)))
            body["temperature"] = temperature;
        // Only the parameters this platform knows: others reject what they don't.
        if (p.Info.Extras?.Invoke() is { } extras)
            foreach (var (k, v) in extras) body[k] = v?.DeepClone();
        if (json) body["response_format"] = new JsonObject { ["type"] = "json_object" };
        return body;
    }

    /// One chat completion. `content` goes in the system message, `instruction` is the fixed user
    /// message. Notes retry 429s with backoff; translation and speak-back fail fast so the caller can
    /// fall back to another translator.
    /// `temperature`: 0 for a judgement that should not change from one call to the next.
    /// `maxTokens` is kept only for source compatibility and is never sent in the request payload.
    public async Task<string> Chat(string content, string instruction, Priority priority, bool json = false,
        int? maxTokens = null, TimeSpan? timeout = null, CancellationToken ct = default, double temperature = 0.2)
    {
        if (Current is not { } p || !HasKey) throw new AiException(AiFailure.NoKey);
        if (State == KeyState.Invalid) throw new AiException(AiFailure.InvalidKey);
        var body = Body(p, new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = content },
            new JsonObject { ["role"] = "user", ["content"] = instruction }), json, temperature);
        var version = Volatile.Read(ref checkVersion);
        var attempts = priority == Priority.Notes ? 4 : 1;
        var delay = 1.0;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var queued = DateTime.Now;
            await Acquire(priority, p.Info.Spacing, ct);
            var started = DateTime.Now;
            if (started - queued > TimeSpan.FromSeconds(5))
                Log.Debug($"ai: {priority} waited {(started - queued).TotalSeconds:F0} s for a free slot ({Queued} still queued)");
            try
            {
                var root = await Post(p, "chat/completions", body, timeout ?? TimeSpan.FromSeconds(30), ct, version);
                var choice = root["choices"]?[0];
                var text = choice?["message"]?["content"]?.GetValue<string>() ?? throw new AiException(AiFailure.Parse);
                var finish = choice?["finish_reason"]?.GetValue<string>();
                var trimmed = StripThinking(text).Trim();
                // JSON cut off at the token limit: whatever is missing cannot be mended, only asked for again.
                if (json && finish == "length")
                {
                    Log.Debug($"ai: {priority} JSON reply cut off at {(maxTokens is { } m ? m + " tokens" : "the platform's limit")} ({trimmed.Length} chars)");
                    throw new AiException(AiFailure.Parse) { OutputTruncated = true };
                }
                if (p.Info.ChecksHijack && (finish == null || HijackPrefixes.Any(trimmed.StartsWith)))
                {
                    Log.Debug($"ai: {priority} search-style reply dropped");
                    throw new AiException(AiFailure.Hijacked);
                }
                Log.Debug($"ai: {p.Preset} {priority} ok {(int)(DateTime.Now - started).TotalMilliseconds} ms");
                RateLimitedAt = null;
                return trimmed;
            }
            catch (AiException e) when (e.Failure == AiFailure.RateLimited && attempt < attempts)
            {
                var wait = delay + Random.Shared.NextDouble() * 0.5;
                Log.Debug($"ai: {priority} 429, retry in {wait:F1} s");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                delay *= 2;
            }
            catch (AiException e) when (e.Failure == AiFailure.RateLimited)
            {
                RateLimitedAt = DateTime.Now;
                throw;
            }
            finally { Release(); }
        }
        throw new AiException(AiFailure.RateLimited);
    }

    /// Multimodal image understanding through the active OpenAI-compatible AI provider (strictly omitting max_tokens
    /// and respecting platform thinking-off switches). Returns null gracefully when the active model is text-only.
    public async Task<string?> DescribeImageAsync(byte[] imageBytes, string mimeType = "image/png",
        string? instruction = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (Current is not { } p || !HasKey || State == KeyState.Invalid || imageBytes == null || imageBytes.Length == 0)
            return null;

        var dataUrl = $"data:{mimeType};base64,{Convert.ToBase64String(imageBytes)}";
        var prompt = string.IsNullOrWhiteSpace(instruction)
            ? "这是会议中的屏幕截图（可能是 PPT、流程图、数据表或白板）。请用简洁的中文提炼图中的核心标题、关键数据、架构要点或结论（不超过 120 字，不要寒暄）。"
            : instruction;

        var userContent = new JsonArray(
            new JsonObject { ["type"] = "text", ["text"] = prompt },
            new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = dataUrl },
            });
        var body = Body(p, new JsonArray(
            new JsonObject { ["role"] = "system", ["content"] = "You extract concise factual information from meeting screen captures." },
            new JsonObject { ["role"] = "user", ["content"] = userContent }), json: false, temperature: 0.1);

        var version = Volatile.Read(ref checkVersion);
        await Acquire(Priority.Notes, p.Info.Spacing, ct);
        try
        {
            var root = await Post(p, "chat/completions", body, timeout ?? TimeSpan.FromSeconds(35), ct, version);
            var text = root["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(text)) return null;
            var cleaned = StripThinking(text).Trim();
            return cleaned.Length == 0 ? null : cleaned;
        }
        catch (Exception ex)
        {
            // Text-only models return 400/422 for image_url blocks: fail softly without logging image data.
            Log.Debug($"ai: vision unavailable ({ex.GetType().Name})");
            return null;
        }
        finally
        {
            Release();
        }
    }

    /// Reasoning models that can't be told to skip thinking put it in <think>…</think>: drop it.
    internal static string StripThinking(string text)
    {
        var end = text.IndexOf("</think>", StringComparison.Ordinal);
        return text.TrimStart().StartsWith("<think>", StringComparison.Ordinal) && end >= 0 ? text[(end + 8)..] : text;
    }

    /// Ming's voice for `text` (Ant Ling only) as raw 24 kHz mono 16-bit PCM chunks, streamed.
    /// `language` is Ming's `language_id`, needed for Japanese, Korean, German, French and Spanish.
    public async IAsyncEnumerable<byte[]> Speech(string text, string voice, string? language,
        double speed = 1.0,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (Current is not { Info.HasMingVoices: true } p || AIKey.Read(p.Id) is not { } key) throw new AiException(AiFailure.NoKey);
        var version = Volatile.Read(ref checkVersion);
        await Acquire(Priority.Speak, p.Info.Spacing, ct);
        try
        {
        var clampedSpeed = Math.Round(Math.Clamp(speed, 0.5, 2.0), 2);
        var body = new JsonObject
        {
            ["model"] = "Ming-3.0-tts-0.5B", ["input"] = text, ["voice"] = voice,
            ["response_format"] = "pcm", ["sample_rate"] = 24000, ["stream"] = true, ["stream_format"] = "sse",
        };
        if (Math.Abs(clampedSpeed - 1.0) > 0.01) body["speed"] = clampedSpeed;
        if (language != null) body["language_id"] = language;
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseOf(p), "audio/speech"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        ApplyCustomHeaders(req, p);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        switch (resp.StatusCode)
        {
            case HttpStatusCode.OK: break;
            case HttpStatusCode.Unauthorized:
                SetState(KeyState.Invalid, version);
                throw new AiException(AiFailure.InvalidKey, 401);
            case HttpStatusCode.Forbidden:
                Log.Debug("ai: speech HTTP 403");
                throw new AiException(AiFailure.Forbidden, 403, await TryReadErrorDetailAsync(resp, cts.Token));
            case HttpStatusCode.TooManyRequests: throw new AiException(AiFailure.RateLimited);
            default: throw new AiException(AiFailure.Http, (int)resp.StatusCode);
        }
        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(cts.Token));
        while (await reader.ReadLineAsync(cts.Token) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            JsonNode? obj;
            try { obj = JsonNode.Parse(line[5..]); } catch { continue; }
            if (obj?["type"]?.GetValue<string>() == "speech.audio.done") break;
            if (obj?["audio"]?.GetValue<string>() is { } b64) yield return Convert.FromBase64String(b64);
        }
        }
        finally { Release(); }
    }

    /// Uploads a reference voice sample to enroll a cloned voice through the start gate and returns its voice_id / URI.
    public async Task<string> EnrollVoiceAsync(
        string provider,
        byte[] audioBytes,
        string fileName,
        string? sampleText,
        CancellationToken ct = default)
    {
        var settings = Settings();
        var info = VoiceCloneProvider.Find(provider);
        var creds = VoiceCloneClient.ResolveCredentials(settings, info.Id) ?? throw new AiException(AiFailure.NoKey);
        var model = settings?.VoiceClone.ModelFor(info.Id) ?? info.Models[0];
        await Acquire(Priority.Speak, ProviderPreset.Find(info.Id).Spacing, ct);
        try
        {
            return await VoiceClone.EnrollAsync(info.Id, creds.Key, creds.BaseUrl, model, audioBytes, fileName, sampleText, ct);
        }
        finally { Release(); }
    }

    /// Streams cloned speech for `text` as raw 24 kHz mono 16-bit PCM chunks through the start gate.
    /// Set `requireEnabled = false` when previewing an enrolled voice before enabling global cloned-voice playback.
    public async IAsyncEnumerable<byte[]> CloneSpeech(
        string text,
        string language,
        bool requireEnabled = true,
        double speed = 1.0,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var settings = Settings();
        var vc = settings?.VoiceClone;
        if (vc == null || (requireEnabled && !vc.Enabled)) throw new AiException(AiFailure.NoKey);
        var info = VoiceCloneProvider.Find(vc.Provider);
        var voiceId = vc.VoiceIdFor(info.Id);
        if (string.IsNullOrWhiteSpace(voiceId)) throw new AiException(AiFailure.NoKey);
        var creds = VoiceCloneClient.ResolveCredentials(settings, info.Id) ?? throw new AiException(AiFailure.NoKey);
        var model = vc.ModelFor(info.Id);
        await Acquire(Priority.Speak, ProviderPreset.Find(info.Id).Spacing, ct);
        try
        {
            await foreach (var chunk in VoiceClone.SynthesizeAsync(info.Id, creds.Key, creds.BaseUrl, model, voiceId, text, language, speed, ct))
            {
                yield return chunk;
            }
        }
        finally { Release(); }
    }

    private async Task<JsonNode> Post(AiProvider p, string path, JsonObject body, TimeSpan timeout, CancellationToken ct = default, int? stateVersion = null)
    {
        try
        {
            return await PostOnce(p, path, body, timeout, ct, stateVersion);
        }
        catch (AiException e) when (body.ContainsKey("temperature") && IsUnsupportedTemperatureError(e))
        {
            ModelsWithoutTemperature.TryAdd(ModelKey(p), 0);
            var retryBody = body.DeepClone().AsObject();
            retryBody.Remove("temperature");
            Log.Debug($"ai: {p.Preset} retrying without temperature");
            return await PostOnce(p, path, retryBody, timeout, ct, stateVersion);
        }
    }

    private async Task<JsonNode> PostOnce(AiProvider p, string path, JsonObject body, TimeSpan timeout, CancellationToken ct = default, int? stateVersion = null)
    {
        var version = stateVersion ?? Volatile.Read(ref checkVersion);
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(BaseOf(p), path));
        if (AIKey.Read(p.Id) is { } key) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        ApplyCustomHeaders(req, p);
        req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiException(AiFailure.Timeout);
        }
        catch (HttpRequestException e)
        {
            Log.Debug($"ai: network error {e.HttpRequestError}");
            throw new AiException(AiFailure.Network);
        }
        using (resp)
        {
            switch (resp.StatusCode)
            {
                case HttpStatusCode.OK: break;
                case HttpStatusCode.Unauthorized:
                    if (State != KeyState.Invalid && ReferenceEquals(p, Current)) SetState(KeyState.Invalid, version);
                    throw new AiException(AiFailure.InvalidKey, 401);
                case HttpStatusCode.Forbidden:
                    Log.Debug("ai: HTTP 403");
                    throw new AiException(AiFailure.Forbidden, 403, await TryReadErrorDetailAsync(resp, cts.Token));
                case HttpStatusCode.TooManyRequests:
                    throw new AiException(AiFailure.RateLimited);
                default:
                    Log.Debug($"ai: HTTP {(int)resp.StatusCode}");
                    throw new AiException(AiFailure.Http, (int)resp.StatusCode, await TryReadErrorDetailAsync(resp, cts.Token));
            }
            var text = await resp.Content.ReadAsStringAsync(ct);
            try { return JsonNode.Parse(text) ?? throw new AiException(AiFailure.Parse); }
            catch (JsonException) { throw new AiException(AiFailure.Parse); }
        }
    }

    // Start gate: request starts spaced as the platform allows, at most MaxInFlight out at once, the
    // most urgent waiting one first. A local model answers one request at a time: sent everything at
    // once it queues them itself, out of our sight, and the ones at the back time out.
    public const int MaxInFlight = 3;
    public int Queued => startGate.Queued;
    private Task Acquire(Priority priority, double spacing, CancellationToken ct) => startGate.Acquire(priority, spacing, ct);
    private void Release() => startGate.Release();

    private sealed class StartGate
    {
        private readonly object gate = new();
        private DateTime lastStart = DateTime.MinValue;
        private readonly List<(Priority P, long Seq, TimeSpan Spacing, TaskCompletionSource Tcs)> waiting = [];
        private long seq;
        private bool pumping;
        private int inFlight;
        private TimeSpan lastSpacing;

        /// Requests waiting for a free slot.
        public int Queued
        {
            get { lock (gate) return waiting.Count; }
        }

        public Task Acquire(Priority p, double seconds, CancellationToken ct)
        {
            lock (gate)
            {
                var spacing = TimeSpan.FromSeconds(seconds);
                if (waiting.Count == 0 && HasRoom(p) && DelayFor(spacing) <= TimeSpan.Zero)
                {
                    lastStart = DateTime.Now;
                    lastSpacing = spacing;
                    inFlight++;
                    return Task.CompletedTask;
                }
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var entry = (p, ++seq, spacing, tcs);
                waiting.Add(entry);
                Pump();
                // Given up while waiting: leave the queue (a slot handed to it meanwhile goes back).
                ct.Register(() =>
                {
                    lock (gate)
                    {
                        if (waiting.Remove(entry)) tcs.TrySetCanceled(ct);
                    }
                });
                return tcs.Task;
            }
        }

        /// Speak-back (someone waiting to talk) gets one slot more than the rest, so it never waits
        /// behind a notes update that can take a minute and a half.
        private bool HasRoom(Priority p) => inFlight < MaxInFlight + (p == Priority.Speak ? 1 : 0);

        private (Priority P, long Seq, TimeSpan Spacing, TaskCompletionSource Tcs) Next() =>
            waiting.OrderBy(w => w.P).ThenBy(w => w.Seq).First();

        private TimeSpan DelayFor(TimeSpan spacing) =>
            (spacing > lastSpacing ? spacing : lastSpacing) - (DateTime.Now - lastStart);

        /// A request is done (answered, failed or given up): its slot goes to the next one waiting.
        public void Release()
        {
            lock (gate)
            {
                inFlight = Math.Max(0, inFlight - 1);
                Pump();
            }
        }

        private void Pump()
        {
            if (pumping || waiting.Count == 0 || !HasRoom(Next().P)) return;
            pumping = true;
            var wait = DelayFor(Next().Spacing);
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            _ = Task.Delay(wait).ContinueWith(_ =>
            {
                lock (gate)
                {
                    pumping = false;
                    if (waiting.Count == 0 || !HasRoom(Next().P)) return;
                    var next = Next();
                    // A higher-priority request may have arrived with a longer platform interval.
                    if (DelayFor(next.Spacing) > TimeSpan.Zero)
                    {
                        Pump();
                        return;
                    }
                    waiting.Remove(next);
                    lastStart = DateTime.Now;
                    lastSpacing = next.Spacing;
                    inFlight++;
                    next.Tcs.TrySetResult();
                    Pump();
                }
            });
        }
    }
}
