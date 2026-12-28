using System.Diagnostics;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text.Json;

namespace HuiYi.Speech;

/// A paid whole-clip decoder. Owns the optional local fallback; does not use it for successful empty results.
public abstract class CloudSpeechRecognizer : ISpeechRecognizer
{
    private readonly string service;
    private readonly TimeSpan timeout;
    private readonly ISpeechRecognizer? fallback;
    private readonly Action<bool>? failed;
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken stopping;
    private int warned;
    private int disposed;

    protected CloudSpeechRecognizer(string service, ISpeechRecognizer? fallback, Action<bool>? failed, TimeSpan? timeout)
    {
        this.service = service;
        this.fallback = fallback;
        this.failed = failed;
        this.timeout = timeout ?? TimeSpan.FromSeconds(30);
        stopping = lifetime.Token;
    }

    public AsrModel Model => fallback?.Model ?? AsrModel.SenseVoice;
    public bool IsRemote => true;
    public abstract SpeechCapabilities Capabilities { get; }
    public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }

    public Recognized Recognize(float[] samples) => Recognize(samples, CancellationToken.None);

    public Recognized Recognize(float[] samples, CancellationToken token, SpeechVocabulary? vocabulary = null)
    {
        token.ThrowIfCancellationRequested();
        if (stopping.IsCancellationRequested || samples.Length < Recognizer.SampleRate / 10 ||
            !samples.Any(v => Math.Abs(v) > 1e-5f)) return new("", "");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping, token);
        deadline.CancelAfter(timeout);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = RequestAsync(samples, deadline.Token, vocabulary).GetAwaiter().GetResult();
            token.ThrowIfCancellationRequested();
            Log.Debug($"asr: {service} completed in {watch.ElapsedMilliseconds} ms");
            return ApplyVocabulary(result, vocabulary);
        }
        catch (CloudRequestException e)
        {
            var status = e.Status is { } code ? $", {code}" : "";
            Log.Debug($"asr: {service} failed ({e.Kind}{status}) in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or WebSocketException or IOException or JsonException)
        {
            var kind = e is OperationCanceledException && !stopping.IsCancellationRequested ? "timeout" : e.GetType().Name;
            Log.Debug($"asr: {service} failed ({kind}) in {watch.ElapsedMilliseconds} ms");
        }
        // A failed or timed-out request may already have been billed. Never resend the clip.
        token.ThrowIfCancellationRequested();
        if (stopping.IsCancellationRequested) return new("", "");
        if (Interlocked.Exchange(ref warned, 1) == 0) failed?.Invoke(fallback != null);
        return RecognizeLocally(samples, token, vocabulary);
    }

    internal Recognized RecognizeLocally(float[] samples, CancellationToken token, SpeechVocabulary? vocabulary) =>
        fallback?.Recognize(samples, token, vocabulary) ?? new("", "");

    internal Recognized ApplyVocabulary(Recognized result, SpeechVocabulary? vocabulary)
    {
        if ((vocabulary?.Fix ?? Fix) is not { } fix || result.Text.Length == 0) return result;
        try
        {
            var (text, fixes) = fix(result.Text);
            return result with { Text = text, Fixes = fixes.Count == 0 ? null : fixes };
        }
        catch (Exception e)
        {
            Log.Debug($"asr: glossary fix failed ({e.GetType().Name})");
            return result;
        }
    }

    private protected abstract Task<Recognized> RequestAsync(float[] samples, CancellationToken token, SpeechVocabulary? vocabulary);

    protected internal static string? LanguageHint(string? value)
    {
        var code = value?.Trim().Split('-')[0].ToLowerInvariant();
        return code is { Length: 2 or 3 } && code != "auto" && code.All(char.IsAsciiLetterLower) ? code : null;
    }

    protected internal static string RecognizedLanguage(string? code, string text) =>
        LanguageHint(code) != null ? Languages.TranslationCode(code!) : Languages.FromRecognizer(null, text, multilingual: true);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        lifetime.Dispose();
        fallback?.Dispose();
    }
}

internal enum CloudQuotaFailure { None, Throttled, Exhausted }

// Only locally defined kinds and numeric status codes may reach the log.
internal sealed class CloudRequestException(string kind, int? status = null, bool retryable = true,
    CloudQuotaFailure? quota = null) : Exception(kind)
{
    public string Kind { get; } = kind;
    public int? Status { get; } = status;
    public CloudQuotaFailure Quota { get; } = quota ?? (status == 429 && retryable ? CloudQuotaFailure.Throttled : CloudQuotaFailure.None);
    public bool Retryable { get; } = retryable && quota != CloudQuotaFailure.Exhausted;

    public static bool TransientStatus(int status) => status is 408 or 429 || status >= 500;
}
