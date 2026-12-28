using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The app's own dialog look (the Windows app's Dialog, LineEditWindow…): a white card with a soft
/// shadow and no title bar, dragged by its background, Esc to cancel. A subclass builds its body and
/// closes with its answer; `Ask` shows it over `owner` and returns that answer (default when cancelled).
public abstract class CardWindow<T> : Window
{
    protected CardWindow()
    {
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = null;
        CanResize = false;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Foreground = Palette.Ink;
        Icon = Icons.Window();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Finish(default); }
            // ⌘↩ (the Windows app's Ctrl+Enter) saves where the dialog has a default action.
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Meta) && DefaultAction is { } act) { e.Handled = true; act(); }
        };
        PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !InsideInteractive(e.Source as Visual)) BeginMoveDrag(e);
        };
    }

    /// What ⌘↩ does: usually the primary button's action.
    protected Action? DefaultAction { get; set; }

    /// The card around `body`.
    protected void SetBody(Control body, double padding = 22) => SetBody(body, new Thickness(padding, 20, padding, 18), CardMargin);

    /// Room around the card for its shadow (the window is this much bigger than the card on every side).
    protected const double CardMargin = 18;

    protected void SetBody(Control body, Thickness padding, double margin) => Content = new Border
    {
        Background = Palette.Surface, CornerRadius = new CornerRadius(12), Padding = padding,
        Margin = new Thickness(margin), BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
        BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 26, Color = Color.FromArgb(0x30, 0x1B, 0x14, 0x60) }),
        Child = body,
    };

    public Task<T?> Ask(Window? owner)
    {
        if (owner is { IsVisible: true }) return ShowDialog<T?>(owner);
        // No window to sit over (the menu bar's actions): centred on the screen, in front.
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var done = new TaskCompletionSource<T?>();
        Closed += (_, _) => done.TrySetResult(answer);
        Show();
        MacWindows.ActivateApp();
        Activate();
        return done.Task;
    }

    private T? answer;

    /// Closes with `value` as the answer.
    protected void Finish(T? value)
    {
        // The first answer counts: closing deactivates the card, which must not undo a save.
        if (finished) return;
        finished = true;
        answer = value;
        Close(value);
    }

    private bool finished;

    private static bool InsideInteractive(Visual? v)
    {
        for (; v != null; v = v.GetVisualParent())
            if (v is TextBox or Button or ToggleButton or ComboBox or Slider or ScrollBar or SelectableTextBlock) return true;
        return false;
    }

    // MARK: Parts every dialog uses

    protected static TextBlock Heading(Func<string> text) =>
        UiText.Bind(new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, TextWrapping = TextWrapping.Wrap },
            (TextBlock.TextProperty, text));

    protected static TextBlock Note(Func<string> text, double top = 6, double bottom = 0) =>
        UiText.Bind(new TextBlock
        {
            FontSize = 12.5, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, LineHeight = 20,
            Margin = new Thickness(0, top, 0, bottom),
        }, (TextBlock.TextProperty, text));

    protected static TextBlock Label(Func<string> text, double top = 0) =>
        UiText.Bind(new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Palette.Grey, Margin = new Thickness(0, top, 0, 6) },
            (TextBlock.TextProperty, text));

    protected static Button Btn(Func<string> text, string? cls, Action click)
    {
        var b = UiText.Bind(new Button { Padding = new Thickness(18, 6) }, (ContentControl.ContentProperty, text));
        if (cls != null) b.Classes.Add(cls);
        b.Click += (_, _) => click();
        return b;
    }

    /// Cancel, then the primary button, on the right.
    protected StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 20, 0, 0) };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    protected Button CancelButton() => Btn(() => L.T("取消"), null, () => Finish(default));
}

/// A yes/no question in the app's look: an icon, a title, a line or two, two buttons.
public sealed class Dialog : CardWindow<bool>
{
    /// Asks a yes/no question over `owner`. `danger`: the action can't be undone (red button).
    public static async Task<bool> Confirm(Window? owner, string title, string message, string? confirm = null, bool danger = false,
        bool preferCancel = false) =>
        await new Dialog(title, message, confirm ?? L.T("确定"), danger, preferCancel: preferCancel).Ask(owner);

