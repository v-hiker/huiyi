using System.Text.RegularExpressions;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Card;
using HuiYi.Localization;

namespace HuiYi.App.UI;

/// Tracks searchable TextViews inside rendered Notes cards so prev/next navigation can highlight and scroll cleanly.
internal sealed class NotesSearchSession
{
    public sealed record Match(TextView View, int Start, int Length);

    private readonly List<Match> matches = [];
    private readonly Dictionary<TextView, SpannableStringBuilder> trackedBuilders = new();
    private readonly Dictionary<TextView, List<Java.Lang.Object>> activeSpans = new();
    private int activeIndex = -1;

    public IReadOnlyList<Match> Matches => matches;

    public void Register(TextView tv, string? query)
    {
        if (string.IsNullOrEmpty(query)) return;
        var text = tv.TextFormatted?.ToString() ?? tv.Text ?? "";
        if (text.Length == 0) return;

        var added = false;
        var pos = 0;
        while ((pos = text.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            matches.Add(new Match(tv, pos, query.Length));
            added = true;
            pos += query.Length;
        }

        if (added && !trackedBuilders.ContainsKey(tv))
        {
            trackedBuilders[tv] = tv.TextFormatted is { } formatted
                ? new SpannableStringBuilder(formatted)
                : new SpannableStringBuilder(tv.Text ?? "");
            PaintView(tv);
        }
    }

    public TextView? SetActiveIndex(int index)
    {
        var previousView = activeIndex >= 0 && activeIndex < matches.Count ? matches[activeIndex].View : null;
        activeIndex = index >= 0 && index < matches.Count ? index : -1;
        var nextView = activeIndex >= 0 ? matches[activeIndex].View : null;

        if (previousView != null && !ReferenceEquals(previousView, nextView))
            PaintView(previousView);
        if (nextView != null)
            PaintView(nextView);

        return nextView;
    }

    private void PaintView(TextView tv)
    {
        if (!trackedBuilders.TryGetValue(tv, out var ssb)) return;

        if (activeSpans.TryGetValue(tv, out var oldSpans))
        {
            foreach (var span in oldSpans)
            {
                try { ssb.RemoveSpan(span); } catch { }
            }
            oldSpans.Clear();
        }
        else
        {
            oldSpans = [];
            activeSpans[tv] = oldSpans;
        }

        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            if (!ReferenceEquals(m.View, tv)) continue;
            var end = Math.Min(ssb.Length(), m.Start + m.Length);
            if (m.Start < 0 || end <= m.Start) continue;

            var isActive = i == activeIndex;
            var bg = new BackgroundColorSpan(isActive ? GlossaryTextView.SearchActiveBg : GlossaryTextView.SearchPassiveBg);
            var fg = new ForegroundColorSpan(isActive ? GlossaryTextView.SearchActiveFg : GlossaryTextView.SearchPassiveFg);
            ssb.SetSpan(bg, m.Start, end, SpanTypes.ExclusiveExclusive);
            ssb.SetSpan(fg, m.Start, end, SpanTypes.ExclusiveExclusive);
            oldSpans.Add(bg);
            oldSpans.Add(fg);
        }

        tv.TextFormatted = ssb;
    }
}

/// Renders MeetingNotes into a vertical LinearLayout, supporting both the dark live panel (#1B1E2B)
/// and light Material cards with structured todo tables and glossary learn actions for SessionDetailActivity.
internal static class LiveNotesViewBuilder
{
    private sealed class Palette(Context ctx, bool cards, float textScale = 1f)
    {
        public bool Cards { get; } = cards;
        public float Scale { get; } = (float)AppSettings.ClampReadingScale(textScale);
        public float MetaScale { get; } = ReadingScaleDialog.MetaScale((float)AppSettings.ClampReadingScale(textScale));
        public float Sp(float baseSp) => baseSp * Scale;
        public float MetaSp(float baseSp) => baseSp * MetaScale;
        public int Surface { get; } = cards ? AppColors.Surface(ctx) : AppColors.Night;
        public int Text { get; } = cards ? AppColors.Ink(ctx) : Color.Rgb(0xE8, 0xEA, 0xF2);
        public int Muted { get; } = cards ? AppColors.Muted(ctx) : Color.Rgb(0x8E, 0x94, 0xA8);
        public int Faint { get; } = cards ? AppColors.Faint(ctx) : Color.Rgb(0x6E, 0x74, 0x88);
        public int Rule { get; } = cards ? AppColors.Line(ctx) : Color.Rgb(0x33, 0x38, 0x4C);
        public int Soft { get; } = cards ? AppColors.PrimarySoft(ctx) : Color.Rgb(0x2A, 0x2F, 0x45);
        public int Accent { get; } = cards ? AppColors.Primary(ctx) : Color.Rgb(0x9C, 0xA5, 0xF2);
        public int ChipBack { get; } = cards ? AppColors.SurfaceRaised(ctx) : Color.Rgb(0x25, 0x29, 0x39);
        public int OverviewChipBack { get; } = cards ? AppColors.Surface(ctx) : Color.Rgb(0x25, 0x29, 0x39);
        public int OnAir { get; } = AppColors.OnAir(ctx);
        public int Warn { get; } = AppColors.Warn(ctx);
    }

