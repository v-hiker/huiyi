using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// Modal dialog for manually inserting or template-pasting missing transcript content into a meeting.
public sealed class InsertLinesWindow : Window
{
    private readonly TextBox timeBox;
    private readonly ComboBox speakerBox;
    private readonly CheckBox templateCheck;
    private readonly TextBox contentBox;
    private readonly Button insertBtn;
    private readonly double fallbackSeconds;
    private List<TranscriptInsertEntry>? parsedResult;

    private sealed record SpeakerChoice(string Speaker, int? Voice, string Label);

    public static List<TranscriptInsertEntry>? Ask(Window owner, Session session, SpeakerDisplayMode defaultDisplay)
    {
        var w = new InsertLinesWindow(session, defaultDisplay) { Owner = owner?.IsVisible == true ? owner : null };
        if (w.Owner == null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w.parsedResult;
    }

    private InsertLinesWindow(Session session, SpeakerDisplayMode defaultDisplay)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        UiText.Set(this, "Title", () => L.T("补录逐字稿内容"));

        fallbackSeconds = session.Lines.Count > 0
            ? Math.Round((session.Lines[^1].End ?? session.Lines[^1].T) + 1.0, 0)
            : 0;

        var ink = Theme.Ink;
        var muted = Theme.Grey;

        var body = new StackPanel { Width = 504 };
        body.Children.Add(new TextBlock
        {
            Text = L.T("补录逐字稿内容"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = ink,
        });
        body.Children.Add(new TextBlock
        {
            Text = L.T("可手工补录中断期间遗漏的发言，支持按「发言人: 内容」每行一句批量插入，随后可重新生成 AI 纪要。"),
            FontSize = 12,
            Foreground = muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 14),
        });

        // Row: start timestamp + default speaker
        var metaGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(145) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        metaGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var timePanel = new StackPanel();
        timePanel.Children.Add(new TextBlock { Text = L.T("插入时间点"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = muted, Margin = new Thickness(0, 0, 0, 5) });
        timeBox = new TextBox
        {
            Text = TranscriptExport.Clock(fallbackSeconds),
            Style = (Style)Application.Current.FindResource("Field"),
            Padding = new Thickness(10, 6, 10, 6),
            ToolTip = L.T("格式如 05:20 或 1:02:15（相对会议开始时间）"),
        };
        timePanel.Children.Add(timeBox);
        Grid.SetColumn(timePanel, 0);
        metaGrid.Children.Add(timePanel);

        var spPanel = new StackPanel();
        spPanel.Children.Add(new TextBlock { Text = L.T("默认发言人"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = muted, Margin = new Thickness(0, 0, 0, 5) });
        var choices = BuildSpeakerChoices(session, defaultDisplay);
        speakerBox = new ComboBox { DisplayMemberPath = "Label", ItemsSource = choices, SelectedIndex = 0 };
        spPanel.Children.Add(speakerBox);
        Grid.SetColumn(spPanel, 2);
        metaGrid.Children.Add(spPanel);
        body.Children.Add(metaGrid);

        templateCheck = new CheckBox
        {
            Content = L.T("自动识别每行「发言人: 内容」及行首时间（如 [05:20] 张三: ...）"),
            IsChecked = true,
            FontSize = 12,
            Foreground = ink,
            Margin = new Thickness(0, 0, 0, 10),
        };
        body.Children.Add(templateCheck);

        body.Children.Add(new TextBlock
        {
            Text = L.T("补录文本"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = muted,
            Margin = new Thickness(0, 0, 0, 5),
        });
        contentBox = new TextBox
        {
            Style = (Style)Application.Current.FindResource("Field"),
            Tag = L.T("例如：\n张三: 刚才断电期间确定下周三发布\n李四: 我这边负责联调测试"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 136,
            MaxHeight = 260,
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 16),
        };
        body.Children.Add(contentBox);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = L.T("取消"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(16, 6, 16, 6),
            Margin = new Thickness(0, 0, 8, 0),
        };
        cancelBtn.Click += (_, _) => Close();
        insertBtn = new Button
        {
            Content = L.T("插入逐字稿"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(18, 6, 18, 6),
            IsEnabled = false,
        };
        insertBtn.Click += (_, _) => Commit();
        actions.Children.Add(cancelBtn);
        actions.Children.Add(insertBtn);
        body.Children.Add(actions);

        contentBox.TextChanged += (_, _) => insertBtn.IsEnabled = !string.IsNullOrWhiteSpace(contentBox.Text);

        var card = new Border
        {
            Background = Theme.Surface,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 20, 22, 18),
            Margin = new Thickness(16),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.14, Color = Colors.Black },
            Child = body,
        };
        card.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Content = card;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && insertBtn.IsEnabled)
            {
                Commit();
                e.Handled = true;
            }
        };
        Loaded += (_, _) => contentBox.Focus();
    }

    private static List<SpeakerChoice> BuildSpeakerChoices(Session session, SpeakerDisplayMode defaultDisplay)
    {
        var list = new List<SpeakerChoice>
        {
            new("them", null, L.T("发言人（默认）")),
            new("me", null, L.T("我")),
        };
        var mode = SpeakerLabels.DisplayModeOf(session, defaultDisplay);
        var names = SpeakerLabels.Names(session);
        foreach (var (voice, num) in SpeakerLabels.VoiceNumbers(session).OrderBy(kv => kv.Value))
        {
            var label = SpeakerLabels.Format(num, names.GetValueOrDefault(num), mode, n => L.F("发言人 {0}", n));
            list.Add(new SpeakerChoice("them", voice, label));
        }
        return list;
    }

    private void Commit()
    {
        var choice = speakerBox.SelectedItem as SpeakerChoice ?? new SpeakerChoice("them", null, "");
        var startT = TranscriptInsert.ParseTimestamp(timeBox.Text, fallbackSeconds);
        var entries = TranscriptInsert.Parse(
            contentBox.Text,
            startT,
            defaultSpeaker: choice.Speaker,
            defaultVoice: choice.Voice,
            parseSpeakerPrefix: templateCheck.IsChecked == true);
        if (entries.Count == 0) return;
        parsedResult = entries;
        Close();
    }
}
