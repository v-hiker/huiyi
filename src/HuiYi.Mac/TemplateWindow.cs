using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// 模板中心: the notes templates (the Windows app's TemplateWindow). Built-in ones can be read, set as
/// default or copied; the user's own can be changed in every part (name, focus, options, sections).
public sealed class TemplateWindow : Window
{
    private static readonly (string Style, string Name)[] ListStyles =
        [("dot", "普通列表"), ("check", "已确定（对勾）"), ("todo", "待办（方框）"), ("warn", "风险 / 问题（提醒）")];

    private readonly MacAppModel model;
    private NoteTemplate current;
    /// The user's template being edited (a working copy until 保存).
    private NoteTemplate? draft;

    private readonly StackPanel listHost = new();
    private readonly StackPanel detailHost = new() { Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock nameText = new() { FontSize = 22, FontWeight = FontWeight.SemiBold };
    private readonly TextBox nameBox = new()
    {
        Classes = { "title" }, FontSize = 20, MaxWidth = 460, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 24, 0),
    };
    private readonly TextBlock categoryText = new() { FontSize = 11, Foreground = Palette.Primary, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock savedText = new() { FontSize = 12, Foreground = Palette.OnAir, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button deleteBtn = new() { Classes = { "deleteText" } };
    private readonly Button copyBtn = new();
    private readonly Button defaultBtn = new();
    private readonly Button saveBtn = new() { Classes = { "primary" }, MinWidth = 72 };

    public TemplateWindow(MacAppModel model, string? select = null)
    {
        this.model = model;
        UiText.Set(this, TitleProperty, () => L.F("{0} · 模板中心", Brand.Name));
        Icon = Icons.Window();
        Width = 1000;
        Height = 700;
        MinWidth = 820;
        MinHeight = 520;
        Background = Palette.Ground;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        current = NoteTemplates.Find(select ?? model.Settings.DefaultTemplateId, model.MyTemplates);

        UiText.Set(nameBox, TextBox.PlaceholderTextProperty, () => L.T("给模板起个名字"));
        UiText.Set(deleteBtn, ContentControl.ContentProperty, () => L.T("删除"));
        UiText.Set(saveBtn, ContentControl.ContentProperty, () => L.T("保存"));
        deleteBtn.Click += async (_, _) => await Delete();
        copyBtn.Click += (_, _) => Copy();
        defaultBtn.Click += (_, _) => MakeDefault();
        saveBtn.Click += (_, _) => Save();

        // Templates
        var newBtn = UiText.Bind(new Button { Margin = new Thickness(2, 10, 8, 0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center },
            (ContentControl.ContentProperty, () => L.T("＋ 新建空白模板")));
        newBtn.Click += (_, _) => New();
        DockPanel.SetDock(newBtn, Dock.Bottom);
        var head = new StackPanel { Margin = new Thickness(2, 0, 8, 10) };
        head.Children.Add(UiText.Bind(new TextBlock { FontSize = 18, FontWeight = FontWeight.SemiBold }, (TextBlock.TextProperty, () => L.T("纪要模板"))));
        head.Children.Add(UiText.Bind(new TextBlock { Classes = { "helper" } }, (TextBlock.TextProperty, () => L.T("选一个模板，AI 就按它的结构写纪要。"))));
        DockPanel.SetDock(head, Dock.Top);
        var side = new Border
        {
            Background = Palette.Surface, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new DockPanel
            {
                Margin = new Thickness(16, 18, 8, 14),
                Children = { head, newBtn, new ScrollViewer { Content = listHost } },
            },
        };

        // One template
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(deleteBtn);
        actions.Children.Add(copyBtn);
        actions.Children.Add(defaultBtn);
        actions.Children.Add(saveBtn);
        DockPanel.SetDock(actions, Dock.Right);
        var titles = new StackPanel();
        titles.Children.Add(nameText);
        titles.Children.Add(nameBox);
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        chips.Children.Add(new Border { Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1), Margin = new Thickness(0, 0, 8, 0), Child = categoryText });
        chips.Children.Add(savedText);
        titles.Children.Add(chips);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { actions, titles } };
        DockPanel.SetDock(top, Dock.Top);
        var main = new DockPanel { Margin = new Thickness(28, 20, 24, 16), Children = { top, new ScrollViewer { Content = detailHost } } };
        Grid.SetColumn(main, 1);

        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("270,*"), Children = { side, main } };

        L.Changed += LanguageChanged;
        Closed += (_, _) => L.Changed -= LanguageChanged;
        RenderList();
        Pick(current);
    }

    private void LanguageChanged()
    {
        RenderList();
        nameText.Text = current.BuiltIn ? L.T(current.Name) : current.Name;
        RenderDetail();
    }

    // MARK: List

