using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuiYi.Speech;

public enum SonioxFileStage { Preparing, Uploading, Queued, Processing, Organizing }

public readonly record struct SonioxFileProgress(SonioxFileStage Stage, TimeSpan Elapsed = default);

public enum SonioxFileFailure { DurationLimit, NoText, Configuration, Unauthorized, Throttled, Network, CreateUncertain, Service, Refused, JobMissing, JobTimeout }

// The boundary never forwards provider bodies, transport exceptions, upload paths or credentials.
public sealed class SonioxFileException(SonioxFileFailure failure, int? status = null) : Exception(failure.ToString())
{
    public SonioxFileFailure Failure { get; } = failure;
    public int? Status { get; } = status;
    public bool RemoteCleanupCompleted { get; internal set; }
}

internal sealed record SonioxFileToken(
    [property: JsonPropertyName("text")] string? Text,
    [property: JsonPropertyName("start_ms")] int? StartMs,
    [property: JsonPropertyName("end_ms")] int? EndMs,
    [property: JsonPropertyName("speaker")] string? Speaker,
    [property: JsonPropertyName("language")] string? Language,
    [property: JsonPropertyName("translation_status")] string? TranslationStatus);

/// Upload can be retried once; the paid job is created at most once.
public sealed class SonioxAsyncClient
{
    public const string Model = "stt-async-v6";
    public const int MaximumSeconds = 300 * 60;
    public const string Destination = "https://api.soniox.com/v1";
    private static readonly SocketsHttpHandler SharedHandler = new() { AllowAutoRedirect = false };
    internal static bool SharedHttpFollowsRedirects => SharedHandler.AllowAutoRedirect;
    private static readonly HttpClient SharedHttp = new(SharedHandler)
        { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan JobTimeout = TimeSpan.FromHours(3);
    private static readonly TimeSpan RetryBudget = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DeleteTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private readonly HttpClient http;
    private readonly Func<TimeSpan, CancellationToken, Task> wait;
    private readonly string key;
    private readonly TimeProvider clock;
    private readonly Action<string> log;

    public SonioxAsyncClient(string key) : this(key, SharedHttp, null) { }

    internal SonioxAsyncClient(string key, HttpClient http, Func<TimeSpan, CancellationToken, Task>? wait,
        TimeProvider? clock = null, Action<string>? log = null)
    {
        this.key = key;
        this.http = http;
        this.clock = clock ?? TimeProvider.System;
        this.wait = wait ?? ((delay, token) => Task.Delay(delay, this.clock, token));
        this.log = log ?? Log.Debug;
    }

    internal async Task<IReadOnlyList<SonioxFileToken>> RecognizeAsync(Func<Stream> openAudio, long audioBytes, double seconds, string? language,
        SpeechVocabulary? vocabulary, IProgress<SonioxFileProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CheckDuration(seconds);
        if (string.IsNullOrWhiteSpace(key) || key.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new SonioxFileException(SonioxFileFailure.Configuration);
        string? file = null, job = null;
        SonioxFileException? timeout = null;
        try
        {
            progress?.Report(new(SonioxFileStage.Uploading));
            file = await Upload(openAudio, audioBytes, token).ConfigureAwait(false);

            var hints = (language ?? "").Split(',').Select(CloudSpeechRecognizer.LanguageHint)
                .OfType<string>().Distinct().ToArray();
            var context = vocabulary == null ? null : SonioxContext.Build(vocabulary.Terms);
            Job created;
            try
            {
                // Cancellation is honored before sending. A bounded in-flight create is allowed to finish
                // so a returned ID can still be deleted if the user cancels while Soniox creates the job.
                token.ThrowIfCancellationRequested();
                created = await Read<Job>(HttpMethod.Post, "/transcriptions",
                    JsonContent.Create(new CreateRequest(file, hints.Length == 0 ? null : hints, context)),
                    RequestTimeout, CancellationToken.None).ConfigureAwait(false);
                job = RequireId(created.Id);
            }
            catch (RequestFailure e) when (e.Status is null or 408 or >= 500)
            {
                throw new SonioxFileException(SonioxFileFailure.CreateUncertain, e.Status);
            }

            return await WaitForJob(job, created.Status, progress, token).ConfigureAwait(false);
        }
        catch (RequestFailure e)
        {
            throw new SonioxFileException(e.Status switch
            {
                401 or 403 => SonioxFileFailure.Unauthorized,
                429 => SonioxFileFailure.Throttled,
                null when e.Transport => SonioxFileFailure.Network,
                >= 300 and < 500 and not 408 => SonioxFileFailure.Refused,
                _ => SonioxFileFailure.Service,
            }, e.Status);
        }
        catch (SonioxFileException e) when (e.Failure == SonioxFileFailure.JobTimeout)
        {
            timeout = e;
            throw;
        }
        finally
        {
            // Use a fresh deadline even on cancellation. Soniox may reject deletion of a job still processing;
            // deleting the uploaded file is a separate operation and must still be attempted.
            var jobDeleted = job != null && await Delete("/transcriptions/" + Uri.EscapeDataString(job), "transcription").ConfigureAwait(false);
            var fileDeleted = file != null && await Delete("/files/" + Uri.EscapeDataString(file), "file").ConfigureAwait(false);
            if (timeout != null) timeout.RemoteCleanupCompleted = jobDeleted && fileDeleted;
        }
    }

    internal static void CheckDuration(double seconds)
    {
        if (seconds > MaximumSeconds) throw new SonioxFileException(SonioxFileFailure.DurationLimit);
    }

    private static string RequireId(string? id) => string.IsNullOrWhiteSpace(id) || id is "." or ".."
        ? throw new RequestFailure() : id;

    internal static TimeSpan UploadTimeout(long bytes) => TimeSpan.FromSeconds(Math.Max(600, bytes / 250_000d));

    private async Task<string> Upload(Func<Stream> openAudio, long bytes, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            using var content = new MultipartFormDataContent();
            var audio = new StreamContent(openAudio());
            audio.Headers.ContentType = new("audio/wav");
            content.Add(audio, "file", "audio.wav");
            try
            {
                var uploaded = await Read<RemoteFile>(HttpMethod.Post, "/files", content, UploadTimeout(bytes), token).ConfigureAwait(false);
                return RequireId(uploaded.Id);
            }
            catch (RequestFailure e) when (attempt == 0 && e.Transport)
            {
                // The upload itself is not billed. A lost upload response may leave an unknown file;
                // at this point no transcription has been created and no repeat charge is possible.
                await wait(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
        }
    }

    private async Task<IReadOnlyList<SonioxFileToken>> WaitForJob(string job, string? status,
        IProgress<SonioxFileProgress>? progress, CancellationToken userToken)
    {
        using var limit = new CancellationTokenSource(JobTimeout, clock);
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(userToken, limit.Token);
        var token = combined.Token;
        var started = clock.GetTimestamp();
        var path = "/transcriptions/" + Uri.EscapeDataString(job);
        SonioxFileStage stage = SonioxFileStage.Queued;
        void Report() => progress?.Report(new(stage, clock.GetElapsedTime(started)));

        async Task<T> ReadExisting<T>(string route) where T : class
        {
            // Each successful read starts a fresh error streak, including the first transcript read.
            var budget = RetryBudget;
            var consecutive500 = 0;
            var delay = TimeSpan.FromSeconds(2);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (clock.GetElapsedTime(started) >= JobTimeout) throw new SonioxFileException(SonioxFileFailure.JobTimeout);
                try { return await Read<T>(HttpMethod.Get, route, null, RequestTimeout, token).ConfigureAwait(false); }
                catch (RequestFailure e) when (e.Status is 404 or 409)
                { throw new SonioxFileException(SonioxFileFailure.JobMissing, e.Status); }
                catch (RequestFailure e) when (e.Transport || e.Status is 408 or 429 or >= 500)
                {
                    consecutive500 = e.Status == 500 ? consecutive500 + 1 : 0;
                    if (consecutive500 >= 5) throw;
                    // Count our backoff, not time spent in the request or excess server-mandated cooldown.
                    // The job's absolute deadline still bounds both of those waits.
                    var pause = e.Status == 429 ? delay : TimeSpan.FromSeconds(Math.Min(30,
                        Math.Max(delay.TotalSeconds, e.RetryAfter.TotalSeconds)));
                    if (pause >= budget) throw;
                    budget -= pause;
                    var actualWait = e.Status == 429 && e.RetryAfter > pause ? e.RetryAfter : pause;
                    var remaining = JobTimeout - clock.GetElapsedTime(started);
                    if (remaining <= TimeSpan.Zero) throw new SonioxFileException(SonioxFileFailure.JobTimeout);
                    delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
                    Report();
                    await wait(actualWait > remaining ? remaining : actualWait, token).ConfigureAwait(false);
                }
            }
        }

        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                stage = status switch
                {
                    "processing" => SonioxFileStage.Processing,
                    "completed" => SonioxFileStage.Organizing,
                    "queued" or null => SonioxFileStage.Queued,
                    _ => throw new SonioxFileException(SonioxFileFailure.Service),
                };
                Report();
                if (status == "completed")
                {
                    var transcript = await ReadExisting<Transcript>(path + "/transcript").ConfigureAwait(false);
                    return transcript.Tokens ?? throw new RequestFailure();
                }
                if (status != null) await wait(PollInterval, token).ConfigureAwait(false);
                status = (await ReadExisting<Job>(path).ConfigureAwait(false)).Status
                    ?? throw new SonioxFileException(SonioxFileFailure.Service);
            }
        }
        catch (OperationCanceledException) when (!userToken.IsCancellationRequested && limit.IsCancellationRequested)
        { throw new SonioxFileException(SonioxFileFailure.JobTimeout); }
    }

