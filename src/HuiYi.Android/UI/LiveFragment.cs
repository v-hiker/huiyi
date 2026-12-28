using Android;
using Android.Animation;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using AndroidX.Core.Content;
using AndroidX.RecyclerView.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;
using HuiYi.App.Core;
using HuiYi.App.Platform;
using HuiYi.Localization;
using HuiYi.Speech;
using HuiYi.Sync;
using Fragment = AndroidX.Fragment.App.Fragment;
using Uri = Android.Net.Uri;

namespace HuiYi.App.UI;

/// Meeting tab fragment hosting both the light pre-meeting Ready state and the dark live panel (#1B1E2B).
[Register("io.github.lingyichen.huiyi.UI.LiveFragment")]
public sealed class LiveFragment : Fragment
{
    private const string StateShowNotes = "live_show_notes";
    private const string StateSelectedProject = "live_selected_project";
    private const string PermPrefsName = "huiyi_permission_state";
    private const string KeyAskedRecordAudio = "asked_record_audio";
    private const string KeyAskedPostNotifications = "asked_post_notifications";

    private static readonly int ColorNightRaised = Color.Rgb(0x25, 0x29, 0x39);
    private static readonly int ColorNightPill = Color.Rgb(0x2C, 0x31, 0x48);
    private static readonly int ColorNightBorder = Color.Rgb(0x33, 0x38, 0x4C);
    private static readonly int ColorNightText = Color.Rgb(0xE8, 0xEA, 0xF2);
    private static readonly int ColorNightMuted = Color.Rgb(0x8E, 0x94, 0xA8);
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorOnAirSoft => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorWarnSoft => AppColors.WarnSoft();
    private static int ColorDanger => AppColors.Danger();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorFaint => AppColors.Faint();
    private static int ColorSpeakerFallback => AppColors.Faint();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private readonly Handler tickHandler = new(Looper.MainLooper!);
    private Java.Lang.Runnable? tickRunnable;
    private ObjectAnimator? dotAnimator;
    private ActivityResultLauncher? permissionLauncher;
    private ActivityResultLauncher? snapshotPickerLauncher;
    private AndroidX.AppCompat.App.AlertDialog? activeDialog;
    private PopupWindow? endMeetingPopup;
    private object? endMeetingRun;

    // Ready state views
    private View? readyView;
    private MaterialCardView? readyPostProcessCard;
    private TextView? readyPostProcessText;
    private View? readyHeroMicWrap;
    private TextView? readyHeroTitle;
    private LinearLayout? readyStatusPill;
    private View? readyModelDot;
    private TextView? readyModelStatus;
    private TextView? readyModelDetail;
    private MaterialButton? readyModelActionBtn;
    private View? readyTileModel;
    private TextView? readyTileModelLabel;
    private TextView? readyTileModelValue;
    private View? readyTileModelDot;
    private TextView? readyTileModelState;
    private View? readyTileAi;
    private TextView? readyTileAiLabel;
    private TextView? readyTileAiValue;
    private View? readyTileAiDot;
    private TextView? readyTileAiState;
    private View? readyTileSync;
    private TextView? readyTileSyncLabel;
    private TextView? readyTileSyncValue;
    private View? readyTileSyncDot;
    private TextView? readyTileSyncState;
    private TextView? readyConfigHeader;
    private View? readyTemplateRow;
    private TextView? readyTemplateLabel;
    private TextView? readyTemplateValue;
    private TextView? readyTemplateDesc;
    private View? readyTranslateRow;
    private TextView? readyTranslateTitle;
    private TextView? readyTranslateSub;
    private MaterialSwitch? readyTranslateSwitch;
    private View? readySpeakersRow;
    private TextView? readySpeakersTitle;
    private TextView? readySpeakersSub;
    private MaterialSwitch? readySpeakersSwitch;
    private View? readyRecentCard;
    private TextView? readyRecentLabel;
    private TextView? readyRecentTitle;
    private TextView? readyRecentMeta;
    private string? recentSessionId;
    private LinearLayout? readyProjectRow;
    private TextView? readyProjectLabel;
    private Spinner? readyProjectSpinner;
    private MaterialButton? readyStartBtn;
    private MaterialButton? readyFaceToFaceBtn;
    private TextView? readyPrivacyHint;

    // Active meeting views
    private View? activeView;
    private LinearLayout? liveOnAirPill;
    private View? liveDot;
    private TextView? liveStateText;
    private TextView? liveClockText;
    private LinearLayout? liveTranslatePill;
    private TextView? liveTranslateLabel;
    private MaterialSwitch? liveTranslateSwitch;
    private MaterialButton? livePauseBtn;
    private MaterialButton? liveStopBtn;
    private TextView? liveMicBtn;
    private TextView? liveOverlayBtn;
    private LinearLayout? liveMicSilencedBadge;
    private View? liveMicSilencedDot;
    private TextView? liveMicSilencedText;
    private LinearLayout? liveEndBanner;
    private TextView? liveEndBannerText;
    private MaterialButton? liveKeepGoingBtn;
    private MaterialButton? liveEndNowBtn;
    private LinearLayout? liveSubTabGroup;
    private TextView? liveTabLines;
    private TextView? liveTabNotes;
    private TextView? liveScratchpadBtn;
    private TextView? liveSnapshotBtn;
    private TextView? liveFontSizeBtn;
    private TextView? liveNotesStateText;
    private View? liveLinesPane;
    private RecyclerView? liveLinesRecycler;
    private LinearLayoutManager? linesLayoutManager;
    private LiveLineAdapter? linesAdapter;
    private TextView? liveLinesEmptyHint;
    private View? liveNotesPane;
    private LinearLayout? liveNotesContainer;
    private LinearLayout? liveDraftBar;
    private View? liveDraftDot;
    private TextView? liveDraftWho;
    private TextView? liveDraftSrc;
    private TextView? liveDraftDst;

    private bool showNotes;
    private bool updatingUi;
    private bool startingMeeting;
    private bool isStarted;
    private bool pendingQuickStart;
    private bool pendingEnableOverlayOnResume;
    private bool autoFollow = true;
    private int linesScrollState = RecyclerView.ScrollStateIdle;
    private MeetingEndWatch.Pending? pendingEnd;
    private string? selectedProjectId;
    private List<(string? Id, string Label)> projectOptions = [];
    private string? projectOptionsKey;
    private bool updatingProjectSpinner;

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (savedInstanceState != null)
        {
            showNotes = savedInstanceState.GetBoolean(StateShowNotes, false);
            selectedProjectId = savedInstanceState.GetString(StateSelectedProject, null);
        }

