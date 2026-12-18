using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

public sealed record MergeSessionsResult(string Title, bool GenerateNotes);

/// Before merging interrupted meeting records into one (it can't be undone): the parts in order, the
/// merged title, how speakers line up, and whether to write the notes right away.
public sealed class MergeSessionsWindow : CardWindow<MergeSessionsResult>
{
    public static Task<MergeSessionsResult?> Ask(Window owner, SessionMergePreview preview, bool hasAiKey) =>
        new MergeSessionsWindow(preview, hasAiKey).Ask(owner);

    public static Window ForSnapshot(SessionMergePreview preview) => new MergeSessionsWindow(preview, true);

    private MergeSessionsWindow(SessionMergePreview preview, bool hasAiKey)
    {
        UiText.Set(this, TitleProperty, () => L.T("合并会议记录"));
        var body = new StackPanel { Width = 492 };
        body.Children.Add(Heading(() => L.F("合并 {0} 场会议记录", preview.Sources.Count)));
        body.Children.Add(Note(() => L.F("将按时间顺序拼接为 1 场完整会议（共 {0} 句逐字稿）。", preview.TotalLines), 4, 12));
        var list = new StackPanel { Spacing = 4 };
        for (var i = 0; i < preview.Sources.Count; i++)
        {
            var src = preview.Sources[i];
            var row = new DockPanel();
            var meta = new TextBlock
            {
                Text = $"{src.StartedAt.ToLocalTime():MM-dd HH:mm} · {L.F("{0} 句", src.LineCount)}", FontSize = 11.5, Foreground = Palette.Grey,
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(meta, Dock.Right);
            row.Children.Add(meta);
            row.Children.Add(new TextBlock { Text = $"{i + 1}. {src.Title}", FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            list.Children.Add(row);
        }
        body.Children.Add(new Border
        {
            Background = Palette.Ground, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 0, 12),
            Child = new ScrollViewer { Content = list, MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        body.Children.Add(Label(() => L.T("合并后的会议标题")));
        var titleBox = new TextBox { Text = preview.SuggestedTitle, Margin = new Thickness(0, 0, 0, 12) };
        body.Children.Add(titleBox);
        body.Children.Add(Note(() => preview.TotalSpeakers == 0
            ? L.T("发言人处理：当前记录未包含多发言人标签。")
            : preview.MatchedSpeakerCount > 0
                ? L.F("发言人对齐：共 {0} 位发言人，其中 {1} 位已按姓名或声纹自动合并；其余未匹配发言人将各自保留独立编号，防止串号。", preview.TotalSpeakers, preview.MatchedSpeakerCount)
                : L.F("发言人防串号：共 {0} 位发言人，不同片段中未命名的发言人将自动错开编号，合并后可在「发言人」面板中随时改名合并。", preview.TotalSpeakers), 0, 10));
        var generate = UiText.Bind(new CheckBox { IsChecked = hasAiKey, IsEnabled = hasAiKey, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 12) },
            (ContentControl.ContentProperty, () => hasAiKey ? L.T("合并后立即生成完整 AI 纪要") : L.T("合并后立即生成完整 AI 纪要（需先在设置中配置 AI 服务）")));
        body.Children.Add(generate);
        body.Children.Add(new Border
        {
            Background = Palette.WarnSoft, BorderBrush = Palette.WarnBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8),
            Child = UiText.Bind(new TextBlock { FontSize = 12, Foreground = Palette.Warn, TextWrapping = TextWrapping.Wrap },
                (TextBlock.TextProperty, () => L.T("提示：合并后原有多条片段将被删除且不可撤销；原局部纪要会清空，合并完成后可重新生成完整纪要。"))),
        });
        var ok = Btn(() => L.T("确认合并"), "primary", () =>
        {
            var title = string.IsNullOrWhiteSpace(titleBox.Text) ? preview.SuggestedTitle : titleBox.Text.Trim();
            Finish(new MergeSessionsResult(title, generate.IsChecked == true));
        });
        body.Children.Add(Buttons(CancelButton(), ok));
        SetBody(body);
        Opened += (_, _) => { titleBox.Focus(); titleBox.SelectAll(); };
    }
}
