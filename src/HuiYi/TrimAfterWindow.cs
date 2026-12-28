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

/// Sentence-anchored confirmation dialog for deleting trailing transcript lines and/or trimming
/// the local recording from that point onward — without requiring manual timestamp input.
public sealed class TrimAfterWindow : Window
{
    private readonly double cutoffSeconds;
    private readonly string? anchorLineId;
    private readonly bool canDeleteLines;
    private readonly bool canTrimAudio;
    private readonly CheckBox? deleteLinesCheck;
    private readonly CheckBox? trimAudioCheck;
    private readonly Button confirmBtn;
    private TrimAfterChoice? result;

    public static TrimAfterChoice? Ask(
        Window owner,
        IReadOnlyList<TranscriptLine> sessionLines,
        double cutoffSeconds,
        string? anchorLineId,
        string? anchorSpeaker,
        string? anchorTimeLabel,
        bool hasAudio,
        double audioDurationSeconds,
        bool defaultTrimAudio)
    {
        var w = new TrimAfterWindow(
            sessionLines,
            cutoffSeconds,
            anchorLineId,
            anchorSpeaker,
            anchorTimeLabel,
            hasAudio,
            audioDurationSeconds,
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
        double cutoffSeconds,
        string? anchorLineId,
        string? anchorSpeaker,
        string? anchorTimeLabel,
        bool hasAudio,
        double audioDurationSeconds,
        bool defaultTrimAudio)
    {
        this.cutoffSeconds = Math.Max(0, cutoffSeconds);
        this.anchorLineId = anchorLineId;

        var affected = SessionStore.LinesAtOrAfter(sessionLines, this.cutoffSeconds, anchorLineId);
        canDeleteLines = affected.Count > 0;
        canTrimAudio = hasAudio && (this.cutoffSeconds <= 0.1 || audioDurationSeconds <= 0 || this.cutoffSeconds < audioDurationSeconds - 0.1);

        var titleText = canDeleteLines ? L.T("从此句删至末尾") : L.T("截断后续录音");

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Title = titleText;

        var body = new StackPanel { Width = 468 };

        body.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
        });

        var anchorCard = new Border
        {
            Background = Theme.SurfaceRaised,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 14, 0, 0),
        };
        var anchorStack = new StackPanel();
        if (canDeleteLines)
        {
            var first = affected[0];
            var timeLabel = !string.IsNullOrWhiteSpace(anchorTimeLabel) ? anchorTimeLabel : TranscriptExport.Clock(first.T);
            var metaLeft = !string.IsNullOrWhiteSpace(anchorSpeaker) ? $"{anchorSpeaker} · {timeLabel}" : timeLabel;

            var metaRow = new DockPanel();
            var countText = new TextBlock
            {
                Text = L.F("共 {0} 句", affected.Count),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Danger,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(countText, Dock.Right);
            metaRow.Children.Add(countText);
            metaRow.Children.Add(new TextBlock
            {
                Text = metaLeft,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            anchorStack.Children.Add(metaRow);

            var snippet = first.Src.Replace('\r', ' ').Replace('\n', ' ').Trim();
            anchorStack.Children.Add(new TextBlock
            {
                Text = snippet,
                FontSize = 13,
                Foreground = Theme.Ink,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 40,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }
        else
        {
            anchorStack.Children.Add(new TextBlock
            {
                Text = L.F("起始进度：{0}", TranscriptExport.Clock(this.cutoffSeconds)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
            });
        }
        anchorCard.Child = anchorStack;
        body.Children.Add(anchorCard);

        var clock = TranscriptExport.Clock(this.cutoffSeconds);
        if (canDeleteLines && canTrimAudio)
        {
            var optionsStack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            deleteLinesCheck = new CheckBox
            {
                Content = L.F("同时删除该句及之后的逐字稿（共 {0} 句）", affected.Count),
                FontSize = 13,
                Foreground = Theme.Ink,
                IsChecked = true,
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            deleteLinesCheck.Click += (_, _) => UpdateConfirmState();
            optionsStack.Children.Add(deleteLinesCheck);

            var audioText = this.cutoffSeconds <= 0.1
                ? (audioDurationSeconds > 0
                    ? L.F("删除本场全部本地录音（共 {0}）", TranscriptExport.Clock(audioDurationSeconds))
                    : L.T("删除本场全部本地录音"))
                : (audioDurationSeconds > 0
                    ? L.F("同时截断 {0} 之后的本地录音（保留 00:00 – {0}，删去后 {1}）",
                        clock,
                        TranscriptExport.Clock(Math.Max(0, audioDurationSeconds - this.cutoffSeconds)))
                    : L.F("同时截断 {0} 之后的本地录音", clock));

            trimAudioCheck = new CheckBox
            {
                Content = audioText,
                FontSize = 13,
                Foreground = Theme.Ink,
                IsChecked = defaultTrimAudio,
                Margin = new Thickness(0, 10, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
            };
            trimAudioCheck.Click += (_, _) => UpdateConfirmState();
            optionsStack.Children.Add(trimAudioCheck);

            body.Children.Add(optionsStack);
        }
        else if (canDeleteLines)
        {
            body.Children.Add(new TextBlock
            {
                Text = L.F("将删除此句及之后的共 {0} 句逐字稿，删除后无法恢复。", affected.Count),
                FontSize = 12.5,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            });
        }
        else if (canTrimAudio)
        {
            var audioSummary = this.cutoffSeconds <= 0.1
                ? (audioDurationSeconds > 0
                    ? L.F("将删除本场全部本地录音（共 {0}），删除后无法恢复。", TranscriptExport.Clock(audioDurationSeconds))
                    : L.T("将删除本场全部本地录音，删除后无法恢复。"))
                : (audioDurationSeconds > 0
                    ? L.F("将截断 {0} 之后的本地录音（保留 00:00 – {0}，删去后 {1}），操作后无法恢复。",
                        clock,
                        TranscriptExport.Clock(Math.Max(0, audioDurationSeconds - this.cutoffSeconds)))
                    : L.F("将截断 {0} 之后的本地录音，操作后无法恢复。", clock));

            body.Children.Add(new TextBlock
            {
                Text = audioSummary,
                FontSize = 12.5,
                Foreground = Theme.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            });
        }

        var cancelBtn = new Button
        {
            Content = L.T("取消"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(18, 6, 18, 6),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
        };

        confirmBtn = new Button
        {
            Content = L.T("确认删除"),
            Style = (Style)Application.Current.FindResource("DangerBtn"),
            Padding = new Thickness(18, 6, 18, 6),
            IsEnabled = canDeleteLines || canTrimAudio,
        };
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
        Loaded += (_, _) => confirmBtn.Focus();
    }

    private void UpdateConfirmState()
    {
        var delLines = deleteLinesCheck != null ? deleteLinesCheck.IsChecked == true : canDeleteLines;
        var trimAudio = trimAudioCheck != null ? trimAudioCheck.IsChecked == true : canTrimAudio;
        confirmBtn.IsEnabled = delLines || trimAudio;
    }

    private void TryConfirm()
    {
        if (!confirmBtn.IsEnabled) return;
        var delLines = deleteLinesCheck != null ? deleteLinesCheck.IsChecked == true : canDeleteLines;
        var trimAudio = trimAudioCheck != null ? trimAudioCheck.IsChecked == true : canTrimAudio;
        if (!delLines && !trimAudio) return;
        result = new TrimAfterChoice(cutoffSeconds, anchorLineId, delLines, trimAudio);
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
