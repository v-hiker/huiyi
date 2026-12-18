using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using HuiYi.App.Core;
using HuiYi.Localization;
using ColorStateList = Android.Content.Res.ColorStateList;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Interactive AI Q&amp;A screen over a single meeting or across all meetings in the same group.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.AskMeetingActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.AskMeetingActivity")]
public sealed class AskMeetingActivity : AppCompatActivity
{
    private const string ExtraSessionId = "session_id";

    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorWarnBg => AppColors.WarnSoft();
    private static int ColorWarnBorder => AppColors.WarnBorder();
    private static int ColorWarnText => AppColors.WarnInk();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private string sessionId = "";
    private string? groupId;
    private string? groupName;
    private bool groupScope;
    private bool busy;
    private readonly List<QaTurn> history = [];

    private ScrollView? chatScroll;
    private LinearLayout? emptyHero;
    private View? noKeyBanner;
    private LinearLayout? chatList;
    private TextView? statusText;
    private EditText? inputBox;
    private MaterialButton? sendBtn;
    private TextView? scopeToggle;
    private TextView? subTitle;

    public static Intent CreateIntent(Context context, string sessionId)
    {
        var intent = new Intent(context, typeof(AskMeetingActivity));
        intent.PutExtra(ExtraSessionId, sessionId);
        return intent;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        sessionId = Intent?.GetStringExtra(ExtraSessionId) ?? "";
        var snap = Model.Store.Snapshot(sessionId);
        if (snap == null) { Finish(); return; }

        groupId = Model.Store.GroupOf(sessionId);
        groupName = groupId != null ? Model.Store.Groups.FirstOrDefault(g => g.Id == groupId)?.Name : null;

        BuildUi(snap);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (noKeyBanner != null)
            noKeyBanner.Visibility = Model.Ai.HasKey ? ViewStates.Gone : ViewStates.Visible;
    }

    private int Dp(float value) => (int)Math.Round(value * Resources!.DisplayMetrics!.Density);

