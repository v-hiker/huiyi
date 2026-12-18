using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using HuiYi.Localization;

namespace HuiYi.App;

/// Non-focus-stealing bottom-right floating prompt shown when a meeting app activates the microphone while idle.
/// Never auto-records: always requires explicit user click on "开始记录".
public sealed class MeetingPromptWindow : Window
{
    private readonly DispatcherTimer autoCloseTimer;

    public MeetingPromptWindow(string appName, Action onStart, Action onDismiss)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var card = new Border
        {
            Width = 352,
            Background = Theme.Surface,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 14, 16, 14),
            Margin = new Thickness(14),
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(0x1E, 0x22, 0x35),
                Opacity = 0.16,
                BlurRadius = 20,
                ShadowDepth = 4,
            },
        };

        var root = new StackPanel();

        var topDock = new DockPanel();
        var closeBtn = new Button
        {
            Content = "×",
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            FontSize = 14,
            Padding = new Thickness(6, 0, 6, 2),
            VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand,
        };
        closeBtn.Click += (_, _) => { onDismiss(); Close(); };
        DockPanel.SetDock(closeBtn, Dock.Right);
        topDock.Children.Add(closeBtn);

        var headLeft = new DockPanel();
        var badge = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(10),
            Background = Theme.PrimarySoft,
            Margin = new Thickness(0, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "●",
                FontSize = 14,
                Foreground = Theme.OnAir,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(badge, Dock.Left);
        headLeft.Children.Add(badge);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        textStack.Children.Add(new TextBlock
        {
            Text = L.F("检测到 {0} 正在开会", appName),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = L.T("要开始记录实时字幕与 AI 纪要吗？"),
            FontSize = 12,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        headLeft.Children.Add(textStack);
        topDock.Children.Add(headLeft);
        root.Children.Add(topDock);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
        };
        var laterBtn = new Button
        {
            Content = L.T("暂不需要"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand,
        };
        laterBtn.Click += (_, _) => { onDismiss(); Close(); };

        var startBtn = new Button
        {
            Content = L.T("开始记录"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(14, 5, 14, 5),
            FontSize = 12,
            Cursor = Cursors.Hand,
        };
        startBtn.Click += (_, _) => { Close(); onStart(); };

        actions.Children.Add(laterBtn);
        actions.Children.Add(startBtn);
        root.Children.Add(actions);

        card.Child = root;
        Content = card;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, -20);
            SetWindowLong(hwnd, -20, ex | 0x08000000); // WS_EX_NOACTIVATE
        };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 6;
            Top = area.Bottom - ActualHeight - 6;
        };

        // Auto-dismiss quietly after 25 seconds if untouched.
        autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(25) };
        autoCloseTimer.Tick += (_, _) => { autoCloseTimer.Stop(); onDismiss(); Close(); };
        autoCloseTimer.Start();
        Closed += (_, _) => autoCloseTimer.Stop();
    }

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
