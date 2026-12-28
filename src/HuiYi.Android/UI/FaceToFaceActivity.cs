using Android;
using Android.Animation;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.Content;
using HuiYi.App.Core;
using HuiYi.Localization;
using HuiYi.Speak;
using HuiYi.Speech;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// 面对面翻译: two-person mobile translator supporting switchable Airy Slate Dialogue (C)
/// and 180° Symmetrical Face-to-Face Split (A) modes over the same shared conversation state.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.FaceToFaceActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.FaceToFaceActivity")]
public sealed class FaceToFaceActivity : AppCompatActivity
{
    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorPrimaryBubble => AppColors.PrimarySoft();
    private static int ColorPrimaryBubbleStroke => AppColors.PrimaryBorder();
    private static int ColorGreen => AppColors.OnAir();
    private static int ColorGreenInk => AppColors.OnAirInk();
    private static int ColorGreenSoft => AppColors.OnAirSoft();
    private static int ColorGreenChip => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();

    private const int MicRequest = 41;
    private const string PrefsName = "huiyi_f2f";
    private const string KeySplitMode = "split_mode";

    /// "Hold to talk" in the other person's language: their button speaks to them, not to me.
    private static readonly Dictionary<string, string> HoldToTalk = new()
    {
        ["zh-CN"] = "按住说话",
        ["zh-TW"] = "按住說話",
        ["en"] = "Hold to talk",
        ["ja"] = "押したまま話す",
        ["ko"] = "누른 채로 말하기",
        ["ru"] = "Удерживайте и говорите",
        ["es"] = "Mantén pulsado para hablar",
        ["fr"] = "Maintenez pour parler",
        ["de"] = "Gedrückt halten und sprechen",
        ["pt"] = "Segure para falar",
    };

    private static readonly Dictionary<string, string> ReplayLabel = new()
    {
        ["zh-CN"] = "再播一遍",
        ["zh-TW"] = "再播一遍",
        ["en"] = "Replay",
        ["ja"] = "もう一度再生",
        ["ko"] = "다시 듣기",
        ["ru"] = "Повторить",
        ["es"] = "Repetir",
        ["fr"] = "Réécouter",
        ["de"] = "Nochmal",
        ["pt"] = "Repetir",
    };

    private static readonly Dictionary<string, string> ReadyPrompt = new()
    {
        ["zh-CN"] = "按住绿色按钮说话",
        ["zh-TW"] = "按住綠色按鈕說話",
        ["en"] = "Hold the green button below to speak",
        ["ja"] = "下の緑のボタンを長押しして話してください",
        ["ko"] = "아래 초록 버튼을 누른 채로 말씀하세요",
        ["ru"] = "Удерживайте зелёную кнопку, чтобы говорить",
        ["es"] = "Mantén el botón verde para hablar",
        ["fr"] = "Maintenez le bouton vert pour parler",
        ["de"] = "Grüne Taste gedrückt halten zum Sprechen",
        ["pt"] = "Segure o botão verde para falar",
    };

    private sealed record Turn(bool IsMine, string Src, string SrcLang, string Dst, string DstLang);

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private readonly List<Turn> turns = [];
    private bool splitMode;
    private bool held;
    private bool warmingUp;
    private bool turnIsMine;
    private bool isResumed;
    private AnimatorSet? pulseAnim;
    private View? pulsedHalo;

    // Shared header & banner
    private View? topBar;
    private TextView? titleText, speedBtn, splitToggleText, modelHint;
    private ImageView? splitToggleIcon;
    private ImageButton? backBtn, clearBtn;
    private View? splitToggle, modelHintCard;

    // Mode C views
    private View? chatModeView, chatMinePill, chatTheirWrap, emptyCard, emptyIconWrap, chatStatusDot;
    private ScrollView? chatScroll;
    private LinearLayout? conversation;
    private TextView? chatMineRole, chatMineLang, chatTheirRole, chatTheirLang, emptyTitle, emptySub, chatStatus;
    private View? chatMineBtn, chatMineHalo, chatMineCore, chatTheirBtn, chatTheirHalo, chatTheirCore;
    private TextView? chatMineTitle, chatMineSub, chatTheirTitle, chatTheirSub;

    // Mode A views
    private View? splitModeView, splitStatusDot;
    private TextView? splitStatus;
    private TextView? splitTheirChip, splitTheirReplayText, splitTheirMain, splitTheirSub, splitTheirBtnText;
    private TextView? splitMineChip, splitMineReplayText, splitMineMain, splitMineSub, splitMineBtnText;
    private View? splitTheirReplay, splitTheirContent, splitTheirBtn;
    private View? splitMineReplay, splitMineContent, splitMineBtn;
    private ImageView? splitTheirReplayIcon, splitMineReplayIcon;

