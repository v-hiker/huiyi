using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// Standalone, always-available, screen-share-invisible Markdown sticky notes window for macOS.
/// Keeps exact feature parity with Windows `StickyNotesWindow`: multi-tab local storage, long-document
/// scrolling, native Markdown rendering with clickable tasks, opacity, font size, and always-on-top.
public sealed class StickyNotesWindow : Window
{
    private sealed record NotePalette(
        IBrush BgGround,
        IBrush BgSurface,
        IBrush BorderSubtle,
        IBrush BorderFocus,
        IBrush Ink,
        IBrush Muted,
        IBrush Faint,
        IBrush Accent,
        IBrush AccentSoft,
        IBrush ModeTrackBg,
        IBrush ModeActiveBg,
        IBrush StealthBg,
        IBrush StealthBorder,
        IBrush StealthInk,
        IBrush VisibleBg,
        IBrush VisibleBorder,
        IBrush VisibleInk,
        IBrush CodeBg,
        IBrush InlineCodeBg,
        IBrush InlineCodeInk,
        IBrush QuoteBg,
        IBrush QuoteInk,
        IBrush TableHeaderBg,
        IBrush TableRowAltBg,
        IBrush AddBtnBg);

    private static readonly NotePalette DarkPalette = new(
        BgGround: Palette.Solid(0x15, 0x18, 0x24),
        BgSurface: Palette.Solid(0x1B, 0x1E, 0x2B),
        BorderSubtle: Palette.Solid(0x2B, 0x30, 0x44),
        BorderFocus: Palette.Solid(0x6C, 0x79, 0xF7),
        Ink: Palette.Solid(0xE8, 0xEA, 0xF2),
        Muted: Palette.Solid(0x9A, 0xA0, 0xB4),
        Faint: Palette.Solid(0x6E, 0x75, 0x8C),
        Accent: Palette.Solid(0x88, 0x94, 0xFF),
        AccentSoft: Palette.Solid(0x27, 0x2D, 0x49),
        ModeTrackBg: Palette.Solid(0x23, 0x28, 0x3A),
        ModeActiveBg: Palette.Solid(0x31, 0x38, 0x52),
        StealthBg: Palette.Solid(0x16, 0x32, 0x2A),
        StealthBorder: Palette.Solid(0x25, 0x66, 0x51),
        StealthInk: Palette.Solid(0x5E, 0xE6, 0xB4),
        VisibleBg: Palette.Solid(0x36, 0x29, 0x15),
        VisibleBorder: Palette.Solid(0x6D, 0x4E, 0x1D),
        VisibleInk: Palette.Solid(0xFB, 0xBF, 0x24),
        CodeBg: Palette.Solid(0x13, 0x16, 0x21),
        InlineCodeBg: Palette.Solid(0x26, 0x2C, 0x46),
        InlineCodeInk: Palette.Solid(0xA6, 0xB1, 0xFF),
        QuoteBg: Palette.Solid(0x21, 0x25, 0x36),
        QuoteInk: Palette.Solid(0xC9, 0xCE, 0xE0),
        TableHeaderBg: Palette.Solid(0x23, 0x28, 0x3B),
        TableRowAltBg: Palette.Solid(0x1F, 0x23, 0x33),
        AddBtnBg: Palette.Solid(0x24, 0x29, 0x3B));

    private static readonly NotePalette LightPalette = new(
        BgGround: Palette.Solid(0xF5, 0xF6, 0xFA),
        BgSurface: Brushes.White,
        BorderSubtle: Palette.Solid(0xE3, 0xE6, 0xEE),
        BorderFocus: Palette.Solid(0x4F, 0x5B, 0xD5),
        Ink: Palette.Solid(0x1E, 0x22, 0x35),
        Muted: Palette.Solid(0x64, 0x6B, 0x80),
        Faint: Palette.Solid(0x9A, 0xA1, 0xB2),
        Accent: Palette.Solid(0x4F, 0x5B, 0xD5),
        AccentSoft: Palette.Solid(0xEC, 0xEE, 0xFC),
        ModeTrackBg: Palette.Solid(0xEE, 0xF0, 0xF6),
        ModeActiveBg: Brushes.White,
        StealthBg: Palette.Solid(0xE8, 0xF8, 0xF2),
        StealthBorder: Palette.Solid(0xB8, 0xE6, 0xD4),
        StealthInk: Palette.Solid(0x13, 0x7A, 0x56),
        VisibleBg: Palette.Solid(0xFF, 0xF7, 0xE6),
        VisibleBorder: Palette.Solid(0xF3, 0xD6, 0x9F),
        VisibleInk: Palette.Solid(0x9A, 0x5B, 0x13),
        CodeBg: Palette.Solid(0xF1, 0xF3, 0xF9),
        InlineCodeBg: Palette.Solid(0xEC, 0xEE, 0xFC),
        InlineCodeInk: Palette.Solid(0x4F, 0x5B, 0xD5),
        QuoteBg: Palette.Solid(0xF6, 0xF7, 0xFC),
        QuoteInk: Palette.Solid(0x64, 0x6B, 0x80),
        TableHeaderBg: Palette.Solid(0xF3, 0xF5, 0xFA),
        TableRowAltBg: Palette.Solid(0xFA, 0xFB, 0xFE),
        AddBtnBg: Brushes.White);

