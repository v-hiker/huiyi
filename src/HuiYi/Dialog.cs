using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// The app's own confirmation box, in its look (the system MessageBox is grey and dated): a card with
/// an icon, a title, one or two lines of explanation, and action buttons.
public sealed class Dialog : Window
{
    private bool confirmed;
    private bool alternateChosen;

    /// Asks a yes/no question over `owner`. `danger`: the action can't be undone (red button).
    public static bool Confirm(Window? owner, string title, string message, string confirm = "确定", bool danger = false,
        bool preferCancel = false)
    {
        var d = new Dialog(title, message, confirm, danger, preferCancel: preferCancel) { Owner = owner?.IsVisible == true ? owner : null };
        if (d.Owner == null) d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        d.ShowDialog();
        return d.confirmed;
    }

    internal static bool? ConfirmMeetingDeletion(Window owner, string title, string message)
    {
        var dialog = MeetingDeletion(title, message);
        dialog.Owner = owner;
        dialog.ShowDialog();
        return dialog.confirmed ? true : dialog.alternateChosen ? false : null;
    }

    internal static Dialog MeetingDeletion(string title, string message) => new(title, message,
        L.T("另存录音并删除会议"), danger: true, alternate: L.T("连录音一起删除"));

    internal static Dialog EndMeeting(Action onConfirmed) => new("结束当前会议？",
        "确认后将停止收听并保存本场记录。", "结束会议", danger: false, onConfirmed: onConfirmed);

    private Dialog(string title, string message, string confirm, bool danger, string? alternate = null,
        Action? onConfirmed = null, bool preferCancel = false)
    {
        var safeDefault = onConfirmed != null;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Title = title;

        var accent = danger ? Color.FromRgb(0xE5, 0x48, 0x4D) : Color.FromRgb(0x4F, 0x5B, 0xD5);
        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(0x1F, accent.R, accent.G, accent.B)),
            Child = new TextBlock
            {
                Text = danger ? "" : "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18, Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0), Width = safeDefault ? 350 : alternate == null ? 300 : 490 };
        var heading = new TextBlock
        {
            Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
            Foreground = Theme.Ink,
        };
        text.Children.Add(heading);
        var description = new TextBlock
        {
            Text = message, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 21,
            Foreground = Theme.Grey,
        };
        text.Children.Add(description);

        var top = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(text);

        var ok = new Button
        {
            Content = confirm, Style = (Style)Application.Current.FindResource(safeDefault ? "Btn" : danger && alternate == null ? "DangerBtn" : "PrimaryBtn"),
            Padding = new Thickness(18, 6, 18, 6), IsDefault = !safeDefault && !preferCancel && alternate == null,
        };
        void Accept()
        {
            confirmed = true;
            Close();
            onConfirmed?.Invoke();
        }
        ok.Click += (_, _) => Accept();
        var cancel = UiText.Bind(new Button
        {
            Style = (Style)Application.Current.FindResource(safeDefault ? "PrimaryBtn" : "Btn"), Padding = new Thickness(18, 6, 18, 6),
            Margin = new Thickness(0, 0, 8, 0), IsCancel = !safeDefault, IsDefault = safeDefault || preferCancel || alternate != null,
        }, ("Content", () => L.T(safeDefault ? "继续记录" : "取消")));
        if (safeDefault)
        {
            UiText.Set(this, nameof(Title), () => L.T(title));
            UiText.Set(heading, nameof(TextBlock.Text), () => L.T(title));
            UiText.Set(description, nameof(TextBlock.Text), () => L.T(message));
            UiText.Set(ok, nameof(ContentControl.Content), () => L.T(confirm));
            cancel.Click += (_, _) => Close();
            var close = UiText.Bind(new Button
            {
                Content = "×", Style = (Style)Application.Current.FindResource("Btn"), IsTabStop = false,
                Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 0, 0, 0),
            }, ("ToolTip", () => L.T("关闭")));
            close.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
                new System.Windows.Data.Binding(nameof(ToolTip)) { Source = close });
            close.Click += (_, _) => Close();
            DockPanel.SetDock(close, Dock.Right);
            top.Children.Insert(1, close);
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (e.IsRepeat) return;
                    if (ok.IsKeyboardFocused) Accept();
                    else Close();
                }
            };
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(cancel);
        if (alternate != null)
        {
            var discard = new Button
            {
                Content = alternate, Style = (Style)Application.Current.FindResource("DangerBtn"),
                Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(0, 0, 8, 0),
            };
            discard.Click += (_, _) => { alternateChosen = true; Close(); };
            buttons.Children.Add(discard);
        }
        buttons.Children.Add(ok);

        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(buttons);
        Content = new Border
        {
            Background = Theme.Surface, CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 20, 22, 18), Margin = new Thickness(16),
            BorderBrush = Theme.Line, BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.18, Color = Color.FromRgb(0x1B, 0x14, 0x60) },
            Child = body,
        };
        // Drag it by the card, like any window.
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        Loaded += (_, _) => (safeDefault || preferCancel || alternate != null ? cancel : ok).Focus();
    }

    /// Developer snapshot: the box as it would open.
    public static Window ForSnapshot(string title, string message, string confirm, bool danger) => new Dialog(title, message, confirm, danger);
}
