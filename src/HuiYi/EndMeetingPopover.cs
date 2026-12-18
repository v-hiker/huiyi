using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// 结束会议's confirmation as a small card under the button that asked, so the eye doesn't have to
/// jump to the middle of the screen. Same choices as the centered box: 继续记录 is the safe default
/// (Enter, Esc, a click anywhere else), 结束会议 ends the meeting. Modeless and topmost, so an
/// automatic end counting down on the live panel can still be cancelled.
internal sealed class EndMeetingPopover : Window
{
    // The card sits inside a transparent margin that holds its shadow.
    private const double Shadow = 14;
    private const double Gap = 6;

    private readonly FrameworkElement? anchor;
    private readonly Window? anchorWindow;
    private bool closing;

    /// The popover went away because the anchor itself was pressed: that press is a "close", not a new ask.
    public bool ClosedByAnchorPress { get; private set; }
    public FrameworkElement? Anchor => anchor;

    public EndMeetingPopover(FrameworkElement? anchor, Action onConfirmed)
    {
        this.anchor = anchor;
        anchorWindow = anchor == null ? null : GetWindow(anchor);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        UiText.Set(this, nameof(Title), () => L.T("结束当前会议？"));

        var heading = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        UiText.Set(heading, nameof(TextBlock.Text), () => L.T("结束当前会议？"));
        var description = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), LineHeight = 19 };
        description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        UiText.Set(description, nameof(TextBlock.Text), () => L.T("确认后将停止收听并保存本场记录。"));

        var keep = UiText.Bind(new Button
        {
            Style = (Style)Application.Current.FindResource("PrimaryBtn"), Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(0, 0, 8, 0), IsDefault = true,
        }, ("Content", () => L.T("继续记录")));
        var end = UiText.Bind(new Button
        {
            Style = (Style)Application.Current.FindResource("Btn"), Padding = new Thickness(14, 5, 14, 5),
        }, ("Content", () => L.T("结束会议")));
        void Accept()
        {
            Close();
            onConfirmed();
        }
        keep.Click += (_, _) => Close();
        end.Click += (_, _) => Accept();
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
                if (end.IsKeyboardFocused) Accept();
                else Close();
            }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(keep);
        buttons.Children.Add(end);
        var body = new StackPanel();
        body.Children.Add(heading);
        body.Children.Add(description);
        body.Children.Add(buttons);
        var card = new Border
        {
            Width = 296, CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(Shadow),
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = 0.22, Color = Color.FromRgb(0x0C, 0x0F, 0x1D) },
            Child = body,
        };
        card.SetResourceReference(Border.BackgroundProperty, "PopupBg");
        card.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
        Content = card;

        Loaded += (_, _) => keep.Focus();
        // Clicking anywhere else means "keep recording". The live panel and the subtitles never
        // activate, so a click on them doesn't deactivate this card: watch their clicks too, and let
        // the click go on to what it was meant for (such as 不结束，继续).
        Deactivated += (_, _) => Dismiss();
        if (anchorWindow != null) anchorWindow.PreviewMouseDown += AnchorWindow_PreviewMouseDown;
        Closing += (_, _) =>
        {
            closing = true;
            ClosedByAnchorPress = anchor is { IsMouseOver: true } && Native.PrimaryButtonDown();
        };
        Closed += (_, _) =>
        {
            if (anchorWindow != null) anchorWindow.PreviewMouseDown -= AnchorWindow_PreviewMouseDown;
        };
    }

    private void AnchorWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e) => Dismiss();

    private void Dismiss()
    {
        if (!closing) Close();
    }

    /// Creates the window off screen, puts it under the anchor and shows it. False when the anchor
    /// isn't on screen (then the caller falls back to the centered box).
    public bool Open(Rect avoid)
    {
        if (!AnchorBounds(out _)) return false;
        Left = -30000;
        Top = -30000;
        new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        Place(avoid);
        // The real size is known once laid out; a move to a monitor with another scale changes it again.
        Loaded += (_, _) => Place(avoid);
        DpiChanged += (_, _) => Dispatcher.InvokeAsync(() => Place(avoid), System.Windows.Threading.DispatcherPriority.Loaded);
        Show();
        Activate();
        return true;
    }

    private bool AnchorBounds(out Rect pixels)
    {
        pixels = Rect.Empty;
        if (anchor is not { IsVisible: true } || PresentationSource.FromVisual(anchor) == null) return false;
        pixels = new Rect(anchor.PointToScreen(new Point(0, 0)), anchor.PointToScreen(new Point(anchor.ActualWidth, anchor.ActualHeight)));
        return true;
    }

    /// Right edge on the anchor's right edge, just below it; above it when there's no room below;
    /// inside the anchor's monitor's work area. `avoid` (device pixels) is a spot to keep uncovered,
    /// such as the live panel's 不结束，继续. All in device pixels at the anchor's scale, then moved by
    /// pixels: Window.Left/Top are DIPs of whichever monitor the window is on now.
    public void Place(Rect avoid)
    {
        if (!AnchorBounds(out var a)) return;
        var dpi = VisualTreeHelper.GetDpi(anchor!);
        Size size;
        if (IsLoaded) size = new Size(ActualWidth, ActualHeight);
        else
        {
            var content = (UIElement)Content;
            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            size = content.DesiredSize;
        }
        double mx = Shadow * dpi.DpiScaleX, my = Shadow * dpi.DpiScaleY;
        double w = size.Width * dpi.DpiScaleX - 2 * mx, h = size.Height * dpi.DpiScaleY - 2 * my;
        double gapX = Gap * dpi.DpiScaleX, gapY = Gap * dpi.DpiScaleY;
        var work = Native.WorkAreaOf(a);
        if (work.IsEmpty) work = new Rect(a.Left - 100000, a.Top - 100000, 200000, 200000);

        static double Clamp(double v, double lo, double hi) => hi < lo ? lo : Math.Min(Math.Max(v, lo), hi);
        bool FitsV(Rect r) => r.Top >= work.Top && r.Bottom <= work.Bottom;
        bool Clear(Rect r) => avoid.IsEmpty || !r.IntersectsWith(avoid);

        var left = Clamp(a.Right - w, work.Left, work.Right - w);
        var below = new Rect(left, a.Bottom + gapY, w, h);
        var above = new Rect(left, a.Top - gapY - h, w, h);
        var candidates = new List<Rect> { below, above };
        if (!avoid.IsEmpty)
            candidates.Add(new Rect(Clamp(avoid.Right + gapX, work.Left, work.Right - w), below.Top, w, h));
        var card = candidates.Where(r => FitsV(r) && Clear(r) && r.Right <= work.Right + 0.5).Select(r => (Rect?)r).FirstOrDefault()
            ?? (FitsV(below) ? below : FitsV(above) ? above : below);
        card.Y = Clamp(card.Y, work.Top, work.Bottom - h);
        Native.MoveTo(this, (int)Math.Round(card.X - mx), (int)Math.Round(card.Y - my));
    }

    /// Developer snapshot: the card as it opens.
    public static Window ForSnapshot() => new EndMeetingPopover(null, () => { });
}