    public static Intent CreateIntent(Context context) => new(context, typeof(FaceToFaceActivity));

    private string Mine => Languages.MyLanguage(AndroidAppModel.SystemLanguages());

    /// The other person's language: the 同声传译 target when one is chosen, else the usual opposite of mine.
    private string Theirs
    {
        get
        {
            var t = SpeakEngine.ResolveTarget(Model.Settings.SpeakTarget, null, AndroidAppModel.SystemLanguages());
            return Languages.SameLanguage(t, Mine) ? (Mine.StartsWith("zh") ? "en" : "zh-CN") : t;
        }
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        splitMode = GetSharedPreferences(PrefsName, FileCreationMode.Private)?.GetBoolean(KeySplitMode, false) ?? false;

        SetContentView(Resource.Layout.activity_face_to_face);
        BindViews();
        WireEvents();
        ApplyStaticVisuals();
        ApplyMode();
        RenderLanguages();
        RenderSpeed();
        RenderEmptyAndClear();
        RenderSplitPanels();
        RenderStatus();
        _ = WarmUpEnginesAsync();
    }

    /// Pre-loads on-device ASR and initializes Android TextToSpeech on page entry so the first press has zero cold-start delay.
    private async Task WarmUpEnginesAsync()
    {
        if (Model.Speak != null || !Model.ModelsReady || IsFinishing || IsDestroyed) return;
        warmingUp = true;
        RenderStatus();
        try { await Model.EnsureEnginesAsync(); }
        catch { }
        finally
        {
            warmingUp = false;
            if (!IsFinishing && !IsDestroyed) RenderStatus();
        }
    }

    protected override void OnStart()
    {
        base.OnStart();
        Model.StateChanged += OnModelStateChanged;
        Model.SpeakChanged += RenderStatus;
        Model.Spoke += OnSpoke;
        RenderStatus();
    }

    protected override void OnResume()
    {
        base.OnResume();
        isResumed = true;
        SyncKeepScreenOn();
    }

    protected override void OnStop()
    {
        Model.StateChanged -= OnModelStateChanged;
        Model.SpeakChanged -= RenderStatus;
        Model.Spoke -= OnSpoke;
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        base.OnStop();
    }

    protected override void OnPause()
    {
        isResumed = false;
        EndHold();
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        StopPulse();
        base.OnDestroy();
    }

    private void OnModelStateChanged() => Model.Ui(SyncKeepScreenOn);

    private void SyncKeepScreenOn()
    {
        if (IsDestroyed || IsFinishing || Window == null) return;
        if (isResumed && Model.Settings.KeepScreenOn)
            Window.AddFlags(WindowManagerFlags.KeepScreenOn);
        else
            Window.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    private int Dp(float value) => (int)Math.Round(value * Resources!.DisplayMetrics!.Density);

    private static GradientDrawable Round(int color, float radius, int stroke = 0, int strokeColor = 0)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadius(radius);
        if (stroke > 0) d.SetStroke(stroke, new Color(strokeColor));
        return d;
    }

