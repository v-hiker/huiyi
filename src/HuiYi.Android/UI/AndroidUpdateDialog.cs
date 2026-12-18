using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Text;
using Android.Text.Style;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using HuiYi.App.Platform;
using HuiYi.Localization;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Shows the "发现新版本" dialog with a pure-white card, formatted scrollable release notes (bold lead
/// headings, no scrollbar overlap, no raw Markdown backticks), a pinned inline download progress card,
/// and a balanced full-width primary button + horizontal secondary actions.
public static class AndroidUpdateDialog
{
    private static int ColorSurface => AppColors.Surface();
    private static int ColorInk => AppColors.Ink();
    private static int ColorBody => AppColors.IsNight() ? Color.Rgb(0xC8, 0xCD, 0xDE) : Color.Rgb(0x4A, 0x51, 0x68);
    private static int ColorMuted => AppColors.Muted();
    private static int ColorGround => AppColors.Ground();
    private static int ColorLine => AppColors.Line();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimaryDisabled => AppColors.IsNight() ? Color.Rgb(0x4A, 0x52, 0x94) : Color.Rgb(0x9A, 0xA1, 0xE8);
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorWarn => AppColors.Warn();

    public static AndroidX.AppCompat.App.AlertDialog Show(
        Activity activity,
        AndroidUpdater updater,
        ReleaseInfo release,
        Action<Action> ui)
    {
        var metrics = activity.Resources!.DisplayMetrics!;
        var dp = metrics.Density;
        int Dp(float v) => (int)Math.Round(v * dp);
        var hasApk = release.ApkAsset != null;
        var sizeMb = release.ApkAsset is { Size: > 0 } a ? $"{a.Size / (1024.0 * 1024.0):0.0} MB" : "";

        var root = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
        };
        root.SetPadding(Dp(20), Dp(20), Dp(20), Dp(18));

        // Header: title on left, version jump badge on right.
        var headerRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        headerRow.SetGravity(GravityFlags.CenterVertical);

        var titleTv = new TextView(activity)
        {
            Text = L.T("发现新版本"),
            TextSize = 19f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        titleTv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        titleTv.SetTextColor(new Color(ColorInk));
        headerRow.AddView(titleTv);

        var versionBadge = new TextView(activity)
        {
            Text = $"v{updater.CurrentVersion} → v{release.Version}",
            TextSize = 12f,
            Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 10 * dp),
        };
        versionBadge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        versionBadge.SetTextColor(new Color(ColorPrimary));
        versionBadge.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
        headerRow.AddView(versionBadge);
        root.AddView(headerRow);

        if (!string.IsNullOrEmpty(sizeMb))
        {
            var sizeTv = new TextView(activity)
            {
                Text = sizeMb,
                TextSize = 12f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = Dp(4),
                },
            };
            sizeTv.SetTextColor(new Color(ColorMuted));
            root.AddView(sizeTv);
        }

        // Release notes container: soft slate card with right gutter so scrollbar never covers characters.
        var notesCard = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(14),
            },
        };
        var notesBg = LiveNotesViewBuilder.MakeRounded(ColorGround, 14 * dp);
        notesBg.SetStroke(Math.Max(1, Dp(1)), new Color(ColorLine));
        notesCard.Background = notesBg;
        notesCard.SetPadding(Dp(14), Dp(10), Dp(6), Dp(10));

        var maxNotesHeight = Math.Min(Dp(240), (int)(metrics.HeightPixels * 0.34f));
        var notesScroll = new MaxHeightScrollView(activity, maxNotesHeight)
        {
            ScrollbarFadingEnabled = true,
            ScrollBarStyle = ScrollbarStyles.OutsideOverlay,
        };
        var notesBox = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        notesBox.SetPadding(0, 0, Dp(10), 0);

        var bullets = release.Notes.Count > 0
            ? release.Notes
            : new List<string> { L.T("改进了使用体验，修复了一些问题。") };

        for (var i = 0; i < bullets.Count; i++)
        {
            var item = new TextView(activity)
            {
                TextFormatted = FormatBullet(bullets[i]),
                TextSize = 13.5f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = i == 0 ? 0 : Dp(10),
                },
            };
            item.SetTextColor(new Color(ColorBody));
            item.SetLineSpacing(0f, 1.32f);
            notesBox.AddView(item);
        }
        notesScroll.AddView(notesBox);
        notesCard.AddView(notesScroll);
        root.AddView(notesCard);

        // Pinned inline progress card (always visible right above the action buttons once download starts).
        var progressCard = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(12),
            },
        };
        var cardBg = LiveNotesViewBuilder.MakeRounded(ColorGround, 12 * dp);
        cardBg.SetStroke(Math.Max(1, Dp(1)), new Color(ColorLine));
        progressCard.Background = cardBg;
        progressCard.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));

        var stageRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        stageRow.SetGravity(GravityFlags.CenterVertical);

        var stageText = new TextView(activity)
        {
            TextSize = 12.5f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        stageText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        stageText.SetTextColor(new Color(ColorInk));
        stageRow.AddView(stageText);

        var pctText = new TextView(activity) { TextSize = 12.5f };
        pctText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        pctText.SetTextColor(new Color(ColorPrimary));
        stageRow.AddView(pctText);
        progressCard.AddView(stageRow);

        var progressBar = new LinearProgressIndicator(activity)
        {
            Max = 100,
            Progress = 0,
            TrackColor = ColorPrimarySoft,
            TrackThickness = Dp(6),
            TrackCornerRadius = Dp(3),
        };
        progressBar.SetIndicatorColor(ColorPrimary);
        progressCard.AddView(progressBar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(8),
        });

        var detailText = new TextView(activity)
        {
            TextSize = 11.5f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(6),
            },
        };
        detailText.SetTextColor(new Color(ColorMuted));
        progressCard.AddView(detailText);
        root.AddView(progressCard);

        // Full-width primary indigo CTA button (replaces awkward right-stacked AlertDialog default buttons).
        var positiveLabel = hasApk ? L.T("立即更新") : L.T("前往发布页下载");
        var primaryBtn = new TextView(activity)
        {
            Text = positiveLabel,
            TextSize = 15f,
            Gravity = GravityFlags.Center,
            Clickable = true,
            Focusable = true,
            Background = LiveNotesViewBuilder.MakeRounded(ColorPrimary, 12 * dp),
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(46))
            {
                TopMargin = Dp(16),
            },
        };
        primaryBtn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        primaryBtn.SetTextColor(Color.White);
        root.AddView(primaryBtn);

        void SetPrimaryEnabled(bool enabled)
        {
            primaryBtn.Enabled = enabled;
            primaryBtn.Background = LiveNotesViewBuilder.MakeRounded(enabled ? ColorPrimary : ColorPrimaryDisabled, 12 * dp);
        }

        // Balanced horizontal secondary row: "下次提醒" + optional "浏览器下载".
        var secondaryRow = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10),
            },
        };

        var laterBtn = new TextView(activity)
        {
            Text = L.T("下次提醒"),
            TextSize = 13.5f,
            Gravity = GravityFlags.Center,
            Clickable = true,
            Focusable = true,
            Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp),
            LayoutParameters = new LinearLayout.LayoutParams(0, Dp(40), 1f),
        };
        laterBtn.SetTextColor(new Color(ColorMuted));
        secondaryRow.AddView(laterBtn);

        TextView? browserBtn = null;
        if (hasApk)
        {
            browserBtn = new TextView(activity)
            {
                Text = L.T("浏览器下载"),
                TextSize = 13.5f,
                Gravity = GravityFlags.Center,
                Clickable = true,
                Focusable = true,
                Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 10 * dp),
                LayoutParameters = new LinearLayout.LayoutParams(0, Dp(40), 1f)
                {
                    LeftMargin = Dp(10),
                },
            };
            browserBtn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            browserBtn.SetTextColor(new Color(ColorPrimary));
            secondaryRow.AddView(browserBtn);
        }
        root.AddView(secondaryRow);

        CancellationTokenSource? downloadCts = null;
        var dismissed = false;

        var dialog = new MaterialAlertDialogBuilder(activity)
            .SetView(root)!
            .Create()!;

        dialog.DismissEvent += (_, _) =>
        {
            dismissed = true;
            try { downloadCts?.Cancel(); } catch { }
            downloadCts?.Dispose();
            downloadCts = null;
        };

        laterBtn.Click += (_, _) => dialog.Dismiss();
        if (browserBtn != null)
        {
            browserBtn.Click += (_, _) =>
            {
                var url = release.ApkAsset is { DownloadUrl: var direct }
                    ? ReleaseCheck.BuildBrowserDownloadUrl(direct, updater.PreferChinaMirror, release.Mirrors)
                    : release.HtmlUrl;
                AndroidUpdater.OpenReleasePage(activity, url);
            };
        }

        primaryBtn.Click += async (_, _) =>
        {
            if (dismissed || activity.IsDestroyed || activity.IsFinishing) return;

            if (!hasApk)
            {
                AndroidUpdater.OpenReleasePage(activity, release.HtmlUrl);
                dialog.Dismiss();
                return;
            }

            if (downloadCts != null) return;
            downloadCts = new CancellationTokenSource();
            var token = downloadCts.Token;

            void RenderProgress(ApkDownloadProgress p)
            {
                if (dismissed || activity.IsDestroyed || activity.IsFinishing) return;
                progressCard.Visibility = ViewStates.Visible;
                switch (p.Stage)
                {
                    case ApkDownloadStage.Connecting:
                        primaryBtn.Text = L.T("连接中…");
                        stageText.SetTextColor(new Color(ColorInk));
                        stageText.Text = p.StageMessage ?? L.T("正在连接下载服务器…");
                        pctText.Text = "";
                        if (!progressBar.Indeterminate)
                        {
                            progressBar.Visibility = ViewStates.Invisible;
                            progressBar.Indeterminate = true;
                            progressBar.Visibility = ViewStates.Visible;
                        }
                        detailText.SetTextColor(new Color(ColorMuted));
                        detailText.Text = string.IsNullOrEmpty(sizeMb) ? "" : sizeMb;
                        detailText.Visibility = string.IsNullOrEmpty(sizeMb) ? ViewStates.Gone : ViewStates.Visible;
                        break;

                    case ApkDownloadStage.Downloading:
                        primaryBtn.Text = L.F("下载中 {0}%", p.Percent);
                        stageText.SetTextColor(new Color(ColorInk));
                        stageText.Text = L.F("正在下载新版本… {0}%", p.Percent);
                        pctText.Text = $"{p.Percent}%";
                        if (progressBar.Indeterminate)
                            progressBar.SetProgressCompat(p.Percent, false);
                        else
                            progressBar.Progress = p.Percent;
                        detailText.SetTextColor(new Color(ColorMuted));
                        detailText.Text = FormatTransferStats(p.DownloadedBytes, p.TotalBytes, p.BytesPerSecond);
                        detailText.Visibility = ViewStates.Visible;
                        break;

                    case ApkDownloadStage.Verifying:
                        primaryBtn.Text = L.T("安装中…");
                        stageText.SetTextColor(new Color(ColorInk));
                        stageText.Text = L.T("正在校验安装包…");
                        pctText.Text = "100%";
                        progressBar.SetProgressCompat(100, true);
                        detailText.SetTextColor(new Color(ColorMuted));
                        detailText.Text = L.T("正在打开系统安装程序…");
                        detailText.Visibility = ViewStates.Visible;
                        break;

                    case ApkDownloadStage.Ready:
                        primaryBtn.Text = L.T("安装中…");
                        stageText.SetTextColor(new Color(ColorInk));
                        stageText.Text = L.T("正在打开系统安装程序…");
                        pctText.Text = "100%";
                        progressBar.SetProgressCompat(100, false);
                        detailText.Visibility = ViewStates.Gone;
                        break;

                    case ApkDownloadStage.Failed:
                        primaryBtn.Text = L.T("重试");
                        stageText.SetTextColor(new Color(ColorWarn));
                        stageText.Text = L.T("下载失败");
                        pctText.Text = "";
                        progressBar.SetProgressCompat(0, false);
                        detailText.SetTextColor(new Color(ColorWarn));
                        detailText.Text = p.Error ?? L.T("下载失败，请检查网络后再试");
                        detailText.Visibility = ViewStates.Visible;
                        break;
                }
            }

            SetPrimaryEnabled(false);
            RenderProgress(new ApkDownloadProgress(ApkDownloadStage.Connecting, 0, 0, release.ApkAsset?.Size ?? 0, 0));

            try
            {
                var apkPath = await updater.DownloadApkAsync(
                    release,
                    p => ui(() => RenderProgress(p)),
                    token);

                if (dismissed || activity.IsDestroyed || activity.IsFinishing) return;

                if (string.IsNullOrEmpty(apkPath))
                {
                    SetPrimaryEnabled(true);
                    primaryBtn.Text = L.T("重试");
                    return;
                }

                var result = updater.InstallApk(activity, apkPath);
                if (result == ApkInstallResult.Launched)
                {
                    dialog.Dismiss();
                }
                else if (result == ApkInstallResult.NeedsPermission)
                {
                    progressCard.Visibility = ViewStates.Visible;
                    stageText.SetTextColor(new Color(ColorWarn));
                    stageText.Text = L.T("请先允许安装未知应用，授权后再次点击「立即更新」");
                    pctText.Text = "";
                    detailText.Visibility = ViewStates.Gone;
                    primaryBtn.Text = L.T("立即更新");
                    SetPrimaryEnabled(true);
                }
                else
                {
                    RenderProgress(new ApkDownloadProgress(ApkDownloadStage.Failed, 0, 0, 0, 0, L.T("安装程序没有启动")));
                    SetPrimaryEnabled(true);
                }
            }
            catch (System.OperationCanceledException)
            {
                // Dialog was dismissed; no UI update needed.
            }
            finally
            {
                if (downloadCts != null)
                {
                    downloadCts.Dispose();
                    downloadCts = null;
                }
            }
        };

        dialog.Show();
        dialog.Window?.SetBackgroundDrawable(LiveNotesViewBuilder.MakeRounded(ColorSurface, 22 * dp));
        return dialog;
    }

    /// Formats a release-note line: strips leftover backticks, avoids double-bullets when the line
    /// already starts with an emoji, and bolds the lead title sentence up to the first period.
    private static SpannableStringBuilder FormatBullet(string raw)
    {
        var clean = raw.Replace("`", "").Trim();
        var hasLeadingIcon = clean.Length > 0 && (char.IsSurrogate(clean[0]) || char.GetUnicodeCategory(clean[0]) == System.Globalization.UnicodeCategory.OtherSymbol);
        var text = hasLeadingIcon ? clean : $"• {clean}";

        var sb = new SpannableStringBuilder(text);
        var splitAt = text.IndexOf('。');
        if (splitAt > 0 && splitAt < text.Length - 2)
        {
            var end = splitAt + 1;
            sb.SetSpan(new StyleSpan(TypefaceStyle.Bold), 0, end, SpanTypes.ExclusiveExclusive);
            sb.SetSpan(new ForegroundColorSpan(new Color(ColorInk)), 0, end, SpanTypes.ExclusiveExclusive);
        }
        return sb;
    }

    private static string FormatTransferStats(long downloaded, long total, double bytesPerSec)
    {
        var downMb = downloaded / (1024.0 * 1024.0);
        var sizePart = total > 0
            ? $"{downMb:0.0} / {total / (1024.0 * 1024.0):0.0} MB"
            : $"{downMb:0.0} MB";
        if (bytesPerSec <= 1) return sizePart;
        var speedPart = bytesPerSec >= 1024 * 1024
            ? $"{bytesPerSec / (1024.0 * 1024.0):0.0} MB/s"
            : $"{bytesPerSec / 1024.0:0} KB/s";
        return $"{sizePart}  ·  {speedPart}";
    }

    private sealed class MaxHeightScrollView(Context context, int maxHeightPx) : ScrollView(context)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
        {
            var capped = MeasureSpec.MakeMeasureSpec(maxHeightPx, MeasureSpecMode.AtMost);
            base.OnMeasure(widthMeasureSpec, capped);
        }
    }
}
