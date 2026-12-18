using Xunit;

namespace HuiYi.Tests;

public sealed class StickyNotesTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "huiyi-sticky-" + Guid.NewGuid().ToString("N"));

    public StickyNotesTests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch { }
    }

    [Fact]
    public void MarkdownDoc_ParsesHeadingsListsTasksQuotesCodeTablesAndInlines()
    {
        var md = """
                 # 汇报提词

                 普通段落带 **加粗**、*斜体*、~~删除~~、`代码` 和 [官网](https://example.com)。
                 第二行保留换行，不误伤 2 * 3。

                 - [ ] 讲核心指标
                 - [x] 回答提问
                 - 普通要点
                   - 子级要点
                 1. 第一步
                 2. 第二步

                 > 重点提示：不要超时

                 ```csharp
                 var x = 1;
                 ```

                 | 项目 | 状态 |
                 | --- | --- |
                 | 桌面端 | **完成** |

                 ---
                 """;

        var blocks = MarkdownDoc.Parse(md);

        var h1 = Assert.IsType<MdHeading>(blocks[0]);
        Assert.Equal(1, h1.Level);
        Assert.Equal("汇报提词", Assert.IsType<MdText>(h1.Inlines[0]).Value);

        var para = Assert.IsType<MdParagraph>(blocks[1]);
        Assert.Contains(para.Inlines, x => x is MdBold { Value: "加粗" });
        Assert.Contains(para.Inlines, x => x is MdItalic { Value: "斜体" });
        Assert.Contains(para.Inlines, x => x is MdStrike { Value: "删除" });
        Assert.Contains(para.Inlines, x => x is MdCode { Value: "代码" });
        Assert.Contains(para.Inlines, x => x is MdLink { Label: "官网", Url: "https://example.com" });
        Assert.Contains(para.Inlines, x => x is MdLineBreak);
        Assert.Contains(para.Inlines, x => x is MdText t && t.Value.Contains("2 * 3"));

        var task1 = Assert.IsType<MdTaskItem>(blocks[2]);
        Assert.False(task1.Checked);
        var task2 = Assert.IsType<MdTaskItem>(blocks[3]);
        Assert.True(task2.Checked);

        var bullet1 = Assert.IsType<MdBulletItem>(blocks[4]);
        Assert.Equal(0, bullet1.Indent);
        var bullet2 = Assert.IsType<MdBulletItem>(blocks[5]);
        Assert.Equal(1, bullet2.Indent);

        Assert.IsType<MdNumberedItem>(blocks[6]);
        Assert.IsType<MdNumberedItem>(blocks[7]);
        Assert.IsType<MdQuote>(blocks[8]);

        var code = Assert.IsType<MdCodeBlock>(blocks[9]);
        Assert.Equal("csharp", code.Language);
        Assert.Equal("var x = 1;", code.Code);

        var table = Assert.IsType<MdTable>(blocks[10]);
        Assert.Equal(2, table.Headers.Count);
        Assert.Single(table.Rows);
        Assert.IsType<MdBold>(table.Rows[0][1][0]);

        Assert.IsType<MdDivider>(blocks[11]);
    }

    [Fact]
    public void MarkdownDoc_RejectsUnsafeLinkSchemes()
    {
        var blocks = MarkdownDoc.Parse("[bad](javascript:alert(1)) and [file](file:///c:/x)");
        var para = Assert.IsType<MdParagraph>(Assert.Single(blocks));
        Assert.DoesNotContain(para.Inlines, x => x is MdLink);
    }

    [Fact]
    public void StickyNoteStore_DefaultsToHiddenAndPersistsMultipleTabs()
    {
        var store = new StickyNoteStore(dir);
        Assert.True(store.State.HideFromCaptures);
        Assert.True(store.State.Topmost);
        Assert.True(store.State.DarkTheme);
        Assert.Single(store.State.Notes);

        store.State.DarkTheme = false;
        store.UpdateContent(store.Active.Id, "# Q4 汇报\n- [ ] 讲亮点");
        Assert.Equal("Q4 汇报", store.Active.DisplayTitle(1));

        var second = store.AddNote("面试要点", "准备三个案例");
        Assert.Equal(second.Id, store.Active.Id);

        var reloaded = new StickyNoteStore(dir);
        Assert.False(reloaded.State.DarkTheme);
        Assert.Equal(2, reloaded.State.Notes.Count);
        Assert.Equal("面试要点", reloaded.Active.DisplayTitle(2));

        reloaded.Remove(second.Id);
        Assert.Single(reloaded.State.Notes);

        // Removing the last remaining tab clears it rather than leaving zero tabs.
        reloaded.Remove(reloaded.Active.Id);
        Assert.Single(reloaded.State.Notes);
        Assert.Equal("", reloaded.Active.Content);
    }

    [Fact]
    public void StickyNoteStore_ToggleTaskCheckboxPreservesLineEndings()
    {
        var md = "# Todo\r\n- [ ] First\r\n- [x] Second";
        var toggled = StickyNoteStore.ToggleTaskCheckbox(md, 1);
        Assert.Equal("# Todo\r\n- [x] First\r\n- [x] Second", toggled);

        var untoggled = StickyNoteStore.ToggleTaskCheckbox(toggled, 2);
        Assert.Equal("# Todo\r\n- [x] First\r\n- [ ] Second", untoggled);
    }

    [Fact]
    public void MarkdownDoc_ParsesSingleDashTablesAndHeadingLineIndices()
    {
        var md = """
                 # 总体安排

                 | 阶段 | 建议时长 | 备注 |
                 | - | - | - |
                 | 0. 开场 | 2.5 分钟 | A \| B |

                 ## 第一幕：**开场**
                 正文
                 ### 1.1 小节
                 """;

        var blocks = MarkdownDoc.Parse(md);
        var h1 = Assert.IsType<MdHeading>(blocks[0]);
        Assert.Equal(0, h1.LineIndex);
        Assert.Equal("总体安排", MarkdownDoc.PlainText(h1.Inlines));

        var tbl = Assert.IsType<MdTable>(blocks[1]);
        Assert.Equal(3, tbl.Headers.Count);
        Assert.Single(tbl.Rows);
        Assert.Equal("A | B", MarkdownDoc.PlainText(tbl.Rows[0][2]));

        var h2 = Assert.IsType<MdHeading>(blocks[2]);
        Assert.Equal(2, h2.Level);
        Assert.Equal(6, h2.LineIndex);
        Assert.Equal("第一幕：开场", MarkdownDoc.PlainText(h2.Inlines));

        var h3 = Assert.IsType<MdHeading>(blocks[4]);
        Assert.Equal(3, h3.Level);
        Assert.Equal(8, h3.LineIndex);
    }

    [Fact]
    public void StickyNotesState_ClampOpacitySupportsDownToTenPercent()
    {
        Assert.Equal(0.10, StickyNotesState.ClampOpacity(0.01));
        Assert.Equal(0.10, StickyNotesState.ClampOpacity(0.10));
        Assert.Equal(0.50, StickyNotesState.ClampOpacity(0.50));
        Assert.Equal(1.00, StickyNotesState.ClampOpacity(1.50));
        Assert.Equal(0.96, StickyNotesState.ClampOpacity(double.NaN));
    }
}
