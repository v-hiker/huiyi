using SherpaOnnx;

namespace HuiYi.Speech;

/// `Tokens` and `Times`: each recognized piece (a character, a word part, punctuation) and when it
/// starts, in seconds from the clip's start, for cutting a clip at its sentence ends.
/// `Fixes`: what the user's glossary corrected in the text.
public sealed record Recognized(string Text, string Lang, string[]? Tokens = null, float[]? Times = null, IReadOnlyList<TermFix>? Fixes = null)
{
    private static readonly char[] Enders = ['。', '？', '！', '?', '!', '.'];

    /// Where each sentence ends, in seconds from the clip's start: half-way between a sentence-ending
    /// mark and the next piece (a turn usually changes there). Empty without timestamps.
    public List<double> SentenceEnds()
    {
        var ends = new List<double>();
        if (Tokens == null || Times == null || Tokens.Length != Times.Length) return ends;
        for (var i = 0; i + 1 < Tokens.Length; i++)
        {
            var t = Tokens[i].Trim();
            if (t.Length == 0 || t.IndexOfAny(Enders) < 0) continue;
            // The next piece that is a word, not more punctuation.
            var j = i + 1;
            while (j < Tokens.Length && Tokens[j].Trim().All(c => char.IsPunctuation(c) || char.IsWhiteSpace(c))) j++;
            if (j >= Tokens.Length) break;
            ends.Add((Times[i] + Times[j]) / 2);
        }
        return ends;
    }
}

/// Offline speech recognition through sherpa-onnx: SenseVoice by default (fast non-autoregressive,
/// zh/en/ja/ko/yue), or Whisper Small (99 languages, autoregressive 30 s window). Thread-safe (one
/// decode at a time); listening and speak-back share it.
public sealed class Recognizer : ISpeechRecognizer
{
    public const int SampleRate = 16000;
    private readonly OfflineRecognizer recognizer;
    private readonly object gate = new();
    private readonly string? forcedLanguage;
    private bool disposed;

    public AsrModel Model { get; }
    public bool IsRemote => false;
    public string? ForcedLanguage => forcedLanguage;

    public Recognizer(ModelStore models, int threads = 4, AsrModel model = AsrModel.SenseVoice, string? language = null)
    {
        Model = model;
        forcedLanguage = string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : language.Trim();
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = 80;
        if (AsrModels.IsWhisper(model))
        {
            var isBase = model == AsrModel.WhisperBase;
            config.ModelConfig.Whisper.Encoder = isBase ? models.WhisperBaseEncoder : models.WhisperSmallEncoder;
            config.ModelConfig.Whisper.Decoder = isBase ? models.WhisperBaseDecoder : models.WhisperSmallDecoder;
            config.ModelConfig.Whisper.Language = WhisperLanguageCode(forcedLanguage);
            config.ModelConfig.Whisper.Task = "transcribe";
            config.ModelConfig.Whisper.TailPaddings = -1;
            config.ModelConfig.Tokens = isBase ? models.WhisperBaseTokens : models.WhisperSmallTokens;
        }
        else
        {
            config.ModelConfig.SenseVoice.Model = models.SenseVoiceModel;
            // Follow the user's chosen language here too, as Whisper does; "auto" stays auto.
            // SenseVoice only knows auto/zh/en/ja/ko/yue, so a stale code left over from Whisper
            // (e.g. "ru") falls back to auto instead of sticking as a forced result label.
            var svLanguage = SenseVoiceLanguageCode(forcedLanguage);
            if (svLanguage == "auto") forcedLanguage = null;
            config.ModelConfig.SenseVoice.Language = svLanguage;
            config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
            config.ModelConfig.Tokens = models.SenseVoiceTokens;
        }
        config.ModelConfig.NumThreads = threads;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.Debug = 0;
        config.DecodingMethod = "greedy_search";
        recognizer = new OfflineRecognizer(config);
    }

    /// Normalizes our language codes (e.g. "zh-CN") into Whisper's ISO 639-1 code ("zh"), or "" for auto-detect.
    internal static string WhisperLanguageCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "";
        var lower = code.Trim().ToLowerInvariant();
        if (lower.StartsWith("zh")) return "zh";
        var dash = lower.IndexOf('-');
        return dash > 0 ? lower[..dash] : lower;
    }

    /// SenseVoice's language values are "auto", "zh", "en", "ja", "ko" and "yue"; anything else falls back to auto.
    internal static string SenseVoiceLanguageCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("auto", StringComparison.OrdinalIgnoreCase)) return "auto";
        var lower = code.Trim().ToLowerInvariant();
        if (lower.StartsWith("zh")) return "zh";
        if (lower.StartsWith("yue")) return "yue";
        var dash = lower.IndexOf('-');
        var iso = dash > 0 ? lower[..dash] : lower;
        return iso is "en" or "ja" or "ko" ? iso : "auto";
    }

    /// The user's glossary (Glossary.Fix): every text recognized — the meeting, imported media, my
    /// interpreted words, the after-meeting check — comes out with its spellings.
    public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }

    public Recognized Recognize(float[] samples) => Recognize(samples, CancellationToken.None);

    public Recognized Recognize(float[] samples, CancellationToken token, SpeechVocabulary? vocabulary = null)
    {
        token.ThrowIfCancellationRequested();
        var fix = vocabulary?.Fix ?? Fix;
        // Digital silence (a muted microphone, a gap filled on the PC's side) or a sliver of audio:
        // nothing to hear, and the decoder divides by zero on it.
        if (samples.Length < SampleRate / 10 || !samples.Any(v => Math.Abs(v) > 1e-5f)) return new Recognized("", "");
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) return new Recognized("", "");
            using var stream = recognizer.CreateStream();
            stream.AcceptWaveform(SampleRate, samples);
            recognizer.Decode(stream);
            var r = stream.Result;
            var text = r.Text.Trim();
            var tag = forcedLanguage ?? LangTag(r);
            var lang = Languages.FromRecognizer(tag, text, multilingual: Model != AsrModel.SenseVoice);
            // Whisper mixes Traditional Chinese into Mandarin output; normalize to Simplified before
            // glossary matching unless the user explicitly forced Traditional Chinese.
            if (AsrModels.IsWhisper(Model) && lang == "zh-CN" && text.Length > 0
                && !string.Equals(forcedLanguage, "zh-TW", StringComparison.OrdinalIgnoreCase))
            {
                text = HeardText.ToSimplified(text);
            }
            IReadOnlyList<TermFix>? fixes = null;
            if (fix != null && text.Length > 0)
            {
                try { (text, fixes) = fix(text); }
                catch (Exception e) { Log.Debug($"glossary: fix failed ({e.GetType().Name})"); }
            }
            return new Recognized(text, lang,
                r.Tokens, r.Timestamps, fixes is { Count: > 0 } ? fixes : null);
        }
    }

    /// The result's language tag ("<|zh|>"), on sherpa-onnx versions that report it.
    private static string? LangTag(OfflineRecognizerResult r) =>
        r.GetType().GetProperty("Lang")?.GetValue(r) as string;

    // A decode still running on a listening thread finishes first: freeing the model under it crashes.
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            recognizer.Dispose();
        }
    }
}
