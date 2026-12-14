using HuiYi.Audio;
using HuiYi.Speak;
using HuiYi.Speech;
using Xunit;

namespace HuiYi.Tests;

public sealed class SpeakSpeedAndLatencyTests
{
    private sealed class StubRecognizer : ISpeechRecognizer
    {
        public AsrModel Model => AsrModel.SenseVoice;
        public bool IsRemote => false;
        public Func<string, (string Text, IReadOnlyList<TermFix> Fixes)>? Fix { get; set; }
        public Recognized Recognize(float[] samples) => new("hello", "en");
        public void Dispose() { }
    }

    private sealed class RecordingSpeakPlatform(bool handleDirect) : ISpeakPlatform
    {
        public double? DirectSpeed { get; private set; }
        public double? SynthesizeSpeed { get; private set; }
        public int SynthesizeCalls { get; private set; }
        public int PlayWavCalls { get; private set; }

        public bool VirtualMicInstalled => true;
        public string MissingVirtualMic => "";
        public IAudioSource OpenMic(string? id) => throw new NotSupportedException();
        public Task PlayStream(IAsyncEnumerable<byte[]> pcm, bool intoRoom, bool monitor, CancellationToken ct) => Task.CompletedTask;
        public Task PlayWav(byte[] wav, bool intoRoom, bool monitor)
        {
            PlayWavCalls++;
            return Task.CompletedTask;
        }
        public bool HasVoice(string language, string? preferredVoice) => true;
        public string MissingVoice(string language) => "";

        public Task<bool> SpeakDirectAsync(string text, string language, string? preferredVoice, double speed,
            bool intoRoom, bool monitor, CancellationToken ct = default)
        {
            DirectSpeed = speed;
            return Task.FromResult(handleDirect);
        }

        public Task<byte[]?> Synthesize(string text, string language, string? preferredVoice, double speed = 1.0)
        {
            SynthesizeCalls++;
            SynthesizeSpeed = speed;
            return Task.FromResult<byte[]?>(WavEncoder.EncodePcm16Mono(new float[160], 24000));
        }
    }

    [Theory]
    [InlineData(0, 3, 1.0)]
    [InlineData(-2, 3, 1.0)]
    [InlineData(1, 1, 0.75)]
    [InlineData(2, 2, 0.88)]
    [InlineData(3, 3, 1.0)]
    [InlineData(4, 4, 1.15)]
    [InlineData(5, 5, 1.30)]
    [InlineData(9, 5, 1.30)]
    public void SpeakSpeedClampsAndMapsToExpectedRate(int rawLevel, int expectedLevel, double expectedRate)
    {
        Assert.Equal(expectedLevel, AppSettings.ClampSpeakSpeed(rawLevel));
        Assert.Equal(expectedRate, AppSettings.SpeakSpeedRate(rawLevel), precision: 3);
    }

    [Fact]
    public async Task SayIntoRoom_UsesDirectTtsWhenSupportedAndForwardsSpeed()
    {
        var settings = new AppSettings { SpeakSpeed = 1 };
        var platform = new RecordingSpeakPlatform(handleDirect: true);
        var engine = new SpeakEngine(settings, new StubRecognizer(), new TranslationService(new AiClient()),
            () => "en", () => ["zh-CN"], platform: platform);

        await engine.SayIntoRoom("Hello world", "en");

        Assert.Equal(0.75, platform.DirectSpeed);
        Assert.Equal(0, platform.SynthesizeCalls);
        Assert.Equal(0, platform.PlayWavCalls);
    }

    [Fact]
    public async Task SayIntoRoom_FallsBackToSynthesizeWithSpeedWhenDirectUnavailable()
    {
        var settings = new AppSettings { SpeakSpeed = 2 };
        var platform = new RecordingSpeakPlatform(handleDirect: false);
        var engine = new SpeakEngine(settings, new StubRecognizer(), new TranslationService(new AiClient()),
            () => "en", () => ["zh-CN"], platform: platform);

        await engine.SayIntoRoom("Hello world", "en");

        Assert.Equal(0.88, platform.DirectSpeed);
        Assert.Equal(0.88, platform.SynthesizeSpeed);
        Assert.Equal(1, platform.SynthesizeCalls);
        Assert.Equal(1, platform.PlayWavCalls);
    }

    [Fact]
    public void TrimSilence_StripsLeadingAndTrailingQuietMargin()
    {
        const int rate = Recognizer.SampleRate;
        // 1.0 s silence + 0.5 s speech tone + 1.0 s silence = 2.5 s total
        var audio = new float[rate * 5 / 2];
        for (var i = rate; i < rate * 3 / 2; i++)
            audio[i] = 0.25f * MathF.Sin(2f * MathF.PI * 440f * i / rate);

        var trimmed = SpeakEngine.TrimSilence(audio, rate);

        // Expected ~0.5 s speech + 2 * 0.12 s margin = ~0.74 s (much shorter than 2.5 s)
        Assert.True(trimmed.Length < rate, $"Expected trimmed length < 1.0 s, got {trimmed.Length} samples");
        Assert.True(trimmed.Length >= rate * 7 / 10, $"Expected margin preserved, got {trimmed.Length} samples");
    }

    [Fact]
    public void TrimSilence_PreservesQuietOrShortRecordings()
    {
        var silent = new float[Recognizer.SampleRate * 2];
        var result = SpeakEngine.TrimSilence(silent);
        Assert.Same(silent, result);
    }
}
