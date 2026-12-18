using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// 开会检测: a meeting app took the microphone while nothing is recording. A card in the top-right
/// corner (where macOS shows notifications) that never takes focus from the meeting app and never
/// records by itself: only 开始记录 starts. Gone after 25 seconds untouched (the Windows app's
/// MeetingPromptWindow).
public sealed class MeetingPromptWindow : FloatingWindow
{
    private readonly DispatcherTimer autoClose = new() { Interval = TimeSpan.FromSeconds(25) };

    public MeetingPromptWindow(MacAppModel model, string appName, Action onStart, Action onDismiss) : base(model)
    {
        Width = 352;
        SizeToContent = SizeToContent.Height;
        var dismissed = false;
        void Dismiss()
        {
            if (dismissed) return;
            dismissed = true;
            onDismiss();
            Close();
        }

        var close = new Button { Content = "×", Classes = { "ghost" }, FontSize = 14, Padding = new Thickness(6, 0, 6, 2), VerticalAlignment = VerticalAlignment.Top };
        close.Click += (_, _) => Dismiss();
        DockPanel.SetDock(close, Dock.Right);
        var badge = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = Palette.PrimarySoft, Margin = new Thickness(0, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Ellipse { Width = 10, Height = 10, Fill = Palette.OnAir, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DockPanel.SetDock(badge, Dock.Left);
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = L.F("检测到 {0} 正在开会", appName), FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = L.T("要开始记录实时字幕与 AI 纪要吗？"), FontSize = 12, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap },
            },
        };
        var later = new Button { Content = L.T("暂不需要"), Padding = new Thickness(12, 5), FontSize = 12 };
        later.Click += (_, _) => Dismiss();
        var start = new Button { Content = L.T("开始记录"), Classes = { "primary" }, Padding = new Thickness(14, 5), FontSize = 12 };
        start.Click += (_, _) =>
        {
            dismissed = true;
            Close();
            onStart();
        };
        Content = new Border
        {
            Background = Palette.Surface, CornerRadius = new CornerRadius(14), BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
            Padding = new Thickness(16, 14), Margin = new Thickness(10),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 20, Color = Color.FromArgb(0x29, 0x1E, 0x22, 0x35) }),
            Child = new StackPanel
            {
                Children =
                {
                    new DockPanel { Children = { close, badge, words } },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), Children = { later, start } },
                },
            },
        };
        autoClose.Tick += (_, _) => { autoClose.Stop(); Dismiss(); };
        Closed += (_, _) => autoClose.Stop();
    }

    /// Top right, under the menu bar, without taking focus.
    public void ShowPrompt()
    {
        var area = WorkArea;
        Position = new PixelPoint(area.Right - (int)((Width + 6) * Scale), area.Y + (int)(6 * Scale));
        ShowNoFocusWindow();
        autoClose.Start();
    }

    /// For the developer snapshot.
    public static MeetingPromptWindow ForSnapshot(MacAppModel model) => new(model, "腾讯会议", () => { }, () => { });
}
