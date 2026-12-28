using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed class TimedLinesReviewTests
{
    [Theory]
    [InlineData("温度是3.14度。下一项。", "温度是|3|14|度|下一项", "温度是3.14度。")]
    [InlineData("版本是v1.2.3。下一项。", "版本是|v1|2|3|下一项", "版本是v1.2.3。")]
    [InlineData("发给first.last@example.test。下一项。", "发给|first|last|example|test|下一项", "发给first.last@example.test。")]
    public void PunctuationDoesNotBreakADecimalVersionOrEmail(string text, string words, string first)
    {
        var lines = Layout(text, words);
        Assert.Equal(new[] { first, "下一项。" }, lines.Select(line => line.Text));
    }

    [Theory]
    [InlineData('-')]
    [InlineData('+')]
    [InlineData('−')]
    public void AnUnclockedNumericSignStaysWithTheNumber(char sign)
    {
        var lines = Layout($"Ready. {sign}3.14 degrees. Next reading follows.", "Ready|3|14|degrees|Next reading follows");
        Assert.Equal(new[] { "Ready.", $"{sign}3.14 degrees.", "Next reading follows." }, lines.Select(line => line.Text));
        Assert.Equal(Recognizer.SampleRate, lines[1].FromSample);
    }

    [Fact]
    public void NumericContentIsNotDiscarded()
    {
        var lines = Layout("第一项。12345", "第一项|12345");
        Assert.Equal(new[] { "第一项。", "12345" }, lines.Select(line => line.Text));
    }

    private static TimedLine[] Layout(string text, string words)
    {
        var stop = 0;
        var pieces = words.Split('|').Select((word, i) =>
        {
            var start = text.IndexOf(word, stop, StringComparison.Ordinal);
            stop = start + word.Length;
            var sample = i * Recognizer.SampleRate;
            return new TimedPiece(start, stop, sample, sample + Recognizer.SampleRate / 2);
        }).ToArray();
        return TimedLines.Split(text, pieces, null).ToArray();
    }
}
