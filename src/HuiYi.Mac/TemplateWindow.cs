using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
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
    private readonly Dictionary<TemplateSection, TextBox> sectionTitles = [];
    private readonly Dictionary<NoteSectionPlacement, Button> addButtons = [];

    private readonly StackPanel listHost = new();
    private readonly StackPanel detailHost = new() { Margin = new Thickness(0, 0, 8, 0) };
    private readonly ScrollViewer detailScroll;
    private readonly TextBlock nameText = new() { FontSize = 22, FontWeight = FontWeight.SemiBold };
    private readonly TextBox nameBox = new()
    {
        Classes = { "title" }, FontSize = 20, MaxWidth = 460, MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 24, 0),
    };
    private readonly TextBlock categoryText = new() { FontSize = 11, Foreground = Palette.Primary, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock savedText = new() { FontSize = 12, Foreground = Palette.OnAir, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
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
        detailScroll = new ScrollViewer { Content = detailHost };
        var main = new DockPanel { Margin = new Thickness(28, 20, 24, 16), Children = { top, detailScroll } };
        Grid.SetColumn(main, 1);

        Content = new Grid { ColumnDefinitions = new ColumnDefinitions("270,*"), Children = { side, main } };

        L.Changed += LanguageChanged;
        Closed += (_, _) => L.Changed -= LanguageChanged;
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
        row.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left && t.Id != current.Id) Pick(t); };
        return row;
    }

    // MARK: Detail

    private void Pick(NoteTemplate t)
    {
        current = t;
        draft = t.BuiltIn ? null : t.EditableCopy();
        var mine = draft != null;
        nameText.Text = t.BuiltIn ? L.T(t.Name) : t.Name;
        nameText.IsVisible = !mine;
        nameBox.Text = t.Name;
        nameBox.IsVisible = mine;
        UiText.Set(categoryText, TextBlock.TextProperty, () => t.BuiltIn ? L.F("内置 · {0}", L.T(t.Category)) : L.T("我的模板"));
        savedText.IsVisible = false;
        RefreshDefaultButton();
        // Only one filled button at a time: 保存 when editing your own, 设为默认 on a built-in one.
        defaultBtn.Classes.Set("primary", !mine);
        saveBtn.IsVisible = mine;
        deleteBtn.IsVisible = mine;
        UiText.Set(copyBtn, ContentControl.ContentProperty, () => mine ? L.T("复制一份") : L.T("复制为我的模板"));
        RenderList();
        RenderDetail();
        detailScroll.Offset = Vector.Zero;
    }

    private void RefreshDefaultButton()
    {
        var isDefault = current.Id == model.Settings.DefaultTemplateId;
        UiText.Set(defaultBtn, ContentControl.ContentProperty, () => isDefault ? L.T("✓ 当前默认") : L.T("设为默认"));
        defaultBtn.IsEnabled = !isDefault;
    }

    private void RenderDetail()
    {
        detailHost.Children.Clear();
        sectionTitles.Clear();
        addButtons.Clear();
        var t = draft ?? current;
        var mine = draft != null;

        var about = Card("说明");
        if (mine)
        {
            AddField(about, "适用场景", Field(t.Description, v => t.Description = v, "一句话说明这个模板适合什么会议"));
            AddField(about, "关注重点", Field(t.Focus, v => t.Focus = v, "例如：每条风险都要写清影响和负责人", multi: true), top: 12);
        }
        else
        {
            about.Children.Add(Body(() => L.T(t.Description)));
            about.Children.Add(Body(() => L.T("关注重点"), Palette.Grey2, 12, top: 12));
            about.Children.Add(Body(() => L.T(t.Focus), Palette.Grey));
        }

        var structure = Card("纪要结构");
        var summary = Toggle("概要", "概括整场会议", t.Summary, mine);
        summary.IsCheckedChanged += (_, _) => t.Summary = summary.IsChecked == true;
        structure.Children.Add(summary);
        AddTimeline(structure, t, mine);

        var meeting = Card("整场会议末尾");
        AddSections(meeting, t, NoteSectionPlacement.Meeting, mine);

        var terms = Toggle("人名与术语", "纠正识别错的人名，解释陌生术语", t.Terms, mine);
        terms.IsCheckedChanged += (_, _) => t.Terms = terms.IsChecked == true;
        Card().Children.Add(terms);

        detailHost.Children.Add(UiText.Bind(new TextBlock
        {
            Classes = { "helper" }, Margin = new Thickness(2, 0, 0, 12),
        }, (TextBlock.TextProperty, () => L.T("纪要里所有时间都写真实时间：议题和要点标会上的钟点（如 14:05），截止日期、里程碑、下次会议换算成具体日期（如 11月6日（周三））。"))));
    }

    private void AddTimeline(StackPanel structure, NoteTemplate t, bool mine)
    {
        var timeline = Toggle("议题时间线", "每个议题有一句概述和最多 4 条带时间的要点", t.Topics, mine);
        structure.Children.Add(timeline);
        var hasTopicSections = t.Sections.Any(s => t.PlacementOf(s) == NoteSectionPlacement.Topic);
        if (!mine && !hasTopicSections) return;

        var group = new StackPanel();
        structure.Children.Add(new Border
        {
            BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(12, 0, 0, 0), Margin = new Thickness(4, 12, 0, 0), Child = group,
        });
        var heading = Body(() => L.T("每个议题下"), size: 13);
        heading.FontWeight = FontWeight.SemiBold;
        group.Children.Add(heading);
        var help = Body(() => L.T("时间线关闭时，议题栏目按下列顺序汇总在会议末尾，排在整场栏目之前。重新开启后恢复到每个议题下。"),
            Palette.Grey2, size: 12, top: 2);
        group.Children.Add(help);
        AddSections(group, t, NoteSectionPlacement.Topic, mine);

        void UpdateTimeline()
        {
            help.IsVisible = !t.Topics;
        }
        timeline.IsCheckedChanged += (_, _) =>
        {
            t.SetTimeline(timeline.IsChecked == true);
            UpdateTimeline();
        };
        UpdateTimeline();
    }

    private void AddSections(StackPanel host, NoteTemplate t, NoteSectionPlacement placement, bool mine)
    {
        var group = t.Sections.Where(s => t.PlacementOf(s) == placement).ToList();
        for (var i = 0; i < group.Count; i++) host.Children.Add(SectionRow(t, group, i, placement, mine));
        if (group.Count == 0 && placement == NoteSectionPlacement.Meeting)
            host.Children.Add(Body(() => L.T("未添加整场栏目。"), Palette.Grey2, 12));
        if (!mine) return;

        var add = ActionButton(placement == NoteSectionPlacement.Topic ? "＋ 添加议题栏目" : "＋ 添加整场栏目", null);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 10, 0, 0);
        add.Click += (_, _) =>
        {
            var section = new TemplateSection { Key = "part" + Guid.NewGuid().ToString("N"), Placement = placement };
            t.Sections.Add(section);
            FocusSection(section, placement);
        };
        addButtons[placement] = add;
        host.Children.Add(add);
    }

    private Control SectionRow(NoteTemplate t, List<TemplateSection> group, int index, NoteSectionPlacement placement, bool mine)
    {
        var s = group[index];
        var box = new StackPanel();
        if (!mine)
        {
            var head = new WrapPanel();
            var title = Body(() => L.T(s.Title));
            title.FontWeight = FontWeight.SemiBold;
            head.Children.Add(title);
            foreach (var tag in Tags(s)) head.Children.Add(TagChip(tag));
            box.Children.Add(head);
            box.Children.Add(Body(() => L.T(s.Instruction), Palette.Grey, 12, top: 3));
        }
        else
        {
            var head = new DockPanel();
            var delete = ActionButton("删除", "deleteText");
            delete.Margin = new Thickness(6, 0, 0, 0);
            delete.Padding = new Thickness(8, 3, 10, 3);
            delete.Click += (_, _) =>
            {
                t.Sections.Remove(s);
                var next = index + 1 < group.Count ? group[index + 1] : index > 0 ? group[index - 1] : null;
                FocusSection(next, placement);
            };
            DockPanel.SetDock(delete, Dock.Right);
            head.Children.Add(delete);
            AddOrderButton("↓", "下移", index + 1);
            AddOrderButton("↑", "上移", index - 1);

            void AddOrderButton(string arrow, string label, int to)
            {
                var button = UiText.Bind(new Button
                {
                    Content = arrow, Classes = { "ghost" }, MinWidth = 28,
                    IsEnabled = to >= 0 && to < group.Count,
                }, (ToolTip.TipProperty, () => L.T(label)), (AutomationProperties.NameProperty, () => L.T(label)));
                button.Click += (_, _) =>
                {
                    var fromIndex = t.Sections.IndexOf(s);
                    var toIndex = t.Sections.IndexOf(group[to]);
                    (t.Sections[fromIndex], t.Sections[toIndex]) = (t.Sections[toIndex], t.Sections[fromIndex]);
                    FocusSection(s, placement);
                };
                DockPanel.SetDock(button, Dock.Right);
                head.Children.Add(button);
            }

            var titleBox = Field(s.Title, v => s.Title = v, "这一部分的标题", strong: true);
            titleBox.Background = Palette.FieldBg;
            sectionTitles[s] = titleBox;
            var titleLabel = FieldLabel("栏目名称", titleBox);
            titleLabel.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(titleLabel);
            box.Children.Add(head);
            box.Children.Add(titleBox);

            var instruction = Field(s.Instruction, v => s.Instruction = v, "AI 在这里写什么（一句话）", multi: true);
            instruction.Background = Palette.FieldBg;
            instruction.MinHeight = 42;
            AddField(box, "生成要求", instruction, top: 8);

            var options = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var items = ListStyles.Select(x => new TemplateStyleChoice(x.Style, L.T(x.Name))).ToList();
            var style = new ComboBox { MinWidth = 170, Margin = new Thickness(0, 0, 16, 0), ItemsSource = items, SelectedItem = items.FirstOrDefault(i => i.Key == s.Style) };
            UiText.Set(style, AutomationProperties.NameProperty, () => L.T("列表样式"));
            style.SelectionChanged += (_, _) =>
            {
                if (style.SelectedItem is TemplateStyleChoice choice) s.Style = choice.Key;
            };
            options.Children.Add(style);
            options.Children.Add(Switch("带负责人", s.Owner, v => s.Owner = v));
            options.Children.Add(Switch("带截止日期", s.Due, v => s.Due = v));
            box.Children.Add(options);

            var destination = placement == NoteSectionPlacement.Topic ? NoteSectionPlacement.Meeting : NoteSectionPlacement.Topic;
            var move = ActionButton(destination == NoteSectionPlacement.Topic ? "移到每个议题下" : "移到整场会议末尾", "ghost");
            move.HorizontalAlignment = HorizontalAlignment.Left;
            move.Margin = new Thickness(0, 6, 0, 0);
            move.Click += (_, _) =>
            {
                s.Placement = destination;
                t.Sections.Remove(s);
                t.Sections.Add(s);
                FocusSection(s, destination);
            };
            box.Children.Add(move);
        }
        return new Border
        {
            Background = Palette.SurfaceRaised, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 12, 12), Margin = new Thickness(0, 8, 0, 0), Child = box,
        };
    }

    private void FocusSection(TemplateSection? section, NoteSectionPlacement placement)
    {
        RenderDetail();
        Control control = section == null ? addButtons[placement] : sectionTitles[section];
        Dispatcher.UIThread.Post(() =>
        {
            control.BringIntoView();
            control.Focus();
        }, DispatcherPriority.Loaded);
    }

    private sealed record TemplateStyleChoice(string Key, string Label)
    {
        public override string ToString() => Label;
    }

    private static IEnumerable<string> Tags(TemplateSection s)
    {
        if (s.Style == "todo") yield return "待办";
        if (s.Style == "check") yield return "已确定";
        if (s.Style == "warn") yield return "需关注";
        if (s.Owner) yield return "负责人";
        if (s.Due) yield return "截止日期";
    }

    // MARK: Pieces

    private StackPanel Card(string? title = null)
    {
        var inner = new StackPanel();
        if (title != null)
            inner.Children.Add(UiText.Bind(new TextBlock { Classes = { "overline" }, TextWrapping = TextWrapping.Wrap }, (TextBlock.TextProperty, () => L.T(title))));
        detailHost.Children.Add(new Border { Classes = { "panel" }, Margin = new Thickness(0, 0, 0, 12), Child = inner });
        return inner;
    }

    private static TextBlock Body(Func<string>? text = null, IBrush? brush = null, double size = 14, double top = 0)
    {
        var body = new TextBlock
        {
            FontSize = size, Foreground = brush ?? Palette.Ink, TextWrapping = TextWrapping.Wrap,
            LineHeight = Math.Round(size * 1.6), Margin = new Thickness(0, top, 0, 0),
        };
        if (text != null) UiText.Set(body, TextBlock.TextProperty, text);
        return body;
    }

    private static Control TagChip(string text) => new Border
    {
        Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = UiText.Bind(new TextBlock { FontSize = 11, Foreground = Palette.Primary }, (TextBlock.TextProperty, () => L.T(text))),
    };

    private static TextBlock FieldLabel(string label, TextBox field, double top = 0)
    {
        var text = Body(() => L.T(label), size: 13, top: top);
        text.FontWeight = FontWeight.SemiBold;
        AutomationProperties.SetLabeledBy(field, text);
        return text;
    }

    private static void AddField(StackPanel parent, string label, TextBox field, double top = 0)
    {
        parent.Children.Add(FieldLabel(label, field, top));
        parent.Children.Add(field);
    }

    private static TextBox Field(string value, Action<string> set, string hint, bool multi = false, bool strong = false)
    {
        var box = UiText.Bind(new TextBox
        {
            Text = value, Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, AcceptsReturn = multi, MinHeight = multi ? 64 : 0,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
            FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
        }, (TextBox.PlaceholderTextProperty, () => L.T(hint)));
        box.TextChanged += (_, _) => set(box.Text ?? "");
        return box;
    }

    private static Button ActionButton(string label, string? cls)
    {
        var b = UiText.Bind(new Button(), (ContentControl.ContentProperty, () => L.T(label)));
        if (cls != null) b.Classes.Add(cls);
        return b;
    }

    private static CheckBox Switch(string label, bool value, Action<bool> set)
    {
        var c = UiText.Bind(new CheckBox
        {
            IsChecked = value, Classes = { "switch" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 18, 0), FontSize = 13,
        }, (ContentControl.ContentProperty, () => L.T(label)));
        c.IsCheckedChanged += (_, _) => set(c.IsChecked == true);
        return c;
    }

    private static CheckBox Toggle(string title, string help, bool value, bool editable)
    {
        var text = new StackPanel();
        text.Children.Add(Body(() => L.T(title)));
        text.Children.Add(Body(() => L.T(help), Palette.Grey2, 12));
        var sw = new CheckBox
        {
            IsChecked = value, Classes = { "switch" }, IsEnabled = editable,
            Margin = new Thickness(0, 8, 0, 4), Content = text,
        };
        UiText.Set(sw, AutomationProperties.NameProperty, () => L.T(title));
        UiText.Set(sw, AutomationProperties.HelpTextProperty, () => L.T(help));
        return sw;
    }

    /// Developer snapshot: show the current template as an editable copy (in the snapshot's own data).
    public void CopyForSnapshot() => Copy();

    // MARK: Actions

    private void MakeDefault()
    {
        model.Settings.DefaultTemplateId = current.Id;
        model.SaveSettings();
        RefreshDefaultButton();
        RenderList();
    }

    private void Copy()
    {
        var source = draft ?? current;
        if (!source.BuiltIn && !Validate(source)) return;
        var copy = source.CopyAsMine(source.BuiltIn ? L.T(source.Name) + L.T("（我的）") : DraftName() + L.T(" 副本"));
        if (!Persist([.. model.MyTemplates, copy])) return;
        Pick(copy);
        ShowStatus("已复制，可以修改了");
    }

    private void New()
    {
        var blank = new NoteTemplate
        {
            Id = "my-" + Guid.NewGuid().ToString("N")[..8], Name = L.T("新模板"), Configurable = true,
        };
        if (!Persist([.. model.MyTemplates, blank])) return;
        Pick(blank);
        nameBox.Focus();
        nameBox.SelectAll();
    }

    private void Save()
    {
        if (draft == null || !Validate(draft)) return;
        var saved = draft.Clone();
        saved.Name = DraftName();
        var next = model.MyTemplates.ToList();
        var index = next.FindIndex(t => t.Id == saved.Id);
        if (index >= 0) next[index] = saved;
        else next.Add(saved);
        if (!Persist(next)) return;
        Pick(saved);
        ShowStatus("✓ 已保存，之后整理纪要就按它来");
    }

    private string DraftName() => (nameBox.Text ?? "").Trim() is { Length: > 0 } name ? name : L.T("未命名模板");

    private bool Validate(NoteTemplate t)
    {
        var emptyTitle = t.Sections.FirstOrDefault(s => string.IsNullOrWhiteSpace(s.Title));
        if (emptyTitle != null)
        {
            var title = sectionTitles[emptyTitle];
            title.BringIntoView();
            title.Focus();
            ShowStatus("请填写栏目名称。", error: true);
            return false;
        }
        if (t.Summary || t.Topics || t.Terms || t.Sections.Count > 0) return true;
        ShowStatus("请至少开启一项或添加一个栏目。", error: true);
        return false;
    }

    private bool Persist(IEnumerable<NoteTemplate> next)
    {
        if (model.TrySaveTemplates(next)) return true;
        ShowStatus("保存失败，请检查数据目录的写入权限后重试。", error: true);
        return false;
    }

    private void ShowStatus(string message, bool error = false)
    {
        savedText.Foreground = error ? Palette.Danger : Palette.OnAir;
        UiText.Set(savedText, TextBlock.TextProperty, () => L.T(message));
        savedText.IsVisible = true;
    }

    private async Task Delete()
    {
        if (draft == null) return;
        if (!await Dialog.Confirm(this, L.F("删除模板「{0}」？", current.Name), L.T("正在用这个模板的会议会改用默认模板，已经写好的纪要不受影响。"), L.T("删除"), danger: true)) return;
        if (!Persist(model.MyTemplates.Where(t => t.Id != current.Id))) return;
        Pick(NoteTemplates.Find(model.Settings.DefaultTemplateId, model.MyTemplates));
    }
}
