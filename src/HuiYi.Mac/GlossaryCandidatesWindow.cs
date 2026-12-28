using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The one review sheet the meeting's 名词 card, 整理术语 and 从会议里找词 all open: each row says
/// where its difference belongs (a new word, missing misheard spellings on an entry, an entry it only
/// resembles), and nothing is written until the user confirms. Cancelling writes nothing.
public sealed class GlossaryCandidatesWindow : Window
{
    private readonly MacAppModel model;
    private readonly StackPanel list = new() { Spacing = 10 };
    private readonly TextBlock empty;
    private readonly Button add;
    private readonly Button close;
    private readonly Button? ignore;
    private readonly TextBlock summary;
    private readonly List<Row> rows = [];
    private bool busy;
    internal int SavedCount { get; private set; }
    internal string? LastSavedText { get; private set; }

    private sealed class Row(TermReviewItem item, Border card, StackPanel fields, CheckBox pick, TextBox text, TextBox heard, TextBox note,
        ComboBox scope, TextBlock status, StackPanel target, StackPanel similar, TextBlock description)
    {
        public TermReviewItem Item { get; } = item;
        public readonly Border Card = card;
        public readonly StackPanel Fields = fields;
        public readonly CheckBox Pick = pick;
        public readonly TextBox Text = text;
        public readonly TextBox Heard = heard;
        public readonly TextBox Note = note;
        public readonly ComboBox Scope = scope;
        public readonly TextBlock Status = status;
        public readonly TextBlock Description = description;
        public readonly StackPanel TargetHost = target;
        public readonly StackPanel SimilarHost = similar;
        /// The entry this row wrote to when only its association is still missing.
        public CandidateTermLink? SavedLink { get; set; }
        public GlossaryTerm? SavedObserved { get; set; }
        public bool Done { get; set; }
        /// A similarity row or a blocked one is never written as a new word unless the user says so.
        public bool AllowedAsNew { get; set; }
        /// The entry an append writes to, as it was when shown: the concurrency guard.
        public GlossaryTerm? Observed { get; set; }
    }

    public GlossaryCandidatesWindow(MacAppModel model) : this(model, model.GlossaryReview.Collect(model.Store.All,
        s => model.GlossaryFor(s.Id), model.Glossary, new GlossaryDismissed().Names, includeComparisons: true), fromLibrary: true) { }

