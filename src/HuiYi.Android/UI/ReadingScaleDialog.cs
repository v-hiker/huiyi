using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Util;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using HuiYi.App.Core;
using HuiYi.Localization;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Shared 80%–200% (5% step) reading-scale picker dialog used by LiveFragment, SessionDetailActivity, and SettingsFragment.
internal static class ReadingScaleDialog
{
    public const int MinPct = 80;
    public const int MaxPct = 200;
    public const int StepPct = 5;
    public const int MaxProgress = (MaxPct - MinPct) / StepPct; // 24

    public static int ScaleToPercent(double scale)
    {
        var clamped = AppSettings.ClampReadingScale(scale);
        var raw = (int)Math.Round(clamped * 100.0);
        var snapped = MinPct + (int)Math.Round((raw - MinPct) / (double)StepPct) * StepPct;
        return Math.Clamp(snapped, MinPct, MaxPct);
    }

    public static double PercentToScale(int pct) =>
        AppSettings.ClampReadingScale(Math.Clamp(pct, MinPct, MaxPct) / 100.0);

    public static string FormatPercent(double scale) => $"{ScaleToPercent(scale)}%";

    /// Subtle scale curve for secondary chrome/metadata (speaker pills, timestamps, tags) so headers stay balanced.
    public static float MetaScale(float scale) =>
        Math.Clamp(1f + (scale - 1f) * 0.6f, 0.85f, 1.6f);

    public static AlertDialog Show(
        Context ctx,
        string title,
        string? subtitle,
        double initialScale,
        Action<double> onChanged)
    {
        var dp = ctx.Resources!.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var currentPct = ScaleToPercent(initialScale);
        var wrap = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        wrap.SetPadding(Dp(22), Dp(12), Dp(22), Dp(8));

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var desc = new TextView(ctx)
            {
                Text = subtitle,
                TextSize = 12.5f,
            };
            desc.SetTextColor(new Color(AppColors.Muted(ctx)));
            desc.SetLineSpacing(0f, 1.3f);
            wrap.AddView(desc);
        }

