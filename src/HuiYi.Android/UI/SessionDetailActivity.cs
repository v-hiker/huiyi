using System.Globalization;
using System.Text;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Util;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using AndroidX.RecyclerView.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.CheckBox;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;
using HuiYi.App.Core;
using HuiYi.App.Platform;
using HuiYi.Localization;
using ClipboardManager = Android.Content.ClipboardManager;
using ColorStateList = Android.Content.Res.ColorStateList;
using Encoding = System.Text.Encoding;
using Orientation = Android.Widget.Orientation;
using PopupMenu = AndroidX.AppCompat.Widget.PopupMenu;
using Uri = Android.Net.Uri;

namespace HuiYi.App.UI;

/// Meeting detail screen: bilingual transcript with glossary marks and search navigation,
/// card-based meeting notes, inline speaker renaming/merging, and multi-format export sharing.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.SessionDetailActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.SessionDetailActivity")]
public sealed partial class SessionDetailActivity : AppCompatActivity
{
    public const string ExtraSessionId = "session_id";
    public const string ExtraSearchQuery = "search_query";
    public const string ExtraPreferNotes = "prefer_notes";

    private const string StateSessionId = "detail_session_id";
    private const string StateSearchQuery = "detail_search_query";
    private const string StateTab = "detail_tab";
    private const string StateSearchIndex = "detail_search_index";
    private const string StateUserPickedTab = "detail_user_picked_tab";
    private const string StateSearchSwitched = "detail_search_switched";

