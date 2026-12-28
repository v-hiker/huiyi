using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// Action chosen in `LineEditWindow`.
public enum LineEditAction { Save, DeleteSingle, DeleteToEnd, PickRangeEnd }

/// Result from `LineEditWindow.Ask`: either saving edited source/translation text or deleting.
/// When `Dst` is null, the translation box was not shown and the existing translation should stay untouched;
/// when `Dst` is empty string, the user cleared the translation box.
public sealed record LineEditResult(LineEditAction Action, string Src, string? Dst)
{
    public bool Deleted => Action == LineEditAction.DeleteSingle;
}

/// Lightweight modal dialog for editing or deleting a single transcript line (or starting range/tail deletion).
public sealed class LineEditWindow : Window
{
    private readonly TextBox srcBox;
    private readonly TextBox? dstBox;
    private readonly Button saveBtn;
    private LineEditResult? result;

    /// Opens the editor over `owner`. Returns the user's edit/delete choice, or null when cancelled.
    public static LineEditResult? Ask(Window owner, string speakerLabel, string timeText, string src, string? dst, int trailingLineCount = 1)
    {
        var w = new LineEditWindow(speakerLabel, timeText, src, dst, trailingLineCount) { Owner = owner?.IsVisible == true ? owner : null };
        if (w.Owner == null) w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w.result;
    }

    /// Shared confirmation dialog for deleting a single transcript line.
    public static bool ConfirmDelete(Window owner) =>
        Dialog.Confirm(owner, L.T("删除此句？"), L.T("这句逐字稿将从本场会议中删除，删除后无法恢复。"), L.T("删除"), danger: true);

    /// Developer snapshot: the editor card as it would open.
    public static Window ForSnapshot(string speakerLabel, string timeText, string src, string? dst, int trailingLineCount = 1) =>
        new LineEditWindow(speakerLabel, timeText, src, dst, trailingLineCount);

    private LineEditWindow(string speakerLabel, string timeText, string src, string? dst, int trailingLineCount = 1)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        UiText.Set(this, "Title", () => L.T("编辑逐字稿"));

        var ink = Theme.Ink;
        var muted = Theme.Muted;
        var dangerInk = Theme.Danger;