        // Current percentage readout
        var valLabel = new TextView(ctx)
        {
            Text = $"{currentPct}%",
            TextSize = 24f,
            Gravity = GravityFlags.CenterHorizontal,
        };
        valLabel.SetTypeface(null, TypefaceStyle.Bold);
        valLabel.SetTextColor(new Color(AppColors.Primary(ctx)));
        valLabel.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(14),
            BottomMargin = Dp(10),
        };
        wrap.AddView(valLabel);

        // Live preview card using existing localized strings
        var previewCard = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Dp(14),
            },
        };
        var cardBg = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(ctx), 10 * dp);
        cardBg.SetStroke(Math.Max(1, Dp(1)), new Color(AppColors.Line(ctx)));
        previewCard.Background = cardBg;
        previewCard.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));

        var previewPrimary = new TextView(ctx)
        {
            Text = Brand.Tagline,
        };
        previewPrimary.SetTextColor(new Color(AppColors.Ink(ctx)));
        previewPrimary.SetLineSpacing(0f, 1.3f);
        previewCard.AddView(previewPrimary);

        var previewSecondary = new TextView(ctx)
        {
            Text = L.T("文字大小"),
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(3),
            },
        };
        previewSecondary.SetTextColor(new Color(AppColors.Muted(ctx)));
        previewCard.AddView(previewSecondary);
        wrap.AddView(previewCard);

        // Stepper + SeekBar row
        var sliderRow = new LinearLayout(ctx)
        {
            Orientation = Orientation.Horizontal,
        };
        sliderRow.SetGravity(GravityFlags.CenterVertical);

        MaterialButton MakeStepBtn(string glyph, string contentDesc)
        {
            var btn = new MaterialButton(ctx)
            {
                Text = glyph,
                ContentDescription = contentDesc,
                TextSize = 15f,
                InsetTop = 0,
                InsetBottom = 0,
                Elevation = 0f,
                StateListAnimator = null,
                CornerRadius = Dp(10),
                LayoutParameters = new LinearLayout.LayoutParams(Dp(38), Dp(36)),
            };
            btn.SetAllCaps(false);
            btn.SetMinWidth(0);
            btn.SetMinimumWidth(0);
            btn.SetMinHeight(0);
            btn.SetMinimumHeight(0);
            btn.SetPadding(0, 0, 0, 0);
            btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.PrimarySoft(ctx)));
            btn.SetTextColor(new Color(AppColors.Primary(ctx)));
            return btn;
        }

        var minusBtn = MakeStepBtn("A-", L.T("文字大小"));
        var plusBtn = MakeStepBtn("A+", L.T("文字大小"));

        var seek = new SeekBar(ctx)
        {
            Max = MaxProgress,
            Progress = Math.Clamp((currentPct - MinPct) / StepPct, 0, MaxProgress),
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
            {
                LeftMargin = Dp(6),
                RightMargin = Dp(6),
            },
        };

        sliderRow.AddView(minusBtn);
        sliderRow.AddView(seek);
        sliderRow.AddView(plusBtn);
        wrap.AddView(sliderRow);

        // Min / Default / Max tick hints
        var ticksRow = new LinearLayout(ctx)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(4),
            },
        };
        TextView MakeTick(string text, GravityFlags gravity)
        {
            var tv = new TextView(ctx)
            {
                Text = text,
                TextSize = 11f,
                Gravity = gravity,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
            };
            tv.SetTextColor(new Color(AppColors.Faint(ctx)));
            return tv;
        }
        ticksRow.AddView(MakeTick($"{MinPct}%", GravityFlags.Start));
        ticksRow.AddView(MakeTick("100%", GravityFlags.CenterHorizontal));
        ticksRow.AddView(MakeTick($"{MaxPct}%", GravityFlags.End));
        wrap.AddView(ticksRow);

        void UpdatePreview(int pct)
        {
            var s = (float)PercentToScale(pct);
            valLabel.Text = $"{pct}%";
            previewPrimary.SetTextSize(ComplexUnitType.Sp, 15f * s);
            previewSecondary.SetTextSize(ComplexUnitType.Sp, 12.5f * MetaScale(s));
            minusBtn.Enabled = pct > MinPct;
            minusBtn.Alpha = pct > MinPct ? 1f : 0.4f;
            plusBtn.Enabled = pct < MaxPct;
            plusBtn.Alpha = pct < MaxPct ? 1f : 0.4f;
        }

        void ApplyProgress(int progress, bool notify)
        {
            var clampedProg = Math.Clamp(progress, 0, MaxProgress);
            var pct = MinPct + clampedProg * StepPct;
            if (seek.Progress != clampedProg) seek.Progress = clampedProg;
            UpdatePreview(pct);
            if (notify) onChanged(PercentToScale(pct));
        }

        UpdatePreview(currentPct);

        seek.ProgressChanged += (_, e) =>
        {
            if (e.FromUser)
            {
                var pct = MinPct + Math.Clamp(e.Progress, 0, MaxProgress) * StepPct;
                UpdatePreview(pct);
                onChanged(PercentToScale(pct));
            }
        };

        minusBtn.Click += (_, _) => ApplyProgress(seek.Progress - 1, notify: true);
        plusBtn.Click += (_, _) => ApplyProgress(seek.Progress + 1, notify: true);

        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(title)!
            .SetView(wrap)!
            .SetNeutralButton(L.T("重置为 100%"), (_, _) => { })!
            .SetPositiveButton(L.T("关闭"), (_, _) => { })!
            .Create();

        dialog.Show();

        // Keep the dialog open on reset so the user can immediately verify the 100% size.
        var resetBtn = dialog.GetButton((int)DialogButtonType.Neutral);
        if (resetBtn != null)
        {
            resetBtn.Click += (_, _) => ApplyProgress((100 - MinPct) / StepPct, notify: true);
        }

        return dialog;
    }
}