    internal GlossaryCandidatesWindow(MacAppModel model, IReadOnlyList<TermReviewItem> candidates, bool fromLibrary = false, string? meetingId = null)
    {
        this.model = model;
        var titleKey = fromLibrary ? "从会议里找词" : meetingId != null && candidates.Any(c => c.Manual) ? "加入词库" : "整理术语";
        UiText.Set(this, TitleProperty, () => L.T(titleKey));
        Icon = Icons.Window();
        Width = 700;
        Height = 700;
        MinWidth = 520;
        MinHeight = 440;
        Background = Palette.Ground;
        Foreground = Palette.Ink;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new DockPanel { Margin = new Thickness(20, 18, 20, 16) };
        Content = new LayoutTransformControl { LayoutTransform = ReadingScale.UiTransform, Child = root };

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(UiText.Bind(new TextBlock { FontSize = 18, FontWeight = FontWeight.SemiBold },
            (TextBlock.TextProperty, () => L.T(titleKey))));
        head.Children.Add(UiText.Bind(Helper(""), (TextBlock.TextProperty, () => L.T(fromLibrary
            ? "从过往纪要挑选要收录的词。相似词默认不选中，原纪要不变。"
            : "确认要收录的词和要补充的误听写法。相似词默认不选中，原纪要不变。"))));
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        summary = Helper("");
        summary.IsVisible = false;
        footer.Children.Add(summary);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        close = Btn(L.T("取消"));
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);
        if (fromLibrary)
        {
            ignore = UiText.Bind(Btn(""), (ContentControl.ContentProperty, () => L.T("忽略所选")));
            ignore.Click += (_, _) => Ignore();
            buttons.Children.Add(ignore);
        }
        add = Btn("", "primary");
        add.Click += async (_, _) => await AddPickedAsync();
        buttons.Children.Add(add);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer { Content = list });
        empty = UiText.Bind(Helper(""), (TextBlock.TextProperty, () => L.T("没有新的候选词")));
        empty.IsVisible = false;
        list.Children.Add(empty);
        foreach (var candidate in candidates) AddRow(candidate, candidates.Count == 1);
        UpdateButtons();

        KeyDown += (_, e) => { if (e.Key == Key.Escape && !busy) Close(); };
    }

    private static Button Btn(string label, string? cls = null)
    {
        var b = new Button
        {
            Content = label, FontSize = 13,
            Padding = new Thickness(12, 6), Margin = new Thickness(6, 4, 0, 0),
        };
        if (cls != null) b.Classes.Add(cls);
        return b;
    }

    private static TextBlock Helper(string text) => new()
    {
        Text = text, Classes = { "helper" }, Foreground = Palette.Grey,
    };

    private static T Field<T>(Panel host, string label, T field) where T : Control
    {
        var title = new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 3), FontSize = 12, Foreground = Palette.Ink };
        AutomationProperties.SetName(field, label);
        host.Children.Add(title);
        host.Children.Add(field);
        return field;
    }

    private void AddRow(TermReviewItem c, bool single, bool select = true)
    {
        if (c.Status == TermReviewStatus.Known) { AddKnownRow(c); return; }
        var fields = new StackPanel();
        var card = new Border { Classes = { "panel" }, Child = fields };
        list.Children.Add(card);
        var pick = new CheckBox
        {
            Content = new TextBlock { Text = c.Candidate.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
            // A correction is the clearest win, so a new word with a misheard spelling starts ticked (as it
            // always did); a plain word, a comparison and a blocked spelling wait for the user.
            IsChecked = select && (c.Status == TermReviewStatus.NewMisheard ||
                        (c.Status == TermReviewStatus.New && (single || c.Candidate.Heard.Count > 0))),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        fields.Children.Add(pick);
        var description = Bind(Helper(""), () => StatusLine(c));
        fields.Children.Add(description);
        var targetHost = new StackPanel();
        fields.Children.Add(targetHost);
        var similarHost = new StackPanel();
        fields.Children.Add(similarHost);
        // Where it goes: an append writes to its entry, so only a new word picks a library.
        var scope = c.Status == TermReviewStatus.NewMisheard
            ? new ComboBox { MinHeight = 32, IsVisible = false }
            : Field(fields, L.T("保存到"), new ComboBox { MinHeight = 32, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Stretch });
        GlossaryScopeUi.Fill(scope, model.Store, c.Project, allProjects: false);
        scope.IsEnabled = c.Status != TermReviewStatus.NewMisheard && c.Candidate.Project != null;
        var text = new TextBox { Text = c.TargetTerm?.Text ?? c.Candidate.Name };
        var heard = new TextBox { Text = string.Join("，", c.Additions) };
        var note = new TextBox { Text = c.Candidate.Note };
        if (c.Status != TermReviewStatus.NewMisheard)
        {
            Field(fields, L.T("正确写法"), text);
            Field(fields, L.T("常被听成"), heard);
            Field(fields, L.T("说明"), note);
        }
        var status = Helper("");
        status.IsVisible = false;
        fields.Children.Add(status);
        var row = new Row(c, card, fields, pick, text, heard, note, scope, status, targetHost, similarHost, description)
        {
            // Only new words and new mishearings start picked; a comparison or a blocked spelling waits
            // for the user to choose "still add it".
            AllowedAsNew = c.Status is TermReviewStatus.New or TermReviewStatus.NewMisheard,
            Observed = c.TargetTerm,
        };
        rows.Add(row);
        pick.IsCheckedChanged += (_, _) => UpdateButtons();
        RenderTarget(row);
        RenderSimilar(row);
        scope.SelectionChanged += (_, _) => RenderTarget(row);
    }

    /// What is already in the glossary: shown folded, with a way to open it, never counted as pending.
    private void AddKnownRow(TermReviewItem c)
    {
        var fields = new StackPanel();
        var card = new Border
        {
            Classes = { "panel" },
            Background = Palette.Ground, Child = fields,
        };
        list.Children.Add(card);
        fields.Children.Add(new TextBlock
        {
            Text = c.Candidate.Name, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        fields.Children.Add(Bind(Helper(""), () => L.F("已收录到{0}", GlossaryScopeUi.ScopeName(model.Store, c.Project))));
        rows.Add(new Row(c, card, fields, new CheckBox { IsVisible = false }, new TextBox(), new TextBox(), new TextBox(),
            new ComboBox(), Helper(""), new StackPanel(), new StackPanel(), Helper("")) { Done = true, AllowedAsNew = false });
        if (c.Target is not { } link) return;
        if (c.Manual && c.TargetTerm is { } observed)
        {
            var use = UiText.Bind(Btn(""), (ContentControl.ContentProperty, () => L.T("使用已有词条")));
            use.HorizontalAlignment = HorizontalAlignment.Left;
            use.Margin = new Thickness(0, 6, 0, 0);
            use.Click += (_, _) =>
            {
                var result = GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, c,
                    new(ReviewAction.LinkOnly, Target: link, Observed: observed), "", [], load: source => LoadSource(model, c, source));
                if (result.Status == ReviewSaveStatus.Linked)
                {
                    SavedCount++;
                    LastSavedText = observed.Text;
                    Close();
                }
                else
                {
                    use.IsEnabled = false;
                    fields.Children.Add(Helper(L.T("会议或词库有变化，请关闭词条并重新打开审阅。")));
                }
            };
            fields.Children.Add(use);
        }
        else fields.Children.Add(EditorButton(c, link));
    }

    private static TextBlock Bind(TextBlock block, Func<string> text) => UiText.Bind(block, (TextBlock.TextProperty, text));

    private string StatusLine(TermReviewItem c) => c.Status switch
    {
        TermReviewStatus.New => L.T("新词按所选词库生效。"),
        TermReviewStatus.NewMisheard => L.F("词库已有「{0}」，只补新的误听写法。原词条的说明、译法、分组和开关都不变。",
            c.TargetTerm?.Text ?? c.Candidate.Name),
        TermReviewStatus.Similar => L.T("只关联、补充误听或另建词条；相似项默认不选中。"),
        TermReviewStatus.Conflict => c.Similar.FirstOrDefault()?.Why switch
        {
            TermSimilarity.Disabled => L.T("同名词条已停用，请先打开它确认要不要启用，而不是新建重复词条。"),
            TermSimilarity.TemplateLimited => L.T("同名全局词条只在本组某些纪要模板里生效，这里不宜另建。可打开原词条维护。"),
            TermSimilarity.Alias => L.T("这条误听写法已被其他词条使用。请打开那个词条维护，或换一个写法。"),
            _ => L.T("同名条目状态冲突，请打开已有词条确认。"),
        },
        _ => "",
    };

    private void RenderTarget(Row row)
    {
        row.TargetHost.Children.Clear();
        var c = row.Item;
        if (c.TargetTerm is { } target)
        {
            var scope = GlossaryScopeUi.ScopeName(model.Store, row.Item.Target?.Project);
            row.TargetHost.Children.Add(Bind(Helper(""), () => L.F("目标词条：{0}（{1}）", target.Text, scope)));
        }
        if (c.Status == TermReviewStatus.NewMisheard && c.Additions.Count > 0)
            row.TargetHost.Children.Add(Bind(Helper(""), () => L.F("本次补充：{0}", string.Join("、", row.Item.Additions))));
        if (c.Status is TermReviewStatus.New or TermReviewStatus.NewMisheard or TermReviewStatus.Similar &&
            (c.Target != null ? c.GlobalImpact : row.Scope.SelectedItem != null && GlossaryScopeUi.Project(row.Scope) == null))
            row.TargetHost.Children.Add(Bind(Helper(""), () => L.T("这个改动会影响全局词条：适用的会议会用到，原纪要不变。")));
    }

    private void RenderSimilar(Row row)
    {
        row.SimilarHost.Children.Clear();
        var c = row.Item;
        if (c.Similar.Count == 0) return;
        row.SimilarHost.Children.Add(new TextBlock
        {
            Text = L.T("相似词条"), FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 4),
        });
        foreach (var similar in c.Similar)
        {
            var captured = similar;
            var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            line.Children.Add(Bind(new TextBlock
            {
                Text = "", FontSize = 12, Foreground = Palette.Grey2, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            }, () => L.F("{0}（{1}）", captured.Text, GlossaryScopeUi.ScopeName(model.Store, captured.Project) + " · " + Reason(captured.Why))));
            var open = Btn(L.T("编辑词条…"), "ghost");
            open.Click += async (_, _) => await OpenAsync(captured.Link);
            line.Children.Add(open);
            if (c.Status == TermReviewStatus.Similar)
            {
                var link = Btn(L.T("只关联"), "ghost");
                link.Click += (_, _) => LinkOnly(row, captured.Link, captured.Text);
                var append = Btn(L.T("补充误听写法？"), "ghost");
                append.Click += async (_, _) => await AppendSimilarAsync(row, captured);
                line.Children.Add(append);
                line.Children.Add(link);
            }
            row.SimilarHost.Children.Add(line);
        }
        // A similar row is not written unless the user picks it explicitly.
        var addNew = new CheckBox
        {
            Content = L.T("仍然另建新词"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
        };
        addNew.IsCheckedChanged += (_, _) =>
        {
            var allowed = addNew.IsChecked == true;
            row.AllowedAsNew = allowed;
            row.Pick.IsChecked = allowed;
            if (allowed) row.Status.IsVisible = false;
            UpdateButtons();
        };
        row.SimilarHost.Children.Add(addNew);
    }

    private static string Reason(TermSimilarity why) => L.T(why switch
    {
        TermSimilarity.Alias => "就是它的误听写法",
        TermSimilarity.Variant => "只差分隔符或大小写",
        TermSimilarity.Name => "写法相近",
        TermSimilarity.Disabled => "同名但已停用",
        TermSimilarity.TemplateLimited => "同名但受纪要模板限制",
        _ => "相近",
    });

    private async Task OpenAsync(CandidateTermLink link) =>
        await new GlossaryWindow(model, project: link.Project, termId: link.TermId).ShowDialog(this);

    private void LinkOnly(Row row, CandidateTermLink link, string observedText)
    {
        var observed = model.Glossary.Original(link.Project, link.TermId);
        if (observed == null || !Glossary.SameText(observed.Text, observedText))
        {
            SetStatus(row, GlossaryScopeUi.Error(GlossaryWriteResult.Conflict));
            return;
        }
        var result = GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, row.Item,
            new(ReviewAction.LinkOnly, Target: link, Observed: observed), "", [], load: source => LoadSource(model, row.Item, source));
        HandleResult(row, result);
        UpdateButtons();
    }

    private async Task AppendSimilarAsync(Row row, SimilarTerm similar)
    {
        if (busy) return;
        busy = true;
        try
        {
            var original = model.Glossary.Original(similar.Project, similar.TermId);
            if (original == null || !Glossary.SameText(original.Text, similar.Text))
            {
                SetStatus(row, GlossaryScopeUi.Error(GlossaryWriteResult.Conflict));
                return;
            }
            var aliases = GlossaryTerm.ParseList(row.Heard.Text ?? "").Append(row.Item.Candidate.Name)
                .Where(alias => !Glossary.SameText(alias, original.Text) && !original.Misheard.Contains(alias, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            await ConfirmAppendAsync(row, similar.Link, original, aliases);
            UpdateButtons();
        }
        finally { busy = false; }
    }

    private async Task<ReviewSaveStatus> ConfirmAppendAsync(Row row, CandidateTermLink link, GlossaryTerm original, IReadOnlyList<string> aliases)
    {
        if (aliases.Count == 0) { SetStatus(row, L.T("没有新的候选词")); return ReviewSaveStatus.Empty; }
        var message = L.F("目标词条：{0}（{1}）", original.Text, GlossaryScopeUi.ScopeName(model.Store, link.Project)) + "\n"
            + L.F("本次补充：{0}", string.Join("、", aliases));
        if (link.Project == null) message += "\n" + L.T("这个改动会影响全局词条：适用的会议会用到，原纪要不变。");
        if (!await Dialog.Confirm(this, L.T("补充误听写法？"), message, L.T("确认保存"))) return ReviewSaveStatus.Failed;
        return HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, row.Item,
            new(ReviewAction.Append, Target: link, Observed: original), original.Text, aliases,
            load: source => LoadSource(model, row.Item, source)));
    }

    private static void SetStatus(Row row, string text)
    {
        row.Status.Text = text;
        row.Status.IsVisible = true;
    }

    private List<Row> Picked() => rows.Where(r => !r.Done && r.Pick.IsChecked == true).ToList();

    private void UpdateButtons()
    {
        var n = Picked().Count;
        UiText.Set(add, ContentControl.ContentProperty, () => L.F("加入所选（{0}）", n));
        empty.IsVisible = rows.Count == 0;
        add.IsEnabled = n > 0 && !busy;
        if (ignore != null) ignore.IsEnabled = n > 0 && !busy;
    }

    private async Task AddPickedAsync()
    {
        if (busy) return;
        busy = true;
        UpdateButtons();
        try
        {
            var picked = Picked();
            var duplicate = picked.Where(r => r.SavedLink == null && r.AllowedAsNew && r.Item.Status != TermReviewStatus.NewMisheard && (r.Text.Text ?? "").Trim().Length > 0)
                .GroupBy(r => (GlossaryScopeUi.Project(r.Scope), (r.Text.Text ?? "").Trim().ToUpperInvariant()))
                .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();
            var refused = 0;
            foreach (var row in picked)
            {
                if (duplicate.Contains(row)) { SetStatus(row, L.T("本次所选在同一词库内有重名，请改名或取消勾选。")); continue; }
                if (!row.AllowedAsNew && row.SavedLink == null && row.Item.Status is TermReviewStatus.Similar or TermReviewStatus.Conflict)
                {
                    SetStatus(row, L.T("相似或冲突的词条不会自动加入。请选择只关联、编辑已有词条，或勾选「仍然另建新词」。"));
                    continue;
                }
                if (await SaveRowAsync(row) == ReviewSaveStatus.NeedsConfirmation) refused++;
            }
            if (picked.Count == 1 && picked[0].Item.Manual && picked[0].Done) { Close(); return; }
            summary.IsVisible = true;
            summary.Text = refused > 0
                ? L.F("已保存 {0} 项；另有 {1} 项发生变化，已重新核对。", SavedCount, refused)
                : L.F("已保存 {0} 项，所选仍待处理 {1} 项", SavedCount, Picked().Count);
        }
        finally
        {
            busy = false;
            UpdateButtons();
        }
    }

    internal static (GlossaryContext Context, NoteTerm Term)? LoadSource(MacAppModel model, TermReviewItem item, ReviewSource source)
    {
        if (model.Store.Get(source.Key.Session) is not { } session ||
            !model.Store.TryGroupOf(session.Id, out var group)) return null;
        var context = new GlossaryContext(model.TemplateFor(session).Id, group);
        if (item.Manual) return (context, new() { Name = item.Candidate.Name, Heard = [.. source.Heard] });
        var term = GlossaryReview.ReviewTerms(session.Notes).FirstOrDefault(t => Glossary.SameText(t.Name, source.Key.Name));
        return term == null ? null : (context, term);
    }

    private async Task<ReviewSaveStatus> SaveRowAsync(Row row)
    {
        var item = row.Item;
        if (row.SavedLink is { } pending)
            return HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, item,
                new(ReviewAction.LinkOnly, Target: pending, Observed: row.SavedObserved), "", [], load: source => LoadSource(model, item, source), retryLink: true));
        if (item.Status == TermReviewStatus.NewMisheard && item.Target is { } target && row.Observed is { } original)
            return await ConfirmAppendAsync(row, target, original, item.Additions);
        if (row.Scope.SelectedItem == null)
        {
            SetStatus(row, GlossaryScopeUi.Error(GlossaryWriteResult.InvalidProject));
            return ReviewSaveStatus.InvalidProject;
        }
        return HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, item,
            new(ReviewAction.Create, GlossaryScopeUi.Project(row.Scope)), row.Text.Text ?? "", GlossaryTerm.ParseList(row.Heard.Text ?? ""),
            row.Note.Text ?? "", source => LoadSource(model, item, source)));
    }

    private ReviewSaveStatus HandleResult(Row row, ReviewSaveResult result)
    {
        switch (result.Status)
        {
            case ReviewSaveStatus.NeedsConfirmation:
                var index = list.Children.IndexOf(row.Card);
                list.Children.Remove(row.Card);
                rows.Remove(row);
                var refreshed = result.Refreshed ?? [];
                foreach (var fresh in refreshed)
                {
                    AddRow(fresh, single: false, select: false);
                    var replacement = list.Children[^1];
                    list.Children.RemoveAt(list.Children.Count - 1);
                    list.Children.Insert(index++, replacement);
                    if (fresh.Status != TermReviewStatus.Known) SetStatus(rows[^1], L.T("会议或词库有变化，请确认更新后的候选。"));
                }
                if (refreshed.Count == 0) list.Children.Insert(index, Helper(L.T("原会议或术语已不存在。")));
                summary.Text = L.T("会议或词库有变化，请确认更新后的候选。");
                summary.IsVisible = true;
                UpdateButtons();
                return result.Status;
            case ReviewSaveStatus.Saved:
            case ReviewSaveStatus.Linked:
                return Complete(row, new(result.Project, result.TermId!), result.Status);
            case ReviewSaveStatus.TermSavedLinkFailed:
                row.SavedLink = new(result.Project, result.TermId!);
                row.SavedObserved = model.Glossary.Original(result.Project, result.TermId!);
                LockFields(row);
                row.Pick.IsChecked = false;
                SetStatus(row, L.F("已写入{0}，但候选状态未保存；再次勾选并保存只会补记关联。",
                    GlossaryScopeUi.ScopeName(model.Store, result.Project)));
                return result.Status;
            default:
                SetStatus(row, result.Status switch
                {
                    ReviewSaveStatus.Conflict => L.T("已有同名词条或写法冲突。"),
                    ReviewSaveStatus.Empty => GlossaryScopeUi.Error(GlossaryWriteResult.Empty),
                    ReviewSaveStatus.InvalidProject => GlossaryScopeUi.Error(GlossaryWriteResult.InvalidProject),
                    _ => GlossaryScopeUi.Error(GlossaryWriteResult.Failed),
                });
                return result.Status;
        }
    }

    private ReviewSaveStatus Complete(Row row, CandidateTermLink link, ReviewSaveStatus status)
    {
        var saved = model.Glossary.TermsIn(link.Project).FirstOrDefault(t => t.Id == link.TermId);
        if (saved == null)
        {
            // Gone again (another save, a sync, a deleted group): nothing to point the candidate at.
            SetStatus(row, L.T("词条已不在目标词库，请重新确认保存范围。"));
            row.SavedLink = null;
            row.Pick.IsChecked = true;
            return ReviewSaveStatus.Conflict;
        }
        SavedCount++;
        close.Content = L.T("关闭");
        LastSavedText = saved.Text;
        Finish(row, link, saved);
        if (status == ReviewSaveStatus.Linked && row.SavedLink == null)
            SetStatus(row, L.T("已关联到已有词条，词库没有改动。"));
        return status;
    }

    private static void LockFields(Row row)
    {
        row.Text.IsReadOnly = row.Heard.IsReadOnly = row.Note.IsReadOnly = true;
        row.Scope.IsEnabled = false;
        row.Pick.IsChecked = false;
    }

    private void Finish(Row row, CandidateTermLink link, GlossaryTerm term)
    {
        row.Done = true;
        row.Description.IsVisible = false;
        row.SimilarHost.Children.Clear();
        row.TargetHost.Children.Clear();
        row.Pick.IsChecked = false;
        row.Pick.IsEnabled = false;
        row.Text.Text = term.Text;
        row.Heard.Text = string.Join("，", term.Misheard);
        row.Note.Text = term.Note;
        if (link.Project != row.Item.Candidate.Project) GlossaryScopeUi.Fill(row.Scope, model.Store, link.Project, allProjects: false);
        LockFields(row);
        SetStatus(row, L.F("已保存到{0}", GlossaryScopeUi.ScopeName(model.Store, link.Project)));
        ShowEditor(row, link);
    }

    private void ShowEditor(Row row, CandidateTermLink link)
    {
        var index = row.Fields.Children.IndexOf(row.Status) + 1;
        if (index < row.Fields.Children.Count) row.Fields.Children.RemoveAt(index);
        row.Fields.Children.Insert(index, EditorButton(row.Item, link));
    }

    private Button EditorButton(TermReviewItem c, CandidateTermLink link)
    {
        var edit = Btn(L.T("编辑词条…"), "ghost");
        edit.HorizontalAlignment = HorizontalAlignment.Left;
        edit.Margin = new Thickness(-4, 4, 0, 0);
        edit.Click += async (_, _) => await new GlossaryWindow(model, project: link.Project, termId: link.TermId,
            reviewItem: c.Status == TermReviewStatus.Known ? c : null).ShowDialog(this);
        return edit;
    }

    private void Ignore()
    {
        if (busy) return;
        summary.IsVisible = true;
        var picked = Picked().Where(r => r.SavedLink == null).ToList();
        if (picked.Count == 0) return;
        if (!model.GlossaryReview.Dismiss(picked.Select(r => r.Item)))
        {
            summary.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Failed);
            return;
        }
        foreach (var row in picked)
        {
            rows.Remove(row);
            list.Children.Remove(row.Card);
        }
        summary.Text = L.F("已忽略 {0} 项；出现新的误听写法时会再提示。", picked.Count);
        UpdateButtons();
    }
}
