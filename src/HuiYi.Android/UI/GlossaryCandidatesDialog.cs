using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using HuiYi.App.Core;
using HuiYi.Localization;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Candidate review dialog mirroring desktop GlossaryCandidatesWindow:
/// handles New, NewMisheard, Similar, Conflict, and Known items with pre-save recheck,
/// global-impact notices, append/link-only actions, retry on link failure, and dismiss.
internal sealed class GlossaryCandidatesDialog
{
    private readonly Context ctx;
    private readonly AndroidAppModel model;
    private readonly bool fromLibrary;
    private readonly float dp;
    private readonly Action<int, string?>? onClosed;
    private readonly LinearLayout list;
    private readonly TextView emptyView;
    private readonly TextView summaryView;
    private readonly Button addButton;
    private readonly Button closeButton;
    private readonly Button? ignoreButton;
    private readonly AlertDialog dialog;
    private readonly List<Row> rows = [];
    private AlertDialog? subDialog;

    public int SavedCount { get; private set; }
    public string? LastSavedText { get; private set; }

    private sealed class Row
    {
        public TermReviewItem Item { get; }
        public View Card { get; }
        public CheckBox Pick { get; }
        public EditText Text { get; }
        public EditText Heard { get; }
        public EditText Note { get; }
        public Spinner ScopeSpinner { get; }
        public List<(string? Id, string Label)> ScopeOptions { get; set; } = [];
        public TextView Status { get; }
        public TextView Description { get; }
        public LinearLayout TargetHost { get; }
        public LinearLayout SimilarHost { get; }
        public LinearLayout FieldsHost { get; }
        public CandidateTermLink? SavedLink { get; set; }
        public GlossaryTerm? SavedObserved { get; set; }
        public bool Done { get; set; }
        public bool AllowedAsNew { get; set; }
        public GlossaryTerm? Observed { get; set; }

        public Row(TermReviewItem item, View card, CheckBox pick, EditText text, EditText heard, EditText note,
            Spinner scopeSpinner, TextView status, LinearLayout targetHost, LinearLayout similarHost,
            TextView description, LinearLayout fieldsHost)
        {
            Item = item;
            Card = card;
            Pick = pick;
            Text = text;
            Heard = heard;
            Note = note;
            ScopeSpinner = scopeSpinner;
            Status = status;
            TargetHost = targetHost;
            SimilarHost = similarHost;
            Description = description;
            FieldsHost = fieldsHost;
        }

        public string? SelectedProject()
        {
            var pos = ScopeSpinner.SelectedItemPosition;
            return pos >= 0 && pos < ScopeOptions.Count ? ScopeOptions[pos].Id : null;
        }

        public bool HasValidScopeSelection()
        {
            var pos = ScopeSpinner.SelectedItemPosition;
            return pos >= 0 && pos < ScopeOptions.Count;
        }
    }

    public static AlertDialog ShowForLibrary(Context ctx, AndroidAppModel model, Action<int, string?>? onClosed = null)
    {
        var items = model.GlossaryReview.Collect(model.Store.All, s => model.GlossaryFor(s.Id),
            model.Glossary, new GlossaryDismissed().Names, includeComparisons: true);
        return new GlossaryCandidatesDialog(ctx, model, items, fromLibrary: true, meetingId: null, onClosed).dialog;
    }

    public static AlertDialog Show(Context ctx, AndroidAppModel model, IReadOnlyList<TermReviewItem> candidates,
        string? meetingId = null, Action<int, string?>? onClosed = null) =>
        new GlossaryCandidatesDialog(ctx, model, candidates, fromLibrary: false, meetingId, onClosed).dialog;