    private static int ColorPrimary => AppColors.Primary();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorTabTrack => AppColors.TabTrack();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorSpeakerFallback => AppColors.Faint();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    public static Intent CreateIntent(Context context, string sessionId, string? searchQuery = null, bool preferNotes = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sessionId);
        var intent = new Intent(context, typeof(SessionDetailActivity));
        intent.PutExtra(ExtraSessionId, sessionId);
        if (!string.IsNullOrWhiteSpace(searchQuery))
            intent.PutExtra(ExtraSearchQuery, searchQuery.Trim());
        if (preferNotes)
            intent.PutExtra(ExtraPreferNotes, true);
        return intent;
    }

    // Views
    private ImageButton? backBtn;
    private View? titleContainer;
    private TextView? titleText;
    private TextView? metaText;
    private MaterialButton? askBtn;
    private MaterialButton? glossaryBtn;
    private MaterialButton? fontSizeBtn;
    private MaterialButton? exportBtn;
    private View? speakerScroll;
    private LinearLayout? speakerRow;
    private LinearLayout? templatePicker;
    private TextView? templatePrefix;
    private TextView? templateValue;
    private MaterialButton? generateBtn;
    private LinearLayout? tabGroup;
    private TextView? tabNotes;
    private TextView? tabCleaned;
    private TextView? tabLines;
    private View? notesToolsBar;
    private LinearLayout? progressStrip;
    private LinearProgressIndicator? notesProgress;
    private TextView? notesStatusText;
    private LinearLayout? searchBar;
    private View? searchDivider;
    private TextView? searchQueryText;
    private TextView? searchCountText;
    private ImageButton? searchPrevBtn;
    private ImageButton? searchNextBtn;
    private ImageButton? searchClearBtn;
    private ScrollView? notesScroll;
    private LinearLayout? notesContainer;
    private View? linesPane;
    private ScrollView? cleanedScroll;
    private LinearLayout? cleanedContainer;
    private LinearLayout? linesActionBar;
    private MaterialButton? resumeBtn;
    private MaterialButton? insertLinesBtn;
    private LinearLayout? audioBar;
    private View? audioDivider;
    private TextView? audioPlayBtn;
    private SeekBar? audioSeekBar;
    private TextView? audioTimeText;
    private TextView? audioDeleteBtn;
    private RecyclerView? linesRecycler;
    private LinearLayoutManager? linesLayoutManager;
    private DetailLineAdapter? linesAdapter;
    private TextView? linesEmptyText;

    private ActivityResultLauncher? snapshotPickerLauncher;
    private RecordingSaveFlow? recordingSave;
    private readonly Handler audioHandler = new(Looper.MainLooper!);
    private Java.Lang.Runnable? audioTickRunnable;
    private MediaPlayer? audioPlayer;
    private string? loadedAudioPath;
    private int probedAudioDurationMs;
    private bool audioSeeking;

    private AndroidX.AppCompat.App.AlertDialog? activeDialog;
    private PopupMenu? activePopup;

    private string sessionId = "";
    private string searchQuery = "";
    private DetailTab tab = DetailTab.Notes;
    private bool tabChosenByUser;
    private bool searchAutoSwitched;
    private bool isStarted;
    private bool isExporting;
    private bool waitingNotesResult;
    private int glossaryRevision;
    private string? notesRenderKey;
    private NotesSearchSession? notesSearch;
    private readonly List<UnifiedSearchMatch> searchMatches = [];
    private int searchMatchIndex = -1;
    private List<DetailLineItem> currentLineItems = [];

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_session_detail);

        sessionId = savedInstanceState?.GetString(StateSessionId)
            ?? Intent?.GetStringExtra(ExtraSessionId)
            ?? "";
        searchQuery = (savedInstanceState?.GetString(StateSearchQuery)
            ?? Intent?.GetStringExtra(ExtraSearchQuery)
            ?? "").Trim();

        if (savedInstanceState != null)
        {
            tab = Enum.IsDefined(typeof(DetailTab), savedInstanceState.GetInt(StateTab, (int)DetailTab.Notes))
                ? (DetailTab)savedInstanceState.GetInt(StateTab, (int)DetailTab.Notes)
                : DetailTab.Notes;
            searchMatchIndex = savedInstanceState.GetInt(StateSearchIndex, -1);
            tabChosenByUser = savedInstanceState.GetBoolean(StateUserPickedTab, false);
            searchAutoSwitched = savedInstanceState.GetBoolean(StateSearchSwitched, false);
        }
        else if (Intent?.GetBooleanExtra(ExtraPreferNotes, false) == true)
        {
            tab = DetailTab.Notes;
        }
        else if (Model.Store.Snapshot(sessionId) is { } initial)
        {
            tab = initial.Notes is { IsEmpty: false } || IsNotesBusyForSession() ? DetailTab.Notes : DetailTab.Lines;
        }

        BindViews();
        snapshotPickerLauncher = RegisterForActivityResult(
            new ActivityResultContracts.GetContent(),
            new DetailSnapshotPickerCallback(this));
        recordingSave = new RecordingSaveFlow(this, () => this);
        StyleControls();
        SetupInsets();
        SetupRecycler();
        WireEvents();
        ConfigureStatusBar();
    }

    protected override void OnStart()
    {
        base.OnStart();
        isStarted = true;
        notesRenderKey = null;
        cleanedRenderKey = null;
        SubscribeEvents(true);
        RefreshAll(allowSearchJump: !searchAutoSwitched && searchQuery.Length > 0);
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (isStarted) RefreshAll(allowSearchJump: false);
    }

    protected override void OnStop()
    {
        isStarted = false;
        SubscribeEvents(false);
        PauseAudioPlayback();
        base.OnStop();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutString(StateSessionId, sessionId);
        outState.PutString(StateSearchQuery, searchQuery);
        outState.PutInt(StateTab, (int)tab);
        outState.PutInt(StateSearchIndex, searchMatchIndex);
        outState.PutBoolean(StateUserPickedTab, tabChosenByUser);
        outState.PutBoolean(StateSearchSwitched, searchAutoSwitched);
    }

    protected override void OnDestroy()
    {
        SubscribeEvents(false);
        ReleaseAudioPlayer();
        activePopup?.Dismiss();
        activePopup = null;
        activeDialog?.Dismiss();
        activeDialog = null;
        base.OnDestroy();
    }

    private void BindViews()
    {
        backBtn = FindViewById<ImageButton>(Resource.Id.detailBackBtn);
        titleContainer = FindViewById<View>(Resource.Id.detailTitleContainer);
        titleText = FindViewById<TextView>(Resource.Id.detailTitleText);
        metaText = FindViewById<TextView>(Resource.Id.detailMetaText);
        askBtn = FindViewById<MaterialButton>(Resource.Id.detailAskBtn);
        glossaryBtn = FindViewById<MaterialButton>(Resource.Id.detailGlossaryBtn);
        fontSizeBtn = FindViewById<MaterialButton>(Resource.Id.detailFontSizeBtn);
        exportBtn = FindViewById<MaterialButton>(Resource.Id.detailExportBtn);
        speakerScroll = FindViewById<View>(Resource.Id.detailSpeakerScroll);
        speakerRow = FindViewById<LinearLayout>(Resource.Id.detailSpeakerRow);
        templatePicker = FindViewById<LinearLayout>(Resource.Id.detailTemplatePicker);
        templatePrefix = FindViewById<TextView>(Resource.Id.detailTemplatePrefix);
        templateValue = FindViewById<TextView>(Resource.Id.detailTemplateValue);
        generateBtn = FindViewById<MaterialButton>(Resource.Id.detailGenerateBtn);
        tabGroup = FindViewById<LinearLayout>(Resource.Id.detailTabGroup);
        tabNotes = FindViewById<TextView>(Resource.Id.detailTabNotes);
        tabCleaned = FindViewById<TextView>(Resource.Id.detailTabCleaned);
        tabLines = FindViewById<TextView>(Resource.Id.detailTabLines);
        notesToolsBar = FindViewById<View>(Resource.Id.detailNotesToolsBar);
        progressStrip = FindViewById<LinearLayout>(Resource.Id.detailProgressStrip);
        notesProgress = FindViewById<LinearProgressIndicator>(Resource.Id.detailNotesProgress);
        notesStatusText = FindViewById<TextView>(Resource.Id.detailNotesStatusText);
        searchBar = FindViewById<LinearLayout>(Resource.Id.detailSearchBar);
        searchDivider = FindViewById<View>(Resource.Id.detailSearchDivider);
        searchQueryText = FindViewById<TextView>(Resource.Id.detailSearchQueryText);
        searchCountText = FindViewById<TextView>(Resource.Id.detailSearchCountText);
        searchPrevBtn = FindViewById<ImageButton>(Resource.Id.detailSearchPrevBtn);
        searchNextBtn = FindViewById<ImageButton>(Resource.Id.detailSearchNextBtn);
        searchClearBtn = FindViewById<ImageButton>(Resource.Id.detailSearchClearBtn);
        notesScroll = FindViewById<ScrollView>(Resource.Id.detailNotesScroll);
        notesContainer = FindViewById<LinearLayout>(Resource.Id.detailNotesContainer);
        linesPane = FindViewById<View>(Resource.Id.detailLinesPane);
        cleanedScroll = FindViewById<ScrollView>(Resource.Id.detailCleanedScroll);
        cleanedContainer = FindViewById<LinearLayout>(Resource.Id.detailCleanedContainer);
        linesActionBar = FindViewById<LinearLayout>(Resource.Id.detailLinesActionBar);
        resumeBtn = FindViewById<MaterialButton>(Resource.Id.detailResumeBtn);
        insertLinesBtn = FindViewById<MaterialButton>(Resource.Id.detailInsertLinesBtn);
        audioBar = FindViewById<LinearLayout>(Resource.Id.detailAudioBar);
        audioDivider = FindViewById<View>(Resource.Id.detailAudioDivider);
        audioPlayBtn = FindViewById<TextView>(Resource.Id.detailAudioPlayBtn);
        audioSeekBar = FindViewById<SeekBar>(Resource.Id.detailAudioSeekBar);
        audioTimeText = FindViewById<TextView>(Resource.Id.detailAudioTimeText);
        audioDeleteBtn = FindViewById<TextView>(Resource.Id.detailAudioDeleteBtn);
        linesRecycler = FindViewById<RecyclerView>(Resource.Id.detailLinesRecycler);
        linesEmptyText = FindViewById<TextView>(Resource.Id.detailLinesEmptyText);
    }

    private void StyleControls()
    {
        var dp = Resources!.DisplayMetrics!.Density;
        if (templatePicker != null)
        {
            var bg = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
            templatePicker.Background = bg;
        }
        if (tabGroup != null)
        {
            tabGroup.Background = LiveNotesViewBuilder.MakeRounded(ColorTabTrack, 10 * dp);
        }
        if (audioPlayBtn != null)
        {
            audioPlayBtn.Background = LiveNotesViewBuilder.MakeCircle(ColorPrimary);
        }
    }

    private void SetupInsets()
    {
        var root = FindViewById<View>(Resource.Id.detailRoot);
        var topBar = FindViewById<View>(Resource.Id.detailTopBar);
        var controlsBar = FindViewById<View>(Resource.Id.detailControlsBar);
        if (root == null) return;

        ViewCompat.SetOnApplyWindowInsetsListener(root, new DetailInsetsListener(
            topBar, controlsBar, progressStrip, searchBar, notesScroll, cleanedScroll, linesRecycler));
        ViewCompat.RequestApplyInsets(root);
    }

    private void ConfigureStatusBar() => AppColors.ApplyStatusBar(this);

    private void SetupRecycler()
    {
        if (linesRecycler == null) return;
        linesLayoutManager = new LinearLayoutManager(this);
        linesAdapter = new DetailLineAdapter(OnSpeakerPillClicked, OnGlossaryLineClicked, OnLineLongClicked, OnDetailStarClicked, OnDetailPlayClicked, ShowEditLineDialog);
        linesAdapter.SetTextScale((float)AppSettings.ClampReadingScale(Model.Settings.ReadingScale));
        linesRecycler.SetLayoutManager(linesLayoutManager);
        linesRecycler.SetAdapter(linesAdapter);
        if (linesRecycler.GetItemAnimator() is SimpleItemAnimator animator)
        {
            animator.SupportsChangeAnimations = false;
        }
    }

    private void WireEvents()
    {
        if (backBtn != null) backBtn.Click += (_, _) => Finish();
        if (titleContainer != null) titleContainer.Click += (_, _) => ShowRenameTitleDialog();
        if (askBtn != null) askBtn.Click += (_, _) => StartActivity(AskMeetingActivity.CreateIntent(this, sessionId));
        if (glossaryBtn != null) glossaryBtn.Click += (_, _) => StartActivity(GlossaryActivity.CreateIntent(this, Model.Store.GroupOf(sessionId)));
        if (fontSizeBtn != null) fontSizeBtn.Click += (_, _) => ShowReadingScaleDialog();
        if (exportBtn != null) exportBtn.Click += (_, _) => ShowExportMenu();
        if (templatePicker != null) templatePicker.Click += (_, _) => ShowTemplatePicker();
        if (generateBtn != null) generateBtn.Click += (_, _) => OnGenerateNotesClicked();
        if (tabNotes != null) tabNotes.Click += (_, _) => SelectTab(DetailTab.Notes, byUser: true);
        if (tabCleaned != null) tabCleaned.Click += (_, _) => SelectTab(DetailTab.Cleaned, byUser: true);
        if (tabLines != null) tabLines.Click += (_, _) => SelectTab(DetailTab.Lines, byUser: true);
        if (resumeBtn != null) resumeBtn.Click += (_, _) => OnResumeMeetingClicked();
        if (insertLinesBtn != null) insertLinesBtn.Click += (_, _) => ShowInsertLinesDialog();
        if (searchPrevBtn != null) searchPrevBtn.Click += (_, _) => MoveSearch(-1);
        if (searchNextBtn != null) searchNextBtn.Click += (_, _) => MoveSearch(1);
        if (searchClearBtn != null) searchClearBtn.Click += (_, _) => ClearSearch();
        if (audioPlayBtn != null) audioPlayBtn.Click += (_, _) => ToggleAudioPlayback();
        if (audioDeleteBtn != null) audioDeleteBtn.Click += (_, _) => ConfirmDeleteLocalAudio();
        if (audioSeekBar != null)
        {
            audioSeekBar.StartTrackingTouch += (_, _) => audioSeeking = true;
            audioSeekBar.StopTrackingTouch += (_, args) =>
            {
                audioSeeking = false;
                if (args.SeekBar == null) return;
                if (audioPlayer == null && !EnsureAudioPlayerReady()) return;
                if (audioPlayer != null && audioPlayer.Duration > 0)
                {
                    var targetMs = (int)((long)audioPlayer.Duration * args.SeekBar.Progress / 1000L);
                    try { audioPlayer.SeekTo(targetMs); } catch { }
                    UpdateAudioBarUi();
                }
            };
        }
    }

    private void SubscribeEvents(bool subscribe)
    {
        if (subscribe)
        {
            L.Changed += OnLanguageChanged;
            Model.Store.Changed += OnStoreChanged;
            Model.NotesChanged += OnNotesChanged;
            Model.CleanupChanged += OnCleanupChanged;
            Model.StateChanged += OnModelStateChanged;
            Model.ReadingScaleChanged += OnReadingScaleChanged;
            Model.Glossary.Changed += OnGlossaryChanged;
            Model.GlossaryReview.Changed += OnGlossaryChanged;
            Model.LineChanged += OnLineChanged;
        }
        else
        {
            L.Changed -= OnLanguageChanged;
            Model.Store.Changed -= OnStoreChanged;
            Model.NotesChanged -= OnNotesChanged;
            Model.CleanupChanged -= OnCleanupChanged;
            Model.StateChanged -= OnModelStateChanged;
            Model.ReadingScaleChanged -= OnReadingScaleChanged;
            Model.Glossary.Changed -= OnGlossaryChanged;
            Model.GlossaryReview.Changed -= OnGlossaryChanged;
            Model.LineChanged -= OnLineChanged;
        }
    }

    private void OnLanguageChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll(allowSearchJump: false);
    });

    private void OnStoreChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll(allowSearchJump: false);
    });

    private void OnNotesChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll(allowSearchJump: false);
    });

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll(allowSearchJump: false);
    });

    private void OnReadingScaleChanged() => Model.Ui(() =>
    {
        if (!IsAlive()) return;
        ApplyReadingScaleVisuals();
        if (Model.Store.Snapshot(sessionId) is { } session)
        {
            RenderNotes(session);
            RenderCleaned(session);
            RenderLines(session);
            RebuildSearchMatches(jumpToActive: false);
        }
    });

    private void ApplyReadingScaleVisuals()
    {
        var scale = (float)AppSettings.ClampReadingScale(Model.Settings.ReadingScale);
        var pct = ReadingScaleDialog.ScaleToPercent(scale);
        linesAdapter?.SetTextScale(scale);
        linesEmptyText?.SetTextSize(ComplexUnitType.Sp, 14f * scale);
        if (fontSizeBtn != null)
        {
            fontSizeBtn.Text = "Aa";
            fontSizeBtn.ContentDescription = L.T("会议记录文字大小");
            var custom = pct != 100;
            fontSizeBtn.SetTextColor(new Color(custom ? ColorPrimary : AppColors.Ink(this)));
            fontSizeBtn.StrokeColor = ColorStateList.ValueOf(new Color(custom ? AppColors.PrimaryBorder(this) : ColorLine));
        }
    }

    private void ShowReadingScaleDialog()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        activeDialog = ReadingScaleDialog.Show(
            this,
            L.T("会议记录文字大小"),
            L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。"),
            AppSettings.ClampReadingScale(Model.Settings.ReadingScale),
            scale => Model.SetReadingScale(scale));
    }

    private void OnGlossaryChanged() => Model.Ui(() =>
    {
        glossaryRevision++;
        if (IsAlive()) RefreshAll(allowSearchJump: false);
    });

    private void OnLineChanged(string _) => Model.Ui(() =>
    {
        if (!IsAlive()) return;
        if (Model.Store.Snapshot(sessionId) is { } session)
        {
            RenderLines(session);
            RebuildSearchMatches(jumpToActive: false);
        }
    });

    private bool IsAlive() => isStarted && !IsDestroyed && !IsFinishing;

    private void RefreshAll(bool allowSearchJump)
    {
        if (IsDestroyed || IsFinishing) return;

        var session = Model.Store.Snapshot(sessionId);
        if (session == null)
        {
            ShowToast(L.T("会议不存在或已被删除"));
            Finish();
            return;
        }

        RenderLocalizedLabels();
        ApplyReadingScaleVisuals();
        RenderHeader(session);
        RenderSpeakers(session);
        RenderNotesToolsAndProgress(session);
        RenderNotes(session);
        RenderLines(session);
        // After the lines: they find out whether the recording is here, which the 整理稿's times need.
        RenderCleaned(session);
        RebuildSearchMatches(jumpToActive: allowSearchJump);
        ApplyTabVisuals();
    }

    private void RenderLocalizedLabels()
    {
        if (backBtn != null) backBtn.ContentDescription = L.T("返回");
        if (askBtn != null) askBtn.Text = L.T("AI 追问");
        if (glossaryBtn != null) glossaryBtn.Text = L.T("词库");
        if (fontSizeBtn != null) fontSizeBtn.ContentDescription = L.T("会议记录文字大小");
        if (exportBtn != null) exportBtn.Text = L.T("导出 ▾");
        if (templatePrefix != null) templatePrefix.Text = L.T("模板");
        if (tabNotes != null) tabNotes.Text = L.T("纪要");
        if (tabCleaned != null) tabCleaned.Text = L.T("整理稿");
        if (tabLines != null) tabLines.Text = L.T("逐字稿");
        if (resumeBtn != null) resumeBtn.Text = L.T("继续会议");
        if (insertLinesBtn != null) insertLinesBtn.Text = L.T("＋ 补录内容");
        if (searchPrevBtn != null) searchPrevBtn.ContentDescription = L.T("上一个匹配");
        if (searchNextBtn != null) searchNextBtn.ContentDescription = L.T("下一个匹配");
        if (searchClearBtn != null) searchClearBtn.ContentDescription = L.T("清除搜索");
        if (linesEmptyText != null) linesEmptyText.Text = L.T("这场会议还没有逐字稿内容。");
    }

    private void RenderHeader(Session session)
    {
        if (titleText != null)
            titleText.Text = session.DisplayTitle;

        if (metaText != null)
        {
            var m = (int)Math.Round(session.Duration.TotalMinutes);
            var durationLabel = m < 1 ? L.T("不到 1 分钟") : L.F("{0} 分钟", m);
            var liveSuffix = session.Id == Model.LiveSessionId ? L.T(" · 正在记录") : "";
            var groupId = Model.Store.GroupOf(session.Id);
            var groupName = groupId != null ? Model.Store.Groups.FirstOrDefault(g => g.Id == groupId)?.Name : null;
            var groupSuffix = !string.IsNullOrEmpty(groupName) ? $" · {groupName}" : "";
            var archiveSuffix = Model.Store.IsArchived(session.Id) ? $" · {L.T("已归档")}" : "";
            metaText.Text = L.F("{0:yyyy年M月d日 HH:mm} · 时长 {1} · {2} 句{3}",
                session.StartedAt.ToLocalTime(), durationLabel, session.Lines.Count, liveSuffix) + groupSuffix + archiveSuffix;
        }

        var isLive = session.Id == (Model.Store.LiveId ?? Model.LiveSessionId);
        if (linesActionBar != null) linesActionBar.Visibility = isLive ? ViewStates.Gone : ViewStates.Visible;
        if (resumeBtn != null) resumeBtn.Visibility = !isLive && !Model.IsListening ? ViewStates.Visible : ViewStates.Gone;
        if (insertLinesBtn != null) insertLinesBtn.Enabled = !isLive;
    }

    private void RenderSpeakers(Session session)
    {
        if (speakerScroll == null || speakerRow == null) return;
        var voices = SpeakerLabels.VoiceNumbers(session);
        if (voices.Count == 0 && session.SpeakerDisplay == null)
        {
            speakerScroll.Visibility = ViewStates.Gone;
            speakerRow.RemoveAllViews();
            return;
        }

        speakerScroll.Visibility = ViewStates.Visible;
        speakerRow.RemoveAllViews();
        var names = SpeakerLabels.Names(session);
        var displayMode = Model.SpeakerDisplayFor(session);
        var dp = Resources!.DisplayMetrics!.Density;
        var ordered = voices.OrderBy(kv => kv.Value).ToList();

        // Compact single-row summary pill (matches templatePicker below, zero horizontal clipping for 4+ speakers).
        var summaryPill = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Clickable = ordered.Count > 0,
            Focusable = ordered.Count > 0,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
            {
                RightMargin = (int)(8 * dp),
            },
        };
        summaryPill.SetGravity(GravityFlags.CenterVertical);
        summaryPill.SetMinimumHeight((int)(36 * dp));
        var pillBg = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
        pillBg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
        summaryPill.Background = pillBg;
        summaryPill.SetPadding((int)(10 * dp), (int)(6 * dp), (int)(10 * dp), (int)(6 * dp));

        // Overlapping mini speaker color avatars (up to 4 dots) with crisp white rings.
        if (ordered.Count > 0)
        {
            var dotsWrap = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    RightMargin = (int)(8 * dp),
                },
            };
            dotsWrap.SetGravity(GravityFlags.CenterVertical);
            var dotCount = Math.Min(ordered.Count, 4);
            var dotSize = (int)(11 * dp);
            for (var i = 0; i < dotCount; i++)
            {
                var fgInt = LiveNotesViewBuilder.SpeakerColor(ordered[i].Value);
                var dotBg = LiveNotesViewBuilder.MakeCircle(fgInt);
                dotBg.SetStroke((int)Math.Max(1, Math.Round(1.5f * dp)), Color.White);
                var dot = new View(this)
                {
                    Background = dotBg,
                    LayoutParameters = new LinearLayout.LayoutParams(dotSize, dotSize)
                    {
                        LeftMargin = i == 0 ? 0 : -(int)(3 * dp),
                    },
                };
                dotsWrap.AddView(dot);
            }
            summaryPill.AddView(dotsWrap);
        }

        string primaryLabel;
        string? secondaryPreview = null;
        if (ordered.Count == 0)
        {
            primaryLabel = L.T("发言人");
        }
        else if (ordered.Count <= 2)
        {
            primaryLabel = string.Join(" · ", ordered.Select(kv =>
            {
                var customName = names.TryGetValue(kv.Value, out var nm) ? nm : null;
                return SpeakerLabels.Format(kv.Value, customName, displayMode, num => L.F("发言人 {0}", num));
            }));
        }
        else
        {
            primaryLabel = L.F("发言人 · {0} 人", ordered.Count);
            var named = ordered
                .Select(kv => names.TryGetValue(kv.Value, out var nm) ? nm : null)
                .Where(nm => !string.IsNullOrWhiteSpace(nm))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .Take(3)
                .ToList();
            if (named.Count > 0)
                secondaryPreview = string.Join("、", named);
        }

        var primaryTv = new TextView(this)
        {
            Text = primaryLabel,
            TextSize = 12.5f,
            Ellipsize = TextUtils.TruncateAt.End,
            LayoutParameters = secondaryPreview == null
                ? new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                : new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent),
        };
        primaryTv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        primaryTv.SetTextColor(new Color(AppColors.Ink(this)));
        primaryTv.SetSingleLine(true);
        summaryPill.AddView(primaryTv);

        if (secondaryPreview != null)
        {
            var subTv = new TextView(this)
            {
                Text = $"  {secondaryPreview}",
                TextSize = 12f,
                Ellipsize = TextUtils.TruncateAt.End,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
            };
            subTv.SetTextColor(new Color(ColorMuted));
            subTv.SetSingleLine(true);
            summaryPill.AddView(subTv);
        }

        if (ordered.Count > 0)
        {
            var chevron = new TextView(this)
            {
                Text = "›",
                TextSize = 15f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    LeftMargin = (int)(4 * dp),
                },
            };
            chevron.SetTextColor(new Color(AppColors.Faint(this)));
            summaryPill.AddView(chevron);

            summaryPill.Click += (_, _) =>
            {
                if (ordered.Count == 1)
                    ShowRenameSpeakerDialog(ordered[0].Key, ordered[0].Value);
                else
                    ShowSpeakersManagerDialog();
            };
        }

        speakerRow.AddView(summaryPill);

        // Pinned per-meeting speaker display override pill on the right (always visible, never pushed off-screen).
        var modeChip = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            Clickable = true,
            Focusable = true,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent),
        };
        modeChip.SetGravity(GravityFlags.CenterVertical);
        modeChip.SetMinimumHeight((int)(36 * dp));
        var isOverride = session.SpeakerDisplay != null;
        var modeBg = LiveNotesViewBuilder.MakeRounded(isOverride ? AppColors.PrimarySoft(this) : ColorGround, 10 * dp);
        modeBg.SetStroke((int)Math.Max(1, dp), new Color(isOverride ? AppColors.PrimaryBorder(this) : ColorLine));
        modeChip.Background = modeBg;
        modeChip.SetPadding((int)(10 * dp), (int)(6 * dp), (int)(10 * dp), (int)(6 * dp));
        var modeText = new TextView(this)
        {
            Text = $"{SpeakerDisplayShortLabel(displayMode)} ▾",
            TextSize = 12f,
        };
        modeText.SetTypeface(isOverride ? Typeface.DefaultBold : null, isOverride ? TypefaceStyle.Bold : TypefaceStyle.Normal);
        modeText.SetTextColor(new Color(isOverride ? ColorPrimary : ColorMuted));
        modeText.SetSingleLine(true);
        modeChip.AddView(modeText);
        modeChip.Click += (_, _) => ShowSpeakerDisplayPicker(session);
        speakerRow.AddView(modeChip);
    }

    private void ShowSpeakersManagerDialog()
    {
        if (!IsAlive() || Model.Store.Snapshot(sessionId) is not { } session) return;
        var voices = SpeakerLabels.VoiceNumbers(session);
        var ordered = voices.OrderBy(kv => kv.Value).ToList();
        if (ordered.Count == 0) return;

        var names = SpeakerLabels.Names(session);
        var mode = Model.SpeakerDisplayFor(session);
        var mergeChoices = SessionStore.SpeakerMergeChoices(session, mode);
        var isLiveSession = Model.Store.LiveId == sessionId;
        var dp = Resources!.DisplayMetrics!.Density;
        var lineCounts = session.Lines
            .Where(l => l.Voice != null && l.Speaker != "me")
            .GroupBy(l => l.Voice!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        var scroll = new ScrollView(this);
        var list = new LinearLayout(this) { Orientation = Orientation.Vertical };
        list.SetPadding((int)(16 * dp), (int)(10 * dp), (int)(16 * dp), (int)(4 * dp));
        scroll.AddView(list);

        foreach (var (voice, number) in ordered)
        {
            var capturedVoice = voice;
            var capturedNumber = number;
            var fgInt = LiveNotesViewBuilder.SpeakerColor(number);
            var customName = names.TryGetValue(number, out var nm) ? nm : null;
            var hasCustom = !string.IsNullOrWhiteSpace(customName);
            var isEnrolled = hasCustom && Model.Voices.HasName(customName!);
            var count = lineCounts.GetValueOrDefault(voice, 0);

            var row = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal,
                Clickable = true,
                Focusable = true,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = (int)(8 * dp),
                },
            };
            row.SetGravity(GravityFlags.CenterVertical);
            var rowBg = LiveNotesViewBuilder.MakeRounded(ColorGround, 12 * dp);
            rowBg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
            row.Background = rowBg;
            row.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));

            var badge = new TextView(this)
            {
                Text = number.ToString(CultureInfo.InvariantCulture),
                TextSize = 12f,
                Gravity = GravityFlags.Center,
                Background = LiveNotesViewBuilder.MakeCircle(fgInt),
                LayoutParameters = new LinearLayout.LayoutParams((int)(28 * dp), (int)(28 * dp))
                {
                    RightMargin = (int)(10 * dp),
                },
            };
            badge.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            badge.SetTextColor(Color.White);
            row.AddView(badge);

            var textCol = new LinearLayout(this)
            {
                Orientation = Orientation.Vertical,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                {
                    RightMargin = (int)(8 * dp),
                },
            };

            var nameTv = new TextView(this)
            {
                Text = hasCustom ? customName! : L.F("发言人 {0}", number),
                TextSize = 14f,
                Ellipsize = TextUtils.TruncateAt.End,
            };
            nameTv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            nameTv.SetTextColor(new Color(AppColors.Ink(this)));
            nameTv.SetSingleLine(true);
            textCol.AddView(nameTv);

            var metaRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            metaRow.SetGravity(GravityFlags.CenterVertical);
            var countTv = new TextView(this)
            {
                Text = hasCustom
                    ? $"{L.F("发言人 {0}", number)} · {L.F("{0} 句", count)}"
                    : L.F("{0} 句", count),
                TextSize = 11.5f,
            };
            countTv.SetTextColor(new Color(ColorMuted));
            metaRow.AddView(countTv);

            if (isEnrolled)
            {
                var voiceTag = new TextView(this)
                {
                    Text = $" · {L.T("✓ 已记声纹")}",
                    TextSize = 11.5f,
                };
                voiceTag.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                voiceTag.SetTextColor(new Color(ColorOnAir));
                metaRow.AddView(voiceTag);
            }
            textCol.AddView(metaRow);
            row.AddView(textCol);

            var mergeFrom = mergeChoices.Length > 1
                ? mergeChoices.FirstOrDefault(c => c.Voice == capturedVoice)
                : null;
            if (mergeFrom != null)
            {
                var capturedMergeFrom = mergeFrom;
                var mergeBtn = new TextView(this)
                {
                    Text = L.T("合并"),
                    TextSize = 12f,
                    Gravity = GravityFlags.Center,
                    Clickable = true,
                    Focusable = true,
                    Background = LiveNotesViewBuilder.MakeRounded(AppColors.PrimarySoft(this), 8 * dp),
                    LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                    {
                        RightMargin = (int)(4 * dp),
                    },
                };
                mergeBtn.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                mergeBtn.SetTextColor(new Color(ColorPrimary));
                mergeBtn.SetPadding((int)(8 * dp), (int)(4 * dp), (int)(8 * dp), (int)(4 * dp));
                mergeBtn.Click += (_, _) =>
                {
                    activeDialog?.Dismiss();
                    activeDialog = SpeakerMergeDialog.Show(
                        this,
                        Model,
                        sessionId,
                        capturedMergeFrom,
                        mergeChoices.Where(c => c.Voice != capturedMergeFrom.Voice).ToList(),
                        isLiveSession,
                        () =>
                        {
                            RefreshAll(allowSearchJump: false);
                            ShowSpeakersManagerDialog();
                        });
                };
                row.AddView(mergeBtn);
            }

            var editBtn = new TextView(this)
            {
                Text = "✎",
                TextSize = 13f,
                Gravity = GravityFlags.Center,
            };
            editBtn.SetTextColor(new Color(ColorPrimary));
            editBtn.SetPadding((int)(8 * dp), (int)(4 * dp), (int)(4 * dp), (int)(4 * dp));
            row.AddView(editBtn);

            row.Click += (_, _) => ShowRenameSpeakerDialog(capturedVoice, capturedNumber, reopenManager: true);
            list.AddView(row);
        }

        activeDialog?.Dismiss();
        var dlgBuilder = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.F("发言人 · {0} 人", ordered.Count))!
            .SetView(scroll)!
            .SetNegativeButton(L.T("关闭"), (_, _) => { })!;
        if (Model.Store.CanUndoVoiceMerge(sessionId))
        {
            dlgBuilder.SetNeutralButton(L.T("撤销合并发言人"), (_, _) => UndoVoiceMergeAndToast());
        }
        activeDialog = dlgBuilder.Show();
    }

    private static string SpeakerDisplayShortLabel(SpeakerDisplayMode mode) => mode switch
    {
        SpeakerDisplayMode.NameWithNumber => L.T("姓名（编号）"),
        SpeakerDisplayMode.NumberOnly => L.T("仅编号（匿名）"),
        _ => L.T("仅姓名"),
    };

    private void ShowSpeakerDisplayPicker(Session session)
    {
        if (IsDestroyed || IsFinishing) return;
        activeDialog?.Dismiss();

        var options = new (SpeakerDisplayMode? Mode, string Label)[]
        {
            (null, L.F("跟随默认（{0}）", SpeakerDisplayShortLabel(Model.Settings.SpeakerDisplay))),
            (SpeakerDisplayMode.Name, L.T("仅姓名")),
            (SpeakerDisplayMode.NameWithNumber, L.T("姓名（编号）")),
            (SpeakerDisplayMode.NumberOnly, L.T("仅编号（匿名）")),
        };

        var labels = options.Select(o => o.Label).ToArray();
        var checkedIndex = Array.FindIndex(options, o => o.Mode == session.SpeakerDisplay);
        if (checkedIndex < 0) checkedIndex = 0;

        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("发言人显示"))!
            .SetSingleChoiceItems(labels, checkedIndex, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < options.Length)
                {
                    Model.Store.SetSpeakerDisplay(sessionId, options[args.Which].Mode);
                    notesRenderKey = null;
                    RefreshAll(allowSearchJump: false);
                }
                (sender as IDialogInterface)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Create();
        activeDialog.Show();
    }

    private void RenderNotesToolsAndProgress(Session session)
    {
        var tpl = Model.TemplateFor(session);
        if (templateValue != null)
        {
            var name = tpl.BuiltIn ? L.T(tpl.Name) : tpl.Name;
            templateValue.Text = tpl.Id == Model.Settings.DefaultTemplateId
                ? L.F("{0}（默认）", name)
                : name;
        }

        var isThisBusy = IsNotesBusyForSession();
        if (generateBtn != null)
        {
            generateBtn.Text = isThisBusy
                ? L.T("整理中…")
                : session.Notes is { IsEmpty: false }
                    ? L.T("重新整理纪要")
                    : L.T("生成纪要");
            generateBtn.Enabled = !isThisBusy && session.Id != Model.LiveSessionId;
        }

        if (progressStrip != null && notesStatusText != null && notesProgress != null)
        {
            if (isThisBusy)
            {
                progressStrip.Visibility = ViewStates.Visible;
                notesProgress.Visibility = ViewStates.Visible;
                notesStatusText.Text = L.T("AI 正在通读整场会议…");
            }
            else
            {
                progressStrip.Visibility = ViewStates.Gone;
                if (waitingNotesResult)
                {
                    waitingNotesResult = false;
                    if (Model.Notes.LastFailedId == sessionId && !string.IsNullOrWhiteSpace(Model.Notes.LastError))
                    {
                        ShowToast(Model.Notes.LastError);
                    }
                    else
                    {
                        switch (Model.Notes.Status)
                        {
                            case NotesEngine.State.RateLimited:
                                ShowToast(L.T("请求太多，稍后再试"));
                                break;
                            case NotesEngine.State.InvalidKey:
                                ShowToast(L.T("AI 服务的 key 不可用"));
                                break;
                            case NotesEngine.State.NoKey:
                                ShowToast(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"));
                                break;
                            case NotesEngine.State.Failed:
                                ShowToast(L.T("纪要这次没刷新"));
                                break;
                        }
                    }
                }
            }
        }
    }

    private bool IsNotesBusyForSession() =>
        (Model.Notes.IsBusy || Model.Notes.Status == NotesEngine.State.Updating)
        && (Model.Notes.GeneratingId == sessionId
            || (sessionId == Model.LiveSessionId && Model.Notes.ShownId == sessionId));

    private void RenderNotes(Session session)
    {
        if (notesContainer == null) return;

        var names = SpeakerLabels.Names(session);
        var displayMode = Model.SpeakerDisplayFor(session);
        var tpl = Model.TemplateFor(session);
        var builtIn = tpl.BuiltIn;
        var isBusy = IsNotesBusyForSession();
        var serializedNotes = session.Notes is { IsEmpty: false } ? JsonSerializer.Serialize(session.Notes, Json.Options) : "";
        var snapshotsKey = session.Snapshots is { Count: > 0 }
            ? string.Join(";", session.Snapshots.Select(s => $"{s.Id}:{s.FileName}:{s.Caption}"))
            : "";
        var scale = (float)AppSettings.ClampReadingScale(Model.Settings.ReadingScale);
        var scalePct = ReadingScaleDialog.ScaleToPercent(scale);
        var key = string.Join("|",
            session.Id,
            Model.Store.GroupOf(session.Id) ?? "",
            tpl.Id,
            L.Language,
            scalePct,
            Model.Ai.HasKey,
            Model.Ai.Usable,
            isBusy,
            glossaryRevision,
            builtIn,
            displayMode,
            searchQuery,
            session.UserNotes ?? "",
            snapshotsKey,
            string.Join(",", names.OrderBy(n => n.Key).Select(n => $"{n.Key}={n.Value}")),
            serializedNotes);

        if (key == notesRenderKey) return;
        notesRenderKey = key;

        var emptyMsg = isBusy
            ? L.T("AI 正在通读整场会议…")
            : !Model.Ai.HasKey
                ? L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。完整的双语内容在「逐字稿」里。")
                : L.T("这场会议还没有纪要，点击「生成纪要」即可生成。");

        Dictionary<string, TermReviewItem?>? review = null;
        if (session.Notes is { IsEmpty: false } writtenNotes)
        {
            var context = Model.GlossaryFor(session.Id);
            var view = Model.Glossary.ScopeView(context.Template, context.Project);
            review = new Dictionary<string, TermReviewItem?>(StringComparer.OrdinalIgnoreCase);
            foreach (var noteTerm in GlossaryReview.ReviewTerms(writtenNotes))
            {
                review.TryAdd(noteTerm.Name, Model.GlossaryReview.Resolve(session.Id, noteTerm, context, Model.Glossary, view));
            }
        }
        TermReviewItem? ResolveTerm(NoteTerm t) => review != null && review.TryGetValue(t.Name, out var found) ? found : null;

        notesSearch = LiveNotesViewBuilder.PopulateCards(
            this,
            notesContainer,
            session.Notes,
            session.StartedAt,
            names,
            builtIn,
            emptyMsg,
            term => CreateTermReviewButton(session.Id, term, ResolveTerm(term)),
            searchQuery,
            displayMode,
            termAction: () => CreateReviewTermsButton(session.Id),
            foldTerm: term => ResolveTerm(term)?.Status == TermReviewStatus.Known,
            textScale: scale);

        // Prepend personal scratchpad and meeting snapshots cards at the top of Notes pane.
        notesContainer.AddView(CreateUserNotesCard(session.UserNotes, scale), 0);
        notesContainer.AddView(CreateSnapshotsCard(session, scale), 1);
    }

    private View CreateUserNotesCard(string? userNotes, float scale)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var metaScale = ReadingScaleDialog.MetaScale(scale);
        var card = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = (int)(12 * dp),
            },
            Radius = 14 * dp,
            CardElevation = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = ColorLine,
            Clickable = true,
            Focusable = true,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));

        var box = new LinearLayout(this)
        {
            Orientation = Android.Widget.Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        box.SetPadding((int)(16 * dp), (int)(12 * dp), (int)(16 * dp), (int)(12 * dp));

        var head = new LinearLayout(this) { Orientation = Android.Widget.Orientation.Horizontal };
        var title = new TextView(this)
        {
            Text = L.T("我的笔记"),
            TextSize = 12.5f * metaScale,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        title.SetTypeface(null, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorPrimary));
        var action = new TextView(this)
        {
            Text = string.IsNullOrWhiteSpace(userNotes) ? L.T("添加") : L.T("编辑"),
            TextSize = 12f * metaScale,
        };
        action.SetTextColor(new Color(ColorPrimary));
        head.AddView(title);
        head.AddView(action);
        box.AddView(head);

        var body = new TextView(this)
        {
            Text = string.IsNullOrWhiteSpace(userNotes)
                ? L.T("记下你的重点或待确认问题，AI 整理纪要时会优先纳入。")
                : userNotes.Trim(),
            TextSize = 13.5f * scale,
        };
        body.SetTextColor(new Color(string.IsNullOrWhiteSpace(userNotes) ? AppColors.Faint(this) : AppColors.Ink(this)));
        body.SetPadding(0, (int)(6 * dp), 0, 0);
        box.AddView(body);

        card.AddView(box);
        card.Click += (_, _) => ShowUserNotesDialog();
        return card;
    }

    private View CreateSnapshotsCard(Session session, float scale)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var metaScale = ReadingScaleDialog.MetaScale(scale);
        var snaps = session.Snapshots ?? [];
        var card = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = (int)(12 * dp),
            },
            Radius = 14 * dp,
            CardElevation = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = ColorLine,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));

        var box = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        box.SetPadding((int)(16 * dp), (int)(12 * dp), (int)(16 * dp), (int)(12 * dp));

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var title = new TextView(this)
        {
            Text = snaps.Count > 0 ? $"{L.T("会议截图")}  ·  {L.F("{0} 张截图", snaps.Count)}" : L.T("会议截图"),
            TextSize = 12.5f * metaScale,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        title.SetTypeface(null, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorPrimary));

        var addBtn = new TextView(this)
        {
            Text = $"＋ {L.T("添加")}",
            TextSize = 12f * metaScale,
            Clickable = true,
            Focusable = true,
        };
        addBtn.SetTypeface(null, TypefaceStyle.Bold);
        addBtn.SetTextColor(new Color(ColorPrimary));
        addBtn.SetPadding((int)(8 * dp), (int)(2 * dp), 0, (int)(2 * dp));
        addBtn.Click += (_, _) => PickSnapshotImage();

        head.AddView(title);
        head.AddView(addBtn);
        box.AddView(head);

        if (snaps.Count == 0)
        {
            var hint = new TextView(this)
            {
                Text = L.T("截取会议画面（PPT / 流程图），可选 AI 识图融合进纪要"),
                TextSize = 12.5f * scale,
                Clickable = true,
                Focusable = true,
            };
            hint.SetTextColor(new Color(AppColors.Faint(this)));
            hint.SetPadding(0, (int)(6 * dp), 0, 0);
            hint.Click += (_, _) => PickSnapshotImage();
            box.AddView(hint);
        }
        else
        {
            var scroll = new HorizontalScrollView(this)
            {
                HorizontalScrollBarEnabled = false,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(10 * dp),
                },
            };
            var strip = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            var folder = System.IO.Path.Combine(Model.Store.SessionFolder(session.Id), "snapshots");

            foreach (var snap in snaps)
            {
                var captured = snap;
                var tile = new FrameLayout(this)
                {
                    Clickable = true,
                    Focusable = true,
                    LayoutParameters = new LinearLayout.LayoutParams((int)(120 * dp), (int)(86 * dp))
                    {
                        RightMargin = (int)(8 * dp),
                    },
                };
                tile.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
                tile.ClipToOutline = true;

                var img = new ImageView(this)
                {
                    LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
                };
                img.SetScaleType(ImageView.ScaleType.CenterCrop);
                var filePath = System.IO.Path.Combine(folder, snap.FileName);
                var bmp = AndroidAppModel.DecodeSampledBitmap(filePath, (int)(240 * dp));
                if (bmp != null) img.SetImageBitmap(bmp);
                tile.AddView(img);

                var badgeRow = new LinearLayout(this)
                {
                    Orientation = Orientation.Horizontal,
                    LayoutParameters = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Start)
                    {
                        LeftMargin = (int)(5 * dp),
                        BottomMargin = (int)(5 * dp),
                    },
                };
                var timeBadge = new TextView(this)
                {
                    Text = TranscriptExport.Clock(snap.T),
                    TextSize = 10f,
                };
                timeBadge.SetTextColor(Color.White);
                timeBadge.SetPadding((int)(5 * dp), (int)(1 * dp), (int)(5 * dp), (int)(1 * dp));
                timeBadge.Background = LiveNotesViewBuilder.MakeRounded(Color.Argb(0xB8, 0x1B, 0x1E, 0x2B), 6 * dp);
                badgeRow.AddView(timeBadge);

                if (!string.IsNullOrWhiteSpace(snap.Caption))
                {
                    var aiBadge = new TextView(this)
                    {
                        Text = "AI",
                        TextSize = 9.5f,
                        LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                        {
                            LeftMargin = (int)(4 * dp),
                        },
                    };
                    aiBadge.SetTypeface(null, TypefaceStyle.Bold);
                    aiBadge.SetTextColor(Color.White);
                    aiBadge.SetPadding((int)(5 * dp), (int)(1 * dp), (int)(5 * dp), (int)(1 * dp));
                    aiBadge.Background = LiveNotesViewBuilder.MakeRounded(ColorOnAir, 6 * dp);
                    badgeRow.AddView(aiBadge);
                }

                tile.AddView(badgeRow);
                tile.Click += (_, _) => ShowSnapshotDetailDialog(session, captured);
                strip.AddView(tile);
            }

            scroll.AddView(strip);
            box.AddView(scroll);
        }

        card.AddView(box);
        return card;
    }

    private void PickSnapshotImage()
    {
        if (IsFinishing || IsDestroyed || snapshotPickerLauncher == null) return;
        try
        {
            snapshotPickerLauncher.Launch("image/*");
        }
        catch
        {
            ShowToast(L.T("无法打开相册"));
        }
    }

    private void HandleSnapshotPicked(Uri? uri)
    {
        if (uri == null || IsFinishing || IsDestroyed) return;
        var ctx = ApplicationContext ?? this;
        var snap = Model.Store.Snapshot(sessionId);
        var t = snap?.Lines.LastOrDefault()?.T ?? 0;
        _ = Task.Run(() =>
        {
            var bytes = AndroidAppModel.CompressUriToJpeg(ctx, uri);
            if (bytes is not { Length: > 0 })
            {
                Model.Ui(() => ShowToast(L.T("无法打开相册")));
                return;
            }
            Model.AttachSnapshot(sessionId, t, bytes, ".jpg");
            Model.Ui(() =>
            {
                if (!IsAlive()) return;
                notesRenderKey = null;
                RefreshAll(allowSearchJump: false);
            });
        });
    }

    private void ShowSnapshotDetailDialog(Session session, MeetingSnapshot snap)
    {
        if (!IsAlive()) return;
        var dp = Resources!.DisplayMetrics!.Density;
        var filePath = System.IO.Path.Combine(Model.Store.SessionFolder(session.Id), "snapshots", snap.FileName);

        var scroll = new ScrollView(this);
        var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
        wrap.SetPadding((int)(18 * dp), (int)(12 * dp), (int)(18 * dp), (int)(4 * dp));
        scroll.AddView(wrap);

        var img = new ImageView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(220 * dp)),
        };
        img.SetScaleType(ImageView.ScaleType.FitCenter);
        img.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
        var bmp = AndroidAppModel.DecodeSampledBitmap(filePath, (int)(720 * dp));
        if (bmp != null) img.SetImageBitmap(bmp);
        wrap.AddView(img);

        var toolsRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(10 * dp),
            },
        };
        toolsRow.SetGravity(GravityFlags.CenterVertical);

        var timeLabel = new TextView(this)
        {
            Text = TranscriptExport.Clock(snap.T),
            TextSize = 12f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        timeLabel.SetTextColor(new Color(ColorMuted));
        toolsRow.AddView(timeLabel);

        var captionInput = new EditText(this)
        {
            Text = snap.Caption ?? "",
            Hint = L.T("截取会议画面（PPT / 流程图），可选 AI 识图融合进纪要"),
            TextSize = 13.5f,
            Gravity = GravityFlags.Top | GravityFlags.Start,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            },
        };
        captionInput.SetMinLines(3);
        captionInput.SetMaxLines(7);
        captionInput.SetTextColor(new Color(AppColors.Ink(this)));
        captionInput.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
        captionInput.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);

        if (Model.Ai.HasKey)
        {
            var aiBtn = new MaterialButton(this)
            {
                Text = L.T("AI 识图"),
                TextSize = 12f,
                InsetTop = 0,
                InsetBottom = 0,
            };
            aiBtn.SetMinHeight((int)(32 * dp));
            aiBtn.SetMinimumHeight((int)(32 * dp));
            aiBtn.CornerRadius = (int)(8 * dp);
            aiBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.PrimarySoft(this)));
            aiBtn.SetTextColor(new Color(ColorPrimary));
            aiBtn.Click += async (_, _) =>
            {
                aiBtn.Enabled = false;
                aiBtn.Text = L.T("识图中…");
                var ok = await Model.DescribeSnapshotAsync(session.Id, snap.Id);
                if (!IsAlive()) return;
                aiBtn.Enabled = true;
                aiBtn.Text = L.T("AI 识图");
                if (ok)
                {
                    var fresh = Model.Store.Snapshot(session.Id)?.Snapshots?.FirstOrDefault(x => x.Id == snap.Id);
                    if (fresh?.Caption != null) captionInput.Text = fresh.Caption;
                    notesRenderKey = null;
                    RefreshAll(allowSearchJump: false);
                }
                else
                {
                    ShowToast(L.T("当前模型暂不支持识图，请换用支持视觉的模型"));
                }
            };
            toolsRow.AddView(aiBtn);
        }

        wrap.AddView(toolsRow);
        wrap.AddView(captionInput);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("会议截图"))!
            .SetView(scroll)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                Model.Store.SetSnapshotCaption(session.Id, snap.Id, captionInput.Text?.Trim() ?? "");
                notesRenderKey = null;
                RefreshAll(allowSearchJump: false);
            })!
            .SetNeutralButton(L.T("删除截图"), (_, _) =>
            {
                Model.Store.RemoveSnapshot(session.Id, snap.Id);
                notesRenderKey = null;
                RefreshAll(allowSearchJump: false);
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void ShowUserNotesDialog()
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var snap = Model.Store.Snapshot(sessionId);
        var wrap = new LinearLayout(this) { Orientation = Android.Widget.Orientation.Vertical };
        wrap.SetPadding((int)(20 * dp), (int)(12 * dp), (int)(20 * dp), (int)(4 * dp));
        var hint = new TextView(this)
        {
            Text = L.T("记下你的重点或待确认问题，AI 整理纪要时会优先纳入。"),
            TextSize = 12.5f,
        };
        hint.SetTextColor(new Color(ColorMuted));
        wrap.AddView(hint);

        var input = new EditText(this)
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
        input.SetTextColor(new Color(AppColors.Ink(this)));
        input.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
        input.Background = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(this), 10 * dp);
        wrap.AddView(input);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("我的笔记"))!
            .SetView(wrap)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                Model.Store.SetUserNotes(sessionId, input.Text);
                notesRenderKey = null;
                RefreshAll(allowSearchJump: false);
            })!
            .Show();
    }

    private void OnDetailStarClicked(DetailLineItem item)
    {
        Model.Store.ToggleLineStar(sessionId, item.Id);
        RefreshAll(allowSearchJump: false);
    }

    private void OnDetailPlayClicked(DetailLineItem item)
    {
        if (!item.CanReplay) return;
        PlayAudioFrom(item.Seconds);
    }

    private void RefreshAudioBar()
    {
        if (audioBar == null || audioDivider == null) return;
        var path = AudioArchive.FindAudioFile(Model.Store.SessionFolder(sessionId));
        var hasAudio = !string.IsNullOrEmpty(path);
        audioAvailable = hasAudio;
        ApplyAudioBarVisibility();
        if (!hasAudio)
        {
            ReleaseAudioPlayer();
            return;
        }
        if (!string.Equals(loadedAudioPath, path, StringComparison.Ordinal))
        {
            ReleaseAudioPlayer();
            loadedAudioPath = path;
            probedAudioDurationMs = ProbeLocalAudioDurationMs(path!);
        }
        else if (probedAudioDurationMs <= 0)
        {
            probedAudioDurationMs = ProbeLocalAudioDurationMs(path!);
        }
        UpdateAudioBarUi();
    }

    /// Reads the duration of a local `.wav` (fast header probe) or `.m4a` file without
    /// instantiating MediaPlayer so the replay bar shows the real total duration immediately.
    private static int ProbeLocalAudioDurationMs(string path)
    {
        try
        {
            if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 44)
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    Span<byte> hdr = stackalloc byte[44];
                    if (fs.Read(hdr) == 44)
                    {
                        var byteRate = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr[28..32]);
                        var dataSize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(hdr[40..44]);
                        var effectiveData = dataSize > 0 && dataSize <= info.Length - 44 ? (long)dataSize : info.Length - 44;
                        if (byteRate > 0 && effectiveData > 0)
                            return (int)Math.Min(int.MaxValue, effectiveData * 1000L / byteRate);
                    }
                }
            }

            using var retriever = new MediaMetadataRetriever();
            retriever.SetDataSource(path);
            var raw = retriever.ExtractMetadata(MetadataKey.Duration);
            return int.TryParse(raw, out var ms) && ms > 0 ? ms : 0;
        }
        catch
        {
            return 0;
        }
    }

    private bool EnsureAudioPlayerReady()
    {
        if (audioPlayer != null) return true;
        var path = AudioArchive.FindAudioFile(Model.Store.SessionFolder(sessionId));
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            var mp = new MediaPlayer();
            mp.SetDataSource(path);
            mp.Prepare();
            mp.Completion += (_, _) =>
            {
                StopAudioTicker();
                UpdateAudioBarUi();
            };
            audioPlayer = mp;
            loadedAudioPath = path;
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: prepare failed ({ex.GetType().Name})");
            ReleaseAudioPlayer();
            return false;
        }
    }

    private void ToggleAudioPlayback()
    {
        if (!EnsureAudioPlayerReady() || audioPlayer == null) return;
        try
        {
            if (audioPlayer.IsPlaying)
            {
                audioPlayer.Pause();
                StopAudioTicker();
            }
            else
            {
                audioPlayer.Start();
                StartAudioTicker();
            }
            UpdateAudioBarUi();
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: toggle failed ({ex.GetType().Name})");
        }
    }

    private void PlayAudioFrom(double seconds)
    {
        if (!EnsureAudioPlayerReady() || audioPlayer == null) return;
        try
        {
            var targetMs = (int)Math.Clamp(seconds * 1000.0, 0, Math.Max(0, audioPlayer.Duration - 200));
            audioPlayer.SeekTo(targetMs);
            if (!audioPlayer.IsPlaying) audioPlayer.Start();
            StartAudioTicker();
            UpdateAudioBarUi();
        }
        catch (Exception ex)
        {
            Log.Debug($"audio: seek failed ({ex.GetType().Name})");
        }
    }

    private void PauseAudioPlayback()
    {
        StopAudioTicker();
        if (audioPlayer is { IsPlaying: true })
        {
            try { audioPlayer.Pause(); } catch { }
        }
        UpdateAudioBarUi();
    }

    private void ReleaseAudioPlayer()
    {
        StopAudioTicker();
        if (audioPlayer != null)
        {
            try { if (audioPlayer.IsPlaying) audioPlayer.Stop(); } catch { }
            try { audioPlayer.Release(); } catch { }
            try { audioPlayer.Dispose(); } catch { }
            audioPlayer = null;
        }
        loadedAudioPath = null;
        probedAudioDurationMs = 0;
    }

    private void StartAudioTicker()
    {
        StopAudioTicker();
        audioTickRunnable = new Java.Lang.Runnable(() =>
        {
            if (!IsAlive() || audioPlayer is not { IsPlaying: true })
            {
                UpdateAudioBarUi();
                return;
            }
            UpdateAudioBarUi();
            if (audioTickRunnable != null) audioHandler.PostDelayed(audioTickRunnable, 250);
        });
        audioHandler.PostDelayed(audioTickRunnable, 250);
    }

    private void StopAudioTicker()
    {
        if (audioTickRunnable != null)
        {
            audioHandler.RemoveCallbacks(audioTickRunnable);
            audioTickRunnable = null;
        }
    }

    private void UpdateAudioBarUi()
    {
        if (audioPlayBtn == null || audioSeekBar == null || audioTimeText == null) return;
        var playing = audioPlayer is { IsPlaying: true };
        audioPlayBtn.Text = playing ? "❚❚" : "▶";
        audioPlayBtn.ContentDescription = L.T("播放 / 暂停本场录音");
        if (audioDeleteBtn != null) audioDeleteBtn.ContentDescription = L.T("删除录音");

        if (audioPlayer != null && audioPlayer.Duration > 0)
        {
            var pos = Math.Max(0, audioPlayer.CurrentPosition);
            var dur = audioPlayer.Duration;
            probedAudioDurationMs = dur;
            if (!audioSeeking)
                audioSeekBar.Progress = (int)Math.Clamp(pos * 1000L / dur, 0, 1000);
            audioTimeText.Text = $"{TranscriptExport.Clock(pos / 1000.0)} / {TranscriptExport.Clock(dur / 1000.0)}";
        }
        else if (probedAudioDurationMs > 0)
        {
            if (!audioSeeking) audioSeekBar.Progress = 0;
            audioTimeText.Text = $"00:00 / {TranscriptExport.Clock(probedAudioDurationMs / 1000.0)}";
        }
        else
        {
            if (!audioSeeking) audioSeekBar.Progress = 0;
            audioTimeText.Text = "00:00 / 00:00";
        }
    }

    private void ConfirmDeleteLocalAudio()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("删除本场本地录音？"))!
            .SetMessage(L.T("仅删除本机保存的录音文件，逐字稿与会议纪要不受影响。"))!
            .SetPositiveButton(L.T("删除录音"), (_, _) =>
            {
                ReleaseAudioPlayer();
                AudioArchive.DeleteAudioFiles(Model.Store.SessionFolder(sessionId));
                Model.Store.SetHasAudio(sessionId, false);
                RefreshAll(allowSearchJump: false);
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private View CreateReviewTermsButton(string id)
    {
        var label = L.T("整理术语…");
        if (Model.Store.Get(id) is { } session)
        {
            var pending = Model.GlossaryReview.Collect(
                [session],
                s => Model.GlossaryFor(s.Id),
                Model.Glossary,
                new HashSet<string>()).Count;
            if (pending > 0) label = L.F("整理术语（{0}）…", pending);
        }

        return BuildTermActionButton(label, highlight: true, () =>
        {
            if (Model.Store.Get(id) is not { } current) return;
            var items = Model.GlossaryReview.Collect(
                [current],
                s => Model.GlossaryFor(s.Id),
                Model.Glossary,
                new HashSet<string>(),
                includeKnown: true);
            OpenTermReview(id, items);
        });
    }

    private View? CreateTermReviewButton(string id, NoteTerm term, TermReviewItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(term.Name)) return null;
        var label = item.Status switch
        {
            TermReviewStatus.Known => L.F("{0} · 编辑词条…", GlossaryScopeUi.ScopeName(Model.Store, item.Project)),
            TermReviewStatus.NewMisheard => L.F("{0} · 补充误听…", GlossaryScopeUi.ScopeName(Model.Store, item.Project)),
            TermReviewStatus.Similar or TermReviewStatus.Conflict => L.T("查看词库对照…"),
            _ => L.T("编辑后加入…"),
        };

        return BuildTermActionButton(label, highlight: item.Status != TermReviewStatus.Known, () =>
        {
            var context = Model.GlossaryFor(id);
            var current = GlossaryReview.ReviewTerms(Model.Store.Get(id)?.Notes)
                .FirstOrDefault(t => Glossary.SameText(t.Name, term.Name.Trim()));
            if (current == null)
            {
                RefreshAll(allowSearchJump: false);
                return;
            }
            if (Model.GlossaryReview.Resolve(id, current, context, Model.Glossary) is not { } fresh) return;
            if (fresh is { Status: TermReviewStatus.Known, Target: { } known })
            {
                StartActivity(GlossaryActivity.CreateIntent(this, known.Project, known.TermId));
            }
            else
            {
                OpenTermReview(id, [fresh]);
            }
        });
    }

    private MaterialButton BuildTermActionButton(string label, bool highlight, Action onClick)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var btn = new MaterialButton(this)
        {
            Text = label,
            TextSize = 12f,
            InsetTop = 0,
            InsetBottom = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            Elevation = 0f,
            StateListAnimator = null,
        };
        btn.SetMinHeight((int)(32 * dp));
        btn.SetMinimumHeight((int)(32 * dp));
        btn.SetMinWidth(0);
        btn.SetMinimumWidth(0);
        btn.SetPadding((int)(12 * dp), (int)(4 * dp), (int)(12 * dp), (int)(4 * dp));
        btn.CornerRadius = (int)(8 * dp);

        if (highlight)
        {
            btn.SetTextColor(new Color(ColorPrimary));
            btn.StrokeColor = ColorStateList.ValueOf(new Color(AppColors.PrimaryBorder(this)));
            btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.Surface(this)));
        }
        else
        {
            btn.SetTextColor(new Color(ColorOnAir));
            btn.StrokeColor = ColorStateList.ValueOf(new Color(AppColors.IsNight(this) ? Color.Rgb(0x25, 0x66, 0x51) : Color.Rgb(0xC6, 0xEB, 0xDC)));
            btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.OnAirSoft(this)));
        }
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void OpenTermReview(string id, IReadOnlyList<TermReviewItem> terms, Action<int, string?>? onDone = null)
    {
        activeDialog?.Dismiss();
        activeDialog = GlossaryCandidatesDialog.Show(this, Model, terms, id, (saved, lastText) =>
        {
            glossaryRevision++;
            onDone?.Invoke(saved, lastText);
            RefreshAll(allowSearchJump: false);
        });
    }

    private void RenderLines(Session session)
    {
        if (linesAdapter == null) return;

        RefreshAudioBar();
        var items = BuildLineItems(session);
        currentLineItems = items;
        linesAdapter.Submit(items);

        if (linesEmptyText != null)
        {
            linesEmptyText.Visibility = items.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        }
    }

    private List<DetailLineItem> BuildLineItems(Session session)
    {
        if (session.Lines.Count == 0) return [];

        var hasAudio = !string.IsNullOrEmpty(AudioArchive.FindAudioFile(Model.Store.SessionFolder(session.Id)));
        var numbers = SpeakerLabels.Numbers(session);
        var names = SpeakerLabels.Names(session);
        var displayMode = Model.SpeakerDisplayFor(session);
        var localStart = session.StartedAt.ToLocalTime();
        var items = new List<DetailLineItem>(session.Lines.Count);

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
            var fixes = line.Fixes;
            var fixesKey = fixes is { Count: > 0 }
                ? string.Join("|", fixes.Select(f => $"{f.From}>{f.To}"))
                : "";

            items.Add(new DetailLineItem(
                line.Id,
                hasAudio ? TranscriptExport.Clock(line.T) : NotesPrompt.ClockAt(localStart, line.T),
                line.T,
                hasAudio,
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
                line.Dst,
                line.Starred == true));
        }

        return items;
    }

    private void SelectTab(DetailTab next, bool byUser)
    {
        if (byUser) tabChosenByUser = true;
        tab = next;
        ApplyTabVisuals();
    }

    private void ApplyTabVisuals()
    {
        var dp = Resources!.DisplayMetrics!.Density;
        foreach (var (view, which) in new[] { (tabNotes, DetailTab.Notes), (tabCleaned, DetailTab.Cleaned), (tabLines, DetailTab.Lines) })
        {
            if (view == null) continue;
            view.Background = tab == which ? LiveNotesViewBuilder.MakeRounded(AppColors.Surface(this), 8 * dp) : null;
            view.SetTextColor(new Color(tab == which ? ColorPrimary : ColorMuted));
        }
        if (notesScroll != null) notesScroll.Visibility = tab == DetailTab.Notes ? ViewStates.Visible : ViewStates.Gone;
        if (cleanedScroll != null) cleanedScroll.Visibility = tab == DetailTab.Cleaned ? ViewStates.Visible : ViewStates.Gone;
        if (linesPane != null) linesPane.Visibility = tab == DetailTab.Lines ? ViewStates.Visible : ViewStates.Gone;
        // The template picker and 生成纪要 belong to the notes; 整理稿 has its own button.
        if (notesToolsBar != null) notesToolsBar.Visibility = tab == DetailTab.Cleaned ? ViewStates.Gone : ViewStates.Visible;
        ApplyAudioBarVisibility();
    }

    // MARK: Search & Match Navigation

    private void RebuildSearchMatches(bool jumpToActive)
    {
        searchMatches.Clear();

        if (string.IsNullOrEmpty(searchQuery))
        {
            searchMatchIndex = -1;
            notesSearch?.SetActiveIndex(-1);
            linesAdapter?.SetSearch(null, -1, false, -1);
            if (searchBar != null) searchBar.Visibility = ViewStates.Gone;
            if (searchDivider != null) searchDivider.Visibility = ViewStates.Gone;
            return;
        }

        if (notesSearch != null)
        {
            for (var i = 0; i < notesSearch.Matches.Count; i++)
            {
                searchMatches.Add(new UnifiedSearchMatch(IsNotes: true, NotesIndex: i, LinePos: -1, InDst: false, OrdinalInView: 0));
            }
        }

        for (var linePos = 0; linePos < currentLineItems.Count; linePos++)
        {
            var item = currentLineItems[linePos];
            AddLineHits(linePos, item.Src, inDst: false);
            if (!string.IsNullOrEmpty(item.Dst))
                AddLineHits(linePos, item.Dst!, inDst: true);
        }

        void AddLineHits(int linePos, string text, bool inDst)
        {
            var pos = 0;
            var ordinal = 0;
            while ((pos = text.IndexOf(searchQuery, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                searchMatches.Add(new UnifiedSearchMatch(IsNotes: false, NotesIndex: -1, LinePos: linePos, InDst: inDst, OrdinalInView: ordinal++));
                pos += searchQuery.Length;
            }
        }

        if (searchBar != null) searchBar.Visibility = ViewStates.Visible;
        if (searchDivider != null) searchDivider.Visibility = ViewStates.Visible;
        if (searchQueryText != null) searchQueryText.Text = L.F("搜索：{0}", searchQuery);

        var hasHits = searchMatches.Count > 0;
        if (searchPrevBtn != null)
        {
            searchPrevBtn.Enabled = hasHits;
            searchPrevBtn.Alpha = hasHits ? 1f : 0.35f;
        }
        if (searchNextBtn != null)
        {
            searchNextBtn.Enabled = hasHits;
            searchNextBtn.Alpha = hasHits ? 1f : 0.35f;
        }

        if (!hasHits)
        {
            searchMatchIndex = -1;
            notesSearch?.SetActiveIndex(-1);
            linesAdapter?.SetSearch(searchQuery, -1, false, -1);
            if (searchCountText != null) searchCountText.Text = "0 / 0";
            return;
        }

        if (jumpToActive || searchMatchIndex < 0 || searchMatchIndex >= searchMatches.Count)
        {
            searchMatchIndex = 0;
        }

        if (!searchAutoSwitched && !tabChosenByUser)
        {
            searchAutoSwitched = true;
            SelectTab(searchMatches[searchMatchIndex].IsNotes ? DetailTab.Notes : DetailTab.Lines, byUser: false);
        }

        FocusCurrentSearchMatch(scrollToTarget: jumpToActive);
    }

    private void MoveSearch(int direction)
    {
        if (searchMatches.Count == 0) return;
        searchMatchIndex = (searchMatchIndex + direction + searchMatches.Count) % searchMatches.Count;
        FocusCurrentSearchMatch(scrollToTarget: true);
    }

    private void FocusCurrentSearchMatch(bool scrollToTarget)
    {
        if (searchMatchIndex < 0 || searchMatchIndex >= searchMatches.Count) return;
        var current = searchMatches[searchMatchIndex];

        if (searchCountText != null)
            searchCountText.Text = $"{searchMatchIndex + 1} / {searchMatches.Count}";

        if (current.IsNotes)
        {
            if (scrollToTarget && tab != DetailTab.Notes) SelectTab(DetailTab.Notes, byUser: false);
            var targetView = notesSearch?.SetActiveIndex(current.NotesIndex);
            linesAdapter?.SetSearch(searchQuery, -1, false, -1);
            if (scrollToTarget && targetView != null) ScrollNotesToView(targetView);
        }
        else
        {
            if (scrollToTarget && tab != DetailTab.Lines) SelectTab(DetailTab.Lines, byUser: false);
            notesSearch?.SetActiveIndex(-1);
            linesAdapter?.SetSearch(searchQuery, current.LinePos, current.InDst, current.OrdinalInView);
            if (scrollToTarget) ScrollLinesToPosition(current.LinePos);
        }
    }

    private void ScrollNotesToView(TextView target)
    {
        notesScroll?.Post(() =>
        {
            if (IsDestroyed || IsFinishing || notesScroll == null || notesContainer == null) return;
            try
            {
                var rect = new Rect(0, 0, target.Width, target.Height);
                notesContainer.OffsetDescendantRectToMyCoords(target, rect);
                var pad = (int)(28 * Resources!.DisplayMetrics!.Density);
                notesScroll.SmoothScrollTo(0, Math.Max(0, rect.Top - pad));
            }
            catch
            {
                // Ignore if view was detached during a concurrent store refresh.
            }
        });
    }

    private void ScrollLinesToPosition(int linePos)
    {
        if (linePos < 0 || linePos >= currentLineItems.Count) return;
        linesRecycler?.Post(() =>
        {
            if (IsDestroyed || IsFinishing || linesLayoutManager == null) return;
            var offset = (int)(24 * Resources!.DisplayMetrics!.Density);
            linesLayoutManager.ScrollToPositionWithOffset(linePos, offset);
        });
    }

    private void ClearSearch()
    {
        searchQuery = "";
        searchMatchIndex = -1;
        notesRenderKey = null;
        if (Model.Store.Snapshot(sessionId) is { } session)
        {
            RenderNotes(session);
            RebuildSearchMatches(jumpToActive: false);
        }
    }

    // MARK: Actions & Dialogs

    private void ShowRenameTitleDialog()
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;

        var dp = Resources!.DisplayMetrics!.Density;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(10 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(this)
        {
            Hint = L.T("会议标题"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var input = new TextInputEditText(inputLayout.Context!)
        {
            Text = session.DisplayTitle,
            InputType = InputTypes.ClassText,
        };
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("修改会议标题"))!
            .SetView(body)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var nextTitle = input.Text?.Trim() ?? "";
                if (nextTitle.Length > 0)
                    Model.Store.Rename(sessionId, nextTitle);
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void OnSpeakerPillClicked(DetailLineItem item)
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;
        var voices = SpeakerLabels.VoiceNumbers(session);
        var names = SpeakerLabels.Names(session);
        var mode = Model.SpeakerDisplayFor(session);
        var mergeChoices = SessionStore.SpeakerMergeChoices(session, mode);
        var mergeFrom = !item.IsMe && mergeChoices.Length > 1
            ? mergeChoices.FirstOrDefault(c => c.Voice == item.Voice)
            : null;
        var canUndoMerge = Model.Store.CanUndoVoiceMerge(sessionId);

        var options = new List<(string Label, string Speaker, int? Voice, int Action)>();
        const int ActAssign = 0;
        const int ActNew = 1;
        const int ActMerge = 2;
        const int ActUndoMerge = 3;

        var checkedIdx = -1;
        foreach (var (voiceId, number) in voices.OrderBy(kv => kv.Value))
        {
            var label = SpeakerLabels.Format(number, names.GetValueOrDefault(number), mode, num => L.F("发言人 {0}", num));
            if (!item.IsMe && item.Voice == voiceId) checkedIdx = options.Count;
            options.Add((label, "them", voiceId, ActAssign));
        }

        if (item.IsMe) checkedIdx = options.Count;
        options.Add((L.T("我"), "me", null, ActAssign));
        options.Add((L.T("＋ 设为新发言人…"), "them", null, ActNew));
        if (mergeFrom != null)
            options.Add((L.T("并入其他发言人…"), "them", null, ActMerge));
        if (canUndoMerge)
            options.Add((L.T("撤销合并发言人"), "them", null, ActUndoMerge));

        var labels = options.Select(o => o.Label).ToArray();
        activeDialog?.Dismiss();
        var builder = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("调整这句的发言人"))!
            .SetSingleChoiceItems(labels, checkedIdx, (s, e) =>
            {
                (s as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
                if (e.Which < 0 || e.Which >= options.Count) return;
                var picked = options[e.Which];
                if (picked.Action == ActNew)
                {
                    ShowNewSpeakerForLineDialog(item.Id);
                    return;
                }
                if (picked.Action == ActMerge && mergeFrom != null)
                {
                    activeDialog = SpeakerMergeDialog.Show(
                        this,
                        Model,
                        sessionId,
                        mergeFrom,
                        mergeChoices.Where(c => c.Voice != mergeFrom.Voice).ToList(),
                        Model.Store.LiveId == sessionId,
                        () => RefreshAll(allowSearchJump: false));
                    return;
                }
                if (picked.Action == ActUndoMerge)
                {
                    UndoVoiceMergeAndToast();
                    return;
                }
                if (Model.ReassignLineSpeaker(sessionId, item.Id, picked.Speaker, picked.Voice))
                {
                    ShowToast(L.T("已修正这句的发言人"));
                    RefreshAll(allowSearchJump: false);
                }
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!;

        if (item.Renamable && item.Voice is int curVoice && item.SpeakerNumber is int curNumber)
        {
            builder.SetNeutralButton(L.T("重命名整组发言人"), (_, _) => ShowRenameSpeakerDialog(curVoice, curNumber));
        }

        activeDialog = builder.Show();
    }

    private void UndoVoiceMergeAndToast()
    {
        if (Model.UndoVoiceMerge(sessionId))
        {
            ShowToast(L.T("已撤销合并发言人"));
            RefreshAll(allowSearchJump: false);
        }
        else
        {
            ShowToast(L.T("合并之后有其他改动，无法撤销。"));
        }
    }

    private void ShowNewSpeakerForLineDialog(string lineId)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(this)
        {
            Hint = L.T("例如：张三、Daniel"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var input = new TextInputEditText(inputLayout.Context!)
        {
            InputType = InputTypes.ClassText | InputTypes.TextVariationPersonName,
        };
        input.SetSingleLine(true);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        var helper = new TextView(this)
        {
            Text = L.T("输入新发言人的名字，这句会归到 TA 名下。"),
            TextSize = 12f,
        };
        helper.SetTextColor(new Color(ColorMuted));
        var hp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        hp.SetMargins((int)(2 * dp), (int)(8 * dp), (int)(2 * dp), 0);
        helper.LayoutParameters = hp;
        body.AddView(helper);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("新建发言人"))!
            .SetView(body)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var name = input.Text?.Trim() ?? "";
                if (name.Length == 0) return;
                if (Model.ReassignLineSpeaker(sessionId, lineId, "them", null, name))
                {
                    ShowToast(L.T("已修正这句的发言人"));
                    RefreshAll(allowSearchJump: false);
                }
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void ShowRenameSpeakerDialog(int voice, int number, bool reopenManager = false)
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;

        var names = SpeakerLabels.Names(session);
        var currentName = names.GetValueOrDefault(number, "");
        var isAiGuess = session.VoiceNames?.ContainsKey(voice.ToString()) != true
            && session.VoiceGuesses?.TryGetValue(voice.ToString(), out var guess) == true
            ? guess
            : null;

        var dp = Resources!.DisplayMetrics!.Density;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(this)
        {
            Hint = L.T("例如：张三、Daniel"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var input = new TextInputEditText(inputLayout.Context!)
        {
            Text = currentName,
            InputType = InputTypes.ClassText | InputTypes.TextVariationPersonName,
        };
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        if (isAiGuess != null)
        {
            var guessNote = new TextView(this)
            {
                Text = L.F("AI 根据「{0}」猜的名字，可以改", isAiGuess.Evidence),
                TextSize = 12f,
            };
            guessNote.SetTextColor(new Color(ColorPrimary));
            guessNote.SetLineSpacing(0f, 1.25f);
            guessNote.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            };
            body.AddView(guessNote);
        }

        var helper = new TextView(this)
        {
            Text = L.T("这场会议里这个人说的话都会显示这个名字，纪要里也会用它。")
                + " " + L.T("输入与已有发言人相同的名字会自动合并。"),
            TextSize = 12.5f,
        };
        helper.SetTextColor(new Color(ColorMuted));
        helper.SetLineSpacing(0f, 1.3f);
        helper.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };
        body.AddView(helper);

        var canEnroll = Model.CanEnrollVoice(sessionId, voice);
        var rememberCheck = new CheckBox(this)
        {
            Text = L.T("记住 TA 的声音（下次开会自动识别）"),
            Checked = canEnroll && !string.IsNullOrEmpty(currentName) && Model.Voices.HasName(currentName),
            Enabled = canEnroll,
            TextSize = 13f,
            Alpha = canEnroll ? 1f : 0.55f,
        };
        rememberCheck.SetTextColor(new Color(AppColors.Ink(this)));
        rememberCheck.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };
        body.AddView(rememberCheck);

        if (!canEnroll)
        {
            var enrollHint = new TextView(this)
            {
                Text = L.T("历史会议未保存声纹特征，新版录制的会议可一键记住声纹"),
                TextSize = 11.5f,
            };
            enrollHint.SetTextColor(new Color(AppColors.Faint(this)));
            enrollHint.SetLineSpacing(0f, 1.25f);
            enrollHint.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(2 * dp),
            };
            body.AddView(enrollHint);
        }

        activeDialog?.Dismiss();
        var builder = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.F("给「发言人 {0}」起个名字", number))!
            .SetView(body)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var name = input.Text?.Trim() ?? "";
                Model.RenameVoice(sessionId, voice, name);
                if (canEnroll && rememberCheck.Checked && name.Length > 0 && Model.EnrollVoice(sessionId, voice, name))
                    ShowToast(L.F("已记住「{0}」的声纹", name));
                if (reopenManager) ShowSpeakersManagerDialog();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) =>
            {
                if (reopenManager) ShowSpeakersManagerDialog();
            });

        if (!string.IsNullOrEmpty(currentName))
        {
            builder.SetNeutralButton(L.F("恢复为发言人 {0}", number), (_, _) =>
            {
                Model.RenameVoice(sessionId, voice, "");
                if (reopenManager) ShowSpeakersManagerDialog();
            });
        }

        activeDialog = builder.Show();
    }

    private void ShowTemplatePicker()
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;

        var templates = Model.Templates;
        if (templates.Count == 0) return;

        var labels = templates.Select(t =>
        {
            var label = t.BuiltIn ? L.T(t.Name) : t.Name;
            return t.Id == Model.Settings.DefaultTemplateId ? L.F("{0}（默认）", label) : label;
        }).ToArray();

        var currentId = Model.TemplateFor(session).Id;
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
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("选择纪要模板"))!
            .SetSingleChoiceItems(labels, checkedIdx, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < templates.Count)
                {
                    var chosen = templates[args.Which];
                    if (chosen.Id != currentId)
                    {
                        var overrideId = chosen.Id == Model.Settings.DefaultTemplateId ? null : chosen.Id;
                        Model.Store.SetTemplate(sessionId, overrideId);

                        if (sessionId == Model.LiveSessionId)
                        {
                            ShowToast(L.T("下一次更新起按新模板整理"));
                            Model.Notes.UpdateNow();
                        }
                        else if (Model.Ai.Usable && session.Lines.Count > 0)
                        {
                            waitingNotesResult = true;
                            Model.Notes.Generate(sessionId);
                            SelectTab(DetailTab.Notes, byUser: true);
                        }
                        else if (!Model.Ai.Usable && session.Lines.Count > 0)
                        {
                            ShowToast(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"));
                        }
                    }
                }
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void OnGenerateNotesClicked()
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;

        if (session.Id == Model.LiveSessionId)
        {
            ShowToast(L.T("会议结束后才能重新整理纪要"));
            return;
        }
        if (session.Lines.Count == 0)
        {
            ShowToast(L.T("这场会议还没有对话内容"));
            return;
        }
        if (!Model.Ai.HasKey)
        {
            ShowToast(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"));
            return;
        }

        waitingNotesResult = true;
        Model.Notes.Generate(sessionId);
        SelectTab(DetailTab.Notes, byUser: true);
        RenderNotesToolsAndProgress(session);
        notesRenderKey = null;
        RenderNotes(session);
    }

    private void ShowExportMenu()
    {
        if (exportBtn == null || isExporting) return;
        activePopup?.Dismiss();
        var menu = new PopupMenu(this, exportBtn);
        menu.Menu.Add(0, 1, 0, L.T("Word 文档 (.docx)"));
        menu.Menu.Add(0, 2, 1, L.T("Markdown (.md)"));
        menu.Menu.Add(0, 11, 2, L.T("HTML（不含图片）"));
        menu.Menu.Add(0, 12, 3, L.T("HTML（含图片）"));
        menu.Menu.Add(0, 3, 4, L.T("纯文本 (.txt)"));
        menu.Menu.Add(0, 5, 5, L.T("双语字幕 (.srt)"));
        menu.Menu.Add(0, 6, 6, L.T("原文字幕 (.srt)"));
        menu.Menu.Add(0, 7, 7, L.T("双语字幕 (.vtt)"));
        menu.Menu.Add(0, 4, 8, L.T("会话包 (.zip)"));
        // As on the desktop: a finished meeting with a local recording can save a copy of it.
        var recording = sessionId == (Model.Store.LiveId ?? Model.LiveSessionId)
            ? null
            : AudioArchive.FindAudioFile(Model.Store.SessionFolder(sessionId));
        if (CleanedOf(sessionId) is { Paragraphs.Count: > 0 })
        {
            menu.Menu.Add(0, 9, 9, L.T("整理稿（Markdown）"));
            menu.Menu.Add(0, 10, 10, L.T("整理稿（纯文本）"));
        }
        if (recording != null) menu.Menu.Add(1, 8, 11, L.T("另存录音…"));
        menu.MenuItemClick += (_, args) =>
        {
            if (args.Item?.ItemId == 8 && recording != null)
            {
                SaveRecordingCopy(recording);
                return;
            }
            var format = args.Item?.ItemId switch
            {
                1 => ExportFormat.Docx,
                2 => ExportFormat.Markdown,
                3 => ExportFormat.Text,
                11 => ExportFormat.Html,
                12 => ExportFormat.HtmlImages,
                4 => ExportFormat.Zip,
                5 => ExportFormat.SrtBilingual,
                6 => ExportFormat.SrtSource,
                7 => ExportFormat.VttBilingual,
                9 => ExportFormat.CleanedMarkdown,
                10 => ExportFormat.CleanedText,
                _ => ExportFormat.None,
            };
            if (format != ExportFormat.None)
                _ = ExportAndShareAsync(format);
        };
        activePopup = menu;
        menu.Show();
    }

    /// Saves a copy of the meeting's local recording wherever the user picks (system save picker).
    private void SaveRecordingCopy(string source)
    {
        if (recordingSave == null || recordingSave.Busy) return;
        if (Model.Store.Snapshot(sessionId) is not { } session || !File.Exists(source))
        {
            ShowToast(L.T("本地录音已不存在。"));
            return;
        }
        recordingSave.Save([source], session.StartedAt, session.DisplayTitle, beforeDelete: false, _ => { });
    }

    private async Task ExportAndShareAsync(ExportFormat format)
    {
        if (isExporting) return;
        var snapshot = Model.Store.Snapshot(sessionId);
        if (snapshot == null)
        {
            ShowToast(L.T("会议不存在或已被删除"));
            return;
        }

        snapshot.Cleaned ??= CleanedOf(sessionId);
        if ((format == ExportFormat.Docx && !WordExport.CanExport(snapshot)) ||
            (format is ExportFormat.Markdown or ExportFormat.Html or ExportFormat.HtmlImages or ExportFormat.Text && !TranscriptExport.CanExportMarkdown(snapshot)))
        {
            ShowToast(L.T("这场会议还没有对话内容"));
            return;
        }
        isExporting = true;
        if (exportBtn != null) exportBtn.Enabled = false;

        try
        {
            var defaultDisplay = Model.Settings.SpeakerDisplay;
            var (ext, mimeType, bytes) = await Task.Run(() => format switch
            {
                ExportFormat.Docx => ("docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", WordExport.Create(snapshot, defaultDisplay)),
                ExportFormat.Markdown => ("md", "text/markdown", Encoding.UTF8.GetBytes(TranscriptExport.Markdown(snapshot, defaultDisplay))),
                ExportFormat.Html => ("html", "text/html", HtmlExport.Create(snapshot, defaultDisplay)),
                ExportFormat.HtmlImages => ("html", "text/html", HtmlExport.Create(snapshot, defaultDisplay, Model.Store.SessionFolder(snapshot.Id))),
                ExportFormat.Text => ("txt", "text/plain", Encoding.UTF8.GetBytes(TranscriptExport.Markdown(snapshot, defaultDisplay))),
                ExportFormat.SrtBilingual => ("srt", "application/x-subrip", Encoding.UTF8.GetBytes(TranscriptExport.Srt(snapshot, TranscriptExport.SubtitleTrack.Bilingual, false, defaultDisplay))),
                ExportFormat.SrtSource => ("srt", "application/x-subrip", Encoding.UTF8.GetBytes(TranscriptExport.Srt(snapshot, TranscriptExport.SubtitleTrack.SourceOnly, false, defaultDisplay))),
                ExportFormat.VttBilingual => ("vtt", "text/vtt", Encoding.UTF8.GetBytes(TranscriptExport.Vtt(snapshot, TranscriptExport.SubtitleTrack.Bilingual, false, defaultDisplay))),
                ExportFormat.Zip => ("zip", "application/zip", SessionPackage.ExportZip(snapshot)),
                ExportFormat.CleanedMarkdown => ("md", "text/markdown", Encoding.UTF8.GetBytes(TranscriptExport.Cleaned(snapshot, defaultDisplay, markdown: true))),
                ExportFormat.CleanedText => ("txt", "text/plain", Encoding.UTF8.GetBytes(TranscriptExport.Cleaned(snapshot, defaultDisplay, markdown: false))),
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            });

            if (IsDestroyed || IsFinishing) return;

            try
            {
                var suffix = format is ExportFormat.CleanedMarkdown or ExportFormat.CleanedText ? L.T("整理稿") : null;
                AndroidExportHelper.ShareMeeting(this, snapshot, "." + ext, bytes, mimeType, suffix);
            }
            catch (ActivityNotFoundException)
            {
                ShowToast(L.T("打开分享面板失败"));
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"export: failed {ex.GetType().Name}");
            if (!IsDestroyed && !IsFinishing) ShowToast(L.T("导出失败"));
        }
        finally
        {
            isExporting = false;
            if (!IsDestroyed && !IsFinishing && exportBtn != null)
                exportBtn.Enabled = true;
        }
    }

    private void OnGlossaryLineClicked(string summary)
    {
        if (!string.IsNullOrEmpty(summary))
            ShowToast(summary);
    }

    private void OnLineLongClicked(DetailLineItem item)
    {
        var actions = new List<(string Label, Action Run)>
        {
            (L.T("编辑此句…"), () => ShowEditLineDialog(item)),
            (L.T("复制原文"), () => CopyToClipboard(item.Src)),
        };
        if (!string.IsNullOrEmpty(item.Dst))
            actions.Add((L.T("复制译文"), () => CopyToClipboard(item.Dst!)));
        actions.Add((L.T("改正并加入词库"), () => ShowCorrectTermDialog(item)));
        actions.Add((L.T("删除此句"), () => ConfirmDeleteLine(item)));

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetItems(actions.Select(a => a.Label).ToArray(), (_, args) =>
            {
                if (args.Which >= 0 && args.Which < actions.Count)
                    actions[args.Which].Run();
            })!
            .Show();
    }

    private void OnResumeMeetingClicked()
    {
        if (!IsAlive() || Model.IsListening || string.IsNullOrEmpty(sessionId)) return;
        _ = Model.ResumeMeeting(this, sessionId);
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.ClearTop | ActivityFlags.SingleTop);
        StartActivity(intent);
        Finish();
    }

    private void ShowInsertLinesDialog()
    {
        if (!IsAlive()) return;
        var session = Model.Store.Snapshot(sessionId);
        if (session == null || session.Id == (Model.Store.LiveId ?? Model.LiveSessionId)) return;

        var dp = Resources!.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var fallbackSeconds = session.Lines.Count > 0
            ? Math.Round((session.Lines[^1].End ?? session.Lines[^1].T) + 1.0, 0)
            : 0;

        var scroll = new ScrollView(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding(Dp(20), Dp(12), Dp(20), Dp(4));
        scroll.AddView(body);

        var hint = new TextView(this)
        {
            Text = L.T("可手工补录中断期间遗漏的发言，支持按「发言人: 内容」每行一句批量插入，随后可重新生成 AI 纪要。"),
            TextSize = 12f,
        };
        hint.SetTextColor(new Color(ColorMuted));
        body.AddView(hint);

        var timeLabel = new TextView(this) { Text = L.T("插入时间点"), TextSize = 12f };
        timeLabel.SetTextColor(new Color(ColorMuted));
        timeLabel.SetTypeface(null, TypefaceStyle.Bold);
        timeLabel.SetPadding(0, Dp(10), 0, Dp(4));
        body.AddView(timeLabel);

        var timeInput = new EditText(this)
        {
            Text = TranscriptExport.Clock(fallbackSeconds),
            Hint = "05:20",
            TextSize = 14f,
        };
        timeInput.SetSingleLine(true);
        body.AddView(timeInput);

        var spLabel = new TextView(this) { Text = L.T("默认发言人"), TextSize = 12f };
        spLabel.SetTextColor(new Color(ColorMuted));
        spLabel.SetTypeface(null, TypefaceStyle.Bold);
        spLabel.SetPadding(0, Dp(8), 0, Dp(4));
        body.AddView(spLabel);

        var speakerOptions = new List<(string Speaker, int? Voice, string Label)>
        {
            ("them", null, L.T("发言人（默认）")),
            ("me", null, L.T("我")),
        };
        var mode = Model.SpeakerDisplayFor(session);
        var names = SpeakerLabels.Names(session);
        foreach (var (voice, num) in SpeakerLabels.VoiceNumbers(session).OrderBy(kv => kv.Value))
        {
            var label = SpeakerLabels.Format(num, names.GetValueOrDefault(num), mode, n => L.F("发言人 {0}", n));
            speakerOptions.Add(("them", voice, label));
        }
        var spSpinner = new Spinner(this, SpinnerMode.Dropdown);
        var spAdapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, speakerOptions.Select(o => o.Label).ToList());
        spAdapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spSpinner.Adapter = spAdapter;
        body.AddView(spSpinner);

        var templateCheck = new CheckBox(this)
        {
            Text = L.T("自动识别每行「发言人: 内容」及行首时间"),
            Checked = true,
            TextSize = 12.5f,
        };
        templateCheck.SetTextColor(new Color(AppColors.Ink(this)));
        body.AddView(templateCheck);

        var contentLabel = new TextView(this) { Text = L.T("补录文本"), TextSize = 12f };
        contentLabel.SetTextColor(new Color(ColorMuted));
        contentLabel.SetTypeface(null, TypefaceStyle.Bold);
        contentLabel.SetPadding(0, Dp(6), 0, Dp(4));
        body.AddView(contentLabel);

        var contentInput = new EditText(this)
        {
            Hint = L.T("例如：\n张三: 刚才断电期间确定下周三发布\n李四: 我这边负责联调测试"),
            TextSize = 14f,
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine,
        };
        contentInput.SetMinLines(5);
        contentInput.SetMaxLines(10);
        contentInput.Gravity = GravityFlags.Top | GravityFlags.Start;
        body.AddView(contentInput);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("补录逐字稿内容"))!
            .SetView(scroll)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("插入逐字稿"), (_, _) =>
            {
                var idx = spSpinner.SelectedItemPosition;
                var picked = idx >= 0 && idx < speakerOptions.Count ? speakerOptions[idx] : ("them", (int?)null, "");
                var startT = TranscriptInsert.ParseTimestamp(timeInput.Text, fallbackSeconds);
                var entries = TranscriptInsert.Parse(
                    contentInput.Text,
                    startT,
                    defaultSpeaker: picked.Item1,
                    defaultVoice: picked.Item2,
                    parseSpeakerPrefix: templateCheck.Checked);
                if (entries.Count == 0)
                {
                    ShowToast(L.T("请输入要补录的内容"));
                    return;
                }
                var added = Model.Store.InsertLines(sessionId, entries);
                if (added > 0)
                {
                    RefreshAll(allowSearchJump: false);
                    ShowToast(L.F("已补录 {0} 句内容，可点击「生成纪要」更新纪要", added));
                }
            })!
            .Create();
        activeDialog.Show();
    }

    private void ShowEditLineDialog(DetailLineItem item)
    {
        if (!IsAlive()) return;
        var dp = Resources!.DisplayMetrics!.Density;

        var scroll = new ScrollView(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));
        scroll.AddView(body);

        var meta = string.IsNullOrWhiteSpace(item.Who)
            ? item.Time
            : string.IsNullOrWhiteSpace(item.Time)
                ? item.Who
                : $"{item.Who} · {item.Time}";
        if (!string.IsNullOrWhiteSpace(meta))
        {
            var metaLabel = new TextView(this)
            {
                Text = meta,
                TextSize = 12.5f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = (int)(10 * dp),
                },
            };
            metaLabel.SetTextColor(new Color(ColorMuted));
            body.AddView(metaLabel);
        }

        var srcLabel = new TextView(this)
        {
            Text = L.T("原文"),
            TextSize = 12f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = (int)(4 * dp),
            },
        };
        srcLabel.SetTypeface(null, TypefaceStyle.Bold);
        srcLabel.SetTextColor(new Color(ColorMuted));
        body.AddView(srcLabel);

        var srcInput = new EditText(this)
        {
            Text = item.Src,
            Hint = L.T("输入原文内容"),
            TextSize = 14f,
            Gravity = GravityFlags.Top | GravityFlags.Start,
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        srcInput.SetSingleLine(false);
        srcInput.SetMinLines(3);
        srcInput.SetMaxLines(7);
        srcInput.SetTextColor(new Color(AppColors.Ink(this)));
        srcInput.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
        srcInput.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
        body.AddView(srcInput);

        EditText? dstInput = null;
        if (!string.IsNullOrEmpty(item.Dst))
        {
            var dstLabel = new TextView(this)
            {
                Text = L.T("译文"),
                TextSize = 12f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(12 * dp),
                    BottomMargin = (int)(4 * dp),
                },
            };
            dstLabel.SetTypeface(null, TypefaceStyle.Bold);
            dstLabel.SetTextColor(new Color(ColorMuted));
            body.AddView(dstLabel);

            dstInput = new EditText(this)
            {
                Text = item.Dst,
                Hint = L.T("留空可清除译文"),
                TextSize = 13.5f,
                Gravity = GravityFlags.Top | GravityFlags.Start,
                InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
            };
            dstInput.SetSingleLine(false);
            dstInput.SetMinLines(2);
            dstInput.SetMaxLines(6);
            dstInput.SetTextColor(new Color(AppColors.Ink(this)));
            dstInput.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
            dstInput.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
            body.AddView(dstInput);
        }

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("编辑逐字稿"))!
            .SetView(scroll)!
            .SetPositiveButton(L.T("保存"), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetNeutralButton(L.T("删除此句"), (_, _) => ConfirmDeleteLine(item))!
            .Show()!;
        activeDialog = dialog;

        // Override the positive button click after Show() so blank original text keeps the dialog open.
        var saveBtn = dialog.GetButton((int)DialogButtonType.Positive);
        if (saveBtn != null)
        {
            saveBtn.Click += (_, _) =>
            {
                var cleanSrc = srcInput.Text?.Trim() ?? "";
                if (cleanSrc.Length == 0)
                {
                    ShowToast(L.T("原文不能为空"));
                    srcInput.RequestFocus();
                    return;
                }
                var cleanDst = dstInput != null ? (dstInput.Text?.Trim() ?? "") : null;
                var changed = Model.UpdateLineText(sessionId, item.Id, cleanSrc, cleanDst);
                dialog.Dismiss();
                if (changed)
                {
                    ShowToast(L.T("已保存修改"));
                    RefreshAll(allowSearchJump: false);
                }
            };
        }

        dialog.GetButton((int)DialogButtonType.Neutral)?.SetTextColor(Color.Rgb(0xE5, 0x48, 0x4D));
    }

    private void ConfirmDeleteLine(DetailLineItem item)
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("删除此句？"))!
            .SetMessage(L.T("这句逐字稿将从本场会议中删除，删除后无法恢复。"))!
            .SetPositiveButton(L.T("删除"), (_, _) =>
            {
                if (Model.DeleteLine(sessionId, item.Id))
                {
                    ShowToast(L.T("已删除该句"));
                    RefreshAll(allowSearchJump: false);
                }
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;
        activeDialog = dialog;
        dialog.GetButton((int)DialogButtonType.Positive)?.SetTextColor(Color.Rgb(0xE5, 0x48, 0x4D));
    }

    private void CopyToClipboard(string text)
    {
        var clipboard = GetSystemService(ClipboardService) as ClipboardManager;
        if (clipboard != null)
        {
            clipboard.PrimaryClip = ClipData.NewPlainText("HuiYi", text);
            ShowToast(L.T("已复制"));
        }
    }

    private void ShowCorrectTermDialog(DetailLineItem item)
    {
        if (Model.Store.Snapshot(sessionId) is not { } session) return;

        var dp = Resources!.DisplayMetrics!.Density;
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));

        var quote = new TextView(this)
        {
            Text = L.F("原文：{0}", item.Src),
            TextSize = 12.5f,
        };
        quote.SetTextColor(new Color(ColorMuted));
        quote.SetLineSpacing(0f, 1.3f);
        quote.SetTextIsSelectable(true);
        quote.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 8 * dp);
        quote.SetPadding((int)(10 * dp), (int)(8 * dp), (int)(10 * dp), (int)(8 * dp));
        quote.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(12 * dp),
        };
        body.AddView(quote);

        var heardLayout = new TextInputLayout(this)
        {
            Hint = L.T("误识别词"),
            HelperText = L.T("输入这句里认错的词"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        heardLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var heardInput = new TextInputEditText(heardLayout.Context!)
        {
            InputType = InputTypes.ClassText,
        };
        heardInput.SetSingleLine(true);
        heardLayout.AddView(heardInput);
        body.AddView(heardLayout);

        var rightLayout = new TextInputLayout(this)
        {
            Hint = L.T("正确写法"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        rightLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);
        rightLayout.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };

        var rightInput = new TextInputEditText(rightLayout.Context!)
        {
            InputType = InputTypes.ClassText,
        };
        rightInput.SetSingleLine(true);
        rightLayout.AddView(rightInput);
        body.AddView(rightLayout);

        var replaceCheck = new MaterialCheckBox(this)
        {
            Text = L.F("同时改正这场会议里的 {0} 处「{1}」", 0, ""),
            Checked = false,
            Enabled = false,
            Visibility = ViewStates.Gone,
        };
        replaceCheck.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };
        body.AddView(replaceCheck);

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("改正并加入词库"))!
            .SetView(body)!
            .SetPositiveButton(L.T("加入词库"), (_, _) =>
            {
                var heard = heardInput.Text?.Trim() ?? "";
                var right = rightInput.Text?.Trim() ?? "";
                if (right.Length == 0) return;

                if (!Model.Store.TryGroupOf(sessionId, out var project) || Model.Store.Get(sessionId) is not { } current)
                {
                    ShowToast(L.T("会议已不存在。"));
                    return;
                }
                var replaceEverywhere = replaceCheck.Checked && heard.Length > 0 && heard != right;
                var context = new GlossaryContext(Model.TemplateFor(current).Id, project);
                var noteTerm = new NoteTerm { Name = right, Heard = heard.Length == 0 || right == heard ? [] : [heard] };
                var resolved = Model.GlossaryReview.Resolve(
                    sessionId,
                    noteTerm,
                    context,
                    Model.Glossary,
                    respectIgnored: false,
                    useAssociation: false);
                if (resolved == null) return;
                if (resolved is { Status: TermReviewStatus.Known, TargetTerm: { } known })
                {
                    if (replaceEverywhere)
                    {
                        var changed = Model.CorrectMeeting(sessionId, heard, known.Text);
                        if (changed > 0) ShowToast(L.F("已加入词库，这场会议改正了 {0} 处", changed));
                        RefreshAll(allowSearchJump: false);
                    }
                    return;
                }
                OpenTermReview(sessionId, [resolved with { Manual = true }], (saved, lastText) =>
                {
                    if (saved > 0 && replaceEverywhere && !string.IsNullOrEmpty(lastText))
                    {
                        var changed = Model.CorrectMeeting(sessionId, heard, lastText);
                        if (changed > 0) ShowToast(L.F("已加入词库，这场会议改正了 {0} 处", changed));
                    }
                });
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;

        activeDialog = dialog;
        var saveButton = dialog.GetButton((int)DialogButtonType.Positive);
        if (saveButton != null) saveButton.Enabled = false;

        void UpdateDialogState()
        {
            var heard = heardInput.Text?.Trim() ?? "";
            var right = rightInput.Text?.Trim() ?? "";
            if (saveButton != null) saveButton.Enabled = right.Length > 0;

            if (heard.Length == 0 || heard == right)
            {
                replaceCheck.Visibility = ViewStates.Gone;
                replaceCheck.Checked = false;
                replaceCheck.Enabled = false;
                return;
            }

            var latest = Model.Store.Snapshot(sessionId) ?? session;
            var count = latest.Lines.Sum(l => Glossary.CountOf(l.Src, heard));
            replaceCheck.Visibility = ViewStates.Visible;
            replaceCheck.Text = L.F("同时改正这场会议里的 {0} 处「{1}」", count, heard);
            replaceCheck.Enabled = count > 0;
            replaceCheck.Checked = count > 0;
        }

        heardInput.TextChanged += (_, _) => UpdateDialogState();
        rightInput.TextChanged += (_, _) => UpdateDialogState();
    }

    private void ShowToast(string message)
    {
        if (IsDestroyed || IsFinishing || string.IsNullOrWhiteSpace(message)) return;
        Toast.MakeText(this, message, ToastLength.Short)?.Show();
    }

    // MARK: Inner Types

    private enum ExportFormat
    {
        None,
        Docx,
        Html,
        HtmlImages,
        Markdown,
        Text,
        Zip,
        SrtBilingual,
        SrtSource,
        VttBilingual,
        CleanedMarkdown,
        CleanedText,
    }

    private sealed record UnifiedSearchMatch(bool IsNotes, int NotesIndex, int LinePos, bool InDst, int OrdinalInView);

    private sealed record DetailLineItem(
        string Id,
        string Time,
        double Seconds,
        bool CanReplay,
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
        public bool Equals(DetailLineItem? other)
        {
            if (other is null) return false;
            return Id == other.Id
                && Time == other.Time
                && Math.Abs(Seconds - other.Seconds) < 0.01
                && CanReplay == other.CanReplay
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

        public override int GetHashCode() => HashCode.Combine(Id, Time, CanReplay, Who, SpeakerColor, Src, Dst, Starred);
    }

    private sealed class DetailLineAdapter(
        Action<DetailLineItem> onSpeakerClick,
        Action<string> onGlossaryClick,
        Action<DetailLineItem> onLongClick,
        Action<DetailLineItem> onStarClick,
        Action<DetailLineItem> onPlayClick,
        Action<DetailLineItem> onEditClick) : RecyclerView.Adapter
    {
        private List<DetailLineItem> items = [];
        private float textScale = 1f;
        private string? searchQuery;
        private int activeLinePos = -1;
        private bool activeInDst;
        private int activeOrdinal = -1;

        public override int ItemCount => items.Count;

        public void SetTextScale(float scale)
        {
            var clamped = (float)AppSettings.ClampReadingScale(scale);
            if (Math.Abs(textScale - clamped) < 0.001f) return;
            textScale = clamped;
            if (items.Count > 0) NotifyItemRangeChanged(0, items.Count);
        }

        public void Submit(List<DetailLineItem> next)
        {
            var diff = DiffUtil.CalculateDiff(new LineDiffCallback(items, next));
            items = next;
            diff.DispatchUpdatesTo(this);
        }

        public void SetSearch(string? query, int linePos, bool inDst, int ordinal)
        {
            var queryChanged = !string.Equals(searchQuery, query, StringComparison.Ordinal);
            var oldPos = activeLinePos;
            searchQuery = string.IsNullOrEmpty(query) ? null : query;
            activeLinePos = linePos;
            activeInDst = inDst;
            activeOrdinal = ordinal;

            if (queryChanged)
            {
                if (items.Count > 0) NotifyItemRangeChanged(0, items.Count);
                return;
            }

            if (oldPos >= 0 && oldPos < items.Count && oldPos != activeLinePos)
                NotifyItemChanged(oldPos);
            if (activeLinePos >= 0 && activeLinePos < items.Count)
                NotifyItemChanged(activeLinePos);
        }

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            var view = LayoutInflater.From(parent.Context)!.Inflate(Resource.Layout.item_detail_line, parent, false)!;
            return new LineViewHolder(
                view,
                pos => { if (pos >= 0 && pos < items.Count) onSpeakerClick(items[pos]); },
                onGlossaryClick,
                pos => { if (pos >= 0 && pos < items.Count) onLongClick(items[pos]); },
                pos => { if (pos >= 0 && pos < items.Count) onStarClick(items[pos]); },
                pos => { if (pos >= 0 && pos < items.Count) onPlayClick(items[pos]); },
                pos => { if (pos >= 0 && pos < items.Count) onEditClick(items[pos]); });
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            if (holder is LineViewHolder vh && position >= 0 && position < items.Count)
            {
                var isActiveLine = position == activeLinePos;
                vh.Bind(
                    items[position],
                    textScale,
                    searchQuery,
                    isActiveLine && !activeInDst ? activeOrdinal : -1,
                    isActiveLine && activeInDst ? activeOrdinal : -1);
            }
        }

        private sealed class LineViewHolder : RecyclerView.ViewHolder
        {
            private readonly View accentBar;
            private readonly LinearLayout speakerPill;
            private readonly TextView speakerText;
            private readonly TextView speakerEditMark;
            private readonly TextView timeText;
            private readonly TextView playBtn;
            private readonly TextView editBtn;
            private readonly TextView starBtn;
            private readonly GlossaryTextView srcText;
            private readonly TextView dstText;

            public LineViewHolder(
                View itemView,
                Action<int> onSpeakerPosClick,
                Action<string> onGlossaryClick,
                Action<int> onLongPosClick,
                Action<int> onStarPosClick,
                Action<int> onPlayPosClick,
                Action<int> onEditPosClick)
                : base(itemView)
            {
                accentBar = itemView.FindViewById<View>(Resource.Id.detailLineAccentBar)!;
                speakerPill = itemView.FindViewById<LinearLayout>(Resource.Id.detailLineSpeakerPill)!;
                speakerText = itemView.FindViewById<TextView>(Resource.Id.detailLineSpeakerText)!;
                speakerEditMark = itemView.FindViewById<TextView>(Resource.Id.detailLineSpeakerEditMark)!;
                timeText = itemView.FindViewById<TextView>(Resource.Id.detailLineTimeText)!;
                playBtn = itemView.FindViewById<TextView>(Resource.Id.detailLinePlayBtn)!;
                editBtn = itemView.FindViewById<TextView>(Resource.Id.detailLineEditBtn)!;
                starBtn = itemView.FindViewById<TextView>(Resource.Id.detailLineStarBtn)!;
                srcText = itemView.FindViewById<GlossaryTextView>(Resource.Id.detailLineSrcText)!;
                dstText = itemView.FindViewById<TextView>(Resource.Id.detailLineDstText)!;

                speakerPill.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onSpeakerPosClick(pos);
                };

                playBtn.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onPlayPosClick(pos);
                };

                editBtn.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onEditPosClick(pos);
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

                void TriggerLongClick()
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onLongPosClick(pos);
                }

                itemView.LongClick += (_, e) => { TriggerLongClick(); e.Handled = true; };
                srcText.LongClick += (_, e) => { TriggerLongClick(); e.Handled = true; };
                dstText.LongClick += (_, e) => { TriggerLongClick(); e.Handled = true; };
            }

            public void Bind(DetailLineItem item, float scale, string? query, int activeSrcOrdinal, int activeDstOrdinal)
            {
                var dp = ItemView.Resources!.DisplayMetrics!.Density;
                var metaScale = ReadingScaleDialog.MetaScale(scale);
                var speakerColor = new Color(item.SpeakerColor);

                accentBar.Background = LiveNotesViewBuilder.MakeRounded(item.SpeakerColor, 2 * dp);

                var pillWash = Color.Argb(0x1E, speakerColor.R, speakerColor.G, speakerColor.B);
                speakerPill.Background = LiveNotesViewBuilder.MakeRounded(pillWash, 9 * dp);
                speakerPill.Clickable = true;
                speakerPill.Focusable = true;

                speakerText.Text = item.Who;
                speakerText.SetTextColor(speakerColor);
                speakerText.SetTextSize(ComplexUnitType.Sp, 12f * metaScale);

                speakerEditMark.Text = "▾";
                speakerEditMark.Visibility = ViewStates.Visible;
                speakerEditMark.SetTextColor(speakerColor);
                speakerEditMark.SetTextSize(ComplexUnitType.Sp, 10.5f * metaScale);

                timeText.Text = item.Time;
                timeText.SetTextSize(ComplexUnitType.Sp, 11.5f * metaScale);
                playBtn.Visibility = item.CanReplay ? ViewStates.Visible : ViewStates.Gone;
                playBtn.ContentDescription = L.T("点击从此句原声回听");
                editBtn.ContentDescription = L.T("编辑逐字稿");
                starBtn.Text = item.Starred ? "★" : "☆";
                starBtn.SetTextColor(new Color(item.Starred ? AppColors.Warn() : AppColors.Faint()));

                srcText.SetTranscriptText(item.Src, item.Fixes, query, activeSrcOrdinal);
                srcText.SetTextSize(ComplexUnitType.Sp, 15f * scale);
                var hasFixes = !string.IsNullOrEmpty(srcText.FixesSummary);
                srcText.Clickable = hasFixes;
                srcText.Focusable = hasFixes;

                if (!string.IsNullOrEmpty(item.Dst))
                {
                    GlossaryTextView.SetHighlightedText(dstText, item.Dst!, query, activeDstOrdinal);
                    dstText.SetTextSize(ComplexUnitType.Sp, 14f * scale);
                    dstText.Visibility = ViewStates.Visible;
                }
                else
                {
                    dstText.Text = "";
                    dstText.Visibility = ViewStates.Gone;
                }
            }
        }

        private sealed class LineDiffCallback(List<DetailLineItem> oldList, List<DetailLineItem> newList)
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

    private sealed class DetailInsetsListener(
        View? topBar,
        View? controlsBar,
        View? progressStrip,
        View? searchBar,
        View? notesScroll,
        View? cleanedScroll,
        View? linesRecycler)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly int topPadLeft = topBar?.PaddingLeft ?? 0;
        private readonly int topPadTop = topBar?.PaddingTop ?? 0;
        private readonly int topPadRight = topBar?.PaddingRight ?? 0;
        private readonly int topPadBottom = topBar?.PaddingBottom ?? 0;

        private readonly int ctrlPadLeft = controlsBar?.PaddingLeft ?? 0;
        private readonly int ctrlPadTop = controlsBar?.PaddingTop ?? 0;
        private readonly int ctrlPadRight = controlsBar?.PaddingRight ?? 0;
        private readonly int ctrlPadBottom = controlsBar?.PaddingBottom ?? 0;

        private readonly int progPadLeft = progressStrip?.PaddingLeft ?? 0;
        private readonly int progPadTop = progressStrip?.PaddingTop ?? 0;
        private readonly int progPadRight = progressStrip?.PaddingRight ?? 0;
        private readonly int progPadBottom = progressStrip?.PaddingBottom ?? 0;

        private readonly int searchPadLeft = searchBar?.PaddingLeft ?? 0;
        private readonly int searchPadTop = searchBar?.PaddingTop ?? 0;
        private readonly int searchPadRight = searchBar?.PaddingRight ?? 0;
        private readonly int searchPadBottom = searchBar?.PaddingBottom ?? 0;

        private readonly int notesPadLeft = notesScroll?.PaddingLeft ?? 0;
        private readonly int notesPadTop = notesScroll?.PaddingTop ?? 0;
        private readonly int notesPadRight = notesScroll?.PaddingRight ?? 0;
        private readonly int notesPadBottom = notesScroll?.PaddingBottom ?? 0;

        private readonly int cleanedPadLeft = cleanedScroll?.PaddingLeft ?? 0;
        private readonly int cleanedPadTop = cleanedScroll?.PaddingTop ?? 0;
        private readonly int cleanedPadRight = cleanedScroll?.PaddingRight ?? 0;
        private readonly int cleanedPadBottom = cleanedScroll?.PaddingBottom ?? 0;

        private readonly int linesPadLeft = linesRecycler?.PaddingLeft ?? 0;
        private readonly int linesPadTop = linesRecycler?.PaddingTop ?? 0;
        private readonly int linesPadRight = linesRecycler?.PaddingRight ?? 0;
        private readonly int linesPadBottom = linesRecycler?.PaddingBottom ?? 0;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            if (bars == null) return insets;

            topBar?.SetPadding(topPadLeft + bars.Left, topPadTop + bars.Top, topPadRight + bars.Right, topPadBottom);
            controlsBar?.SetPadding(ctrlPadLeft + bars.Left, ctrlPadTop, ctrlPadRight + bars.Right, ctrlPadBottom);
            progressStrip?.SetPadding(progPadLeft + bars.Left, progPadTop, progPadRight + bars.Right, progPadBottom);
            searchBar?.SetPadding(searchPadLeft + bars.Left, searchPadTop, searchPadRight + bars.Right, searchPadBottom);
            notesScroll?.SetPadding(notesPadLeft + bars.Left, notesPadTop, notesPadRight + bars.Right, notesPadBottom + bars.Bottom);
            cleanedScroll?.SetPadding(cleanedPadLeft + bars.Left, cleanedPadTop, cleanedPadRight + bars.Right, cleanedPadBottom + bars.Bottom);
            linesRecycler?.SetPadding(linesPadLeft + bars.Left, linesPadTop, linesPadRight + bars.Right, linesPadBottom + bars.Bottom);
            return insets;
        }
    }

    private sealed class DetailSnapshotPickerCallback(SessionDetailActivity owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result) => owner.HandleSnapshotPicked(result as Uri);
    }
}
