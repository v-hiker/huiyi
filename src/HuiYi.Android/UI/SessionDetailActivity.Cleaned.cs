using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Chip;
using HuiYi.Localization;
using ColorStateList = Android.Content.Res.ColorStateList;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// The 整理稿 tab (issue #61): the transcript with fillers and broken sentences cleaned up by the AI,
/// one card per speaker paragraph, with its words to check and the original lines a tap away.
public sealed partial class SessionDetailActivity
{
    private enum DetailTab
    {
        Notes = 0,
        Cleaned = 1,
        Lines = 2,
    }

    private string? cleanedRenderKey;
    /// Paragraphs (by first line id) whose original lines are open; kept across re-renders.
    private readonly HashSet<string> cleanedOpen = [];
    private bool audioAvailable;

    /// SessionStore.Snapshot doesn't copy `Cleaned` (yet), so read it from the stored meeting. A 整理稿 is
    /// only ever replaced whole (SetCleaned), never changed in place, so sharing it is safe.
    private CleanTranscript? CleanedOf(string id) => Model.Store.Get(id)?.Cleaned;

    private void OnCleanupChanged() => Model.Ui(() =>
    {
        if (IsAlive() && Model.Store.Snapshot(sessionId) is { } session) RenderCleaned(session);
    });

    /// The replay bar serves both the 整理稿 (tap a time) and the 逐字稿, never the notes.
    private void ApplyAudioBarVisibility()
    {
        var show = audioAvailable && tab != DetailTab.Notes ? ViewStates.Visible : ViewStates.Gone;
        if (audioBar != null) audioBar.Visibility = show;
        if (audioDivider != null) audioDivider.Visibility = show;
    }

    private void RenderCleaned(Session session)
    {
        if (cleanedContainer == null) return;

        var cleanup = Model.Cleanup;
        var working = cleanup.WorkingId == session.Id;
        // The meeting still being recorded is cleaned once it ends, as on Windows and Mac.
        var live = session.Id == (Model.Store.LiveId ?? Model.LiveSessionId);
        var queued = !working && cleanup.IsQueued(session.Id);
        var failed = !working && !queued && cleanup.LastFailedId == session.Id ? cleanup.LastError : null;
        var cleaned = (session.Cleaned ?? CleanedOf(session.Id)) is { Paragraphs.Count: > 0 } c ? c : null;
        var names = SpeakerLabels.Names(session);
        var displayMode = Model.SpeakerDisplayFor(session);
        var scale = (float)AppSettings.ClampReadingScale(Model.Settings.ReadingScale);
        var metaScale = ReadingScaleDialog.MetaScale(scale);
        var scalePct = ReadingScaleDialog.ScaleToPercent(scale);
        var key = string.Join("|",
            session.Id,
            L.Language,
            AppColors.IsNight(this),
            scalePct,
            Model.Ai.HasKey,
            working, queued, cleanup.Done, cleanup.Total, failed ?? "",
            cleaned?.UpdatedAt.Ticks ?? 0, cleaned?.Paragraphs.Count ?? 0, cleaned?.Covered ?? 0,
            session.Lines.Count,
            audioAvailable,
            displayMode,
            string.Join(",", names.OrderBy(n => n.Key).Select(n => $"{n.Key}={n.Value}")));
        if (key == cleanedRenderKey) return;
        cleanedRenderKey = key;

        cleanedContainer.RemoveAllViews();
        var dp = Resources!.DisplayMetrics!.Density;

        var note = new TextView(this) { Text = L.T("基于词库 + AI 润色，未改变事实内容"), TextSize = 12f * metaScale };
        note.SetTextColor(new Color(AppColors.Faint(this)));
        cleanedContainer.AddView(note);

        if (cleaned == null && !Model.Ai.HasKey && !working && !queued)
        {
            AddCleanedEmpty(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"), dp, scale);
            var link = new TextView(this) { Text = L.T("去配置 →"), TextSize = 13f * scale, Gravity = GravityFlags.Center, Clickable = true, Focusable = true };
            link.SetTypeface(null, TypefaceStyle.Bold);
            link.SetTextColor(new Color(ColorPrimary));
            link.SetPadding(0, (int)(4 * dp), 0, (int)(8 * dp));
            link.Click += (_, _) => StartActivity(AiProvidersActivity.CreateIntent(this));
            cleanedContainer.AddView(link);
            return;
        }

        if (cleaned == null && !working && !queued)
            AddCleanedEmpty(L.T("整理稿会去掉口头语、理顺断句，保留全部事实，方便通读和转发。"), dp, scale);

        var button = new MaterialButton(this)
        {
            Text = working
                ? L.F("正在整理…（{0}/{1}）", cleanup.Done, cleanup.Total)
                : queued
                    ? L.T("排队中…")
                    : cleaned != null ? L.T("重新生成整理稿") : L.T("生成整理稿"),
            Enabled = !working && !queued && !live,
            TextSize = 13f,
            CornerRadius = (int)(10 * dp),
            InsetTop = 0,
            InsetBottom = 0,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(10 * dp),
                Gravity = cleaned == null ? GravityFlags.CenterHorizontal : GravityFlags.Start,
            },
        };
        button.SetTypeface(null, TypefaceStyle.Bold);
        button.SetMinHeight((int)(38 * dp));
        button.BackgroundTintList = ColorStateList.ValueOf(new Color(working || queued ? AppColors.LineStrong(this) : ColorPrimary));
        button.SetTextColor(new Color(working || queued ? ColorMuted : AppColors.Surface(this)));
        button.Click += (_, _) => OnGenerateCleanedClicked();
        cleanedContainer.AddView(button);

        if (failed != null) AddCleanedHint(failed, AppColors.Danger(this), dp, metaScale);
        else if (cleaned != null && !working && cleaned.Covered < session.Lines.Count)
            AddCleanedHint(L.T("逐字稿有更新，可重新生成整理稿"), AppColors.WarnInk(this), dp, metaScale);

        if (cleaned == null) return;

        var numbers = SpeakerLabels.Numbers(session);
        var byId = session.Lines.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        var localStart = session.StartedAt.ToLocalTime();
        var top = (int)(12 * dp);
        foreach (var p in cleaned.Paragraphs)
        {
            cleanedContainer.AddView(BuildCleanedParagraph(session, p, numbers, names, displayMode, byId, localStart, dp, top, scale, metaScale));
            top = (int)(10 * dp);
        }
    }

