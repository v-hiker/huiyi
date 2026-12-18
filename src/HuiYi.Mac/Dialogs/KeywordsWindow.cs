using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// 姓名识别触发词: the words that make the AI look for speakers' names sooner, as chips to remove,
/// a box to add more, and 恢复默认 (the Windows app builds this inside its settings window).
public sealed class KeywordsWindow : CardWindow<List<string>>
{
    private static readonly IBrush ChipBack = Palette.PrimarySoft;
    private static readonly IBrush ChipLine = Palette.LineStrong;
    private static readonly IBrush ChipInk = Palette.Primary;

    /// The words to keep, or null when cancelled.
    public static Task<List<string>?> Ask(Window owner, List<string> current) => new KeywordsWindow(current).Ask(owner);

    public static Window ForSnapshot(List<string> current) => new KeywordsWindow(current);

    private List<string> items;
    private readonly WrapPanel chips = new();
    private readonly TextBlock count = new() { FontSize = 11.5, Foreground = Palette.Grey, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock emptyHint;
    private readonly TextBox addBox = new() { FontSize = 13 };

    private KeywordsWindow(List<string> current)
    {
        items = current;
        Title = L.T("姓名识别触发词");
        var body = new StackPanel { Width = 440 };
        body.Children.Add(Heading(() => L.T("姓名识别触发词")));
        body.Children.Add(Note(() => L.T("对话中出现这些词时，会更快触发 AI 识别发言人姓名，并将其作为提取线索。"), 6, 12));

        addBox.PlaceholderText = L.T("输入触发词，如：有请、总、老师");
        addBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            AddFromInput();
        };
        var add = Btn(() => L.T("添加"), "primary", AddFromInput);
        add.Padding = new Thickness(14, 6);
        add.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(add, Dock.Right);
        body.Children.Add(new DockPanel { Children = { add, addBox } });

        emptyHint = new TextBlock
        {
            Text = L.T("暂无触发词，可在上方添加或点恢复默认"), Foreground = Palette.Grey2, FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24),
        };
        body.Children.Add(new Border
        {
            Background = Palette.Ground, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12), Margin = new Thickness(0, 12, 0, 0), Height = 200,
            Child = new DockPanel { Children = { Top(count), new ScrollViewer { Content = new Panel { Children = { chips, emptyHint } } } } },
        });

        var reset = Btn(() => L.T("恢复默认"), "ghost", () =>
        {
            items = SpeakerNameGuess.DefaultKeywords.ToList();
            Render();
        });
        var bar = Buttons(CancelButton(), Btn(() => L.T("保存"), "primary", Save));
        DockPanel.SetDock(reset, Dock.Left);
        reset.VerticalAlignment = VerticalAlignment.Bottom;
        body.Children.Add(new DockPanel { Children = { reset, bar } });
        DefaultAction = Save;
        SetBody(body);
        Render();
    }

    private static Control Top(Control c)
    {
        DockPanel.SetDock(c, Dock.Top);
        return c;
    }

    private void Render()
    {
        chips.Children.Clear();
        count.Text = L.F("{0} 个触发词", items.Count);
        emptyHint.IsVisible = items.Count == 0;
        foreach (var word in items.ToList())
        {
            var remove = new Button { Content = "×", Classes = { "ghost", "muted" }, FontSize = 13, Padding = new Thickness(5, 0, 2, 1), Margin = new Thickness(2, 0, 0, 0) };
            remove.Click += (_, _) =>
            {
                items.Remove(word);
                Render();
            };
            chips.Children.Add(new Border
            {
                Background = ChipBack, BorderBrush = ChipLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(10, 3, 4, 3), Margin = new Thickness(0, 0, 8, 8),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { new TextBlock { Text = word, FontSize = 12.5, FontWeight = FontWeight.Medium, Foreground = ChipInk, VerticalAlignment = VerticalAlignment.Center }, remove },
                },
            });
        }
    }

    private void AddFromInput()
    {
        var added = SpeakerNameGuess.ParseKeywords(addBox.Text ?? "");
        if (added.Count == 0) return;
        foreach (var word in added)
            if (!items.Any(x => string.Equals(x, word, StringComparison.OrdinalIgnoreCase))) items.Add(word);
        addBox.Text = "";
        addBox.Focus();
        Render();
    }

    private void Save()
    {
        if (!string.IsNullOrWhiteSpace(addBox.Text)) AddFromInput();
        Finish(items);
    }
}