        var body = new StackPanel { Width = 516 };

        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("编辑逐字稿"), FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = ink,
        }, ("Text", () => L.T("编辑逐字稿"))));

        var meta = string.IsNullOrWhiteSpace(speakerLabel) ? timeText
            : string.IsNullOrWhiteSpace(timeText) ? speakerLabel
            : $"{speakerLabel} · {timeText}";
        if (!string.IsNullOrWhiteSpace(meta))
        {
            body.Children.Add(new TextBlock
            {
                Text = meta, FontSize = 12, Foreground = muted, Margin = new Thickness(0, 4, 0, 14),
            });
        }

        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("原文"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = muted,
            Margin = new Thickness(0, 0, 0, 6),
        }, ("Text", () => L.T("原文"))));

        srcBox = UiText.Bind(new TextBox
        {
            Text = src ?? "",
            Style = (Style)Application.Current.FindResource("Field"),
            Tag = L.T("输入原文内容"),
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MinHeight = 76,
            MaxHeight = 180,
            VerticalContentAlignment = VerticalAlignment.Top,
            FontSize = 13.5,
        }, ("Tag", () => L.T("输入原文内容")));
        body.Children.Add(srcBox);

        if (!string.IsNullOrEmpty(dst))
        {
            body.Children.Add(UiText.Bind(new TextBlock
            {
                Text = L.T("译文"), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = muted,
                Margin = new Thickness(0, 12, 0, 6),
            }, ("Text", () => L.T("译文"))));

            dstBox = UiText.Bind(new TextBox
            {
                Text = dst,
                Style = (Style)Application.Current.FindResource("Field"),
                Tag = L.T("留空可清除译文"),
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                MinHeight = 64,
                MaxHeight = 160,
                VerticalContentAlignment = VerticalAlignment.Top,
                FontSize = 13,
            }, ("Tag", () => L.T("留空可清除译文")));
            body.Children.Add(dstBox);
        }

        var delBtn = UiText.Bind(new Button
        {
            Content = L.T("删除此句"),
            Style = (Style)Application.Current.FindResource("DeleteBtn"),
            Foreground = dangerInk,
            Padding = new Thickness(10, 6, 12, 6),
        }, ("Content", () => L.T("删除此句")));
        delBtn.Click += (_, _) =>
        {
            if (!ConfirmDelete(this)) return;
            result = new LineEditResult(LineEditAction.DeleteSingle, "", null);
            Close();
        };

        var rangeBtn = UiText.Bind(new Button
        {
            Content = L.T("删至某句…"),
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            Foreground = muted,
            FontSize = 12.5,
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = L.T("回到逐字稿并点击结束句，删除该段内容"),
        }, ("Content", () => L.T("删至某句…")), ("ToolTip", () => L.T("回到逐字稿并点击结束句，删除该段内容")));
        rangeBtn.Click += (_, _) =>
        {
            result = new LineEditResult(LineEditAction.PickRangeEnd, "", null);
            Close();
        };

        var leftButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftButtons.Children.Add(delBtn);
        leftButtons.Children.Add(rangeBtn);

        if (trailingLineCount > 1)
        {
            var toEndBtn = UiText.Bind(new Button
            {
                Content = L.T("删至末尾"),
                Style = (Style)Application.Current.FindResource("GhostBtn"),
                Foreground = dangerInk,
                FontSize = 12.5,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(2, 0, 0, 0),
                ToolTip = L.F("删除此句及之后共 {0} 句", trailingLineCount),
            }, ("Content", () => L.T("删至末尾")), ("ToolTip", () => L.F("删除此句及之后共 {0} 句", trailingLineCount)));
            toEndBtn.Click += (_, _) =>
            {
                result = new LineEditResult(LineEditAction.DeleteToEnd, "", null);
                Close();
            };
            leftButtons.Children.Add(toEndBtn);
        }

        saveBtn = UiText.Bind(new Button
        {
            Content = L.T("保存"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(18, 6, 18, 6),
            IsEnabled = !string.IsNullOrWhiteSpace(srcBox.Text),
            ToolTip = "Ctrl+Enter",
        }, ("Content", () => L.T("保存")));
        saveBtn.Click += (_, _) => TrySave();
        srcBox.TextChanged += (_, _) => saveBtn.IsEnabled = !string.IsNullOrWhiteSpace(srcBox.Text);

        var cancelBtn = UiText.Bind(new Button
        {
            Content = L.T("取消"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(18, 6, 18, 6),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true,
        }, ("Content", () => L.T("取消")));

        var rightButtons = new StackPanel { Orientation = Orientation.Horizontal };
        rightButtons.Children.Add(cancelBtn);
        rightButtons.Children.Add(saveBtn);

        var footer = new DockPanel { Margin = new Thickness(0, 18, 0, 0), LastChildFill = false };
        DockPanel.SetDock(leftButtons, Dock.Left);
        DockPanel.SetDock(rightButtons, Dock.Right);
        footer.Children.Add(leftButtons);
        footer.Children.Add(rightButtons);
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
                TrySave();
            }
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInsideInteractive(e.OriginalSource as DependencyObject))
                DragMove();
        };
        Loaded += (_, _) =>
        {
            srcBox.Focus();
            srcBox.CaretIndex = srcBox.Text.Length;
        };
    }

    private void TrySave()
    {
        var cleanSrc = srcBox.Text.Trim();
        if (cleanSrc.Length == 0) return;
        // Pass "" when the translation field was shown and cleared so SessionStore removes Dst;
        // pass null when the field wasn't shown so Dst stays untouched.
        var cleanDst = dstBox != null ? dstBox.Text.Trim() : null;
        result = new LineEditResult(LineEditAction.Save, cleanSrc, cleanDst);
        Close();
    }

    private static bool IsInsideInteractive(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is TextBoxBase or ButtonBase) return true;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }
}
