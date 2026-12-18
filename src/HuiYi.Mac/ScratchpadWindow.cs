using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// 随手记: the meeting's own notes in a roomy editor, with quick tags and a timestamp (the Windows
/// app's ScratchpadWindow). Opened from the live panel (which never takes the keyboard) and from the
/// records' 展开编辑; `onSave` gets the text on 保存笔记 or ⌘↩.
public sealed class ScratchpadWindow : Window
{
    private static readonly IBrush BorderSubtle = Palette.Line;
    private static readonly IBrush StarBg = Palette.WarnSoft;
    private static readonly IBrush StarBorder = Palette.WarnBorder;
    private static readonly IBrush StarInk = Palette.Warn;
    private static readonly IBrush ChipHover = Palette.PrimarySoft;

    private readonly TextBox editor;
    private readonly TextBlock charCount = new() { FontSize = 11.5, Foreground = Palette.Grey, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button clearBtn;

    public ScratchpadWindow(Session session, Action<string> onSave)
    {
        Title = L.T("随手记");
        Icon = Icons.Window();
        Width = 520;
        Height = 420;
        MinWidth = 420;
        MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = Palette.Ground;
        Foreground = Palette.Ink;

        // Header
        var starred = session.Lines.Where(l => l.Starred == true).ToList();
        var pill = new Border
        {
            Background = starred.Count > 0 ? StarBg : Palette.Ground, BorderBrush = starred.Count > 0 ? StarBorder : BorderSubtle,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 4),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            Child = new TextBlock
            {
                Text = starred.Count > 0 ? L.F("★ {0} 句已标星", starred.Count) : session.DisplayTitle, FontSize = 11.5, FontWeight = FontWeight.Medium,
                Foreground = starred.Count > 0 ? StarInk : Palette.Grey, MaxWidth = 170, TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        DockPanel.SetDock(pill, Dock.Right);
        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Palette.PrimarySoft,
            Child = new ContentControl { Foreground = Palette.Primary, Content = Glyphs.Icon(Glyphs.Pencil, 15), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        DockPanel.SetDock(badge, Dock.Left);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = L.T("随手记"), FontSize = 15, FontWeight = FontWeight.SemiBold });
        titles.Children.Add(new TextBlock { Text = L.T("AI 整理纪要时会优先纳入"), FontSize = 11.5, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        var header = new Border
        {
            Background = Palette.Surface, BorderBrush = BorderSubtle, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(18, 13),
            Child = new DockPanel { Children = { pill, badge, titles } },
        };
        DockPanel.SetDock(header, Dock.Top);

        // The editor
        editor = new TextBox
        {
            Classes = { "bare" }, Text = session.UserNotes ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
            FontSize = 14, LineHeight = 22, Padding = new Thickness(0), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            PlaceholderText = L.T("点上方标签快速记录，或直接输入你的会议重点、待确认问题…"),
        };
        var editorCard = new Border
        {
            Background = Palette.Surface, BorderBrush = BorderSubtle, BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12),
            BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 2, Blur = 12, Color = Color.FromArgb(0x0A, 0x1E, 0x22, 0x35) }),
            Child = editor,
        };
        editor.GotFocus += (_, _) => editorCard.BorderBrush = Palette.Primary;
        editor.LostFocus += (_, _) => editorCard.BorderBrush = BorderSubtle;
        editor.TextChanged += (_, _) => RefreshState();

        // Footer
        clearBtn = new Button { Content = L.T("清空"), Classes = { "ghost" }, FontSize = 12, Padding = new Thickness(10, 5) };
        clearBtn.Click += (_, _) => { editor.Text = ""; editor.Focus(); };
        var cancel = new Button { Content = L.T("取消"), Padding = new Thickness(14, 6) };
        cancel.Click += (_, _) => Close();
        var save = new Button { Content = L.T("保存笔记"), Classes = { "primary" }, Padding = new Thickness(18, 6) };
        void CommitAndClose()
        {
            onSave(editor.Text ?? "");
            Close();
        }
        save.Click += (_, _) => CommitAndClose();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { clearBtn, cancel, save } };
        DockPanel.SetDock(buttons, Dock.Right);
        var info = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { charCount, new TextBlock { Text = "  ·  " + L.T("⌘↩ 保存"), FontSize = 11.5, Foreground = Palette.Grey2, VerticalAlignment = VerticalAlignment.Center } },
        };
        var footer = new Border
        {
            Background = Palette.Surface, BorderBrush = BorderSubtle, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 11),
            Child = new DockPanel { Children = { buttons, info } },
        };
        DockPanel.SetDock(footer, Dock.Bottom);

        // Quick tags, the editor, and the latest starred line
        var tags = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        (string Label, Func<string> Snippet)[] snippets =
        [
            ("+ 结论", () => L.T("- 【结论】")), ("+ 待办", () => L.T("- 【待办】")), ("+ 风险", () => L.T("- 【风险】")),
            ("+ 待确认", () => L.T("- 【待确认】")), ("⏱ 时间戳", () => $"[{DateTime.Now:HH:mm}] "),
        ];
        foreach (var (label, snippet) in snippets)
        {
            var chip = new Border
            {
                Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4), Margin = new Thickness(0, 0, 6, 4),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new TextBlock { Text = L.T(label), FontSize = 11.5, FontWeight = FontWeight.Medium, Foreground = Palette.Primary },
            };
            chip.PointerEntered += (_, _) => chip.Background = ChipHover;
            chip.PointerExited += (_, _) => chip.Background = Palette.PrimarySoft;
            chip.PointerReleased += (_, _) => Insert(snippet());
            tags.Children.Add(chip);
        }
        DockPanel.SetDock(tags, Dock.Top);
        var body = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };
        body.Children.Add(tags);
        if (starred.Count > 0)
        {
            var star = new Border
            {
                Background = StarBg, BorderBrush = StarBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8), Margin = new Thickness(0, 10, 0, 0),
                Child = new TextBlock
                {
                    Text = $"★ {L.F("已标星 {0} 句原话，最近一句：", starred.Count)}“{starred[^1].Src.Trim()}”",
                    FontSize = 11.5, Foreground = StarInk, TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            DockPanel.SetDock(star, Dock.Bottom);
            body.Children.Add(star);
        }
        body.Children.Add(editorCard);

        Content = new DockPanel { Children = { header, footer, body } };

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { e.Handled = true; CommitAndClose(); }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        RefreshState();
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            editor.Focus();
            editor.CaretIndex = (editor.Text ?? "").Length;
        }, DispatcherPriority.Loaded);
    }

    /// Opens it in front: the app may not be active (the live panel never takes the keyboard).
    public void ShowInFront(Window? owner)
    {
        if (owner is { IsVisible: true } and not FloatingWindow) Show(owner);
        else Show();
        MacWindows.ActivateApp();
        Activate();
    }

    private void Insert(string snippet)
    {
        var text = editor.Text ?? "";
        var pos = Math.Clamp(editor.CaretIndex, 0, text.Length);
        var newLine = snippet.StartsWith('-') && pos > 0 && text[pos - 1] != '\n';
        var insert = (newLine ? "\n" : "") + snippet;
        editor.Text = text.Insert(pos, insert);
        editor.CaretIndex = pos + insert.Length;
        editor.Focus();
    }

    private void RefreshState()
    {
        var len = (editor.Text ?? "").Trim().Length;
        charCount.Text = L.F("{0} 字", len);
        clearBtn.IsVisible = len > 0;
    }
}
