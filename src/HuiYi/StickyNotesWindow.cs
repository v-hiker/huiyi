using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using HuiYi.Localization;

namespace HuiYi.App;

/// Standalone, always-available, screen-share-invisible Markdown sticky notes window.
/// Independent of meetings and cloud sync; supports multiple tabs, long-document scrolling,
/// native Markdown rendering with clickable task lists, opacity, font size, and always-on-top.
public sealed class StickyNotesWindow : Window
{
    private sealed record NotePalette(
        SolidColorBrush BgGround,
        SolidColorBrush BgSurface,
        SolidColorBrush OuterBorder,
        SolidColorBrush BorderSubtle,
        SolidColorBrush BorderFocus,
        SolidColorBrush Ink,
        SolidColorBrush Muted,
        SolidColorBrush Faint,
        SolidColorBrush Accent,
        SolidColorBrush AccentSoft,
        SolidColorBrush ModeTrackBg,
        SolidColorBrush ModeActiveBg,
        SolidColorBrush StealthBg,
        SolidColorBrush StealthBorder,
        SolidColorBrush StealthInk,
        SolidColorBrush VisibleBg,
        SolidColorBrush VisibleBorder,
        SolidColorBrush VisibleInk,
        SolidColorBrush CodeBg,
        SolidColorBrush InlineCodeBg,
        SolidColorBrush InlineCodeInk,
        SolidColorBrush QuoteBg,
        SolidColorBrush QuoteInk,
        SolidColorBrush TableHeaderBg,
        SolidColorBrush TableRowAltBg,
        SolidColorBrush TocHoverBg,
        SolidColorBrush AddBtnBg);

    private static readonly NotePalette DarkPalette = new(
        BgGround: Frozen(0x15, 0x18, 0x24),
        BgSurface: Frozen(0x1B, 0x1E, 0x2B),
        OuterBorder: Frozen(0x32, 0x38, 0x4E),
        BorderSubtle: Frozen(0x2B, 0x30, 0x44),
        BorderFocus: Frozen(0x6C, 0x79, 0xF7),
        Ink: Frozen(0xE8, 0xEA, 0xF2),
        Muted: Frozen(0x9A, 0xA0, 0xB4),
        Faint: Frozen(0x6E, 0x75, 0x8C),
        Accent: Frozen(0x88, 0x94, 0xFF),
        AccentSoft: Frozen(0x27, 0x2D, 0x49),
        ModeTrackBg: Frozen(0x23, 0x28, 0x3A),
        ModeActiveBg: Frozen(0x31, 0x38, 0x52),
        StealthBg: Frozen(0x16, 0x32, 0x2A),
        StealthBorder: Frozen(0x25, 0x66, 0x51),
        StealthInk: Frozen(0x5E, 0xE6, 0xB4),
        VisibleBg: Frozen(0x36, 0x29, 0x15),
        VisibleBorder: Frozen(0x6D, 0x4E, 0x1D),
        VisibleInk: Frozen(0xFB, 0xBF, 0x24),
        CodeBg: Frozen(0x13, 0x16, 0x21),
        InlineCodeBg: Frozen(0x26, 0x2C, 0x46),
        InlineCodeInk: Frozen(0xA6, 0xB1, 0xFF),
        QuoteBg: Frozen(0x21, 0x25, 0x36),
        QuoteInk: Frozen(0xC9, 0xCE, 0xE0),
        TableHeaderBg: Frozen(0x23, 0x28, 0x3B),
        TableRowAltBg: Frozen(0x1F, 0x23, 0x33),
        TocHoverBg: Frozen(0x27, 0x2C, 0x40),
        AddBtnBg: Frozen(0x24, 0x29, 0x3B));

    private static readonly NotePalette LightPalette = new(
        BgGround: Frozen(0xF5, 0xF6, 0xFA),
        BgSurface: Frozen(0xFF, 0xFF, 0xFF),
        OuterBorder: Frozen(0xD3, 0xD7, 0xE4),
        BorderSubtle: Frozen(0xE3, 0xE6, 0xEE),
        BorderFocus: Frozen(0x4F, 0x5B, 0xD5),
        Ink: Frozen(0x1E, 0x22, 0x35),
        Muted: Frozen(0x64, 0x6B, 0x80),
        Faint: Frozen(0x9A, 0xA1, 0xB2),
        Accent: Frozen(0x4F, 0x5B, 0xD5),
        AccentSoft: Frozen(0xEC, 0xEE, 0xFC),
        ModeTrackBg: Frozen(0xEE, 0xF0, 0xF6),
        ModeActiveBg: Frozen(0xFF, 0xFF, 0xFF),
        StealthBg: Frozen(0xE8, 0xF8, 0xF2),
        StealthBorder: Frozen(0xB8, 0xE6, 0xD4),
        StealthInk: Frozen(0x13, 0x7A, 0x56),
        VisibleBg: Frozen(0xFF, 0xF7, 0xE6),
        VisibleBorder: Frozen(0xF3, 0xD6, 0x9F),
        VisibleInk: Frozen(0x9A, 0x5B, 0x13),
        CodeBg: Frozen(0xF1, 0xF3, 0xF9),
        InlineCodeBg: Frozen(0xEC, 0xEE, 0xFC),
        InlineCodeInk: Frozen(0x4F, 0x5B, 0xD5),
        QuoteBg: Frozen(0xF6, 0xF7, 0xFC),
        QuoteInk: Frozen(0x64, 0x6B, 0x80),
        TableHeaderBg: Frozen(0xF3, 0xF5, 0xFA),
        TableRowAltBg: Frozen(0xFA, 0xFB, 0xFE),
        TocHoverBg: Frozen(0xF1, 0xF3, 0xFB),
        AddBtnBg: Frozen(0xFF, 0xFF, 0xFF));

    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    private sealed record TocEntry(int Level, string Title, int LineIndex, FrameworkElement? Element);

    private readonly StickyNoteStore store;
    private readonly DispatcherTimer saveTimer;
    private bool loading;

    private bool IsDark => store.State.EffectiveDark(Theme.IsDark);
    private NotePalette P => IsDark ? DarkPalette : LightPalette;