    private static readonly int[] SpeakerPalette =
    [
        Color.Rgb(0x5B, 0x8D, 0xEF),
        Color.Rgb(0x2F, 0xB3, 0x8A),
        Color.Rgb(0xB0, 0x7C, 0xE8),
        Color.Rgb(0xE0, 0x9B, 0x3D),
        Color.Rgb(0x3B, 0xB4, 0xC9),
        Color.Rgb(0xE0, 0x6C, 0x9A),
    ];

    public static int SpeakerColor(int number) =>
        SpeakerPalette[Math.Max(0, number - 1) % SpeakerPalette.Length];

    public static GradientDrawable MakeRounded(int color, float radiusPx)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadius(radiusPx);
        return d;
    }

    public static GradientDrawable MakeCircle(int color)
    {
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Oval);
        d.SetColor(color);
        return d;
    }

    /// Populates the dark live-meeting notes pane.
    public static void Populate(
        Context ctx,
        LinearLayout container,
        MeetingNotes rawNotes,
        DateTime startedAtUtc,
        IReadOnlyDictionary<int, string> names,
        bool localizeHeadings,
        bool hasAiKey,
        bool liveNotesOn,
        SpeakerDisplayMode displayMode = SpeakerDisplayMode.Name,
        float textScale = 1f)
    {
        var emptyMessage = !hasAiKey
            ? L.T("在「设置 › AI 服务」里接入一个大模型，开会时就会自动整理纪要。")
            : liveNotesOn
                ? L.T("聊上几句后，AI 会在这里整理纪要，之后大约每 45 秒刷新一次。")
                : L.T("开会时不实时整理纪要，会议结束后会整理一次（可以在「设置 › AI 服务」里打开）。");

        PopulateCore(
            ctx,
            container,
            rawNotes,
            startedAtUtc,
            names,
            displayMode,
            localizeHeadings,
            cards: false,
            emptyMessage,
            termExtra: null,
            highlightQuery: null,
            textScale: textScale);
    }

    /// Populates the light Material-card meeting notes view for SessionDetailActivity.
    public static NotesSearchSession PopulateCards(
        Context ctx,
        LinearLayout container,
        MeetingNotes? rawNotes,
        DateTime startedAtUtc,
        IReadOnlyDictionary<int, string> names,
        bool localizeHeadings,
        string emptyMessage,
        Func<NoteTerm, View?>? termExtra = null,
        string? highlightQuery = null,
        SpeakerDisplayMode displayMode = SpeakerDisplayMode.Name,
        Func<View>? termAction = null,
        Func<NoteTerm, bool>? foldTerm = null,
        float textScale = 1f)
    {
        return PopulateCore(
            ctx,
            container,
            rawNotes ?? new MeetingNotes(),
            startedAtUtc,
            names,
            displayMode,
            localizeHeadings,
            cards: true,
            emptyMessage,
            termExtra,
            highlightQuery,
            termAction,
            foldTerm,
            textScale);
    }

    private static NotesSearchSession PopulateCore(
        Context ctx,
        LinearLayout container,
        MeetingNotes rawNotes,
        DateTime startedAtUtc,
        IReadOnlyDictionary<int, string> names,
        SpeakerDisplayMode displayMode,
        bool localizeHeadings,
        bool cards,
        string emptyMessage,
        Func<NoteTerm, View?>? termExtra,
        string? highlightQuery,
        Func<View>? termAction = null,
        Func<NoteTerm, bool>? foldTerm = null,
        float textScale = 1f)
    {
        container.RemoveAllViews();
        var search = new NotesSearchSession();
        var p = new Palette(ctx, cards, textScale);
        var dp = ctx.Resources!.DisplayMetrics!.Density;
        var availWidthPx = Math.Max((int)(280 * dp), ctx.Resources.DisplayMetrics.WidthPixels - (int)(32 * dp));

        if (rawNotes.IsEmpty)
        {
            var hint = new TextView(ctx)
            {
                TextSize = p.Sp(13.5f),
                Text = emptyMessage,
            };
            hint.SetTextColor(new Color(p.Muted));
            hint.SetLineSpacing(0f, 1.4f);

            if (cards)
            {
                var card = CreateCard(ctx, p, dp, bottomMarginDp: 0);
                var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
                body.SetPadding((int)(18 * dp), (int)(18 * dp), (int)(18 * dp), (int)(18 * dp));
                body.AddView(hint);
                card.AddView(body);
                container.AddView(card);
            }
            else
            {
                hint.SetPadding((int)(4 * dp), (int)(16 * dp), (int)(4 * dp), 0);
                container.AddView(hint);
            }
            return search;
        }

        var notes = SpeakerLabels.FormatNotes(rawNotes, names, displayMode, num => L.F("发言人 {0}", num));
        var localStart = startedAtUtc.ToLocalTime();

        if (notes.TemplateLayout == null || notes.Summary.Length > 0)
            AddOverview(ctx, container, notes, p, dp, availWidthPx, search, highlightQuery);

        if (notes.Topics.Count > 0)
        {
            AddSection(ctx, container, L.T("议题"), notes.Topics.Count, p, dp, search, highlightQuery, body =>
                AddTimeline(ctx, body, notes, localStart, names, p, dp, search, highlightQuery));
        }

        foreach (var part in notes.Parts().Where(part => part.Items.Count > 0))
        {
            var title = localizeHeadings && part.Owner == null ? L.T(part.Title) : part.Title;
            AddSection(ctx, container, title, part.Items.Count, p, dp, search, highlightQuery, body =>
            {
                if (cards && part.Style == "todo" && part.Owner != false && part.Due != false)
                    body.AddView(CreateTodoTable(ctx, part.Items, localStart, names, p, dp, search, highlightQuery));
                else
                    AddSectionItems(ctx, body, part, localStart, names, p, dp,
                        availWidthPx - (cards ? (int)(32 * dp) : 0), search, highlightQuery);
            });
        }

        if (notes.Terms.Count > 0)
        {
            AddSection(ctx, container, L.T("人名与术语"), notes.Terms.Count, p, dp, search, highlightQuery, body =>
            {
                if (termAction != null)
                {
                    var actionView = termAction();
                    if (actionView.LayoutParameters is ViewGroup.MarginLayoutParams lp) lp.BottomMargin = (int)(8 * dp);
                    else actionView.LayoutParameters = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                    {
                        BottomMargin = (int)(8 * dp),
                    };
                    body.AddView(actionView);
                }

                var activeTerms = new List<NoteTerm>();
                var knownTerms = new List<NoteTerm>();
                foreach (var term in NoteTerm.Ordered(notes.Terms))
                {
                    if (foldTerm?.Invoke(term) == true) knownTerms.Add(term);
                    else activeTerms.Add(term);
                }

                foreach (var term in activeTerms)
                {
                    body.AddView(CreateTermCard(ctx, term, p, dp, termExtra?.Invoke(term), search, highlightQuery));
                }

                if (knownTerms.Count > 0)
                {
                    var knownBox = new LinearLayout(ctx)
                    {
                        Orientation = Orientation.Vertical,
                        Visibility = ViewStates.Gone,
                        LayoutParameters = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                        {
                            TopMargin = (int)(6 * dp),
                        },
                    };
                    foreach (var term in knownTerms)
                    {
                        knownBox.AddView(CreateTermCard(ctx, term, p, dp, termExtra?.Invoke(term), search, highlightQuery));
                    }

                    var expanded = !string.IsNullOrEmpty(highlightQuery);
                    if (expanded) knownBox.Visibility = ViewStates.Visible;
                    var headerText = new TextView(ctx)
                    {
                        Text = (expanded ? "▾ " : "▸ ") + L.F("已收录（{0}）", knownTerms.Count),
                        TextSize = p.MetaSp(12.5f),
                        Clickable = true,
                        Focusable = true,
                        LayoutParameters = new LinearLayout.LayoutParams(
                            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                        {
                            TopMargin = (int)(4 * dp),
                        },
                    };
                    headerText.SetTextColor(new Color(p.Muted));
                    headerText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                    headerText.SetPadding((int)(4 * dp), (int)(6 * dp), (int)(4 * dp), (int)(6 * dp));
                    headerText.Click += (_, _) =>
                    {
                        expanded = !expanded;
                        knownBox.Visibility = expanded ? ViewStates.Visible : ViewStates.Gone;
                        headerText.Text = (expanded ? "▾ " : "▸ ") + L.F("已收录（{0}）", knownTerms.Count);
                    };

                    body.AddView(headerText);
                    body.AddView(knownBox);
                }
            });
        }

        return search;
    }

    private static MaterialCardView CreateCard(Context ctx, Palette p, float dp, int bottomMarginDp)
    {
        var card = new MaterialCardView(ctx)
        {
            Radius = 14f * dp,
            CardElevation = 0f,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = p.Rule,
        };
        card.SetCardBackgroundColor(p.Surface);
        card.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(bottomMarginDp * dp),
        };
        return card;
    }

    private static void AddOverview(
        Context ctx,
        LinearLayout root,
        MeetingNotes notes,
        Palette p,
        float dp,
        int availWidthPx,
        NotesSearchSession search,
        string? highlightQuery)
    {
        var box = new LinearLayout(ctx)
        {
            Orientation = Orientation.Horizontal,
            ClipToOutline = true,
        };
        box.Background = MakeRounded(p.Soft, (p.Cards ? 12 : 8) * dp);
        box.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)((p.Cards ? 12 : 16) * dp),
        };

        var stripe = new View(ctx);
        stripe.SetBackgroundColor(new Color(p.Accent));
        stripe.LayoutParameters = new LinearLayout.LayoutParams((int)(3.5f * dp), ViewGroup.LayoutParams.MatchParent);
        box.AddView(stripe);

        var inner = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        inner.SetPadding((int)((p.Cards ? 14 : 12) * dp), (int)((p.Cards ? 12 : 10) * dp), (int)((p.Cards ? 14 : 12) * dp), (int)((p.Cards ? 14 : 12) * dp));
        inner.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        if (notes.Summary.Length > 0)
        {
            inner.AddView(MakeLabel(ctx, L.T("概要"), p, dp, bottomDp: 6));
            var summary = new TextView(ctx)
            {
                Text = notes.Summary,
                TextSize = p.Sp(14.5f),
            };
            summary.SetTextColor(new Color(p.Text));
            summary.SetLineSpacing(0f, 1.45f);
            search.Register(summary, highlightQuery);
            inner.AddView(summary);
        }

        var counts = new List<string>();
        if (notes.Topics.Count > 0) counts.Add(L.F("{0} 个议题", notes.Topics.Count));
        if (notes.Conclusions.Count > 0) counts.Add(L.F("{0} 项结论", notes.Conclusions.Count));
        if (notes.Todos.Count > 0) counts.Add(L.F("{0} 项待办", notes.Todos.Count));
        var dated = notes.Todos.Count(t => t.Due != null);
        if (dated > 0) counts.Add(L.F("{0} 项有截止日期", dated));

        if (counts.Count > 0)
        {
            var chips = counts.Select(c => MakeChip(ctx, c, p.Accent, p.OverviewChipBack, dp, small: false, p.MetaScale)).ToList();
            var flow = CreateFlowRows(ctx, chips, availWidthPx - (int)(36 * dp), (int)(6 * dp), (int)(6 * dp));
            if (flow.LayoutParameters is ViewGroup.MarginLayoutParams lp) lp.TopMargin = (int)(10 * dp);
            else flow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(10 * dp),
            };
            inner.AddView(flow);
        }

        box.AddView(inner);
        root.AddView(box);
    }

    private static void AddSectionItems(Context ctx, LinearLayout body, NoteSection part, DateTime localStart,
        IReadOnlyDictionary<int, string> names, Palette p, float dp, int availableWidth,
        NotesSearchSession search, string? highlightQuery)
    {
        for (var i = 0; i < part.Items.Count; i++)
        {
            var item = part.Items[i];
            body.AddView(CreateItemRow(ctx, CreateMark(ctx, part.Style, p, dp), item.Text, item.Owner, item.T,
                item.Due, localStart, names, p, dp, availableWidth, topMarginDp: i == 0 ? 0 : 8, search, highlightQuery));
        }
    }

    private static void AddTimeline(
        Context ctx,
        LinearLayout panel,
        MeetingNotes notes,
        DateTime localStart,
        IReadOnlyDictionary<int, string> names,
        Palette p,
        float dp,
        NotesSearchSession search,
        string? highlightQuery)
    {
        for (var i = 0; i < notes.Topics.Count; i++)
        {
            var topic = notes.Topics[i];
            var isLast = i == notes.Topics.Count - 1;

            var row = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
            row.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

            var rail = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
            rail.SetGravity(GravityFlags.CenterHorizontal);
            rail.LayoutParameters = new LinearLayout.LayoutParams((int)(Math.Max(56f, 56f * p.MetaScale) * dp), ViewGroup.LayoutParams.MatchParent);

            var pill = MakeChip(ctx, NotesPrompt.ClockAt(localStart, topic.Start), p.Accent, p.Soft, dp, small: true, p.MetaScale);
            rail.AddView(pill);

            if (!isLast)
            {
                var line = new View(ctx);
                line.SetBackgroundColor(new Color(p.Rule));
                line.LayoutParameters = new LinearLayout.LayoutParams((int)(1.5f * dp), 0, 1f)
                {
                    TopMargin = (int)(4 * dp),
                    BottomMargin = (int)(4 * dp),
                };
                rail.AddView(line);
            }

            row.AddView(rail);

            var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
            body.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
            {
                LeftMargin = (int)(8 * dp),
                BottomMargin = isLast ? 0 : (int)(16 * dp),
            };

            var title = new TextView(ctx)
            {
                Text = topic.Title,
                TextSize = p.Sp(15.5f),
            };
            title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            title.SetTextColor(new Color(p.Text));
            search.Register(title, highlightQuery);
            body.AddView(title);

            if (topic.Summary.Length > 0)
            {
                var summary = new TextView(ctx)
                {
                    Text = topic.Summary,
                    TextSize = p.Sp(13.5f),
                };
                summary.SetTextColor(new Color(p.Muted));
                summary.SetLineSpacing(0f, 1.35f);
                summary.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(3 * dp),
                };
                search.Register(summary, highlightQuery);
                body.AddView(summary);
            }

            for (var ptIdx = 0; ptIdx < topic.Points.Count; ptIdx++)
            {
                var pt = topic.Points[ptIdx];
                var ptTime = topic.PointTime(ptIdx);
                body.AddView(CreateItemRow(
                    ctx,
                    CreateMark(ctx, "dot", p, dp),
                    pt,
                    owner: null,
                    time: ptTime,
                    due: null,
                    localStart,
                    names: new Dictionary<int, string>(),
                    p,
                    dp,
                    availWidthPx: (int)(260 * dp),
                    topMarginDp: ptIdx == 0 ? 7 : 4,
                    search,
                    highlightQuery));
            }

            if (topic.Fishbone is { } f)
            {
                body.AddView(CreateFishboneCard(ctx, f, p, dp, search, highlightQuery));
            }

            foreach (var part in (topic.Sections ?? []).Where(s => s.Items.Count > 0))
            {
                var heading = MakeLabel(ctx, part.Title, p, dp, bottomDp: 4);
                if (heading.LayoutParameters is ViewGroup.MarginLayoutParams layout) layout.TopMargin = (int)(8 * dp);
                search.Register(heading, highlightQuery);
                body.AddView(heading);
                AddSectionItems(ctx, body, part, localStart, names, p, dp, (int)(220 * dp), search, highlightQuery);
            }

            row.AddView(body);
            panel.AddView(row);
        }
    }

    private static View CreateFishboneCard(
        Context ctx,
        Fishbone f,
        Palette p,
        float dp,
        NotesSearchSession search,
        string? highlightQuery)
    {
        var card = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        var bg = MakeRounded(p.ChipBack, 8 * dp);
        if (p.Cards) bg.SetStroke((int)Math.Max(1, dp), new Color(p.Rule));
        card.Background = bg;
        card.SetPadding((int)(12 * dp), (int)(9 * dp), (int)(12 * dp), (int)(10 * dp));
        card.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };

        var q = new TextView(ctx)
        {
            Text = L.T("原因分析 · ") + f.Question,
            TextSize = p.Sp(13.5f),
        };
        q.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        q.SetTextColor(new Color(p.Text));
        search.Register(q, highlightQuery);
        card.AddView(q);

        foreach (var b in f.Branches)
        {
            var sb = new SpannableStringBuilder();
            sb.Append(b.Label);
            sb.SetSpan(new StyleSpan(TypefaceStyle.Bold), 0, b.Label.Length, SpanTypes.ExclusiveExclusive);
            if (b.Detail.Length > 0)
            {
                var start = sb.Length();
                sb.Append("  " + b.Detail);
                sb.SetSpan(new ForegroundColorSpan(new Color(b.Support == 0 ? p.Faint : p.Muted)),
                    start, sb.Length(), SpanTypes.ExclusiveExclusive);
            }

            var line = new TextView(ctx)
            {
                TextFormatted = sb,
                TextSize = p.Sp(13f),
            };
            line.SetTextColor(new Color(b.Support == 0 ? p.Faint : p.Text));
            line.SetLineSpacing(0f, 1.3f);
            line.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(4 * dp),
            };
            search.Register(line, highlightQuery);
            card.AddView(line);
        }

        return card;
    }

    private static void AddSection(
        Context ctx,
        LinearLayout root,
        string title,
        int count,
        Palette p,
        float dp,
        NotesSearchSession search,
        string? highlightQuery,
        Action<LinearLayout> fill)
    {
        var section = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        if (p.Cards)
        {
            section.SetPadding((int)(16 * dp), (int)(14 * dp), (int)(16 * dp), (int)(16 * dp));
        }
        else
        {
            section.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = (int)(16 * dp),
            };
        }

        var header = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        header.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)((p.Cards ? 10 : 8) * dp),
        };

        var titleView = MakeLabel(ctx, title, p, dp, bottomDp: 0);
        search.Register(titleView, highlightQuery);
        header.AddView(titleView);

        var countView = new TextView(ctx)
        {
            Text = count.ToString(),
            TextSize = p.MetaSp(11.5f),
        };
        countView.SetTextColor(new Color(p.Faint));
        countView.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(6 * dp),
        };
        header.AddView(countView);
        section.AddView(header);

        fill(section);

        if (p.Cards)
        {
            var card = CreateCard(ctx, p, dp, bottomMarginDp: 12);
            card.AddView(section);
            root.AddView(card);
        }
        else
        {
            root.AddView(section);
        }
    }

    private static View CreateTodoTable(
        Context ctx,
        IReadOnlyList<NoteItem> items,
        DateTime localStart,
        IReadOnlyDictionary<int, string> names,
        Palette p,
        float dp,
        NotesSearchSession search,
        string? highlightQuery)
    {
        var table = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical,
            ClipToOutline = true,
        };
        var borderBg = MakeRounded(p.Surface, 10 * dp);
        borderBg.SetStroke((int)Math.Max(1, dp), new Color(p.Rule));
        table.Background = borderBg;
        table.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

        // Header row: 事项 | 负责人 | 截止时间
        var headerRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
        headerRow.SetBackgroundColor(new Color(p.Soft));
        headerRow.SetPadding((int)(10 * dp), (int)(8 * dp), (int)(10 * dp), (int)(8 * dp));

        TextView MakeHeaderCell(string label, float weight, int leftMarginDp)
        {
            var tv = new TextView(ctx)
            {
                Text = label,
                TextSize = p.MetaSp(11.5f),
            };
            tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            tv.SetTextColor(new Color(p.Accent));
            tv.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, weight)
            {
                LeftMargin = (int)(leftMarginDp * dp),
            };
            return tv;
        }

        headerRow.AddView(MakeHeaderCell(L.T("事项"), 2.3f, 0));
        headerRow.AddView(MakeHeaderCell(L.T("负责人"), 1.0f, 8));
        headerRow.AddView(MakeHeaderCell(L.T("截止时间"), 1.2f, 8));
        table.AddView(headerRow);

        foreach (var item in items)
        {
            var divider = new View(ctx);
            divider.SetBackgroundColor(new Color(p.Rule));
            divider.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)Math.Max(1, dp));
            table.AddView(divider);

            var row = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
            row.SetPadding((int)(10 * dp), (int)(9 * dp), (int)(10 * dp), (int)(9 * dp));

            var taskCol = new LinearLayout(ctx)
            {
                Orientation = Orientation.Vertical,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 2.3f),
            };
            var taskText = new TextView(ctx)
            {
                Text = item.Text,
                TextSize = p.Sp(13.5f),
            };
            taskText.SetTextColor(new Color(p.Text));
            taskText.SetLineSpacing(0f, 1.35f);
            search.Register(taskText, highlightQuery);
            taskCol.AddView(taskText);

            if (item.T is { } t)
            {
                var whenText = new TextView(ctx)
                {
                    Text = NotesPrompt.ClockAt(localStart, t),
                    TextSize = p.MetaSp(11f),
                };
                whenText.SetTextColor(new Color(p.Faint));
                whenText.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(2 * dp),
                };
                taskCol.AddView(whenText);
            }
            row.AddView(taskCol);

            var ownerCol = new FrameLayout(ctx)
            {
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1.0f)
                {
                    LeftMargin = (int)(8 * dp),
                },
            };
            if (!string.IsNullOrEmpty(item.Owner))
            {
                var ownerTag = MakeWashTag(ctx, item.Owner, OwnerColor(item.Owner, names, p), p, dp);
                ownerTag.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                search.Register(ownerTag, highlightQuery);
                ownerCol.AddView(ownerTag);
            }
            else
            {
                var emptyOwner = new TextView(ctx) { Text = "—", TextSize = p.MetaSp(12.5f) };
                emptyOwner.SetTextColor(new Color(p.Faint));
                ownerCol.AddView(emptyOwner);
            }
            row.AddView(ownerCol);

            var dueCol = new FrameLayout(ctx)
            {
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1.2f)
                {
                    LeftMargin = (int)(8 * dp),
                },
            };
            if (!string.IsNullOrEmpty(item.Due))
            {
                var dueTag = MakeWashTag(ctx, item.Due, p.Warn, p, dp);
                dueTag.LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                search.Register(dueTag, highlightQuery);
                dueCol.AddView(dueTag);
            }
            else
            {
                var emptyDue = new TextView(ctx) { Text = "—", TextSize = p.MetaSp(12.5f) };
                emptyDue.SetTextColor(new Color(p.Faint));
                dueCol.AddView(emptyDue);
            }
            row.AddView(dueCol);

            table.AddView(row);
        }

        return table;
    }

    private static View CreateItemRow(
        Context ctx,
        View mark,
        string text,
        string? owner,
        double? time,
        string? due,
        DateTime localStart,
        IReadOnlyDictionary<int, string> names,
        Palette p,
        float dp,
        int availWidthPx,
        int topMarginDp,
        NotesSearchSession search,
        string? highlightQuery)
    {
        var row = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
        row.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(topMarginDp * dp),
        };

        var markHost = new FrameLayout(ctx);
        markHost.LayoutParameters = new LinearLayout.LayoutParams((int)(22 * dp), ViewGroup.LayoutParams.WrapContent);
        markHost.AddView(mark);
        row.AddView(markHost);

        var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        body.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);

        var textView = new TextView(ctx)
        {
            Text = text,
            TextSize = p.Sp(14f),
        };
        textView.SetTextColor(new Color(p.Text));
        textView.SetLineSpacing(0f, 1.38f);
        search.Register(textView, highlightQuery);
        body.AddView(textView);

        if (owner != null || due != null)
        {
            var tags = new List<View>();
            if (owner != null)
            {
                var ownerTag = MakeWashTag(ctx, owner, OwnerColor(owner, names, p), p, dp);
                search.Register(ownerTag, highlightQuery);
                tags.Add(ownerTag);
            }
            if (due != null)
            {
                var dueTag = MakeWashTag(ctx, L.T("截止 ") + due, p.Warn, p, dp);
                search.Register(dueTag, highlightQuery);
                tags.Add(dueTag);
            }

            var tagRows = CreateFlowRows(ctx, tags, Math.Max((int)(120 * dp), availWidthPx - (int)(70 * dp)), (int)(6 * dp), (int)(4 * dp));
            tagRows.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(4 * dp),
            };
            body.AddView(tagRows);
        }

        row.AddView(body);

        if (time is { } t)
        {
            var when = new TextView(ctx)
            {
                Text = NotesPrompt.ClockAt(localStart, t),
                TextSize = p.MetaSp(11.5f),
            };
            when.SetTextColor(new Color(p.Faint));
            when.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = (int)(10 * dp),
                TopMargin = (int)(2 * dp),
            };
            row.AddView(when);
        }

        return row;
    }

    private static View CreateTermCard(
        Context ctx,
        NoteTerm term,
        Palette p,
        float dp,
        View? extra,
        NotesSearchSession search,
        string? highlightQuery)
    {
        var card = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        var bg = MakeRounded(p.ChipBack, (p.Cards ? 10 : 8) * dp);
        if (p.Cards) bg.SetStroke((int)Math.Max(1, dp), new Color(p.Rule));
        card.Background = bg;
        card.SetPadding((int)(12 * dp), (int)((p.Cards ? 10 : 8) * dp), (int)(12 * dp), (int)((p.Cards ? 10 : 8) * dp));
        card.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(8 * dp),
        };

        var sb = new SpannableStringBuilder();
        sb.Append(term.Name);
        sb.SetSpan(new StyleSpan(TypefaceStyle.Bold), 0, term.Name.Length, SpanTypes.ExclusiveExclusive);
        if (term.Note.Length > 0)
        {
            var noteStart = sb.Length();
            sb.Append("  " + term.Note);
            sb.SetSpan(new ForegroundColorSpan(new Color(p.Muted)), noteStart, sb.Length(), SpanTypes.ExclusiveExclusive);
        }
        if (term.Heard.Count > 0)
        {
            var heardStart = sb.Length();
            sb.Append(L.T("\n识别成 ") + string.Join("、", term.Heard));
            sb.SetSpan(new ForegroundColorSpan(new Color(p.Faint)), heardStart, sb.Length(), SpanTypes.ExclusiveExclusive);
            sb.SetSpan(new RelativeSizeSpan(0.86f), heardStart, sb.Length(), SpanTypes.ExclusiveExclusive);
        }

        var tv = new TextView(ctx)
        {
            TextFormatted = sb,
            TextSize = p.Sp(13.5f),
        };
        tv.SetTextColor(new Color(p.Text));
        tv.SetLineSpacing(0f, 1.3f);
        search.Register(tv, highlightQuery);
        card.AddView(tv);

        if (extra != null)
        {
            if (extra.LayoutParameters is ViewGroup.MarginLayoutParams lp) lp.TopMargin = (int)(8 * dp);
            else extra.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            };
            card.AddView(extra);
        }

        return card;
    }

    private static View CreateMark(Context ctx, string style, Palette p, float dp)
    {
        return style switch
        {
            "check" => MakeBadgeMark(ctx, p.OnAir, "✓", dp),
            "warn" => MakeBadgeMark(ctx, p.Warn, "!", dp),
            "todo" => MakeTodoBox(ctx, p, dp),
            _ => MakeDotMark(ctx, p, dp),
        };
    }

    private static View MakeDotMark(Context ctx, Palette p, float dp)
    {
        var dot = new View(ctx);
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Oval);
        d.SetColor(p.Accent);
        dot.Background = d;
        dot.LayoutParameters = new FrameLayout.LayoutParams((int)(6 * dp), (int)(6 * dp))
        {
            TopMargin = (int)(7 * dp),
            LeftMargin = (int)(2 * dp),
        };
        return dot;
    }

    private static View MakeTodoBox(Context ctx, Palette p, float dp)
    {
        var box = new View(ctx);
        var d = new GradientDrawable();
        d.SetCornerRadius(4 * dp);
        d.SetStroke((int)Math.Max(1, 1.5f * dp), new Color(p.Accent));
        box.Background = d;
        box.LayoutParameters = new FrameLayout.LayoutParams((int)(15 * dp), (int)(15 * dp))
        {
            TopMargin = (int)(3 * dp),
        };
        return box;
    }

    private static View MakeBadgeMark(Context ctx, int fillColor, string glyph, float dp)
    {
        var tv = new TextView(ctx)
        {
            Text = glyph,
            TextSize = 10f,
            Gravity = GravityFlags.Center,
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(Color.White);
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Oval);
        d.SetColor(fillColor);
        tv.Background = d;
        tv.LayoutParameters = new FrameLayout.LayoutParams((int)(16 * dp), (int)(16 * dp))
        {
            TopMargin = (int)(2 * dp),
        };
        return tv;
    }

    private static TextView MakeLabel(Context ctx, string text, Palette p, float dp, int bottomDp)
    {
        var tv = new TextView(ctx)
        {
            Text = text,
            TextSize = p.MetaSp(12.5f),
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(new Color(p.Accent));
        tv.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(bottomDp * dp),
        };
        return tv;
    }

    private static TextView MakeChip(Context ctx, string text, int fg, int bg, float dp, bool small, float metaScale = 1f)
    {
        var tv = new TextView(ctx)
        {
            Text = text,
            TextSize = (small ? 11f : 12f) * metaScale,
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(new Color(fg));
        tv.Background = MakeRounded(bg, 10 * dp);
        tv.SetPadding(
            (int)((small ? 7 : 9) * dp),
            (int)((small ? 2 : 3) * dp),
            (int)((small ? 7 : 9) * dp),
            (int)((small ? 2 : 3) * dp));
        return tv;
    }

    private static TextView MakeWashTag(Context ctx, string text, int fg, Palette p, float dp)
    {
        var c = new Color(fg);
        var wash = Color.Argb(p.Cards ? (byte)0x1F : (byte)0x2E, c.R, c.G, c.B);
        var tv = new TextView(ctx)
        {
            Text = text,
            TextSize = p.MetaSp(11.5f),
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(c);
        tv.Background = MakeRounded(wash, 5 * dp);
        tv.SetPadding((int)(7 * dp), (int)(2 * dp), (int)(7 * dp), (int)(2 * dp));
        return tv;
    }

    internal static LinearLayout CreateFlowRows(Context ctx, IReadOnlyList<View> children, int maxWidthPx, int hGapPx, int vGapPx)
    {
        var root = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        LinearLayout? currentRow = null;
        var rowWidth = 0;

        foreach (var child in children)
        {
            child.Measure(
                View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified),
                View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
            var childWidth = child.MeasuredWidth;

            if (currentRow == null || (rowWidth + hGapPx + childWidth > maxWidthPx && currentRow.ChildCount > 0))
            {
                currentRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                currentRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = root.ChildCount > 0 ? vGapPx : 0,
                };
                root.AddView(currentRow);
                rowWidth = 0;
            }

            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
            if (currentRow.ChildCount > 0)
            {
                lp.LeftMargin = hGapPx;
                rowWidth += hGapPx;
            }
            child.LayoutParameters = lp;
            currentRow.AddView(child);
            rowWidth += childWidth;
        }

        return root;
    }

    private static int OwnerColor(string owner, IReadOnlyDictionary<int, string> names, Palette p)
    {
        var m = Regex.Match(owner, @"(?:发言人|發言人|说话人|Speaker|発言者|発言人|발언자)\s*(\d+)", RegexOptions.IgnoreCase);
        if (m.Success && int.TryParse(m.Groups[1].Value, out var parsed))
            return SpeakerColor(parsed);
        foreach (var (number, name) in names)
        {
            if (name.Length > 0 && name == owner) return SpeakerColor(number);
        }
        return owner is "你" or "我" ? p.OnAir : p.Accent;
    }
}
