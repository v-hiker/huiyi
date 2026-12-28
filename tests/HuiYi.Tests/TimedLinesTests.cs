using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed class TimedLinesTests
{
    private const int Rate = Recognizer.SampleRate;

    [Fact]
    public void SentencesKeepExactSampleOffsetsEvenLateInTheRecording()
    {
        var thirdHour = 3 * 3600 * Rate;
        var lines = TimedLines.Split("开会了。现在开始。", [
            new(0, 3, thirdHour + 48, thirdHour + 19_200),
            new(4, 8, thirdHour + 20_801, thirdHour + 44_801),
        ], null).ToArray();
        Assert.Equal(new[] { "开会了。", "现在开始。" }, lines.Select(line => line.Text));
        Assert.Equal((thirdHour + 48, thirdHour + 19_200), (lines[0].FromSample, lines[0].ToSample));
        Assert.Equal((thirdHour + 20_801, thirdHour + 44_801), (lines[1].FromSample, lines[1].ToSample));
    }

    [Fact]
    public void LongTurnSplitsAtAClauseBeforeItsLongestPause()
    {
        const string text = "半年前发来的内容，都是我们要核对的信息但没有标点直至整句说完。";
        var clause = text.IndexOf('，') + 1;
        var pieces = text.Select((_, i) => new TimedPiece(i, i + 1, i * Rate + (i >= 13 ? Rate : 0),
            i * Rate + Rate / 2 + (i >= 13 ? Rate : 0))).ToArray();
        var lines = TimedLines.Split(text, pieces, null).ToArray();
        Assert.Equal(text[..clause], lines[0].Text);
        Assert.Equal(text, string.Concat(lines.Select(line => line.Text)));
    }

    [Fact]
    public void GlossaryCorrectionsAreKeptOnTheirOwnLines()
    {
        GlossaryTerm term = new() { Text = "网关", Misheard = ["网管"] };
        var vocabulary = new SpeechVocabulary([term], new TermFixer([term]).Fix);
        var lines = TimedLines.Split("先看网管配置。再看网管日志。", [new(0, 7, 0, Rate), new(7, 14, Rate, 2 * Rate)], vocabulary).ToArray();
        Assert.Equal(new[] { "先看网关配置。", "再看网关日志。" }, lines.Select(line => line.Text));
        Assert.All(lines, line => Assert.Equal("网关", Assert.Single(line.Fixes!).To));
    }
}