    private readonly Border shell;
    private readonly Border titleBar;
    private readonly Border titleDot;
    private readonly TextBlock titleText;
    private readonly Button minBtn;
    private readonly Button closeWinBtn;
    private readonly Border header;
    private readonly Border modeWrap;
    private readonly Button stealthBtn;
    private readonly Border stealthDot;
    private readonly TextBlock stealthText;
    private readonly Button editModeBtn;
    private readonly Button previewModeBtn;
    private readonly Button themeBtn;
    private readonly Button pinBtn;
    private readonly Button fontDownBtn;
    private readonly Button fontUpBtn;
    private readonly Button copyBtn;
    private readonly Border tabBar;
    private readonly Button addTabBtn;
    private readonly StackPanel tabStrip;
    private readonly Grid bodyHost;
    private readonly TextBox editor;
    private readonly TextBlock placeholder;
    private readonly Grid editContainer;
    private readonly ScrollViewer previewScroll;
    private readonly StackPanel previewHost;
    private readonly Button tocToggleBtn;
    private readonly Border tocDrawer;
    private readonly Border tocHeader;
    private readonly TextBlock tocTitleText;
    private readonly Button tocCollapseBtn;
    private readonly TextBlock tocCountLabel;
    private readonly StackPanel tocList;
    private readonly List<TocEntry> tocEntries = [];
    private int activeTocIndex = -1;
    private readonly Border footer;
    private readonly TextBlock opacityTitleLabel;
    private readonly Slider opacitySlider;
    private readonly TextBlock opacityLabel;
    private readonly TextBlock footerInfo;

