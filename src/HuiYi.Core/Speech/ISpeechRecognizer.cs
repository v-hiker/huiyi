namespace HuiYi.Speech;

[Flags]
public enum SpeechCapabilities
{
    None = 0,
    WordTimestamps = 1,
    RepeatedDecoding = 2,
    Metered = 4,
}

/// Decodes a 16 kHz mono clip. Implementations may be shared by worker threads.
public interface ISpeechRecognizer : IDisposable
{
    AsrModel Model { get; }
    bool IsRemote { get; }
    Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }
    SpeechCapabilities Capabilities => SpeechCapabilities.RepeatedDecoding |
        (AsrModels.IsWhisper(Model) ? SpeechCapabilities.None : SpeechCapabilities.WordTimestamps);

    Recognized Recognize(float[] samples);
    Recognized Recognize(float[] samples, CancellationToken token, SpeechVocabulary? vocabulary = null)
    {
        token.ThrowIfCancellationRequested();
        return Recognize(samples);
    }
}

/// Recognition hints and glossary corrections scoped to a meeting.
public sealed record SpeechVocabulary(IReadOnlyList<GlossaryTerm> Terms,
    Func<string, (string Text, IReadOnlyList<TermFix> Fixes)> Fix);
