using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// Result from `TrimAfterWindow.Ask`: cutoff timestamp (and optional anchor line id) plus which
/// artifacts (transcript lines and/or local audio file) should be trimmed from that point onward.
public sealed record TrimAfterChoice(double CutoffSeconds, string? AnchorLineId, bool DeleteLines, bool TrimAudio);

/// Lightweight modal dialog for trimming transcript lines and/or local recording from a time point onward.
public sealed class TrimAfterWindow : Window
{
    private readonly IReadOnlyList<TranscriptLine> sessionLines;
    private readonly bool hasAudio;
    private readonly double audioDurationSeconds;
    private readonly TextBox timeBox;
    private readonly TextBlock errorText;
    private readonly CheckBox deleteLinesCheck;
    private readonly TextBlock linePreviewText;
    private readonly CheckBox? trimAudioCheck;
    private readonly Button confirmBtn;
    private string? activeAnchorLineId;
    private double? exactCutoffSeconds;
    private bool userWantsDeleteLines = true;
    private bool userWantsTrimAudio;
    private bool suppressTextChanged;
    private TrimAfterChoice? result;

    public static TrimAfterChoice? Ask(
        Window owner,
        IReadOnlyList<TranscriptLine> sessionLines,
        double initialCutoffSeconds,
        string? anchorLineId,
        bool hasAudio,
        double audioDurationSeconds,
        double currentAudioPositionSeconds,
        bool defaultTrimAudio)
    {
        var w = new TrimAfterWindow(
            sessionLines,
            initialCutoffSeconds,
            anchorLineId,
            hasAudio,
            audioDurationSeconds,
            currentAudioPositionSeconds,
            defaultTrimAudio)
        {
            Owner = owner?.IsVisible == true ? owner : null,
        };
        if (w.Owner == null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w.result;
    }

    private TrimAfterWindow(
        IReadOnlyList<TranscriptLine> sessionLines,
        double initialCutoffSeconds,
        string? anchorLineId,
        bool hasAudio,
        double audioDurationSeconds,
        double currentAudioPositionSeconds,
        bool defaultTrimAudio)
    {
        this.sessionLines = sessionLines;
        this.hasAudio = hasAudio;
        this.audioDurationSeconds = audioDurationSeconds;
        activeAnchorLineId = anchorLineId;
        exactCutoffSeconds = Math.Max(0, initialCutoffSeconds);
        userWantsTrimAudio = defaultTrimAudio;

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        UiText.Set(this, "Title", () => L.T("按时间节点截断后续内容"));

        var body = new StackPanel { Width = 480 };

        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("按时间节点截断后续内容"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
        }, ("Text", () => L.T("按时间节点截断后续内容"))));

        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("从指定时间点起清理不再需要的末尾片段，操作后无法恢复。"),
            FontSize = 12.5,
            Foreground = Theme.Muted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 14),
        }, ("Text", () => L.T("从指定时间点起清理不再需要的末尾片段，操作后无法恢复。"))));

        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("起始时间点"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Muted,
            Margin = new Thickness(0, 0, 0, 6),
        }, ("Text", () => L.T("起始时间点"))));

        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        timeBox = new TextBox
        {
            Text = TranscriptExport.Clock(Math.Max(0, initialCutoffSeconds)),
            Style = (Style)Application.Current.FindResource("Field"),
            Width = 128,
            FontSize = 13.5,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        timeBox.TextChanged += (_, _) =>
        {
            if (suppressTextChanged) return;
            activeAnchorLineId = null;
            exactCutoffSeconds = null;
            RefreshPreview();
        };
        timeRow.Children.Add(timeBox);

        timeRow.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("格式 mm:ss 或 h:mm:ss"),
            FontSize = 11.5,
            Foreground = Theme.Faint,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        }, ("Text", () => L.T("格式 mm:ss 或 h:mm:ss"))));

        if (hasAudio && currentAudioPositionSeconds > 0.1)
        {
            var usePosBtn = new Button
            {
                Content = L.F("用当前进度 ({0})", TranscriptExport.Clock(currentAudioPositionSeconds)),
                Style = (Style)Application.Current.FindResource("GhostBtn"),
                FontSize = 11.5,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            usePosBtn.Click += (_, _) =>
            {
                suppressTextChanged = true;
                activeAnchorLineId = null;
                exactCutoffSeconds = currentAudioPositionSeconds;
                timeBox.Text = TranscriptExport.Clock(currentAudioPositionSeconds);
                suppressTextChanged = false;
                RefreshPreview();
            };
            timeRow.Children.Add(usePosBtn);
        }
        body.Children.Add(timeRow);

        errorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Theme.Danger,
            Margin = new Thickness(0, 6, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(errorText);

        var optionsCard = new Border
        {
            Background = Theme.SurfaceRaised,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 14, 0, 0),
        };
        var optionsStack = new StackPanel();

        deleteLinesCheck = new CheckBox
        {
            FontSize = 13,
            Foreground = Theme.Ink,
            IsChecked = true,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        deleteLinesCheck.Click += (_, _) =>
        {
            userWantsDeleteLines = deleteLinesCheck.IsChecked == true;
            UpdateConfirmState();
        };
        optionsStack.Children.Add(deleteLinesCheck);

        linePreviewText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Theme.Faint,
            Margin = new Thickness(22, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        optionsStack.Children.Add(linePreviewText);

        if (hasAudio)
        {
            trimAudioCheck = new CheckBox
            {
                FontSize = 13,
                Foreground = Theme.Ink,
                IsChecked = defaultTrimAudio,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            trimAudioCheck.Click += (_, _) =>
            {
                userWantsTrimAudio = trimAudioCheck.IsChecked == true;
                UpdateConfirmState();
            };
            optionsStack.Children.Add(trimAudioCheck);
        }

        optionsCard.Child = optionsStack;
        body.Children.Add(optionsCard);

        var cancelBtn = UiText.Bind(new Button
        {
            Content = L.T("取消"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(18, 6, 18, 6),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
        }, ("Content", () => L.T("取消")));

        confirmBtn = UiText.Bind(new Button
        {
            Content = L.T("确认删除"),
            Style = (Style)Application.Current.FindResource("DangerBtn"),
            Padding = new Thickness(18, 6, 18, 6),
        }, ("Content", () => L.T("确认删除")));
        confirmBtn.Click += (_, _) => TryConfirm();

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0),
        };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(confirmBtn);
        body.Children.Add(footer);

        Content = new Border
        {
            Background = Theme.Surface,
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22, 20, 22, 18),
            Margin = new Thickness(16),
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.18, Color = Color.FromRgb(0x1B, 0x14, 0x60) },
            Child = body,
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                TryConfirm();
            }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInsideInteractive(e.OriginalSource as DependencyObject))
                DragMove();
        };
        Loaded += (_, _) =>
        {
            RefreshPreview();
            timeBox.Focus();
            timeBox.SelectAll();
        };
    }

    private bool TryParseCutoff(out double cutoff)
    {
        if (exactCutoffSeconds is { } exact)
        {
            cutoff = exact;
            return true;
        }
        return TranscriptExport.TryParseClock(timeBox.Text, out cutoff);
    }

    private void RefreshPreview()
    {
        if (!TryParseCutoff(out var cutoff))
        {
            errorText.Text = L.T("请输入有效时间，如 12:30 或 1:42:06");
            errorText.Visibility = Visibility.Visible;

            deleteLinesCheck.IsEnabled = false;
            deleteLinesCheck.IsChecked = false;
            deleteLinesCheck.Content = L.T("删除该时间点及之后的逐字稿");
            linePreviewText.Visibility = Visibility.Collapsed;

            if (trimAudioCheck != null)
            {
                trimAudioCheck.IsEnabled = false;
                trimAudioCheck.IsChecked = false;
                trimAudioCheck.Content = L.T("截断该时间点之后的本地录音");
            }
            UpdateConfirmState(validTime: false);
            return;
        }

        errorText.Visibility = Visibility.Collapsed;
        var affected = SessionStore.LinesAtOrAfter(sessionLines, cutoff, activeAnchorLineId);
        if (affected.Count > 0)
        {
            deleteLinesCheck.IsEnabled = true;
            deleteLinesCheck.IsChecked = userWantsDeleteLines;
            deleteLinesCheck.Content = L.F("删除该时间点及之后的逐字稿（共 {0} 句）", affected.Count);
            var first = affected[0];
            var snippet = first.Src.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (snippet.Length > 34) snippet = snippet[..34] + "…";
            linePreviewText.Text = L.F("起始句：{0} · {1}", TranscriptExport.Clock(first.T), snippet);
            linePreviewText.Visibility = Visibility.Visible;
        }
        else
        {
            deleteLinesCheck.IsEnabled = false;
            deleteLinesCheck.IsChecked = false;
            deleteLinesCheck.Content = L.T("此后无逐字稿可删除");
            linePreviewText.Visibility = Visibility.Collapsed;
        }

        if (trimAudioCheck != null)
        {
            if (cutoff <= 0.1)
            {
                trimAudioCheck.IsEnabled = true;
                trimAudioCheck.IsChecked = userWantsTrimAudio;
                trimAudioCheck.Content = audioDurationSeconds > 0
                    ? L.F("删除本场全部本地录音（共 {0}）", TranscriptExport.Clock(audioDurationSeconds))
                    : L.T("删除本场全部本地录音");
            }
            else if (audioDurationSeconds <= 0 || cutoff < audioDurationSeconds - 0.1)
            {
                trimAudioCheck.IsEnabled = true;
                trimAudioCheck.IsChecked = userWantsTrimAudio;
                trimAudioCheck.Content = audioDurationSeconds > 0
                    ? L.F("截断该时间点之后的本地录音（保留 00:00 – {0}，删去后 {1}）",
                        TranscriptExport.Clock(cutoff),
                        TranscriptExport.Clock(Math.Max(0, audioDurationSeconds - cutoff)))
                    : L.F("截断该时间点之后的本地录音（保留 00:00 – {0}）", TranscriptExport.Clock(cutoff));
            }
            else
            {
                trimAudioCheck.IsEnabled = false;
                trimAudioCheck.IsChecked = false;
                trimAudioCheck.Content = L.F("本地录音总长 {0}，该时间点后无录音可截断", TranscriptExport.Clock(audioDurationSeconds));
            }
        }

        UpdateConfirmState(validTime: true);
    }

    private void UpdateConfirmState(bool? validTime = null)
    {
        var okTime = validTime ?? TryParseCutoff(out _);
        var anyAction = (deleteLinesCheck.IsEnabled && deleteLinesCheck.IsChecked == true)
            || (trimAudioCheck is { IsEnabled: true, IsChecked: true });
        confirmBtn.IsEnabled = okTime && anyAction;
    }

    private void TryConfirm()
    {
        if (!confirmBtn.IsEnabled || !TryParseCutoff(out var cutoff)) return;
        var delLines = deleteLinesCheck.IsEnabled && deleteLinesCheck.IsChecked == true;
        var trimAudio = trimAudioCheck is { IsEnabled: true, IsChecked: true };
        if (!delLines && !trimAudio) return;
        result = new TrimAfterChoice(cutoff, activeAnchorLineId, delLines, trimAudio);
        Close();
    }

    private static bool IsInsideInteractive(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is TextBoxBase or ButtonBase or CheckBox) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