    /// A message with one button (an export that failed).
    public static async Task Tell(Window? owner, string title, string message) =>
        await new Dialog(title, message, L.T("确定"), false, single: true).Ask(owner);

    /// `compact`: the small card that opens beside the 结束会议 button (`PlaceBeside`), not the centred box.
    internal static Dialog EndMeeting(Action onConfirmed, bool compact = false) => new("结束当前会议？",
        "确认后将停止收听并保存本场记录。", "结束会议", danger: false, onConfirmed: onConfirmed, compact: compact);

    /// The compact card's room for its shadow: small, so the card sits right by the button.
    private const double CompactMargin = 10;

    private Dialog(string title, string message, string confirm, bool danger, bool single = false, Action? onConfirmed = null,
        bool compact = false, bool preferCancel = false)
    {
        if (compact)
        {
            BuildCompact(title, message, confirm, onConfirmed!);
            return;
        }
        var safeDefault = onConfirmed != null;
        if (safeDefault) UiText.Set(this, TitleProperty, () => L.T(title));
        else Title = title;

        var top = safeDefault
            ? Top(() => L.T(title), () => L.T(message), danger, 350)
            : Top(() => title, () => message, danger, 300);

        var confirmed = false;
        void Accept()
        {
            if (confirmed) return;
            confirmed = true;
            Finish(true);
            onConfirmed?.Invoke();
        }

        var ok = Btn(safeDefault ? () => L.T(confirm) : () => confirm,
            safeDefault ? null : danger ? "danger" : "primary",
            Accept);
        ok.IsDefault = !safeDefault && !preferCancel;

        Button? cancel = null;
        if (safeDefault)
        {
            cancel = Btn(() => L.T("继续记录"), "primary", () => Finish(false));
            cancel.IsDefault = true;
            var close = UiText.Bind(new Button
            {
                Content = "×", IsTabStop = false, Padding = new Thickness(7, 1), VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8, 0, 0, 0),
            }, (ToolTip.TipProperty, () => L.T("关闭")), (Avalonia.Automation.AutomationProperties.NameProperty, () => L.T("关闭")));
            close.Click += (_, _) => Finish(false);
            DockPanel.SetDock(close, Dock.Right);
            top.Children.Insert(1, close);
            AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Finish(false);
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (ok.IsFocused) Accept();
                    else Finish(false);
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        else if (!single)
        {
            cancel = CancelButton();
            cancel.IsDefault = preferCancel;
        }

        var body = new StackPanel();
        body.Children.Add(top);
        body.Children.Add(single ? Buttons(ok) : Buttons(cancel!, ok));
        SetBody(body);
        Opened += (_, _) => (safeDefault || (preferCancel && cancel != null) ? cancel! : ok).Focus();
    }

    private void BuildCompact(string title, string message, string confirm, Action onConfirmed)
    {
        UiText.Set(this, TitleProperty, () => L.T(title));
        var confirmed = false;
        void End()
        {
            if (confirmed) return;
            confirmed = true;
            Finish(true);
            onConfirmed();
        }
        var ok = Btn(() => L.T(confirm), null, End);
        var keep = Btn(() => L.T("继续记录"), "primary", () => Finish(false));
        ok.Padding = keep.Padding = new Thickness(14, 5);
        ok.FontSize = keep.FontSize = 12.5;
        keep.IsDefault = true;
        // Return keeps recording unless 结束会议 itself has the focus; Esc and clicking elsewhere keep it too.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            if (ok.IsFocused) End();
            else Finish(false);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Deactivated += (_, _) => Finish(false);

        var body = new StackPanel { Width = 236 };
        body.Children.Add(UiText.Bind(new TextBlock { FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink },
            (TextBlock.TextProperty, () => L.T(title))));
        body.Children.Add(Note(() => L.T(message), top: 4));
        var row = Buttons(keep, ok);
        row.Margin = new Thickness(0, 14, 0, 0);
        body.Children.Add(row);
        SetBody(body, new Thickness(16, 14, 16, 14), CompactMargin);
        Opened += (_, _) => keep.Focus();
    }