    private static GradientDrawable AsymmetricBubble(int color, float outer, float tail, bool rightTail, int stroke = 0, int strokeColor = 0)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadii(rightTail
            ? [outer, outer, outer, outer, tail, tail, outer, outer]
            : [outer, outer, outer, outer, outer, outer, tail, tail]);
        if (stroke > 0) d.SetStroke(stroke, new Color(strokeColor));
        return d;
    }

    private void BindViews()
    {
        topBar = FindViewById(Resource.Id.f2fTopBar);
        backBtn = FindViewById<ImageButton>(Resource.Id.f2fBackBtn);
        titleText = FindViewById<TextView>(Resource.Id.f2fTitle);
        speedBtn = FindViewById<TextView>(Resource.Id.f2fSpeedBtn);
        splitToggle = FindViewById(Resource.Id.f2fSplitToggle);
        splitToggleIcon = FindViewById<ImageView>(Resource.Id.f2fSplitToggleIcon);
        splitToggleText = FindViewById<TextView>(Resource.Id.f2fSplitToggleText);
        clearBtn = FindViewById<ImageButton>(Resource.Id.f2fClearBtn);
        modelHintCard = FindViewById(Resource.Id.f2fModelHintCard);
        modelHint = FindViewById<TextView>(Resource.Id.f2fModelHint);

        // Mode C
        chatModeView = FindViewById(Resource.Id.f2fChatMode);
        chatMinePill = FindViewById(Resource.Id.f2fChatMinePill);
        chatMineRole = FindViewById<TextView>(Resource.Id.f2fChatMineRole);
        chatMineLang = FindViewById<TextView>(Resource.Id.f2fChatMineLang);
        chatTheirWrap = FindViewById(Resource.Id.f2fChatTheirWrap);
        chatTheirRole = FindViewById<TextView>(Resource.Id.f2fChatTheirRole);
        chatTheirLang = FindViewById<TextView>(Resource.Id.f2fChatTheirLang);
        chatScroll = FindViewById<ScrollView>(Resource.Id.f2fChatScroll);
        emptyCard = FindViewById(Resource.Id.f2fEmptyCard);
        emptyIconWrap = FindViewById(Resource.Id.f2fEmptyIconWrap);
        emptyTitle = FindViewById<TextView>(Resource.Id.f2fEmptyTitle);
        emptySub = FindViewById<TextView>(Resource.Id.f2fEmptySub);
        conversation = FindViewById<LinearLayout>(Resource.Id.f2fConversation);
        chatStatusDot = FindViewById(Resource.Id.f2fChatStatusDot);
        chatStatus = FindViewById<TextView>(Resource.Id.f2fChatStatus);
        chatMineBtn = FindViewById(Resource.Id.f2fChatMineBtn);
        chatMineHalo = FindViewById(Resource.Id.f2fChatMineHalo);
        chatMineCore = FindViewById(Resource.Id.f2fChatMineCore);
        chatMineTitle = FindViewById<TextView>(Resource.Id.f2fChatMineTitle);
        chatMineSub = FindViewById<TextView>(Resource.Id.f2fChatMineSub);
        chatTheirBtn = FindViewById(Resource.Id.f2fChatTheirBtn);
        chatTheirHalo = FindViewById(Resource.Id.f2fChatTheirHalo);
        chatTheirCore = FindViewById(Resource.Id.f2fChatTheirCore);
        chatTheirTitle = FindViewById<TextView>(Resource.Id.f2fChatTheirTitle);
        chatTheirSub = FindViewById<TextView>(Resource.Id.f2fChatTheirSub);

        // Mode A
        splitModeView = FindViewById(Resource.Id.f2fSplitMode);
        splitStatusDot = FindViewById(Resource.Id.f2fSplitStatusDot);
        splitStatus = FindViewById<TextView>(Resource.Id.f2fSplitStatus);
        splitTheirChip = FindViewById<TextView>(Resource.Id.f2fSplitTheirChip);
        splitTheirReplay = FindViewById(Resource.Id.f2fSplitTheirReplay);
        splitTheirReplayIcon = FindViewById<ImageView>(Resource.Id.f2fSplitTheirReplayIcon);
        splitTheirReplayText = FindViewById<TextView>(Resource.Id.f2fSplitTheirReplayText);
        splitTheirContent = FindViewById(Resource.Id.f2fSplitTheirContent);
        splitTheirMain = FindViewById<TextView>(Resource.Id.f2fSplitTheirMain);
        splitTheirSub = FindViewById<TextView>(Resource.Id.f2fSplitTheirSub);
        splitTheirBtn = FindViewById(Resource.Id.f2fSplitTheirBtn);
        splitTheirBtnText = FindViewById<TextView>(Resource.Id.f2fSplitTheirBtnText);

        splitMineChip = FindViewById<TextView>(Resource.Id.f2fSplitMineChip);
        splitMineReplay = FindViewById(Resource.Id.f2fSplitMineReplay);
        splitMineReplayIcon = FindViewById<ImageView>(Resource.Id.f2fSplitMineReplayIcon);
        splitMineReplayText = FindViewById<TextView>(Resource.Id.f2fSplitMineReplayText);
        splitMineContent = FindViewById(Resource.Id.f2fSplitMineContent);
        splitMineMain = FindViewById<TextView>(Resource.Id.f2fSplitMineMain);
        splitMineSub = FindViewById<TextView>(Resource.Id.f2fSplitMineSub);
        splitMineBtn = FindViewById(Resource.Id.f2fSplitMineBtn);
        splitMineBtnText = FindViewById<TextView>(Resource.Id.f2fSplitMineBtnText);
    }

    private void ApplyStaticVisuals()
    {
        backBtn!.ContentDescription = L.T("返回");
        clearBtn!.ContentDescription = L.T("清空对话");
        titleText!.Text = L.T("面对面翻译");

        chatMineRole!.Text = L.T("我的语言");
        chatTheirRole!.Text = L.T("对方语言");
        emptyTitle!.Text = L.T("按住下方麦克风开始对话");
        emptySub!.Text = L.T("松开后手机自动外放译文，点击任意对话气泡可再播一遍；放桌上聊时可点右上角切换面对面分屏。");

        chatMinePill!.Background = Round(ColorPrimarySoft, Dp(11));
        chatTheirWrap!.Background = Round(ColorGreenSoft, Dp(11));
        emptyIconWrap!.Background = Round(ColorPrimarySoft, Dp(16));

        splitTheirChip!.Background = Round(ColorGreenChip, Dp(18));
        splitMineChip!.Background = Round(ColorPrimarySoft, Dp(18));
        splitTheirReplay!.Background = Round(AppColors.Surface(this), Dp(18), Dp(1), ColorLine);
        splitMineReplay!.Background = Round(AppColors.Surface(this), Dp(18), Dp(1), ColorLine);
        splitTheirReplayIcon!.SetColorFilter(new Color(ColorGreenInk));
        splitMineReplayIcon!.SetColorFilter(new Color(ColorPrimary));
    }

    private void WireEvents()
    {
        backBtn!.Click += (_, _) => Finish();
        speedBtn!.Click += (_, _) => PickSpeed();
        clearBtn!.Click += (_, _) => ClearConversation();
        splitToggle!.Click += (_, _) => ToggleSplitMode();

        chatTheirWrap!.Click += (_, _) => PickTheirLanguage();
        splitTheirChip!.Click += (_, _) => PickTheirLanguage();

        WireHoldTouch(chatMineBtn!, mine: true);
        WireHoldTouch(chatTheirBtn!, mine: false);
        WireHoldTouch(splitMineBtn!, mine: true);
        WireHoldTouch(splitTheirBtn!, mine: false);

        splitTheirReplay!.Click += (_, _) => ReplayLatestForSide(forTheirHalf: true);
        splitTheirContent!.Click += (_, _) => ReplayLatestForSide(forTheirHalf: true);
        splitMineReplay!.Click += (_, _) => ReplayLatestForSide(forTheirHalf: false);
        splitMineContent!.Click += (_, _) => ReplayLatestForSide(forTheirHalf: false);
    }

    private void WireHoldTouch(View button, bool mine)
    {
        button.Touch += (_, e) =>
        {
            switch (e.Event?.ActionMasked)
            {
                case MotionEventActions.Down:
                    BeginHold(mine);
                    break;
                case MotionEventActions.Up:
                case MotionEventActions.Cancel:
                    EndHold();
                    break;
            }
            e.Handled = true;
        };
    }

    private void ToggleSplitMode()
    {
        if (held) EndHold();
        splitMode = !splitMode;
        GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()?.PutBoolean(KeySplitMode, splitMode)?.Apply();
        ApplyMode();
        RenderSplitPanels();
        if (!splitMode && turns.Count > 0)
            chatScroll?.Post(() => chatScroll.FullScroll(FocusSearchDirection.Down));
    }

    private void ApplyMode()
    {
        chatModeView!.Visibility = splitMode ? ViewStates.Gone : ViewStates.Visible;
        splitModeView!.Visibility = splitMode ? ViewStates.Visible : ViewStates.Gone;

        topBar!.SetBackgroundColor(new Color(splitMode ? AppColors.Surface(this) : ColorGround));
        splitToggle!.Background = splitMode
            ? Round(ColorPrimary, Dp(18))
            : Round(ColorPrimarySoft, Dp(18));
        splitToggleText!.Text = splitMode ? L.T("分屏 · 已开启") : L.T("分屏");
        splitToggleText.SetTextColor(splitMode ? Color.White : new Color(ColorPrimary));
        splitToggleIcon!.SetColorFilter(splitMode ? Color.White : new Color(ColorPrimary));
    }

    private void ClearConversation()
    {
        if (turns.Count == 0) return;
        turns.Clear();
        conversation!.RemoveAllViews();
        RenderEmptyAndClear();
        RenderSplitPanels();
    }

    private void RenderEmptyAndClear()
    {
        var hasTurns = turns.Count > 0;
        emptyCard!.Visibility = hasTurns ? ViewStates.Gone : ViewStates.Visible;
        clearBtn!.Enabled = hasTurns;
        clearBtn.Alpha = hasTurns ? 1f : 0.32f;
    }

    private void RenderLanguages()
    {
        var mine = Mine;
        var theirs = Theirs;
        var mineName = Languages.ChineseName(mine);
        var theirName = Languages.TargetName(theirs);
        var theirHold = HoldToTalk.GetValueOrDefault(theirs, "Hold to talk");

        // Mode C
        chatMineLang!.Text = mineName;
        chatTheirLang!.Text = theirName + " ▾";
        chatMineTitle!.Text = L.T("我说");
        chatMineSub!.Text = L.F("按住说{0}", mineName);
        chatTheirTitle!.Text = theirName;
        chatTheirSub!.Text = theirHold;
        chatMineBtn!.ContentDescription = L.F("按住说{0}", mineName);
        chatTheirBtn!.ContentDescription = $"{theirName}, {theirHold}";

        // Mode A
        splitMineChip!.Text = L.F("我 · {0}", mineName);
        splitTheirChip!.Text = theirName + " ▾";
        splitMineReplayText!.Text = L.T("再播一遍");
        splitTheirReplayText!.Text = ReplayLabel.GetValueOrDefault(theirs, "Replay");
        splitMineBtnText!.Text = L.F("按住说{0}", mineName);
        splitTheirBtnText!.Text = $"{theirHold} · {theirName}";
        splitMineBtn!.ContentDescription = L.F("按住说{0}", mineName);
        splitTheirBtn!.ContentDescription = $"{theirHold}, {theirName}";

        // SenseVoice hears five languages; the other person's may need Whisper.
        var hears = Model.Settings.UseRemoteAsr || AsrModels.IsWhisper(Model.ActiveAsrModel)
            || Languages.Source.Any(l => Languages.SameLanguage(l.Code, theirs));
        modelHint!.Text = hears ? "" : L.F("当前识别模型听不懂{0}：对方说话前，在「设置 › 语音识别模型」里换成 Whisper", Languages.ChineseName(theirs));
        modelHintCard!.Visibility = hears ? ViewStates.Gone : ViewStates.Visible;

        RenderSplitPanels();
    }

    private void RenderSpeed()
    {
        if (speedBtn == null) return;
        var level = AppSettings.ClampSpeakSpeed(Model.Settings.SpeakSpeed);
        var rate = AppSettings.SpeakSpeedRate(level);
        speedBtn.Text = $"{rate:0.##}x";
        speedBtn.ContentDescription = L.F("播报语速：{0}", $"{rate:0.##}x");
        speedBtn.Background = level == 3
            ? Round(AppColors.Surface(this), Dp(18), Dp(1), ColorLine)
            : Round(ColorPrimarySoft, Dp(18));
        speedBtn.SetTextColor(new Color(level == 3 ? ColorMuted : ColorPrimary));
    }

    private void PickSpeed()
    {
        var current = AppSettings.ClampSpeakSpeed(Model.Settings.SpeakSpeed);
        string[] labels =
        [
            L.T("1 档 · 很慢 (0.75x)"),
            L.T("2 档 · 较慢 (0.88x)"),
            L.T("3 档 · 标准 (1.0x)"),
            L.T("4 档 · 较快 (1.15x)"),
            L.T("5 档 · 很快 (1.30x)"),
        ];
        new AlertDialog.Builder(this)
            .SetTitle(L.T("播报语速"))!
            .SetSingleChoiceItems(labels, current - 1, (sender, e) =>
            {
                if (e.Which >= 0 && e.Which < 5)
                {
                    Model.Settings.SpeakSpeed = e.Which + 1;
                    Model.Settings.Save();
                    RenderSpeed();
                }
                (sender as IDialogInterface)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void PickTheirLanguage()
    {
        var mine = Mine;
        var current = Theirs;
        var choices = Languages.Target.Where(l => !Languages.SameLanguage(l.Code, mine)).ToList();
        var names = choices.Select(c => c.Name).ToArray();
        var selectedIndex = choices.FindIndex(c => Languages.SameLanguage(c.Code, current));

        new AlertDialog.Builder(this)
            .SetTitle(L.T("选择对方语言"))!
            .SetSingleChoiceItems(names, selectedIndex, (sender, e) =>
            {
                if (e.Which >= 0 && e.Which < choices.Count)
                {
                    Model.Settings.SpeakTarget = choices[e.Which].Code;
                    Model.Settings.Save();
                    RenderLanguages();
                }
                (sender as IDialogInterface)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void BeginHold(bool mine)
    {
        if (held) return;
        if (Model.IsListening)
        {
            Toast.MakeText(this, L.T("会议正在记录：结束会议后再用面对面翻译"), ToastLength.Short)?.Show();
            return;
        }
        if (ContextCompat.CheckSelfPermission(this, Manifest.Permission.RecordAudio) != Permission.Granted)
        {
            RequestPermissions([Manifest.Permission.RecordAudio], MicRequest);
            return;
        }
        if (Model.Speak is { Status: not SpeakEngine.State.Idle }) return;

        held = true;
        turnIsMine = mine;

        // Tactile press state across both modes
        if (mine)
        {
            chatMineCore!.SetBackgroundResource(Resource.Drawable.bg_f2f_mic_core_mine_pressed);
            chatMineCore.ScaleX = chatMineCore.ScaleY = 0.94f;
            splitMineBtn!.SetBackgroundResource(Resource.Drawable.bg_f2f_pill_mine_pressed);
            splitMineBtn.ScaleX = splitMineBtn.ScaleY = 0.98f;
            StartPulse(chatMineHalo!);
        }
        else
        {
            chatTheirCore!.SetBackgroundResource(Resource.Drawable.bg_f2f_mic_core_their_pressed);
            chatTheirCore.ScaleX = chatTheirCore.ScaleY = 0.94f;
            splitTheirBtn!.SetBackgroundResource(Resource.Drawable.bg_f2f_pill_their_pressed);
            splitTheirBtn.ScaleX = splitTheirBtn.ScaleY = 0.98f;
            StartPulse(chatTheirHalo!);
        }

        (splitMode ? (mine ? splitMineBtn : splitTheirBtn) : (mine ? chatMineBtn : chatTheirBtn))!
            .PerformHapticFeedback(FeedbackConstants.VirtualKey);
        _ = PressWhenReady(mine);
        RenderStatus();
    }

    private async Task PressWhenReady(bool mine)
    {
        if (Model.Speak == null)
        {
            if (!Model.ModelsReady)
            {
                Toast.MakeText(this, L.T("请先完成识别模型下载"), ToastLength.Short)?.Show();
                EndHold();
                return;
            }
            SetStatusDisplay(ColorPrimary, L.T("正在加载识别模型…"));
            if (!await Model.EnsureEnginesAsync())
            {
                EndHold();
                return;
            }
        }
        if (!held || Model.Speak == null) return;
        Model.Speak.Press(mine ? Theirs : Mine);
        RenderStatus();
    }

    private void EndHold()
    {
        if (!held) return;
        held = false;
        StopPulse();

        chatMineCore!.SetBackgroundResource(Resource.Drawable.bg_f2f_mic_core_mine);
        chatTheirCore!.SetBackgroundResource(Resource.Drawable.bg_f2f_mic_core_their);
        chatMineCore.ScaleX = chatMineCore.ScaleY = 1f;
        chatTheirCore.ScaleX = chatTheirCore.ScaleY = 1f;

        splitMineBtn!.SetBackgroundResource(Resource.Drawable.bg_f2f_pill_mine);
        splitTheirBtn!.SetBackgroundResource(Resource.Drawable.bg_f2f_pill_their);
        splitMineBtn.ScaleX = splitMineBtn.ScaleY = 1f;
        splitTheirBtn.ScaleX = splitTheirBtn.ScaleY = 1f;

        Model.Speak?.Release();
        RenderStatus();
    }

    private void StartPulse(View halo)
    {
        StopPulse();
        if (!ValueAnimator.AreAnimatorsEnabled()) return;
        pulsedHalo = halo;
        var sx = ObjectAnimator.OfFloat(halo, "scaleX", 1f, 1.15f)!;
        var sy = ObjectAnimator.OfFloat(halo, "scaleY", 1f, 1.15f)!;
        var a = ObjectAnimator.OfFloat(halo, "alpha", 1f, 0.45f)!;
        foreach (var anim in new[] { sx, sy, a })
        {
            anim.RepeatCount = ValueAnimator.Infinite;
            anim.RepeatMode = ValueAnimatorRepeatMode.Reverse;
            anim.SetDuration(650);
            anim.SetInterpolator(new AccelerateDecelerateInterpolator());
        }
        pulseAnim = new AnimatorSet();
        pulseAnim.PlayTogether(sx, sy, a);
        pulseAnim.Start();
    }

    private void StopPulse()
    {
        pulseAnim?.Cancel();
        pulseAnim = null;
        if (pulsedHalo != null)
        {
            pulsedHalo.ScaleX = 1f;
            pulsedHalo.ScaleY = 1f;
            pulsedHalo.Alpha = 1f;
            pulsedHalo = null;
        }
    }

    private void SetStatusDisplay(int dotColor, string message, bool emphasize = false)
    {
        var dot = Round(dotColor, Dp(4));
        chatStatusDot!.Background = dot;
        splitStatusDot!.Background = Round(dotColor, Dp(4));

        chatStatus!.Text = message;
        chatStatus.SetTextColor(new Color(emphasize ? dotColor : ColorMuted));
        splitStatus!.Text = message;
        splitStatus.SetTextColor(new Color(emphasize ? dotColor : ColorPrimary));
    }

    private void RenderStatus()
    {
        if (chatStatus == null || IsFinishing || IsDestroyed) return;
        SyncKeepScreenOn();
        var state = Model.Speak?.Status ?? SpeakEngine.State.Idle;
        switch (state)
        {
            case SpeakEngine.State.Recording:
                SetStatusDisplay(
                    turnIsMine ? ColorPrimary : ColorGreen,
                    turnIsMine ? L.T("正在听你说…松开就翻译") : L.T("正在听对方说…松开就翻译"),
                    emphasize: true);
                break;
            case SpeakEngine.State.Working:
                SetStatusDisplay(ColorWarn, L.T("正在翻译…"), emphasize: true);
                break;
            case SpeakEngine.State.Speaking:
                SetStatusDisplay(ColorPrimary, L.T("正在播报译文…"), emphasize: true);
                break;
            default:
                if (held)
                {
                    SetStatusDisplay(turnIsMine ? ColorPrimary : ColorGreen, L.T("正在准备…"), emphasize: true);
                }
                else if (warmingUp)
                {
                    SetStatusDisplay(ColorPrimary, L.T("正在准备识别模型…"), emphasize: true);
                }
                else
                {
                    chatStatusDot!.Background = Round(ColorGreen, Dp(4));
                    chatStatus.Text = L.T("已就绪 · 按住说话，松开自动外放译文");
                    chatStatus.SetTextColor(new Color(ColorMuted));

                    splitStatusDot!.Background = Round(ColorPrimary, Dp(4));
                    splitStatus!.Text = L.T("松开即可播报译文 · 点击文案重播");
                    splitStatus.SetTextColor(new Color(ColorPrimary));
                }
                break;
        }

        var busy = state is SpeakEngine.State.Working or SpeakEngine.State.Speaking;
        var alpha = busy ? 0.55f : 1f;
        chatMineBtn!.Alpha = chatTheirBtn!.Alpha = alpha;
        splitMineBtn!.Alpha = splitTheirBtn!.Alpha = alpha;
    }

    private void OnSpoke(string src, string srcLang, string dst, string dstLang)
    {
        if (conversation == null || IsFinishing || IsDestroyed) return;
        var turn = new Turn(turnIsMine, src, srcLang, dst, dstLang);
        turns.Add(turn);
        AddChatCard(turn);
        RenderEmptyAndClear();
        RenderSplitPanels();
        if (!splitMode)
            chatScroll!.Post(() => chatScroll.FullScroll(FocusSearchDirection.Down));
    }

    private void AddChatCard(Turn turn)
    {
        var mine = turn.IsMine;
        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Clickable = true,
            Focusable = true,
            Elevation = Dp(1),
        };
        card.Background = AsymmetricBubble(
            mine ? ColorPrimaryBubble : AppColors.Surface(this),
            Dp(20),
            Dp(6),
            rightTail: mine,
            stroke: Dp(1),
            strokeColor: mine ? ColorPrimaryBubbleStroke : ColorLine);
        card.SetPadding(Dp(15), Dp(12), Dp(15), Dp(12));

        // Card header: direction pill + circular replay icon button
        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);

        var badgeText = mine
            ? L.F("我说 · 译为 {0}", Languages.TargetName(turn.DstLang))
            : L.F("对方 · 译为 {0}", Languages.ChineseName(turn.DstLang));
        var badge = new TextView(this) { Text = badgeText };
        badge.SetTextSize(Android.Util.ComplexUnitType.Sp, 11);
        badge.SetTextColor(new Color(mine ? ColorPrimary : ColorGreenInk));
        badge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        badge.Background = Round(mine ? Color.Argb(0x28, 0x7D, 0x88, 0xFF) : ColorGreenSoft, Dp(12));
        badge.SetPadding(Dp(9), Dp(3), Dp(9), Dp(3));
        header.AddView(badge);

        var spacer = new View(this);
        header.AddView(spacer, new LinearLayout.LayoutParams(0, 1, 1f));

        var playWrap = new FrameLayout(this)
        {
            Clickable = true,
            Focusable = true,
            ContentDescription = L.T("再播一遍"),
        };
        playWrap.Background = Round(AppColors.Surface(this), Dp(15), Dp(1), ColorLine);
        var playIcon = new ImageView(this) { ImportantForAccessibility = ImportantForAccessibility.No };
        playIcon.SetImageResource(Resource.Drawable.ic_f2f_volume);
        playIcon.SetColorFilter(new Color(mine ? ColorPrimary : ColorGreenInk));
        playWrap.AddView(playIcon, new FrameLayout.LayoutParams(Dp(15), Dp(15), GravityFlags.Center));
        playWrap.Click += (_, _) => Replay(turn);
        header.AddView(playWrap, new LinearLayout.LayoutParams(Dp(30), Dp(30)));
        card.AddView(header, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        // Primary translation text
        var dstView = new TextView(this) { Text = turn.Dst };
        dstView.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
        dstView.SetTextColor(new Color(ColorInk));
        dstView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        dstView.SetLineSpacing(Dp(3), 1f);
        dstView.SetPadding(0, Dp(8), 0, Dp(8));
        card.AddView(dstView);

        // Subtle divider + original text
        var divider = new View(this);
        divider.SetBackgroundColor(new Color(ColorLine));
        card.AddView(divider, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(1)));

        var srcView = new TextView(this) { Text = turn.Src };
        srcView.SetTextSize(Android.Util.ComplexUnitType.Sp, 13);
        srcView.SetTextColor(new Color(ColorMuted));
        srcView.SetLineSpacing(Dp(2), 1f);
        srcView.SetPadding(0, Dp(7), 0, 0);
        card.AddView(srcView);

        card.Click += (_, _) => Replay(turn);

        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = Dp(11),
            MarginStart = mine ? Dp(36) : 0,
            MarginEnd = mine ? 0 : Dp(36),
        };
        conversation!.AddView(card, lp);
    }

    private void RenderSplitPanels()
    {
        if (splitTheirMain == null || splitMineMain == null) return;
        // Top half (facing other person): latest turn spoken by ME (translated into their language)
        var forThem = turns.LastOrDefault(t => t.IsMine);
        if (forThem != null)
        {
            splitTheirMain.Text = forThem.Dst;
            splitTheirMain.SetTextColor(new Color(ColorInk));
            splitTheirMain.SetTextSize(Android.Util.ComplexUnitType.Sp, 22);
            splitTheirMain.Gravity = GravityFlags.Start;
            splitTheirSub!.Text = forThem.Src;
            splitTheirSub.Gravity = GravityFlags.Start;
            splitTheirReplay!.Visibility = ViewStates.Visible;
        }
        else
        {
            var theirs = Theirs;
            splitTheirMain.Text = Languages.TargetName(theirs);
            splitTheirMain.SetTextColor(new Color(ColorGreenInk));
            splitTheirMain.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
            splitTheirMain.Gravity = GravityFlags.CenterHorizontal;
            splitTheirSub!.Text = ReadyPrompt.GetValueOrDefault(theirs, "Hold the green button below to speak");
            splitTheirSub.Gravity = GravityFlags.CenterHorizontal;
            splitTheirReplay!.Visibility = ViewStates.Invisible;
        }

        // Bottom half (facing me): latest turn spoken by THEM (translated into my language)
        var forMe = turns.LastOrDefault(t => !t.IsMine);
        if (forMe != null)
        {
            splitMineMain.Text = forMe.Dst;
            splitMineMain.SetTextColor(new Color(ColorInk));
            splitMineMain.SetTextSize(Android.Util.ComplexUnitType.Sp, 22);
            splitMineMain.Gravity = GravityFlags.Start;
            splitMineSub!.Text = forMe.Src;
            splitMineSub.Gravity = GravityFlags.Start;
            splitMineReplay!.Visibility = ViewStates.Visible;
        }
        else
        {
            splitMineMain.Text = L.F("准备就绪 · {0}", Languages.ChineseName(Mine));
            splitMineMain.SetTextColor(new Color(ColorPrimary));
            splitMineMain.SetTextSize(Android.Util.ComplexUnitType.Sp, 17);
            splitMineMain.Gravity = GravityFlags.CenterHorizontal;
            splitMineSub!.Text = L.T("按住下方按钮说话，松开后自动播报译文");
            splitMineSub.Gravity = GravityFlags.CenterHorizontal;
            splitMineReplay!.Visibility = ViewStates.Invisible;
        }
    }

    private void ReplayLatestForSide(bool forTheirHalf)
    {
        var turn = turns.LastOrDefault(t => forTheirHalf ? t.IsMine : !t.IsMine);
        if (turn != null) Replay(turn);
    }

    private void Replay(Turn turn)
    {
        if (Model.Speak is { Status: SpeakEngine.State.Idle } speak)
            _ = speak.SayIntoRoom(turn.Dst, turn.DstLang);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, [GeneratedEnum] Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == MicRequest && grantResults.Length > 0 && grantResults[0] != Permission.Granted)
            Toast.MakeText(this, L.T("会译没有使用麦克风的权限：请在系统设置里允许会译使用麦克风"), ToastLength.Long)?.Show();
    }
}
