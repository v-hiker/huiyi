using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HuiYi.Localization;

namespace HuiYi.App;

/// The glossary: names, products and terms the user wants heard, written and translated their way.
/// Left the list (searchable), right one term with a box to try the corrections on.
public partial class GlossaryWindow : Window
{
    private readonly AppModel model;
    private readonly bool reviewMode;
    private TermReviewItem? reviewItem;
    private bool associationPending, reviewStale;
    private GlossaryTerm current = new();
    private bool loading;
    private string? project, editProject;
    private bool exists;
    private IReadOnlyList<GlossaryTerm> ScopeTerms => model.Glossary.TermsIn(project);
    private bool dirty;
    private (Glossary.PendingMove Move, string? Destination, string? TargetId)? pendingMove;

    public GlossaryWindow(AppModel model, string? addText = null, string? initialProject = null,
        string? termId = null, TermReviewItem? reviewItem = null)
    {
        this.model = model;
        this.reviewItem = reviewItem;
        reviewMode = reviewItem != null;
        InitializeComponent();
        project = initialProject;
        RefreshScopes();
        model.Glossary.Changed += OnGlossaryChanged;
        model.Store.Changed += OnOrganizationChanged;
        Closing += (_, args) => args.Cancel = !ConfirmLeave();
        L.Changed += Refresh;
        Closed += (_, _) =>
        {
            model.Glossary.Changed -= OnGlossaryChanged;
            model.Store.Changed -= OnOrganizationChanged;
            L.Changed -= Refresh;
        };
        var first = termId == null ? ScopeTerms.FirstOrDefault() : model.Glossary.Original(project, termId);
        if (addText != null) Show(new GlossaryTerm { Text = addText });
        else Show(first ?? new GlossaryTerm());
        if (reviewMode)
        {
            ScopeBox.IsEnabled = TermScopeBox.IsEnabled = ListHost.IsEnabled = NewBtn.IsEnabled = false;
            if (first == null) MarkReviewStale();
        }
        else if (termId != null && first == null) SavedText.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Conflict);
    }

    private void OnGlossaryChanged() => Dispatcher.BeginInvoke(() => { RenderList(); RenderTry(); });

    private void OnOrganizationChanged() => Dispatcher.BeginInvoke(() =>
    {
        RefreshScopes();
        RenderList();
    });

    private void RefreshScopes()
    {
        var was = loading;
        loading = true;
        GlossaryScopeUi.Fill(ScopeBox, model.Store, project);
        GlossaryScopeUi.Fill(TermScopeBox, model.Store, editProject);
        loading = was;
    }

    private void Refresh()
    {
        RefreshScopes();
        RenderList();
        RenderTitle();
        RenderTry();
    }

    private bool IsNew => !exists;

    private void Show(GlossaryTerm t)
    {
        pendingMove = null;
        current = t.Clone();
        editProject = project;
        RefreshScopes();
        exists = ScopeTerms.Any(x => x.Id == t.Id);
        loading = true;
        TextBox.Text = current.Text;
        MisheardBox.Text = string.Join("，", current.Misheard);
        TranslationBox.Text = GlossaryTerm.FormatTranslations(current.Translations);
        NoteBox.Text = current.Note;
        EnabledBox.IsChecked = current.Enabled;
        ExactBox.IsChecked = current.ExactOnly;
        FillGroups();
        GroupBox.Text = current.Group;
        loading = false;
        dirty = false;
        SavedText.Text = "";
        RenderTitle();
        RenderList();
        RenderTry();
        if (current.Text.Length == 0) Dispatcher.BeginInvoke(() => TextBox.Focus());
    }

    private void RenderTitle()
    {
        TitleText.Text = current.Text.Length > 0 ? current.Text : L.T("新词条");
        CancelEditBtn.Visibility = reviewMode ? Visibility.Visible : Visibility.Collapsed;
        DeleteBtn.Visibility = IsNew || reviewMode ? Visibility.Collapsed : Visibility.Visible;
        PromoteBtn.Visibility = project != null && !IsNew && !reviewStale && !associationPending ? Visibility.Visible : Visibility.Collapsed;
        ExchangeButtons.Visibility = project == null && !reviewMode ? Visibility.Visible : Visibility.Collapsed;
        CandidatesBtn.Visibility = reviewMode ? Visibility.Collapsed : Visibility.Visible;
        LegacyGroupPanel.Visibility = project == null && editProject == null ? Visibility.Visible : Visibility.Collapsed;
        ProjectHint.Visibility = project != null ? Visibility.Visible : Visibility.Collapsed;
        var awaitingRemoval = pendingMove != null;
        EditorPanel.IsEnabled = DeleteBtn.IsEnabled = PromoteBtn.IsEnabled = !awaitingRemoval && !associationPending && !reviewStale;
        UiText.Set(SaveBtn, "Content", () => L.T(awaitingRemoval || associationPending ? "重试" : "保存"));
        SaveBtn.IsEnabled = !reviewStale && (awaitingRemoval || associationPending || TextBox.Text.Trim().Length > 0);
    }

    private void RenderList()
    {
        var all = ScopeTerms;
        CountText.Text = L.F("共 {0} 个词条", all.Count);
        var q = SearchBox.Text.Trim();
        var shown = all.Where(t => q.Length == 0 || t.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || t.Misheard.Any(m => m.Contains(q, StringComparison.OrdinalIgnoreCase))
                                   || t.Note.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Text, StringComparer.CurrentCulture).ToList();
        ListHost.Children.Clear();
        if (all.Count == 0)
            ListHost.Children.Add(new TextBlock
            {
                Text = L.T("还没有词条。把常被认错的人名、产品名、术语加进来，以后的会议都会自动纠正。"),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Theme.Grey2, Margin = new Thickness(6, 12, 8, 0),
            });
        if (project != null)
        {
            foreach (var t in shown) ListHost.Children.Add(Row(t));
            return;
        }
        var groups = shown.GroupBy(t => t.Group).OrderBy(g => g.Key.Length == 0 ? 0 : 1).ThenBy(g => g.Key, StringComparer.CurrentCulture).ToList();
        foreach (var group in groups)
        {
            // Only 通用 terms: no headers needed.
            if (groups.Count > 1 || group.Key.Length > 0) ListHost.Children.Add(Header(group.Key));
            foreach (var t in group) ListHost.Children.Add(Row(t));
        }
    }

    /// A group's header: its name and where it counts; a click on a named group sets that.
    private UIElement Header(string group)
    {
        var where = group.Length == 0 ? L.T("所有会议") : ScopeText(group);
        var panel = new DockPanel { Margin = new Thickness(6, 12, 6, 4) };
        if (group.Length > 0)
        {
            var set = new TextBlock { Text = L.T("设置"), FontSize = 11, Foreground = Theme.Primary, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            set.MouseLeftButtonUp += (_, _) => EditScope(group);
            DockPanel.SetDock(set, Dock.Right);
            panel.Children.Add(set);
        }
        panel.Children.Add(new TextBlock
        {
            Text = (group.Length == 0 ? L.T("通用") : group) + " · " + where, FontSize = 11, FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Grey2, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = where,
        });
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

    private void EditScope(string group)
    {
        if (GroupScopeWindow.Ask(this, group, model.Templates, model.Glossary.TemplatesOf(group)) is { } chosen &&
            !model.Glossary.SetTemplates(group, chosen))
            SavedText.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Failed);
    }

    private UIElement Row(GlossaryTerm t)
    {
        var selected = t.Id == current.Id;
        var body = new StackPanel();
        body.Children.Add(new TextBlock
        {
            Text = t.Text, FontSize = 13, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = t.Enabled ? Theme.Ink : Theme.Grey2,
        });
        var detail = new List<string>();
        if (!t.Enabled) detail.Add(L.T("已停用"));
        if (t.Misheard.Count > 0) detail.Add(L.F("常被听成 {0}", string.Join("、", t.Misheard)));
        if (t.TranslationFor("en") is { } en) detail.Add(en);
        if (detail.Count > 0)
            body.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", detail), FontSize = 11, Foreground = Theme.Grey2,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
            });
        var row = new Border
        {
            Background = selected ? Theme.PrimarySoft : Brushes.Transparent, CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 1, 6, 1), Cursor = Cursors.Hand, Child = body,
        };
        row.MouseEnter += (_, _) => { if (t.Id != current.Id) row.Background = Theme.SurfaceHover; };
        row.MouseLeave += (_, _) => { if (t.Id != current.Id) row.Background = Brushes.Transparent; };
        row.MouseLeftButtonUp += (_, _) => { if (ConfirmLeave()) Show(t); };
        return row;
    }

    /// Unsaved edits: save them rather than lose them.
    private bool ConfirmLeave()
    {
        // The draft is already in the destination. Leaving without retrying keeps both copies.
        if (reviewMode || pendingMove != null || !dirty || TextBox.Text.Trim().Length == 0) return true;
        if (Save()) return true;
        return pendingMove == null && Dialog.Confirm(this, L.T("放弃未保存的修改？"), SavedText.Text, L.T("放弃修改"));
    }

    private GlossaryTerm FromFields() => new()
    {
        Id = current.Id,
        Text = TextBox.Text.Trim(),
        Misheard = GlossaryTerm.ParseList(MisheardBox.Text),
        Translations = GlossaryTerm.ParseTranslations(TranslationBox.Text),
        Note = NoteBox.Text.Trim(),
        Enabled = EnabledBox.IsChecked == true,
        ExactOnly = ExactBox.IsChecked == true,
        Group = project == null && editProject == null ? (GroupBox.Text ?? "").Trim() : current.Group,
    };

    private void FillGroups()
    {
        var was = loading;
        loading = true;
        var text = GroupBox.Text;
        GroupBox.Items.Clear();
        foreach (var g in model.Glossary.Groups) GroupBox.Items.Add(g);
        GroupBox.Text = text;
        loading = was;
    }

    private void Group_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || GroupBox.SelectedItem is not string g) return;
        GroupBox.Text = g;
        Field_Changed(sender, e);
    }

    private void Scope_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || ScopeBox.SelectedItem == null) return;
        var next = GlossaryScopeUi.Project(ScopeBox);
        if (next == project) return;
        if (!ConfirmLeave()) { RefreshScopes(); return; }
        project = next;
        Show(ScopeTerms.FirstOrDefault() ?? new());
    }

    private void TermScope_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (loading || TermScopeBox.SelectedItem == null) return;
        editProject = GlossaryScopeUi.Project(TermScopeBox);
        RenderTitle();
        Field_Changed(sender, e);
    }

    private void Field_Changed(object sender, RoutedEventArgs e)
    {
        if (loading || !IsLoaded && sender != TextBox) return;
        dirty = true;
        SavedText.Text = "";
        SaveBtn.IsEnabled = !reviewStale && TextBox.Text.Trim().Length > 0;
        RenderTry();
    }

    private bool Save()
    {
        if (!ReviewUnchanged()) return false;
        if (associationPending) return FinishAssociation();
        if (pendingMove is { } pending)
        {
            var removal = model.Glossary.FinishMove(pending.Move);
            if (removal != GlossaryWriteResult.Saved)
            {
                SavedText.Text = removal == GlossaryWriteResult.Conflict
                    ? L.T("原词条或目标词条已变更，未移除原词条。请重新选择词条。")
                    : GlossaryScopeUi.Error(removal);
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
        if (!IsNew && editProject != project && sourceExists) return RequestMove(term, editProject);
        var newScope = editProject != project;
        if (!sourceExists && newScope) term.Id = Guid.NewGuid().ToString("N")[..10];
        var result = model.Glossary.SaveIn(editProject, term, IsNew || !sourceExists ? null : current);
        if (result != GlossaryWriteResult.Saved)
        {
            SavedText.Text = GlossaryScopeUi.Error(result);
            return false;
        }
        project = editProject;
        var saved = ScopeTerms.FirstOrDefault(t => t.Id == term.Id) ?? term;
        if (newScope) ShowInDestination(saved);
        else current = saved;
        exists = true;
        dirty = false;
        var linked = FinishAssociation();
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
        SavedText.Text = L.T("会议或词库有变化，请关闭词条并重新打开审阅。");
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
        SavedText.Text = associationPending ? L.F("已写入{0}，候选状态未保存；可重试。", scope) : L.F("已保存到{0}", scope);
        RenderTitle();
        return !associationPending;
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e) => Close();

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Promote_Click(object sender, RoutedEventArgs e)
    {
        if (project != null && !IsNew && ReviewUnchanged()) RequestMove(FromFields(), null);
    }

    private bool RequestMove(GlossaryTerm draft, string? destination)
    {
        if (draft.Text.Length == 0) { SavedText.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Empty); return false; }
        var existing = model.Glossary.TermsIn(destination).FirstOrDefault(t => Glossary.SameText(t.Text, draft.Text));
        string? effect = null;
        if (destination == null)
        {
            var eligibility = model.Glossary.PromotionEligibility(draft, existing);
            if (eligibility != GlossaryWriteResult.Saved) { SavedText.Text = GlossaryScopeUi.Error(eligibility); return false; }
            effect = L.T("提升后适用于所有会议；启用全局词库同步时，此词条也会同步。其他项目的同名词仍优先。");
        }
        else if (project == null)
            effect = L.T("移动后只在目标项目生效，不再随全局词库同步，也不再限定纪要模板。");
        if (existing != null)
        {
            var message = L.F("目标词条：\n{0}\n\n要移动的词条：\n{1}\n\n合并误听写法，冲突时保留目标词条的译法和说明。",
                GlossaryScopeUi.Describe(existing), GlossaryScopeUi.Describe(draft));
            if (effect != null) message += "\n\n" + effect;
            if (!Dialog.Confirm(this, L.T("目标词库已有同名词条"), message, L.T("确认合并"))) return false;
        }
        else if (destination == null)
        {
            if (!Dialog.Confirm(this, L.T("提升为全局词条？"), effect!, L.T("确认提升"))) return false;
        }
        else if (effect != null && !Dialog.Confirm(this, L.T("移到项目词库？"), effect, L.T("移动"))) return false;

        return ReviewUnchanged() && ApplyMove(draft, destination, existing);
    }

    private bool ApplyMove(GlossaryTerm draft, string? destination, GlossaryTerm? observedTarget)
    {
        var (result, targetId) = model.Glossary.MoveTerm(current.Id, project, destination, out var pending, current, draft, observedTarget);
        if (result != GlossaryWriteResult.Saved)
        {
            SavedText.Text = GlossaryScopeUi.Error(result == GlossaryWriteResult.ConfirmationRequired ? GlossaryWriteResult.Conflict : result);
            if (pending != null)
            {
                pendingMove = (pending, destination, targetId);
                RenderTitle();
                SaveBtn.Focus();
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
        if (FinishAssociation()) SavedText.Text = L.F("「{0}」已移至{1}", moved.Text, GlossaryScopeUi.ScopeName(model.Store, project));
        if (!retargeted) SavedText.Text += "\n" + L.T("词条已移动，但未能更新候选记录。");
    }

    private void ShowInDestination(GlossaryTerm term)
    {
        SearchBox.Clear();
        Show(term);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmLeave()) Show(new GlossaryTerm());
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (IsNew) return;
        if (!Dialog.Confirm(this, L.F("删除词条「{0}」？", current.Text), L.T("之后的会议不再按它纠正和翻译，已经记下的内容不受影响。"), L.T("删除"), danger: true)) return;
        var result = model.Glossary.DeleteIn(project, current);
        if (result != GlossaryWriteResult.Saved) { SavedText.Text = GlossaryScopeUi.Error(result); return; }
        dirty = false;
        var next = ScopeTerms.FirstOrDefault();
        Show(next ?? new GlossaryTerm());
    }

    private void Search_Changed(object sender, TextChangedEventArgs e) => RenderList();

    private void Candidates_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmLeave()) new GlossaryCandidatesWindow(model) { Owner = this }.ShowDialog();
    }

    // ── try it: the glossary as it would be after saving this term ──

    private void Try_Changed(object sender, TextChangedEventArgs e) => RenderTry();

    private void RenderTry()
    {
        if (loading || TryResult == null) return;
        var text = TryBox.Text;
        if (text.Trim().Length == 0)
        {
            TryResult.Text = "";
            TryFixes.Text = L.T("比如输入「我和毕丽静都没想到」，看它会不会被改对。");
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
        TryResult.Text = fixedText;
        TryFixes.Text = fixes.Count == 0 ? L.T("没有需要改的。")
            : string.Join("；", fixes.Select(f => L.F("{0} → {1}", f.From, f.To)));
    }

    // ── import / export ──

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("导入词库"), Filter = L.T("文本文件") + " (*.txt;*.tsv;*.csv)|*.txt;*.tsv;*.csv|" + L.T("所有文件") + " (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        SavedText.Text = "";
        try
        {
            var text = System.IO.File.ReadAllText(dialog.FileName);
            (int added, int updated) imported;
            try { imported = model.Glossary.Import(text); }
            catch (System.IO.IOException)
            {
                SavedText.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Failed);
                return;
            }
            var (added, updated) = imported;
            if (IsNew && model.Glossary.Terms.FirstOrDefault() is { } first && TextBox.Text.Trim().Length == 0) Show(first);
            SavedText.Text = L.F("导入完成：新增 {0} 个，更新 {1} 个", added, updated);
        }
        catch (Exception ex)
        {
            Dialog.Confirm(this, L.T("导入失败"), ex.Message, L.T("知道了"));
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("导出词库"), FileName = L.T("会译词库") + ".txt", Filter = L.T("文本文件") + " (*.txt)|*.txt",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            System.IO.File.WriteAllText(dialog.FileName, model.Glossary.Export(), new System.Text.UTF8Encoding(true));
            SavedText.Text = L.F("已导出到 {0}", dialog.FileName);
        }
        catch (Exception ex)
        {
            Dialog.Confirm(this, L.T("导出失败"), ex.Message, L.T("知道了"));
        }
    }
}