    public StickyNotesWindow(StickyNoteStore? customStore = null)
    {
        store = customStore ?? new StickyNoteStore();
        var st = store.State;

        Title = L.T("会议便签");
        Width = st.Width;
        Height = st.Height;
        MinWidth = 360;
        MinHeight = 320;
        // Frameless layered window (same mechanism as NotesWindow & SubtitleWindow) so WPF's native
        // Window.Opacity works smoothly down to 10% without Win32 WS_EX_LAYERED / black-backing bugs.
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResize;
        Topmost = st.Topmost;
        Opacity = StickyNotesState.ClampOpacity(st.Opacity);
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Icon = Icons.Mark(32, false);

        if (st.Left is { } left && st.Top is { } top
            && left >= SystemParameters.VirtualScreenLeft - 40
            && left <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120
            && top >= SystemParameters.VirtualScreenTop - 20
            && top <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 80)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        saveTimer.Tick += (_, _) =>
        {
            saveTimer.Stop();
            FlushActiveNote();
        };

        var root = new DockPanel();

        // 0. Frameless Draggable Title Bar (title + minimize + close)
        var titleBarDock = new DockPanel();
        var winBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        minBtn = MakeToolIconButton("—", L.T("最小化"), () => WindowState = WindowState.Minimized);
        minBtn.Padding = new Thickness(8, 2, 8, 2);
        closeWinBtn = MakeToolIconButton("✕", L.T("关闭"), Close);
        closeWinBtn.Padding = new Thickness(8, 2, 8, 2);
        winBtns.Children.Add(minBtn);
        winBtns.Children.Add(closeWinBtn);
        DockPanel.SetDock(winBtns, Dock.Right);
        titleBarDock.Children.Add(winBtns);

        var titleLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleLeft.Children.Add(titleDot);
        titleText = new TextBlock
        {
            Text = L.T("会议便签"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleLeft.Children.Add(titleText);
        titleBarDock.Children.Add(titleLeft);

        titleBar = new Border
        {
            CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(12, 7, 8, 4),
            Child = titleBarDock,
        };
        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInsideButton(e.OriginalSource as DependencyObject))
                DragMove();
        };
        DockPanel.SetDock(titleBar, Dock.Top);
        root.Children.Add(titleBar);

        // 1. Top Toolbar
        header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 6, 12, 9),
        };
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && !IsInsideButton(e.OriginalSource as DependencyObject))
                DragMove();
        };
        var headerDock = new DockPanel();

        // Right toolbar actions
        var rightTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        modeWrap = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 6, 0),
        };
        var modeStack = new StackPanel { Orientation = Orientation.Horizontal };
        editModeBtn = MakeModeButton(L.T("编辑"), () => SetPreview(false));
        previewModeBtn = MakeModeButton(L.T("预览"), () => SetPreview(true));
        modeStack.Children.Add(editModeBtn);
        modeStack.Children.Add(previewModeBtn);
        modeWrap.Child = modeStack;
        rightTools.Children.Add(modeWrap);

        themeBtn = MakeToolIconButton("☀", L.T("切换浅色外观"), () =>
        {
            var next = !IsDark;
            store.State.ThemeOverride = next;
            store.State.DarkTheme = next;
            store.Save();
            ApplyTheme();
        });
        rightTools.Children.Add(themeBtn);

        pinBtn = MakeToolIconButton("📌", L.T("窗口置顶"), () =>
        {
            store.State.Topmost = !store.State.Topmost;
            Topmost = store.State.Topmost;
            store.Save();
            RenderToolbarState();
        });
        rightTools.Children.Add(pinBtn);

        fontDownBtn = MakeToolIconButton("A-", L.T("减小字号"), () => AdjustFontSize(-1));
        fontUpBtn = MakeToolIconButton("A+", L.T("增大字号"), () => AdjustFontSize(1));
        rightTools.Children.Add(fontDownBtn);
        rightTools.Children.Add(fontUpBtn);

        copyBtn = MakeToolIconButton(L.T("复制"), L.T("复制当前便签内容"), CopyActiveNote);
        copyBtn.Margin = new Thickness(2, 0, 0, 0);
        rightTools.Children.Add(copyBtn);

        DockPanel.SetDock(rightTools, Dock.Right);
        headerDock.Children.Add(rightTools);

        // Left: Stealth badge toggle
        stealthDot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        stealthText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var stealthInner = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stealthInner.Children.Add(stealthDot);
        stealthInner.Children.Add(stealthText);
        stealthBtn = new Button
        {
            Content = stealthInner,
            Padding = new Thickness(9, 4, 10, 4),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        stealthBtn.Style = MakePillButtonStyle();
        stealthBtn.Click += (_, _) =>
        {
            store.State.HideFromCaptures = !store.State.HideFromCaptures;
            ApplyCaptureProtection();
            store.Save();
            RenderToolbarState();
        };
        headerDock.Children.Add(stealthBtn);

        header.Child = headerDock;
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // 2. Multi-Tab Strip (horizontally scrollable + '+' button)
        tabBar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6, 10, 6),
        };
        var tabDock = new DockPanel();
        addTabBtn = new Button
        {
            Content = "＋",
            ToolTip = L.T("新建便签"),
            Width = 28,
            Height = 26,
            FontSize = 14,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0),
            BorderThickness = new Thickness(1),
            Style = MakePillButtonStyle(),
            Cursor = Cursors.Hand,
        };
        addTabBtn.Click += (_, _) =>
        {
            FlushActiveNote();
            store.AddNote();
            LoadActiveNote(focusEditor: !store.State.Preview);
            RenderTabs();
        };
        DockPanel.SetDock(addTabBtn, Dock.Right);
        tabDock.Children.Add(addTabBtn);

        tabStrip = new StackPanel { Orientation = Orientation.Horizontal };
        var tabScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
        };
        tabDock.Children.Add(tabScroll);
        tabBar.Child = tabDock;
        DockPanel.SetDock(tabBar, Dock.Top);
        root.Children.Add(tabBar);

        // 3. Footer Bar (opacity slider + char count + shortcut hint)
        footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 10, 10),
            Padding = new Thickness(12, 7, 12, 7),
        };
        var footerDock = new DockPanel();

        footerInfo = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 4, 0),
        };
        DockPanel.SetDock(footerInfo, Dock.Right);
        footerDock.Children.Add(footerInfo);

        var opRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        opacityTitleLabel = new TextBlock
        {
            Text = L.T("透明度"),
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        opRow.Children.Add(opacityTitleLabel);
        var initialOpacity = StickyNotesState.ClampOpacity(st.Opacity);
        opacitySlider = new Slider
        {
            Minimum = 10,
            Maximum = 100,
            TickFrequency = 5,
            IsSnapToTickEnabled = false,
            Width = 96,
            VerticalAlignment = VerticalAlignment.Center,
            Value = Math.Round(initialOpacity * 100),
        };
        opacityLabel = new TextBlock
        {
            Text = $"{Math.Round(initialOpacity * 100):0}%",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            MinWidth = 34,
        };
        opacitySlider.ValueChanged += (_, _) =>
        {
            if (loading) return;
            var v = StickyNotesState.ClampOpacity(opacitySlider.Value / 100.0);
            store.State.Opacity = v;
            ApplyWindowOpacity();
            opacityLabel.Text = $"{Math.Round(v * 100):0}%";
            saveTimer.Stop();
            saveTimer.Start();
        };
        opRow.Children.Add(opacitySlider);
        opRow.Children.Add(opacityLabel);
        footerDock.Children.Add(opRow);

        footer.Child = footerDock;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // 4. Main Content: Edit vs Preview (both smoothly scrollable for very long notes)
        bodyHost = new Grid();

        editor = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontSize = st.FontSize,
            Padding = new Thickness(16, 14, 16, 20),
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        editor.TextChanged += (_, _) =>
        {
            if (loading) return;
            placeholder!.Visibility = string.IsNullOrEmpty(editor.Text) ? Visibility.Visible : Visibility.Collapsed;
            store.UpdateContent(store.Active.Id, editor.Text, saveNow: false);
            UpdateFooterInfo(saved: false);
            saveTimer.Stop();
            saveTimer.Start();
            RenderTabs();
            RebuildEditToc();
        };

        placeholder = new TextBlock
        {
            Text = L.T("粘贴文字或 Markdown 提词稿…\n支持 # 标题、**加粗**、- [ ] 待办、代码块、表格，按 Ctrl+E 切换渲染预览。"),
            FontSize = st.FontSize,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = st.FontSize * 1.6,
            Margin = new Thickness(20, 16, 20, 0),
            IsHitTestVisible = false,
        };

        editContainer = new Grid();
        editContainer.Children.Add(editor);
        editContainer.Children.Add(placeholder);

        previewHost = new StackPanel { Margin = new Thickness(18, 14, 18, 24) };
        previewScroll = new ScrollViewer
        {
            Content = previewHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            CanContentScroll = false,
            Visibility = Visibility.Collapsed,
        };

        bodyHost.Children.Add(editContainer);
        bodyHost.Children.Add(previewScroll);

        // Floating collapsible Markdown table of contents (shown automatically when note contains headings)
        var tocShadow = new DropShadowEffect
        {
            Color = Color.FromRgb(0x09, 0x0B, 0x14),
            BlurRadius = 16,
            ShadowDepth = 2,
            Opacity = 0.28,
        };
        tocShadow.Freeze();

        tocToggleBtn = new Button
        {
            Content = $"☰ {L.T("目录")}",
            ToolTip = L.T("展开目录"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 11, 5),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 18, 0),
            Cursor = Cursors.Hand,
            Style = MakePillButtonStyle(),
            Effect = tocShadow,
            Visibility = Visibility.Collapsed,
        };
        tocToggleBtn.Click += (_, _) => SetTocOpen(true);

        var tocHeaderDock = new DockPanel();
        tocCollapseBtn = new Button
        {
            Content = L.T("收起"),
            ToolTip = L.T("收起目录"),
            FontSize = 11,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 2, 6, 2),
            Cursor = Cursors.Hand,
            Style = MakePillButtonStyle(),
        };
        tocCollapseBtn.Click += (_, _) => SetTocOpen(false);
        DockPanel.SetDock(tocCollapseBtn, Dock.Right);
        tocHeaderDock.Children.Add(tocCollapseBtn);

        var tocTitleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        tocTitleText = new TextBlock
        {
            Text = L.T("目录"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tocTitleRow.Children.Add(tocTitleText);
        tocCountLabel = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        tocTitleRow.Children.Add(tocCountLabel);
        tocHeaderDock.Children.Add(tocTitleRow);

        tocHeader = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(11, 7, 8, 7),
            Child = tocHeaderDock,
        };

        tocList = new StackPanel { Margin = new Thickness(6, 6, 6, 6) };
        var tocScroll = new ScrollViewer
        {
            Content = tocList,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 320,
        };

        var tocDock = new DockPanel();
        DockPanel.SetDock(tocHeader, Dock.Top);
        tocDock.Children.Add(tocHeader);
        tocDock.Children.Add(tocScroll);

        tocDrawer = new Border
        {
            Width = 236,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 18, 0),
            Effect = tocShadow,
            Child = tocDock,
            Visibility = Visibility.Collapsed,
        };

        bodyHost.Children.Add(tocToggleBtn);
        bodyHost.Children.Add(tocDrawer);
        root.Children.Add(bodyHost);

        shell = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            Child = root,
        };
        var frameHost = new Grid();
        frameHost.Children.Add(shell);
        AddResizeThumbs(frameHost);
        Content = frameHost;

        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.E)
            {
                SetPreview(!store.State.Preview);
                e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.N)
            {
                FlushActiveNote();
                store.AddNote();
                LoadActiveNote(focusEditor: !store.State.Preview);
                RenderTabs();
                e.Handled = true;
            }
        };

        SourceInitialized += (_, _) =>
        {
            ApplyCaptureProtection();
            ApplyWindowOpacity();
        };
        SizeChanged += (_, _) =>
        {
            if (!IsLoaded || WindowState != WindowState.Normal) return;
            store.State.Width = Width;
            store.State.Height = Height;
            saveTimer.Stop();
            saveTimer.Start();
        };
        Closing += (_, _) =>
        {
            saveTimer.Stop();
            FlushActiveNote();
            if (WindowState == WindowState.Normal)
            {
                store.State.Width = Width;
                store.State.Height = Height;
                store.State.Left = Left;
                store.State.Top = Top;
                store.Save();
            }
        };

        Action onGlobalThemeChanged = () => Dispatcher.BeginInvoke(() =>
        {
            if (store.State.ThemeOverride != null)
            {
                store.State.ThemeOverride = null;
                store.Save();
            }
            ApplyTheme();
        });
        Theme.Changed += onGlobalThemeChanged;
        Closed += (_, _) => Theme.Changed -= onGlobalThemeChanged;

        LoadActiveNote(focusEditor: false);
        ApplyTheme();
        ApplyModeVisibility();
    }

    private void ApplyTheme()
    {
        var p = P;
        Foreground = p.Ink;
        shell.Background = p.BgGround;
        shell.BorderBrush = p.OuterBorder;

        titleBar.Background = p.BgSurface;
        titleDot.Background = p.Accent;
        titleText.Foreground = p.Ink;
        minBtn.Foreground = p.Muted;
        closeWinBtn.Foreground = p.Muted;

        header.Background = p.BgSurface;
        header.BorderBrush = p.BorderSubtle;
        modeWrap.Background = p.ModeTrackBg;
        themeBtn.Foreground = p.Muted;
        fontDownBtn.Foreground = p.Muted;
        fontUpBtn.Foreground = p.Muted;
        copyBtn.Foreground = p.Muted;

        tabBar.Background = p.BgGround;
        tabBar.BorderBrush = p.BorderSubtle;
        addTabBtn.Background = p.AddBtnBg;
        addTabBtn.BorderBrush = p.BorderSubtle;
        addTabBtn.Foreground = p.Ink;

        bodyHost.Background = p.BgSurface;
        editor.Foreground = p.Ink;
        editor.CaretBrush = p.Accent;
        placeholder.Foreground = p.Faint;

        tocToggleBtn.Background = p.BgSurface;
        tocToggleBtn.BorderBrush = p.BorderSubtle;
        tocToggleBtn.Foreground = p.Accent;
        tocDrawer.Background = p.BgSurface;
        tocDrawer.BorderBrush = p.BorderSubtle;
        tocHeader.Background = p.BgGround;
        tocHeader.BorderBrush = p.BorderSubtle;
        tocTitleText.Foreground = p.Ink;
        tocCountLabel.Foreground = p.Faint;
        tocCollapseBtn.Foreground = p.Muted;

        footer.Background = p.BgSurface;
        footer.BorderBrush = p.BorderSubtle;
        opacityTitleLabel.Foreground = p.Muted;
        opacityLabel.Foreground = p.Muted;
        footerInfo.Foreground = p.Muted;

        if (IsDark && Application.Current.TryFindResource("NightScrollBar") is Style nightSb)
            Resources[typeof(ScrollBar)] = new Style(typeof(ScrollBar), nightSb);
        else
            Resources.Remove(typeof(ScrollBar));

        RenderToolbarState();
        RenderTabs();
        if (store.State.Preview) RenderPreview();
        else RefreshTocUi();
    }

    private void ApplyCaptureProtection() => Native.SetCapturable(this, !store.State.HideFromCaptures);

    private void ApplyWindowOpacity() => Opacity = StickyNotesState.ClampOpacity(store.State.Opacity);

    private static bool IsInsideButton(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is ButtonBase) return true;
            d = VisualTreeHelper.GetParent(d);
        }
        return false;
    }

    /// Adds 8-direction invisible perimeter resize handles so the frameless window resizes like a native one.
    private void AddResizeThumbs(Grid host)
    {
        const double edge = 5;
        const double corner = 11;

        void Add(HorizontalAlignment h, VerticalAlignment v, double w, double ht, Cursor cursor, int dx, int dy)
        {
            var t = new Thumb
            {
                HorizontalAlignment = h,
                VerticalAlignment = v,
                Cursor = cursor,
                Opacity = 0,
            };
            if (w > 0) t.Width = w;
            if (ht > 0) t.Height = ht;
            t.DragDelta += (_, e) =>
            {
                if (dx < 0)
                {
                    var nw = Math.Max(MinWidth, Width - e.HorizontalChange);
                    Left += Width - nw;
                    Width = nw;
                }
                else if (dx > 0)
                {
                    Width = Math.Max(MinWidth, Width + e.HorizontalChange);
                }

                if (dy < 0)
                {
                    var nh = Math.Max(MinHeight, Height - e.VerticalChange);
                    Top += Height - nh;
                    Height = nh;
                }
                else if (dy > 0)
                {
                    Height = Math.Max(MinHeight, Height + e.VerticalChange);
                }
            };
            host.Children.Add(t);
        }

        Add(HorizontalAlignment.Left, VerticalAlignment.Stretch, edge, 0, Cursors.SizeWE, -1, 0);
        Add(HorizontalAlignment.Right, VerticalAlignment.Stretch, edge, 0, Cursors.SizeWE, 1, 0);
        Add(HorizontalAlignment.Stretch, VerticalAlignment.Top, 0, edge, Cursors.SizeNS, 0, -1);
        Add(HorizontalAlignment.Stretch, VerticalAlignment.Bottom, 0, edge, Cursors.SizeNS, 0, 1);
        Add(HorizontalAlignment.Left, VerticalAlignment.Top, corner, corner, Cursors.SizeNWSE, -1, -1);
        Add(HorizontalAlignment.Right, VerticalAlignment.Top, corner, corner, Cursors.SizeNESW, 1, -1);
        Add(HorizontalAlignment.Left, VerticalAlignment.Bottom, corner, corner, Cursors.SizeNESW, -1, 1);
        Add(HorizontalAlignment.Right, VerticalAlignment.Bottom, corner, corner, Cursors.SizeNWSE, 1, 1);
    }

    private void FlushActiveNote()
    {
        store.UpdateContent(store.Active.Id, editor.Text, saveNow: true);
        UpdateFooterInfo(saved: true);
    }

    private void LoadActiveNote(bool focusEditor)
    {
        loading = true;
        try
        {
            var note = store.Active;
            editor.Text = note.Content;
            placeholder.Visibility = string.IsNullOrEmpty(note.Content) ? Visibility.Visible : Visibility.Collapsed;
            UpdateFooterInfo(saved: true);
        }
        finally
        {
            loading = false;
        }
        if (store.State.Preview) RenderPreview();
        else
        {
            RebuildEditToc();
            if (focusEditor) editor.Focus();
        }
    }

    public void SetPreview(bool preview)
    {
        FlushActiveNote();
        store.State.Preview = preview;
        store.Save();
        ApplyModeVisibility();
        RenderToolbarState();
        if (preview) RenderPreview();
        else editor.Focus();
    }

    private void ApplyModeVisibility()
    {
        var preview = store.State.Preview;
        editContainer.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        previewScroll.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        if (preview) RenderPreview();
        else RebuildEditToc();
    }

    private void AdjustFontSize(double delta)
    {
        var next = StickyNotesState.ClampFontSize(store.State.FontSize + delta);
        if (Math.Abs(next - store.State.FontSize) < 0.1) return;
        store.State.FontSize = next;
        editor.FontSize = next;
        placeholder.FontSize = next;
        placeholder.LineHeight = next * 1.6;
        store.Save();
        if (store.State.Preview) RenderPreview();
    }

    private void CopyActiveNote()
    {
        try
        {
            var text = editor.Text ?? "";
            if (text.Length > 0) Clipboard.SetText(text);
            copyBtn.Content = L.T("已复制");
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.4) };
            t.Tick += (_, _) =>
            {
                t.Stop();
                copyBtn.Content = L.T("复制");
            };
            t.Start();
        }
        catch { }
    }

    private void RenderToolbarState()
    {
        var p = P;
        var hidden = store.State.HideFromCaptures;
        stealthBtn.Background = hidden ? p.StealthBg : p.VisibleBg;
        stealthBtn.BorderBrush = hidden ? p.StealthBorder : p.VisibleBorder;
        stealthDot.Background = hidden ? p.StealthInk : p.VisibleInk;
        stealthText.Foreground = hidden ? p.StealthInk : p.VisibleInk;
        stealthText.Text = hidden ? L.T("对方看不到") : L.T("共享中可见");
        stealthBtn.ToolTip = hidden
            ? L.T("共享屏幕、录屏和截图时对方看不到此便签；点击可临时允许捕获")
            : L.T("当前共享屏幕和截图可见；点击重新对对方隐藏");

        var preview = store.State.Preview;
        StyleModeButton(editModeBtn, !preview);
        StyleModeButton(previewModeBtn, preview);

        themeBtn.Content = IsDark ? "☀" : "🌙";
        themeBtn.ToolTip = IsDark ? L.T("切换浅色外观") : L.T("切换深色外观");

        pinBtn.Background = store.State.Topmost ? p.AccentSoft : Brushes.Transparent;
        pinBtn.Foreground = store.State.Topmost ? p.Accent : p.Muted;
        pinBtn.ToolTip = store.State.Topmost ? L.T("已置顶（点击取消置顶）") : L.T("窗口置顶");
    }

    private void UpdateFooterInfo(bool saved)
    {
        var len = editor.Text?.Length ?? 0;
        var status = saved ? L.T("已自动保存") : L.T("保存中…");
        var hint = store.State.Preview ? L.T("Ctrl+E 切编辑") : L.T("Ctrl+E 切预览");
        footerInfo.Text = $"{L.F("{0} 字", len)} · {status} · {hint}";
    }

    private void RenderTabs()
    {
        tabStrip.Children.Clear();
        var activeId = store.Active.Id;
        for (var i = 0; i < store.State.Notes.Count; i++)
        {
            var note = store.State.Notes[i];
            var isActive = note.Id == activeId;
            var label = note.DisplayTitle(i + 1);

            var p = P;
            var pill = new Border
            {
                Background = isActive ? p.BgSurface : Brushes.Transparent,
                BorderBrush = isActive ? p.BorderFocus : p.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 4, 6, 4),
                Margin = new Thickness(0, 0, 5, 0),
                Cursor = Cursors.Hand,
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var titleBlock = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isActive ? p.Accent : p.Ink,
                MaxWidth = 128,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            row.Children.Add(titleBlock);

            var closeBtn = new Button
            {
                Content = "×",
                FontSize = 12,
                Foreground = p.Faint,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 0, 2, 0),
                Margin = new Thickness(4, 0, 0, 0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = store.State.Notes.Count == 1 ? L.T("清空此便签") : L.T("删除此便签"),
            };
            var noteId = note.Id;
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                FlushActiveNote();
                store.Remove(noteId);
                Action onGlobalThemeChanged = () => Dispatcher.BeginInvoke(() =>
        {
            if (store.State.ThemeOverride != null)
            {
                store.State.ThemeOverride = null;
                store.Save();
            }
            ApplyTheme();
        });
        Theme.Changed += onGlobalThemeChanged;
        Closed += (_, _) => Theme.Changed -= onGlobalThemeChanged;

        LoadActiveNote(focusEditor: false);
                RenderTabs();
            };
            row.Children.Add(closeBtn);
            pill.Child = row;

            pill.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    RenameTab(noteId, label);
                    return;
                }
                if (noteId == store.Active.Id) return;
                FlushActiveNote();
                store.Select(noteId);
                LoadActiveNote(focusEditor: !store.State.Preview);
                RenderTabs();
            };
            tabStrip.Children.Add(pill);
        }
    }

    private void RenameTab(string noteId, string current)
    {
        var dark = IsDark;
        var p = P;
        var dlg = new Window
        {
            Title = L.T("重命名便签"),
            Tag = "custom-theme",
            Width = 340,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Topmost = Topmost,
            Background = p.BgGround,
            Foreground = p.Ink,
            FontFamily = FontFamily,
        };
        dlg.SourceInitialized += (_, _) =>
        {
            Native.SetCapturable(dlg, !store.State.HideFromCaptures);
            Native.SetDarkTitleBar(dlg, dark);
        };
        var stack = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };
        var box = new TextBox
        {
            Text = current,
            Style = (Style)Application.Current.FindResource(dark ? "NightField" : "Field"),
            FontSize = 13.5,
        };
        stack.Children.Add(box);
        var btns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };
        var cancel = new Button { Content = L.T("取消"), Style = (Style)Application.Current.FindResource(dark ? "NightBtn" : "Btn"), Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = L.T("保存"), Style = (Style)Application.Current.FindResource("PrimaryBtn") };
        cancel.Click += (_, _) => dlg.Close();
        void Commit()
        {
            store.Rename(noteId, box.Text);
            RenderTabs();
            dlg.Close();
        }
        ok.Click += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Commit();
            else if (e.Key == Key.Escape) dlg.Close();
        };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        stack.Children.Add(btns);
        dlg.Content = stack;
        dlg.Loaded += (_, _) => { box.SelectAll(); box.Focus(); };
        dlg.ShowDialog();
    }

    private void RenderPreview()
    {
        previewHost.Children.Clear();
        tocEntries.Clear();
        activeTocIndex = -1;
        var content = store.Active.Content;
        var blocks = MarkdownDoc.Parse(content);
        var baseSize = store.State.FontSize;

        if (blocks.Count == 0)
        {
            previewHost.Children.Add(new TextBlock
            {
                Text = L.T("暂无内容，点击「编辑」粘贴文字或 Markdown。"),
                Foreground = P.Faint,
                FontSize = baseSize,
                Margin = new Thickness(0, 28, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            RefreshTocUi();
            return;
        }

        foreach (var block in blocks)
        {
            var el = RenderBlock(block, baseSize);
            previewHost.Children.Add(el);
            if (block is MdHeading h && el is FrameworkElement fe)
            {
                var title = MarkdownDoc.PlainText(h.Inlines);
                if (!string.IsNullOrWhiteSpace(title))
                    tocEntries.Add(new TocEntry(h.Level, title, h.LineIndex, fe));
            }
        }
        RefreshTocUi();
    }

    private void RebuildEditToc()
    {
        tocEntries.Clear();
        activeTocIndex = -1;
        var blocks = MarkdownDoc.Parse(store.Active.Content);
        foreach (var block in blocks)
        {
            if (block is MdHeading h)
            {
                var title = MarkdownDoc.PlainText(h.Inlines);
                if (!string.IsNullOrWhiteSpace(title))
                    tocEntries.Add(new TocEntry(h.Level, title, h.LineIndex, null));
            }
        }
        RefreshTocUi();
    }

    private void SetTocOpen(bool open)
    {
        store.State.TocOpen = open;
        store.Save();
        RefreshTocUi();
    }

    private void RefreshTocUi()
    {
        if (tocEntries.Count == 0)
        {
            tocToggleBtn.Visibility = Visibility.Collapsed;
            tocDrawer.Visibility = Visibility.Collapsed;
            return;
        }

        tocCountLabel.Text = tocEntries.Count.ToString();
        tocList.Children.Clear();
        var minLevel = tocEntries.Min(e => e.Level);

        for (var idx = 0; idx < tocEntries.Count; idx++)
        {
            var entry = tocEntries[idx];
            var entryIndex = idx;
            var isSelected = idx == activeTocIndex;
            var indent = Math.Max(0, entry.Level - minLevel) * 12;

            var p = P;
            var label = new TextBlock
            {
                Text = entry.Title,
                ToolTip = entry.Title,
                FontSize = entry.Level <= 2 ? 12 : 11.5,
                FontWeight = isSelected ? FontWeights.SemiBold : (entry.Level == 1 ? FontWeights.SemiBold : FontWeights.Normal),
                Foreground = isSelected ? p.Accent : (entry.Level <= 2 ? p.Ink : p.Muted),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var itemBorder = new Border
            {
                Background = isSelected ? p.AccentSoft : Brushes.Transparent,
                BorderBrush = isSelected ? p.Accent : Brushes.Transparent,
                BorderThickness = new Thickness(2.5, 0, 0, 0),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8 + indent, 5, 8, 5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                Child = label,
            };

            itemBorder.MouseEnter += (_, _) =>
            {
                if (entryIndex != activeTocIndex) itemBorder.Background = P.TocHoverBg;
            };
            itemBorder.MouseLeave += (_, _) =>
            {
                if (entryIndex != activeTocIndex) itemBorder.Background = Brushes.Transparent;
            };
            itemBorder.MouseLeftButtonUp += (_, _) => JumpToTocEntry(entryIndex);

            tocList.Children.Add(itemBorder);
        }

        var open = store.State.TocOpen;
        tocToggleBtn.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        tocDrawer.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private void JumpToTocEntry(int index)
    {
        if (index < 0 || index >= tocEntries.Count) return;
        activeTocIndex = index;
        var entry = tocEntries[index];
        RefreshTocUi();

        if (store.State.Preview && entry.Element != null)
        {
            previewHost.UpdateLayout();
            try
            {
                var pos = entry.Element.TransformToAncestor(previewHost).Transform(new Point(0, 0));
                previewScroll.ScrollToVerticalOffset(Math.Max(0, pos.Y - 8));
            }
            catch
            {
                entry.Element.BringIntoView();
            }
        }
        else if (!store.State.Preview)
        {
            var lineIdx = Math.Clamp(entry.LineIndex, 0, Math.Max(0, editor.LineCount - 1));
            var charIdx = editor.GetCharacterIndexFromLineIndex(lineIdx);
            if (charIdx >= 0) editor.CaretIndex = charIdx;
            editor.ScrollToLine(lineIdx);
            editor.Focus();
        }
    }

    private UIElement RenderBlock(MdBlock block, double baseSize) => block switch
    {
        MdHeading h => RenderHeading(h, baseSize),
        MdParagraph p => RenderParagraph(p, baseSize),
        MdBulletItem b => RenderBullet(b, baseSize),
        MdNumberedItem n => RenderNumbered(n, baseSize),
        MdTaskItem t => RenderTask(t, baseSize),
        MdQuote q => RenderQuote(q, baseSize),
        MdCodeBlock c => RenderCodeBlock(c, baseSize),
        MdTable tbl => RenderTable(tbl, baseSize),
        MdDivider => new Border { Height = 1, Background = P.BorderSubtle, Margin = new Thickness(0, 10, 0, 10) },
        _ => new FrameworkElement(),
    };

    private UIElement RenderHeading(MdHeading h, double baseSize)
    {
        var p = P;
        var scale = h.Level switch { 1 => 1.45, 2 => 1.26, 3 => 1.12, _ => 1.03 };
        var tb = BuildInlineText(h.Inlines, baseSize * scale, FontWeights.Bold, p.Ink);
        if (h.Level <= 2)
        {
            return new Border
            {
                BorderBrush = p.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 5),
                Margin = new Thickness(0, h.Level == 1 ? 6 : 12, 0, 8),
                Child = tb,
            };
        }
        tb.Margin = new Thickness(0, 10, 0, 5);
        return tb;
    }

    private UIElement RenderParagraph(MdParagraph p, double baseSize)
    {
        var tb = BuildInlineText(p.Inlines, baseSize, FontWeights.Normal, P.Ink);
        tb.Margin = new Thickness(0, 0, 0, 9);
        return tb;
    }

    private UIElement RenderBullet(MdBulletItem b, double baseSize)
    {
        var p = P;
        var dock = new DockPanel { Margin = new Thickness(b.Indent * 16, 0, 0, 5) };
        var bullet = new TextBlock
        {
            Text = b.Indent == 0 ? "•" : "◦",
            Foreground = p.Accent,
            FontSize = baseSize + 1,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(bullet, Dock.Left);
        dock.Children.Add(bullet);
        dock.Children.Add(BuildInlineText(b.Inlines, baseSize, FontWeights.Normal, p.Ink));
        return dock;
    }

    private UIElement RenderNumbered(MdNumberedItem n, double baseSize)
    {
        var p = P;
        var dock = new DockPanel { Margin = new Thickness(n.Indent * 16, 0, 0, 5) };
        var num = new TextBlock
        {
            Text = $"{n.Number}.",
            Foreground = p.Accent,
            FontSize = baseSize,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 7, 0),
            MinWidth = 18,
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(num, Dock.Left);
        dock.Children.Add(num);
        dock.Children.Add(BuildInlineText(n.Inlines, baseSize, FontWeights.Normal, p.Ink));
        return dock;
    }

    private UIElement RenderTask(MdTaskItem t, double baseSize)
    {
        var p = P;
        var dock = new DockPanel { Margin = new Thickness(t.Indent * 16, 0, 0, 6) };
        var cb = new CheckBox
        {
            IsChecked = t.Checked,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 3, 8, 0),
            Cursor = Cursors.Hand,
        };
        var lineIndex = t.LineIndex;
        cb.Click += (_, _) =>
        {
            var updated = StickyNoteStore.ToggleTaskCheckbox(store.Active.Content, lineIndex);
            store.UpdateContent(store.Active.Id, updated, saveNow: true);
            loading = true;
            editor.Text = updated;
            loading = false;
            RenderPreview();
            UpdateFooterInfo(saved: true);
        };
        DockPanel.SetDock(cb, Dock.Left);
        dock.Children.Add(cb);

        var tb = BuildInlineText(t.Inlines, baseSize, FontWeights.Normal, t.Checked ? p.Faint : p.Ink);
        if (t.Checked) tb.TextDecorations = TextDecorations.Strikethrough;
        dock.Children.Add(tb);
        return dock;
    }

    private UIElement RenderQuote(MdQuote q, double baseSize)
    {
        var p = P;
        return new Border
        {
            Background = p.QuoteBg,
            BorderBrush = p.Accent,
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 7, 7, 0),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 3, 0, 10),
            Child = BuildInlineText(q.Inlines, baseSize, FontWeights.Normal, p.QuoteInk),
        };
    }

    private UIElement RenderCodeBlock(MdCodeBlock c, double baseSize)
    {
        var p = P;
        var stack = new StackPanel();
        if (!string.IsNullOrWhiteSpace(c.Language))
        {
            stack.Children.Add(new TextBlock
            {
                Text = c.Language,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = p.Muted,
                Margin = new Thickness(0, 0, 0, 5),
            });
        }
        var codeBox = new TextBox
        {
            Text = c.Code,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = p.Ink,
            FontFamily = MonoFont,
            FontSize = Math.Max(11.5, baseSize - 1),
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
        };
        stack.Children.Add(codeBox);
        return new Border
        {
            Background = p.CodeBg,
            BorderBrush = p.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 3, 0, 10),
            Child = stack,
        };
    }

    private UIElement RenderTable(MdTable tbl, double baseSize)
    {
        var p = P;
        var cols = tbl.Headers.Count;
        if (cols == 0) return new FrameworkElement();
        var grid = new Grid();
        for (var c = 0; c < cols; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var totalRows = 1 + tbl.Rows.Count;
        for (var r = 0; r < totalRows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cellPad = cols >= 4 ? new Thickness(7, 5, 7, 5) : new Thickness(9, 6, 9, 6);
        var cellFontSize = cols >= 4 ? Math.Max(11.5, baseSize - 1.5) : Math.Max(12, baseSize - 0.5);

        void AddCell(int r, int c, IReadOnlyList<MdInline> inlines, bool isHeader)
        {
            var cell = new Border
            {
                Background = isHeader ? p.TableHeaderBg : (r % 2 == 0 ? p.TableRowAltBg : p.BgSurface),
                BorderBrush = p.BorderSubtle,
                BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                Padding = cellPad,
                Child = BuildInlineText(inlines, cellFontSize, isHeader ? FontWeights.SemiBold : FontWeights.Normal, p.Ink),
            };
            Grid.SetRow(cell, r);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (var c = 0; c < cols; c++) AddCell(0, c, tbl.Headers[c], isHeader: true);
        for (var r = 0; r < tbl.Rows.Count; r++)
            for (var c = 0; c < cols; c++) AddCell(r + 1, c, tbl.Rows[r][c], isHeader: false);

        return new Border
        {
            BorderBrush = p.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Margin = new Thickness(0, 3, 0, 10),
            Child = grid,
        };
    }

    private TextBlock BuildInlineText(IReadOnlyList<MdInline> inlines, double fontSize, FontWeight baseWeight, Brush baseBrush)
    {
        var p = P;
        var tb = new TextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            Foreground = baseBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = fontSize * 1.55,
        };

        foreach (var item in inlines)
        {
            switch (item)
            {
                case MdText t:
                    tb.Inlines.Add(new Run(t.Value));
                    break;
                case MdBold b:
                    tb.Inlines.Add(new Run(b.Value) { FontWeight = FontWeights.Bold });
                    break;
                case MdItalic it:
                    tb.Inlines.Add(new Run(it.Value) { FontStyle = FontStyles.Italic });
                    break;
                case MdBoldItalic bi:
                    tb.Inlines.Add(new Run(bi.Value) { FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic });
                    break;
                case MdStrike st:
                    tb.Inlines.Add(new Run(st.Value) { TextDecorations = TextDecorations.Strikethrough, Foreground = p.Muted });
                    break;
                case MdCode code:
                    tb.Inlines.Add(new Run(" " + code.Value + " ")
                    {
                        FontFamily = MonoFont,
                        FontSize = Math.Max(11.5, fontSize - 1),
                        Background = p.InlineCodeBg,
                        Foreground = p.InlineCodeInk,
                    });
                    break;
                case MdLink link:
                    var hl = new Hyperlink(new Run(link.Label)) { Foreground = p.Accent };
                    var targetUrl = link.Url;
                    hl.Click += (_, _) =>
                    {
                        if (!MarkdownDoc.IsSafeHttpUrl(targetUrl)) return;
                        try { Process.Start(new ProcessStartInfo(targetUrl) { UseShellExecute = true }); }
                        catch { }
                    };
                    tb.Inlines.Add(hl);
                    break;
                case MdLineBreak:
                    tb.Inlines.Add(new LineBreak());
                    break;
            }
        }
        return tb;
    }

    private static Button MakeModeButton(string label, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 11.5,
            Padding = new Thickness(9, 3, 9, 3),
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Style = MakePillButtonStyle(),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void StyleModeButton(Button btn, bool active)
    {
        var p = P;
        btn.Background = active ? p.ModeActiveBg : Brushes.Transparent;
        btn.Foreground = active ? p.Accent : p.Muted;
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private static Button MakeToolIconButton(string label, string tooltip, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            ToolTip = tooltip,
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Grey,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(7, 4, 7, 4),
            Margin = new Thickness(2, 0, 0, 0),
            Cursor = Cursors.Hand,
            Style = MakePillButtonStyle(),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Style MakePillButtonStyle()
    {
        var style = new Style(typeof(Button));
        var tpl = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        tpl.VisualTree = border;
        style.Setters.Add(new Setter(TemplateProperty, tpl));
        return style;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// Demo window used by `--snapshot` to capture both Edit and Markdown Preview views cleanly.
    internal static StickyNotesWindow ForSnapshot(bool preview)
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "huiyi-sticky-shot-" + Guid.NewGuid().ToString("N"));
        var demo = new StickyNoteStore(dir);
        demo.State.HideFromCaptures = true;
        demo.State.Topmost = true;
        demo.State.Preview = preview;
        demo.State.Notes.Clear();
        var n1 = new StickyNote
        {
            Title = "Q4 汇报提词",
            Content = """
                      # Q4 产品汇报要点

                      先用 **30 秒** 总结核心结果，再展开架构与隐私亮点。

                      - [x] 展示端侧低延迟实测数据（`< 200ms`）
                      - [ ] 强调共享屏幕时便签与字幕**对方完全不可见**
                      - [ ] 补充三端同步进度

                      > 提醒：客户问到定价时先说明标准版与开源许可，详情见 [项目主页](https://github.com/LingyiChen-AI/huiyi)。

                      | 平台 | 进度 | 说明 |
                      | --- | --- | --- |
                      | Windows | **已发布** | 安装包 + 命令行工具 |
                      | macOS | **已发布** | Apple 芯片 & Intel |
                      | Android | **已发布** | 面对面 180° 分屏 |

                      ```bash
                      huiyi list --limit 5 --json
                      ```
                      """,
        };
        var n2 = new StickyNote { Title = "面试问答", Content = "## 常见追问\n- 端侧模型如何选型？\n- 跨平台如何复用核心代码？" };
        demo.State.Notes.Add(n1);
        demo.State.Notes.Add(n2);
        demo.State.ActiveId = n1.Id;
        var w = new StickyNotesWindow(demo);
        w.Closed += (_, _) => { try { System.IO.Directory.Delete(dir, true); } catch { } };
        return w;
    }
}
