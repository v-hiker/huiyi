using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed class SonioxFileTimingTests
{
    [Theory]
    [InlineData(1_500_003, "1")]
    [InlineData(3_600_006, null)]
    [InlineData(10_800_021, "1")]
    public void LongSingleSpeakerKeepsEverySentenceWithMonotonicTimes(int firstEndMs, string? speaker)
    {
        const int samplesPerMs = Recognizer.SampleRate / 1000;
        var originalSamples = firstEndMs * samplesPerMs;
        var oldFloatEnd = originalSamples / (float)Recognizer.SampleRate;
        Assert.True(Math.Round((double)oldFloatEnd * Recognizer.SampleRate) > originalSamples);
        for (var durationMs = firstEndMs; durationMs < firstEndMs + 50; durationMs++)
        {
            var words = Enumerable.Range(0, durationMs / 5000 + 1).Select(i => new SonioxFileToken(
                "继续验证时间。", i * 5_000, Math.Min(i * 5_000 + 999, durationMs), speaker, "zh", null)).ToArray();
            var lines = SonioxFileTranscription.MakeLines(words, durationMs * samplesPerMs, null);
            Assert.Equal(words.Length, lines.Count);
            for (var i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                Assert.Equal(words[i].Text, line.Src);
                Assert.Equal(speaker == null ? (int?)null : 1, line.Voice);
                Assert.InRange(line.End!.Value, line.T, durationMs / 1000d);
                if (i > 0) Assert.True(lines[i - 1].T < line.T);
            }
            Assert.Equal(durationMs / 1000d, lines[^1].End);
        }
    }

    [Fact]
    public void ThreeThousandSlightlyOverlappingWordsDoNotCollapseIntoOneAnchor()
    {
        var words = Enumerable.Range(0, 3000).Select(i => Word(" content", 380 * i, 380 * i + 400)).ToArray();
        SonioxFileDiagnostics? stats = null;
        var lines = SonioxFileTranscription.MakeLines(words, 1200 * Recognizer.SampleRate, null, diagnostics: s => stats = s);
        Assert.True(lines.Count > 100);
        Assert.Equal(3000, string.Join(" ", lines.Select(l => l.Src)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(2999, stats!.OverlappingTokenPairs);
        Assert.Equal(0, stats.MaximumMergedAnchorSeconds);
        Assert.All(lines.Zip(lines.Skip(1)), pair => Assert.True(pair.First.End <= pair.Second.T));
    }

    [Fact]
    public void StrongOverlapsCannotGrowMergedAnchorsPastThirtySeconds()
    {
        var words = Enumerable.Range(0, 400).Select(i => Word(" content", 250 * i, 250 * i + 2000)).ToArray();
        SonioxFileDiagnostics? stats = null;
        var lines = SonioxFileTranscription.MakeLines(words, 102 * Recognizer.SampleRate, null, diagnostics: s => stats = s);
        Assert.InRange(stats!.MaximumMergedAnchorSeconds, 2, 30);
        Assert.Equal(400, string.Join(" ", lines.Select(l => l.Src)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData(" 新值 3.", "14。", "新值 3.14。")]
    [InlineData(" The meet", "ing ended.", "The meeting ended.")]
    public void LongTurnDoesNotCutADecimalOrSubword(string left, string right, string expected)
    {
        var lines = SonioxFileTranscription.MakeLines([
            Word("前一句。", 0, 1000), Word(left, 599_000, 599_900), Word(right, 599_900, 600_100),
            Word(" Then pause.", 600_200, 600_900)], 602 * Recognizer.SampleRate, null);
        Assert.Contains(lines, line => line.Src == expected);
        Assert.DoesNotContain(lines, line => line.Src == left.Trim() || line.Src == right);
    }

    [Fact]
    public void FullyCoveredSpeakerDoesNotProduceAnUnplayableLine()
    {
        var lines = SonioxFileTranscription.MakeLines([
            Word("主发言。", 0, 1500), Word("重叠且已被覆盖。", 500, 1200, "2"),
            Word("继续。", 1500, 1800)], 2 * Recognizer.SampleRate, null);
        Assert.Collection(lines, l => Assert.Equal("主发言。", l.Src), l => Assert.Equal("继续。", l.Src));
        Assert.True(lines[0].End <= lines[1].T);
    }

    [Fact]
    public void TextOnlyAndZeroLengthTokensStayInTheirSentence()
    {
        var lines = SonioxFileTranscription.MakeLines([
            Word("欢迎", 0, 400), Word("12", null, null), Word("点", 700, 700), Word("开会。", 900, 1500),
            Word("接下来介绍。", 1700, 2500)], 3 * Recognizer.SampleRate, null);
        Assert.Equal(new[] { "欢迎12点开会。", "接下来介绍。" }, lines.Select(line => line.Src));
        Assert.Equal(1.5, lines[0].End);
        Assert.Equal(1.7, lines[1].T);
    }

    [Fact]
    public void UntimedSpeakerUsesTheGapAndNeverReturnsToFileStart()
    {
        var lines = SonioxFileTranscription.MakeLines([
            Word("前一句。", 50, 1200), Word("这是另一位发言人。", null, null, "2"),
            Word("再回来。", 3300, 4500), Word("最后一句。", null, null, "3")], 5 * Recognizer.SampleRate, null);
        Assert.Equal(new int?[] { 1, 2, 1, 3 }, lines.Select(line => line.Voice));
        Assert.Equal(1.2, lines[1].T);
        Assert.InRange(lines[1].End!.Value, lines[1].T + 1d / Recognizer.SampleRate, 3.3);
        Assert.Equal(4.5, lines[3].T);
        Assert.InRange(lines[3].End!.Value, 4.5 + 1d / Recognizer.SampleRate, 5);
    }

    [Fact]
    public void NumericSpeakerIdsAndTextAliasesStayDistinct()
    {
        var lines = SonioxFileTranscription.MakeLines([
            Word("First.", 10, 200, "a"), Word("Second.", 300, 500, "0"),
            Word("First again.", 600, 900, "a"), Word("Third.", 1000, 1300, "1")], 2 * Recognizer.SampleRate, null);
        Assert.Equal(new int?[] { 2, 0, 2, 1 }, lines.Select(line => line.Voice));
    }

#if WINDOWS
    [Fact]
    public async Task AudioExtractionWritesExactlyTheTrackWithoutVadPadding()
    {
        var dir = Directory.CreateTempSubdirectory("soniox-wave-test-");
        try
        {
            var input = Path.Combine(dir.FullName, "input.wav");
            var output = Path.Combine(dir.FullName, "output.wav");
            using (var writer = new Pcm16WavWriter(input)) writer.Write(new float[3200]);
            var count = await WindowsMediaImport.ExtractSonioxWave(input, output, null, CancellationToken.None, null, null);
            Assert.Equal(3200, count);
            Assert.Equal(44 + 2 * count, new FileInfo(output).Length);
        }
        finally { dir.Delete(recursive: true); }
    }
#endif

    private static SonioxFileToken Word(string text, int? start, int? end, string? speaker = "1") =>
        new(text, start, end, speaker, "zh", null);
}