    private void AddCleanedEmpty(string text, float dp, float scale)
    {
        var empty = new TextView(this) { Text = text, TextSize = 14f * scale, Gravity = GravityFlags.Center };
        empty.SetTextColor(new Color(ColorMuted));
        empty.SetLineSpacing(0, 1.35f);
        empty.SetPadding((int)(12 * dp), (int)(36 * dp), (int)(12 * dp), (int)(6 * dp));
        cleanedContainer!.AddView(empty);
    }

    private void AddCleanedHint(string text, int color, float dp, float metaScale)
    {
        var hint = new TextView(this) { Text = text, TextSize = 12.5f * metaScale };
        hint.SetTextColor(new Color(color));
        hint.SetPadding(0, (int)(8 * dp), 0, 0);
        cleanedContainer!.AddView(hint);
    }

    private View BuildCleanedParagraph(Session session, CleanParagraph p, IReadOnlyDictionary<string, int> numbers,
        IReadOnlyDictionary<int, string> names, SpeakerDisplayMode displayMode, Dictionary<string, TranscriptLine> byId,
        DateTime localStart, float dp, int topMargin, float scale, float metaScale)
    {
        var first = p.Lines.Count > 0 && byId.TryGetValue(p.Lines[0], out var f) ? f : null;
        var color = first?.Speaker == "me"
            ? ColorPrimary
            : first != null && numbers.TryGetValue(first.Id, out var num)
                ? LiveNotesViewBuilder.SpeakerColor(num)
                : ColorSpeakerFallback;
        var who = TranscriptExport.CleanedWho(session, p, numbers, names, displayMode,
            n => L.F("发言人 {0}", n), L.T("我"), L.T("发言人"));
        var openKey = p.Lines.Count > 0 ? p.Lines[0] : p.T.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = topMargin,
            },
        };
        var bg = LiveNotesViewBuilder.MakeRounded(AppColors.Surface(this), 12 * dp);
        bg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
        card.Background = bg;
        card.SetPadding((int)(14 * dp), (int)(10 * dp), (int)(14 * dp), (int)(12 * dp));

        // Header: speaker · time, 保留原话, then 原文 on the right.
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var whoText = new TextView(this) { Text = who, TextSize = 12.5f * metaScale, Ellipsize = TextUtils.TruncateAt.End };
        whoText.SetSingleLine(true);
        whoText.SetTypeface(null, TypefaceStyle.Bold);
        whoText.SetTextColor(new Color(color));
        head.AddView(whoText);
        var dot = new TextView(this) { Text = " · ", TextSize = 12.5f * metaScale };
        dot.SetTextColor(new Color(AppColors.Faint(this)));
        head.AddView(dot);
        var time = new TextView(this) { Text = NotesPrompt.ClockAt(localStart, p.T), TextSize = 12.5f * metaScale };
        time.SetTextColor(new Color(audioAvailable ? ColorPrimary : AppColors.Faint(this)));
        if (audioAvailable)
        {
            time.Text = "▶ " + time.Text;
            time.ContentDescription = L.T("点击从此句原声回听");
            time.Clickable = true;
            time.Focusable = true;
            var seconds = p.T;
            time.Click += (_, _) => PlayAudioFrom(seconds);
        }
        head.AddView(time);
        if (p.Kept == true)
        {
            var kept = new TextView(this) { Text = L.T("保留原话"), TextSize = 10.5f * metaScale };
            kept.SetTextColor(new Color(AppColors.Faint(this)));
            kept.Background = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(this), 6 * dp);
            kept.SetPadding((int)(6 * dp), (int)(1 * dp), (int)(6 * dp), (int)(1 * dp));
            kept.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = (int)(8 * dp),
            };
            head.AddView(kept);
        }
        head.AddView(new View(this) { LayoutParameters = new LinearLayout.LayoutParams(0, 1, 1f) });
        var originalLink = new TextView(this) { Text = L.T("原文"), TextSize = 12f * metaScale, Clickable = true, Focusable = true };
        originalLink.SetTextColor(new Color(ColorPrimary));
        originalLink.SetPadding((int)(8 * dp), (int)(2 * dp), 0, (int)(2 * dp));
        head.AddView(originalLink);
        card.AddView(head);

        var body = new TextView(this) { Text = p.Text, TextSize = 15f * scale };
        body.SetTextColor(new Color(AppColors.Ink(this)));
        body.SetLineSpacing(0, 1.38f);
        body.SetPadding(0, (int)(6 * dp), 0, 0);
        // Long press selects and copies, as the system offers it.
        body.SetTextIsSelectable(true);
        card.AddView(body);

        // The original lines, folded away until 原文 or a 待确认 chip is tapped.
        var original = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = cleanedOpen.Contains(openKey) ? ViewStates.Visible : ViewStates.Gone,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            },
        };
        original.Background = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(this), 8 * dp);
        original.SetPadding((int)(10 * dp), (int)(8 * dp), (int)(10 * dp), (int)(8 * dp));
        foreach (var id in p.Lines)
        {
            if (!byId.TryGetValue(id, out var line)) continue;
            var row = new TextView(this) { Text = $"{NotesPrompt.ClockAt(localStart, line.T)}  {line.Src}", TextSize = 13f * scale };
            row.SetTextColor(new Color(ColorMuted));
            row.SetLineSpacing(0, 1.3f);
            row.SetTextIsSelectable(true);
            original.AddView(row);
        }

        void Toggle()
        {
            var open = original.Visibility != ViewStates.Visible;
            original.Visibility = open ? ViewStates.Visible : ViewStates.Gone;
            if (open) cleanedOpen.Add(openKey);
            else cleanedOpen.Remove(openKey);
        }
        originalLink.Click += (_, _) => Toggle();

        if (p.Flags is { Count: > 0 } flags)
        {
            var chips = new ChipGroup(this)
            {
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(6 * dp),
                },
            };
            chips.ChipSpacingHorizontal = (int)(6 * dp);
            chips.ChipSpacingVertical = (int)(4 * dp);
            foreach (var flag in flags)
            {
                var chip = new Chip(this) { Text = L.F("待确认：{0}", flag.Text), TextSize = 12f * metaScale };
                chip.ChipBackgroundColor = ColorStateList.ValueOf(new Color(AppColors.WarnSoft(this)));
                chip.ChipStrokeColor = ColorStateList.ValueOf(new Color(AppColors.WarnBorder(this)));
                chip.ChipStrokeWidth = Math.Max(1, dp);
                chip.SetTextColor(new Color(AppColors.WarnInk(this)));
                chip.SetEnsureMinTouchTargetSize(false);
                chip.ChipMinHeight = 28 * dp;
                var noteText = flag.Note;
                chip.Click += (_, _) =>
                {
                    if (!string.IsNullOrWhiteSpace(noteText)) ShowToast(noteText);
                    Toggle();
                };
                chips.AddView(chip);
            }
            card.AddView(chips);
        }

        card.AddView(original);
        return card;
    }

    private void OnGenerateCleanedClicked()
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;
        if (session.Lines.Count == 0)
        {
            ShowToast(L.T("这场会议还没有对话内容"));
            return;
        }
        if (!Model.Ai.HasKey)
        {
            ShowToast(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"));
            return;
        }
        Model.Cleanup.Generate(sessionId);
        cleanedRenderKey = null;
        RenderCleaned(session);
    }
}
