using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Dialog;
using HuiYi.App.Core;
using HuiYi.Localization;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Shared picker for merging all lines of one speaker into another speaker (live or archived).
internal static class SpeakerMergeDialog
{
    internal static AlertDialog Show(
        Context ctx,
        AndroidAppModel model,
        string sessionId,
        SpeakerMergeChoice from,
        IReadOnlyList<SpeakerMergeChoice> targets,
        bool live,
        Action onMerged)
    {
        var dp = ctx.Resources!.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var root = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(20), Dp(10), Dp(20), Dp(4));

        var warning = new TextView(ctx)
        {
            Text = L.T(live
                ? "将移动该发言人的全部逐字稿。会议中做的合并无法撤销。"
                : "将移动该发言人的全部逐字稿。可在发言人菜单撤销一次；后续改动可能使撤销失效。"),
            TextSize = 13f,
        };
        warning.SetTextColor(new Color(AppColors.Muted(ctx)));
        warning.SetLineSpacing(0f, 1.35f);
        warning.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = Dp(12),
        };
        root.AddView(warning);

        var scroll = new ScrollView(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent),
        };
        var list = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        scroll.AddView(list);
        root.AddView(scroll);

        int? selectedVoice = null;
        var rowViews = new List<(int Voice, LinearLayout Row, RadioButton Radio)>();
        Button? mergeButton = null;

        void Select(int voice)
        {
            selectedVoice = voice;
            foreach (var (v, row, radio) in rowViews)
            {
                var picked = v == voice;
                radio.Checked = picked;
                var bg = LiveNotesViewBuilder.MakeRounded(
                    picked ? AppColors.PrimarySoft(ctx) : AppColors.Ground(ctx),
                    10 * dp);
                bg.SetStroke(Math.Max(1, Dp(picked ? 1.5f : 1f)),
                    new Color(picked ? AppColors.Primary(ctx) : AppColors.Line(ctx)));
                row.Background = bg;
            }
            if (mergeButton != null) mergeButton.Enabled = true;
        }

        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var row = new LinearLayout(ctx)
            {
                Orientation = Orientation.Horizontal,
                Clickable = true,
                Focusable = true,
                LayoutParameters = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent,
                    ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = i == targets.Count - 1 ? 0 : Dp(8),
                },
            };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetPadding(Dp(10), Dp(10), Dp(12), Dp(10));
            var bg = LiveNotesViewBuilder.MakeRounded(AppColors.Ground(ctx), 10 * dp);
            bg.SetStroke(Math.Max(1, Dp(1)), new Color(AppColors.Line(ctx)));
            row.Background = bg;

            var radio = new RadioButton(ctx)
            {
                Clickable = false,
                Focusable = false,
            };
            row.AddView(radio);

            var col = new LinearLayout(ctx)
            {
                Orientation = Orientation.Vertical,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    LeftMargin = Dp(6),
                },
            };

            var labelTv = new TextView(ctx)
            {
                Text = target.Label,
                TextSize = 14.5f,
            };
            labelTv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            labelTv.SetTextColor(new Color(AppColors.Ink(ctx)));
            col.AddView(labelTv);

            var detailTv = new TextView(ctx)
            {
                Text = target.Detail,
                TextSize = 12.5f,
            };
            detailTv.SetTextColor(new Color(AppColors.Muted(ctx)));
            detailTv.SetPadding(0, Dp(2), 0, 0);
            col.AddView(detailTv);

            row.AddView(col);
            var capturedVoice = target.Voice;
            row.Click += (_, _) => Select(capturedVoice);
            rowViews.Add((capturedVoice, row, radio));
            list.AddView(row);
        }

        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.F("将「{0}」并入", from.Label))!
            .SetView(root)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("合并"), (_, _) =>
            {
                if (selectedVoice is not { } into) return;
                if (!model.MergeVoice(sessionId, from.Voice, into, live))
                {
                    model.Say(L.T("会议或发言人已变化，请重新选择。"));
                    return;
                }
                onMerged();
                model.Say(L.T("已合并发言人"));
            })!
            .Create()!;

        dialog.Show();
        mergeButton = dialog.GetButton((int)DialogButtonType.Positive);
        if (mergeButton != null) mergeButton.Enabled = false;
        return dialog;
    }
}
