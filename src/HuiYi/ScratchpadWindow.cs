using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HuiYi.App;

/// Granola-style scratchpad dialog opened from the live panel (keeps NotesWindow WS_EX_NOACTIVATE intact).
public sealed class ScratchpadWindow : Window
{
    private static Brush BgGround => Theme.Ground;
    private static Brush BorderSubtle => Theme.Line;
    private static Brush BorderFocus => Theme.Primary;
    private static Brush StarBg => Theme.WarnSoft;
    private static Brush StarBorder => Theme.WarnBorder;
    private static Brush StarInk => Theme.Warn;
    private static Brush ChipHover => Theme.PrimarySoft;

    private readonly TextBox editor;
    private readonly TextBlock placeholder;
    private readonly TextBlock charCount;
    private readonly Button clearBtn;
    private readonly Border editorCard;

    public string ResultText => editor.Text;

    public ScratchpadWindow(Session session, Action<string> onSave)
    {
        Title = L.T("随手记");
        Width = 520;
        Height = 420;
        MinWidth = 420;
        MinHeight = 330;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        Background = BgGround;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var root = new DockPanel();

        // 1. Elevated White Header Bar
        var headerBar = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 13, 18, 13),
        };
        var headerDock = new DockPanel();

        var starredLines = session.Lines.Where(l => l.Starred == true).ToList();
        var rightPill = new Border
        {
            Background = starredLines.Count > 0 ? StarBg : BgGround,
            BorderBrush = starredLines.Count > 0 ? StarBorder : BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 4, 9, 4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
            Child = new TextBlock
            {
                Text = starredLines.Count > 0
                    ? L.F("★ {0} 句已标星", starredLines.Count)
                    : session.DisplayTitle,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = starredLines.Count > 0 ? StarInk : Theme.Grey,
                MaxWidth = 170,
                TextTrimming = TextTrimming.CharacterEllipsis,
            },
        };
        DockPanel.SetDock(rightPill, Dock.Right);
        headerDock.Children.Add(rightPill);

        var titleCluster = new DockPanel();
        var iconBadge = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 0, 11, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.PrimarySoft,
            Child = new TextBlock
            {
                Text = "✎",
                FontSize = 15,
                Foreground = Theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(iconBadge, Dock.Left);
        titleCluster.Children.Add(iconBadge);

        var titleLines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleLines.Children.Add(new TextBlock
        {
            Text = L.T("随手记"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
        });
        titleLines.Children.Add(new TextBlock
        {
            Text = L.T("AI 整理纪要时会优先纳入"),
            FontSize = 11.5,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleCluster.Children.Add(titleLines);
        headerDock.Children.Add(titleCluster);
        headerBar.Child = headerDock;
        DockPanel.SetDock(headerBar, Dock.Top);
        root.Children.Add(headerBar);

        // 2. Bottom Action Bar
        var footerBar = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 11, 18, 11),
        };
        var footerDock = new DockPanel();

        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        clearBtn = new Button
        {
            Content = L.T("清空"),
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            FontSize = 12,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 6, 0),
            Cursor = Cursors.Hand,
        };
        clearBtn.Click += (_, _) => { editor!.Text = ""; editor.Focus(); };
        var cancelBtn = new Button
        {
            Content = L.T("取消"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Cursor = Cursors.Hand,
        };
        cancelBtn.Click += (_, _) => Close();
        var saveBtn = new Button
        {
            Content = L.T("保存笔记"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(18, 6, 18, 6),
            Cursor = Cursors.Hand,
        };
        void CommitAndClose()
        {
            onSave(editor!.Text);
            Close();
        }
        saveBtn.Click += (_, _) => CommitAndClose();
        rightBtns.Children.Add(clearBtn);
        rightBtns.Children.Add(cancelBtn);
        rightBtns.Children.Add(saveBtn);
        DockPanel.SetDock(rightBtns, Dock.Right);
        footerDock.Children.Add(rightBtns);

        var leftInfo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        charCount = new TextBlock { FontSize = 11.5, Foreground = Theme.Grey, VerticalAlignment = VerticalAlignment.Center };
        leftInfo.Children.Add(charCount);
        leftInfo.Children.Add(new TextBlock
        {
            Text = "  ·  " + L.T("Ctrl+Enter 保存"),
            FontSize = 11.5,
            Foreground = Theme.Grey2,
            VerticalAlignment = VerticalAlignment.Center,
        });
        footerDock.Children.Add(leftInfo);
        footerBar.Child = footerDock;
        DockPanel.SetDock(footerBar, Dock.Bottom);
        root.Children.Add(footerBar);

        // 3. Main Body: Quick Tag Pills + Paper Editor Card + Optional Starred Preview
        var body = new DockPanel { Margin = new Thickness(18, 12, 18, 14) };

        // Quick-insert tag pills
        var tagRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var tags = new (string LabelKey, Func<string> Snippet)[]
        {
            ("+ 结论", () => L.T("- 【结论】")),
            ("+ 待办", () => L.T("- 【待办】")),
            ("+ 风险", () => L.T("- 【风险】")),
            ("+ 待确认", () => L.T("- 【待确认】")),
            ("⏱ 时间戳", () => $"[{DateTime.Now:HH:mm}] "),
        };
        foreach (var (labelKey, snippet) in tags)
        {
            var captured = snippet;
            var pill = new Border
            {
                Background = Theme.PrimarySoft,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 6, 4),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = L.T(labelKey),
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = Theme.Primary,
                },
            };
            pill.MouseEnter += (_, _) => pill.Background = ChipHover;
            pill.MouseLeave += (_, _) => pill.Background = Theme.PrimarySoft;
            pill.MouseLeftButtonUp += (_, _) => InsertSnippet(captured());
            tagRow.Children.Add(pill);
        }
        DockPanel.SetDock(tagRow, Dock.Top);
        body.Children.Add(tagRow);

        // Optional compact preview of starred lines when present
        if (starredLines.Count > 0)
        {
            var latestStar = starredLines[^1].Src.Trim();
            var starCard = new Border
            {
                Background = StarBg,
                BorderBrush = StarBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 10, 0, 0),
                Child = new TextBlock
                {
                    Text = $"★ {L.F("已标星 {0} 句原话，最近一句：", starredLines.Count)}“{latestStar}”",
                    FontSize = 11.5,
                    Foreground = StarInk,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            DockPanel.SetDock(starCard, Dock.Bottom);
            body.Children.Add(starCard);
        }

        // Paper Editor Card
        editorCard = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(0x1E, 0x22, 0x35),
                Opacity = 0.04,
                BlurRadius = 12,
                ShadowDepth = 2,
            },
        };
        var editorOverlay = new Grid();
        placeholder = new TextBlock
        {
            Text = L.T("点上方标签快速记录，或直接输入你的会议重点、待确认问题…"),
            Foreground = Theme.Grey2,
            FontSize = 13.5,
            LineHeight = 22,
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
            Margin = new Thickness(2, 1, 2, 0),
        };
        editor = new TextBox
        {
            Text = session.UserNotes ?? "",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Theme.Ink,
            CaretBrush = Theme.Primary,
            FontSize = 14,
            Padding = new Thickness(0),
        };
        TextBlock.SetLineHeight(editor, 22);
        editor.GotKeyboardFocus += (_, _) => editorCard.BorderBrush = BorderFocus;
        editor.LostKeyboardFocus += (_, _) => editorCard.BorderBrush = BorderSubtle;
        editor.TextChanged += (_, _) => RefreshState();
        editorOverlay.Children.Add(placeholder);
        editorOverlay.Children.Add(editor);
        editorCard.Child = editorOverlay;
        body.Children.Add(editorCard);

        root.Children.Add(body);
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                CommitAndClose();
            }
        };

        RefreshState();
        Loaded += (_, _) =>
        {
            editor.Focus();
            editor.CaretIndex = editor.Text.Length;
        };
    }

    private void InsertSnippet(string snippet)
    {
        var text = editor.Text ?? "";
        var pos = editor.CaretIndex;
        var needsNewLine = snippet.StartsWith("-") && pos > 0 && text[pos - 1] != '\n';
        var toInsert = (needsNewLine ? Environment.NewLine : "") + snippet;
        editor.Text = text.Insert(pos, toInsert);
        editor.CaretIndex = pos + toInsert.Length;
        editor.Focus();
    }

    private void RefreshState()
    {
        var len = (editor.Text ?? "").Trim().Length;
        placeholder.Visibility = string.IsNullOrEmpty(editor.Text) ? Visibility.Visible : Visibility.Collapsed;
        charCount.Text = L.F("{0} 字", len);
        clearBtn.Visibility = len > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