    private GlossaryCandidatesDialog(Context ctx, AndroidAppModel model, IReadOnlyList<TermReviewItem> candidates,
        bool fromLibrary, string? meetingId, Action<int, string?>? onClosed)
    {
        this.ctx = ctx;
        this.model = model;
        this.fromLibrary = fromLibrary;
        this.onClosed = onClosed;
        dp = ctx.Resources!.DisplayMetrics!.Density;

        var titleKey = fromLibrary
            ? "从会议里找词"
            : meetingId != null && candidates.Any(c => c.Manual) ? "加入词库" : "整理术语";

        var root = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(16), Dp(8), Dp(16), Dp(4));

        var subtitle = new TextView(ctx)
        {
            Text = L.T(fromLibrary
                ? "从过往纪要挑选要收录的词。相似词默认不选中，原纪要不变。"
                : "确认要收录的词和要补充的误听写法。相似词默认不选中，原纪要不变。"),
            TextSize = 12.5f,
        };
        subtitle.SetTextColor(new Color(AppColors.Muted(ctx)));
        subtitle.SetLineSpacing(0f, 1.3f);
        subtitle.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(10),
        };
        root.AddView(subtitle);

        var scroll = new ScrollView(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, 0, 1f),
        };
        list = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        scroll.AddView(list);
        root.AddView(scroll);

        emptyView = new TextView(ctx)
        {
            Text = L.T("没有新的候选词"),
            TextSize = 13.5f,
            Visibility = ViewStates.Gone,
        };
        emptyView.SetTextColor(new Color(AppColors.Muted(ctx)));
        emptyView.SetPadding(Dp(4), Dp(16), Dp(4), Dp(16));
        list.AddView(emptyView);

        summaryView = new TextView(ctx)
        {
            TextSize = 12.5f,
            Visibility = ViewStates.Gone,
        };
        summaryView.SetTextColor(new Color(AppColors.Muted(ctx)));
        summaryView.SetPadding(0, Dp(8), 0, Dp(4));
        root.AddView(summaryView);

        var builder = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T(titleKey))!
            .SetView(root)!
            .SetPositiveButton(L.F("加入所选（{0}）", 0), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!;
        if (fromLibrary)
            builder.SetNeutralButton(L.T("忽略所选"), (_, _) => { });

        dialog = builder.Create()!;
        dialog.DismissEvent += (_, _) =>
        {
            subDialog?.Dismiss();
            subDialog = null;
            this.onClosed?.Invoke(SavedCount, LastSavedText);
        };
        dialog.Show();

        addButton = dialog.GetButton((int)DialogButtonType.Positive)!;
        closeButton = dialog.GetButton((int)DialogButtonType.Negative)!;
        ignoreButton = fromLibrary ? dialog.GetButton((int)DialogButtonType.Neutral) : null;

        // Prevent positive/neutral buttons from auto-dismissing the dialog so inline errors and retries stay visible.
        addButton.Click += (_, _) => AddPicked();
        if (ignoreButton != null) ignoreButton.Click += (_, _) => Ignore();

        foreach (var candidate in candidates) AddRow(candidate, candidates.Count == 1);
        UpdateButtons();
    }

    private int Dp(float v) => (int)Math.Round(v * dp);

    private void AddRow(TermReviewItem c, bool single, bool select = true, int insertAt = -1)
    {
        if (c.Status == TermReviewStatus.Known)
        {
            AddKnownRow(c, insertAt);
            return;
        }

        var card = MakeCard(muted: false);
        var fields = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        fields.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        card.AddView(fields);

        if (insertAt >= 0 && insertAt <= list.ChildCount) list.AddView(card, insertAt);
        else list.AddView(card);

        var pick = new CheckBox(ctx)
        {
            Text = c.Candidate.Name,
            TextSize = 14.5f,
            Checked = select && (c.Status == TermReviewStatus.NewMisheard ||
                (c.Status == TermReviewStatus.New && (single || c.Candidate.Heard.Count > 0))),
        };
        pick.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        pick.SetTextColor(new Color(AppColors.Ink(ctx)));
        fields.AddView(pick);

        var description = MakeHelper(StatusLine(c));
        fields.AddView(description);

        var targetHost = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        fields.AddView(targetHost);

        var similarHost = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        fields.AddView(similarHost);

        var scopeOptions = BuildScopeOptions(c.Project, c.Candidate.Project);
        var scopeSpinner = new Spinner(ctx, SpinnerMode.Dropdown)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, Dp(40)),
        };
        BindScopeSpinner(scopeSpinner, scopeOptions, c.Project);

        if (c.Status != TermReviewStatus.NewMisheard)
        {
            fields.AddView(MakeFieldLabel(L.T("保存到")));
            var scopeWrap = new FrameLayout(ctx);
            var bg = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(ctx), 8 * dp);
            bg.SetStroke(Math.Max(1, Dp(1)), new Color(AppColors.Line(ctx)));
            scopeWrap.Background = bg;
            scopeWrap.SetPadding(Dp(8), 0, Dp(8), 0);
            scopeWrap.AddView(scopeSpinner);
            fields.AddView(scopeWrap);
            scopeSpinner.Enabled = c.Candidate.Project != null;
        }

        var textInput = MakeEditText(c.TargetTerm?.Text ?? c.Candidate.Name, singleLine: true);
        var heardInput = MakeEditText(string.Join("，", c.Additions), singleLine: true);
        var noteInput = MakeEditText(c.Candidate.Note, singleLine: false);

        if (c.Status != TermReviewStatus.NewMisheard)
        {
            fields.AddView(MakeFieldLabel(L.T("正确写法")));
            fields.AddView(textInput);
            fields.AddView(MakeFieldLabel(L.T("常被听成")));
            fields.AddView(heardInput);
            fields.AddView(MakeFieldLabel(L.T("说明")));
            fields.AddView(noteInput);
        }

        var status = MakeHelper("");
        status.Visibility = ViewStates.Gone;
        status.SetTextColor(new Color(AppColors.Warn(ctx)));
        fields.AddView(status);

        var row = new Row(c, card, pick, textInput, heardInput, noteInput, scopeSpinner, status,
            targetHost, similarHost, description, fields)
        {
            ScopeOptions = scopeOptions,
            AllowedAsNew = c.Status is TermReviewStatus.New or TermReviewStatus.NewMisheard,
            Observed = c.TargetTerm,
        };
        rows.Add(row);

        pick.CheckedChange += (_, _) => UpdateButtons();
        RenderTarget(row);
        RenderSimilar(row);
        scopeSpinner.ItemSelected += (_, _) => RenderTarget(row);
    }

    private void AddKnownRow(TermReviewItem c, int insertAt)
    {
        var card = MakeCard(muted: true);
        var fields = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        fields.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        card.AddView(fields);

        if (insertAt >= 0 && insertAt <= list.ChildCount) list.AddView(card, insertAt);
        else list.AddView(card);

        var title = new TextView(ctx)
        {
            Text = c.Candidate.Name,
            TextSize = 13.5f,
        };
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        title.SetTextColor(new Color(AppColors.Ink(ctx)));
        fields.AddView(title);

        fields.AddView(MakeHelper(L.F("已收录到{0}", GlossaryScopeUi.ScopeName(model.Store, c.Project))));

        var dummyRow = new Row(c, card, new CheckBox(ctx), new EditText(ctx), new EditText(ctx), new EditText(ctx),
            new Spinner(ctx), MakeHelper(""), new LinearLayout(ctx), new LinearLayout(ctx), MakeHelper(""), fields)
        {
            Done = true,
            AllowedAsNew = false,
        };
        rows.Add(dummyRow);

        if (c.Target is not { } link) return;
        if (c.Manual && c.TargetTerm is { } observed)
        {
            var useBtn = MakeActionButton(L.T("使用已有词条"));
            useBtn.Click += (_, _) =>
            {
                var result = GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, c,
                    new(ReviewAction.LinkOnly, Target: link, Observed: observed), "", [],
                    load: source => LoadSource(model, c, source));
                if (result.Status == ReviewSaveStatus.Linked)
                {
                    SavedCount++;
                    LastSavedText = observed.Text;
                    dialog.Dismiss();
                }
                else
                {
                    useBtn.Enabled = false;
                    fields.AddView(MakeHelper(L.T("会议或词库有变化，请关闭词条并重新打开审阅。")));
                }
            };
            fields.AddView(useBtn);
        }
        else
        {
            fields.AddView(MakeEditorButton(link));
        }
    }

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
        row.TargetHost.RemoveAllViews();
        var c = row.Item;
        if (c.TargetTerm is { } target)
        {
            var scope = GlossaryScopeUi.ScopeName(model.Store, c.Target?.Project);
            row.TargetHost.AddView(MakeHelper(L.F("目标词条：{0}（{1}）", target.Text, scope)));
        }
        if (c.Status == TermReviewStatus.NewMisheard && c.Additions.Count > 0)
            row.TargetHost.AddView(MakeHelper(L.F("本次补充：{0}", string.Join("、", c.Additions))));
        if (c.Status is TermReviewStatus.New or TermReviewStatus.NewMisheard or TermReviewStatus.Similar &&
            (c.Target != null ? c.GlobalImpact : row.HasValidScopeSelection() && row.SelectedProject() == null))
        {
            var warn = MakeHelper(L.T("这个改动会影响全局词条：适用的会议会用到，原纪要不变。"));
            warn.SetTextColor(new Color(AppColors.Warn(ctx)));
            row.TargetHost.AddView(warn);
        }
    }

    private void RenderSimilar(Row row)
    {
        row.SimilarHost.RemoveAllViews();
        var c = row.Item;
        if (c.Similar.Count == 0) return;

        var header = new TextView(ctx)
        {
            Text = L.T("相似词条"),
            TextSize = 12f,
        };
        header.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        header.SetTextColor(new Color(AppColors.Muted(ctx)));
        header.SetPadding(0, Dp(8), 0, Dp(4));
        row.SimilarHost.AddView(header);

        foreach (var similar in c.Similar)
        {
            var captured = similar;
            var itemCol = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
            itemCol.SetPadding(0, 0, 0, Dp(6));

            var label = new TextView(ctx)
            {
                Text = L.F("{0}（{1}）", captured.Text,
                    GlossaryScopeUi.ScopeName(model.Store, captured.Project) + " · " + Reason(captured.Why)),
                TextSize = 12f,
            };
            label.SetTextColor(new Color(AppColors.Muted(ctx)));
            itemCol.AddView(label);

            var btnRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
            btnRow.SetPadding(0, Dp(4), 0, 0);

            var openBtn = MakeActionButton(L.T("编辑词条…"));
            openBtn.Click += (_, _) => OpenGlossaryTerm(captured.Link);
            btnRow.AddView(openBtn);

            if (c.Status == TermReviewStatus.Similar)
            {
                var appendBtn = MakeActionButton(L.T("补充误听写法？"));
                if (appendBtn.LayoutParameters is ViewGroup.MarginLayoutParams lpA) lpA.LeftMargin = Dp(6);
                appendBtn.Click += (_, _) => AppendSimilar(row, captured);
                btnRow.AddView(appendBtn);

                var linkBtn = MakeActionButton(L.T("只关联"));
                if (linkBtn.LayoutParameters is ViewGroup.MarginLayoutParams lpL) lpL.LeftMargin = Dp(6);
                linkBtn.Click += (_, _) => LinkOnly(row, captured.Link, captured.Text);
                btnRow.AddView(linkBtn);
            }

            itemCol.AddView(btnRow);
            row.SimilarHost.AddView(itemCol);
        }

        var addNew = new CheckBox(ctx)
        {
            Text = L.T("仍然另建新词"),
            TextSize = 12.5f,
        };
        addNew.SetTextColor(new Color(AppColors.Ink(ctx)));
        addNew.CheckedChange += (_, args) =>
        {
            row.AllowedAsNew = args.IsChecked;
            row.Pick.Checked = args.IsChecked;
            if (args.IsChecked) row.Status.Visibility = ViewStates.Gone;
            UpdateButtons();
        };
        row.SimilarHost.AddView(addNew);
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

    private void OpenGlossaryTerm(CandidateTermLink link) =>
        ctx.StartActivity(GlossaryActivity.CreateIntent(ctx, link.Project, link.TermId));

    private void LinkOnly(Row row, CandidateTermLink link, string observedText)
    {
        var observed = model.Glossary.Original(link.Project, link.TermId);
        if (observed == null || !Glossary.SameText(observed.Text, observedText))
        {
            SetStatus(row, GlossaryScopeUi.Error(GlossaryWriteResult.Conflict));
            return;
        }
        var result = GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, row.Item,
            new(ReviewAction.LinkOnly, Target: link, Observed: observed), "", [],
            load: source => LoadSource(model, row.Item, source));
        HandleResult(row, result);
        UpdateButtons();
    }

    private void AppendSimilar(Row row, SimilarTerm similar)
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
        PromptConfirmAppend(row, similar.Link, original, aliases, onDone: UpdateButtons);
    }

    private void PromptConfirmAppend(Row row, CandidateTermLink link, GlossaryTerm original, IReadOnlyList<string> aliases, Action? onDone = null)
    {
        if (aliases.Count == 0)
        {
            SetStatus(row, L.T("没有新的候选词"));
            onDone?.Invoke();
            return;
        }
        var message = L.F("目标词条：{0}（{1}）", original.Text, GlossaryScopeUi.ScopeName(model.Store, link.Project))
            + "\n" + L.F("本次补充：{0}", string.Join("、", aliases));
        if (link.Project == null) message += "\n" + L.T("这个改动会影响全局词条：适用的会议会用到，原纪要不变。");

        subDialog?.Dismiss();
        subDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("补充误听写法？"))!
            .SetMessage(message)!
            .SetPositiveButton(L.T("确认保存"), (_, _) =>
            {
                var status = HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, row.Item,
                    new(ReviewAction.Append, Target: link, Observed: original), original.Text, aliases,
                    load: source => LoadSource(model, row.Item, source)));
                if (row.Item.Manual && row.Done) { dialog.Dismiss(); return; }
                if (status == ReviewSaveStatus.Saved)
                    UpdateSummary(refused: 0);
                onDone?.Invoke();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => onDone?.Invoke())!
            .Show();
    }

    private void SetStatus(Row row, string text, bool ok = false)
    {
        row.Status.Text = text;
        row.Status.SetTextColor(new Color(ok ? AppColors.OnAir(ctx) : AppColors.Warn(ctx)));
        row.Status.Visibility = ViewStates.Visible;
    }

    private List<Row> Picked() => rows.Where(r => !r.Done && r.Pick.Checked).ToList();

    private void UpdateButtons()
    {
        var n = Picked().Count;
        addButton.Text = L.F("加入所选（{0}）", n);
        addButton.Enabled = n > 0;
        emptyView.Visibility = rows.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        if (ignoreButton != null) ignoreButton.Enabled = n > 0;
    }

    private void UpdateSummary(int refused)
    {
        summaryView.Visibility = ViewStates.Visible;
        summaryView.Text = refused > 0
            ? L.F("已保存 {0} 项；另有 {1} 项发生变化，已重新核对。", SavedCount, refused)
            : L.F("已保存 {0} 项，所选仍待处理 {1} 项", SavedCount, Picked().Count);
    }

    private void AddPicked()
    {
        var picked = Picked();
        var duplicate = picked
            .Where(r => r.SavedLink == null && r.AllowedAsNew && r.Item.Status != TermReviewStatus.NewMisheard
                && (r.Text.Text?.Trim().Length ?? 0) > 0)
            .GroupBy(r => (r.SelectedProject(), (r.Text.Text ?? "").Trim().ToUpperInvariant()))
            .Where(g => g.Count() > 1).SelectMany(g => g).ToHashSet();

        var refused = 0;
        var pendingAppends = new Queue<(Row Row, CandidateTermLink Target, GlossaryTerm Original, IReadOnlyList<string> Additions)>();

        foreach (var row in picked)
        {
            if (duplicate.Contains(row))
            {
                SetStatus(row, L.T("本次所选在同一词库内有重名，请改名或取消勾选。"));
                continue;
            }
            if (!row.AllowedAsNew && row.SavedLink == null && row.Item.Status is TermReviewStatus.Similar or TermReviewStatus.Conflict)
            {
                SetStatus(row, L.T("相似或冲突的词条不会自动加入。请选择只关联、编辑已有词条，或勾选「仍然另建新词」。"));
                continue;
            }
            if (row.SavedLink == null && row.Item.Status == TermReviewStatus.NewMisheard
                && row.Item.Target is { } target && row.Observed is { } original)
            {
                pendingAppends.Enqueue((row, target, original, row.Item.Additions));
                continue;
            }
            if (SaveRowSync(row) == ReviewSaveStatus.NeedsConfirmation) refused++;
        }

        if (pendingAppends.Count == 0 && picked.Count == 1 && picked[0].Item.Manual && picked[0].Done)
        {
            dialog.Dismiss();
            return;
        }

        void ProcessNextAppend()
        {
            if (pendingAppends.Count == 0)
            {
                if (picked.Count == 1 && picked[0].Item.Manual && picked[0].Done) { dialog.Dismiss(); return; }
                UpdateSummary(refused);
                UpdateButtons();
                return;
            }
            var (row, target, original, additions) = pendingAppends.Dequeue();
            PromptConfirmAppend(row, target, original, additions, ProcessNextAppend);
        }

        if (pendingAppends.Count > 0) ProcessNextAppend();
        else
        {
            UpdateSummary(refused);
            UpdateButtons();
        }
    }

    internal static (GlossaryContext Context, NoteTerm Term)? LoadSource(AndroidAppModel model, TermReviewItem item, ReviewSource source)
    {
        if (model.Store.Get(source.Key.Session) is not { } session ||
            !model.Store.TryGroupOf(session.Id, out var group)) return null;
        var context = new GlossaryContext(model.TemplateFor(session).Id, group);
        if (item.Manual) return (context, new() { Name = item.Candidate.Name, Heard = [.. source.Heard] });
        var term = GlossaryReview.ReviewTerms(session.Notes).FirstOrDefault(t => Glossary.SameText(t.Name, source.Key.Name));
        return term == null ? null : (context, term);
    }

    private ReviewSaveStatus SaveRowSync(Row row)
    {
        var item = row.Item;
        if (row.SavedLink is { } pending)
        {
            return HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, item,
                new(ReviewAction.LinkOnly, Target: pending, Observed: row.SavedObserved), "", [],
                load: source => LoadSource(model, item, source), retryLink: true));
        }
        if (!row.HasValidScopeSelection())
        {
            SetStatus(row, GlossaryScopeUi.Error(GlossaryWriteResult.InvalidProject));
            return ReviewSaveStatus.InvalidProject;
        }
        return HandleResult(row, GlossaryReviewSave.Apply(model.Glossary, model.GlossaryReview, item,
            new(ReviewAction.Create, row.SelectedProject()), row.Text.Text ?? "", GlossaryTerm.ParseList(row.Heard.Text ?? ""),
            row.Note.Text ?? "", source => LoadSource(model, item, source)));
    }

    private ReviewSaveStatus HandleResult(Row row, ReviewSaveResult result)
    {
        switch (result.Status)
        {
            case ReviewSaveStatus.NeedsConfirmation:
                var index = list.IndexOfChild(row.Card);
                list.RemoveView(row.Card);
                rows.Remove(row);
                var refreshed = result.Refreshed ?? [];
                foreach (var fresh in refreshed)
                {
                    AddRow(fresh, single: false, select: false, insertAt: index >= 0 ? index++ : -1);
                    if (fresh.Status != TermReviewStatus.Known)
                        SetStatus(rows[^1], L.T("会议或词库有变化，请确认更新后的候选。"));
                }
                if (refreshed.Count == 0 && index >= 0)
                    list.AddView(MakeHelper(L.T("原会议或术语已不存在。")), index);
                summaryView.Text = L.T("会议或词库有变化，请确认更新后的候选。");
                summaryView.Visibility = ViewStates.Visible;
                UpdateButtons();
                return result.Status;

            case ReviewSaveStatus.Saved:
            case ReviewSaveStatus.Linked:
                return Complete(row, new(result.Project, result.TermId!), result.Status);

            case ReviewSaveStatus.TermSavedLinkFailed:
                row.SavedLink = new(result.Project, result.TermId!);
                row.SavedObserved = model.Glossary.Original(result.Project, result.TermId!);
                LockFields(row);
                row.Pick.Checked = false;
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
            SetStatus(row, L.T("词条已不在目标词库，请重新确认保存范围。"));
            row.SavedLink = null;
            row.Pick.Checked = true;
            return ReviewSaveStatus.Conflict;
        }
        SavedCount++;
        closeButton.Text = L.T("关闭");
        LastSavedText = saved.Text;
        FinishRow(row, link, saved);
        if (status == ReviewSaveStatus.Linked && row.SavedLink == null)
            SetStatus(row, L.T("已关联到已有词条，词库没有改动。"), ok: true);
        return status;
    }

    private static void LockFields(Row row)
    {
        row.Text.Enabled = false;
        row.Heard.Enabled = false;
        row.Note.Enabled = false;
        row.ScopeSpinner.Enabled = false;
        row.Pick.Checked = false;
    }

    private void FinishRow(Row row, CandidateTermLink link, GlossaryTerm term)
    {
        row.Done = true;
        row.Description.Visibility = ViewStates.Gone;
        row.SimilarHost.RemoveAllViews();
        row.TargetHost.RemoveAllViews();
        row.Pick.Checked = false;
        row.Pick.Enabled = false;
        row.Text.Text = term.Text;
        row.Heard.Text = string.Join("，", term.Misheard);
        row.Note.Text = term.Note;
        if (link.Project != row.Item.Candidate.Project)
        {
            row.ScopeOptions = BuildScopeOptions(link.Project, link.Project);
            BindScopeSpinner(row.ScopeSpinner, row.ScopeOptions, link.Project);
        }
        LockFields(row);
        SetStatus(row, L.F("已保存到{0}", GlossaryScopeUi.ScopeName(model.Store, link.Project)), ok: true);
        row.FieldsHost.AddView(MakeEditorButton(link));
    }

    private void Ignore()
    {
        summaryView.Visibility = ViewStates.Visible;
        var picked = Picked().Where(r => r.SavedLink == null).ToList();
        if (picked.Count == 0) return;
        if (!model.GlossaryReview.Dismiss(picked.Select(r => r.Item)))
        {
            summaryView.Text = GlossaryScopeUi.Error(GlossaryWriteResult.Failed);
            return;
        }
        foreach (var row in picked)
        {
            rows.Remove(row);
            list.RemoveView(row.Card);
        }
        summaryView.Text = L.F("已忽略 {0} 项；出现新的误听写法时会再提示。", picked.Count);
        UpdateButtons();
    }

    private List<(string? Id, string Label)> BuildScopeOptions(string? selectedProject, string? candidateProject)
    {
        var opts = new List<(string? Id, string Label)> { (null, L.T("全局词库")) };
        var projectId = candidateProject ?? selectedProject;
        if (projectId != null && model.Store.Groups.FirstOrDefault(g => g.Id == projectId) is { } group)
            opts.Add((group.Id, L.F("项目：{0}", group.Name)));
        return opts;
    }

    private void BindScopeSpinner(Spinner spinner, List<(string? Id, string Label)> options, string? selectedProject)
    {
        var adapter = new ArrayAdapter<string>(ctx, Android.Resource.Layout.SimpleSpinnerItem,
            options.Select(o => o.Label).ToList());
        adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spinner.Adapter = adapter;
        var idx = options.FindIndex(o => o.Id == selectedProject);
        spinner.SetSelection(Math.Max(0, idx), false);
    }

    private MaterialCardView MakeCard(bool muted)
    {
        var card = new MaterialCardView(ctx)
        {
            Radius = 12f * dp,
            CardElevation = 0f,
            StrokeWidth = Math.Max(1, Dp(1)),
            StrokeColor = AppColors.Line(ctx),
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Dp(10),
            },
        };
        card.SetCardBackgroundColor(muted ? AppColors.Ground(ctx) : AppColors.Surface(ctx));
        return card;
    }

    private TextView MakeHelper(string text)
    {
        var tv = new TextView(ctx)
        {
            Text = text,
            TextSize = 12f,
        };
        tv.SetTextColor(new Color(AppColors.Muted(ctx)));
        tv.SetLineSpacing(0f, 1.3f);
        tv.SetPadding(0, Dp(2), 0, Dp(2));
        return tv;
    }

    private TextView MakeFieldLabel(string label)
    {
        var tv = new TextView(ctx)
        {
            Text = label,
            TextSize = 11.5f,
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(new Color(AppColors.Muted(ctx)));
        tv.SetPadding(0, Dp(6), 0, Dp(2));
        return tv;
    }

    private EditText MakeEditText(string value, bool singleLine)
    {
        var edit = new EditText(ctx)
        {
            Text = value,
            TextSize = 13.5f,
            InputType = singleLine ? InputTypes.ClassText : InputTypes.ClassText | InputTypes.TextFlagMultiLine,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        edit.SetSingleLine(singleLine);
        if (!singleLine) edit.SetMaxLines(3);
        edit.SetTextColor(new Color(AppColors.Ink(ctx)));
        var bg = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(ctx), 8 * dp);
        bg.SetStroke(Math.Max(1, Dp(1)), new Color(AppColors.Line(ctx)));
        edit.Background = bg;
        edit.SetPadding(Dp(10), Dp(8), Dp(10), Dp(8));
        return edit;
    }

    private MaterialButton MakeEditorButton(CandidateTermLink link)
    {
        var btn = MakeActionButton(L.T("编辑词条…"));
        btn.Click += (_, _) => OpenGlossaryTerm(link);
        return btn;
    }

    private MaterialButton MakeActionButton(string label)
    {
        var btn = new MaterialButton(ctx)
        {
            Text = label,
            TextSize = 12f,
            InsetTop = 0,
            InsetBottom = 0,
            StrokeWidth = Math.Max(1, Dp(1)),
            Elevation = 0f,
            StateListAnimator = null,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(4),
            },
        };
        btn.SetMinHeight(Dp(30));
        btn.SetMinimumHeight(Dp(30));
        btn.SetMinWidth(0);
        btn.SetMinimumWidth(0);
        btn.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
        btn.CornerRadius = Dp(8);
        btn.SetTextColor(new Color(AppColors.Primary(ctx)));
        btn.StrokeColor = ColorStateList.ValueOf(new Color(AppColors.PrimaryBorder(ctx)));
        btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.Surface(ctx)));
        return btn;
    }
}
