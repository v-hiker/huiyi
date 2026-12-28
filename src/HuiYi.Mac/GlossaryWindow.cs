using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The glossary (the Windows app's GlossaryWindow): names, products and terms the user wants heard,
/// written and translated their way. Left the list (searchable), right one term with a box to try
/// the corrections on.
public sealed class GlossaryWindow : Window
{
    private readonly MacAppModel model;
    private readonly bool reviewMode;
    private TermReviewItem? reviewItem;
    private bool associationPending, reviewStale;
    private GlossaryTerm current = new();
    private bool loading;
    private string? project, editProject;
    private bool exists;
    private bool dirty;
    private bool allowClose;
    private bool leaveBusy;
    private (Glossary.PendingMove Move, string? Destination, string? TargetId)? pendingMove;

    private IReadOnlyList<GlossaryTerm> ScopeTerms => model.Glossary.TermsIn(project);
    private bool IsNew => !exists;

    private readonly ComboBox scopeBox = new() { Margin = new Thickness(0, 10, 0, 0), MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock projectHint = new() { Classes = { "helper" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly TextBox searchBox = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel listHost = new();
    private readonly Button newBtn = new() { Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button candidatesBtn = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Grid exchangeButtons = new() { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
    private readonly TextBlock countText = new() { Classes = { "helper" }, Margin = new Thickness(2, 8, 0, 0) };
    private readonly TextBlock titleText = new() { FontSize = 22, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock savedText = new() { FontSize = 12, Foreground = Palette.OnAir, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Button cancelEditBtn = new() { IsVisible = false };
    private readonly Button promoteBtn = new();
    private readonly Button deleteBtn = new() { Classes = { "deleteText" } };
    private readonly Button saveBtn = new() { Classes = { "primary" }, MinWidth = 72 };
    private readonly Border editorPanel = new() { Classes = { "panel" } };
    private readonly ComboBox termScopeBox = new() { Margin = new Thickness(0, 6, 0, 0), MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox textBox = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox misheardBox = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox translationBox = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox noteBox = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly StackPanel legacyGroupPanel = new();
    private readonly AutoCompleteBox groupBox = new() { Margin = new Thickness(0, 6, 0, 0), MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.Contains };
    private readonly CheckBox enabledBox = new() { Classes = { "switch" }, Margin = new Thickness(0, 18, 0, 0) };
    private readonly CheckBox exactBox = new() { Classes = { "switch" }, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBox tryBox = new();
    private readonly TextBlock tryResult = new() { FontSize = 14, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 10, 0, 0) };
    private readonly TextBlock tryFixes = new() { Classes = { "helper" } };

    public GlossaryWindow(MacAppModel model, string? addText = null, string? project = null,
        string? termId = null, TermReviewItem? reviewItem = null)
    {
        this.model = model;
        this.reviewItem = reviewItem;
        reviewMode = reviewItem != null;
        if (termId != null || reviewMode)
            this.project = editProject = project;
        else if (project != null && model.Store.HasGroup(project))
            this.project = editProject = project;
        UiText.Set(this, TitleProperty, () => L.F("{0} · 词库", Brand.Name));
        Icon = Icons.Window();
        Width = 960;
        Height = 680;
        MinWidth = 780;
        MinHeight = 520;
        Background = Palette.Ground;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = Build();
        RefreshScopes();

        model.Glossary.Changed += OnGlossaryChanged;
        model.Store.Changed += OnOrganizationChanged;
        L.Changed += Refresh;
        Closing += (_, args) =>
        {
            if (allowClose || reviewMode || pendingMove != null || !dirty || (textBox.Text ?? "").Trim().Length == 0) return;
            args.Cancel = true;
            if (!leaveBusy) _ = TryCloseAsync();
        };
        Closed += (_, _) =>
        {
            model.Glossary.Changed -= OnGlossaryChanged;
            model.Store.Changed -= OnOrganizationChanged;
            L.Changed -= Refresh;
        };
        var first = termId == null ? ScopeTerms.FirstOrDefault() : model.Glossary.Original(this.project, termId);
        if (addText != null) Pick(new GlossaryTerm { Text = addText });
        else Pick(first ?? new GlossaryTerm());
        if (reviewMode)
        {
            scopeBox.IsEnabled = termScopeBox.IsEnabled = listHost.IsEnabled = newBtn.IsEnabled = false;
            if (first == null) MarkReviewStale();
        }
        else if (termId != null && first == null)
        {
            ShowSaved(GlossaryScopeUi.Error(GlossaryWriteResult.Conflict), error: true);
        }
    }

    internal async Task SelectProjectAsync(string? nextProject)
    {
        if (reviewMode) return;
        if (nextProject != null && !model.Store.HasGroup(nextProject)) nextProject = null;
        if (nextProject == project) return;
        if (leaveBusy || !await ConfirmLeaveAsync()) { RefreshScopes(); return; }
        project = nextProject;
        Pick(ScopeTerms.FirstOrDefault() ?? new GlossaryTerm());
    }

    private Control Build()
    {
        static TextBlock Text(Func<string> text, string? cls = null, double top = 0, bool strong = false)
        {
            var t = UiText.Bind(new TextBlock { Margin = new Thickness(0, top, 0, 0), FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap },
                (TextBlock.TextProperty, text));
            if (cls != null) t.Classes.Add(cls);
            return t;
        }
        static T Hint<T>(T box, Func<string> hint) where T : TextBox => UiText.Bind(box, (TextBox.PlaceholderTextProperty, hint));

        // The terms
        UiText.Set(scopeBox, AutomationProperties.NameProperty, () => L.T("词库范围"));
        scopeBox.SelectionChanged += Scope_Selected;
        UiText.Set(projectHint, TextBlock.TextProperty, () => L.T("项目词只保存在本机。"));
        Hint(searchBox, () => L.T("搜索词条"));
        searchBox.TextChanged += (_, _) => RenderList();
        var head = new StackPanel { Margin = new Thickness(2, 0, 8, 10) };
        head.Children.Add(UiText.Bind(new TextBlock { FontSize = 18, FontWeight = FontWeight.SemiBold }, (TextBlock.TextProperty, () => L.T("词库"))));
        head.Children.Add(Text(() => L.T("人名、产品名、行业术语：识别、翻译和纪要都按这里的写法来。"), "helper"));
        head.Children.Add(scopeBox);
        head.Children.Add(projectHint);
        head.Children.Add(searchBox);
        DockPanel.SetDock(head, Dock.Top);

        Button Wide(Func<string> text, string? cls, Action click)
        {
            var b = UiText.Bind(new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center }, (ContentControl.ContentProperty, text));
            if (cls != null) b.Classes.Add(cls);
            b.Click += (_, _) => click();
            return b;
        }
        UiText.Set(newBtn, ContentControl.ContentProperty, () => L.T("＋ 添加词条"));
        newBtn.Click += async (_, _) => await NewTermAsync();
        UiText.Set(candidatesBtn, ContentControl.ContentProperty, () => L.T("从会议里找词"));
        candidatesBtn.Click += async (_, _) => await CandidatesAsync();
        var importBtn = Wide(() => L.T("导入"), null, () => _ = Import());
        var exportBtn = Wide(() => L.T("导出"), null, () => _ = Export());
        Grid.SetColumn(exportBtn, 2);
        exchangeButtons.Children.Add(importBtn);
        exchangeButtons.Children.Add(exportBtn);
        var bottom = new StackPanel
        {
            Margin = new Thickness(2, 10, 8, 0), Spacing = 8,
            Children =
            {
                newBtn,
                candidatesBtn,
                exchangeButtons,
                countText,
            },
        };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var side = new Border
        {
            Background = Palette.Surface, BorderBrush = Palette.Line, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new DockPanel { Margin = new Thickness(16, 18, 8, 14), Children = { head, bottom, new ScrollViewer { Content = listHost } } },
        };

        // One term
        UiText.Set(cancelEditBtn, ContentControl.ContentProperty, () => L.T("取消"));
        UiText.Set(promoteBtn, ContentControl.ContentProperty, () => L.T("提升为全局…"));
        UiText.Set(deleteBtn, ContentControl.ContentProperty, () => L.T("删除"));
        UiText.Set(saveBtn, ContentControl.ContentProperty, () => L.T("保存"));
        cancelEditBtn.Click += (_, _) => Close();
        promoteBtn.Click += async (_, _) => await PromoteAsync();
        deleteBtn.Click += async (_, _) => await Delete();
        saveBtn.Click += async (_, _) => await SaveAsync();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0), Children = { cancelEditBtn, promoteBtn, deleteBtn, saveBtn } };
        DockPanel.SetDock(actions, Dock.Right);
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Children = { actions, new StackPanel { Children = { titleText, savedText } } } };
        DockPanel.SetDock(top, Dock.Top);

        UiText.Set(termScopeBox, AutomationProperties.NameProperty, () => L.T("所属范围"));
        termScopeBox.SelectionChanged += TermScope_Selected;
        Hint(textBox, () => L.T("比如：伊丽静、Kubernetes、网关"));
        Hint(misheardBox, () => L.T("比如：毕丽静、伊利静"));
        Hint(translationBox, () => L.T("比如：gateway; ja=ゲートウェイ"));
        Hint(noteBox, () => L.T("比如：支付请求的入口服务（写纪要时 AI 会参考）"));
        UiText.Set(enabledBox, ContentControl.ContentProperty, () => L.T("启用这个词条"));
        UiText.Set(exactBox, ContentControl.ContentProperty, () => L.T("只替换列出的写法，不按读音猜"));
        foreach (var box in new[] { textBox, misheardBox, translationBox, noteBox }) box.TextChanged += (_, _) => FieldChanged();
        groupBox.TextChanged += (_, _) => FieldChanged();
        enabledBox.IsCheckedChanged += (_, _) => FieldChanged();
        exactBox.IsCheckedChanged += (_, _) => FieldChanged();

        legacyGroupPanel.Children.Add(Text(() => L.T("分组"), top: 16, strong: true));
        legacyGroupPanel.Children.Add(groupBox);
        legacyGroupPanel.Children.Add(Text(() => L.T("留空就是通用词条，所有会议都用。填一个分组名（如「支付项目」），可以在左侧分组标题上设置只在哪些模板的会议里用。"), "helper"));

        var fields = new StackPanel
        {
            Children =
            {
                Text(() => L.T("所属范围"), strong: true), termScopeBox,
                Text(() => L.T("正确写法"), top: 16, strong: true), textBox,
                Text(() => L.T("常被听成"), top: 16, strong: true), misheardBox,
                Text(() => L.T("识别成这些写法时，一律改成正确写法。多个用逗号分隔。"), "helper"),
                Text(() => L.T("译法"), top: 16, strong: true), translationBox,
                Text(() => L.T("翻译时固定这样译。直接写的是英文译法，其他语言写成「ja=…」，用分号隔开。"), "helper"),
                Text(() => L.T("说明"), top: 16, strong: true), noteBox,
                legacyGroupPanel,
                enabledBox, exactBox,
                Text(() => L.T("默认还会按读音纠正：两个字的词要读音完全相同，三个字以上可以有 zh/z、n/l、前后鼻音这类口音差别。"), "helper"),
            },
        };
        editorPanel.Child = fields;
        Hint(tryBox, () => L.T("输入一句识别出来的话，看看会被改成什么"));
        tryBox.TextChanged += (_, _) => RenderTry();
        var tryCard = new StackPanel { Children = { Text(() => L.T("试一试"), "overline"), tryBox, tryResult, tryFixes } };
        var cards = new StackPanel
        {
            Margin = new Thickness(0, 0, 8, 0), Spacing = 12,
            Children = { editorPanel, new Border { Classes = { "panel" }, Child = tryCard } },
        };
        var main = new DockPanel { Margin = new Thickness(28, 20, 24, 16), Children = { top, new ScrollViewer { Content = cards } } };
        Grid.SetColumn(main, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), Children = { side, main } };
    }

    private void OnGlossaryChanged() => Dispatcher.UIThread.Post(() => { RenderList(); RenderTry(); });

    private void OnOrganizationChanged() => Dispatcher.UIThread.Post(() =>
    {
        RefreshScopes();
        RenderList();
    });

    private void RefreshScopes()
    {
        var was = loading;
        loading = true;
        GlossaryScopeUi.Fill(scopeBox, model.Store, project);
        GlossaryScopeUi.Fill(termScopeBox, model.Store, editProject);
        loading = was;
    }

    private void Refresh()
    {
        RefreshScopes();
        RenderList();
        RenderTitle();
        RenderTry();
    }

    private void ShowSaved(string message, bool error = false)
    {
        savedText.Foreground = error ? Palette.Warn : Palette.OnAir;
        savedText.Text = message;
    }

    private void Pick(GlossaryTerm t)
    {
        pendingMove = null;
        current = t.Clone();
        editProject = project;
        RefreshScopes();
        exists = ScopeTerms.Any(x => x.Id == t.Id);
        loading = true;
        textBox.Text = current.Text;
        misheardBox.Text = string.Join("，", current.Misheard);
        translationBox.Text = GlossaryTerm.FormatTranslations(current.Translations);
        noteBox.Text = current.Note;
        enabledBox.IsChecked = current.Enabled;
        exactBox.IsChecked = current.ExactOnly;
        groupBox.ItemsSource = model.Glossary.Groups.ToList();
        groupBox.Text = current.Group;
        loading = false;
        dirty = false;
        savedText.Text = "";
        RenderTitle();
        RenderList();
        RenderTry();
        if (current.Text.Length == 0) Dispatcher.UIThread.Post(() => textBox.Focus(), DispatcherPriority.Loaded);
    }

    private void RenderTitle()
    {
        titleText.Text = current.Text.Length > 0 ? current.Text : L.T("新词条");
        cancelEditBtn.IsVisible = reviewMode;
        deleteBtn.IsVisible = !IsNew && !reviewMode;
        promoteBtn.IsVisible = project != null && !IsNew && !reviewStale && !associationPending;
        exchangeButtons.IsVisible = project == null && !reviewMode;
        candidatesBtn.IsVisible = !reviewMode;
        legacyGroupPanel.IsVisible = project == null && editProject == null;
        projectHint.IsVisible = project != null;
        var awaitingRemoval = pendingMove != null;
        editorPanel.IsEnabled = deleteBtn.IsEnabled = promoteBtn.IsEnabled = !awaitingRemoval && !associationPending && !reviewStale;
        UiText.Set(saveBtn, ContentControl.ContentProperty, () => L.T(awaitingRemoval || associationPending ? "重试" : "保存"));
        saveBtn.IsEnabled = !reviewStale && (awaitingRemoval || associationPending || (textBox.Text ?? "").Trim().Length > 0);
    }

    private void RenderList()
    {
        var all = ScopeTerms;
        countText.Text = L.F("共 {0} 个词条", all.Count);
        var q = (searchBox.Text ?? "").Trim();
        var shown = all.Where(t => q.Length == 0 || t.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || t.Misheard.Any(m => m.Contains(q, StringComparison.OrdinalIgnoreCase))
                                   || t.Note.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Text, StringComparer.CurrentCulture).ToList();
        listHost.Children.Clear();
        if (all.Count == 0)
            listHost.Children.Add(new TextBlock
            {
                Text = L.T("还没有词条。把常被认错的人名、产品名、术语加进来，以后的会议都会自动纠正。"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Palette.Grey2, Margin = new Thickness(6, 12, 8, 0),
            });
        if (project != null)
        {
            foreach (var t in shown) listHost.Children.Add(Row(t));
            return;
        }
        var groups = shown.GroupBy(t => t.Group).OrderBy(g => g.Key.Length == 0 ? 0 : 1).ThenBy(g => g.Key, StringComparer.CurrentCulture).ToList();
        foreach (var group in groups)
        {
            // Only 通用 terms: no headers needed.
            if (groups.Count > 1 || group.Key.Length > 0) listHost.Children.Add(Header(group.Key));
            foreach (var t in group) listHost.Children.Add(Row(t));
        }
    }

    /// A group's header: its name and where it counts; a click on a named group sets that.
    private Control Header(string group)
    {
        var where = group.Length == 0 ? L.T("所有会议") : ScopeText(group);
        var panel = new DockPanel { Margin = new Thickness(6, 12, 6, 4) };
        if (group.Length > 0)
        {
            var set = new TextBlock { Text = L.T("设置"), FontSize = 11, Foreground = Palette.Primary, Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center };
            set.PointerReleased += async (_, _) => await EditScope(group);
            DockPanel.SetDock(set, Dock.Right);
            panel.Children.Add(set);
        }
        var name = new TextBlock
        {
            Text = (group.Length == 0 ? L.T("通用") : group) + " · " + where, FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = Palette.Grey2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTip.SetTip(name, where);
        panel.Children.Add(name);
        return panel;
    }

    private string ScopeText(string group)
    {
        var ids = model.Glossary.TemplatesOf(group);
        if (ids.Count == 0) return L.T("所有会议");
        var names = ids.Select(id => model.Templates.FirstOrDefault(t => t.Id == id) is { } t ? (t.BuiltIn ? L.T(t.Name) : t.Name) : null)
            .Where(n => n != null).ToList();
        return names.Count == 0 ? L.T("限定的纪要模板已不存在") : L.F("只在：{0}", string.Join("、", names));
    }

    private async Task EditScope(string group)
    {
        if (await GroupScopeWindow.Ask(this, group, model.Templates, model.Glossary.TemplatesOf(group)) is { } chosen &&
            !model.Glossary.SetTemplates(group, chosen))
            ShowSaved(GlossaryScopeUi.Error(GlossaryWriteResult.Failed), error: true);
    }

    private Control Row(GlossaryTerm t)
    {
        var selected = t.Id == current.Id;
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = t.Text, FontSize = 13, FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = t.Enabled ? Palette.Ink : Palette.Grey2,
        });
        var detail = new List<string>();
        if (!t.Enabled) detail.Add(L.T("已停用"));
        if (t.Misheard.Count > 0) detail.Add(L.F("常被听成 {0}", string.Join("、", t.Misheard)));
        if (t.TranslationFor("en") is { } en) detail.Add(en);
        if (detail.Count > 0)
            body.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", detail), FontSize = 11, Foreground = Palette.Grey2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
            });
        var row = new Border
        {
            Background = selected ? Palette.PrimarySoft : Brushes.Transparent, CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7), Margin = new Thickness(0, 1, 6, 1), Cursor = new Cursor(StandardCursorType.Hand), Child = body,
        };
        row.PointerEntered += (_, _) => { if (t.Id != current.Id) row.Background = Palette.Ground; };
        row.PointerExited += (_, _) => { if (t.Id != current.Id) row.Background = Brushes.Transparent; };
        row.PointerReleased += async (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left && !leaveBusy && await ConfirmLeaveAsync()) Pick(t);
        };
        return row;
    }

    /// Unsaved edits: save them rather than lose them.
    private async Task<bool> ConfirmLeaveAsync()
    {
        // The draft is already in the destination. Leaving without retrying keeps both copies.
        if (reviewMode || pendingMove != null || !dirty || (textBox.Text ?? "").Trim().Length == 0) return true;
        leaveBusy = true;
        try
        {
            if (await SaveAsync()) return true;
            return pendingMove == null && await Dialog.Confirm(this, L.T("放弃未保存的修改？"), savedText.Text ?? "", L.T("放弃修改"));
        }
        finally { leaveBusy = false; }
    }

    private async Task TryCloseAsync()
    {
        if (!await ConfirmLeaveAsync()) return;
        allowClose = true;
        Close();
    }

    private GlossaryTerm FromFields() => new()
    {
        Id = current.Id,
        Text = (textBox.Text ?? "").Trim(),
        Misheard = GlossaryTerm.ParseList(misheardBox.Text ?? ""),
        Translations = GlossaryTerm.ParseTranslations(translationBox.Text ?? ""),
        Note = (noteBox.Text ?? "").Trim(),
        Enabled = enabledBox.IsChecked == true,
        ExactOnly = exactBox.IsChecked == true,
        Group = project == null && editProject == null ? (groupBox.Text ?? "").Trim() : current.Group,
    };

    private async void Scope_Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (loading || scopeBox.SelectedItem == null) return;
        var next = GlossaryScopeUi.Project(scopeBox);
        if (next == project) return;
        if (leaveBusy || !await ConfirmLeaveAsync()) { RefreshScopes(); return; }
        project = next;
        Pick(ScopeTerms.FirstOrDefault() ?? new GlossaryTerm());
    }

    private void TermScope_Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (loading || termScopeBox.SelectedItem == null) return;
        editProject = GlossaryScopeUi.Project(termScopeBox);
        RenderTitle();
        FieldChanged();
    }

    private void FieldChanged()
    {
        if (loading) return;
        dirty = true;
        savedText.Text = "";
        saveBtn.IsEnabled = !reviewStale && (textBox.Text ?? "").Trim().Length > 0;
        RenderTry();
    }

    private async Task<bool> SaveAsync()
    {
        if (!ReviewUnchanged()) return false;
        if (associationPending) return FinishAssociation();
        if (pendingMove is { } pending)
        {
            var removal = model.Glossary.FinishMove(pending.Move);
            if (removal != GlossaryWriteResult.Saved)
            {
                ShowSaved(removal == GlossaryWriteResult.Conflict
                    ? L.T("原词条或目标词条已变更，未移除原词条。请重新选择词条。")
                    : GlossaryScopeUi.Error(removal), error: true);
                if (removal != GlossaryWriteResult.SourceRemovalFailed)
                {
                    pendingMove = null;
                    RenderTitle();
                }
                return false;
            }
            CompleteMove(pending.Destination, pending.TargetId!, FromFields());
            return true;
        }
        var term = FromFields();
        var sourceExists = project == null || model.Store.HasGroup(project);
        if (!IsNew && editProject != project && sourceExists) return await RequestMoveAsync(term, editProject);
        var newScope = editProject != project;
        if (!sourceExists && newScope) term.Id = Guid.NewGuid().ToString("N")[..10];
        var result = model.Glossary.SaveIn(editProject, term, IsNew || !sourceExists ? null : current);
        if (result != GlossaryWriteResult.Saved)
        {
            ShowSaved(GlossaryScopeUi.Error(result), error: true);
            return false;
        }
        project = editProject;
        var saved = ScopeTerms.FirstOrDefault(t => t.Id == term.Id) ?? term;
        if (newScope) ShowInDestination(saved);
        else current = saved;
        exists = true;
        dirty = false;
        var linked = FinishAssociation();
        groupBox.ItemsSource = model.Glossary.Groups.ToList();
        RenderList();
        return linked;
    }

    private bool ReviewUnchanged()
    {
        if (reviewStale) return false;
        if (reviewItem is not { } item || GlossaryReviewSave.ChangedSinceShown(model.Glossary, model.GlossaryReview, item,
                source => GlossaryCandidatesWindow.LoadSource(model, item, source), retryLink: associationPending || pendingMove != null) == null)
            return true;
        MarkReviewStale();
        return false;
    }

    private void MarkReviewStale()
    {
        reviewStale = true;
        ShowSaved(L.T("会议或词库有变化，请关闭词条并重新打开审阅。"), error: true);
        RenderTitle();
    }

    private bool FinishAssociation()
    {
        var link = new CandidateTermLink(project, current.Id);
        if (associationPending && (model.Glossary.Original(project, current.Id) is not { } saved ||
            !Glossary.SameText(saved.Text, current.Text)))
        {
            MarkReviewStale();
            return false;
        }
        associationPending = reviewItem is { } item && !model.GlossaryReview.Record(item, link);
        if (!associationPending) reviewItem = null;
        var scope = GlossaryScopeUi.ScopeName(model.Store, project);
        ShowSaved(associationPending ? L.F("已写入{0}，候选状态未保存；可重试。", scope) : L.F("已保存到{0}", scope), error: associationPending);
        RenderTitle();
        return !associationPending;
    }

    private async Task PromoteAsync()
    {
        if (project != null && !IsNew && ReviewUnchanged()) await RequestMoveAsync(FromFields(), null);
    }

    private async Task<bool> RequestMoveAsync(GlossaryTerm draft, string? destination)
    {
        if (draft.Text.Length == 0) { ShowSaved(GlossaryScopeUi.Error(GlossaryWriteResult.Empty), error: true); return false; }
        var existing = model.Glossary.TermsIn(destination).FirstOrDefault(t => Glossary.SameText(t.Text, draft.Text));
        string? effect = null;
        if (destination == null)
        {
            var eligibility = model.Glossary.PromotionEligibility(draft, existing);
            if (eligibility != GlossaryWriteResult.Saved) { ShowSaved(GlossaryScopeUi.Error(eligibility), error: true); return false; }
            effect = L.T("提升后适用于所有会议；启用全局词库同步时，此词条也会同步。其他项目的同名词仍优先。");
        }
        else if (project == null)
            effect = L.T("移动后只在目标项目生效，不再随全局词库同步，也不再限定纪要模板。");

        if (existing != null)
        {
            var message = L.F("目标词条：\n{0}\n\n要移动的词条：\n{1}\n\n合并误听写法，冲突时保留目标词条的译法和说明。",
                GlossaryScopeUi.Describe(existing), GlossaryScopeUi.Describe(draft));
            if (effect != null) message += "\n\n" + effect;
            if (!await Dialog.Confirm(this, L.T("目标词库已有同名词条"), message, L.T("确认合并"))) return false;
        }
        else if (destination == null)
        {
            if (!await Dialog.Confirm(this, L.T("提升为全局词条？"), effect!, L.T("确认提升"))) return false;
        }
        else if (effect != null && !await Dialog.Confirm(this, L.T("移到项目词库？"), effect, L.T("移动"))) return false;

        return ReviewUnchanged() && ApplyMove(draft, destination, existing);
    }

    private bool ApplyMove(GlossaryTerm draft, string? destination, GlossaryTerm? observedTarget)
    {
        var (result, targetId) = model.Glossary.MoveTerm(current.Id, project, destination, out var pending, current, draft, observedTarget);
        if (result != GlossaryWriteResult.Saved)
        {
            ShowSaved(GlossaryScopeUi.Error(result == GlossaryWriteResult.ConfirmationRequired ? GlossaryWriteResult.Conflict : result), error: true);
            if (pending != null)
            {
                pendingMove = (pending, destination, targetId);
                RenderTitle();
                saveBtn.Focus();
            }
            return false;
        }
        CompleteMove(destination, targetId!, draft);
        return true;
    }

    private void CompleteMove(string? destination, string targetId, GlossaryTerm draft)
    {
        var link = new CandidateTermLink(destination, targetId);
        var retargeted = model.GlossaryReview.Retarget(new(project, current.Id), link);
        project = destination;
        var moved = model.Glossary.Original(project, targetId) ?? draft;
        ShowInDestination(moved);
        if (FinishAssociation()) ShowSaved(L.F("「{0}」已移至{1}", moved.Text, GlossaryScopeUi.ScopeName(model.Store, project)));
        if (!retargeted) ShowSaved((savedText.Text ?? "") + "\n" + L.T("词条已移动，但未能更新候选记录。"), error: true);
    }

    private void ShowInDestination(GlossaryTerm term)
    {
        searchBox.Text = "";
        Pick(term);
    }

    private async Task NewTermAsync()
    {
        if (!leaveBusy && await ConfirmLeaveAsync()) Pick(new GlossaryTerm());
    }

    private async Task CandidatesAsync()
    {
        if (!leaveBusy && await ConfirmLeaveAsync())
            await new GlossaryCandidatesWindow(model).ShowDialog(this);
    }

    private async Task Delete()
    {
        if (IsNew) return;
        if (!await Dialog.Confirm(this, L.F("删除词条「{0}」？", current.Text), L.T("之后的会议不再按它纠正和翻译，已经记下的内容不受影响。"), L.T("删除"), danger: true)) return;
        var result = model.Glossary.DeleteIn(project, current);
        if (result != GlossaryWriteResult.Saved) { ShowSaved(GlossaryScopeUi.Error(result), error: true); return; }
        dirty = false;
        Pick(ScopeTerms.FirstOrDefault() ?? new GlossaryTerm());
    }

    // MARK: Try it: the glossary as it would be after saving this term

    private void RenderTry()
    {
        if (loading) return;
        var text = tryBox.Text ?? "";
        if (text.Trim().Length == 0)
        {
            tryResult.Text = "";
            tryFixes.Text = L.T("比如输入「我和毕丽静都没想到」，看它会不会被改对。");
            return;
        }
        var template = model.TemplateFor(null).Id;
        var global = model.Glossary.ActiveTerms(template).Where(t => project != null || t.Id != current.Id).ToList();
        var scoped = editProject == null ? new List<GlossaryTerm>()
            : model.Glossary.TermsIn(editProject).Where(t => editProject != project || t.Id != current.Id).ToList();
        var edited = FromFields();
        if (edited.Text.Length > 0 && (editProject != null || model.Glossary.LegacyTermApplies(edited, template)))
            (editProject == null ? global : scoped).Add(edited);
        var (fixedText, fixes) = new TermFixer(Glossary.MergeScopes(global, scoped)).Fix(text);
        tryResult.Text = fixedText;
        tryFixes.Text = fixes.Count == 0 ? L.T("没有需要改的。") : string.Join("；", fixes.Select(f => L.F("{0} → {1}", f.From, f.To)));
    }

    // MARK: Import / export

    private async Task Import()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = L.T("导入词库"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(L.T("文本文件")) { Patterns = ["*.txt", "*.tsv", "*.csv"] }, FilePickerFileTypes.All],
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        savedText.Text = "";
        try
        {
            var text = await File.ReadAllTextAsync(path);
            (int added, int updated) imported;
            try { imported = model.Glossary.Import(text); }
            catch (IOException)
            {
                ShowSaved(GlossaryScopeUi.Error(GlossaryWriteResult.Failed), error: true);
                return;
            }
            var (added, updated) = imported;
            if (IsNew && model.Glossary.Terms.FirstOrDefault() is { } first && (textBox.Text ?? "").Trim().Length == 0) Pick(first);
            ShowSaved(L.F("导入完成：新增 {0} 个，更新 {1} 个", added, updated));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            await Dialog.Tell(this, L.T("导入失败"), ex.Message);
        }
    }

    private async Task Export()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("导出词库"), SuggestedFileName = L.T("会译词库") + ".txt", DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType(L.T("文本文件")) { Patterns = ["*.txt"] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        try
        {
            await File.WriteAllTextAsync(path, model.Glossary.Export(), new System.Text.UTF8Encoding(true));
            ShowSaved(L.F("已导出到 {0}", path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialog.Tell(this, L.T("导出失败"), ex.Message);
        }
    }
}