    /// Puts the compact card right under `anchor`, its right edge on the anchor's (above it when the
    /// screen has no room below), kept on the anchor's screen.
    internal void PlaceBeside(Control anchor)
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (TopLevel.GetTopLevel(anchor) is not { } top) return;
        // Window positions (and PointToScreen, and the screens' areas) are in desktop units: points on a
        // Mac, so DesktopScaling (1), not RenderScaling (2 on a Retina screen, which put the card a whole
        // card's width too far left).
        var scale = top is WindowBase w0 ? w0.DesktopScaling : 1;
        var topLeft = anchor.PointToScreen(new Point(0, 0));
        var bottomRight = anchor.PointToScreen(new Point(anchor.Bounds.Width, anchor.Bounds.Height));
        var gap = (int)Math.Round(6 * scale);
        var margin = (int)Math.Round(CompactMargin * scale);
        // Before it opens its size is only a guess; `Opened` places it again with the real one.
        void Place(Size size)
        {
            var w = (int)Math.Round(size.Width * scale);
            var h = (int)Math.Round(size.Height * scale);
            var x = bottomRight.X - w + margin;
            var y = bottomRight.Y + gap - margin;
            if (Screens.ScreenFromPoint(bottomRight)?.WorkingArea is { } area)
            {
                if (y + h > area.Bottom) y = topLeft.Y - gap - h + margin;
                x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - w));
                y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - h));
            }
            Position = new PixelPoint(x, y);
            Log.Debug($"end-meeting: card {x},{y} {w}x{h} beside button {topLeft.X},{topLeft.Y}–{bottomRight.X},{bottomRight.Y} (scale {scale})");
        }
        Place(new Size(236 + 2 * (16 + CompactMargin), 140));
        Opened += (_, _) => Place(ClientSize);
    }

    /// Developer snapshot: the box as it would open.
    public static Window ForSnapshot(string title, string message, string confirm, bool danger) => new Dialog(title, message, confirm, danger);

    /// The icon (red ! for `danger`, else blue i) beside the title and message, `width` wide for the text.
    internal static DockPanel Top(string title, string message, bool danger, double width) =>
        Top(() => title, () => message, danger, width);

    internal static DockPanel Top(Func<string> title, Func<string> message, bool danger, double width)
    {
        var accent = danger ? Color.FromRgb(0xE5, 0x48, 0x4D) : Color.FromRgb(0x4F, 0x5B, 0xD5);
        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(Color.FromArgb(0x1F, accent.R, accent.G, accent.B)),
            Child = new TextBlock
            {
                Text = danger ? "!" : "i", FontSize = 19, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var text = new StackPanel { Margin = new Thickness(14, 0, 0, 0), Width = width };
        text.Children.Add(Heading(title));
        text.Children.Add(Note(message));
        var top = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        top.Children.Add(icon);
        top.Children.Add(text);
        return top;
    }
}

/// What to do with a meeting that still has local recordings.
public enum MeetingDeletion { Cancel, DeleteWithRecordings, SaveRecordingsFirst }

/// Deleting a meeting with local recordings (the Windows app's Dialog.MeetingDeletion): 取消 is the
/// default, so Return or Esc keeps everything; the two ways to delete are spelled out.
public sealed class MeetingDeletionDialog : CardWindow<MeetingDeletion>
{
    public static Task<MeetingDeletion> Ask(Window owner, string title, string message) => new MeetingDeletionDialog(title, message).Ask(owner);

    public static Window ForSnapshot(string title, string message) => new MeetingDeletionDialog(title, message);

    private MeetingDeletionDialog(string title, string message)
    {
        Title = title;
        var cancel = CancelButton();
        cancel.IsDefault = true;
        var discard = Btn(() => L.T("连录音一起删除"), "danger", () => Finish(MeetingDeletion.DeleteWithRecordings));
        var save = Btn(() => L.T("另存录音并删除会议"), "primary", () => Finish(MeetingDeletion.SaveRecordingsFirst));
        var body = new StackPanel();
        body.Children.Add(Dialog.Top(title, message, danger: true, 420));
        body.Children.Add(Buttons(cancel, discard, save));
        SetBody(body);
        Opened += (_, _) => cancel.Focus();
    }
}