    private static readonly FontFamily MonoFont = new("Menlo, SF Mono, Monaco, monospace");

    private readonly StickyNoteStore store;
    private readonly DispatcherTimer saveTimer;
    private bool loading;

    private bool IsDark => store.State.EffectiveDark(Palette.IsDark);
    private NotePalette P => IsDark ? DarkPalette : LightPalette;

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
    private readonly ScrollViewer previewScroll;
    private readonly StackPanel previewHost;
    private readonly Border footer;
    private readonly TextBlock opacityTitleLabel;
    private readonly Slider opacitySlider;
    private readonly TextBlock opacityLabel;
    private readonly TextBlock footerInfo;

    private IntPtr NativeHandle => TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } h ? h.Handle : IntPtr.Zero;

    public StickyNotesWindow(StickyNoteStore? customStore = null)
    {
        store = customStore ?? new StickyNoteStore();
        var st = store.State;

        Title = L.T("会议便签");
        Icon = Icons.Window();
        Width = st.Width;
        Height = st.Height;
        MinWidth = 360;
        MinHeight = 320;
        Topmost = st.Topmost;
        Opacity = StickyNotesState.ClampOpacity(st.Opacity);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        saveTimer.Tick += (_, _) =>
        {
            saveTimer.Stop();
            FlushActiveNote();
        };

        var root = new DockPanel();

        // 1. Top Toolbar
        var rightTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
        };
        editModeBtn = MakeModeButton(L.T("编辑"), () => SetPreview(false));
        previewModeBtn = MakeModeButton(L.T("预览"), () => SetPreview(true));
        modeWrap = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(2),
            Margin = new Thickness(0, 0, 4, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { editModeBtn, previewModeBtn } },
        };
        rightTools.Children.Add(modeWrap);

        themeBtn = MakeToolButton("☀", L.T("切换浅色外观"), () =>
        {
            var next = !IsDark;
            store.State.ThemeOverride = next;
            store.State.DarkTheme = next;
            store.Save();
            ApplyTheme();
        });
        rightTools.Children.Add(themeBtn);

        pinBtn = MakeToolButton("📌", L.T("窗口置顶"), () =>
        {
            store.State.Topmost = !store.State.Topmost;
            Topmost = store.State.Topmost;
            store.Save();
            RenderToolbarState();
        });
        rightTools.Children.Add(pinBtn);
        fontDownBtn = MakeToolButton("A-", L.T("减小字号"), () => AdjustFontSize(-1));
        fontUpBtn = MakeToolButton("A+", L.T("增大字号"), () => AdjustFontSize(1));
        rightTools.Children.Add(fontDownBtn);
        rightTools.Children.Add(fontUpBtn);
        copyBtn = MakeToolButton(L.T("复制"), L.T("复制当前便签内容"), () => _ = CopyActiveNote());
        rightTools.Children.Add(copyBtn);
        DockPanel.SetDock(rightTools, Dock.Right);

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
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stealthBtn = new Button
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { stealthDot, stealthText },
            },
            Padding = new Thickness(9, 4, 10, 4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        stealthBtn.Click += (_, _) =>
        {
            store.State.HideFromCaptures = !store.State.HideFromCaptures;
            ApplyCaptureProtection();
            store.Save();
            RenderToolbarState();
        };

        header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 9),
            Child = new DockPanel { Children = { rightTools, stealthBtn } },
        };
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // 2. Multi-Tab Strip
        addTabBtn = new Button
        {
            Content = "＋",
            Width = 28,
            Height = 26,
            FontSize = 14,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(addTabBtn, L.T("新建便签"));
        addTabBtn.Click += (_, _) =>
        {
            FlushActiveNote();
            store.AddNote();
            LoadActiveNote(focusEditor: !store.State.Preview);
            RenderTabs();
        };
        DockPanel.SetDock(addTabBtn, Dock.Right);

        tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var tabScroll = new ScrollViewer
        {
            Content = tabStrip,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        tabBar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6),
            Child = new DockPanel { Children = { addTabBtn, tabScroll } },
        };
        DockPanel.SetDock(tabBar, Dock.Top);
        root.Children.Add(tabBar);

        // 3. Footer Bar
        footerInfo = new TextBlock
        {
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(footerInfo, Dock.Right);

        opacitySlider = new Slider
        {
            Minimum = 10,
            Maximum = 100,
            Width = 96,
            VerticalAlignment = VerticalAlignment.Center,
            Value = Math.Round(Opacity * 100),
        };
        opacityLabel = new TextBlock
        {
            Text = $"{Math.Round(Opacity * 100):0}%",
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 34,
        };
        opacitySlider.PropertyChanged += (_, e) =>
        {
            if (loading || e.Property != RangeBase.ValueProperty) return;
            var v = StickyNotesState.ClampOpacity(opacitySlider.Value / 100.0);
            Opacity = v;
            store.State.Opacity = v;
            opacityLabel.Text = $"{Math.Round(v * 100):0}%";
            saveTimer.Stop();
            saveTimer.Start();
        };
        opacityTitleLabel = new TextBlock { Text = L.T("透明度"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var opRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                opacityTitleLabel,
                opacitySlider,
                opacityLabel,
            },
        };
        footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 7),
            Child = new DockPanel { Children = { footerInfo, opRow } },
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // 4. Main Content (Scrollable Edit + Scrollable Preview)
        editor = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            FontSize = st.FontSize,
            Padding = new Thickness(16, 14, 16, 20),
            VerticalContentAlignment = VerticalAlignment.Top,
            PlaceholderText = L.T("粘贴文字或 Markdown 提词稿…\n支持 # 标题、**加粗**、- [ ] 待办、代码块、表格，按 Ctrl+E 切换渲染预览。"),
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, ScrollBarVisibility.Disabled);
        editor.TextChanged += (_, _) =>
        {
            if (loading) return;
            store.UpdateContent(store.Active.Id, editor.Text ?? "", saveNow: false);
            UpdateFooterInfo(saved: false);
            saveTimer.Stop();
            saveTimer.Start();
            RenderTabs();
        };

        previewHost = new StackPanel { Margin = new Thickness(18, 14, 18, 24), Spacing = 2 };
        previewScroll = new ScrollViewer
        {
            Content = previewHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsVisible = false,
        };

        bodyHost = new Grid { Children = { editor, previewScroll } };
        root.Children.Add(bodyHost);

        Content = root;

        KeyDown += (_, e) =>
        {
            var meta = e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (meta && e.Key == Key.E)
            {
                SetPreview(!store.State.Preview);
                e.Handled = true;
            }
            else if (meta && e.Key == Key.N)
            {
                FlushActiveNote();
                store.AddNote();
                LoadActiveNote(focusEditor: !store.State.Preview);
                RenderTabs();
                e.Handled = true;
            }
        };

        Opened += (_, _) => ApplyCaptureProtection();
        Closing += (_, _) =>
        {
            saveTimer.Stop();
            FlushActiveNote();
            if (WindowState == WindowState.Normal)
            {
                store.State.Width = Width;
                store.State.Height = Height;
                store.Save();
            }
        };

        Action onGlobalThemeChanged = () => Dispatcher.UIThread.Post(() =>
        {
            if (store.State.ThemeOverride != null)
            {
                store.State.ThemeOverride = null;
                store.Save();
            }
            ApplyTheme();
        });
        Palette.ThemeChanged += onGlobalThemeChanged;
        Closed += (_, _) => Palette.ThemeChanged -= onGlobalThemeChanged;

        LoadActiveNote(focusEditor: false);
        ApplyTheme();
        ApplyModeVisibility();
    }

    private void ApplyTheme()
    {
        var p = P;
        Background = p.BgGround;
        Foreground = p.Ink;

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
        editor.Background = p.BgSurface;
        editor.Foreground = p.Ink;
        previewScroll.Background = p.BgSurface;

        footer.Background = p.BgSurface;
        footer.BorderBrush = p.BorderSubtle;
        opacityTitleLabel.Foreground = p.Muted;
        opacityLabel.Foreground = p.Muted;
        footerInfo.Foreground = p.Muted;

        RenderToolbarState();
        RenderTabs();
        if (store.State.Preview) RenderPreview();
    }

    private void ApplyCaptureProtection()
    {
        if (NativeHandle != IntPtr.Zero)
            MacWindows.SetCapturable(NativeHandle, !store.State.HideFromCaptures);
    }

    private void FlushActiveNote()
    {
        store.UpdateContent(store.Active.Id, editor.Text ?? "", saveNow: true);
        UpdateFooterInfo(saved: true);
    }

    private void LoadActiveNote(bool focusEditor)
    {
        loading = true;
        try
        {
            editor.Text = store.Active.Content;
            UpdateFooterInfo(saved: true);
        }
        finally
        {
            loading = false;
        }
        if (store.State.Preview) RenderPreview();
        else if (focusEditor) editor.Focus();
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
        editor.IsVisible = !preview;
        previewScroll.IsVisible = preview;
        if (preview) RenderPreview();
    }

    private void AdjustFontSize(double delta)
    {
        var next = StickyNotesState.ClampFontSize(store.State.FontSize + delta);
        if (Math.Abs(next - store.State.FontSize) < 0.1) return;
        store.State.FontSize = next;
        editor.FontSize = next;
        store.Save();
        if (store.State.Preview) RenderPreview();
    }

    private async Task CopyActiveNote()
    {
        try
        {
            if (Clipboard is { } cb && !string.IsNullOrEmpty(editor.Text))
                await cb.SetTextAsync(editor.Text);
            copyBtn.Content = L.T("已复制");
            await Task.Delay(1400);
            copyBtn.Content = L.T("复制");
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
        ToolTip.SetTip(stealthBtn, hidden
            ? L.T("共享屏幕、录屏和截图时对方看不到此便签；点击可临时允许捕获")
            : L.T("当前共享屏幕和截图可见；点击重新对对方隐藏"));

        var preview = store.State.Preview;
        StyleModeButton(editModeBtn, !preview);
        StyleModeButton(previewModeBtn, preview);

        themeBtn.Content = IsDark ? "☀" : "🌙";
        ToolTip.SetTip(themeBtn, IsDark ? L.T("切换浅色外观") : L.T("切换深色外观"));

        pinBtn.Background = store.State.Topmost ? p.AccentSoft : Brushes.Transparent;
        pinBtn.Foreground = store.State.Topmost ? p.Accent : p.Muted;
        ToolTip.SetTip(pinBtn, store.State.Topmost ? L.T("已置顶（点击取消置顶）") : L.T("窗口置顶"));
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
            var noteId = note.Id;

            var p = P;
            var closeBtn = new Button
            {
                Content = "×",
                FontSize = 12,
                Foreground = p.Faint,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(4, 0, 2, 0),
                Margin = new Thickness(4, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(closeBtn, store.State.Notes.Count == 1 ? L.T("清空此便签") : L.T("删除此便签"));
            closeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                FlushActiveNote();
                store.Remove(noteId);
                Action onGlobalThemeChanged = () => Dispatcher.UIThread.Post(() =>
        {
            if (store.State.ThemeOverride != null)
            {
                store.State.ThemeOverride = null;
                store.Save();
            }
            ApplyTheme();
        });
        Palette.ThemeChanged += onGlobalThemeChanged;
        Closed += (_, _) => Palette.ThemeChanged -= onGlobalThemeChanged;

        LoadActiveNote(focusEditor: false);
                RenderTabs();
            };

            var titleBlock = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = isActive ? FontWeight.SemiBold : FontWeight.Normal,
                Foreground = isActive ? p.Accent : p.Ink,
                MaxWidth = 128,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var pill = new Border
            {
                Background = isActive ? p.BgSurface : Brushes.Transparent,
                BorderBrush = isActive ? p.BorderFocus : p.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 4, 6, 4),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { titleBlock, closeBtn },
                },
            };
            pill.PointerPressed += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    _ = RenameTabAsync(noteId, label);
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

    private async Task RenameTabAsync(string noteId, string current)
    {
        var box = new TextBox { Text = current, FontSize = 13.5 };
        var cancel = new Button { Content = L.T("取消") };
        var ok = new Button { Content = L.T("保存"), Classes = { "primary" } };
        var dlg = new Window
        {
            Title = L.T("重命名便签"),
            Width = 340,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Topmost = Topmost,
            RequestedThemeVariant = IsDark ? ThemeVariant.Dark : ThemeVariant.Light,
            Background = P.BgGround,
            Foreground = P.Ink,
            Content = new StackPanel
            {
                Margin = new Thickness(18, 16),
                Spacing = 12,
                Children =
                {
                    box,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, ok },
                    },
                },
            },
        };
        dlg.Opened += (_, _) =>
        {
            if (dlg.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } h)
                MacWindows.SetCapturable(h.Handle, !store.State.HideFromCaptures);
            box.SelectAll();
            box.Focus();
        };
        void Commit()
        {
            store.Rename(noteId, box.Text ?? "");
            RenderTabs();
            dlg.Close();
        }
        cancel.Click += (_, _) => dlg.Close();
        ok.Click += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) Commit();
            else if (e.Key == Key.Escape) dlg.Close();
        };
        await dlg.ShowDialog(this);
    }

    private void RenderPreview()
    {
        previewHost.Children.Clear();
        var blocks = MarkdownDoc.Parse(store.Active.Content);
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
            return;
        }

        foreach (var block in blocks)
            previewHost.Children.Add(RenderBlock(block, baseSize));
    }

    private Control RenderBlock(MdBlock block, double baseSize) => block switch
    {
        MdHeading h => RenderHeading(h, baseSize),
        MdParagraph p => RenderParagraph(p, baseSize),
        MdBulletItem b => RenderBullet(b, baseSize),
        MdNumberedItem n => RenderNumbered(n, baseSize),
        MdTaskItem t => RenderTask(t, baseSize),
        MdQuote q => RenderQuote(q, baseSize),
        MdCodeBlock c => RenderCodeBlock(c, baseSize),
        MdTable tbl => RenderTable(tbl, baseSize),
        MdDivider => new Border { Height = 1, Background = P.BorderSubtle, Margin = new Thickness(0, 10) },
        _ => new Border(),
    };

    private Control RenderHeading(MdHeading h, double baseSize)
    {
        var p = P;
        var scale = h.Level switch { 1 => 1.45, 2 => 1.26, 3 => 1.12, _ => 1.03 };
        var tb = BuildInlineText(h.Inlines, baseSize * scale, FontWeight.Bold, p.Ink);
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

    private Control RenderParagraph(MdParagraph p, double baseSize)
    {
        var tb = BuildInlineText(p.Inlines, baseSize, FontWeight.Normal, P.Ink);
        tb.Margin = new Thickness(0, 0, 0, 8);
        return tb;
    }

    private Control RenderBullet(MdBulletItem b, double baseSize)
    {
        var p = P;
        var bullet = new TextBlock
        {
            Text = b.Indent == 0 ? "•" : "◦",
            Foreground = p.Accent,
            FontSize = baseSize + 1,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(bullet, Dock.Left);
        return new DockPanel
        {
            Margin = new Thickness(b.Indent * 16, 0, 0, 5),
            Children = { bullet, BuildInlineText(b.Inlines, baseSize, FontWeight.Normal, p.Ink) },
        };
    }

    private Control RenderNumbered(MdNumberedItem n, double baseSize)
    {
        var p = P;
        var num = new TextBlock
        {
            Text = $"{n.Number}.",
            Foreground = p.Accent,
            FontSize = baseSize,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 7, 0),
            MinWidth = 18,
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(num, Dock.Left);
        return new DockPanel
        {
            Margin = new Thickness(n.Indent * 16, 0, 0, 5),
            Children = { num, BuildInlineText(n.Inlines, baseSize, FontWeight.Normal, p.Ink) },
        };
    }

    private Control RenderTask(MdTaskItem t, double baseSize)
    {
        var p = P;
        var cb = new CheckBox
        {
            IsChecked = t.Checked,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -1, 6, 0),
            MinHeight = 0,
            Padding = new Thickness(0),
        };
        var lineIndex = t.LineIndex;
        cb.IsCheckedChanged += (_, _) =>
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
        var tb = BuildInlineText(t.Inlines, baseSize, FontWeight.Normal, t.Checked ? p.Faint : p.Ink);
        if (t.Checked) tb.TextDecorations = TextDecorations.Strikethrough;
        return new DockPanel
        {
            Margin = new Thickness(t.Indent * 16, 0, 0, 5),
            Children = { cb, tb },
        };
    }

    private Control RenderQuote(MdQuote q, double baseSize)
    {
        var p = P;
        return new Border
        {
            Background = p.QuoteBg,
            BorderBrush = p.Accent,
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(0, 7, 7, 0),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(0, 3, 0, 10),
            Child = BuildInlineText(q.Inlines, baseSize, FontWeight.Normal, p.QuoteInk),
        };
    }

    private Control RenderCodeBlock(MdCodeBlock c, double baseSize)
    {
        var p = P;
        var stack = new StackPanel { Spacing = 5 };
        if (!string.IsNullOrWhiteSpace(c.Language))
        {
            stack.Children.Add(new TextBlock
            {
                Text = c.Language,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = p.Muted,
            });
        }
        var codeView = new SelectableTextBlock
        {
            Text = c.Code,
            FontFamily = MonoFont,
            FontSize = Math.Max(11.5, baseSize - 1),
            Foreground = p.Ink,
        };
        stack.Children.Add(new ScrollViewer
        {
            Content = codeView,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        return new Border
        {
            Background = p.CodeBg,
            BorderBrush = p.BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9),
            Margin = new Thickness(0, 3, 0, 10),
            Child = stack,
        };
    }

    private Control RenderTable(MdTable tbl, double baseSize)
    {
        var p = P;
        var cols = tbl.Headers.Count;
        if (cols == 0) return new Border();
        var grid = new Grid();
        for (var c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var r = 0; r < 1 + tbl.Rows.Count; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        void AddCell(int r, int c, IReadOnlyList<MdInline> inlines, bool isHeader)
        {
            var cell = new Border
            {
                Background = isHeader ? p.TableHeaderBg : (r % 2 == 0 ? p.TableRowAltBg : p.BgSurface),
                BorderBrush = p.BorderSubtle,
                BorderThickness = new Thickness(c == 0 ? 0 : 1, r == 0 ? 0 : 1, 0, 0),
                Padding = new Thickness(9, 6),
                Child = BuildInlineText(inlines, Math.Max(12, baseSize - 0.5), isHeader ? FontWeight.SemiBold : FontWeight.Normal, p.Ink),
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

    private SelectableTextBlock BuildInlineText(IReadOnlyList<MdInline> inlines, double fontSize, FontWeight baseWeight, IBrush baseBrush)
    {
        var p = P;
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = baseWeight,
            Foreground = baseBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = fontSize * 1.55,
            Inlines = new InlineCollection(),
        };

        foreach (var item in inlines)
        {
            switch (item)
            {
                case MdText t:
                    tb.Inlines.Add(new Run(t.Value));
                    break;
                case MdBold b:
                    tb.Inlines.Add(new Run(b.Value) { FontWeight = FontWeight.Bold });
                    break;
                case MdItalic it:
                    tb.Inlines.Add(new Run(it.Value) { FontStyle = FontStyle.Italic });
                    break;
                case MdBoldItalic bi:
                    tb.Inlines.Add(new Run(bi.Value) { FontWeight = FontWeight.Bold, FontStyle = FontStyle.Italic });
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
                    var linkBtn = new Button
                    {
                        Content = link.Label,
                        Foreground = p.Accent,
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        FontSize = fontSize,
                        Cursor = new Cursor(StandardCursorType.Hand),
                    };
                    var url = link.Url;
                    linkBtn.Click += (_, _) =>
                    {
                        if (MarkdownDoc.IsSafeHttpUrl(url)) MacWindows.Open(url);
                    };
                    tb.Inlines.Add(new InlineUIContainer(linkBtn));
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
            Padding = new Thickness(9, 3),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void StyleModeButton(Button btn, bool active)
    {
        var p = P;
        btn.Background = active ? p.ModeActiveBg : Brushes.Transparent;
        btn.Foreground = active ? p.Accent : p.Muted;
        btn.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
    }

    private static Button MakeToolButton(string label, string tooltip, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Grey,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(7, 4),
            CornerRadius = new CornerRadius(6),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(b, tooltip);
        b.Click += (_, _) => onClick();
        return b;
    }
}
