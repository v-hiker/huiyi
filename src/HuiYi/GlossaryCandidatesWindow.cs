using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HuiYi.Localization;

namespace HuiYi.App;

/// 从会议里找词: the terms the AI's notes marked in past meetings that the glossary lacks, listed to
/// tick and add in one go (or to dismiss for good). Replaces adding words one at a time per meeting.
public sealed class GlossaryCandidatesWindow : Window
{
    private readonly AppModel model;
    private readonly GlossaryDismissed dismissed = new();
    private readonly StackPanel list = new();
    private readonly TextBlock empty;
    private readonly Button add;
    private readonly Button ignore;
    private readonly List<(CheckBox Box, GlossaryCandidate Candidate)> rows = [];

    public GlossaryCandidatesWindow(AppModel model)
    {
        this.model = model;
        UiText.Set(this, "Title", () => L.T("从会议里找词"));
        Width = 560; Height = 640; MinWidth = 420; MinHeight = 360;
        Background = Theme.Ground;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var ink = Theme.Ink;
        var muted = Theme.Grey;
        var root = new DockPanel { Margin = new Thickness(20, 18, 20, 16) };

        var head = new StackPanel();
        head.Children.Add(UiText.Bind(new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = ink },
            ("Text", () => L.T("从会议里找词"))));
        head.Children.Add(UiText.Bind(new TextBlock
        {
            FontSize = 12, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12),
        }, ("Text", () => L.T("AI 纪要在过往会议里标出、词库还没有的词。勾选要加入的，识别、翻译和纪要以后都按这个写法。"))));
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        ignore = UiText.Bind(new Button { Style = (Style)Application.Current.FindResource("Btn"), Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0) },
            ("Content", () => L.T("忽略所选")));
        add = new Button { Style = (Style)Application.Current.FindResource("PrimaryBtn"), Padding = new Thickness(18, 6, 18, 6), IsDefault = true };
        ignore.Click += (_, _) => Ignore();
        add.Click += (_, _) => AddPicked();
        buttons.Children.Add(ignore);
        buttons.Children.Add(add);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        empty = UiText.Bind(new TextBlock { Foreground = muted, FontSize = 13, Margin = new Thickness(2, 24, 0, 0), Visibility = Visibility.Collapsed },
            ("Text", () => L.T("没有新的候选词")));
        var host = new StackPanel();
        host.Children.Add(list);
        host.Children.Add(empty);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = host });
        Content = root;

        Render();
    }

    private void Render()
    {
        list.Children.Clear();
        rows.Clear();
        var candidates = GlossaryCandidates.Collect(model.Store.All, model.Glossary, dismissed.Names);
        foreach (var c in candidates)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = c.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var detail = new List<string>();
            if (c.Heard.Count > 0) detail.Add(L.F("听成：{0}", string.Join("、", c.Heard)));
            if (c.Note.Length > 0) detail.Add(c.Note);
            detail.Add(L.F("{0} 场会议", c.Meetings));
            text.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", detail), FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Foreground = Theme.Grey, Margin = new Thickness(0, 2, 0, 0),
            });
            // A spelling the transcript got wrong is the clearest win, so it starts ticked.
            var box = new CheckBox { IsChecked = c.Heard.Count > 0, Content = text, Margin = new Thickness(0, 0, 0, 12), VerticalContentAlignment = VerticalAlignment.Top };
            box.Checked += (_, _) => UpdateButtons();
            box.Unchecked += (_, _) => UpdateButtons();
            list.Children.Add(box);
            rows.Add((box, c));
        }
        empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private List<GlossaryCandidate> Picked() => rows.Where(r => r.Box.IsChecked == true).Select(r => r.Candidate).ToList();

    private void UpdateButtons()
    {
        var n = Picked().Count;
        UiText.Set(add, "Content", () => L.F("加入所选（{0}）", n));
        add.IsEnabled = ignore.IsEnabled = n > 0;
    }

    private void AddPicked()
    {
        var picked = Picked();
        foreach (var c in picked) model.Glossary.Learn(c.Name, c.Heard, c.Note);
        model.Say(L.F("已加入 {0} 个词", picked.Count));
        Render();
    }

    private void Ignore()
    {
        var picked = Picked();
        dismissed.Add(picked.Select(c => c.Name));
        model.Say(L.F("已忽略 {0} 个词，以后不再提示", picked.Count));
        Render();
    }
}
