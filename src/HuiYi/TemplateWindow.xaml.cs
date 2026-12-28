using HuiYi.Localization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace HuiYi.App;

/// 模板中心: the notes templates. Built-in ones can be read, set as default or copied; the user's own
/// can be changed in every part (name, focus, options, sections).
public partial class TemplateWindow : Window
{
    private static readonly (string Style, string Name)[] Styles =
        [("dot", "普通列表"), ("check", "已确定（对勾）"), ("todo", "待办（方框）"), ("warn", "风险 / 问题（提醒）")];

    private readonly AppModel model;
    private NoteTemplate current;
    /// The user's template being edited (a working copy until 保存).
    private NoteTemplate? draft;
    private readonly Dictionary<TemplateSection, TextBox> sectionTitles = [];
    private readonly Dictionary<NoteSectionPlacement, Button> addButtons = [];

    public TemplateWindow(AppModel model, string? select = null)
    {
        this.model = model;
        InitializeComponent();
        UiText.Set(this, "Title", () => L.F("{0} · 模板中心", L.T("会译")));
        Icon = Icons.Mark(64, false);
        current = NoteTemplates.Find(select ?? model.Settings.DefaultTemplateId, model.MyTemplates);
        PropertyChangedEventManager.AddHandler(L.Instance, LanguageChanged, "Item[]");
        Show(current);
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        RenderList();
        NameText.Text = current.BuiltIn ? L.T(current.Name) : current.Name;
        RenderDetail();
    }

    // MARK: List

    private void RenderList()
    {
        ListHost.Children.Clear();
        foreach (var group in model.Templates.GroupBy(t => t.Category))
        {
            ListHost.Children.Add(UiText.Bind(new TextBlock
            {
                FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Theme.Grey2, Margin = new Thickness(6, 12, 0, 4),
            }, ("Text", () => group.All(t => t.BuiltIn) || group.Key == "我的模板" ? L.T(group.Key) : group.Key)));
            foreach (var t in group) ListHost.Children.Add(Row(t));
        }
    }

