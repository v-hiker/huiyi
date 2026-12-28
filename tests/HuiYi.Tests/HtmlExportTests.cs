namespace HuiYi.Tests;

public sealed class HtmlExportTests
{
    [Fact]
    public void UntrustedContentStaysTextEvenInTitleAndCaptions()
    {
        var meeting = new Session
        {
            Title = "</title><script>alert(1)</script>",
            StartedAt = DateTime.UtcNow,
            UserNotes = "A & B\n下一行",
            Snapshots = [new() { FileName = "a.png", Caption = "<img src=x>" }],
            Lines = [new() { Src = "1 < 2", Dst = "二 > 一", Starred = true }],
        };

        var html = Render(meeting);
        Assert.StartsWith("<!doctype html>", html);
        Assert.Contains("&lt;/title&gt;&lt;script&gt;", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;img src=x&gt;", html);
        Assert.Contains("A &amp; B\n下一行", html);
        Assert.Contains("1 &lt; 2", html);
        Assert.Contains("二 &gt; 一", html);
        Assert.Contains("★", html);
    }

    [Fact]
    public void HonorsSpeakerOverrideAndHiddenColumnsAcrossMeetingSections()
    {
        var meeting = new Session
        {
            StartedAt = DateTime.UtcNow,
            VoiceNames = new() { ["7"] = "王敏" },
            SpeakerDisplay = SpeakerDisplayMode.NumberOnly,
            Lines = [new() { Id = "l1", Voice = 7, Src = "原话" }],
            Cleaned = new() { Paragraphs = [new() { Lines = ["l1"], Text = "整理后的内容" }] },
            Notes = new()
            {
                Summary = "发言人1确认了安排。",
                Sections = [new() { Title = "任务", Style = "todo", Owner = false,
                    Items = [new() { Text = "写报告", Owner = "隐藏负责人", Due = "周五", Done = true }] }],
                Terms = [new() { Name = "校对专用" }],
            },
        };

        var html = Render(meeting);
        Assert.DoesNotContain("王敏", html);
        Assert.DoesNotContain("隐藏负责人", html);
        Assert.DoesNotContain("校对专用", html);
        Assert.Contains("整理后的内容", html);
        Assert.Contains("☑ 写报告", html);
        Assert.Contains("周五", html);
        meeting.SpeakerDisplay = null;
        Assert.Contains("王敏", Render(meeting));
    }

    [Fact]
    public void SkipsProofreadingOnlyMeeting()
    {
        var meeting = new Session { Notes = new() { Terms = [new() { Name = "校对专用" }] } };
        Assert.Empty(Render(meeting));
    }

    [Fact]
    public void TranscriptAloneOpensWithoutAnEmptyNotesTab()
    {
        var html = Render(new Session { StartedAt = DateTime.UtcNow, Lines = [new() { Src = "原文" }] });
        Assert.Contains("aria-controls=panel-lines checked", html);
        Assert.DoesNotContain("<label for=notes>", html);
        Assert.DoesNotContain("<label for=clean>", html);
        Assert.DoesNotContain("<script", html);
    }

    [Fact]
    public void AllViewsHaveOneDefaultAndTemplateStylesCannotInjectMarkup()
    {
        var meeting = new Session
        {
            StartedAt = DateTime.UtcNow,
            Notes = new()
            {
                Sections = [
                    new() { Title = "结论", Style = "check", Items = [new() { Text = "通过", T = 60 }] },
                    new() { Title = "<自定义>", Style = "dot onclick=bad", Items = [new() { Text = "内容" }] },
                ],
            },
            Cleaned = new() { Paragraphs = [new() { Text = "整理" }] },
            Lines = [new() { Src = "原话" }],
        };
        var html = Render(meeting);
        Assert.Contains("aria-controls=panel-notes checked", html);
        Assert.Equal(1, html.Split(" checked>").Length - 1);
        Assert.Equal(3, html.Split("<label for=").Length - 1);
        Assert.Contains("<ul class=check>", html);
        Assert.Contains("通过</span><time>", html);
        Assert.Contains("&lt;自定义&gt;", html);
        Assert.DoesNotContain("onclick", html);
    }

    private static string Render(Session meeting, string? folder = null) =>
        System.Text.Encoding.UTF8.GetString(HtmlExport.Create(meeting, sessionFolder: folder));

    [Fact]
    public void ImagesAreOptInAndOnlyLocalCapturesAreEmbedded()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var shots = folder.CreateSubdirectory("snapshots");
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
            byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
            File.WriteAllBytes(Path.Combine(shots.FullName, "screen.png"), png);
            File.WriteAllBytes(Path.Combine(shots.FullName, "photo.jpg"), jpeg);
            File.WriteAllBytes(Path.Combine(folder.FullName, "private.png"), png);
            File.WriteAllText(Path.Combine(shots.FullName, "fake.png"), "<svg/>");
            var meeting = new Session
            {
                Id = folder.Name, StartedAt = DateTime.UtcNow,
                Snapshots = [
                    new() { FileName = "screen.png", T = 2 },
                    new() { FileName = "photo.jpg", T = 1 },
                    new() { FileName = "../private.png" },
                    new() { FileName = "missing.png", Caption = "保留说明" },
                    new() { FileName = "fake.png" },
                ],
            };

            var plain = Render(meeting);
            Assert.DoesNotContain("<img", plain);
            Assert.DoesNotContain("data:image", plain);
            Assert.Contains("screen.png", plain);
            Assert.Contains("保留说明", plain);

            var html = Render(meeting, folder.FullName);
            Assert.Contains("img-src data:", html);
            Assert.Contains("data:image/png;base64," + Convert.ToBase64String(png), html);
            Assert.Contains("data:image/jpeg;base64," + Convert.ToBase64String(jpeg), html);
            Assert.Equal(2, html.Split("<img ").Length - 1);
            Assert.True(html.IndexOf("image/jpeg", StringComparison.Ordinal) < html.IndexOf("image/png", StringComparison.Ordinal));
            Assert.Contains("保留说明", html);
            Assert.DoesNotContain(folder.FullName, html);
            meeting.Id = "../other";
            Assert.DoesNotContain("<img", Render(meeting, folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