    private Task<T> Read<T>(HttpMethod method, string path, HttpContent? content, TimeSpan timeout, CancellationToken token)
        where T : class => Send(method, path, content, timeout, token, async (response, ct) =>
        await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct).ConfigureAwait(false) ?? throw new RequestFailure());

    private async Task<bool> Delete(string path, string resource)
    {
        try
        {
            await Send(HttpMethod.Delete, path, null, DeleteTimeout, CancellationToken.None,
                (_, _) => Task.FromResult(true)).ConfigureAwait(false);
            return true;
        }
        catch (RequestFailure e) when (e.Status != 404)
        {
            log($"soniox async: cleanup failed ({resource}, status={e.Status})");
            return false;
        }
        catch (RequestFailure) { return true; /* Already absent. */ }
    }

    private async Task<T> Send<T>(HttpMethod method, string path, HttpContent? content, TimeSpan timeout,
        CancellationToken token, Func<HttpResponseMessage, CancellationToken, Task<T>> read)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);
        using var request = new HttpRequestMessage(method, Destination + path) { Content = content };
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var retry = response.Headers.RetryAfter;
                throw new RequestFailure((int)response.StatusCode, retryAfter: retry?.Delta ??
                    (retry?.Date is { } date ? date - clock.GetUtcNow() : TimeSpan.Zero));
            }
            return await read(response, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new RequestFailure(transport: true); }
        catch (Exception e) when (e is HttpRequestException or IOException or TimeoutException)
        { token.ThrowIfCancellationRequested(); throw new RequestFailure(transport: true); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or FormatException)
        { throw new RequestFailure(); }
        // Never propagate an exception supplied by a handler on the cancellation path.
        catch (OperationCanceledException) { throw new OperationCanceledException(token); }
    }

    private sealed class RequestFailure(int? status = null, bool transport = false, TimeSpan retryAfter = default) : Exception
    {
        public int? Status { get; } = status;
        public bool Transport { get; } = transport;
        public TimeSpan RetryAfter { get; } = retryAfter;
    }

    private sealed record RemoteFile([property: JsonPropertyName("id")] string? Id);
    private sealed record Job([property: JsonPropertyName("id")] string? Id, [property: JsonPropertyName("status")] string? Status);
    private sealed record Transcript([property: JsonPropertyName("tokens")] SonioxFileToken[]? Tokens);
    private sealed record CreateRequest(
        [property: JsonPropertyName("file_id")] string FileId,
        [property: JsonPropertyName("language_hints"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? LanguageHints,
        [property: JsonPropertyName("context"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SonioxContext? Context)
    {
        [JsonPropertyName("model")] public string ModelName => Model;
        [JsonPropertyName("enable_speaker_diarization")] public bool SpeakerDiarization => true;
        [JsonPropertyName("enable_language_identification")] public bool LanguageIdentification => true;
    }
}