    private UIElement Row(NoteTemplate t)
    {
        var selected = t.Id == current.Id;
        var name = new DockPanel();
        if (t.Id == model.Settings.DefaultTemplateId)
        {
            var badge = new Border
            {
                Background = Theme.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1),
                Child = UiText.Bind(new TextBlock { Text = L.T("默认"), FontSize = 10, Foreground = Theme.Primary, FontWeight = FontWeights.SemiBold }, ("Text", () => L.T("默认"))),
            };
            DockPanel.SetDock(badge, Dock.Right);
            name.Children.Add(badge);
        }
        name.Children.Add(new TextBlock { Text = t.BuiltIn ? L.T(t.Name) : t.Name, FontSize = 13, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        var body = new StackPanel();
        body.Children.Add(name);
        body.Children.Add(UiText.Bind(new TextBlock
        {
            Text = t.Description.Length > 0 ? (t.BuiltIn ? L.T(t.Description) : t.Description) : L.F("{0} 个部分", t.Sections.Count), FontSize = 11, Foreground = Theme.Grey2,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
        }, ("Text", () => t.Description.Length > 0 ? (t.BuiltIn ? L.T(t.Description) : t.Description) : L.F("{0} 个部分", t.Sections.Count))));
        var row = new RadioButton
        {
            Style = (Style)FindResource("TemplateRow"), GroupName = "Templates", IsChecked = selected,
            Margin = new Thickness(0, 1, 6, 1), Content = body,
        };
        AutomationProperties.SetName(row, t.BuiltIn ? L.T(t.Name) : t.Name);
        row.Click += (_, _) =>
        {
            if (t.Id == current.Id) return;
            Show(t);
            ListHost.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Focus();
        };
        return row;
    }

    // MARK: Detail

    private void Show(NoteTemplate t)
    {
        current = t;
        draft = t.BuiltIn ? null : t.EditableCopy();
        var mine = draft != null;
        NameText.Text = t.BuiltIn ? L.T(t.Name) : t.Name;
        NameText.Visibility = mine ? Visibility.Collapsed : Visibility.Visible;
        NameBox.Text = t.Name;
        NameBox.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        UiText.Set(CategoryText, "Text", () => t.BuiltIn ? L.F("内置 · {0}", L.T(t.Category)) : L.T("我的模板"));
        SavedText.Visibility = Visibility.Collapsed;
        RefreshDefaultButton();
        // Only one filled button at a time: 保存 when editing your own, 设为默认 on a built-in one.
        DefaultBtn.Style = (Style)FindResource(mine ? "Btn" : "PrimaryBtn");
        SaveBtn.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        DeleteBtn.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        UiText.Set(CopyBtn, "Content", () => mine ? L.T("复制一份") : L.T("复制为我的模板"));
        RenderList();
        RenderDetail();
        DetailScroll.ScrollToTop();
    }

    private void RefreshDefaultButton()
    {
        var isDefault = current.Id == model.Settings.DefaultTemplateId;
        UiText.Set(DefaultBtn, "Content", () => isDefault ? L.T("✓ 当前默认") : L.T("设为默认"));
        DefaultBtn.IsEnabled = !isDefault;
    }

    private void RenderDetail()
    {
        DetailHost.Children.Clear();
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
            about.Children.Add(Body(() => L.T("关注重点"), Theme.Grey2, 12, top: 12));
            about.Children.Add(Body(() => L.T(t.Focus), Theme.Grey));
        }

        var structure = Card("纪要结构");
        var summary = Toggle("概要", "概括整场会议", t.Summary, mine);
        summary.Click += (_, _) => t.Summary = summary.IsChecked == true;
        structure.Children.Add(summary);
        AddTimeline(structure, t, mine);

        var meeting = Card("整场会议末尾");
        AddSections(meeting, t, NoteSectionPlacement.Meeting, mine);

        var terms = Toggle("人名与术语", "纠正识别错的人名，解释陌生术语", t.Terms, mine);
        Card().Children.Add(terms);
        terms.Click += (_, _) => t.Terms = terms.IsChecked == true;

        DetailHost.Children.Add(UiText.Bind(new TextBlock
        {
            Style = (Style)FindResource("Helper"), Margin = new Thickness(2, 0, 0, 12),
        }, ("Text", () => L.T("纪要里所有时间都写真实时间：议题和要点标会上的钟点（如 14:05），截止日期、里程碑、下次会议换算成具体日期（如 11月6日（周三））。"))));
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
            BorderBrush = Theme.LineStrong, BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(12, 0, 0, 0), Margin = new Thickness(4, 12, 0, 0), Child = group,
        });
        var heading = Body(() => L.T("每个议题下"), size: 13);
        heading.FontWeight = FontWeights.SemiBold;
        group.Children.Add(heading);
        var help = Body(() => L.T("时间线关闭时，议题栏目按下列顺序汇总在会议末尾，排在整场栏目之前。重新开启后恢复到每个议题下。"),
            Theme.Grey2, size: 12, top: 2);
        group.Children.Add(help);
        AddSections(group, t, NoteSectionPlacement.Topic, mine);

        void UpdateTimeline()
        {
            help.Visibility = t.Topics ? Visibility.Collapsed : Visibility.Visible;
        }
        timeline.Click += (_, _) =>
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
            host.Children.Add(Body(() => L.T("未添加整场栏目。"), Theme.Grey2, 12));
        if (!mine) return;

        var add = ActionButton(placement == NoteSectionPlacement.Topic ? "＋ 添加议题栏目" : "＋ 添加整场栏目", "Btn");
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 10, 0, 0);
        add.Click += (_, _) =>
        {
            var section = new TemplateSection { Key = "part" + Guid.NewGuid().ToString("N"), Placement = placement };
            t.Sections.Add(section);
            FocusSection(section, placement);
        };
        addButtons.Add(placement, add);
        host.Children.Add(add);
    }

    private UIElement SectionRow(NoteTemplate t, List<TemplateSection> group, int index, NoteSectionPlacement placement, bool mine)
    {
        var s = group[index];
        var box = new StackPanel();
        if (!mine)
        {
            var head = new WrapPanel();
            var title = Body(() => L.T(s.Title));
            title.FontWeight = FontWeights.SemiBold;
            head.Children.Add(title);
            foreach (var tag in Tags(s)) head.Children.Add(TagChip(tag));
            box.Children.Add(head);
            box.Children.Add(Body(() => L.T(s.Instruction), Theme.Grey, 12, top: 3));
        }
        else
        {
            var head = new DockPanel();
            var delete = ActionButton("删除", "DeleteBtn");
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
                    Content = arrow, Style = (Style)FindResource("GhostBtn"), MinWidth = 28,
                    IsEnabled = to >= 0 && to < group.Count,
                }, ("ToolTip", () => L.T(label)));
                AutomationProperties.SetName(button, L.T(label));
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
            titleBox.Background = Theme.Surface;
            sectionTitles.Add(s, titleBox);
            var titleLabel = FieldLabel("栏目名称", titleBox);
            titleLabel.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(titleLabel);
            box.Children.Add(head);
            box.Children.Add(titleBox);

            var instruction = Field(s.Instruction, v => s.Instruction = v, "AI 在这里写什么（一句话）", multi: true);
            instruction.Background = Theme.Surface;
            instruction.MinHeight = 42;
            AddField(box, "生成要求", instruction, top: 8);

            var options = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var style = new ComboBox { MinWidth = 170, Margin = new Thickness(0, 0, 16, 0) };
            AutomationProperties.SetName(style, L.T("列表样式"));
            foreach (var (key, name) in Styles)
            {
                var item = UiText.Bind(new ComboBoxItem { Tag = key }, ("Content", () => L.T(name)));
                style.Items.Add(item);
                if (key == s.Style) style.SelectedItem = item;
            }
            style.SelectionChanged += (_, _) =>
            {
                if (style.SelectedItem is ComboBoxItem { Tag: string key }) s.Style = key;
            };
            options.Children.Add(style);
            options.Children.Add(Switch("带负责人", s.Owner, v => s.Owner = v));
            options.Children.Add(Switch("带截止日期", s.Due, v => s.Due = v));
            box.Children.Add(options);

            var destination = placement == NoteSectionPlacement.Topic ? NoteSectionPlacement.Meeting : NoteSectionPlacement.Topic;
            var move = ActionButton(destination == NoteSectionPlacement.Topic ? "移到每个议题下" : "移到整场会议末尾", "GhostBtn");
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
            Background = Theme.SurfaceRaised, CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 12, 12), Margin = new Thickness(0, 8, 0, 0), Child = box,
        };
    }

    private void FocusSection(TemplateSection? section, NoteSectionPlacement placement)
    {
        RenderDetail();
        Control control = section == null ? addButtons[placement] : sectionTitles[section];
        control.BringIntoView();
        control.Focus();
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
            inner.Children.Add(UiText.Bind(new TextBlock { Style = (Style)FindResource("Overline"), TextWrapping = TextWrapping.Wrap }, ("Text", () => L.T(title))));
        DetailHost.Children.Add(new Border { Style = (Style)FindResource("Panel"), Child = inner });
        return inner;
    }

    private static TextBlock Body(Func<string>? text = null, Brush? brush = null, double size = 14, double top = 0)
    {
        var body = new TextBlock
        {
            FontSize = size, Foreground = brush ?? Theme.Ink, TextWrapping = TextWrapping.Wrap,
            LineHeight = Math.Round(size * 1.6), LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Margin = new Thickness(0, top, 0, 0),
        };
        if (text != null) UiText.Set(body, "Text", text);
        return body;
    }

    private static UIElement TagChip(string text) => new Border
    {
        Background = Theme.PrimarySoft, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 0, 7, 1), Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = UiText.Bind(new TextBlock { FontSize = 11, Foreground = Theme.Primary }, ("Text", () => L.T(text))),
    };

    private static TextBlock FieldLabel(string label, TextBox field, double top = 0)
    {
        var text = Body(() => L.T(label), size: 13, top: top);
        text.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetLabeledBy(field, text);
        return text;
    }

    private static void AddField(StackPanel parent, string label, TextBox field, double top = 0)
    {
        parent.Children.Add(FieldLabel(label, field, top));
        parent.Children.Add(field);
    }

    private TextBox Field(string value, Action<string> set, string hint, bool multi = false, bool strong = false)
    {
        var box = UiText.Bind(new TextBox
        {
            Style = (Style)FindResource("Field"), Text = value,
            TextWrapping = multi ? TextWrapping.Wrap : TextWrapping.NoWrap, AcceptsReturn = multi, MinHeight = multi ? 64 : 0,
            VerticalContentAlignment = multi ? VerticalAlignment.Top : VerticalAlignment.Center,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
        }, ("Tag", () => L.T(hint)));
        box.TextChanged += (_, _) => set(box.Text);
        return box;
    }

    private Button ActionButton(string label, string style) =>
        UiText.Bind(new Button { Style = (Style)FindResource(style) }, ("Content", () => L.T(label)));

    private CheckBox Switch(string label, bool value, Action<bool> set)
    {
        var c = UiText.Bind(new CheckBox
        {
            IsChecked = value, Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 4, 18, 0), FontSize = 13,
        }, ("Content", () => L.T(label)));
        c.Click += (_, _) => set(c.IsChecked == true);
        return c;
    }

    private CheckBox Toggle(string title, string help, bool value, bool editable)
    {
        var text = new StackPanel();
        text.Children.Add(Body(() => L.T(title)));
        text.Children.Add(Body(() => L.T(help), Theme.Grey2, 12));
        var sw = new CheckBox
        {
            IsChecked = value, Style = (Style)FindResource("SwitchRow"), IsEnabled = editable,
            Margin = new Thickness(0, 4, 0, 4), Content = text,
        };
        AutomationProperties.SetName(sw, L.T(title));
        AutomationProperties.SetHelpText(sw, L.T(help));
        return sw;
    }

    /// Developer snapshot: show the current template as an editable copy (in the snapshot's own data).
    public void CopyForSnapshot() => Copy_Click(this, new RoutedEventArgs());

    // MARK: Actions

    private void Default_Click(object sender, RoutedEventArgs e)
    {
        model.Settings.DefaultTemplateId = current.Id;
        model.SaveSettings();
        RefreshDefaultButton();
        RenderList();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var source = draft ?? current;
        if (!source.BuiltIn && !Validate(source)) return;
        var copy = source.CopyAsMine(source.BuiltIn ? L.T(source.Name) + L.T("（我的）") : DraftName() + L.T(" 副本"));
        if (!Persist([.. model.MyTemplates, copy])) return;
        Show(copy);
        ShowStatus("已复制，可以修改了");
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var blank = new NoteTemplate
        {
            Id = "my-" + Guid.NewGuid().ToString("N")[..8], Name = L.T("新模板"), Configurable = true,
        };
        if (!Persist([.. model.MyTemplates, blank])) return;
        Show(blank);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (draft == null || !Validate(draft)) return;
        var saved = draft.Clone();
        saved.Name = DraftName();
        var next = model.MyTemplates.ToList();
        var index = next.FindIndex(t => t.Id == saved.Id);
        if (index >= 0) next[index] = saved;
        else next.Add(saved);
        if (!Persist(next)) return;
        Show(saved);
        ShowStatus("✓ 已保存，之后整理纪要就按它来");
    }

    private string DraftName() => NameBox.Text.Trim() is { Length: > 0 } name ? name : L.T("未命名模板");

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
        SavedText.SetResourceReference(TextBlock.ForegroundProperty, error ? "Danger" : "OnAir");
        UiText.Set(SavedText, "Text", () => L.T(message));
        SavedText.Visibility = Visibility.Visible;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (draft == null) return;
        if (!Dialog.Confirm(this, L.F("删除模板「{0}」？", current.Name), L.T("正在用这个模板的会议会改用默认模板，已经写好的纪要不受影响。"), L.T("删除"), danger: true)) return;
        if (!Persist(model.MyTemplates.Where(t => t.Id != current.Id))) return;
        Show(NoteTemplates.Find(model.Settings.DefaultTemplateId, model.MyTemplates));
    }
}
