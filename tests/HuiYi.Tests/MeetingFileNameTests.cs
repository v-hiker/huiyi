using System.Text;
using HuiYi.Localization;

namespace HuiYi.Tests;

public sealed class MeetingFileNameTests
{
    [Theory]
    [InlineData(0, ".docx")]
    [InlineData(23, ".txt")]
    [InlineData(23, ".md")]
    [InlineData(0, ".srt")]
    public void ExportUsesTheLocalStartDateEvenWhenMeetingEndsOnTheNextDay(int hour, string extension)
    {
        var session = new Session
        {
            Title = "会议 2026-01-01 计划", Renamed = true,
            StartedAt = new DateTime(2026, 1, 2, hour, 30, 0, DateTimeKind.Local).ToUniversalTime(),
            EndedAt = new DateTime(2026, 1, 3, 0, 15, 0, DateTimeKind.Local).ToUniversalTime(),
            Notes = new MeetingNotes { Title = "AI 生成标题" },
        };

        Assert.Equal("会议 2026-01-01 计划", session.DisplayTitle);
        Assert.Equal("会议 2026-01-01 计划_2026-01-02" + extension, session.SuggestedFileName(extension));
    }

    [Theory]
    [InlineData("zh-CN", "未命名会议")]
    [InlineData("zh-TW", "未命名會議")]
    [InlineData("en", "Untitled meeting")]
    [InlineData("ja", "無題の会議")]
    [InlineData("ko", "제목 없는 회의")]
    public void SystemTitleChangesToNotesTitleWithoutAddingADate(string language, string untitled)
    {
        var session = new Session { Title = "会议 2025年12月31日 23:30" };
        Assert.Equal(untitled, session.DisplayTitleFor(language));
        session.Notes = new MeetingNotes { Title = "客户例会" };
        Assert.Equal("客户例会", session.DisplayTitleFor(language));
        session.Renamed = true;
        Assert.Equal("会议 2025年12月31日 23:30", session.DisplayTitleFor(language));
    }

    [Fact]
    public void LegacyAuthoredTitleWithMeetingPrefixIsPreserved()
    {
        var session = new Session { Title = "会议 12月31日 上线计划", Notes = new MeetingNotes { Title = "客户例会" } };
        Assert.Equal("会议 12月31日 上线计划", session.DisplayTitle);
    }

    [Fact]
    public void EmptyAndInvalidTitlesAreReplacedByTheMeetingPlaceholder()
    {
        var example = new DateTime(2026, 1, 2, 0, 30, 0, DateTimeKind.Local);
        foreach (var title in new string?[] { null, "", " /\\:*?\"<>|.\u0001 " })
        {
            var actual = MeetingFileName.Create(example, title, ".txt");
            Assert.Contains(new[] { "zh-CN", "zh-TW", "en", "ja", "ko" }.Select(
                lang => L.For(lang, "未命名会议") + "_2026-01-02.txt"), name => name == actual);
        }
    }

    [Fact]
    public void LongMultibyteTitleFitsOnDiskAndDoesNotSplitTheNextUnicodeCharacter()
    {
        var start = new DateTime(2026, 1, 2, 0, 30, 0, DateTimeKind.Local);
        var title = new string('会', 74);
        var name = MeetingFileName.Create(start, title + "🎙️会议", ".docx");
        Assert.Equal(title + "_2026-01-02.docx", name);
        Assert.True(Encoding.UTF8.GetByteCount(MeetingFileName.Numbered(name, int.MaxValue)) <= 255);
    }
}