    private void BuildUi(Session session)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var root = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
        };
        root.SetBackgroundColor(new Color(ColorGround));

        // Top Bar
        var topBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        topBar.SetGravity(GravityFlags.CenterVertical);
        topBar.SetBackgroundColor(new Color(AppColors.Surface(this)));
        topBar.SetPadding(Dp(8), Dp(10), Dp(14), Dp(10));

        var backBtn = new ImageButton(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(40), Dp(40)),
            ContentDescription = L.T("返回"),
        };
        backBtn.SetBackgroundColor(Color.Transparent);
        backBtn.SetImageResource(Resource.Drawable.ic_arrow_back);
        backBtn.Click += (_, _) => Finish();
        topBar.AddView(backBtn);

        var titleCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        titleCol.SetPadding(Dp(6), 0, Dp(8), 0);
        var title = new TextView(this) { Text = session.DisplayTitle, TextSize = 15.5f };
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        title.SetTypeface(null, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorInk));
        subTitle = new TextView(this) { TextSize = 12f };
        subTitle.SetSingleLine(true);
        subTitle.Ellipsize = TextUtils.TruncateAt.End;
        subTitle.SetTextColor(new Color(ColorMuted));
        titleCol.AddView(title);
        titleCol.AddView(subTitle);
        topBar.AddView(titleCol);

        if (!string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            scopeToggle = new TextView(this)
            {
                TextSize = 12f,
                Clickable = true,
                Focusable = true,
            };
            scopeToggle.SetTypeface(null, TypefaceStyle.Bold);
            scopeToggle.SetPadding(Dp(10), Dp(6), Dp(10), Dp(6));
            scopeToggle.Click += (_, _) =>
            {
                groupScope = !groupScope;
                RenderScopeToggle(dp);
                RefreshSubtitle(session);
            };
            RenderScopeToggle(dp);
            topBar.AddView(scopeToggle);
        }
        RefreshSubtitle(session);

        root.AddView(topBar);
        root.AddView(MakeDivider());

        // Main ScrollView holding either Centered Welcome Hero or Conversation Thread
        chatScroll = new ScrollView(this)
        {
            FillViewport = true,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
        };
        var scrollContent = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };

        // Welcome Hero (Empty State)
        emptyHero = BuildWelcomeHero(dp);
        scrollContent.AddView(emptyHero);

        // Active Chat List
        chatList = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        chatList.SetPadding(Dp(14), Dp(14), Dp(14), Dp(12));
        scrollContent.AddView(chatList);

        chatScroll.AddView(scrollContent);
        root.AddView(chatScroll);

        // Status + Modern Composer Dock
        var dock = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        dock.SetBackgroundColor(new Color(AppColors.Surface(this)));
        dock.AddView(MakeDivider());

        statusText = new TextView(this) { TextSize = 12f, Visibility = ViewStates.Gone };
        statusText.SetTextColor(new Color(ColorMuted));
        statusText.SetPadding(Dp(16), Dp(6), Dp(16), 0);
        dock.AddView(statusText);

        var bar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Dp(12), Dp(8), Dp(12), Dp(10));

        inputBox = new EditText(this)
        {
            Hint = L.T("输入想追问的问题…"),
            TextSize = 14f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        inputBox.SetMaxLines(4);
        inputBox.SetTextColor(new Color(ColorInk));
        inputBox.SetHintTextColor(new Color(ColorMuted));
        inputBox.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
        inputBox.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 14 * dp);
        bar.AddView(inputBox);

        sendBtn = new MaterialButton(this)
        {
            Text = L.T("发送 ↑"),
            TextSize = 13f,
            InsetTop = 0,
            InsetBottom = 0,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(40))
            {
                LeftMargin = Dp(8),
            },
        };
        sendBtn.CornerRadius = Dp(12);
        sendBtn.SetMinWidth(0);
        sendBtn.SetMinimumWidth(0);
        sendBtn.SetPadding(Dp(14), 0, Dp(14), 0);
        sendBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimary));
        sendBtn.SetTextColor(Color.White);
        sendBtn.Click += (_, _) => _ = SendAsync(inputBox?.Text ?? "");
        bar.AddView(sendBtn);

        dock.AddView(bar);
        root.AddView(dock);

        ViewCompat.SetOnApplyWindowInsetsListener(root, new InsetListener(topBar, Dp(10), dock, Dp(10)));
        SetContentView(root);
    }

    private LinearLayout BuildWelcomeHero(float dp)
    {
        var hero = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
        };
        hero.SetGravity(GravityFlags.Center);
        hero.SetPadding(Dp(18), Dp(24), Dp(18), Dp(24));

        var badge = new TextView(this)
        {
            Text = "✦",
            TextSize = 22f,
            Gravity = GravityFlags.Center,
            LayoutParameters = new LinearLayout.LayoutParams(Dp(50), Dp(50))
            {
                BottomMargin = Dp(12),
            },
        };
        badge.SetTextColor(new Color(ColorPrimary));
        badge.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 15 * dp);
        hero.AddView(badge);

        var heading = new TextView(this)
        {
            Text = L.T("想从这场会议里了解什么？"),
            TextSize = 18f,
            Gravity = GravityFlags.Center,
        };
        heading.SetTypeface(null, TypefaceStyle.Bold);
        heading.SetTextColor(new Color(ColorInk));
        hero.AddView(heading);

        var desc = new TextView(this)
        {
            Text = L.T("基于完整双语逐字稿、标星重点与个人随手记作答"),
            TextSize = 12.5f,
            Gravity = GravityFlags.Center,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(6),
                BottomMargin = Dp(18),
            },
        };
        desc.SetTextColor(new Color(ColorMuted));
        hero.AddView(desc);

        // 2x2 starter prompt cards
        var starters = new (string Icon, string TitleKey, string DescKey, string PromptKey)[]
        {
            ("✉", "写跟进邮件", "整理核心结论与行动项", MeetingQa.QuickPrompts[0].PromptKey),
            ("⚠", "提炼争议与风险", "梳理分歧点与潜在阻塞", MeetingQa.QuickPrompts[1].PromptKey),
            ("◎", "按发言人总结", "归纳每位参与者观点承诺", MeetingQa.QuickPrompts[2].PromptKey),
            ("#", "核对数字与时间", "列出日期金额与截止节点", MeetingQa.QuickPrompts[3].PromptKey),
        };

        for (var r = 0; r < 2; r++)
        {
            var row = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = Dp(10),
                },
            };
            for (var c = 0; c < 2; c++)
            {
                var item = starters[r * 2 + c];
                var card = new MaterialCardView(this)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1f)
                    {
                        RightMargin = c == 0 ? Dp(5) : 0,
                        LeftMargin = c == 1 ? Dp(5) : 0,
                    },
                    Radius = 12 * dp,
                    CardElevation = 0,
                    StrokeWidth = Math.Max(1, Dp(1)),
                    StrokeColor = ColorLine,
                    Clickable = true,
                    Focusable = true,
                };
                card.SetCardBackgroundColor(AppColors.Surface(this));

                var inner = new LinearLayout(this) { Orientation = Orientation.Vertical };
                inner.SetPadding(Dp(12), Dp(11), Dp(12), Dp(11));
                var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                top.SetGravity(GravityFlags.CenterVertical);
                var iconView = new TextView(this)
                {
                    Text = item.Icon,
                    TextSize = 11.5f,
                    Gravity = GravityFlags.Center,
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(22), Dp(22)) { RightMargin = Dp(7) },
                };
                iconView.SetTextColor(new Color(ColorPrimary));
                iconView.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 6 * dp);
                var titleView = new TextView(this) { Text = L.T(item.TitleKey), TextSize = 13f };
                titleView.SetTypeface(null, TypefaceStyle.Bold);
                titleView.SetTextColor(new Color(ColorInk));
                top.AddView(iconView);
                top.AddView(titleView);
                inner.AddView(top);

                var subView = new TextView(this)
                {
                    Text = L.T(item.DescKey),
                    TextSize = 11.5f,
                    LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                    {
                        TopMargin = Dp(5),
                    },
                };
                subView.SetTextColor(new Color(ColorMuted));
                inner.AddView(subView);
                card.AddView(inner);
                var capturedPrompt = item.PromptKey;
                card.Click += (_, _) => _ = SendAsync(L.T(capturedPrompt));
                row.AddView(card);
            }
            hero.AddView(row);
        }

        // Unconfigured AI Callout Card (clickable -> AiProvidersActivity)
        var warnCard = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(8),
            },
            Radius = 12 * dp,
            CardElevation = 0,
            StrokeWidth = Math.Max(1, Dp(1)),
            StrokeColor = ColorWarnBorder,
            Visibility = Model.Ai.HasKey ? ViewStates.Gone : ViewStates.Visible,
            Clickable = true,
            Focusable = true,
        };
        warnCard.SetCardBackgroundColor(new Color(ColorWarnBg));
        var warnBox = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        warnBox.SetGravity(GravityFlags.CenterVertical);
        warnBox.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
        var warnText = new TextView(this)
        {
            Text = L.T("尚未配置 AI 大模型，点击前往「AI 服务」设置"),
            TextSize = 12.5f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        warnText.SetTextColor(new Color(ColorWarnText));
        var warnArrow = new TextView(this) { Text = L.T("去配置 →"), TextSize = 12.5f };
        warnArrow.SetTypeface(null, TypefaceStyle.Bold);
        warnArrow.SetTextColor(new Color(ColorPrimary));
        warnBox.AddView(warnText);
        warnBox.AddView(warnArrow);
        warnCard.AddView(warnBox);
        warnCard.Click += (_, _) => StartActivity(AiProvidersActivity.CreateIntent(this));
        noKeyBanner = warnCard;
        hero.AddView(warnCard);

        return hero;
    }

    private void RefreshSubtitle(Session session)
    {
        if (subTitle == null) return;
        if (groupScope && !string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            subTitle.Text = L.F("分组「{0}」· 共 {1} 场会议跨会问答", groupName, GroupSessions().Count);
            return;
        }
        subTitle.Text = $"{session.StartedAt.ToLocalTime():MM-dd HH:mm} · {L.F("{0} 句逐字稿", session.Lines.Count)}";
    }

    private void RenderScopeToggle(float dp)
    {
        if (scopeToggle == null) return;
        var count = GroupSessions().Count;
        scopeToggle.Text = groupScope ? L.F("同分组 ({0})", count) : L.T("仅本场");
        scopeToggle.SetTextColor(new Color(groupScope ? ColorPrimary : ColorMuted));
        scopeToggle.Background = LiveNotesViewBuilder.MakeRounded(groupScope ? ColorPrimarySoft : ColorGround, 12 * dp);
    }

    private List<Session> GroupSessions()
    {
        if (string.IsNullOrEmpty(groupId)) return [];
        return Model.Store.All
            .Where(s => !Model.Store.IsArchived(s.Id) && Model.Store.GroupOf(s.Id) == groupId)
            .Select(s => Model.Store.Snapshot(s.Id) ?? s)
            .ToList();
    }

    private View MakeDivider()
    {
        var v = new View(this) { LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1))) };
        v.SetBackgroundColor(new Color(ColorLine));
        return v;
    }

    private async Task SendAsync(string raw)
    {
        var q = (raw ?? "").Trim();
        if (busy || q.Length == 0 || IsFinishing || IsDestroyed) return;
        if (!Model.Ai.HasKey)
        {
            ShowStatus(L.T("请先在「设置 › AI 服务」配置大模型。"));
            return;
        }

        busy = true;
        if (sendBtn != null) sendBtn.Enabled = false;
        if (inputBox != null) inputBox.Text = "";
        if (emptyHero != null) emptyHero.Visibility = ViewStates.Gone;
        if (chatList != null) chatList.Visibility = ViewStates.Visible;
        ShowStatus(L.T("AI 正在阅读会议内容并整理回答…"));
        AppendUserBubble(q);

        try
        {
            string answer;
            if (groupScope && !string.IsNullOrEmpty(groupId))
            {
                var sessions = GroupSessions();
                if (sessions.Count == 0 && Model.Store.Snapshot(sessionId) is { } single) sessions = [single];
                answer = await MeetingQa.AskGroupAsync(Model.Ai, sessions, groupName ?? "", q, history, Model.Settings.SpeakerDisplay);
            }
            else
            {
                var snap = Model.Store.Snapshot(sessionId);
                if (snap == null) { ShowStatus(L.T("会议不存在或已被删除")); return; }
                answer = await MeetingQa.AskSessionAsync(Model.Ai, snap, q, history, Model.Settings.SpeakerDisplay);
            }

            if (IsFinishing || IsDestroyed) return;
            history.Add(new QaTurn(q, answer, DateTime.UtcNow));
            AppendAssistantCard(answer);
            if (statusText != null) statusText.Visibility = ViewStates.Gone;
        }
        catch (AiException ex)
        {
            ShowStatus(ex.Failure switch
            {
                AiFailure.InvalidKey => L.T("AI 服务的 key 不可用，请到设置里检查。"),
                AiFailure.Forbidden => AiClient.FormatForbiddenError(ex.Detail),
                AiFailure.RateLimited => L.T("请求有点频繁，稍等几秒再试。"),
                _ => L.T("这次没连上 AI 服务，请稍后再试。"),
            });
        }
        catch (Exception ex)
        {
            Log.Debug($"qa: failed ({ex.GetType().Name})");
            ShowStatus(L.T("回答失败，请稍后再试。"));
        }
        finally
        {
            busy = false;
            if (!IsFinishing && !IsDestroyed && sendBtn != null) sendBtn.Enabled = true;
        }
    }

    private void ShowStatus(string text)
    {
        if (statusText == null || IsFinishing || IsDestroyed) return;
        statusText.Text = text;
        statusText.Visibility = ViewStates.Visible;
    }

    private void AppendUserBubble(string text)
    {
        if (chatList == null) return;
        var dp = Resources!.DisplayMetrics!.Density;
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = 14f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                Gravity = GravityFlags.End,
                LeftMargin = Dp(48),
                BottomMargin = Dp(12),
            },
        };
        tv.SetTextColor(Color.White);
        tv.SetPadding(Dp(14), Dp(9), Dp(14), Dp(9));
        tv.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimary, 15 * dp);
        chatList.AddView(tv);
        chatScroll?.Post(() => chatScroll?.FullScroll(FocusSearchDirection.Down));
    }

    private void AppendAssistantCard(string answer)
    {
        if (chatList == null) return;
        var dp = Resources!.DisplayMetrics!.Density;
        var card = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Dp(20),
                BottomMargin = Dp(14),
            },
            Radius = 14 * dp,
            CardElevation = 0,
            StrokeWidth = Math.Max(1, Dp(1)),
            StrokeColor = ColorLine,
            Clickable = true,
            Focusable = true,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));

        var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
        box.SetPadding(Dp(14), Dp(11), Dp(14), Dp(12));

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var modelTv = new TextView(this)
        {
            Text = $"✦  {Model.Ai.Describe}",
            TextSize = 11.5f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        modelTv.SetTextColor(new Color(ColorPrimary));
        modelTv.SetTypeface(null, TypefaceStyle.Bold);
        var copyHint = new TextView(this) { Text = L.T("点按复制"), TextSize = 11f };
        copyHint.SetTextColor(new Color(ColorMuted));
        head.AddView(modelTv);
        head.AddView(copyHint);
        box.AddView(head);

        var tv = new TextView(this)
        {
            Text = answer,
            TextSize = 14f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(6),
            },
        };
        tv.SetTextColor(new Color(ColorInk));
        tv.SetLineSpacing(0f, 1.38f);
        box.AddView(tv);
        card.AddView(box);

        card.Click += (_, _) =>
        {
            var cm = GetSystemService(ClipboardService) as Android.Content.ClipboardManager;
            if (cm != null)
            {
                cm.PrimaryClip = ClipData.NewPlainText("HuiYi QA", answer);
                Toast.MakeText(this, L.T("✓ 已复制"), ToastLength.Short)?.Show();
            }
        };
        chatList.AddView(card);
        chatScroll?.Post(() => chatScroll?.FullScroll(FocusSearchDirection.Down));
    }

    private sealed class InsetListener(View topBar, int baseTopPad, View dock, int baseBottomPad)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets != null)
            {
                var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.Ime());
                if (bars != null)
                {
                    topBar.SetPadding(topBar.PaddingLeft, baseTopPad + bars.Top, topBar.PaddingRight, topBar.PaddingBottom);
                    dock.SetPadding(dock.PaddingLeft, dock.PaddingTop, dock.PaddingRight, baseBottomPad + bars.Bottom);
                }
            }
            return insets;
        }
    }
}