        permissionLauncher = RegisterForActivityResult(
            new ActivityResultContracts.RequestMultiplePermissions(),
            new PermissionResultCallback(this));
        snapshotPickerLauncher = RegisterForActivityResult(
            new ActivityResultContracts.GetContent(),
            new SnapshotPickerCallback(this));
    }

    public override View? OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState) =>
        inflater.Inflate(Resource.Layout.fragment_live, container, false);

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        BindViews(view);
        StyleDrawables();
        SetupRecycler();
        WireEvents();
    }

    public override void OnStart()
    {
        base.OnStart();
        isStarted = true;
        SubscribeEvents(true);
        SyncAll();
    }

    /// Invoked by launcher shortcut / home-screen widget to start recording immediately once resumed.
    public void TriggerQuickStart()
    {
        if (Model.IsListening || startingMeeting) return;
        if (IsResumed && IsAdded)
        {
            pendingQuickStart = false;
            OnStartClicked();
        }
        else
        {
            pendingQuickStart = true;
        }
    }

    public override void OnResume()
    {
        base.OnResume();
        if (pendingEnableOverlayOnResume && IsAdded && Context != null)
        {
            pendingEnableOverlayOnResume = false;
            if (FloatingSubtitleOverlay.HasOverlayPermission(Context))
            {
                Model.Settings.AndroidFloatingSubtitles = true;
                Model.SaveSettings();
                FloatingSubtitleOverlay.ShowForSession();
            }
        }
        if (isStarted) SyncAll();
        if (pendingQuickStart && IsAdded)
        {
            pendingQuickStart = false;
            if (!Model.IsListening && !startingMeeting)
                OnStartClicked();
        }
    }

    public override void OnStop()
    {
        isStarted = false;
        SubscribeEvents(false);
        StopTickAndPulse();
        base.OnStop();
    }

    public override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(StateShowNotes, showNotes);
        if (!string.IsNullOrEmpty(selectedProjectId))
            outState.PutString(StateSelectedProject, selectedProjectId);
    }

    public override void OnDestroyView()
    {
        StopTickAndPulse();
        DismissEndMeetingDialog();
        activeDialog?.Dismiss();
        activeDialog = null;

        readyView = null;
        readyPostProcessCard = null;
        readyPostProcessText = null;
        readyHeroMicWrap = null;
        readyHeroTitle = null;
        readyStatusPill = null;
        readyModelDot = null;
        readyModelStatus = null;
        readyModelDetail = null;
        readyModelActionBtn = null;
        readyTileModel = null;
        readyTileModelLabel = null;
        readyTileModelValue = null;
        readyTileModelDot = null;
        readyTileModelState = null;
        readyTileAi = null;
        readyTileAiLabel = null;
        readyTileAiValue = null;
        readyTileAiDot = null;
        readyTileAiState = null;
        readyTileSync = null;
        readyTileSyncLabel = null;
        readyTileSyncValue = null;
        readyTileSyncDot = null;
        readyTileSyncState = null;
        readyConfigHeader = null;
        readyTemplateRow = null;
        readyTemplateLabel = null;
        readyTemplateValue = null;
        readyTemplateDesc = null;
        readyTranslateRow = null;
        readyTranslateTitle = null;
        readyTranslateSub = null;
        readyTranslateSwitch = null;
        readySpeakersRow = null;
        readySpeakersTitle = null;
        readySpeakersSub = null;
        readySpeakersSwitch = null;
        readyRecentCard = null;
        readyRecentLabel = null;
        readyRecentTitle = null;
        readyRecentMeta = null;
        recentSessionId = null;
        readyProjectRow = null;
        readyProjectLabel = null;
        readyProjectSpinner = null;
        projectOptionsKey = null;
        readyStartBtn = null;
        readyFaceToFaceBtn = null;
        readyPrivacyHint = null;

        activeView = null;
        liveOnAirPill = null;
        liveDot = null;
        liveStateText = null;
        liveClockText = null;
        liveTranslatePill = null;
        liveTranslateLabel = null;
        liveTranslateSwitch = null;
        livePauseBtn = null;
        liveStopBtn = null;
        liveMicBtn = null;
        liveOverlayBtn = null;
        liveMicSilencedBadge = null;
        liveMicSilencedDot = null;
        liveMicSilencedText = null;
        liveEndBanner = null;
        liveEndBannerText = null;
        liveKeepGoingBtn = null;
        liveEndNowBtn = null;
        liveSubTabGroup = null;
        liveTabLines = null;
        liveTabNotes = null;
        liveScratchpadBtn = null;
        liveSnapshotBtn = null;
        liveFontSizeBtn = null;
        liveNotesStateText = null;
        liveLinesPane = null;
        liveLinesRecycler = null;
        linesLayoutManager = null;
        linesAdapter = null;
        liveLinesEmptyHint = null;
        liveNotesPane = null;
        liveNotesContainer = null;
        liveDraftBar = null;
        liveDraftDot = null;
        liveDraftWho = null;
        liveDraftSrc = null;
        liveDraftDst = null;

        base.OnDestroyView();
    }

    public void RefreshLocalization()
    {
        if (!IsAdded || View == null) return;
        SyncAll();
    }

    private void BindViews(View root)
    {
        readyView = root.FindViewById<View>(Resource.Id.liveReadyView);
        readyPostProcessCard = root.FindViewById<MaterialCardView>(Resource.Id.readyPostProcessCard);
        readyPostProcessText = root.FindViewById<TextView>(Resource.Id.readyPostProcessText);
        readyHeroMicWrap = root.FindViewById<View>(Resource.Id.readyHeroMicWrap);
        readyHeroTitle = root.FindViewById<TextView>(Resource.Id.readyHeroTitle);
        readyStatusPill = root.FindViewById<LinearLayout>(Resource.Id.readyStatusPill);
        readyModelDot = root.FindViewById<View>(Resource.Id.readyModelDot);
        readyModelStatus = root.FindViewById<TextView>(Resource.Id.readyModelStatus);
        readyModelDetail = root.FindViewById<TextView>(Resource.Id.readyModelDetail);
        readyModelActionBtn = root.FindViewById<MaterialButton>(Resource.Id.readyModelActionBtn);
        readyTileModel = root.FindViewById<View>(Resource.Id.readyTileModel);
        readyTileModelLabel = root.FindViewById<TextView>(Resource.Id.readyTileModelLabel);
        readyTileModelValue = root.FindViewById<TextView>(Resource.Id.readyTileModelValue);
        readyTileModelDot = root.FindViewById<View>(Resource.Id.readyTileModelDot);
        readyTileModelState = root.FindViewById<TextView>(Resource.Id.readyTileModelState);
        readyTileAi = root.FindViewById<View>(Resource.Id.readyTileAi);
        readyTileAiLabel = root.FindViewById<TextView>(Resource.Id.readyTileAiLabel);
        readyTileAiValue = root.FindViewById<TextView>(Resource.Id.readyTileAiValue);
        readyTileAiDot = root.FindViewById<View>(Resource.Id.readyTileAiDot);
        readyTileAiState = root.FindViewById<TextView>(Resource.Id.readyTileAiState);
        readyTileSync = root.FindViewById<View>(Resource.Id.readyTileSync);
        readyTileSyncLabel = root.FindViewById<TextView>(Resource.Id.readyTileSyncLabel);
        readyTileSyncValue = root.FindViewById<TextView>(Resource.Id.readyTileSyncValue);
        readyTileSyncDot = root.FindViewById<View>(Resource.Id.readyTileSyncDot);
        readyTileSyncState = root.FindViewById<TextView>(Resource.Id.readyTileSyncState);
        readyConfigHeader = root.FindViewById<TextView>(Resource.Id.readyConfigHeader);
        readyTemplateRow = root.FindViewById<View>(Resource.Id.readyTemplateRow);
        readyTemplateLabel = root.FindViewById<TextView>(Resource.Id.readyTemplateLabel);
        readyTemplateValue = root.FindViewById<TextView>(Resource.Id.readyTemplateValue);
        readyTemplateDesc = root.FindViewById<TextView>(Resource.Id.readyTemplateDesc);
        readyTranslateRow = root.FindViewById<View>(Resource.Id.readyTranslateRow);
        readyTranslateTitle = root.FindViewById<TextView>(Resource.Id.readyTranslateTitle);
        readyTranslateSub = root.FindViewById<TextView>(Resource.Id.readyTranslateSub);
        readyTranslateSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.readyTranslateSwitch);
        readySpeakersRow = root.FindViewById<View>(Resource.Id.readySpeakersRow);
        readySpeakersTitle = root.FindViewById<TextView>(Resource.Id.readySpeakersTitle);
        readySpeakersSub = root.FindViewById<TextView>(Resource.Id.readySpeakersSub);
        readySpeakersSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.readySpeakersSwitch);
        readyRecentCard = root.FindViewById<View>(Resource.Id.readyRecentCard);
        readyRecentLabel = root.FindViewById<TextView>(Resource.Id.readyRecentLabel);
        readyRecentTitle = root.FindViewById<TextView>(Resource.Id.readyRecentTitle);
        readyRecentMeta = root.FindViewById<TextView>(Resource.Id.readyRecentMeta);
        readyProjectRow = root.FindViewById<LinearLayout>(Resource.Id.readyProjectRow);
        readyProjectLabel = root.FindViewById<TextView>(Resource.Id.readyProjectLabel);
        readyProjectSpinner = root.FindViewById<Spinner>(Resource.Id.readyProjectSpinner);
        readyStartBtn = root.FindViewById<MaterialButton>(Resource.Id.readyStartBtn);
        readyFaceToFaceBtn = root.FindViewById<MaterialButton>(Resource.Id.readyFaceToFaceBtn);
        readyPrivacyHint = root.FindViewById<TextView>(Resource.Id.readyPrivacyHint);

        activeView = root.FindViewById<View>(Resource.Id.liveActiveView);
        liveOnAirPill = root.FindViewById<LinearLayout>(Resource.Id.liveOnAirPill);
        liveDot = root.FindViewById<View>(Resource.Id.liveDot);
        liveStateText = root.FindViewById<TextView>(Resource.Id.liveStateText);
        liveClockText = root.FindViewById<TextView>(Resource.Id.liveClockText);
        liveTranslatePill = root.FindViewById<LinearLayout>(Resource.Id.liveTranslatePill);
        liveTranslateLabel = root.FindViewById<TextView>(Resource.Id.liveTranslateLabel);
        liveTranslateSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.liveTranslateSwitch);
        livePauseBtn = root.FindViewById<MaterialButton>(Resource.Id.livePauseBtn);
        liveStopBtn = root.FindViewById<MaterialButton>(Resource.Id.liveStopBtn);
        liveMicBtn = root.FindViewById<TextView>(Resource.Id.liveMicBtn);
        liveOverlayBtn = root.FindViewById<TextView>(Resource.Id.liveOverlayBtn);
        liveMicSilencedBadge = root.FindViewById<LinearLayout>(Resource.Id.liveMicSilencedBadge);
        liveMicSilencedDot = root.FindViewById<View>(Resource.Id.liveMicSilencedDot);
        liveMicSilencedText = root.FindViewById<TextView>(Resource.Id.liveMicSilencedText);
        liveEndBanner = root.FindViewById<LinearLayout>(Resource.Id.liveEndBanner);
        liveEndBannerText = root.FindViewById<TextView>(Resource.Id.liveEndBannerText);
        liveKeepGoingBtn = root.FindViewById<MaterialButton>(Resource.Id.liveKeepGoingBtn);
        liveEndNowBtn = root.FindViewById<MaterialButton>(Resource.Id.liveEndNowBtn);
        liveSubTabGroup = root.FindViewById<LinearLayout>(Resource.Id.liveSubTabGroup);
        liveTabLines = root.FindViewById<TextView>(Resource.Id.liveTabLines);
        liveTabNotes = root.FindViewById<TextView>(Resource.Id.liveTabNotes);
        liveScratchpadBtn = root.FindViewById<TextView>(Resource.Id.liveScratchpadBtn);
        liveSnapshotBtn = root.FindViewById<TextView>(Resource.Id.liveSnapshotBtn);
        liveFontSizeBtn = root.FindViewById<TextView>(Resource.Id.liveFontSizeBtn);
        liveNotesStateText = root.FindViewById<TextView>(Resource.Id.liveNotesStateText);
        liveLinesPane = root.FindViewById<View>(Resource.Id.liveLinesPane);
        liveLinesRecycler = root.FindViewById<RecyclerView>(Resource.Id.liveLinesRecycler);
        liveLinesEmptyHint = root.FindViewById<TextView>(Resource.Id.liveLinesEmptyHint);
        liveNotesPane = root.FindViewById<View>(Resource.Id.liveNotesPane);
        liveNotesContainer = root.FindViewById<LinearLayout>(Resource.Id.liveNotesContainer);
        liveDraftBar = root.FindViewById<LinearLayout>(Resource.Id.liveDraftBar);
        liveDraftDot = root.FindViewById<View>(Resource.Id.liveDraftDot);
        liveDraftWho = root.FindViewById<TextView>(Resource.Id.liveDraftWho);
        liveDraftSrc = root.FindViewById<TextView>(Resource.Id.liveDraftSrc);
        liveDraftDst = root.FindViewById<TextView>(Resource.Id.liveDraftDst);
    }

    private void StyleDrawables()
    {
        var dp = Resources.DisplayMetrics!.Density;

        if (readyProjectRow != null)
        {
            var bg = MakeRounded(AppColors.Surface(Context), 12 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(AppColors.Line(Context)));
            readyProjectRow.Background = bg;
        }

        if (liveOnAirPill != null)
        {
            var bg = MakeRounded(Color.Rgb(0x24, 0x29, 0x3B), 17 * dp);
            bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x32, 0x38, 0x4E));
            liveOnAirPill.Background = bg;
        }
        if (liveDot != null) liveDot.Background = MakeCircle(ColorOnAir);
        if (liveMicSilencedBadge != null)
        {
            var bg = MakeRounded(Color.Rgb(0x3A, 0x2F, 0x22), 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x5E, 0x48, 0x2C));
            liveMicSilencedBadge.Background = bg;
        }
        if (liveMicSilencedDot != null) liveMicSilencedDot.Background = MakeCircle(ColorWarn);
        if (liveEndBanner != null)
        {
            var bg = MakeRounded(Color.Rgb(0x3A, 0x2F, 0x22), 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x5E, 0x48, 0x2C));
            liveEndBanner.Background = bg;
        }
        if (liveSubTabGroup != null) liveSubTabGroup.Background = MakeRounded(ColorNightRaised, 10 * dp);
        if (liveScratchpadBtn != null)
        {
            var bg = MakeRounded(ColorNightRaised, 9 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorNightBorder));
            liveScratchpadBtn.Background = bg;
        }
        if (liveSnapshotBtn != null)
        {
            var bg = MakeRounded(ColorNightRaised, 9 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorNightBorder));
            liveSnapshotBtn.Background = bg;
        }
        if (liveFontSizeBtn != null)
        {
            var bg = MakeRounded(ColorNightRaised, 9 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorNightBorder));
            liveFontSizeBtn.Background = bg;
        }
        if (liveDraftBar != null)
        {
            var bg = MakeRounded(ColorNightRaised, 12 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorNightBorder));
            liveDraftBar.Background = bg;
        }
        if (liveDraftDot != null) liveDraftDot.Background = MakeCircle(ColorOnAir);
        RenderTranslatePill();
    }

    private void SetupRecycler()
    {
        if (liveLinesRecycler == null) return;
        var ctx = RequireContext();
        linesLayoutManager = new LinearLayoutManager(ctx);
        linesAdapter = new LiveLineAdapter(OnSpeakerClicked, OnGlossaryLineClicked, OnLineStarClicked);
        linesAdapter.SetTextScale((float)Model.Settings.EffectiveLivePanelReadingScale());
        liveLinesRecycler.SetLayoutManager(linesLayoutManager);
        liveLinesRecycler.SetAdapter(linesAdapter);
        if (liveLinesRecycler.GetItemAnimator() is SimpleItemAnimator animator)
        {
            animator.SupportsChangeAnimations = false;
        }
        liveLinesRecycler.AddOnScrollListener(new ScrollStateTracker(
            state =>
            {
                linesScrollState = state;
                if (state == RecyclerView.ScrollStateIdle) autoFollow = IsNearBottom();
            },
            (_, dy) =>
            {
                if (dy < 0 && linesScrollState == RecyclerView.ScrollStateDragging)
                    autoFollow = IsNearBottom();
                else if (dy > 0 && linesScrollState != RecyclerView.ScrollStateIdle && IsNearBottom())
                    autoFollow = true;
            }));
    }

    private void WireEvents()
    {
        if (readyHeroMicWrap != null)
            readyHeroMicWrap.Click += (_, _) => OnStartClicked();

        if (readyModelActionBtn != null)
            readyModelActionBtn.Click += (_, _) => (Activity as MainActivity)?.OpenSetup();

        if (readyTileModel != null)
            readyTileModel.Click += (_, _) =>
            {
                if (!Model.ModelsReady) (Activity as MainActivity)?.OpenSetup();
                else (Activity as MainActivity)?.SelectTab(Resource.Id.nav_settings);
            };

        if (readyTileAi != null)
            readyTileAi.Click += (_, _) =>
            {
                if (IsAdded) StartActivity(AiProvidersActivity.CreateIntent(RequireContext()));
            };

        if (readyTileSync != null)
            readyTileSync.Click += (_, _) =>
            {
                if (IsAdded) StartActivity(CloudSyncActivity.CreateIntent(RequireContext()));
            };

        if (readyTemplateRow != null)
            readyTemplateRow.Click += (_, _) => ShowTemplatePicker();

        if (readyTranslateRow != null)
            readyTranslateRow.Click += (_, _) =>
            {
                if (readyTranslateSwitch != null) readyTranslateSwitch.Checked = !readyTranslateSwitch.Checked;
            };

        if (readyTranslateSwitch != null)
            readyTranslateSwitch.CheckedChange += (_, args) =>
            {
                if (!updatingUi) Model.SetTranslation(args.IsChecked);
            };

        if (readySpeakersRow != null)
            readySpeakersRow.Click += (_, _) =>
            {
                if (readySpeakersSwitch != null) readySpeakersSwitch.Checked = !readySpeakersSwitch.Checked;
            };

        if (readySpeakersSwitch != null)
            readySpeakersSwitch.CheckedChange += (_, args) =>
            {
                if (updatingUi) return;
                Model.Settings.SpeakerVoices = args.IsChecked;
                Model.SaveSettings();
            };

        if (readyRecentCard != null)
            readyRecentCard.Click += (_, _) =>
            {
                if (!IsAdded || string.IsNullOrWhiteSpace(recentSessionId)) return;
                StartActivity(SessionDetailActivity.CreateIntent(RequireContext(), recentSessionId));
            };

        if (readyProjectSpinner != null)
        {
            readyProjectSpinner.ItemSelected += (_, args) =>
            {
                if (updatingProjectSpinner) return;
                var pos = args.Position;
                selectedProjectId = pos >= 0 && pos < projectOptions.Count ? projectOptions[pos].Id : null;
            };
        }

        if (readyStartBtn != null)
            readyStartBtn.Click += (_, _) => OnStartClicked();
        if (readyFaceToFaceBtn != null)
            readyFaceToFaceBtn.Click += (_, _) =>
            {
                if (Context is { } ctx) StartActivity(FaceToFaceActivity.CreateIntent(ctx));
            };

        if (liveTranslatePill != null)
            liveTranslatePill.Click += (_, _) => Model.SetTranslation(!Model.Settings.TranslationOn);

        if (liveTranslateSwitch != null)
            liveTranslateSwitch.CheckedChange += (_, args) =>
            {
                if (!updatingUi) Model.SetTranslation(args.IsChecked);
            };

        if (livePauseBtn != null)
            livePauseBtn.Click += (_, _) => Model.TogglePaused();

        if (liveStopBtn != null)
            liveStopBtn.Click += (_, _) => RequestEndMeeting(liveStopBtn);

        if (liveMicBtn != null)
            liveMicBtn.Click += (_, _) => Model.ToggleMicMuted();

        if (liveOverlayBtn != null)
            liveOverlayBtn.Click += (_, _) => OnFloatingOverlayButtonClicked();

        if (liveMicSilencedBadge != null)
            liveMicSilencedBadge.Click += (_, _) =>
            {
                if (Model.IsMicMuted) Model.SetMicMuted(false);
            };

        if (liveKeepGoingBtn != null)
            liveKeepGoingBtn.Click += (_, _) =>
            {
                Model.KeepGoing();
                pendingEnd = null;
                RenderEndBanner();
            };

        if (liveEndNowBtn != null)
            liveEndNowBtn.Click += (_, _) => RequestEndMeeting(liveEndNowBtn);

        if (liveTabLines != null)
            liveTabLines.Click += (_, _) => SelectSubTab(notes: false);

        if (liveTabNotes != null)
            liveTabNotes.Click += (_, _) => SelectSubTab(notes: true);

        if (liveScratchpadBtn != null)
            liveScratchpadBtn.Click += (_, _) => ShowLiveScratchpadDialog();

        if (liveSnapshotBtn != null)
            liveSnapshotBtn.Click += (_, _) => PickLiveSnapshot();

        if (liveFontSizeBtn != null)
            liveFontSizeBtn.Click += (_, _) => ShowLiveReadingScaleDialog();
    }

    private void SubscribeEvents(bool subscribe)
    {
        if (subscribe)
        {
            L.Changed += OnLanguageChanged;
            Model.StateChanged += OnModelStateChanged;
            Model.ReadingScaleChanged += OnReadingScaleChanged;
            Model.Subtitle += OnSubtitle;
            Model.LineChanged += OnLineChanged;
            Model.Store.Changed += OnStoreChanged;
            Model.NotesChanged += OnNotesChanged;
            Model.EndPending += OnEndPending;
            Model.MicSilencedChanged += OnMicSilencedChanged;
            Model.Toast += OnModelToast;
            FloatingSubtitleOverlay.VisibilityChanged += OnFloatingOverlayVisibilityChanged;
        }
        else
        {
            L.Changed -= OnLanguageChanged;
            Model.StateChanged -= OnModelStateChanged;
            Model.ReadingScaleChanged -= OnReadingScaleChanged;
            Model.Subtitle -= OnSubtitle;
            Model.LineChanged -= OnLineChanged;
            Model.Store.Changed -= OnStoreChanged;
            Model.NotesChanged -= OnNotesChanged;
            Model.EndPending -= OnEndPending;
            Model.MicSilencedChanged -= OnMicSilencedChanged;
            Model.Toast -= OnModelToast;
            FloatingSubtitleOverlay.VisibilityChanged -= OnFloatingOverlayVisibilityChanged;
        }
    }

    private void OnLanguageChanged() => Model.Ui(() =>
    {
        if (isStarted) SyncAll();
    });

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        DismissEndMeetingDialogIfStale();
        if (!isStarted) return;
        if (Model.IsListening || !MeetingForegroundService.IsBusy)
        {
            startingMeeting = false;
        }
        SyncAll();
    });

    private void OnReadingScaleChanged() => Model.Ui(() =>
    {
        if (!isStarted || !IsAdded || View == null) return;
        ApplyLiveReadingScale();
        if (Model.IsListening) RenderNotes();
    });

    private void ApplyLiveReadingScale()
    {
        var scale = (float)Model.Settings.EffectiveLivePanelReadingScale();
        var metaScale = ReadingScaleDialog.MetaScale(scale);
        linesAdapter?.SetTextScale(scale);
        liveLinesEmptyHint?.SetTextSize(ComplexUnitType.Sp, 13.5f * scale);
        liveDraftWho?.SetTextSize(ComplexUnitType.Sp, 11.5f * metaScale);
        liveDraftSrc?.SetTextSize(ComplexUnitType.Sp, 13.5f * scale);
        liveDraftDst?.SetTextSize(ComplexUnitType.Sp, 15f * scale);
        RenderLiveActionButtons();
    }

    private void ShowLiveReadingScaleDialog()
    {
        if (!IsAdded || Context == null) return;
        activeDialog?.Dismiss();
        activeDialog = ReadingScaleDialog.Show(
            RequireContext(),
            L.T("实时面板文字大小"),
            L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。"),
            Model.Settings.EffectiveLivePanelReadingScale(),
            scale => Model.SetLivePanelReadingScale(scale));
    }

    private void OnModelToast(string _) => Model.Ui(() =>
    {
        if (!isStarted) return;
        if (startingMeeting && !Model.IsListening && !MeetingForegroundService.IsBusy)
        {
            startingMeeting = false;
            RenderReadyState();
        }
    });

    private void OnSubtitle(MeetingController.Subtitle sub) => Model.Ui(() =>
    {
        if (!isStarted || !Model.IsListening) return;
        RenderDraftBar(sub);
    });

    private void OnLineChanged(string _) => Model.Ui(() =>
    {
        if (!isStarted || !Model.IsListening) return;
        SyncLines(scrollIfNearBottom: true);
    });

    private void OnStoreChanged() => Model.Ui(() =>
    {
        if (!isStarted || !IsAdded || View == null) return;
        if (Model.IsListening)
        {
            SyncLines(scrollIfNearBottom: false);
            RenderNotes();
        }
        else
        {
            RenderReadyState();
        }
    });

    private void OnNotesChanged() => Model.Ui(() =>
    {
        if (!isStarted) return;
        if (Model.IsListening) RenderNotes();
        else RenderReadyState();
    });

    private void OnEndPending(MeetingEndWatch.Pending? pending) => Model.Ui(() =>
    {
        if (!isStarted) return;
        pendingEnd = pending;
        RenderEndBanner();
    });

    private void OnMicSilencedChanged(bool _) => Model.Ui(() =>
    {
        if (!isStarted || !Model.IsListening) return;
        RenderMicSilenced();
    });

    private void OnFloatingOverlayVisibilityChanged() => Model.Ui(() =>
    {
        if (!isStarted || !Model.IsListening) return;
        RenderQuickControlPills();
    });

    private void OnFloatingOverlayButtonClicked()
    {
        if (!IsAdded || Context == null) return;
        if (FloatingSubtitleOverlay.IsShowing)
        {
            FloatingSubtitleOverlay.HideForSession();
            RenderQuickControlPills();
            return;
        }

        if (!FloatingSubtitleOverlay.HasOverlayPermission(Context))
        {
            var ctx = RequireContext();
            activeDialog?.Dismiss();
            activeDialog = new MaterialAlertDialogBuilder(ctx)
                .SetTitle(L.T("需要悬浮窗权限"))!
                .SetMessage(L.T("开启悬浮字幕需要允许「在其他应用上层显示」，授权后返回即可自动开启。"))!
                .SetPositiveButton(L.T("前往授权"), (_, _) =>
                {
                    pendingEnableOverlayOnResume = true;
                    try
                    {
                        var intent = new Intent(
                            global::Android.Provider.Settings.ActionManageOverlayPermission,
                            Uri.Parse($"package:{ctx.PackageName}"));
                        StartActivity(intent);
                    }
                    catch
                    {
                        pendingEnableOverlayOnResume = false;
                        Model.Say(L.T("无法打开系统悬浮窗设置"));
                    }
                })!
                .SetNegativeButton(L.T("取消"), (_, _) => { })!
                .Show();
            return;
        }

        if (!Model.Settings.AndroidFloatingSubtitles)
        {
            Model.Settings.AndroidFloatingSubtitles = true;
            Model.SaveSettings();
        }
        FloatingSubtitleOverlay.ShowForSession();
        RenderQuickControlPills();
    }

    private void SyncAll()
    {
        DismissEndMeetingDialogIfStale();
        if (!IsAdded || View == null) return;

        var listening = Model.IsListening;
        if (listening)
        {
            startingMeeting = false;
            selectedProjectId = null;
        }
        else if (!MeetingForegroundService.IsBusy)
        {
            startingMeeting = false;
        }

        if (readyView != null) readyView.Visibility = listening ? ViewStates.Gone : ViewStates.Visible;
        if (activeView != null) activeView.Visibility = listening ? ViewStates.Visible : ViewStates.Gone;

        if (listening)
        {
            pendingEnd = Model.CurrentEndPending;
            RenderActiveState();
            StartTickAndPulse();
        }
        else
        {
            pendingEnd = null;
            autoFollow = true;
            StopTickAndPulse();
            RenderReadyState();
        }
    }

    // MARK: Ready State

    private void RenderReadyState()
    {
        if (!IsAdded || Context == null) return;
        var dp = Resources.DisplayMetrics!.Density;

        var postProcessing = (Model.Meeting?.IsRedoing == true) || Model.Notes.IsBusy;
        if (readyPostProcessCard != null)
            readyPostProcessCard.Visibility = postProcessing ? ViewStates.Visible : ViewStates.Gone;
        if (readyPostProcessText != null)
            readyPostProcessText.Text = L.T("正在校对发言人与生成纪要…");

        var active = Model.ActiveAsrModel;
        var ready = Model.ModelsReady;

        // Hero banner
        if (readyHeroTitle != null)
            readyHeroTitle.Text = ready ? L.T("随时开始记录") : L.T("需要下载语音模型");
        if (readyStatusPill != null)
            readyStatusPill.Background = MakeRounded(ready ? ColorOnAirSoft : ColorWarnSoft, 999 * dp);
        if (readyModelDot != null)
            readyModelDot.Background = MakeCircle(ready ? ColorOnAir : ColorWarn);
        if (readyModelStatus != null)
        {
            readyModelStatus.Text = ready ? L.T("已就绪") : L.T("尚未下载");
            readyModelStatus.SetTextColor(new Color(ready ? ColorOnAir : ColorWarn));
        }
        var useRemoteAsr = Model.Settings.UseRemoteAsr;
        var useSonioxAsr = Model.Settings.UseSonioxAsr;
        if (readyModelDetail != null)
        {
            readyModelDetail.Text = ready
                ? (useSonioxAsr
                    ? L.F("当前模型：Soniox · {0}", Model.Settings.SonioxAsrModel)
                    : L.T("本机离线转写 · 实时双语字幕与纪要"))
                : L.F("约 {0:0} MB · 可随时在设置中切换或增删模型", Model.Models.TotalBytesFor(active) / 1_000_000.0);
        }
        if (readyModelActionBtn != null)
        {
            readyModelActionBtn.Text = L.T("下载本机语音模型");
            readyModelActionBtn.Visibility = ready ? ViewStates.Gone : ViewStates.Visible;
        }

        // Tile 1: Speech Model
        if (readyTileModelLabel != null) readyTileModelLabel.Text = L.T("语音模型");
        if (readyTileModelValue != null)
            readyTileModelValue.Text = useSonioxAsr
                ? "Soniox"
                : useRemoteAsr
                    ? L.T(RemoteAsrPresets.Find(Model.Settings.RemoteAsr.Provider).NameKey)
                    : ready ? ShortAsrName(active) : L.T("未下载");
        if (readyTileModelDot != null)
            readyTileModelDot.Background = MakeCircle(ready ? ColorOnAir : ColorWarn);
        if (readyTileModelState != null)
        {
            readyTileModelState.Text = useSonioxAsr
                ? (ready ? L.T("Soniox 实时") : L.T("待配置"))
                : useRemoteAsr
                    ? (ready ? L.T("远程 ASR") : L.T("待配置"))
                    : (ready ? L.T("已就绪") : L.T("去下载"));
            readyTileModelState.SetTextColor(new Color(ready ? ColorOnAir : ColorWarn));
        }

        // Tile 2: AI Notes
        if (readyTileAiLabel != null) readyTileAiLabel.Text = L.T("AI 纪要");
        var aiCurrent = Model.Ai.Current;
        if (readyTileAiValue != null)
            readyTileAiValue.Text = aiCurrent != null ? aiCurrent.Name : L.T("未设置");
        var (aiStateText, aiStateColor) = FormatReadyAiState(Model.Ai);
        if (readyTileAiDot != null) readyTileAiDot.Background = MakeCircle(aiStateColor);
        if (readyTileAiState != null)
        {
            readyTileAiState.Text = aiStateText;
            readyTileAiState.SetTextColor(new Color(aiStateColor));
        }

        // Tile 3: Cloud Sync
        if (readyTileSyncLabel != null) readyTileSyncLabel.Text = L.T("云同步");
        var syncCfg = Model.Settings.Sync;
        if (readyTileSyncValue != null)
            readyTileSyncValue.Text = syncCfg.Enabled ? ShortSyncPresetName(syncCfg.Preset) : L.T("未开启");
        var (syncStateText, syncStateColor) = FormatReadySyncState(syncCfg, Model.Sync.Status);
        if (readyTileSyncDot != null) readyTileSyncDot.Background = MakeCircle(syncStateColor);
        if (readyTileSyncState != null)
        {
            readyTileSyncState.Text = syncStateText;
            readyTileSyncState.SetTextColor(new Color(syncStateColor));
        }

        // Pre-meeting configuration card
        if (readyConfigHeader != null) readyConfigHeader.Text = L.T("会前配置");
        if (readyTemplateLabel != null) readyTemplateLabel.Text = L.T("纪要模板");
        var tpl = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates);
        if (readyTemplateValue != null)
        {
            readyTemplateValue.Text = tpl.BuiltIn ? L.T(tpl.Name) : tpl.Name;
            readyTemplateValue.Background = MakeRounded(ColorPrimarySoft, 8 * dp);
        }
        if (readyTemplateDesc != null)
        {
            var desc = tpl.BuiltIn ? L.T(tpl.Description) : tpl.Description;
            readyTemplateDesc.Text = desc;
            readyTemplateDesc.Visibility = desc.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
        }

        if (readyTranslateTitle != null) readyTranslateTitle.Text = L.T("翻译字幕");
        if (readyTranslateSub != null) readyTranslateSub.Text = L.T("把对方说的话实时翻译成你的语言");

        if (readySpeakersTitle != null) readySpeakersTitle.Text = L.T("区分发言人");
        if (readySpeakersSub != null) readySpeakersSub.Text = L.T("按声音自动标注不同发言人");

        updatingUi = true;
        if (readyTranslateSwitch != null) readyTranslateSwitch.Checked = Model.Settings.TranslationOn;
        if (readySpeakersSwitch != null) readySpeakersSwitch.Checked = Model.Settings.SpeakerVoices;
        updatingUi = false;

        // Recent meeting quick resume card
        var latest = Model.Store.All.FirstOrDefault(s => !Model.Store.IsArchived(s.Id));
        recentSessionId = latest?.Id;
        if (readyRecentCard != null)
            readyRecentCard.Visibility = latest != null ? ViewStates.Visible : ViewStates.Gone;
        if (latest != null)
        {
            if (readyRecentLabel != null) readyRecentLabel.Text = L.T("最近会议");
            if (readyRecentTitle != null) readyRecentTitle.Text = latest.DisplayTitle;
            if (readyRecentMeta != null) readyRecentMeta.Text = FormatRecentMeta(latest);
        }

        RefreshReadyProjectPicker();

        if (readyStartBtn != null)
        {
            readyStartBtn.Enabled = !startingMeeting;
            readyStartBtn.Text = startingMeeting ? L.T("正在加载模型…") : L.T("开始会议");
            if (readyFaceToFaceBtn != null)
            {
                readyFaceToFaceBtn.Text = L.T("面对面翻译");
                readyFaceToFaceBtn.Enabled = !startingMeeting;
            }
        }
        if (readyPrivacyHint != null)
            readyPrivacyHint.Text = L.T("本机离线识别 · 录音仅存本机");
    }

    private void RefreshReadyProjectPicker()
    {
        if (readyProjectRow == null || readyProjectSpinner == null || Context == null) return;
        var groups = SessionGroupOrder.ByName(Model.Store.Groups);
        var visible = !Model.IsListening && groups.Count > 0;
        readyProjectRow.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;
        if (readyProjectLabel != null) readyProjectLabel.Text = L.T("本次会议分组");
        if (!visible)
        {
            if (groups.Count == 0) selectedProjectId = null;
            return;
        }

        if (selectedProjectId != null && groups.All(g => g.Id != selectedProjectId))
            selectedProjectId = null;

        var nextOptions = new List<(string? Id, string Label)>(groups.Count + 1)
        {
            (null, L.T("未分组")),
        };
        foreach (var g in groups)
            nextOptions.Add((g.Id, g.Name));

        var key = L.Language + "|" + string.Join("|", nextOptions.Select(o => $"{o.Id ?? ""}:{o.Label}"));
        if (key != projectOptionsKey)
        {
            projectOptionsKey = key;
            projectOptions = nextOptions;
            var adapter = new ArrayAdapter<string>(
                Context,
                Android.Resource.Layout.SimpleSpinnerItem,
                nextOptions.Select(o => o.Label).ToList());
            adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
            updatingProjectSpinner = true;
            readyProjectSpinner.Adapter = adapter;
            updatingProjectSpinner = false;
        }

        var targetIndex = 0;
        if (selectedProjectId != null)
        {
            var found = projectOptions.FindIndex(o => o.Id == selectedProjectId);
            if (found >= 0) targetIndex = found;
        }
        if (readyProjectSpinner.SelectedItemPosition != targetIndex)
        {
            updatingProjectSpinner = true;
            readyProjectSpinner.SetSelection(targetIndex, false);
            updatingProjectSpinner = false;
        }
        readyProjectSpinner.Enabled = !startingMeeting;
    }

    // A small confirmation next to the button the user tapped, not a centred dialog: the
    // question stays where their finger is, and 继续记录 (also tap outside / back) is the default.
    private void RequestEndMeeting(View anchor)
    {
        if (!IsAdded || Context == null || anchor.WindowToken == null) return;
        var run = Model.ListeningRun;
        if (run == null) return;
        if (endMeetingPopup is { IsShowing: true } && ReferenceEquals(endMeetingRun, run))
            return;
        DismissEndMeetingDialog();

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var card = new LinearLayout(ctx) { Orientation = Android.Widget.Orientation.Vertical };
        card.SetPadding(Dp(16), Dp(14), Dp(16), Dp(12));

        var title = new TextView(ctx) { Text = L.T("结束当前会议？"), TextSize = 15f };
        title.SetTextColor(new Color(AppColors.Ink(ctx)));
        title.SetTypeface(title.Typeface, TypefaceStyle.Bold);
        card.AddView(title);

        var message = new TextView(ctx) { Text = L.T("确认后将停止收听并保存本场记录。"), TextSize = 13f };
        message.SetTextColor(new Color(AppColors.Muted(ctx)));
        message.SetLineSpacing(Dp(2), 1f);
        message.SetPadding(0, Dp(4), 0, 0);
        card.AddView(message);

        var buttons = new LinearLayout(ctx) { Orientation = Android.Widget.Orientation.Horizontal };
        buttons.SetGravity(GravityFlags.End);
        buttons.SetPadding(0, Dp(12), 0, 0);

        MaterialButton MakeButton(string text)
        {
            var b = new MaterialButton(ctx)
            {
                Text = text,
                TextSize = 13f,
                InsetTop = 0,
                InsetBottom = 0,
                CornerRadius = Dp(8),
                Elevation = 0f,
                StateListAnimator = null,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(36)),
            };
            b.SetMinWidth(0);
            b.SetMinimumWidth(0);
            b.SetMinHeight(0);
            b.SetMinimumHeight(0);
            b.SetPadding(Dp(14), 0, Dp(14), 0);
            return b;
        }

        var endBtn = MakeButton(L.T("结束会议"));
        // Transparent, not Surface: Material tints a surface-coloured fill by the popup's elevation.
        endBtn.BackgroundTintList = ColorStateList.ValueOf(Color.Transparent);
        endBtn.SetTextColor(new Color(ColorDanger));
        endBtn.StrokeColor = ColorStateList.ValueOf(new Color(AppColors.DangerBorder(ctx)));
        endBtn.StrokeWidth = Math.Max(1, Dp(1));

        var keepBtn = MakeButton(L.T("继续记录"));
        keepBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimary));
        keepBtn.SetTextColor(Color.White);
        ((LinearLayout.LayoutParams)keepBtn.LayoutParameters!).MarginStart = Dp(8);

        buttons.AddView(endBtn);
        buttons.AddView(keepBtn);
        card.AddView(buttons);

        // At night Surface is the live panel's own colour, so the card is raised a step to stand off it.
        var night = AppColors.IsNight(ctx);
        var bg = new GradientDrawable();
        bg.SetColor(night ? AppColors.SurfaceRaised(ctx) : AppColors.Surface(ctx));
        bg.SetCornerRadius(Dp(14));
        bg.SetStroke(Math.Max(1, Dp(1)), new Color(night ? AppColors.LineStrong(ctx) : AppColors.Line(ctx)));

        // Measure up front: Gravity.End alignment and the flip above the button when there
        // is no room below both need the popup's real size, which WRAP_CONTENT doesn't give.
        var screenWidth = Resources.DisplayMetrics!.WidthPixels;
        var maxWidth = Math.Min(Dp(300), screenWidth - Dp(24));
        card.Measure(
            View.MeasureSpec.MakeMeasureSpec(maxWidth, MeasureSpecMode.AtMost),
            View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));

        var popup = new PopupWindow(card, card.MeasuredWidth, card.MeasuredHeight, true)
        {
            OutsideTouchable = true,
            Elevation = Dp(10),
            AnimationStyle = Android.Resource.Style.AnimationDialog,
        };
        popup.SetBackgroundDrawable(bg);
        popup.ClippingEnabled = true;

        keepBtn.Click += (_, _) => popup.Dismiss();
        endBtn.Click += (_, _) =>
        {
            popup.Dismiss();
            if (IsAdded && Context != null)
                Model.StopMeeting(RequireContext(), run);
        };
        popup.DismissEvent += (_, _) =>
        {
            if (ReferenceEquals(endMeetingPopup, popup))
            {
                endMeetingPopup = null;
                endMeetingRun = null;
            }
        };

        endMeetingRun = run;
        endMeetingPopup = popup;
        popup.ShowAsDropDown(anchor, 0, Dp(6), GravityFlags.End);
    }

    private void DismissEndMeetingDialogIfStale()
    {
        if (endMeetingPopup != null && !ReferenceEquals(endMeetingRun, Model.ListeningRun))
            DismissEndMeetingDialog();
    }

    private void DismissEndMeetingDialog()
    {
        var popup = endMeetingPopup;
        endMeetingPopup = null;
        endMeetingRun = null;
        try { popup?.Dismiss(); } catch { }
    }

    private static string ShortAsrName(AsrModel model) => model switch
    {
        AsrModel.WhisperBase => "Whisper Base",
        AsrModel.WhisperSmall => "Whisper Small",
        _ => "SenseVoice",
    };

    private static (string Text, int Color) FormatReadyAiState(AiClient ai)
    {
        if (ai.Current == null) return (L.T("去配置"), ColorFaint);
        return ai.State switch
        {
            AiClient.KeyState.Ok => (L.T("已连接"), ColorOnAir),
            AiClient.KeyState.Checking => (L.T("验证中…"), ColorPrimary),
            AiClient.KeyState.Invalid => (L.T("Key 无效"), ColorDanger),
            AiClient.KeyState.Unreachable => (L.T("无法连接"), ColorWarn),
            AiClient.KeyState.None => (L.T("缺少 Key"), ColorWarn),
            _ => (L.T("尚未验证"), ColorMuted),
        };
    }

    private static string ShortSyncPresetName(string? presetId) => presetId switch
    {
        SyncPresets.NutstoreId => L.T("坚果云"),
        SyncPresets.AliyunOssId => L.T("阿里云 OSS"),
        SyncPresets.TencentCosId => L.T("腾讯云 COS"),
        SyncPresets.CloudflareR2Id => "Cloudflare R2",
        SyncPresets.GenericS3Id => "S3 / MinIO",
        _ => "WebDAV",
    };

    private static (string Text, int Color) FormatReadySyncState(SyncSettings cfg, SyncStatus st)
    {
        if (!cfg.Enabled) return (L.T("去开启"), ColorFaint);
        return st.State switch
        {
            SyncState.Syncing => (L.T("同步中…"), ColorPrimary),
            SyncState.Succeeded => (L.T("已同步"), ColorOnAir),
            SyncState.Failed => (L.T("同步异常"), ColorWarn),
            _ => (L.T("已开启"), ColorOnAir),
        };
    }

    private static string FormatRecentMeta(Session s)
    {
        var local = s.StartedAt.ToLocalTime();
        var when = local.Date == DateTime.Today
            ? local.ToString("HH:mm")
            : local.ToString("MM-dd HH:mm");
        var mins = Math.Max(1, (int)Math.Round(s.Duration.TotalMinutes));
        return $"{when} · {L.F("{0} 分钟", mins)} · {L.F("{0} 条", s.Lines.Count)}";
    }

    private void ShowTemplatePicker()
    {
        if (!IsAdded) return;
        var ctx = RequireContext();
        var templates = Model.Templates;
        if (templates.Count == 0) return;

        var names = templates.Select(t => t.BuiltIn ? L.T(t.Name) : t.Name).ToArray();
        var currentId = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates).Id;
        var checkedIdx = -1;
        for (var i = 0; i < templates.Count; i++)
        {
            if (templates[i].Id == currentId)
            {
                checkedIdx = i;
                break;
            }
        }
        if (checkedIdx < 0) checkedIdx = 0;

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("选择纪要模板"))!
            .SetSingleChoiceItems(names, checkedIdx, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < templates.Count)
                {
                    Model.Settings.DefaultTemplateId = templates[args.Which].Id;
                    Model.SaveSettings();
                    RenderReadyState();
                }
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void OnStartClicked()
    {
        if (Model.IsListening || startingMeeting || !IsAdded) return;

        if (!Model.ModelsReady)
        {
            Model.Say(L.T("请先完成识别模型下载"));
            (Activity as MainActivity)?.OpenSetup();
            return;
        }

        var ctx = RequireContext();
        var hasAudio = ContextCompat.CheckSelfPermission(ctx, Manifest.Permission.RecordAudio) == Permission.Granted;
        var hasNotif = !OperatingSystem.IsAndroidVersionAtLeast(33) ||
            ContextCompat.CheckSelfPermission(ctx, Manifest.Permission.PostNotifications) == Permission.Granted;

        var prefs = ctx.GetSharedPreferences(PermPrefsName, FileCreationMode.Private)!;

        if (hasAudio)
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && !hasNotif && !prefs.GetBoolean(KeyAskedPostNotifications, false))
            {
                prefs.Edit()!.PutBoolean(KeyAskedPostNotifications, true)!.Apply();
                permissionLauncher?.Launch(new[] { Manifest.Permission.PostNotifications });
                return;
            }
            BeginStartMeeting();
            return;
        }

        var askedAudioBefore = prefs.GetBoolean(KeyAskedRecordAudio, false);
        if (askedAudioBefore && !ShouldShowRequestPermissionRationale(Manifest.Permission.RecordAudio))
        {
            ShowPermissionSettingsDialog();
            return;
        }

        var toRequest = new List<string> { Manifest.Permission.RecordAudio };
        var editor = prefs.Edit()!.PutBoolean(KeyAskedRecordAudio, true)!;
        if (OperatingSystem.IsAndroidVersionAtLeast(33) && !hasNotif &&
            (!prefs.GetBoolean(KeyAskedPostNotifications, false) ||
            ShouldShowRequestPermissionRationale(Manifest.Permission.PostNotifications)))
        {
            toRequest.Add(Manifest.Permission.PostNotifications);
            editor.PutBoolean(KeyAskedPostNotifications, true);
        }
        editor.Apply();

        permissionLauncher?.Launch(toRequest.ToArray());
    }

    private void HandlePermissionResult()
    {
        if (!IsAdded || Context == null) return;
        var hasAudio = ContextCompat.CheckSelfPermission(Context, Manifest.Permission.RecordAudio) == Permission.Granted;
        if (hasAudio)
        {
            BeginStartMeeting();
            return;
        }

        if (!ShouldShowRequestPermissionRationale(Manifest.Permission.RecordAudio))
        {
            ShowPermissionSettingsDialog();
        }
        else
        {
            Model.Say(L.T("录制会议语音需要开启麦克风权限。"));
        }
    }

    private void ShowPermissionSettingsDialog()
    {
        if (!IsAdded) return;
        var ctx = RequireContext();
        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("需要麦克风权限"))!
            .SetMessage(L.T("录制会议语音需要开启麦克风权限，请在系统设置中允许后重试。"))!
            .SetPositiveButton(L.T("前往设置"), (_, _) => OpenAppSettings())!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void OpenAppSettings()
    {
        if (!IsAdded) return;
        var ctx = RequireContext();
        var intent = new Intent(global::Android.Provider.Settings.ActionApplicationDetailsSettings);
        intent.SetData(Uri.FromParts("package", ctx.PackageName, null));
        try { StartActivity(intent); }
        catch { }
    }

    private async void BeginStartMeeting()
    {
        if (!IsAdded || Context == null || Model.IsListening || startingMeeting) return;
        startingMeeting = true;
        RenderReadyState();

        try
        {
            await Model.StartMeeting(RequireContext(), project: selectedProjectId);
            ScheduleStartWatchdog();
        }
        catch (Exception e)
        {
            Log.Debug($"live: start meeting failed ({e.GetType().Name})");
            startingMeeting = false;
            if (isStarted) RenderReadyState();
        }
    }

    private void ScheduleStartWatchdog()
    {
        tickHandler.PostDelayed(() =>
        {
            if (!isStarted || !startingMeeting) return;
            if (Model.IsListening)
            {
                startingMeeting = false;
                SyncAll();
            }
            else if (!MeetingForegroundService.IsBusy)
            {
                startingMeeting = false;
                RenderReadyState();
            }
            else
            {
                ScheduleStartWatchdog();
            }
        }, 400);
    }

    // MARK: Active Meeting State

    private void RenderActiveState()
    {
        if (!IsAdded || Context == null) return;

        var dp = Resources.DisplayMetrics!.Density;
        var paused = Model.IsPaused;

        if (liveOnAirPill != null)
        {
            var bg = MakeRounded(paused ? Color.Rgb(0x3A, 0x2F, 0x22) : Color.Rgb(0x24, 0x29, 0x3B), 17 * dp);
            bg.SetStroke((int)Math.Max(1, dp), paused ? Color.Rgb(0x70, 0x55, 0x2E) : Color.Rgb(0x32, 0x38, 0x4E));
            liveOnAirPill.Background = bg;
        }
        if (liveDot != null)
        {
            liveDot.Background = MakeCircle(paused ? ColorWarn : ColorOnAir);
            if (paused) liveDot.Alpha = 1f;
        }
        if (liveStateText != null)
        {
            liveStateText.Text = paused ? L.T("已暂停") : L.T("收听中");
            liveStateText.SetTextColor(new Color(paused ? Color.Rgb(0xF3, 0xC9, 0x95) : ColorNightText));
        }
        if (livePauseBtn != null)
        {
            livePauseBtn.Text = paused ? L.T("继续") : L.T("暂停");
            livePauseBtn.BackgroundTintList = ColorStateList.ValueOf(
                new Color(paused ? Color.Rgb(0x3A, 0x2F, 0x22) : ColorNightRaised));
            livePauseBtn.StrokeColor = ColorStateList.ValueOf(
                new Color(paused ? Color.Rgb(0xD9, 0x82, 0x2B) : Color.Rgb(0x3A, 0x40, 0x58)));
            livePauseBtn.SetTextColor(new Color(paused ? Color.Rgb(0xF3, 0xC9, 0x95) : ColorNightText));
        }
        if (dotAnimator != null)
        {
            if (paused && dotAnimator.IsRunning) dotAnimator.Pause();
            else if (!paused && dotAnimator.IsPaused) dotAnimator.Resume();
        }

        if (liveTranslateLabel != null) liveTranslateLabel.Text = L.T("翻译");
        if (liveStopBtn != null) liveStopBtn.Text = L.T("结束");
        if (liveKeepGoingBtn != null) liveKeepGoingBtn.Text = L.T("继续记录");
        if (liveEndNowBtn != null) liveEndNowBtn.Text = L.T("立即结束");
        if (liveTabLines != null) liveTabLines.Text = L.T("逐字稿");
        if (liveTabNotes != null) liveTabNotes.Text = L.T("纪要");
        RenderLiveActionButtons();
        ApplyLiveReadingScale();
        if (liveLinesEmptyHint != null) liveLinesEmptyHint.Text = L.T("会议开始后，听到的对话会一句句出现在这里。");
        if (liveDraftWho != null) liveDraftWho.Text = L.T("正在说…");

        RenderQuickControlPills();
        RenderTranslatePill();
        RenderClock();
        RenderMicSilenced();
        RenderEndBanner();
        SelectSubTab(showNotes);
        SyncLines(scrollIfNearBottom: true);
        RenderNotes();
        RenderDraftBar(paused ? new MeetingController.Subtitle("", "", false) : (Model.CurrentSubtitle ?? new MeetingController.Subtitle("", "", false)));
    }

    private void RenderQuickControlPills()
    {
        if (!IsAdded) return;
        var dp = Resources.DisplayMetrics!.Density;

        if (liveMicBtn != null)
        {
            var muted = Model.IsMicMuted;
            liveMicBtn.Text = muted ? "🔇 " + L.T("已闭麦") : "🎙 " + L.T("闭麦");
            var bg = MakeRounded(muted ? Color.Rgb(0x3B, 0x23, 0x2D) : Color.Rgb(0x24, 0x29, 0x3B), 16 * dp);
            bg.SetStroke((int)Math.Max(1, dp), muted ? Color.Rgb(0x8A, 0x3B, 0x4C) : Color.Rgb(0x32, 0x38, 0x4E));
            liveMicBtn.Background = bg;
            liveMicBtn.SetTextColor(new Color(muted ? Color.Rgb(0xFF, 0x80, 0x8B) : ColorNightText));
        }

        if (liveOverlayBtn != null)
        {
            var showing = FloatingSubtitleOverlay.IsShowing;
            liveOverlayBtn.Text = showing ? "💬 " + L.T("悬浮字幕") + " · " + L.T("开") : "💬 " + L.T("悬浮字幕");
            var bg = MakeRounded(showing ? Color.Rgb(0x28, 0x30, 0x56) : Color.Rgb(0x24, 0x29, 0x3B), 16 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(showing ? ColorPrimary : Color.Rgb(0x32, 0x38, 0x4E)));
            liveOverlayBtn.Background = bg;
            liveOverlayBtn.SetTextColor(new Color(showing ? Color.Rgb(0xC5, 0xCD, 0xFF) : ColorNightMuted));
        }
    }

    private void RenderTranslatePill()
    {
        if (liveTranslatePill == null || liveTranslateLabel == null || !IsAdded) return;
        var dp = Resources.DisplayMetrics!.Density;
        var on = Model.Settings.TranslationOn;

        var bg = MakeRounded(Color.Rgb(0x24, 0x29, 0x3B), 17 * dp);
        bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x32, 0x38, 0x4E));
        liveTranslatePill.Background = bg;

        liveTranslateLabel.SetTextColor(new Color(on ? ColorNightText : ColorNightMuted));

        if (liveTranslateSwitch != null)
        {
            updatingUi = true;
            liveTranslateSwitch.Checked = on;
            updatingUi = false;
        }
    }

    private void SelectSubTab(bool notes)
    {
        showNotes = notes;
        var dp = Resources.DisplayMetrics!.Density;

        if (liveTabLines != null)
        {
            liveTabLines.Background = !notes ? MakeRounded(ColorNightPill, 8 * dp) : null;
            liveTabLines.SetTextColor(new Color(!notes ? ColorNightText : ColorNightMuted));
        }
        if (liveTabNotes != null)
        {
            liveTabNotes.Background = notes ? MakeRounded(ColorNightPill, 8 * dp) : null;
            liveTabNotes.SetTextColor(new Color(notes ? ColorNightText : ColorNightMuted));
        }
        if (liveLinesPane != null) liveLinesPane.Visibility = notes ? ViewStates.Gone : ViewStates.Visible;
        if (liveNotesPane != null) liveNotesPane.Visibility = notes ? ViewStates.Visible : ViewStates.Gone;
    }

    private void RenderMicSilenced()
    {
        if (liveMicSilencedBadge == null || liveMicSilencedText == null || !IsAdded) return;
        var dp = Resources.DisplayMetrics!.Density;
        if (Model.IsMicMuted)
        {
            var bg = MakeRounded(Color.Rgb(0x3B, 0x23, 0x2D), 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x6A, 0x34, 0x43));
            liveMicSilencedBadge.Background = bg;
            if (liveMicSilencedDot != null) liveMicSilencedDot.Background = MakeCircle(ColorDanger);
            liveMicSilencedText.SetTextColor(new Color(Color.Rgb(0xFF, 0x9A, 0xA4)));
            liveMicSilencedText.Text = L.T("麦克风已闭麦，点此取消闭麦");
            liveMicSilencedBadge.Visibility = ViewStates.Visible;
        }
        else if (Model.IsMicSilenced)
        {
            var bg = MakeRounded(Color.Rgb(0x3A, 0x2F, 0x22), 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), Color.Rgb(0x5E, 0x48, 0x2C));
            liveMicSilencedBadge.Background = bg;
            if (liveMicSilencedDot != null) liveMicSilencedDot.Background = MakeCircle(ColorWarn);
            liveMicSilencedText.SetTextColor(new Color(Color.Rgb(0xF3, 0xC9, 0x95)));
            liveMicSilencedText.Text = L.T("麦克风被系统静音");
            liveMicSilencedBadge.Visibility = ViewStates.Visible;
        }
        else
        {
            liveMicSilencedBadge.Visibility = ViewStates.Gone;
        }
    }

    private void RenderEndBanner()
    {
        if (liveEndBanner == null || liveEndBannerText == null) return;
        if (pendingEnd == null)
        {
            liveEndBanner.Visibility = ViewStates.Gone;
            return;
        }

        var left = Math.Max(0, (int)(pendingEnd.Deadline - DateTime.Now).TotalSeconds);
        var why = pendingEnd.Reason is MeetingEndWatch.Reason.AppLeft a
            ? L.F("看起来 {0} 的会议已经结束", a.Name)
            : L.T("已经有一阵没人说话了");
        liveEndBannerText.Text = L.F("{0}，{1} 秒后自动结束本场记录。", why, left);
        liveEndBanner.Visibility = ViewStates.Visible;
    }

    private void RenderClock()
    {
        if (liveClockText == null) return;
        var seconds = Model.Meeting?.IsListening == true
            ? Model.Meeting.ElapsedSeconds
            : 0;
        liveClockText.Text = TranscriptExport.Clock(seconds);
    }

    private void RenderDraftBar(MeetingController.Subtitle sub)
    {
        if (liveDraftBar == null || liveDraftSrc == null || liveDraftDst == null) return;

        var wasNearBottom = autoFollow || IsNearBottom();
        var src = sub.Partial?.Trim() ?? "";
        var dst = Model.Settings.TranslationOn ? (sub.PartialTranslation?.Trim() ?? "") : "";
        var visible = sub.Live && (src.Length > 0 || dst.Length > 0);

        if (!visible)
        {
            liveDraftBar.Visibility = ViewStates.Gone;
            if (linesAdapter != null && liveLinesEmptyHint != null)
            {
                liveLinesEmptyHint.Visibility = linesAdapter.ItemCount == 0 ? ViewStates.Visible : ViewStates.Gone;
            }
            return;
        }

        liveDraftBar.Visibility = ViewStates.Visible;
        liveDraftSrc.Text = src;
        liveDraftSrc.Visibility = src.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
        liveDraftDst.Text = dst;
        liveDraftDst.Visibility = dst.Length > 0 ? ViewStates.Visible : ViewStates.Gone;

        if (liveLinesEmptyHint != null) liveLinesEmptyHint.Visibility = ViewStates.Gone;
        if (wasNearBottom && linesAdapter is { ItemCount: > 0 } && liveLinesRecycler != null)
        {
            liveLinesRecycler.ScrollToPosition(linesAdapter.ItemCount - 1);
        }
    }

    private void SyncLines(bool scrollIfNearBottom)
    {
        if (linesAdapter == null || liveLinesRecycler == null || linesLayoutManager == null) return;

        var wasNearBottom = scrollIfNearBottom && (autoFollow || IsNearBottom());
        var prevCount = linesAdapter.ItemCount;

        var session = Model.LiveSessionId is { } id ? Model.Store.Snapshot(id) : null;
        var items = BuildLineItems(session);
        linesAdapter.Submit(items);

        var hasDraft = liveDraftBar?.Visibility == ViewStates.Visible;
        if (liveLinesEmptyHint != null)
        {
            liveLinesEmptyHint.Visibility = items.Count == 0 && !hasDraft ? ViewStates.Visible : ViewStates.Gone;
        }

        if (wasNearBottom && items.Count > 0 && items.Count >= prevCount)
        {
            liveLinesRecycler.ScrollToPosition(items.Count - 1);
        }
    }

    private List<LiveLineItem> BuildLineItems(Session? session)
    {
        if (session == null || session.Lines.Count == 0) return [];

        var numbers = SpeakerLabels.Numbers(session);
        var names = SpeakerLabels.Names(session);
        var displayMode = Model.SpeakerDisplayFor(session);
        var showDst = Model.Settings.TranslationOn;
        var localStart = session.StartedAt.ToLocalTime();

        var items = new List<LiveLineItem>(session.Lines.Count);
        foreach (var line in session.Lines)
        {
            var isMe = line.Speaker == "me";
            int? number = numbers.TryGetValue(line.Id, out var n) ? n : null;
            var hasName = !isMe && number is { } sp && names.ContainsKey(sp);
            var who = isMe
                ? L.T("我")
                : number is { } speaker
                    ? SpeakerLabels.Format(speaker, names.GetValueOrDefault(speaker), displayMode, num => L.F("发言人 {0}", num))
                    : L.T("发言人");
            var color = isMe
                ? ColorPrimary
                : number is { } num
                    ? LiveNotesViewBuilder.SpeakerColor(num)
                    : ColorSpeakerFallback;
            var renamable = !isMe && line.Voice != null && number != null;
            var dst = showDst ? (Model.Meeting?.Shown(line.Id) ?? line.Dst) : null;
            var fixes = line.Fixes;
            var fixesKey = fixes is { Count: > 0 }
                ? string.Join("|", fixes.Select(f => $"{f.From}>{f.To}"))
                : "";

            items.Add(new LiveLineItem(
                line.Id,
                NotesPrompt.ClockAt(localStart, line.T),
                who,
                color,
                isMe,
                line.Voice,
                number,
                hasName,
                renamable,
                line.Src,
                fixesKey,
                fixes,
                dst,
                line.Starred == true));
        }

        return items;
    }

    private void OnLineStarClicked(LiveLineItem item)
    {
        if (!IsAdded || Model.LiveSessionId is not { } sid) return;
        Model.Store.ToggleLineStar(sid, item.Id);
        SyncLines(scrollIfNearBottom: false);
    }

    private void RenderLiveActionButtons()
    {
        if (!IsAdded) return;
        var snap = Model.LiveSessionId is { } sid ? Model.Store.Snapshot(sid) : null;
        var hasNotes = !string.IsNullOrWhiteSpace(snap?.UserNotes);
        var snapCount = snap?.Snapshots?.Count ?? 0;

        if (liveScratchpadBtn != null)
        {
            liveScratchpadBtn.Text = hasNotes ? "✎•" : "✎";
            liveScratchpadBtn.ContentDescription = L.T("随手记");
            liveScratchpadBtn.SetTextColor(new Color(hasNotes ? ColorOnAir : ColorNightText));
        }
        if (liveSnapshotBtn != null)
        {
            liveSnapshotBtn.Text = snapCount > 0 ? $"📷 {snapCount}" : "📷";
            liveSnapshotBtn.ContentDescription = L.T("会议截图");
            liveSnapshotBtn.SetTextColor(new Color(snapCount > 0 ? Color.Rgb(0x8D, 0x99, 0xFF) : ColorNightText));
        }
        if (liveFontSizeBtn != null)
        {
            var pct = ReadingScaleDialog.ScaleToPercent(Model.Settings.EffectiveLivePanelReadingScale());
            liveFontSizeBtn.Text = "Aa";
            liveFontSizeBtn.ContentDescription = L.T("实时面板文字大小");
            liveFontSizeBtn.SetTextColor(new Color(pct != 100 ? Color.Rgb(0x8D, 0x99, 0xFF) : ColorNightText));
        }
    }

    private void PickLiveSnapshot()
    {
        if (!IsAdded || Model.LiveSessionId == null || snapshotPickerLauncher == null) return;
        try
        {
            snapshotPickerLauncher.Launch("image/*");
        }
        catch
        {
            Model.Say(L.T("无法打开相册"));
        }
    }

    private void HandleSnapshotPicked(Uri? uri)
    {
        if (uri == null || !IsAdded || Context == null || Model.LiveSessionId is not { } sid) return;
        var ctx = Context.ApplicationContext ?? Context;
        var session = Model.Store.Snapshot(sid);
        var secondsIn = session != null
            ? Math.Max(0, (DateTime.UtcNow - session.StartedAt.ToUniversalTime()).TotalSeconds)
            : 0;
        _ = Task.Run(() =>
        {
            var bytes = AndroidAppModel.CompressUriToJpeg(ctx, uri);
            if (bytes is not { Length: > 0 })
            {
                Model.Say(L.T("无法打开相册"));
                return;
            }
            Model.AttachSnapshot(sid, secondsIn, bytes, ".jpg");
            Model.Ui(() => { if (IsAdded) RenderLiveActionButtons(); });
        });
    }

    private void ShowLiveScratchpadDialog()
    {
        if (!IsAdded || Model.LiveSessionId is not { } sid) return;
        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var snap = Model.Store.Snapshot(sid);

        var wrap = new LinearLayout(ctx) { Orientation = Android.Widget.Orientation.Vertical };
        wrap.SetPadding((int)(20 * dp), (int)(12 * dp), (int)(20 * dp), (int)(4 * dp));
        var hint = new TextView(ctx)
        {
            Text = L.T("记下你的重点或待确认问题，AI 整理纪要时会优先纳入。"),
            TextSize = 12.5f,
        };
        hint.SetTextColor(new Color(ColorMuted));
        wrap.AddView(hint);

        // Quick-tag strip matching desktop ScratchpadWindow.
        var tagsRow = new LinearLayout(ctx)
        {
            Orientation = Android.Widget.Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(10 * dp),
            },
        };

        var input = new EditText(ctx)
        {
            Text = snap?.UserNotes ?? "",
            Hint = L.T("输入随手记…"),
            TextSize = 14f,
            Gravity = GravityFlags.Top | GravityFlags.Start,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(10 * dp),
            },
        };
        input.SetMinLines(4);
        input.SetMaxLines(8);
        input.SetTextColor(new Color(AppColors.Ink(ctx)));
        input.SetHintTextColor(new Color(AppColors.Faint(ctx)));
        input.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
        input.Background = MakeRounded(AppColors.SurfaceRaised(ctx), 10 * dp);

        void AppendTag(string prefix)
        {
            var cur = input.Text ?? "";
            var sep = cur.Length == 0 || cur.EndsWith('\n') ? "" : "\n";
            var next = cur + sep + prefix + " ";
            input.Text = next;
            input.SetSelection(next.Length);
        }

        foreach (var (label, prefix) in new[]
        {
            (L.T("+ 待办"), L.T("- 【待办】")),
            (L.T("+ 风险"), L.T("- 【风险】")),
            (L.T("+ 待确认"), L.T("- 【待确认】")),
        })
        {
            var chip = new TextView(ctx)
            {
                Text = label,
                TextSize = 12f,
                Clickable = true,
                Focusable = true,
            };
            chip.SetTypeface(null, TypefaceStyle.Bold);
            chip.SetTextColor(new Color(ColorPrimary));
            var chipBg = MakeRounded(ColorPrimarySoft, 12 * dp);
            chipBg.SetStroke((int)Math.Max(1, dp), new Color(AppColors.PrimaryBorder(ctx)));
            chip.Background = chipBg;
            chip.SetPadding((int)(10 * dp), (int)(5 * dp), (int)(10 * dp), (int)(5 * dp));
            chip.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = (int)(8 * dp),
            };
            var p = prefix;
            chip.Click += (_, _) => AppendTag(p);
            tagsRow.AddView(chip);
        }

        wrap.AddView(tagsRow);
        wrap.AddView(input);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("随手记"))!
            .SetView(wrap)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                Model.Store.SetUserNotes(sid, input.Text);
                RenderLiveActionButtons();
            })!
            .Show();
    }

    private bool IsNearBottom()
    {
        if (liveLinesRecycler == null || linesLayoutManager == null || linesAdapter == null) return true;
        if (linesScrollState != RecyclerView.ScrollStateIdle) return false;
        var count = linesAdapter.ItemCount;
        if (count == 0) return true;
        if (!liveLinesRecycler.CanScrollVertically(1)) return true;

        var lastVisible = linesLayoutManager.FindLastCompletelyVisibleItemPosition();
        if (lastVisible == RecyclerView.NoPosition)
            lastVisible = linesLayoutManager.FindLastVisibleItemPosition();
        return lastVisible >= count - 2;
    }

    private void RenderNotes()
    {
        if (!IsAdded || Context == null || liveNotesContainer == null) return;

        var n = Model.Notes;
        if (liveNotesStateText != null)
        {
            liveNotesStateText.Text = n.Status switch
            {
                NotesEngine.State.Updating => L.T("纪要整理中…"),
                NotesEngine.State.RateLimited => L.T("请求太多，稍后再试"),
                NotesEngine.State.InvalidKey => L.T("AI 服务的 key 不可用"),
                NotesEngine.State.Failed => L.T("纪要这次没刷新"),
                _ => "",
            };
        }

        var shownSession = n.ShownId is { } shown ? Model.Store.Snapshot(shown) : null;
        var startedAt = shownSession?.StartedAt ?? DateTime.UtcNow;
        var names = shownSession != null ? SpeakerLabels.Names(shownSession) : new Dictionary<int, string>();
        var localizeHeadings = Model.TemplateFor(shownSession).BuiltIn;

        LiveNotesViewBuilder.Populate(
            RequireContext(),
            liveNotesContainer,
            n.Notes,
            startedAt,
            names,
            localizeHeadings,
            Model.Ai.HasKey,
            Model.Settings.LiveNotes,
            Model.SpeakerDisplayFor(shownSession),
            textScale: (float)Model.Settings.EffectiveLivePanelReadingScale());
    }

    private void OnSpeakerClicked(LiveLineItem item)
    {
        if (!IsAdded || item.IsMe || item.Voice is not int voice)
            return;
        if (Model.LiveSessionId is not { } sessionId)
            return;

        var ctx = RequireContext();
        var snap = Model.Store.Snapshot(sessionId);
        var choices = snap != null ? SessionStore.SpeakerMergeChoices(snap, Model.SpeakerDisplayFor(snap)) : [];
        var mergeFrom = choices.Length > 1 ? choices.FirstOrDefault(c => c.Voice == voice) : null;

        if (!item.Renamable || item.SpeakerNumber is not int number)
        {
            if (mergeFrom != null)
            {
                activeDialog?.Dismiss();
                activeDialog = SpeakerMergeDialog.Show(
                    ctx,
                    Model,
                    sessionId,
                    mergeFrom,
                    choices.Where(c => c.Voice != mergeFrom.Voice).ToList(),
                    live: true,
                    () => SyncLines(scrollIfNearBottom: false));
            }
            return;
        }

        var dp = Resources.DisplayMetrics!.Density;

        var body = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(ctx)
        {
            Hint = L.T("例如：张三、Daniel"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var currentName = snap != null ? SpeakerLabels.NameOf(snap, voice) ?? "" : "";
        var input = new TextInputEditText(inputLayout.Context!)
        {
            Text = currentName,
            InputType = global::Android.Text.InputTypes.ClassText | global::Android.Text.InputTypes.TextVariationPersonName,
        };
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        var helper = new TextView(ctx)
        {
            Text = L.T("这场会议里这个人说的话都会显示这个名字，纪要里也会用它。")
                + " " + L.T("输入与已有发言人相同的名字会自动合并。"),
            TextSize = 12.5f,
        };
        helper.SetTextColor(new Color(AppColors.Muted(ctx)));
        helper.SetLineSpacing(0f, 1.3f);
        helper.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };
        body.AddView(helper);

        var canEnroll = Model.CanEnrollVoice(sessionId, voice);
        var rememberCheck = new CheckBox(ctx)
        {
            Text = L.T("记住 TA 的声音（下次开会自动识别）"),
            Checked = canEnroll && !string.IsNullOrEmpty(currentName) && Model.Voices.HasName(currentName),
            Enabled = canEnroll,
            TextSize = 13f,
            Alpha = canEnroll ? 1f : 0.55f,
        };
        rememberCheck.SetTextColor(new Color(AppColors.Ink(ctx)));
        rememberCheck.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };
        body.AddView(rememberCheck);

        if (!canEnroll)
        {
            var enrollHint = new TextView(ctx)
            {
                Text = L.T("历史会议未保存声纹特征，新版录制的会议可一键记住声纹"),
                TextSize = 11.5f,
            };
            enrollHint.SetTextColor(new Color(AppColors.Faint(ctx)));
            enrollHint.SetLineSpacing(0f, 1.25f);
            enrollHint.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(2 * dp),
            };
            body.AddView(enrollHint);
        }

        if (mergeFrom != null)
        {
            var mergeBtn = new MaterialButton(ctx)
            {
                Text = L.T("并入其他发言人…"),
                TextSize = 12.5f,
                InsetTop = 0,
                InsetBottom = 0,
                Elevation = 0f,
                StateListAnimator = null,
            };
            mergeBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.PrimarySoft(ctx)));
            mergeBtn.SetTextColor(new Color(AppColors.Primary(ctx)));
            mergeBtn.CornerRadius = (int)(8 * dp);
            mergeBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(12 * dp),
            };
            mergeBtn.Click += (_, _) =>
            {
                activeDialog?.Dismiss();
                activeDialog = SpeakerMergeDialog.Show(
                    ctx,
                    Model,
                    sessionId,
                    mergeFrom,
                    choices.Where(c => c.Voice != mergeFrom.Voice).ToList(),
                    live: true,
                    () => SyncLines(scrollIfNearBottom: false));
            };
            body.AddView(mergeBtn);
        }

        activeDialog?.Dismiss();
        var builder = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.F("给「发言人 {0}」起个名字", number))!
            .SetView(body)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var name = input.Text?.Trim() ?? "";
                Model.RenameVoice(sessionId, voice, name);
                if (canEnroll && rememberCheck.Checked && name.Length > 0 && Model.EnrollVoice(sessionId, voice, name))
                    Model.Say(L.F("已记住「{0}」的声纹", name));
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!;

        if (item.HasName)
        {
            builder.SetNeutralButton(L.F("恢复为发言人 {0}", number), (_, _) =>
                Model.RenameVoice(sessionId, voice, ""));
        }

        activeDialog = builder.Show();
    }

    private void OnGlossaryLineClicked(string summary)
    {
        if (!IsAdded || string.IsNullOrEmpty(summary)) return;
        Model.Say(summary);
    }

    private void StartTickAndPulse()
    {
        if (tickRunnable == null)
        {
            tickRunnable = new Java.Lang.Runnable(() =>
            {
                if (!isStarted || !Model.IsListening) return;
                RenderClock();
                if (pendingEnd != null) RenderEndBanner();
                tickHandler.PostDelayed(tickRunnable!, 1000);
            });
            tickHandler.PostDelayed(tickRunnable, 1000);
        }

        if (liveDot != null && dotAnimator == null)
        {
            dotAnimator = ObjectAnimator.OfFloat(liveDot, "alpha", 1f, 0.28f)!;
            dotAnimator.SetDuration(900);
            dotAnimator.RepeatMode = ValueAnimatorRepeatMode.Reverse;
            dotAnimator.RepeatCount = ValueAnimator.Infinite;
            dotAnimator.Start();
            if (Model.IsPaused)
            {
                dotAnimator.Pause();
                liveDot.Alpha = 1f;
            }
        }
    }

    private void StopTickAndPulse()
    {
        if (tickRunnable != null)
        {
            tickHandler.RemoveCallbacks(tickRunnable);
            tickRunnable.Dispose();
            tickRunnable = null;
        }

        if (dotAnimator != null)
        {
            dotAnimator.Cancel();
            dotAnimator.Dispose();
            dotAnimator = null;
        }

        if (liveDot != null) liveDot.Alpha = 1f;
    }

    private static GradientDrawable MakeRounded(int color, float radiusPx)
    {
        var d = new GradientDrawable();
        d.SetColor(color);
        d.SetCornerRadius(radiusPx);
        return d;
    }

    private static GradientDrawable MakeCircle(int color)
    {
        var d = new GradientDrawable();
        d.SetShape(ShapeType.Oval);
        d.SetColor(color);
        return d;
    }

    // MARK: Inner Types

    private sealed record LiveLineItem(
        string Id,
        string Time,
        string Who,
        int SpeakerColor,
        bool IsMe,
        int? Voice,
        int? SpeakerNumber,
        bool HasName,
        bool Renamable,
        string Src,
        string FixesKey,
        IReadOnlyList<LineFix>? Fixes,
        string? Dst,
        bool Starred)
    {
        public bool Equals(LiveLineItem? other)
        {
            if (other is null) return false;
            return Id == other.Id
                && Time == other.Time
                && Who == other.Who
                && SpeakerColor == other.SpeakerColor
                && IsMe == other.IsMe
                && Voice == other.Voice
                && SpeakerNumber == other.SpeakerNumber
                && HasName == other.HasName
                && Renamable == other.Renamable
                && Src == other.Src
                && FixesKey == other.FixesKey
                && Dst == other.Dst
                && Starred == other.Starred;
        }

        public override int GetHashCode() => HashCode.Combine(Id, Time, Who, SpeakerColor, Src, FixesKey, Dst, Starred);
    }

    private sealed class LiveLineAdapter(
        Action<LiveLineItem> onSpeakerClick,
        Action<string> onGlossaryClick,
        Action<LiveLineItem> onStarClick) : RecyclerView.Adapter
    {
        private List<LiveLineItem> items = [];
        private float textScale = 1f;

        public override int ItemCount => items.Count;

        public void SetTextScale(float scale)
        {
            var clamped = (float)AppSettings.ClampReadingScale(scale);
            if (Math.Abs(textScale - clamped) < 0.001f) return;
            textScale = clamped;
            if (items.Count > 0) NotifyItemRangeChanged(0, items.Count);
        }

        public void Submit(List<LiveLineItem> next)
        {
            var diff = DiffUtil.CalculateDiff(new LineDiffCallback(items, next));
            items = next;
            diff.DispatchUpdatesTo(this);
        }

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            var view = LayoutInflater.From(parent.Context)!.Inflate(Resource.Layout.item_live_line, parent, false)!;
            return new LineViewHolder(view,
                pos => { if (pos >= 0 && pos < items.Count) onSpeakerClick(items[pos]); },
                onGlossaryClick,
                pos => { if (pos >= 0 && pos < items.Count) onStarClick(items[pos]); });
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            if (holder is LineViewHolder vh && position >= 0 && position < items.Count)
            {
                vh.Bind(items[position], textScale);
            }
        }

        private sealed class LineViewHolder : RecyclerView.ViewHolder
        {
            private readonly View accentBar;
            private readonly LinearLayout speakerPill;
            private readonly TextView speakerText;
            private readonly TextView speakerEditMark;
            private readonly TextView timeText;
            private readonly TextView starBtn;
            private readonly GlossaryTextView srcText;
            private readonly TextView dstText;

            public LineViewHolder(View itemView, Action<int> onSpeakerPosClick, Action<string> onGlossaryClick, Action<int> onStarPosClick)
                : base(itemView)
            {
                accentBar = itemView.FindViewById<View>(Resource.Id.lineAccentBar)!;
                speakerPill = itemView.FindViewById<LinearLayout>(Resource.Id.lineSpeakerPill)!;
                speakerText = itemView.FindViewById<TextView>(Resource.Id.lineSpeakerText)!;
                speakerEditMark = itemView.FindViewById<TextView>(Resource.Id.lineSpeakerEditMark)!;
                timeText = itemView.FindViewById<TextView>(Resource.Id.lineTimeText)!;
                starBtn = itemView.FindViewById<TextView>(Resource.Id.lineStarBtn)!;
                srcText = itemView.FindViewById<GlossaryTextView>(Resource.Id.lineSrcText)!;
                dstText = itemView.FindViewById<TextView>(Resource.Id.lineDstText)!;

                speakerPill.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onSpeakerPosClick(pos);
                };

                starBtn.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onStarPosClick(pos);
                };

                srcText.Click += (_, _) =>
                {
                    if (!string.IsNullOrEmpty(srcText.FixesSummary))
                        onGlossaryClick(srcText.FixesSummary!);
                };
            }

            public void Bind(LiveLineItem item, float scale)
            {
                var dp = ItemView.Resources!.DisplayMetrics!.Density;
                var metaScale = ReadingScaleDialog.MetaScale(scale);
                var speakerColor = new Color(item.SpeakerColor);

                var barBg = MakeRounded(item.SpeakerColor, 2 * dp);
                accentBar.Background = barBg;

                var pillWash = Color.Argb(0x28, speakerColor.R, speakerColor.G, speakerColor.B);
                speakerPill.Background = MakeRounded(pillWash, 9 * dp);
                var canAct = item.Renamable || (!item.IsMe && item.Voice != null);
                speakerPill.Clickable = canAct;
                speakerPill.Focusable = canAct;

                speakerText.Text = item.Who;
                speakerText.SetTextColor(speakerColor);
                speakerText.SetTextSize(ComplexUnitType.Sp, 12f * metaScale);

                speakerEditMark.Visibility = item.Renamable ? ViewStates.Visible : ViewStates.Gone;
                speakerEditMark.SetTextColor(speakerColor);
                speakerEditMark.SetTextSize(ComplexUnitType.Sp, 10.5f * metaScale);

                timeText.Text = item.Time;
                timeText.SetTextSize(ComplexUnitType.Sp, 11.5f * metaScale);
                starBtn.Text = item.Starred ? "★" : "☆";
                starBtn.SetTextColor(item.Starred ? Color.Rgb(0xF5, 0xBF, 0x4F) : Color.Rgb(0x6E, 0x74, 0x88));

                srcText.SetTranscriptText(item.Src, item.Fixes);
                var hasFixes = !string.IsNullOrEmpty(srcText.FixesSummary);
                srcText.Clickable = hasFixes;
                srcText.Focusable = hasFixes;

                var hasDst = !string.IsNullOrEmpty(item.Dst);
                srcText.SetTextColor(hasDst ? Color.Rgb(0xD8, 0xDC, 0xE8) : Color.Rgb(0xF2, 0xF3, 0xF8));
                srcText.SetTextSize(ComplexUnitType.Sp, (hasDst ? 14.5f : 15f) * scale);

                if (hasDst)
                {
                    dstText.Text = item.Dst;
                    dstText.SetTextSize(ComplexUnitType.Sp, 15.5f * scale);
                    dstText.Visibility = ViewStates.Visible;
                }
                else
                {
                    dstText.Text = "";
                    dstText.Visibility = ViewStates.Gone;
                }
            }
        }

        private sealed class LineDiffCallback(List<LiveLineItem> oldList, List<LiveLineItem> newList)
            : DiffUtil.Callback
        {
            public override int OldListSize => oldList.Count;
            public override int NewListSize => newList.Count;

            public override bool AreItemsTheSame(int oldItemPosition, int newItemPosition) =>
                oldList[oldItemPosition].Id == newList[newItemPosition].Id;

            public override bool AreContentsTheSame(int oldItemPosition, int newItemPosition) =>
                oldList[oldItemPosition].Equals(newList[newItemPosition]);
        }
    }

    private sealed class ScrollStateTracker(Action<int> onChanged, Action<int, int> onScrolled) : RecyclerView.OnScrollListener
    {
        public override void OnScrollStateChanged(RecyclerView recyclerView, int newState)
        {
            base.OnScrollStateChanged(recyclerView, newState);
            onChanged(newState);
        }

        public override void OnScrolled(RecyclerView recyclerView, int dx, int dy)
        {
            base.OnScrolled(recyclerView, dx, dy);
            onScrolled(dx, dy);
        }
    }

    private sealed class PermissionResultCallback(LiveFragment owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result) => owner.HandlePermissionResult();
    }

    private sealed class SnapshotPickerCallback(LiveFragment owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result) => owner.HandleSnapshotPicked(result as Uri);
    }
}
