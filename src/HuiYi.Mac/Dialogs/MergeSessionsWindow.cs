using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

public sealed record MergeSessionsResult(string Title, bool GenerateNotes, bool KeepSources);

/// Before merging interrupted meeting records into one: the parts in order, the merged title,
/// how speakers line up, whether to keep sources, and whether to write the notes right away.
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
        var keepSources = UiText.Bind(new CheckBox { FontSize = 12.5, Margin = new Thickness(0, 0, 0, 12) },
            (ContentControl.ContentProperty, () => L.T("合并后保留原会议和录音")));
        body.Children.Add(keepSources);

        var warning = new TextBlock { FontSize = 12, Foreground = Palette.Ink, TextWrapping = TextWrapping.Wrap };
        var audioMessage = preview.AudioGapLimitExceeded
            ? "会议之间的空档累计超过 2 小时，新记录不含录音。"
            : preview.Sources.Any(source => !source.HasLocalAudio)
                ? "有会议缺少本地录音，新记录不含录音。"
                : "将按真实时间拼接本地录音。拼接失败则取消合并，保留原会议和录音。";
        void SetWarning() => UiText.Set(warning, TextBlock.TextProperty, () => L.T(audioMessage) + "\n" + L.T(keepSources.IsChecked == true
            ? "合并成功后，原会议和录音仍保留。"
            : "合并成功后将删除原会议和录音，无法撤销。") + "\n" + L.T("新记录不包含原纪要，可以重新生成。"));
        SetWarning();
        keepSources.IsCheckedChanged += (_, _) => SetWarning();

        body.Children.Add(new Border
        {
            Background = Palette.WarnSoft, BorderBrush = Palette.WarnBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8),
            Child = warning,
        });
        var ok = Btn(() => L.T("确认合并"), "primary", () =>
        {
            var title = string.IsNullOrWhiteSpace(titleBox.Text) ? preview.SuggestedTitle : titleBox.Text.Trim();
            Finish(new MergeSessionsResult(title, generate.IsChecked == true, keepSources.IsChecked == true));
        });
        body.Children.Add(Buttons(CancelButton(), ok));
        SetBody(body);
        Opened += (_, _) => { titleBox.Focus(); titleBox.SelectAll(); };
    }
}