    private void RenderList()
    {
        listHost.Children.Clear();
        foreach (var group in model.Templates.GroupBy(t => t.Category))
        {
            listHost.Children.Add(new TextBlock
            {
                Text = group.All(t => t.BuiltIn) || group.Key == "我的模板" ? L.T(group.Key) : group.Key, FontSize = 11, FontWeight = FontWeight.SemiBold,
                Foreground = Palette.Grey2, Margin = new Thickness(6, 12, 0, 4),
            });
            foreach (var t in group) listHost.Children.Add(Row(t));
        }
    }

    private Control Row(NoteTemplate t)
    {
        var selected = t.Id == current.Id;
        var name = new DockPanel();
        if (t.Id == model.Settings.DefaultTemplateId)
        {
            var badge = new Border
            {
                Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1),
                Child = new TextBlock { Text = L.T("默认"), FontSize = 10, Foreground = Palette.Primary, FontWeight = FontWeight.SemiBold },
            };
            DockPanel.SetDock(badge, Dock.Right);
            name.Children.Add(badge);
        }
        name.Children.Add(new TextBlock
        {
            Text = t.BuiltIn ? L.T(t.Name) : t.Name, FontSize = 13, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var body = new StackPanel();
        body.Children.Add(name);
        body.Children.Add(new TextBlock
        {
            Text = t.Description.Length > 0 ? (t.BuiltIn ? L.T(t.Description) : t.Description) : L.F("{0} 个部分", t.Sections.Count),
            FontSize = 11, Foreground = Palette.Grey2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
        });
        var row = new Border
        {
            Background = selected ? Palette.PrimarySoft : Brushes.Transparent, CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7), Margin = new Thickness(0, 1, 6, 1), Cursor = new Cursor(StandardCursorType.Hand), Child = body,
        };
        row.PointerEntered += (_, _) => { if (t.Id != current.Id) row.Background = Palette.Ground; };
        row.PointerExited += (_, _) => { if (t.Id != current.Id) row.Background = Brushes.Transparent; };
        row.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) Pick(t); };
        return row;
    }

    // MARK: Detail

    private void Pick(NoteTemplate t)
    {
        current = t;
        draft = t.BuiltIn ? null : Clone(t);
        var mine = draft != null;
        nameText.Text = t.BuiltIn ? L.T(t.Name) : t.Name;
        nameText.IsVisible = !mine;
        nameBox.Text = t.Name;
        nameBox.IsVisible = mine;
        UiText.Set(categoryText, TextBlock.TextProperty, () => t.BuiltIn ? L.F("内置 · {0}", L.T(t.Category)) : L.T("我的模板"));
        savedText.Text = "";
        var isDefault = t.Id == model.Settings.DefaultTemplateId;
        UiText.Set(defaultBtn, ContentControl.ContentProperty, () => isDefault ? L.T("✓ 当前默认") : L.T("设为默认"));
        defaultBtn.IsEnabled = !isDefault;
        // Only one filled button at a time: 保存 when editing your own, 设为默认 on a built-in one.
        defaultBtn.Classes.Set("primary", !mine);
        saveBtn.IsVisible = mine;
        deleteBtn.IsVisible = mine;
        UiText.Set(copyBtn, ContentControl.ContentProperty, () => mine ? L.T("复制一份") : L.T("复制为我的模板"));
        RenderList();
        RenderDetail();
    }

    private static NoteTemplate Clone(NoteTemplate t) => new()
    {
        Id = t.Id, Name = t.Name, Category = t.Category, Description = t.Description, Focus = t.Focus,
        Topics = t.Topics, Fishbone = t.Fishbone, Terms = t.Terms, Sections = t.Sections.Select(s => s.Clone()).ToList(),
    };

    private void RenderDetail()
    {
        detailHost.Children.Clear();
        var t = draft ?? current;
        var mine = draft != null;
        if (t.BuiltIn)
        {
            var display = Clone(t);
            display.Name = L.T(t.Name);
            display.Description = L.T(t.Description);
            display.Focus = L.T(t.Focus);
            foreach (var section in display.Sections)
            {
                section.Title = L.T(section.Title);
                section.Instruction = L.T(section.Instruction);
            }
            t = display;
        }

        // About
        var about = Card(L.T("说明"));
        if (mine) about.Children.Add(Label(L.T("适用场景"), 2));
        about.Children.Add(mine ? Field(t.Description, v => t.Description = v, L.T("一句话说明这个模板适合什么会议")) : Body(t.Description));
        about.Children.Add(mine ? Label(L.T("关注重点"), 14, L.T("告诉 AI 这类会议最该抓住什么")) : Small(L.T("关注重点（告诉 AI 这类会议最该抓住什么）"), 12));
        about.Children.Add(mine ? Field(t.Focus, v => t.Focus = v, L.T("例如：每条风险都要写清影响和负责人"), multi: true)
                                : Body(t.Focus.Length > 0 ? t.Focus : "—", Palette.Grey));

        // Options
        var opts = Card(L.T("固定部分"));
        opts.Children.Add(Body(L.T("概要总是会写；以下部分可以选。"), Palette.Grey2, 12));
        opts.Children.Add(Toggle(L.T("议题时间线"), L.T("按时间列出议题和要点，每条标出在会上的真实时间"), t.Topics, v => t.Topics = v, mine));
        opts.Children.Add(Toggle(L.T("原因分析"), L.T("讨论原因时整理成问题和几条原因"), t.Fishbone, v => t.Fishbone = v, mine));
        opts.Children.Add(Toggle(L.T("人名与术语"), L.T("纠正识别错的人名，解释陌生术语"), t.Terms, v => t.Terms = v, mine));

        // Sections
        var parts = Card(L.F("纪要包含 · {0} 个部分", t.Sections.Count));
        for (var i = 0; i < t.Sections.Count; i++) parts.Children.Add(SectionRow(t, i, mine));
        if (mine)
        {
            var add = new Button { Content = L.T("＋ 添加一个部分"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
            add.Click += (_, _) =>
            {
                var n = 1;
                while (t.Sections.Any(s => s.Key == $"part{n}")) n++;
                t.Sections.Add(new TemplateSection { Key = $"part{n}", Title = L.T("新的部分"), Instruction = L.T("要写什么，一句话说清") });
                RenderDetail();
            };
            parts.Children.Add(add);
        }
        detailHost.Children.Add(new TextBlock
        {
            Classes = { "helper" }, Margin = new Thickness(2, 0, 0, 12),
            Text = L.T("纪要里所有时间都写真实时间：议题和要点标会上的钟点（如 14:05），截止日期、里程碑、下次会议换算成具体日期（如 11月6日（周三））。"),
        });
    }

    private Control SectionRow(NoteTemplate t, int index, bool mine)
    {
        var s = t.Sections[index];
        var box = new StackPanel();
        if (!mine)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = s.Title, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            foreach (var tag in Tags(s)) head.Children.Add(TagChip(tag));
            box.Children.Add(head);
            box.Children.Add(Body(s.Instruction, Palette.Grey, 12, top: 3));
        }
        else
        {
            var head = new DockPanel();
            var del = new Button { Content = L.T("删除"), Classes = { "deleteText" }, Padding = new Thickness(8, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
            del.Click += (_, _) => { t.Sections.RemoveAt(index); RenderDetail(); };
            DockPanel.SetDock(del, Dock.Right);
            head.Children.Add(del);
            var up = new Button { Content = "↑", Classes = { "ghost" }, Foreground = Palette.Grey2, IsEnabled = index > 0 };
            ToolTip.SetTip(up, L.T("上移"));
            up.Click += (_, _) => { (t.Sections[index - 1], t.Sections[index]) = (t.Sections[index], t.Sections[index - 1]); RenderDetail(); };
            DockPanel.SetDock(up, Dock.Right);
            head.Children.Add(up);
            var title = Field(s.Title, v => s.Title = v, L.T("这一部分的标题"), width: 260, strong: true);
            title.Background = Palette.FieldBg;
            head.Children.Add(title);
            box.Children.Add(head);
            var what = Field(s.Instruction, v => s.Instruction = v, L.T("AI 在这里写什么（一句话）"), top: 8);
            what.Background = Palette.FieldBg;
            box.Children.Add(what);
            var opts = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var items = ListStyles.Select(x => new TemplateStyleChoice(x.Style, L.T(x.Name))).ToList();
            var style = new ComboBox { MinWidth = 170, Margin = new Thickness(0, 0, 16, 0), ItemsSource = items, SelectedItem = items.FirstOrDefault(i => i.Key == s.Style) };
            style.SelectionChanged += (_, _) => s.Style = (style.SelectedItem as TemplateStyleChoice)?.Key ?? "dot";
            opts.Children.Add(style);
            opts.Children.Add(Switch(L.T("带负责人"), s.Owner, v => s.Owner = v));
            opts.Children.Add(Switch(L.T("带截止日期"), s.Due, v => s.Due = v));
            box.Children.Add(opts);
        }
        return new Border
        {
            Background = Palette.SurfaceRaised, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 12, 12), Margin = new Thickness(0, 8, 0, 0), Child = box,
        };
    }

    private sealed record TemplateStyleChoice(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private static IEnumerable<string> Tags(TemplateSection s)
    {
        if (s.Style == "todo") yield return L.T("待办");
        if (s.Style == "check") yield return L.T("已确定");
        if (s.Style == "warn") yield return L.T("需关注");
        if (s.Owner) yield return L.T("负责人");
        if (s.Due) yield return L.T("截止日期");
    }

    // MARK: Pieces

    private StackPanel Card(string title)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock { Text = title, Classes = { "overline" } });
        detailHost.Children.Add(new Border { Classes = { "panel" }, Margin = new Thickness(0, 0, 0, 12), Child = inner });
        return inner;
    }

    private static TextBlock Body(string text, IBrush? brush = null, double size = 14, double top = 0) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Palette.Ink, TextWrapping = TextWrapping.Wrap,
        LineHeight = Math.Round(size * 1.6), Margin = new Thickness(0, top, 0, 0),
    };

    private static TextBlock Small(string text, double top) => new()
    {
        Text = text, FontSize = 12, Foreground = Palette.Grey2, Margin = new Thickness(0, top, 0, 4),
    };

    private static Control TagChip(string text) => new Border
    {
        Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = Palette.Primary },
    };

    private static Control Label(string text, double top, string? help = null)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, top, 0, 6) };
        row.Children.Add(new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink });
        if (help != null) row.Children.Add(new TextBlock { Text = help, FontSize = 12, Foreground = Palette.Grey2, Margin = new Thickness(8, 1, 0, 0) });
        return row;
    }

    private static TextBox Field(string value, Action<string> set, string hint, bool multi = false, double width = double.NaN, double top = 0, bool strong = false)
    {
        var box = new TextBox
        {
            PlaceholderText = hint, Text = value, Width = width, Margin = new Thickness(0, top, 0, 0),
            HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, AcceptsReturn = multi, MinHeight = multi ? 64 : 0,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
            FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
        };
        box.TextChanged += (_, _) => set(box.Text ?? "");
        return box;
    }

    private static CheckBox Switch(string label, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Classes = { "switch" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 18, 0) };
        c.IsCheckedChanged += (_, _) => set(c.IsChecked == true);
        return c;
    }

    private static Control Toggle(string title, string help, bool value, Action<bool> set, bool editable)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontSize = 14 });
        text.Children.Add(new TextBlock { Text = help, FontSize = 12, Foreground = Palette.Grey2, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        var sw = new CheckBox { Content = text, IsChecked = value, Classes = { "switch" }, IsEnabled = editable, Margin = new Thickness(0, 10, 0, 0) };
        sw.IsCheckedChanged += (_, _) => set(sw.IsChecked == true);
        return sw;
    }

    /// Developer snapshot: show the current template as an editable copy (in the snapshot's own data).
    public void CopyForSnapshot() => Copy();

    // MARK: Actions

    private void MakeDefault()
    {
        model.Settings.DefaultTemplateId = current.Id;
        model.SaveSettings();
        Pick(current);
    }

    private void Copy()
    {
        var source = draft ?? current;
        var copy = source.CopyAsMine(source.BuiltIn ? source.Name + L.T("（我的）") : source.Name + L.T(" 副本"));
        model.MyTemplates.Add(copy);
        model.SaveTemplates();
        Pick(copy);
        UiText.Set(savedText, TextBlock.TextProperty, () => L.T("已复制，可以修改了"));
    }

    private void New()
    {
        var blank = new NoteTemplate
        {
            Id = "my-" + Guid.NewGuid().ToString("N")[..8], Name = L.T("新模板"), Description = "",
            Sections =
            [
                new() { Key = "conclusions", Title = L.T("决策与结论"), Style = "check", Instruction = L.T("会上明确定下来的事项，每条一句") },
                new() { Key = "todos", Title = L.T("待办事项"), Style = "todo", Owner = true, Due = true, Instruction = L.T("有人认领的具体行动，写清负责人和截止日期") },
            ],
        };
        model.MyTemplates.Add(blank);
        model.SaveTemplates();
        Pick(blank);
        nameBox.Focus();
        nameBox.SelectAll();
    }

    private void Save()
    {
        if (draft == null) return;
        draft.Name = (nameBox.Text ?? "").Trim() is { Length: > 0 } n ? n : L.T("未命名模板");
        // Every part needs a title and a key the AI can fill.
        draft.Sections = draft.Sections.Where(s => s.Title.Trim().Length > 0).ToList();
        var i = model.MyTemplates.FindIndex(t => t.Id == draft.Id);
        if (i >= 0) model.MyTemplates[i] = draft;
        model.SaveTemplates();
        Pick(draft);
        UiText.Set(savedText, TextBlock.TextProperty, () => L.T("✓ 已保存，之后整理纪要就按它来"));
    }

    private async Task Delete()
    {
        if (draft == null) return;
        if (!await Dialog.Confirm(this, L.F("删除模板「{0}」？", current.Name), L.T("正在用这个模板的会议会改用默认模板，已经写好的纪要不受影响。"), L.T("删除"), danger: true)) return;
        model.MyTemplates.RemoveAll(t => t.Id == current.Id);
        model.SaveTemplates();
        Pick(NoteTemplates.Find(model.Settings.DefaultTemplateId, model.MyTemplates));
    }
}
