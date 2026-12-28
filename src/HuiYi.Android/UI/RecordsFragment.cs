using System.Globalization;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using AndroidX.RecyclerView.Widget;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;
using HuiYi.App.Core;
using HuiYi.App.Platform;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speech;
using Fragment = AndroidX.Fragment.App.Fragment;
using Orientation = Android.Widget.Orientation;
using Path = System.IO.Path;
using PopupMenu = AndroidX.AppCompat.Widget.PopupMenu;
using Uri = Android.Net.Uri;

namespace HuiYi.App.UI;

/// Meeting library tab: full-text search, archive scope filtering, custom groups,
/// SAF session package import (.zip/.json), and reserved audio/video import entry point.
[Register("io.github.lingyichen.huiyi.UI.RecordsFragment")]
public sealed class RecordsFragment : Fragment
{
    private const string StateScope = "records_scope";
    private const string StateGroup = "records_group";
    private const string StateQuery = "records_query";

    private const int ScopeActive = 0;
    private const int ScopeAll = 1;
    private const int ScopeArchived = 2;

    private const string GroupFilterAll = "";
    private const string GroupFilterUngrouped = "__ungrouped__";
    private const int SearchDebounceMs = 120;
    private const int LiveStoreThrottleMs = 450;
    private const int MaxImportPackageBytes = 32 * 1024 * 1024;

    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorFaint => AppColors.Faint();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorTabTrack => AppColors.TabTrack();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorOnAirSoft => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorDanger => AppColors.Danger();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    /// Reserved hook for Plan 04 Task 2 (`AndroidMediaDecoder` offline audio/video import).
    public Action? OnImportMediaClicked { get; set; }

    private readonly Handler uiHandler = new(Looper.MainLooper!);
    private Java.Lang.Runnable? searchDebounceRunnable;
    private Java.Lang.Runnable? storeRefreshRunnable;
    private long lastListRefreshMs;

    private ActivityResultLauncher? importPackageLauncher;
    private ActivityResultLauncher? importMediaLauncher;
    private AndroidX.AppCompat.App.AlertDialog? activeDialog;
    private BottomSheetDialog? activeBottomSheet;
    private AndroidX.AppCompat.App.AlertDialog? mediaImportDialog;
    private TextView? mediaImportFileText;
    private TextView? mediaImportStatusText;
    private TextView? mediaImportPercentText;
    private LinearProgressIndicator? mediaImportProgressBar;
    private Button? mediaImportCancelBtn;
    private PopupMenu? activePopup;

    // Views
    private TextView? headerTitleText;
    private TextView? headerCountText;
    private MaterialButton? todosBtn;
    private MaterialButton? importBtn;
    private LinearLayout? searchBox;
    private TextInputEditText? searchInput;
    private ImageButton? searchClearBtn;
    private LinearLayout? groupChip;
    private ImageView? groupChipIcon;
    private TextView? groupChipText;
    private ImageView? groupChipChevron;
    private ImageButton? groupClearBtn;
    private LinearLayout? scopeChip;
    private ImageView? scopeChipIcon;
    private TextView? scopeChipText;
    private ImageView? scopeChipChevron;
    private RecyclerView? recycler;
    private LinearLayoutManager? layoutManager;
    private SessionCardAdapter? adapter;
    private LinearLayout? mergeBar;
    private TextView? mergeCountText;
    private MaterialButton? mergeConfirmBtn;
    private MaterialButton? mergeCancelBtn;
    private MaterialButton? moveSelectedBtn;
    private MaterialButton? archiveSelectedBtn;
    private SelectionBackCallback? selectionBack;
    private RecordingSaveFlow? recordingSave;
    private View? emptyView;
    private TextView? emptyTitleText;
    private TextView? emptyHintText;

    private int archiveScope = ScopeActive;
    private string selectedGroupId = GroupFilterAll;
    private string searchQuery = "";
    private bool isStarted;
    private bool isImportingPackage;
    private bool suppressSearchChange;
    /// Selection mode: entered by long-pressing a meeting or from "选择并合并会议…". Checked meetings can be
    /// merged, moved to a group or archived together (a phone's stand-in for Ctrl/Shift-click on the desktop).
    private bool mergeMode;
    private bool mergingMeetings;
    private readonly HashSet<string> mergeCheckedIds = new(StringComparer.Ordinal);
    private List<IRecordsListItem> currentItems = [];
    private readonly Dictionary<string, bool> expandedGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> searchExpandedGroups = new(StringComparer.Ordinal);
    private string lastTreeQuery = "";
    private int lastTreeScope = ScopeActive;
    private string? autoExpandedLiveId;

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (savedInstanceState != null)
        {
            archiveScope = Math.Clamp(savedInstanceState.GetInt(StateScope, ScopeActive), ScopeActive, ScopeArchived);
            selectedGroupId = savedInstanceState.GetString(StateGroup, GroupFilterAll) ?? GroupFilterAll;
            searchQuery = (savedInstanceState.GetString(StateQuery, "") ?? "").Trim();
        }

        importPackageLauncher = RegisterForActivityResult(
            new ActivityResultContracts.StartActivityForResult(),
            new OpenDocumentResultCallback(this));
        importMediaLauncher = RegisterForActivityResult(
            new ActivityResultContracts.StartActivityForResult(),
            new OpenMediaResultCallback(this));
        recordingSave = new RecordingSaveFlow(this, () => Activity);
    }

    public override View? OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState) =>
        inflater.Inflate(Resource.Layout.fragment_records, container, false);

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        BindViews(view);
        StyleControls();
        SetupRecycler();
        WireEvents();

        if (!string.IsNullOrEmpty(searchQuery) && searchInput != null)
        {
            suppressSearchChange = true;
            searchInput.Text = searchQuery;
            suppressSearchChange = false;
        }
        UpdateSearchClearVisibility();

        // Back leaves selection mode first; it is only enabled while the mode is on.
        selectionBack = new SelectionBackCallback(this);
        RequireActivity().OnBackPressedDispatcher.AddCallback(ViewLifecycleOwner, selectionBack);
    }

    public override void OnStart()
    {
        base.OnStart();
        isStarted = true;
        SubscribeEvents(true);
        RefreshAll();
        SyncMediaImportDialog();
    }

    public override void OnResume()
    {
        base.OnResume();
        if (isStarted)
        {
            RefreshAll();
            SyncMediaImportDialog();
        }
    }

    public override void OnStop()
    {
        isStarted = false;
        SubscribeEvents(false);
        CancelPendingRunnables();
        base.OnStop();
    }

    public override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutInt(StateScope, archiveScope);
        outState.PutString(StateGroup, selectedGroupId);
        outState.PutString(StateQuery, searchQuery);
    }

    public override void OnDestroyView()
    {
        SubscribeEvents(false);
        CancelPendingRunnables();

        activePopup?.Dismiss();
        activePopup = null;
        activeBottomSheet?.Dismiss();
        activeBottomSheet = null;
        activeDialog?.Dismiss();
        activeDialog = null;
        DismissMediaImportDialog();

        headerTitleText = null;
        headerCountText = null;
        todosBtn = null;
        importBtn = null;
        searchBox = null;
        searchInput = null;
        searchClearBtn = null;
        groupChip = null;
        groupChipIcon = null;
        groupChipText = null;
        groupChipChevron = null;
        groupClearBtn = null;
        scopeChip = null;
        scopeChipIcon = null;
        scopeChipText = null;
        scopeChipChevron = null;
        recycler = null;
        layoutManager = null;
        adapter = null;
        mergeBar = null;
        mergeCountText = null;
        mergeConfirmBtn = null;
        mergeCancelBtn = null;
        moveSelectedBtn = null;
        archiveSelectedBtn = null;
        selectionBack?.Remove();
        selectionBack = null;
        mergeMode = false;
        mergeCheckedIds.Clear();
        emptyView = null;
        emptyTitleText = null;
        emptyHintText = null;

        base.OnDestroyView();
    }

    public void RefreshLocalization()
    {
        if (!IsAlive()) return;
        RefreshAll();
    }

    private void BindViews(View root)
    {
        headerTitleText = root.FindViewById<TextView>(Resource.Id.recordsHeaderTitle);
        headerCountText = root.FindViewById<TextView>(Resource.Id.recordsHeaderCount);
        todosBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsTodosBtn);
        importBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsImportBtn);
        searchBox = root.FindViewById<LinearLayout>(Resource.Id.recordsSearchBox);
        searchInput = root.FindViewById<TextInputEditText>(Resource.Id.recordsSearchInput);
        searchClearBtn = root.FindViewById<ImageButton>(Resource.Id.recordsSearchClearBtn);
        groupChip = root.FindViewById<LinearLayout>(Resource.Id.recordsGroupChip);
        groupChipIcon = root.FindViewById<ImageView>(Resource.Id.recordsGroupChipIcon);
        groupChipText = root.FindViewById<TextView>(Resource.Id.recordsGroupChipText);
        groupChipChevron = root.FindViewById<ImageView>(Resource.Id.recordsGroupChipChevron);
        groupClearBtn = root.FindViewById<ImageButton>(Resource.Id.recordsGroupClearBtn);
        scopeChip = root.FindViewById<LinearLayout>(Resource.Id.recordsScopeChip);
        scopeChipIcon = root.FindViewById<ImageView>(Resource.Id.recordsScopeChipIcon);
        scopeChipText = root.FindViewById<TextView>(Resource.Id.recordsScopeChipText);
        scopeChipChevron = root.FindViewById<ImageView>(Resource.Id.recordsScopeChipChevron);
        recycler = root.FindViewById<RecyclerView>(Resource.Id.recordsRecycler);
        mergeBar = root.FindViewById<LinearLayout>(Resource.Id.recordsMergeBar);
        mergeCountText = root.FindViewById<TextView>(Resource.Id.recordsMergeCountText);
        mergeConfirmBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsMergeConfirmBtn);
        mergeCancelBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsMergeCancelBtn);
        moveSelectedBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsMoveBtn);
        archiveSelectedBtn = root.FindViewById<MaterialButton>(Resource.Id.recordsArchiveBtn);
        emptyView = root.FindViewById<View>(Resource.Id.recordsEmptyView);
        emptyTitleText = root.FindViewById<TextView>(Resource.Id.recordsEmptyTitle);
        emptyHintText = root.FindViewById<TextView>(Resource.Id.recordsEmptyHint);
    }

    private void StyleControls()
    {
        var dp = Resources.DisplayMetrics!.Density;
        if (searchBox != null)
        {
            var bg = LiveNotesViewBuilder.MakeRounded(ColorGround, 12 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
            searchBox.Background = bg;
        }
        if (groupClearBtn != null)
        {
            groupClearBtn.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 15 * dp);
            groupClearBtn.SetColorFilter(new Color(ColorPrimary));
        }
    }

    private void SetupRecycler()
    {
        if (recycler == null) return;
        layoutManager = new LinearLayoutManager(RequireContext());
        adapter = new SessionCardAdapter(
            OnSessionCardClicked,
            OnSessionMoreClicked,
            OnSessionCardLongClicked,
            OnGroupHeaderClicked,
            OnGroupHeaderMoreClicked);
        recycler.SetLayoutManager(layoutManager);
        recycler.SetAdapter(adapter);
        if (recycler.GetItemAnimator() is SimpleItemAnimator animator)
        {
            animator.SupportsChangeAnimations = false;
        }
    }

    private void WireEvents()
    {
        if (todosBtn != null) todosBtn.Click += (_, _) => { if (IsAlive()) StartActivity(TodoCenterActivity.CreateIntent(RequireContext())); };
        if (importBtn != null) importBtn.Click += (_, _) => ShowImportMenu(importBtn);
        if (searchClearBtn != null) searchClearBtn.Click += (_, _) => ClearSearch();

        if (searchInput != null)
        {
            searchInput.TextChanged += (_, _) => OnSearchTextChanged();
            searchInput.EditorAction += (_, args) =>
            {
                if (args.ActionId == ImeAction.Search || args.ActionId == ImeAction.Done)
                {
                    HideKeyboard(searchInput);
                    CancelSearchDebounce();
                    RefreshSessionList();
                    args.Handled = true;
                }
            };
        }

        if (groupChip != null) groupChip.Click += (_, _) => ShowGroupBottomSheet();
        if (groupClearBtn != null) groupClearBtn.Click += (_, _) => SelectGroupFilter(GroupFilterAll);
        if (scopeChip != null) scopeChip.Click += (_, _) => ShowScopeMenu(scopeChip);
        if (mergeCancelBtn != null) mergeCancelBtn.Click += (_, _) => SetMergeMode(false);
        if (mergeConfirmBtn != null) mergeConfirmBtn.Click += (_, _) => ShowMergeConfirmDialog();
        if (moveSelectedBtn != null) moveSelectedBtn.Click += (_, _) => MoveSelected();
        if (archiveSelectedBtn != null) archiveSelectedBtn.Click += (_, _) => ArchiveSelected();
    }

    private void SubscribeEvents(bool subscribe)
    {
        if (subscribe)
        {
            L.Changed += OnLanguageChanged;
            Model.Store.Changed += OnStoreChanged;
            Model.StateChanged += OnModelStateChanged;
            MediaImportUpdated += OnMediaImportUpdated;
            MediaImportCompleted += OnMediaImportCompleted;
        }
        else
        {
            L.Changed -= OnLanguageChanged;
            Model.Store.Changed -= OnStoreChanged;
            Model.StateChanged -= OnModelStateChanged;
            MediaImportUpdated -= OnMediaImportUpdated;
            MediaImportCompleted -= OnMediaImportCompleted;
        }
    }

    private void OnLanguageChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshLocalization();
    });

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnStoreChanged() => Model.Ui(() =>
    {
        if (!IsAlive()) return;

        // Live meetings emit frequent store ticks; coalesce rapid ticks without delaying user edits.
        var now = SystemClock.UptimeMillis();
        var elapsed = now - lastListRefreshMs;
        if (!Model.IsListening || elapsed >= LiveStoreThrottleMs)
        {
            CancelStoreRefresh();
            RefreshAll();
            return;
        }

        if (storeRefreshRunnable != null) return;
        storeRefreshRunnable = new Java.Lang.Runnable(() =>
        {
            storeRefreshRunnable = null;
            if (IsAlive()) RefreshAll();
        });
        uiHandler.PostDelayed(storeRefreshRunnable, Math.Max(50, LiveStoreThrottleMs - elapsed));
    });

    private bool IsAlive() =>
        isStarted
        && IsAdded
        && View != null
        && Activity is { IsDestroyed: false, IsFinishing: false };

    private void RefreshAll()
    {
        if (!IsAlive()) return;
        lastListRefreshMs = SystemClock.UptimeMillis();
        RenderLocalizedLabels();
        RenderFilterChips();
        RefreshSessionList();
    }

    private void RenderLocalizedLabels()
    {
        if (headerTitleText != null) headerTitleText.Text = L.T("会议记录");
        if (importBtn != null)
        {
            importBtn.Text = isImportingPackage ? L.T("导入中…") : L.T("导入");
            importBtn.Enabled = !isImportingPackage;
        }
        if (searchInput != null) searchInput.Hint = L.T("搜索标题或内容");
        if (searchClearBtn != null) searchClearBtn.ContentDescription = L.T("清除搜索");
        if (groupClearBtn != null) groupClearBtn.ContentDescription = L.T("清除分组筛选");
    }

    private void SelectScope(int nextScope)
    {
        if (archiveScope == nextScope) return;
        archiveScope = nextScope;
        RenderFilterChips();
        RefreshSessionList();
    }

    private void RenderFilterChips()
    {
        var dp = Resources.DisplayMetrics!.Density;
        var groups = Model.Store.Groups;
        if (selectedGroupId != GroupFilterAll
            && selectedGroupId != GroupFilterUngrouped
            && !groups.Any(g => g.Id == selectedGroupId))
        {
            selectedGroupId = GroupFilterAll;
        }

        var groupFiltered = selectedGroupId != GroupFilterAll;
        var groupLabel = selectedGroupId switch
        {
            GroupFilterAll => L.T("全部会议"),
            GroupFilterUngrouped => L.T("未分组"),
            _ => groups.FirstOrDefault(g => g.Id == selectedGroupId)?.Name ?? L.T("全部会议"),
        };

        if (groupChip != null)
        {
            var bg = LiveNotesViewBuilder.MakeRounded(groupFiltered ? ColorPrimarySoft : AppColors.Surface(Context), 18 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(groupFiltered ? ColorPrimary : ColorLine));
            groupChip.Background = bg;
        }
        if (groupChipIcon != null) groupChipIcon.SetColorFilter(new Color(groupFiltered ? ColorPrimary : ColorMuted));
        if (groupChipText != null)
        {
            groupChipText.Text = groupLabel;
            groupChipText.SetTextColor(new Color(groupFiltered ? ColorPrimary : ColorInk));
        }
        if (groupChipChevron != null) groupChipChevron.SetColorFilter(new Color(groupFiltered ? ColorPrimary : ColorMuted));
        if (groupClearBtn != null) groupClearBtn.Visibility = groupFiltered ? ViewStates.Visible : ViewStates.Gone;

        var scopeFiltered = archiveScope != ScopeActive;
        var scopeLabel = archiveScope switch
        {
            ScopeAll => L.T("全部"),
            ScopeArchived => L.T("已归档"),
            _ => L.T("未归档"),
        };
        if (scopeChip != null)
        {
            var bg = LiveNotesViewBuilder.MakeRounded(scopeFiltered ? ColorPrimarySoft : AppColors.Surface(Context), 18 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(scopeFiltered ? ColorPrimary : ColorLine));
            scopeChip.Background = bg;
        }
        if (scopeChipIcon != null) scopeChipIcon.SetColorFilter(new Color(scopeFiltered ? ColorPrimary : ColorMuted));
        if (scopeChipText != null)
        {
            scopeChipText.Text = scopeLabel;
            scopeChipText.SetTextColor(new Color(scopeFiltered ? ColorPrimary : ColorMuted));
        }
        if (scopeChipChevron != null) scopeChipChevron.SetColorFilter(new Color(scopeFiltered ? ColorPrimary : ColorMuted));
    }

    private void ShowImportMenu(View anchor)
    {
        if (!IsAlive()) return;
        activePopup?.Dismiss();
        var menu = new PopupMenu(RequireContext(), anchor);
        menu.Menu.Add(0, 1, 0, L.T("导入音视频"));
        menu.Menu.Add(0, 2, 1, L.T("导入 B 站链接"));
        menu.Menu.Add(0, 3, 2, L.T("导入会话"));
        menu.MenuItemClick += (_, args) =>
        {
            if (args.Item?.ItemId == 1) OnImportMediaButtonClicked();
            else if (args.Item?.ItemId == 2) ShowImportBilibiliLinkDialog();
            else if (args.Item?.ItemId == 3) LaunchImportPackagePicker();
        };
        activePopup = menu;
        menu.Show();
    }

    private void ShowScopeMenu(View anchor)
    {
        if (!IsAlive()) return;
        activePopup?.Dismiss();
        var menu = new PopupMenu(RequireContext(), anchor);
        menu.Menu.Add(0, ScopeActive, 0, (archiveScope == ScopeActive ? "✓ " : "") + L.T("未归档"));
        menu.Menu.Add(0, ScopeAll, 1, (archiveScope == ScopeAll ? "✓ " : "") + L.T("全部"));
        menu.Menu.Add(0, ScopeArchived, 2, (archiveScope == ScopeArchived ? "✓ " : "") + L.T("已归档"));
        menu.MenuItemClick += (_, args) =>
        {
            if (args.Item != null) SelectScope(args.Item.ItemId);
        };
        activePopup = menu;
        menu.Show();
    }

    private void ShowGroupBottomSheet()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        activeBottomSheet?.Dismiss();
        var sheet = new BottomSheetDialog(ctx);

        // Compute session counts under current archive scope so badges stay accurate.
        var allSessions = Model.Store.All;
        var scopedTotal = 0;
        var ungroupedCount = 0;
        var perGroupCount = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var raw in allSessions)
        {
            var archived = Model.Store.IsArchived(raw.Id);
            if (!MatchesScope(archived)) continue;
            scopedTotal++;
            var gid = Model.Store.GroupOf(raw.Id);
            if (string.IsNullOrEmpty(gid)) ungroupedCount++;
            else perGroupCount[gid] = perGroupCount.TryGetValue(gid, out var c) ? c + 1 : 1;
        }

        var root = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        var sheetBg = new GradientDrawable();
        sheetBg.SetColor(AppColors.Surface(ctx));
        sheetBg.SetCornerRadii([20 * dp, 20 * dp, 20 * dp, 20 * dp, 0, 0, 0, 0]);
        root.Background = sheetBg;
        root.SetPadding(0, Dp(10), 0, Dp(18));

        // Drag handle pill
        var handle = new View(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(38), Dp(4))
            {
                Gravity = GravityFlags.CenterHorizontal,
                BottomMargin = Dp(12),
            },
            Background = LiveNotesViewBuilder.MakeRounded(AppColors.LineStrong(ctx), 2 * dp),
        };
        root.AddView(handle);

        // Sheet Header: Title + New Group button
        var headerRow = new LinearLayout(ctx)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        headerRow.SetGravity(GravityFlags.CenterVertical);
        headerRow.SetPadding(Dp(18), Dp(2), Dp(16), Dp(12));

        var sheetTitle = new TextView(ctx)
        {
            Text = L.T("会议分组"),
            TextSize = 17f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        sheetTitle.SetTypeface(null, TypefaceStyle.Bold);
        sheetTitle.SetTextColor(new Color(ColorInk));
        headerRow.AddView(sheetTitle);

        var newBtn = new TextView(ctx)
        {
            Text = "+ " + L.T("新建分组"),
            TextSize = 13f,
            Clickable = true,
            Focusable = true,
        };
        newBtn.SetTypeface(null, TypefaceStyle.Bold);
        newBtn.SetTextColor(new Color(ColorPrimary));
        newBtn.SetPadding(Dp(12), Dp(6), Dp(12), Dp(6));
        newBtn.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 10 * dp);
        newBtn.Click += (_, _) =>
        {
            sheet.Dismiss();
            ShowGroupNameDialog(editGroup: null, moveSessionIds: null);
        };
        headerRow.AddView(newBtn);
        root.AddView(headerRow);

        var topDivider = new View(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1))),
        };
        topDivider.SetBackgroundColor(new Color(ColorLine));
        root.AddView(topDivider);

        // Scrollable group list capped at 60% screen height
        var maxScrollHeight = (int)(Resources.DisplayMetrics.HeightPixels * 0.58f);
        var scroll = new ScrollView(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        var list = new LinearLayout(ctx)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        list.SetPadding(Dp(12), Dp(10), Dp(12), Dp(6));

        void AddRow(string label, int count, bool selected, SessionGroup? customGroup, Action onPick)
        {
            var row = new LinearLayout(ctx)
            {
                Orientation = Orientation.Horizontal,
                Clickable = true,
                Focusable = true,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                {
                    BottomMargin = Dp(4),
                },
            };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetMinimumHeight(Dp(48));
            row.SetPadding(Dp(12), Dp(8), Dp(8), Dp(8));
            if (selected)
                row.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 12 * dp);
            else
                row.Background = LiveNotesViewBuilder.MakeRounded(Color.Transparent, 12 * dp);

            var icon = new ImageView(ctx)
            {
                LayoutParameters = new LinearLayout.LayoutParams(Dp(19), Dp(19)) { RightMargin = Dp(12) },
            };
            icon.SetImageResource(Resource.Drawable.ic_records_folder);
            icon.SetColorFilter(new Color(selected ? ColorPrimary : ColorMuted));
            row.AddView(icon);

            var nameView = new TextView(ctx)
            {
                Text = label,
                TextSize = 14.5f,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
            };
            nameView.SetSingleLine(true);
            nameView.Ellipsize = TextUtils.TruncateAt.End;
            nameView.SetTextColor(new Color(selected ? ColorPrimary : ColorInk));
            if (selected) nameView.SetTypeface(null, TypefaceStyle.Bold);
            row.AddView(nameView);

            var countBadge = new TextView(ctx)
            {
                Text = count.ToString(CultureInfo.InvariantCulture),
                TextSize = 12f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    LeftMargin = Dp(8),
                    RightMargin = customGroup != null ? Dp(4) : Dp(6),
                },
            };
            countBadge.SetPadding(Dp(8), Dp(2), Dp(8), Dp(2));
            countBadge.SetTextColor(new Color(selected ? ColorPrimary : ColorMuted));
            countBadge.Background = LiveNotesViewBuilder.MakeRounded(selected ? AppColors.Surface(ctx) : ColorGround, 10 * dp);
            row.AddView(countBadge);

            if (selected)
            {
                var check = new ImageView(ctx)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(18), Dp(18)) { RightMargin = Dp(4) },
                };
                check.SetImageResource(Resource.Drawable.ic_records_check);
                check.SetColorFilter(new Color(ColorPrimary));
                row.AddView(check);
            }

            if (customGroup != null)
            {
                var more = new ImageButton(ctx)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(34), Dp(34)),
                    ContentDescription = L.T("重命名分组"),
                };
                more.SetBackgroundColor(Color.Transparent);
                more.SetImageResource(Resource.Drawable.ic_more_vert);
                more.SetColorFilter(new Color(ColorMuted));
                more.SetPadding(Dp(7), Dp(7), Dp(7), Dp(7));
                more.SetScaleType(ImageView.ScaleType.FitCenter);
                more.Click += (_, _) =>
                {
                    var captured = customGroup;
                    ShowGroupActionsMenuInSheet(more, captured, sheet);
                };
                row.AddView(more);
            }

            row.Click += (_, _) =>
            {
                sheet.Dismiss();
                onPick();
            };
            list.AddView(row);
        }

        AddRow(L.T("全部会议"), scopedTotal, selectedGroupId == GroupFilterAll, customGroup: null,
            onPick: () => SelectGroupFilter(GroupFilterAll));
        AddRow(L.T("未分组"), ungroupedCount, selectedGroupId == GroupFilterUngrouped, customGroup: null,
            onPick: () => SelectGroupFilter(GroupFilterUngrouped));

        var midDivider = new View(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1)))
            {
                TopMargin = Dp(6),
                BottomMargin = Dp(10),
                LeftMargin = Dp(6),
                RightMargin = Dp(6),
            },
        };
        midDivider.SetBackgroundColor(new Color(ColorLine));
        list.AddView(midDivider);

        var sectionLabel = new TextView(ctx)
        {
            Text = L.T("我的分组"),
            TextSize = 12f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = Dp(10),
                BottomMargin = Dp(6),
            },
        };
        sectionLabel.SetTypeface(null, TypefaceStyle.Bold);
        sectionLabel.SetTextColor(new Color(ColorMuted));
        list.AddView(sectionLabel);

        var groups = SessionGroupOrder.ByName(Model.Store.Groups);
        if (groups.Count == 0)
        {
            var hint = new TextView(ctx)
            {
                Text = L.T("还没有自定义分组，点击右上角「新建分组」整理会议。"),
                TextSize = 13f,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
            };
            hint.SetTextColor(new Color(ColorFaint));
            hint.SetPadding(Dp(10), Dp(6), Dp(10), Dp(12));
            list.AddView(hint);
        }
        else
        {
            foreach (var group in groups)
            {
                var captured = group;
                var cnt = perGroupCount.TryGetValue(captured.Id, out var c) ? c : 0;
                AddRow(captured.Name, cnt, selectedGroupId == captured.Id, customGroup: captured,
                    onPick: () => SelectGroupFilter(captured.Id));
            }
        }

        scroll.AddView(list);
        root.AddView(scroll);

        sheet.SetContentView(root);
        if (sheet.Behavior != null)
        {
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }
        root.Post(() =>
        {
            if (scroll.Height > maxScrollHeight)
            {
                var lp = scroll.LayoutParameters;
                if (lp != null)
                {
                    lp.Height = maxScrollHeight;
                    scroll.LayoutParameters = lp;
                }
            }
        });

        activeBottomSheet = sheet;
        sheet.Show();
        (root.Parent as View)?.SetBackgroundColor(Color.Transparent);
    }

    private void ShowGroupActionsMenuInSheet(View anchor, SessionGroup group, BottomSheetDialog sheet)
    {
        if (!IsAlive()) return;
        activePopup?.Dismiss();
        var menu = new PopupMenu(RequireContext(), anchor);
        menu.Menu.Add(0, 1, 0, L.T("重命名分组"));
        menu.Menu.Add(0, 2, 1, L.T("删除分组"));

        menu.MenuItemClick += (_, args) =>
        {
            sheet.Dismiss();
            var latestGroup = Model.Store.Groups.FirstOrDefault(g => g.Id == group.Id);
            if (latestGroup == null)
            {
                ShowToast(L.T("会议或分组已变更，请重新选择。"));
                RefreshAll();
                return;
            }

            if (args.Item?.ItemId == 1)
                ShowGroupNameDialog(editGroup: latestGroup, moveSessionIds: null);
            else if (args.Item?.ItemId == 2)
                OnDeleteGroupClicked(latestGroup);
        };

        activePopup = menu;
        menu.Show();
    }

    private void SelectGroupFilter(string groupId)
    {
        if (selectedGroupId == groupId) return;
        selectedGroupId = groupId;
        RenderFilterChips();
        RefreshSessionList();
    }

    private void OnSearchTextChanged()
    {
        if (suppressSearchChange) return;
        searchQuery = searchInput?.Text?.Trim() ?? "";
        UpdateSearchClearVisibility();

        CancelSearchDebounce();
        if (searchQuery.Length == 0)
        {
            RefreshSessionList();
            return;
        }

        searchDebounceRunnable = new Java.Lang.Runnable(() =>
        {
            searchDebounceRunnable = null;
            if (IsAlive()) RefreshSessionList();
        });
        uiHandler.PostDelayed(searchDebounceRunnable, SearchDebounceMs);
    }

    private void ClearSearch()
    {
        CancelSearchDebounce();
        searchQuery = "";
        if (searchInput != null)
        {
            suppressSearchChange = true;
            searchInput.Text = "";
            suppressSearchChange = false;
        }
        UpdateSearchClearVisibility();
        RefreshSessionList();
    }

    private void UpdateSearchClearVisibility()
    {
        if (searchClearBtn == null) return;
        var hasText = !string.IsNullOrEmpty(searchInput?.Text);
        searchClearBtn.Visibility = hasText ? ViewStates.Visible : ViewStates.Gone;
    }

    private void RefreshSessionList()
    {
        if (!IsAlive() || adapter == null) return;

        var allSessions = Model.Store.All;
        var groupNames = Model.Store.Groups.ToDictionary(g => g.Id, g => g.Name, StringComparer.Ordinal);
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        var query = searchQuery;

        var filtered = new List<(string GroupId, DateTime StartedAt, SessionCardItem Card)>();
        foreach (var raw in allSessions)
        {
            var session = Model.Store.Snapshot(raw.Id) ?? raw;
            var archived = Model.Store.IsArchived(session.Id);
            if (!MatchesScope(archived)) continue;

            var groupId = Model.Store.GroupOf(session.Id);
            if (!MatchesGroup(groupId)) continue;

            if (!SessionSearch.Matches(session, query)) continue;

            var isLive = session.Id == liveId;
            var groupName = groupId != null && groupNames.TryGetValue(groupId, out var name) ? name : null;
            var localStart = session.StartedAt.ToLocalTime();
            var when = LocalizedWhen(localStart);
            var clock = TranscriptExport.Clock(session.Duration.TotalSeconds);
            var speakerCount = SpeakerLabels.ShownCount(session.Lines);
            var countPart = speakerCount > 0
                ? L.F("发言人 · {0} 人", speakerCount)
                : L.F("{0} 句", session.Lines.Count);
            var meta = $"{when} · {clock} · {countPart}";
            var preview = BuildPreviewText(session);

            var showCheck = mergeMode && !isLive;
            var isChecked = showCheck && mergeCheckedIds.Contains(session.Id);
            var card = new SessionCardItem(
                session.Id,
                session.DisplayTitle,
                meta,
                preview,
                groupName,
                isLive,
                archived,
                L.Language,
                showCheck,
                isChecked);
            filtered.Add((groupId ?? "", session.StartedAt, card));
        }

        if (liveId == null)
        {
            autoExpandedLiveId = null;
        }
        else if (liveId != autoExpandedLiveId)
        {
            expandedGroups[Model.Store.GroupOf(liveId) ?? ""] = true;
            autoExpandedLiveId = liveId;
        }

        List<IRecordsListItem> displayItems;
        var useGroupedTree = selectedGroupId == GroupFilterAll && Model.Store.Groups.Count > 0 && filtered.Count > 0;
        if (useGroupedTree)
        {
            var byGroup = filtered
                .GroupBy(x => x.GroupId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

            var orderedGroups = Model.Store.Groups
                .Prepend(new SessionGroup("", L.T("未分组")))
                .Select(group => (
                    Group: group,
                    Rows: byGroup.TryGetValue(group.Id, out var list) ? list : []))
                .OrderBy(entry => entry.Group.Id.Length != 0)
                .ThenByDescending(entry => entry.Rows.Count > 0 ? entry.Rows[0].StartedAt : (DateTime?)null)
                .ToList();

            var sameSearch = query.Length > 0 && query == lastTreeQuery && archiveScope == lastTreeScope;
            if (query.Length > 0 && !sameSearch)
            {
                searchExpandedGroups.Clear();
                foreach (var entry in orderedGroups)
                    searchExpandedGroups[entry.Group.Id] = entry.Rows.Count > 0;
            }
            else if (query.Length == 0)
            {
                searchExpandedGroups.Clear();
            }
            lastTreeQuery = query;
            lastTreeScope = archiveScope;

            displayItems = new List<IRecordsListItem>(orderedGroups.Count + filtered.Count);
            foreach (var (group, rows) in orderedGroups)
            {
                var isExpanded = query.Length > 0
                    ? rows.Count > 0 && searchExpandedGroups.GetValueOrDefault(group.Id, true)
                    : expandedGroups.GetValueOrDefault(group.Id, false);
                displayItems.Add(new GroupHeaderItem(
                    group.Id,
                    group.Name,
                    rows.Count,
                    isExpanded,
                    group.Id.Length > 0,
                    L.Language));
                if (isExpanded)
                {
                    foreach (var row in rows)
                        displayItems.Add(row.Card);
                }
            }
        }
        else
        {
            lastTreeQuery = query;
            lastTreeScope = archiveScope;
            if (query.Length == 0) searchExpandedGroups.Clear();
            displayItems = filtered.Select(x => (IRecordsListItem)x.Card).ToList();
        }

        UpdateMergeBar();
        currentItems = displayItems;
        adapter.Submit(displayItems);

        if (headerCountText != null)
        {
            var countText = L.F("{0} 场会议", filtered.Count);
            headerCountText.Text = countText;
        }

        UpdateEmptyState(filtered.Count == 0, query);
    }

    private void OnGroupHeaderClicked(GroupHeaderItem header)
    {
        if (!IsAlive()) return;
        if (searchQuery.Length > 0)
        {
            if (header.Count == 0) return;
            searchExpandedGroups[header.GroupId] = !header.IsExpanded;
        }
        else
        {
            expandedGroups[header.GroupId] = !header.IsExpanded;
        }
        RefreshSessionList();
    }

    private void OnGroupHeaderMoreClicked(View anchor, GroupHeaderItem header)
    {
        if (!IsAlive() || !header.IsCustom) return;
        var group = Model.Store.Groups.FirstOrDefault(g => g.Id == header.GroupId);
        if (group == null)
        {
            ShowToast(L.T("会议或分组已变更，请重新选择。"));
            RefreshAll();
            return;
        }
        activePopup?.Dismiss();
        var menu = new PopupMenu(RequireContext(), anchor);
        menu.Menu.Add(0, 1, 0, L.T("重命名分组"));
        menu.Menu.Add(0, 2, 1, L.T("删除分组"));
        menu.MenuItemClick += (_, args) =>
        {
            var latestGroup = Model.Store.Groups.FirstOrDefault(g => g.Id == group.Id);
            if (latestGroup == null)
            {
                ShowToast(L.T("会议或分组已变更，请重新选择。"));
                RefreshAll();
                return;
            }
            if (args.Item?.ItemId == 1)
                ShowGroupNameDialog(editGroup: latestGroup, moveSessionIds: null);
            else if (args.Item?.ItemId == 2)
                OnDeleteGroupClicked(latestGroup);
        };
        activePopup = menu;
        menu.Show();
    }

    private bool MatchesScope(bool archived) => archiveScope switch
    {
        ScopeAll => true,
        ScopeArchived => archived,
        _ => !archived,
    };

    private bool MatchesGroup(string? groupId) => selectedGroupId switch
    {
        GroupFilterAll => true,
        GroupFilterUngrouped => string.IsNullOrEmpty(groupId),
        _ => groupId == selectedGroupId,
    };

    private static string BuildPreviewText(Session session)
    {
        if (session.Notes is { IsEmpty: false } written)
        {
            var names = SpeakerLabels.Names(session);
            if (!string.IsNullOrWhiteSpace(written.Summary))
                return SpeakerLabels.WithNames(written.Summary.Trim(), names);

            var firstTopic = written.Topics.FirstOrDefault(t =>
                !string.IsNullOrWhiteSpace(t.Summary) || !string.IsNullOrWhiteSpace(t.Title));
            if (firstTopic != null)
            {
                var topicText = !string.IsNullOrWhiteSpace(firstTopic.Summary) ? firstTopic.Summary : firstTopic.Title;
                return SpeakerLabels.WithNames(topicText.Trim(), names);
            }
        }

        var firstLine = session.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Src));
        if (firstLine != null)
            return firstLine.Src.Trim();

        return "";
    }

    private void UpdateEmptyState(bool isEmpty, string query)
    {
        if (emptyView == null || recycler == null) return;
        emptyView.Visibility = isEmpty ? ViewStates.Visible : ViewStates.Gone;
        recycler.Visibility = isEmpty ? ViewStates.Gone : ViewStates.Visible;
        if (!isEmpty) return;

        if (emptyTitleText != null)
        {
            emptyTitleText.Text = query.Length > 0
                ? L.T("没有匹配的会议")
                : selectedGroupId != GroupFilterAll && selectedGroupId != GroupFilterUngrouped
                    ? L.T("这个分组还没有会议")
                    : archiveScope == ScopeArchived
                        ? L.T("暂无已归档会议")
                        : L.T("还没有会议记录");
        }

        if (emptyHintText != null)
        {
            emptyHintText.Text = query.Length > 0
                || archiveScope != ScopeActive
                || selectedGroupId != GroupFilterAll
                ? L.T("试试其他关键词，或调整分组与归档范围。")
                : L.T("在「会议」页签开始录音，或从上方导入会话。");
        }
    }

    // MARK: Navigation & Card Actions

    private void SetMergeMode(bool enabled, string? precheckId = null)
    {
        mergeMode = enabled;
        if (selectionBack != null) selectionBack.Enabled = enabled;
        mergeCheckedIds.Clear();
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        if (enabled && !string.IsNullOrEmpty(precheckId) && precheckId != liveId)
            mergeCheckedIds.Add(precheckId);
        RefreshSessionList();
    }

    private void UpdateMergeBar()
    {
        if (mergeBar == null) return;
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        mergeCheckedIds.RemoveWhere(id => id == liveId || Model.Store.Get(id) == null);
        mergeBar.Visibility = mergeMode ? ViewStates.Visible : ViewStates.Gone;
        if (mergeCountText != null) mergeCountText.Text = L.F("已选 {0} 场", mergeCheckedIds.Count);
        if (mergeCancelBtn != null) mergeCancelBtn.Text = L.T("取消");
        if (mergeConfirmBtn != null)
        {
            mergeConfirmBtn.Text = L.T("合并");
            mergeConfirmBtn.Enabled = mergeCheckedIds.Count >= 2;
        }
        if (moveSelectedBtn != null)
        {
            moveSelectedBtn.Text = L.T("移动到分组");
            moveSelectedBtn.Enabled = mergeCheckedIds.Count > 0;
        }
        if (archiveSelectedBtn != null)
        {
            archiveSelectedBtn.Text = SelectionArchives() ? L.T("归档") : L.T("恢复");
            archiveSelectedBtn.Enabled = mergeCheckedIds.Count > 0;
        }
    }

    /// The checked meetings that batch actions apply to: still there and not the one being recorded.
    private List<string> SelectedIds()
    {
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        return mergeCheckedIds.Where(id => id != liveId && Model.Store.Get(id) != null).ToList();
    }

    /// As on the desktop, the batch button archives unless every checked meeting already is archived
    /// (then it restores). With nothing checked it follows the list: 恢复 in the archive scope.
    private bool SelectionArchives()
    {
        var ids = SelectedIds();
        return ids.Count == 0 ? archiveScope != ScopeArchived : !ids.All(Model.Store.IsArchived);
    }

    private void MoveSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) return;
        ShowMoveToGroupDialog(ids, batch: true);
    }

    private void ArchiveSelected()
    {
        var ids = SelectedIds();
        if (ids.Count == 0) return;
        var archive = SelectionArchives();
        RunBatch(ids, eligible => Model.Store.SetArchived(eligible, archive), archive ? "已归档 {0} 场会议" : "已恢复 {0} 场会议");
    }

    /// Runs a batch organise action on the meetings that are still eligible, then leaves selection mode
    /// and says how many changed. `feedback` is a resx key with one {0} placeholder for the count.
    private void RunBatch(IReadOnlyList<string> ids, Action<string[]> action, string feedback)
    {
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        var eligible = ids.Where(id => id != liveId && Model.Store.Get(id) != null).ToArray();
        if (eligible.Length == 0) return;
        var done = false;
        TryStoreAction(() =>
        {
            action(eligible);
            done = true;
        });
        if (!done) return;
        if (mergeMode) SetMergeMode(false);
        else RefreshSessionList();
        ShowToast(L.F(feedback, eligible.Length));
    }

    /// Long-press starts selection mode with this meeting checked; in the mode it toggles, like a tap.
    private void OnSessionCardLongClicked(SessionCardItem item)
    {
        if (!IsAlive()) return;
        if (item.IsLive)
        {
            ShowToast(L.T("录制中的会议无法选择"));
            return;
        }
        if (!mergeMode)
        {
            recycler?.PerformHapticFeedback(FeedbackConstants.LongPress);
            SetMergeMode(true, precheckId: item.Id);
            return;
        }
        if (!mergeCheckedIds.Add(item.Id)) mergeCheckedIds.Remove(item.Id);
        RefreshSessionList();
    }

    private async void ShowMergeConfirmDialog()
    {
        if (!IsAlive() || mergingMeetings) return;
        var liveId = Model.Store.LiveId ?? Model.LiveSessionId;
        var ids = mergeCheckedIds.Where(id => id != liveId && Model.Store.Get(id) != null).ToList();
        if (ids.Count < 2) return;

        mergingMeetings = true;
        SessionMergePreview preview;
        try
        {
            if (Model.Meeting is { } meeting) await meeting.WaitPostProcessAsync();
            await Model.Store.WaitRecordingSavesAsync();
            if (!IsAlive()) return;
            preview = Model.Store.ComputeMergePreview(ids);
        }
        catch
        {
            if (IsAlive()) ShowToast(L.T("合并失败，请检查所选会议状态后重试。"));
            mergingMeetings = false;
            return;
        }
        mergingMeetings = false;

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var scroll = new ScrollView(ctx);
        var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        body.SetPadding(Dp(20), Dp(12), Dp(20), Dp(4));
        scroll.AddView(body);

        var summary = new TextView(ctx)
        {
            Text = L.F("将按时间顺序拼接为 1 场完整会议（共 {0} 句逐字稿）。", preview.TotalLines),
            TextSize = 13f,
        };
        summary.SetTextColor(new Color(ColorMuted));
        body.AddView(summary);

        var listBox = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        listBox.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
        listBox.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));
        var listLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        listLp.SetMargins(0, Dp(10), 0, Dp(10));
        listBox.LayoutParameters = listLp;
        for (var i = 0; i < preview.Sources.Count; i++)
        {
            var src = preview.Sources[i];
            var rowTv = new TextView(ctx)
            {
                Text = $"{i + 1}. {src.Title}（{src.StartedAt.ToLocalTime():MM-dd HH:mm} · {L.F("{0} 句", src.LineCount)}）",
                TextSize = 12.5f,
            };
            rowTv.SetTextColor(new Color(ColorInk));
            if (i > 0) rowTv.SetPadding(0, Dp(4), 0, 0);
            listBox.AddView(rowTv);
        }
        body.AddView(listBox);

        var titleLabel = new TextView(ctx) { Text = L.T("合并后的会议标题"), TextSize = 12f };
        titleLabel.SetTextColor(new Color(ColorMuted));
        titleLabel.SetTypeface(null, TypefaceStyle.Bold);
        body.AddView(titleLabel);

        var titleInput = new EditText(ctx) { Text = preview.SuggestedTitle, TextSize = 14f };
        titleInput.SetSingleLine(true);
        body.AddView(titleInput);

        var spNote = preview.TotalSpeakers == 0
            ? L.T("发言人处理：当前记录未包含多发言人标签。")
            : preview.MatchedSpeakerCount > 0
                ? L.F("发言人对齐：共 {0} 位发言人，其中 {1} 位已按姓名或声纹自动合并；其余未匹配发言人将各自保留独立编号，防止串号。", preview.TotalSpeakers, preview.MatchedSpeakerCount)
                : L.F("发言人防串号：共 {0} 位发言人，不同片段中未命名的发言人将自动错开编号，合并后可在「发言人」面板中随时改名合并。", preview.TotalSpeakers);
        var spTv = new TextView(ctx) { Text = spNote, TextSize = 12f };
        spTv.SetTextColor(new Color(ColorMuted));
        spTv.SetPadding(0, Dp(8), 0, Dp(8));
        body.AddView(spTv);

        var hasAi = Model.Ai.HasKey;
        var autoNotesCheck = new CheckBox(ctx)
        {
            Text = hasAi
                ? L.T("合并后立即生成完整 AI 纪要")
                : L.T("合并后立即生成完整 AI 纪要（需先在设置中配置 AI 服务）"),
            Checked = hasAi,
            Enabled = hasAi,
            TextSize = 12.5f,
        };
        autoNotesCheck.SetTextColor(new Color(hasAi ? ColorInk : ColorMuted));
        body.AddView(autoNotesCheck);

        var keepSourcesCheck = new CheckBox(ctx)
        {
            Text = L.T("合并后保留原会议和录音"),
            Checked = false,
            TextSize = 12.5f,
        };
        keepSourcesCheck.SetTextColor(new Color(ColorInk));
        body.AddView(keepSourcesCheck);

        var audioMessageKey = preview.AudioGapLimitExceeded
            ? "会议之间的空档累计超过 2 小时，新记录不含录音。"
            : preview.Sources.Any(source => !source.HasLocalAudio)
                ? "有会议缺少本地录音，新记录不含录音。"
                : "将按真实时间拼接本地录音。拼接失败则取消合并，保留原会议和录音。";
        var warnTv = new TextView(ctx)
        {
            TextSize = 12f,
        };
        warnTv.SetTextColor(new Color(ColorWarn));
        warnTv.SetLineSpacing(0f, 1.3f);
        warnTv.SetPadding(0, Dp(6), 0, 0);
        void UpdateWarnText()
        {
            warnTv.Text = L.T(audioMessageKey)
                + "\n"
                + L.T(keepSourcesCheck.Checked
                    ? "合并成功后，原会议和录音仍保留。"
                    : "合并成功后将删除原会议和录音，无法撤销。")
                + "\n"
                + L.T("新记录不包含原纪要，可以重新生成。");
        }
        UpdateWarnText();
        keepSourcesCheck.CheckedChange += (_, _) => UpdateWarnText();
        body.AddView(warnTv);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.F("合并 {0} 场会议记录", preview.Sources.Count))!
            .SetView(scroll)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("确认合并"), async (_, _) =>
            {
                if (mergingMeetings) return;
                mergingMeetings = true;
                var chosen = string.IsNullOrWhiteSpace(titleInput.Text) ? preview.SuggestedTitle : titleInput.Text.Trim();
                var keepSources = keepSourcesCheck.Checked;
                var shouldGenerateNotes = autoNotesCheck.Checked;

                var progressBar = new LinearProgressIndicator(ctx) { Indeterminate = true };
                progressBar.SetPadding(Dp(20), Dp(16), Dp(20), Dp(16));
                var progressDlg = new MaterialAlertDialogBuilder(ctx)
                    .SetTitle(L.F("合并 {0} 场会议记录", preview.Sources.Count))!
                    .SetView(progressBar)!
                    .SetCancelable(false)!
                    .Create();
                progressDlg?.SetCanceledOnTouchOutside(false);
                progressDlg?.Show();

                try
                {
                    var merger = new AndroidMeetingAudioMerger();
                    var (merged, audio) = await Task.Run(() => Model.Store.MergeSessions(ids, chosen, merger, keepSources));
                    if (!IsAlive()) return;
                    SetMergeMode(false);
                    var mergedGroup = Model.Store.GroupOf(merged.Id) ?? "";
                    expandedGroups[mergedGroup] = true;
                    RefreshAll();
                    var generateNotes = shouldGenerateNotes && Model.Ai.HasKey && merged.Lines.Count > 0;
                    if (generateNotes)
                    {
                        Model.Notes.Generate(merged.Id);
                    }
                    ShowToast(audio is MergeAudioStatus.Missing or MergeAudioStatus.GapLimitExceeded
                        ? L.T("会议已合并，但新记录没有录音。")
                        : generateNotes
                            ? L.F("已合并 {0} 场会议，正在生成完整 AI 纪要…", ids.Count)
                            : L.F("已合并 {0} 场会议，可点击「生成纪要」整理完整纪要", ids.Count));
                    StartActivity(SessionDetailActivity.CreateIntent(RequireContext(), merged.Id, ""));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Log.Debug($"merge: failed ({ex.GetType().Name})");
                    if (IsAlive()) ShowToast(L.T("合并失败，请检查所选会议状态后重试。"));
                }
                finally
                {
                    try { progressDlg?.Dismiss(); } catch { }
                    mergingMeetings = false;
                }
            })!
            .Create();
        activeDialog.Show();
    }

    private void OnSessionCardClicked(SessionCardItem item)
    {
        if (!IsAlive()) return;
        if (mergeMode)
        {
            if (item.IsLive)
            {
                ShowToast(L.T("录制中的会议无法选择"));
                return;
            }
            if (!mergeCheckedIds.Add(item.Id)) mergeCheckedIds.Remove(item.Id);
            RefreshSessionList();
            return;
        }
        StartActivity(SessionDetailActivity.CreateIntent(RequireContext(), item.Id, searchQuery));
    }

    private void OnSessionMoreClicked(View anchor, SessionCardItem item)
    {
        if (!IsAlive()) return;
        var session = Model.Store.Snapshot(item.Id);
        if (session == null)
        {
            RefreshAll();
            return;
        }

        activePopup?.Dismiss();
        var menu = new PopupMenu(RequireContext(), anchor);
        var isLive = session.Id == (Model.Store.LiveId ?? Model.LiveSessionId);
        var isArchived = Model.Store.IsArchived(session.Id);

        if (!isLive)
        {
            if (mergeMode && mergeCheckedIds.Count >= 2 && mergeCheckedIds.Contains(session.Id))
                menu.Menu.Add(0, 10, 0, L.F("合并已选的 {0} 场会议…", mergeCheckedIds.Count));
            else
                menu.Menu.Add(0, 11, 0, L.T("选择并合并会议…"));
            if (!Model.IsListening)
                menu.Menu.Add(0, 12, 1, L.T("继续此会议"));
        }
        menu.Menu.Add(0, 1, 2, L.T("移动到分组"));
        var archiveItem = menu.Menu.Add(0, 2, 3, isArchived ? L.T("恢复") : L.T("归档"))!;
        archiveItem.SetEnabled(!isLive);
        var deleteItem = menu.Menu.Add(0, 3, 4, L.T("删除"))!;
        deleteItem.SetEnabled(!isLive);

        menu.MenuItemClick += (_, args) =>
        {
            switch (args.Item?.ItemId)
            {
                case 10:
                    ShowMergeConfirmDialog();
                    break;
                case 11:
                    if (!mergeMode) SetMergeMode(true, precheckId: session.Id);
                    else { mergeCheckedIds.Add(session.Id); RefreshSessionList(); }
                    break;
                case 12:
                    if (!Model.IsListening)
                    {
                        (Activity as MainActivity)?.SelectTab(Resource.Id.nav_meeting);
                        _ = Model.ResumeMeeting(RequireContext(), session.Id);
                    }
                    break;
                case 1:
                    ShowMoveToGroupDialog([session.Id], batch: false);
                    break;
                case 2:
                    if (isLive)
                    {
                        ShowToast(L.T("会议结束后可归档"));
                        return;
                    }
                    TryStoreAction(
                        () => Model.Store.SetArchived(session.Id, !isArchived),
                        invalidOpFallback: L.T("会议结束后可归档"));
                    break;
                case 3:
                    if (isLive)
                    {
                        ShowToast(L.T("录制中的会议无法删除"));
                        return;
                    }
                    ShowDeleteSessionDialog(session);
                    break;
            }
        };

        activePopup = menu;
        menu.Show();
    }

    /// Moves one meeting (its card menu) or the checked ones (`batch`, from selection mode) to a group.
    /// The current group is ticked when every meeting is in it. A batch move says how many moved and
    /// leaves selection mode; "＋ 新建分组" creates the group and then moves them all into it.
    private void ShowMoveToGroupDialog(IReadOnlyList<string> ids, bool batch)
    {
        if (!IsAlive() || ids.Count == 0) return;

        var groups = SessionGroupOrder.ByName(Model.Store.Groups);
        var currentGroups = ids.Select(Model.Store.GroupOf).Distinct().ToList();
        var allSame = currentGroups.Count == 1;
        var currentGroupId = allSame ? currentGroups[0] : null;

        var labels = new List<string>(groups.Count + 2)
        {
            "＋ " + L.T("新建分组"),
            (allSame && currentGroupId == null ? "✓ " : "") + L.T("未分组"),
        };
        foreach (var group in groups)
        {
            labels.Add((allSame && currentGroupId == group.Id ? "✓ " : "") + group.Name);
        }

        void Move(string? groupId)
        {
            if (batch) RunBatch(ids, eligible => Model.Store.MoveToGroup(eligible, groupId), "已移动 {0} 场会议");
            else TryStoreAction(() => Model.Store.MoveToGroup(ids[0], groupId));
        }

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(L.T("移动到分组"))!
            .SetItems(labels.ToArray(), (_, args) =>
            {
                var idx = args.Which;
                if (idx == 0)
                {
                    ShowGroupNameDialog(editGroup: null, moveSessionIds: ids, batch: batch);
                }
                else if (idx == 1)
                {
                    Move(null);
                }
                else if (idx >= 2 && idx - 2 < groups.Count)
                {
                    Move(groups[idx - 2].Id);
                }
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    /// Deleting a meeting that has local recordings offers to save them first, as the desktop app does:
    /// 「另存录音并删除会议」 runs one save picker per recording and deletes only after every copy finished
    /// (a cancelled picker or a failed copy keeps the meeting and its audio); 「连录音一起删除」 deletes now.
    private void ShowDeleteSessionDialog(Session session)
    {
        if (!IsAlive()) return;
        if (session.Id == (Model.Store.LiveId ?? Model.LiveSessionId))
        {
            ShowToast(L.T("录制中的会议无法删除"));
            return;
        }

        var title = L.F("删除「{0}」？", session.DisplayTitle);
        var recordings = AudioArchive.FindAudioFiles(Model.Store.SessionFolder(session.Id)).ToArray();
        activeDialog?.Dismiss();
        if (recordings.Length == 0)
        {
            var plain = new MaterialAlertDialogBuilder(RequireContext())
                .SetTitle(title)!
                .SetMessage(L.T("逐字稿和纪要会一起删掉，删除后无法恢复。"))!
                .SetPositiveButton(L.T("删除"), (_, _) => DeleteSession(session.Id, recordings))!
                .SetNegativeButton(L.T("取消"), (_, _) => { })!
                .Show();
            activeDialog = plain;
            plain?.GetButton((int)DialogButtonType.Positive)?.SetTextColor(new Color(ColorDanger));
            return;
        }

        var startedAt = session.StartedAt;
        var meetingTitle = session.DisplayTitle;
        var dialog = new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(title)!
            .SetMessage(L.F("逐字稿和纪要会被删除。这场会议有 {0} 个本地录音文件，可以先另存，或连同会议一起删除。", recordings.Length))!
            .SetPositiveButton(L.T("另存录音并删除会议"), (_, _) =>
            {
                if (recordingSave == null || recordingSave.Busy) return;
                recordingSave.Save(recordings, startedAt, meetingTitle, beforeDelete: true, saved =>
                {
                    if (saved && IsAdded) DeleteSession(session.Id, recordings);
                });
            })!
            .SetNeutralButton(L.T("连录音一起删除"), (_, _) => DeleteSession(session.Id, recordings))!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();

        activeDialog = dialog;
        dialog?.GetButton((int)DialogButtonType.Neutral)?.SetTextColor(new Color(ColorDanger));
    }

    /// Deletes the meeting, unless its recordings changed since the user chose (one appeared, or one
    /// was removed while saving): then they confirm again rather than lose audio they did not see.
    private void DeleteSession(string id, string[] recordings)
    {
        if (id == (Model.Store.LiveId ?? Model.LiveSessionId))
        {
            ShowToast(L.T("录制中的会议无法删除"));
            return;
        }
        var now = AudioArchive.FindAudioFiles(Model.Store.SessionFolder(id));
        if (!recordings.SequenceEqual(now, StringComparer.Ordinal))
        {
            ShowToast(L.T("本地录音已变化，请重新确认删除。"));
            return;
        }
        TryStoreAction(
            () => Model.Store.Delete(id),
            invalidOpFallback: L.T("录制中的会议无法删除"));
    }

    // MARK: Group Management

    private void OnDeleteGroupClicked(SessionGroup group)
    {
        if (!IsAlive()) return;

        // If the group still holds meetings (including archived ones), DeleteGroup throws InvalidOperationException.
        if (Model.Store.GroupHasMeetings(group.Id))
        {
            try
            {
                Model.Store.DeleteGroup(group.Id);
                if (selectedGroupId == group.Id) selectedGroupId = GroupFilterAll;
                RefreshAll();
            }
            catch (InvalidOperationException)
            {
                ShowGroupNotEmptyDialog();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                ShowStoreActionError(ex);
            }
            return;
        }

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(L.T("删除分组"))!
            .SetMessage(L.F("删除分组「{0}」？", group.Name))!
            .SetPositiveButton(L.T("删除"), (_, _) =>
            {
                try
                {
                    Model.Store.DeleteGroup(group.Id);
                    if (selectedGroupId == group.Id) selectedGroupId = GroupFilterAll;
                    RefreshAll();
                }
                catch (InvalidOperationException)
                {
                    ShowGroupNotEmptyDialog();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    ShowStoreActionError(ex);
                }
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();

        activeDialog = dialog;
        dialog?.GetButton((int)DialogButtonType.Positive)?.SetTextColor(new Color(ColorDanger));
    }

    private void ShowGroupNotEmptyDialog()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(L.T("删除分组"))!
            .SetMessage(L.T("请先移出或删除分组内的会议（含归档）。"))!
            .SetPositiveButton(L.T("知道了"), (_, _) => { })!
            .Show();
    }

    /// `moveSessionIds`: meetings to move into the group once it is created; `batch` when they come from
    /// selection mode, which then says how many moved and ends the mode.
    private void ShowGroupNameDialog(SessionGroup? editGroup, IReadOnlyList<string>? moveSessionIds, bool batch = false)
    {
        if (!IsAlive()) return;

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(10 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(ctx)
        {
            Hint = L.T("分组名称"),
            PlaceholderText = L.T("例如：项目周会、客户沟通"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var input = new TextInputEditText(inputLayout.Context!)
        {
            Text = editGroup?.Name ?? "",
            InputType = InputTypes.ClassText,
        };
        input.SetFilters([new InputFilterLengthFilter(80)]);
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        var errorText = new TextView(ctx)
        {
            TextSize = 12.5f,
            Visibility = ViewStates.Gone,
        };
        errorText.SetTextColor(new Color(ColorWarn));
        errorText.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };
        body.AddView(errorText);

        if (moveSessionIds is { Count: > 0 })
        {
            var helper = new TextView(ctx)
            {
                Text = L.T("新建后将会议移入此分组。"),
                TextSize = 12.5f,
            };
            helper.SetTextColor(new Color(ColorMuted));
            helper.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            };
            body.AddView(helper);
        }

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(editGroup == null ? L.T("新建分组") : L.T("重命名分组"))!
            .SetView(body)!
            .SetPositiveButton(editGroup == null ? L.T("创建分组") : L.T("保存"), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;

        activeDialog = dialog;

        // Override positive click after Show() so validation failures keep the dialog open inline.
        var saveBtn = dialog.GetButton((int)DialogButtonType.Positive);
        if (saveBtn != null)
        {
            saveBtn.Click += (_, _) =>
            {
                var value = input.Text?.Trim() ?? "";
                string? failure = value.Length == 0
                    ? L.T("请输入分组名称")
                    : Model.Store.Groups.Any(g =>
                        g.Id != editGroup?.Id && string.Equals(g.Name, value, StringComparison.OrdinalIgnoreCase))
                        ? L.T("分组名称已存在")
                        : null;

                if (failure == null)
                {
                    try
                    {
                        if (editGroup == null && batch && moveSessionIds is { Count: > 0 })
                        {
                            var created = Model.Store.CreateGroup(value);
                            dialog.Dismiss();
                            RunBatch(moveSessionIds, eligible => Model.Store.MoveToGroup(eligible, created.Id), "已移动 {0} 场会议");
                            RefreshAll();
                            return;
                        }
                        if (editGroup == null)
                        {
                            var moveId = moveSessionIds is { Count: > 0 } ? moveSessionIds[0] : null;
                            var created = Model.Store.CreateGroup(value, moveId);
                            if (moveId == null)
                                ShowToast(L.F("已创建分组「{0}」", created.Name));
                        }
                        else
                        {
                            Model.Store.RenameGroup(editGroup.Id, value);
                        }
                        dialog.Dismiss();
                        RefreshAll();
                        return;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                    {
                        failure = ex is IOException or UnauthorizedAccessException
                            ? L.T("保存失败，请检查数据目录的写入权限后重试。")
                            : L.T("会议或分组已变更，请重新选择。");
                    }
                }

                errorText.Text = failure;
                errorText.Visibility = ViewStates.Visible;
            };
        }
    }

    // MARK: Import Session Package (.zip / session.json) & Offline Media Import

    private static readonly object mediaImportGate = new();
    private static MediaImportState? activeMediaImport;
    private static event Action? MediaImportUpdated;
    private static event Action<string>? MediaImportCompleted;

    private static bool HasActiveMediaImport()
    {
        lock (mediaImportGate) return activeMediaImport != null;
    }

    private void OnImportMediaButtonClicked()
    {
        if (OnImportMediaClicked != null)
        {
            OnImportMediaClicked.Invoke();
            return;
        }
        LaunchImportMediaFlow();
    }

    private void LaunchImportMediaFlow()
    {
        if (!CheckCanImportMedia() || importMediaLauncher == null) return;

        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        intent.PutExtra(Intent.ExtraMimeTypes, new[] { "audio/*", "video/*" });

        try
        {
            importMediaLauncher.Launch(intent);
        }
        catch (ActivityNotFoundException)
        {
            ShowToast(L.T("无法打开文件选择器"));
        }
    }

    private void HandleOpenMediaResult(ActivityResult result)
    {
        if (result.ResultCode != (int)Android.App.Result.Ok) return;
        var uri = result.Data?.Data;
        if (uri == null || !CheckCanImportMedia()) return;
        BeginMediaImport(uri);
    }

    private bool CheckCanImportMedia()
    {
        if (!IsAlive()) return false;
        if (Model.IsListening)
        {
            ShowToast(L.T("请先结束当前会议再导入音视频"));
            return false;
        }
        if (MeetingForegroundService.IsBusy || HasActiveMediaImport())
        {
            ShowToast(L.T("当前有后台任务正在处理，请稍后再试"));
            return false;
        }
        if (!Model.ModelsReady)
        {
            ShowToast(L.T("请先完成识别模型下载"));
            if (Activity is MainActivity main) main.OpenSetup();
            else StartActivity(new Intent(RequireContext(), typeof(SetupActivity)));
            return false;
        }
        return true;
    }

    /// Entry point for external Android Share / Open-With intents routed from `MainActivity`.
    /// Takes ownership of `preopenedAfd` / `preopenedFd` and always closes them if rejected or after decoding completes.
    public void ImportSharedMedia(AssetFileDescriptor? preopenedAfd, ParcelFileDescriptor? preopenedFd, string title)
    {
        if (preopenedAfd == null && preopenedFd == null) return;
        if (!CheckCanImportMedia())
        {
            DisposeAfdQuietly(preopenedAfd);
            DisposeFdQuietly(preopenedFd);
            return;
        }
        BeginMediaImport(uri: null, preopenedAfd: preopenedAfd, preopenedFd: preopenedFd, preopenedTitle: title);
    }

    /// Entry point for shared Bilibili links (ACTION_SEND text/plain) or manually pasted Bilibili URLs.
    public void ImportBilibiliLink(string linkOrShareText)
    {
        if (!BilibiliAudio.TryExtractReference(linkOrShareText, out _))
        {
            ShowToast(L.T("未检测到有效的 B 站视频链接"));
            return;
        }
        if (!CheckCanImportMedia()) return;
        BeginMediaImport(uri: null, bilibiliLinkText: linkOrShareText.Trim());
    }

    private void ShowImportBilibiliLinkDialog()
    {
        if (!CheckCanImportMedia()) return;

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(12 * dp), (int)(20 * dp), (int)(4 * dp));

        var inputLayout = new TextInputLayout(ctx)
        {
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
            Hint = L.T("粘贴 B 站视频链接或分享文案"),
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var initialText = TryReadClipboardBilibiliLink(ctx) ?? "";
        var input = new TextInputEditText(inputLayout.Context!)
        {
            Text = initialText,
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine,
        };
        input.SetMinLines(2);
        input.SetMaxLines(4);
        if (initialText.Length > 0)
            input.SetSelection(initialText.Length);
        inputLayout.AddView(input);
        body.AddView(inputLayout);

        var errorText = new TextView(ctx)
        {
            TextSize = 12.5f,
            Visibility = ViewStates.Gone,
        };
        errorText.SetTextColor(new Color(ColorWarn));
        errorText.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };
        body.AddView(errorText);

        var helper = new TextView(ctx)
        {
            Text = L.T("支持 B 站公开视频链接、b23.tv 短链或直接从 B 站分享到会译。"),
            TextSize = 12.5f,
        };
        helper.SetTextColor(new Color(ColorMuted));
        helper.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };
        body.AddView(helper);

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("导入 B 站视频"))!
            .SetView(body)!
            .SetPositiveButton(L.T("开始导入"), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;

        activeDialog = dialog;

        var startBtn = dialog.GetButton((int)DialogButtonType.Positive);
        if (startBtn != null)
        {
            startBtn.Click += (_, _) =>
            {
                var value = input.Text?.Trim() ?? "";
                if (!BilibiliAudio.TryExtractReference(value, out _))
                {
                    errorText.Text = L.T("未检测到有效的 B 站视频链接");
                    errorText.Visibility = ViewStates.Visible;
                    return;
                }
                errorText.Visibility = ViewStates.Gone;
                HideKeyboard(input);
                dialog.Dismiss();
                ImportBilibiliLink(value);
            };
        }
    }

    private static string? TryReadClipboardBilibiliLink(Context ctx)
    {
        try
        {
            var clipboard = ctx.GetSystemService(Context.ClipboardService) as Android.Content.ClipboardManager;
            var clip = clipboard?.PrimaryClip;
            if (clip == null || clip.ItemCount <= 0) return null;
            var text = clip.GetItemAt(0)?.CoerceToText(ctx)?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text) && BilibiliAudio.TryExtractReference(text, out _))
                return text;
        }
        catch
        {
            // Clipboard access can be restricted when unfocused; ignore cleanly.
        }
        return null;
    }

    private static void DisposeAfdQuietly(AssetFileDescriptor? afd)
    {
        if (afd == null) return;
        try { afd.Close(); } catch { }
        try { afd.Dispose(); } catch { }
    }

    private static void DisposeFdQuietly(ParcelFileDescriptor? fd)
    {
        if (fd == null) return;
        try { fd.Close(); } catch { }
        try { fd.Dispose(); } catch { }
    }

    private void BeginMediaImport(
        Uri? uri,
        AssetFileDescriptor? preopenedAfd = null,
        ParcelFileDescriptor? preopenedFd = null,
        string? preopenedTitle = null,
        string? bilibiliLinkText = null)
    {
        if (Model.Settings.UseSonioxAsr)
        {
            activeDialog?.Dismiss();
            activeDialog = SonioxFileUi.Confirm(
                RequireContext(),
                onConfirmed: () => StartMediaImportTask(uri, preopenedAfd, preopenedFd, preopenedTitle, bilibiliLinkText),
                onCancelled: () =>
                {
                    DisposeAfdQuietly(preopenedAfd);
                    DisposeFdQuietly(preopenedFd);
                });
            return;
        }
        StartMediaImportTask(uri, preopenedAfd, preopenedFd, preopenedTitle, bilibiliLinkText);
    }

    private void StartMediaImportTask(
        Uri? uri,
        AssetFileDescriptor? preopenedAfd,
        ParcelFileDescriptor? preopenedFd,
        string? preopenedTitle,
        string? bilibiliLinkText)
    {
        var appCtx = RequireContext().ApplicationContext!;
        var previewTitle = !string.IsNullOrWhiteSpace(bilibiliLinkText)
            ? L.T("导入 B 站视频")
            : !string.IsNullOrWhiteSpace(preopenedTitle)
                ? preopenedTitle.Trim()
                : uri != null
                    ? AndroidMediaDecoder.ResolveTitle(appCtx, uri)
                    : L.T("导入音视频");
        var state = new MediaImportState(previewTitle);

        lock (mediaImportGate)
        {
            if (activeMediaImport != null)
            {
                state.DisposeCts();
                DisposeAfdQuietly(preopenedAfd);
                DisposeFdQuietly(preopenedFd);
                ShowToast(L.T("当前有后台任务正在处理，请稍后再试"));
                return;
            }
            activeMediaImport = state;
        }

        SyncMediaImportDialog();

        var ownedAfd = preopenedAfd;
        var ownedFd = preopenedFd;
        var model = Model;
        MeetingForegroundService.RunBackgroundTask(
            appCtx,
            !string.IsNullOrWhiteSpace(bilibiliLinkText) ? L.T("导入 B 站视频") : L.T("导入音视频"),
            async (fgsProgress, fgsToken) =>
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(fgsToken, state.Token);
                var ct = linkedCts.Token;
                var cacheDir = appCtx.CacheDir?.AbsolutePath ?? Path.GetTempPath();
                var tempWav = Path.Combine(cacheDir, $"huiyi-import-{Guid.NewGuid():N}.wav");
                string? tempDownloadedAudio = null;
                try
                {
                    ct.ThrowIfCancellationRequested();

                    var afdToOpen = Interlocked.Exchange(ref ownedAfd, null);
                    var fdToOpen = Interlocked.Exchange(ref ownedFd, null);

                    Session recognized;
                    double duration;

                    if (model.Settings.UseSonioxAsr)
                    {
                        var key = AIKey.Read(SonioxRecognizer.KeyId);
                        if (string.IsNullOrWhiteSpace(key))
                            throw new SonioxFileException(SonioxFileFailure.Configuration);

                        var templateId = model.TemplateFor(null).Id;
                        var vocabulary = model.Settings.GlossaryOn
                            ? new SpeechVocabulary(
                                model.Glossary.ActiveTerms(templateId, null),
                                text => model.Glossary.FixWithDetails(text, templateId, null))
                            : null;

                        var sonioxProgress = new InlineProgress<SonioxFileProgress>(p =>
                        {
                            state.Update(SonioxFileUi.Stage(p), indeterminate: true, progress: 0, model);
                            fgsProgress.Report(-1);
                        });

                        var resolvedTitle = previewTitle;
                        async Task<int> PrepareSonioxAudio(string wav, CancellationToken token)
                        {
                            if (!string.IsNullOrWhiteSpace(bilibiliLinkText))
                            {
                                state.Update(L.T("正在解析 B 站视频…"), indeterminate: true, progress: 0, model);
                                fgsProgress.Report(-1);

                                var downloadProgress = new InlineProgress<double>(value =>
                                {
                                    var clamped = Math.Clamp(value, 0.0, 1.0);
                                    state.Update(L.T("正在下载 B 站音频…"), indeterminate: false, progress: clamped, model);
                                    fgsProgress.Report(clamped);
                                });

                                var downloaded = await BilibiliAudio.DownloadAudioAsync(
                                    bilibiliLinkText,
                                    cacheDir,
                                    downloadProgress,
                                    token);
                                tempDownloadedAudio = downloaded.FilePath;
                                resolvedTitle = downloaded.Title;
                                state.SetTitle(resolvedTitle, model);
                                sonioxProgress.Report(new(SonioxFileStage.Preparing));

                                var samples = AndroidMediaDecoder.ExtractSonioxWave(downloaded.FilePath, wav, token);
                                try { File.Delete(downloaded.FilePath); } catch { }
                                tempDownloadedAudio = null;
                                return samples;
                            }

                            sonioxProgress.Report(new(SonioxFileStage.Preparing));
                            var (decodedTitle, sampleCount) = afdToOpen != null
                                ? AndroidMediaDecoder.ExtractSonioxWave(afdToOpen, previewTitle, wav, token)
                                : fdToOpen != null
                                    ? AndroidMediaDecoder.ExtractSonioxWave(fdToOpen, previewTitle, wav, token)
                                    : uri != null
                                        ? AndroidMediaDecoder.ExtractSonioxWave(appCtx, uri, wav, token)
                                        : throw new MediaImportException(MediaFailure.NoAudioTrack);
                            if (afdToOpen != null) DisposeFdQuietly(fdToOpen);
                            resolvedTitle = decodedTitle;
                            state.SetTitle(resolvedTitle, model);
                            return sampleCount;
                        }

                        recognized = await SonioxFileTranscription.RunAsync(
                            previewTitle,
                            PrepareSonioxAudio,
                            new SonioxAsyncClient(key),
                            () => true,
                            model.Settings.SonioxAsrLanguage,
                            vocabulary,
                            sonioxProgress,
                            ct,
                            saveAudioWavPath: tempWav);
                        if (!string.IsNullOrWhiteSpace(resolvedTitle))
                            recognized.Title = resolvedTitle;
                        duration = recognized.Duration.TotalSeconds;
                    }
                    else
                    {
                        string title;
                        double activeSec;
                        double lastActiveSec;

                        if (!string.IsNullOrWhiteSpace(bilibiliLinkText))
                        {
                            state.Update(L.T("正在解析 B 站视频…"), indeterminate: true, progress: 0, model);
                            fgsProgress.Report(-1);

                            var downloadProgress = new InlineProgress<double>(value =>
                            {
                                var clamped = Math.Clamp(value, 0.0, 1.0);
                                state.Update(L.T("正在下载 B 站音频…"), indeterminate: false, progress: clamped, model);
                                fgsProgress.Report(clamped);
                            });

                            var downloaded = await BilibiliAudio.DownloadAudioAsync(
                                bilibiliLinkText,
                                cacheDir,
                                downloadProgress,
                                ct);
                            tempDownloadedAudio = downloaded.FilePath;
                            state.SetTitle(downloaded.Title, model);
                            state.Update(L.T("正在解码音频…"), indeterminate: true, progress: 0, model);
                            fgsProgress.Report(-1);

                            (title, duration, activeSec, lastActiveSec) = AndroidMediaDecoder.DecodeToWav(
                                downloaded.FilePath,
                                downloaded.Title,
                                tempWav,
                                ct);
                            try { File.Delete(downloaded.FilePath); } catch { }
                            tempDownloadedAudio = null;
                        }
                        else
                        {
                            state.Update(L.T("正在准备识别模型…"), indeterminate: true, progress: 0, model);
                            fgsProgress.Report(-1);

                            // Stage 1: Decode the full audio track to a local 16 kHz mono WAV at full native speed
                            // and immediately close MediaCodec + source file descriptors before SenseVoice begins.
                            (title, duration, activeSec, lastActiveSec) = afdToOpen != null
                                ? AndroidMediaDecoder.DecodeToWav(afdToOpen, previewTitle, tempWav, ct)
                                : fdToOpen != null
                                    ? AndroidMediaDecoder.DecodeToWav(fdToOpen, previewTitle, tempWav, ct)
                                    : uri != null
                                        ? AndroidMediaDecoder.DecodeToWav(appCtx, uri, tempWav, ct)
                                        : throw new InvalidOperationException(L.T("文件没有可识别的音轨"));
                            if (afdToOpen != null) DisposeFdQuietly(fdToOpen);
                            state.SetTitle(title, model);

                            if (MediaImport.LooksPartiallyCached(duration, activeSec, lastActiveSec))
                            {
                                var shouldContinue = await ConfirmContinuePartiallyCachedAsync(model, duration, lastActiveSec, ct);
                                if (!shouldContinue)
                                {
                                    state.RequestCancel();
                                    throw new System.OperationCanceledException(ct);
                                }
                            }
                        }

                        if (!await model.EnsureEnginesAsync() || model.Recognizer == null)
                            throw new InvalidOperationException(L.T("识别模型加载失败"));
                        ct.ThrowIfCancellationRequested();

                        state.Update(L.T("正在识别音轨…"), indeterminate: false, progress: 0, model);
                        fgsProgress.Report(0);

                        var combinedProgress = new InlineProgress<double>(value =>
                        {
                            var clamped = Math.Clamp(value, 0.0, 1.0);
                            state.Update(L.T("正在识别音轨…"), indeterminate: false, progress: clamped, model);
                            fgsProgress.Report(clamped);
                        });

                        // Stage 2: Feed the already-decoded local WAV deterministically into MediaImport.
                        // Pass saveAudioWavPath: null because tempWav is already our complete local audio file.
                        using (var source = new Pcm16WavSource(tempWav))
                        {
                            recognized = await MediaImport.Recognize(
                                title,
                                duration,
                                source,
                                model.Recognizer,
                                model.Models,
                                model.Settings.SpeakerVoices,
                                combinedProgress,
                                ct,
                                saveAudioWavPath: null);
                        }
                    }

                    recognized.TemplateId = model.Settings.DefaultTemplateId;
                    ct.ThrowIfCancellationRequested();

                    var importedId = model.Store.Import(recognized);
                    if (File.Exists(tempWav) && new FileInfo(tempWav).Length > 44)
                    {
                        try
                        {
                            var archived = model.Store.ArchiveRecording(importedId, [tempWav], (folder, _) =>
                            {
                                var wave = Path.Combine(folder, "audio.wav");
                                try { File.Move(tempWav, wave); }
                                catch (IOException) { File.Copy(tempWav, wave); } // Across filesystems.
                                return wave;
                            });
                            if (archived != null) model.Store.SetHasAudio(importedId, true);
                        }
                        catch (Exception ex)
                        {
                            // Archiving failure never blocks an already-imported meeting.
                            Log.Debug($"import: audio archive skipped ({ex.GetType().Name})");
                        }
                    }
                    Log.Debug($"import: media completed ({duration:F1}s, {recognized.Lines.Count} lines)");
                    CompleteMediaImportSuccess(model, state, importedId, recognized.DisplayTitle);
                }
                catch (System.OperationCanceledException)
                {
                    Log.Debug("import: media canceled");
                    CompleteMediaImportOutcome(model, state, L.T("已取消导入"));
                }
                catch (Exception ex) when (state.IsCanceled || fgsToken.IsCancellationRequested)
                {
                    Log.Debug($"import: media canceled ({ex.GetType().Name})");
                    CompleteMediaImportOutcome(model, state, L.T("已取消导入"));
                }
                catch (Exception ex)
                {
                    Log.Debug($"import: media failed ({ex.GetType().Name})");
                    CompleteMediaImportOutcome(model, state, ResolveSafeImportErrorMessage(ex));
                }
                finally
                {
                    DisposeAfdQuietly(Interlocked.Exchange(ref ownedAfd, null));
                    DisposeFdQuietly(Interlocked.Exchange(ref ownedFd, null));
                    try { if (!string.IsNullOrEmpty(tempDownloadedAudio) && File.Exists(tempDownloadedAudio)) File.Delete(tempDownloadedAudio); } catch { }
                    try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
                    state.DisposeCts();
                }
            },
            onCancel: () =>
            {
                DisposeAfdQuietly(Interlocked.Exchange(ref ownedAfd, null));
                DisposeFdQuietly(Interlocked.Exchange(ref ownedFd, null));
                state.RequestCancel();
                CompleteMediaImportOutcome(model, state, L.T("已取消导入"));
            });
    }

    private Task<bool> ConfirmContinuePartiallyCachedAsync(
        AndroidAppModel model,
        double totalSeconds,
        double lastActiveSeconds,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var totalClock = TranscriptExport.Clock(totalSeconds);
        var activeClock = TranscriptExport.Clock(lastActiveSeconds);

        model.Ui(() =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }
            if (!IsAlive() || Activity is not { IsFinishing: false, IsDestroyed: false } act)
            {
                model.Say(L.F("检测到后半段纯静音（仅前 {0} 有声），建议先保存完整视频后再导入", activeClock));
                tcs.TrySetResult(true);
                return;
            }

            activeDialog?.Dismiss();
            var dialog = new MaterialAlertDialogBuilder(act)
                .SetTitle(L.T("视频可能未完整缓存"))!
                .SetMessage(L.F("检测到该音视频后半段为纯静音（总长 {0}，仅前 {1} 有声），可能是微信等应用尚未完整缓存原视频，建议先在原应用中「保存视频」到相册后再导入。", totalClock, activeClock))!
                .SetCancelable(false)!
                .SetPositiveButton(L.T("取消导入"), (_, _) => tcs.TrySetResult(false))!
                .SetNegativeButton(L.T("仅识别前段"), (_, _) => tcs.TrySetResult(true))!
                .Create();
            activeDialog = dialog;

            var reg = ct.Register(() => model.Ui(() =>
            {
                try { dialog.Dismiss(); } catch { }
                tcs.TrySetCanceled(ct);
            }));
            dialog.DismissEvent += (_, _) =>
            {
                reg.Dispose();
                if (ReferenceEquals(activeDialog, dialog)) activeDialog = null;
                // If dismissed unexpectedly (e.g. Activity destroyed), fail safe by canceling instead of hanging.
                tcs.TrySetResult(false);
            };
            dialog.Show();
        });

        return tcs.Task;
    }

    private static string ResolveSafeImportErrorMessage(Exception ex)
    {
        if (ex is SonioxFileException soniox)
            return SonioxFileUi.Failure(soniox);

        if (ex is BilibiliAudioException bili)
            return bili.Message;

        if (ex is System.Net.Http.HttpRequestException)
            return L.T("B 站音频下载失败，请检查网络后重试");

        if (ex is MediaImportException known)
            return known.Localized;

        if (ex is InvalidOperationException)
        {
            var msg = ex.Message;
            if (msg == L.T("文件没有可识别的音轨")
                || msg == L.T("文件中未识别到语音")
                || msg == L.T("无法解码该音视频文件")
                || msg == L.T("识别模型加载失败")
                || msg == L.T("语音检测模型加载失败")
                || msg.StartsWith(L.T("识别出错："), StringComparison.Ordinal))
            {
                return msg;
            }
        }

        if (ex is Java.IO.FileNotFoundException
            or FileNotFoundException
            or Java.Lang.SecurityException
            or UnauthorizedAccessException)
        {
            return L.T("无法读取所选文件，请重新选择");
        }

        return L.T("导入失败");
    }

    private static void CompleteMediaImportSuccess(
        AndroidAppModel model,
        MediaImportState state,
        string importedId,
        string displayTitle)
    {
        if (!state.TryMarkCompleted()) return;
        ClearActiveMediaImport(state);
        model.Ui(() =>
        {
            model.Say(L.F("已导入「{0}」", displayTitle));
            MediaImportUpdated?.Invoke();
            MediaImportCompleted?.Invoke(importedId);
        });
    }

    private static void CompleteMediaImportOutcome(
        AndroidAppModel model,
        MediaImportState state,
        string toastMessage)
    {
        if (!state.TryMarkCompleted()) return;
        ClearActiveMediaImport(state);
        model.Ui(() =>
        {
            model.Say(toastMessage);
            MediaImportUpdated?.Invoke();
        });
    }

    private static void ClearActiveMediaImport(MediaImportState state)
    {
        lock (mediaImportGate)
        {
            if (ReferenceEquals(activeMediaImport, state))
                activeMediaImport = null;
        }
    }

    private void OnMediaImportUpdated() => Model.Ui(() =>
    {
        if (IsAlive()) SyncMediaImportDialog();
    });

    private void OnMediaImportCompleted(string importedId) => Model.Ui(() =>
    {
        if (!IsAlive()) return;
        DismissMediaImportDialog();
        RevealImportedSession(importedId);
        StartActivity(SessionDetailActivity.CreateIntent(RequireContext(), importedId));
    });

    private void SyncMediaImportDialog()
    {
        if (!IsAlive()) return;

        MediaImportSnapshot? snapshot;
        lock (mediaImportGate)
        {
            snapshot = activeMediaImport?.Snapshot();
        }

        if (snapshot == null)
        {
            DismissMediaImportDialog();
            return;
        }

        EnsureMediaImportDialogCreated();
        if (mediaImportFileText != null) mediaImportFileText.Text = snapshot.FileTitle;
        if (mediaImportStatusText != null)
        {
            mediaImportStatusText.Text = snapshot.IsCanceling ? L.T("正在取消…") : snapshot.StatusText;
        }

        var permille = (int)Math.Round(Math.Clamp(snapshot.Progress, 0.0, 1.0) * 1000.0);
        if (mediaImportPercentText != null)
        {
            if (snapshot.IsIndeterminate)
            {
                mediaImportPercentText.Text = "";
                mediaImportPercentText.Visibility = ViewStates.Gone;
            }
            else
            {
                mediaImportPercentText.Text = $"{(int)Math.Round(Math.Clamp(snapshot.Progress, 0.0, 1.0) * 100.0)}%";
                mediaImportPercentText.Visibility = ViewStates.Visible;
            }
        }

        if (mediaImportProgressBar != null)
        {
            if (mediaImportProgressBar.Indeterminate != snapshot.IsIndeterminate)
            {
                // Material BaseProgressIndicator throws if Indeterminate changes while visible.
                mediaImportProgressBar.Visibility = ViewStates.Invisible;
                mediaImportProgressBar.Indeterminate = snapshot.IsIndeterminate;
                mediaImportProgressBar.Visibility = ViewStates.Visible;
            }
            if (!snapshot.IsIndeterminate)
            {
                mediaImportProgressBar.SetProgressCompat(permille, animated: permille > 0);
            }
        }

        if (mediaImportCancelBtn != null)
        {
            mediaImportCancelBtn.Enabled = !snapshot.IsCanceling;
            mediaImportCancelBtn.Text = L.T("取消");
        }
    }

    private void EnsureMediaImportDialogCreated()
    {
        if (mediaImportDialog is { IsShowing: true }) return;

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;

        var body = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(22 * dp), (int)(12 * dp), (int)(22 * dp), (int)(6 * dp));

        var fileText = new TextView(ctx)
        {
            TextSize = 14.5f,
        };
        fileText.SetSingleLine(true);
        fileText.Ellipsize = TextUtils.TruncateAt.Middle;
        fileText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        fileText.SetTextColor(new Color(ColorInk));
        body.AddView(fileText);

        var statusRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
        statusRow.SetGravity(GravityFlags.CenterVertical);
        statusRow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(12 * dp),
        };

        var statusText = new TextView(ctx)
        {
            TextSize = 13f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        statusText.SetTextColor(new Color(ColorMuted));
        statusRow.AddView(statusText);

        var percentText = new TextView(ctx)
        {
            TextSize = 13f,
            LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = (int)(12 * dp),
            },
        };
        percentText.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        percentText.SetTextColor(new Color(ColorPrimary));
        statusRow.AddView(percentText);
        body.AddView(statusRow);

        var progressBar = new LinearProgressIndicator(ctx)
        {
            Max = 1000,
            Indeterminate = true,
            TrackThickness = (int)(8 * dp),
            TrackCornerRadius = (int)(4 * dp),
            TrackColor = ColorPrimarySoft,
        };
        progressBar.SetIndicatorColor(ColorPrimary);
        progressBar.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };
        body.AddView(progressBar);

        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("导入音视频"))!
            .SetView(body)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetCancelable(false)!
            .Show()!;
        dialog.SetCanceledOnTouchOutside(false);

        var cancelBtn = dialog.GetButton((int)DialogButtonType.Negative);
        if (cancelBtn != null)
        {
            cancelBtn.Click += (_, _) =>
            {
                MediaImportState? current;
                lock (mediaImportGate) current = activeMediaImport;
                if (current == null)
                {
                    DismissMediaImportDialog();
                    return;
                }
                current.RequestCancel();
                SyncMediaImportDialog();
            };
        }

        mediaImportDialog = dialog;
        mediaImportFileText = fileText;
        mediaImportStatusText = statusText;
        mediaImportPercentText = percentText;
        mediaImportProgressBar = progressBar;
        mediaImportCancelBtn = cancelBtn;
    }

    private void DismissMediaImportDialog()
    {
        try { mediaImportDialog?.Dismiss(); } catch { }
        mediaImportDialog = null;
        mediaImportFileText = null;
        mediaImportStatusText = null;
        mediaImportPercentText = null;
        mediaImportProgressBar = null;
        mediaImportCancelBtn = null;
    }

    private void RevealImportedSession(string importedId)
    {
        if (archiveScope == ScopeArchived)
            archiveScope = ScopeActive;
        if (selectedGroupId != GroupFilterAll && selectedGroupId != GroupFilterUngrouped)
            selectedGroupId = GroupFilterAll;
        if (!string.IsNullOrEmpty(searchQuery))
        {
            searchQuery = "";
            if (searchInput != null)
            {
                suppressSearchChange = true;
                searchInput.Text = "";
                suppressSearchChange = false;
            }
            UpdateSearchClearVisibility();
        }

        var importedGroup = Model.Store.GroupOf(importedId) ?? "";
        expandedGroups[importedGroup] = true;
        RefreshAll();

        var index = currentItems.FindIndex(item => item is SessionCardItem card && card.Id == importedId);
        if (index >= 0)
            layoutManager?.ScrollToPositionWithOffset(index, 0);
    }

    private void LaunchImportPackagePicker()
    {
        if (!IsAlive() || isImportingPackage || importPackageLauncher == null) return;

        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType("*/*");
        intent.PutExtra(Intent.ExtraMimeTypes, new[] { "application/zip", "application/json", "*/*" });

        try
        {
            importPackageLauncher.Launch(intent);
        }
        catch (ActivityNotFoundException)
        {
            ShowToast(L.T("无法打开文件选择器"));
        }
    }

    private void HandleOpenDocumentResult(ActivityResult result)
    {
        if (result.ResultCode != (int)Android.App.Result.Ok) return;
        var uri = result.Data?.Data;
        if (uri == null) return;
        _ = ImportPackageFromUriAsync(uri);
    }

    private async Task ImportPackageFromUriAsync(Uri uri)
    {
        if (!IsAlive() || isImportingPackage) return;

        var appCtx = RequireContext().ApplicationContext!;
        var fileName = ResolveDocumentFileName(appCtx, uri);

        isImportingPackage = true;
        RenderLocalizedLabels();

        try
        {
            var ext = Path.GetExtension(fileName);
            if (!string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Unsupported session package format: {ext}");
            }

            var importedId = await Task.Run(() =>
            {
                using var input = appCtx.ContentResolver?.OpenInputStream(uri)
                    ?? throw new IOException("Unable to open selected document stream.");
                using var buffered = ReadBoundedPackageStream(input, MaxImportPackageBytes);
                return SessionPackage.ImportFromStream(Model.Store, buffered, fileName);
            });

            if (!IsAlive()) return;

            var imported = Model.Store.Snapshot(importedId);
            RevealImportedSession(importedId);

            ShowToast(L.F("已导入「{0}」", imported != null ? imported.DisplayTitle : fileName));
        }
        catch (InvalidDataException)
        {
            Log.Debug("import: invalid session package");
            if (IsAlive()) ShowToast(L.T("导入失败：请选择有效的 .zip 会话包或 session.json 文件"));
        }
        catch (Exception ex)
        {
            Log.Debug($"import: failed {ex.GetType().Name}");
            if (IsAlive()) ShowToast(L.T("导入失败"));
        }
        finally
        {
            isImportingPackage = false;
            if (IsAlive()) RenderLocalizedLabels();
        }
    }

    private static string ResolveDocumentFileName(Context ctx, Uri uri)
    {
        string? name = null;
        try
        {
            using var cursor = ctx.ContentResolver?.Query(uri, [IOpenableColumns.DisplayName], null, null, null);
            if (cursor != null && cursor.MoveToFirst())
            {
                var col = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (col >= 0 && !cursor.IsNull(col))
                    name = cursor.GetString(col);
            }
        }
        catch
        {
            // Fall back to URI segment inspection.
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            var segment = uri.LastPathSegment;
            if (!string.IsNullOrWhiteSpace(segment))
            {
                var slash = segment.LastIndexOf('/');
                name = slash >= 0 && slash + 1 < segment.Length ? segment[(slash + 1)..] : segment;
            }
        }

        name = string.IsNullOrWhiteSpace(name) ? "session" : name.Trim();

        if (string.IsNullOrEmpty(Path.GetExtension(name)))
        {
            var mime = ctx.ContentResolver?.GetType(uri)?.ToLowerInvariant() ?? "";
            if (mime.Contains("zip")) name += ".zip";
            else if (mime.Contains("json")) name += ".json";
        }

        return name;
    }

    private static MemoryStream ReadBoundedPackageStream(Stream input, int maxBytes)
    {
        var buffered = new MemoryStream();
        try
        {
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException("Session package exceeds maximum supported size.");
                buffered.Write(buffer, 0, read);
            }
            buffered.Position = 0;
            return buffered;
        }
        catch
        {
            buffered.Dispose();
            throw;
        }
    }

    // MARK: Helpers

    private void TryStoreAction(Action action, string? invalidOpFallback = null)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException) when (!string.IsNullOrEmpty(invalidOpFallback))
        {
            ShowToast(invalidOpFallback!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            ShowStoreActionError(ex);
        }
    }

    private void ShowStoreActionError(Exception ex)
    {
        var msg = ex is IOException or UnauthorizedAccessException
            ? L.T("保存失败，请检查数据目录的写入权限后重试。")
            : L.T("会议或分组已变更，请重新选择。");
        ShowToast(msg);
    }

    private void CancelPendingRunnables()
    {
        CancelSearchDebounce();
        CancelStoreRefresh();
    }

    private void CancelSearchDebounce()
    {
        if (searchDebounceRunnable == null) return;
        uiHandler.RemoveCallbacks(searchDebounceRunnable);
        searchDebounceRunnable = null;
    }

    private void CancelStoreRefresh()
    {
        if (storeRefreshRunnable == null) return;
        uiHandler.RemoveCallbacks(storeRefreshRunnable);
        storeRefreshRunnable = null;
    }

    private void HideKeyboard(View target)
    {
        var imm = Context?.GetSystemService(Context.InputMethodService) as InputMethodManager;
        imm?.HideSoftInputFromWindow(target.WindowToken, HideSoftInputFlags.None);
    }

    private void ShowToast(string message)
    {
        if (!IsAlive() || string.IsNullOrWhiteSpace(message)) return;
        Toast.MakeText(RequireContext(), message, ToastLength.Long)?.Show();
    }

    private static string LocalizedWhen(DateTime localStart)
    {
        var culture = CultureInfo.GetCultureInfo(L.Language);
        if (L.Language is "zh-CN" or "zh-TW")
        {
            var pattern = localStart.Year == DateTime.Now.Year ? "M月d日 HH:mm" : "yyyy年M月d日 HH:mm";
            return localStart.ToString(pattern, culture);
        }
        return localStart.ToString("g", culture);
    }

    // MARK: Inner Types

    private interface IRecordsListItem
    {
        string ItemKey { get; }
    }

    private sealed record GroupHeaderItem(
        string GroupId,
        string Name,
        int Count,
        bool IsExpanded,
        bool IsCustom,
        string Language) : IRecordsListItem
    {
        public string ItemKey => "group:" + GroupId;
    }

    private sealed record SessionCardItem(
        string Id,
        string Title,
        string Meta,
        string Preview,
        string? GroupName,
        bool IsLive,
        bool IsArchived,
        string Language,
        bool ShowCheck = false,
        bool IsChecked = false) : IRecordsListItem
    {
        public string ItemKey => "session:" + Id;

        public bool Equals(SessionCardItem? other)
        {
            if (other is null) return false;
            return Id == other.Id
                && Title == other.Title
                && Meta == other.Meta
                && Preview == other.Preview
                && GroupName == other.GroupName
                && IsLive == other.IsLive
                && IsArchived == other.IsArchived
                && Language == other.Language
                && ShowCheck == other.ShowCheck
                && IsChecked == other.IsChecked;
        }

        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(Id);
            hc.Add(Title);
            hc.Add(Meta);
            hc.Add(Preview);
            hc.Add(GroupName);
            hc.Add(IsLive);
            hc.Add(IsArchived);
            hc.Add(Language);
            hc.Add(ShowCheck);
            hc.Add(IsChecked);
            return hc.ToHashCode();
        }
    }

    private sealed class SessionCardAdapter(
        Action<SessionCardItem> onCardClick,
        Action<View, SessionCardItem> onMoreClick,
        Action<SessionCardItem> onCardLongClick,
        Action<GroupHeaderItem> onGroupClick,
        Action<View, GroupHeaderItem> onGroupMoreClick) : RecyclerView.Adapter
    {
        private const int ViewTypeGroup = 0;
        private const int ViewTypeSession = 1;

        private List<IRecordsListItem> items = [];

        public override int ItemCount => items.Count;

        public override int GetItemViewType(int position) =>
            items[position] is GroupHeaderItem ? ViewTypeGroup : ViewTypeSession;

        public void Submit(List<IRecordsListItem> next)
        {
            var diff = DiffUtil.CalculateDiff(new CardDiffCallback(items, next));
            items = next;
            diff.DispatchUpdatesTo(this);
        }

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            if (viewType == ViewTypeGroup)
            {
                return GroupHeaderViewHolder.Create(
                    parent,
                    pos => { if (pos >= 0 && pos < items.Count && items[pos] is GroupHeaderItem h) onGroupClick(h); },
                    (anchor, pos) => { if (pos >= 0 && pos < items.Count && items[pos] is GroupHeaderItem h) onGroupMoreClick(anchor, h); });
            }

            var view = LayoutInflater.From(parent.Context)!.Inflate(Resource.Layout.item_session_card, parent, false)!;
            return new CardViewHolder(
                view,
                pos => { if (pos >= 0 && pos < items.Count && items[pos] is SessionCardItem c) onCardClick(c); },
                (anchor, pos) => { if (pos >= 0 && pos < items.Count && items[pos] is SessionCardItem c) onMoreClick(anchor, c); },
                pos => { if (pos >= 0 && pos < items.Count && items[pos] is SessionCardItem c) onCardLongClick(c); });
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            if (position < 0 || position >= items.Count) return;
            if (holder is GroupHeaderViewHolder gh && items[position] is GroupHeaderItem header)
            {
                gh.Bind(header);
            }
            else if (holder is CardViewHolder vh && items[position] is SessionCardItem card)
            {
                vh.Bind(card);
            }
        }

        private sealed class GroupHeaderViewHolder : RecyclerView.ViewHolder
        {
            private readonly ImageView chevron;
            private readonly ImageView folderIcon;
            private readonly TextView nameText;
            private readonly TextView countBadge;
            private readonly ImageButton moreBtn;

            private GroupHeaderViewHolder(
                View itemView,
                ImageView chevron,
                ImageView folderIcon,
                TextView nameText,
                TextView countBadge,
                ImageButton moreBtn,
                Action<int> onClick,
                Action<View, int> onMoreClick)
                : base(itemView)
            {
                this.chevron = chevron;
                this.folderIcon = folderIcon;
                this.nameText = nameText;
                this.countBadge = countBadge;
                this.moreBtn = moreBtn;

                itemView.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onClick(pos);
                };
                moreBtn.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onMoreClick(moreBtn, pos);
                };
            }

            public static GroupHeaderViewHolder Create(ViewGroup parent, Action<int> onClick, Action<View, int> onMoreClick)
            {
                var ctx = parent.Context!;
                var dp = ctx.Resources!.DisplayMetrics!.Density;
                int Dp(float v) => (int)Math.Round(v * dp);

                var row = new LinearLayout(ctx)
                {
                    Orientation = Orientation.Horizontal,
                    Clickable = true,
                    Focusable = true,
                    LayoutParameters = new RecyclerView.LayoutParams(
                        ViewGroup.LayoutParams.MatchParent,
                        ViewGroup.LayoutParams.WrapContent)
                    {
                        TopMargin = Dp(4),
                        BottomMargin = Dp(6),
                    },
                };
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(Dp(12), Dp(10), Dp(8), Dp(10));
                var bg = LiveNotesViewBuilder.MakeRounded(AppColors.Surface(ctx), 12 * dp);
                bg.SetStroke(Math.Max(1, Dp(1)), new Color(ColorLine));
                row.Background = bg;

                var chevron = new ImageView(ctx)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(16), Dp(16)) { RightMargin = Dp(6) },
                };
                chevron.SetColorFilter(new Color(ColorMuted));
                row.AddView(chevron);

                var folder = new ImageView(ctx)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(17), Dp(17)) { RightMargin = Dp(8) },
                };
                folder.SetImageResource(Resource.Drawable.ic_records_folder);
                folder.SetColorFilter(new Color(ColorPrimary));
                row.AddView(folder);

                var nameTv = new TextView(ctx)
                {
                    TextSize = 14f,
                    Ellipsize = TextUtils.TruncateAt.End,
                    LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
                };
                nameTv.SetSingleLine(true);
                nameTv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                nameTv.SetTextColor(new Color(ColorInk));
                row.AddView(nameTv);

                var countTv = new TextView(ctx)
                {
                    TextSize = 11.5f,
                    LayoutParameters = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.WrapContent,
                        ViewGroup.LayoutParams.WrapContent)
                    {
                        LeftMargin = Dp(8),
                        RightMargin = Dp(4),
                    },
                };
                countTv.SetPadding(Dp(8), Dp(2), Dp(8), Dp(2));
                countTv.SetTextColor(new Color(ColorMuted));
                countTv.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
                row.AddView(countTv);

                var more = new ImageButton(ctx)
                {
                    LayoutParameters = new LinearLayout.LayoutParams(Dp(32), Dp(32)),
                };
                more.SetBackgroundColor(Color.Transparent);
                more.SetImageResource(Resource.Drawable.ic_more_vert);
                more.SetColorFilter(new Color(ColorMuted));
                more.SetPadding(Dp(6), Dp(6), Dp(6), Dp(6));
                more.SetScaleType(ImageView.ScaleType.FitCenter);
                row.AddView(more);

                return new GroupHeaderViewHolder(row, chevron, folder, nameTv, countTv, more, onClick, onMoreClick);
            }

            public void Bind(GroupHeaderItem item)
            {
                chevron.SetImageResource(item.IsExpanded ? Resource.Drawable.ic_chevron_down : Resource.Drawable.ic_chevron_right);
                folderIcon.SetColorFilter(new Color(item.IsCustom ? ColorPrimary : ColorMuted));
                nameText.Text = item.Name;
                countBadge.Text = item.Count.ToString(CultureInfo.InvariantCulture);
                moreBtn.Visibility = item.IsCustom ? ViewStates.Visible : ViewStates.Gone;
                moreBtn.ContentDescription = L.T("重命名分组");
            }
        }

        private sealed class CardViewHolder : RecyclerView.ViewHolder
        {
            private readonly MaterialCardView card;
            private readonly CheckBox checkBox;
            private readonly TextView titleText;
            private readonly TextView metaText;
            private readonly ImageButton moreBtn;
            private readonly TextView previewText;
            private readonly LinearLayout badgesRow;
            private readonly LinearLayout liveBadge;
            private readonly View liveDot;
            private readonly TextView liveText;
            private readonly TextView groupBadge;
            private readonly TextView archivedBadge;

            public CardViewHolder(
                View itemView,
                Action<int> onPosClick,
                Action<View, int> onMorePosClick,
                Action<int> onPosLongClick)
                : base(itemView)
            {
                card = itemView.FindViewById<MaterialCardView>(Resource.Id.sessionCard)!;
                checkBox = itemView.FindViewById<CheckBox>(Resource.Id.sessionCardCheck)!;
                titleText = itemView.FindViewById<TextView>(Resource.Id.sessionCardTitle)!;
                metaText = itemView.FindViewById<TextView>(Resource.Id.sessionCardMeta)!;
                moreBtn = itemView.FindViewById<ImageButton>(Resource.Id.sessionCardMoreBtn)!;
                previewText = itemView.FindViewById<TextView>(Resource.Id.sessionCardPreview)!;
                badgesRow = itemView.FindViewById<LinearLayout>(Resource.Id.sessionCardBadgesRow)!;
                liveBadge = itemView.FindViewById<LinearLayout>(Resource.Id.sessionCardLiveBadge)!;
                liveDot = itemView.FindViewById<View>(Resource.Id.sessionCardLiveDot)!;
                liveText = itemView.FindViewById<TextView>(Resource.Id.sessionCardLiveText)!;
                groupBadge = itemView.FindViewById<TextView>(Resource.Id.sessionCardGroupBadge)!;
                archivedBadge = itemView.FindViewById<TextView>(Resource.Id.sessionCardArchivedBadge)!;

                var dp = itemView.Resources!.DisplayMetrics!.Density;
                liveBadge.Background = LiveNotesViewBuilder.MakeRounded(ColorOnAirSoft, 10 * dp);
                liveDot.Background = LiveNotesViewBuilder.MakeCircle(ColorOnAir);
                groupBadge.Background = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 10 * dp);
                archivedBadge.Background = LiveNotesViewBuilder.MakeRounded(ColorTabTrack, 10 * dp);

                card.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onPosClick(pos);
                };

                card.LongClick += (_, args) =>
                {
                    var pos = BindingAdapterPosition;
                    args.Handled = pos != RecyclerView.NoPosition;
                    if (args.Handled) onPosLongClick(pos);
                };

                moreBtn.Click += (_, _) =>
                {
                    var pos = BindingAdapterPosition;
                    if (pos != RecyclerView.NoPosition) onMorePosClick(moreBtn, pos);
                };
            }

            public void Bind(SessionCardItem item)
            {
                checkBox.Visibility = item.ShowCheck ? ViewStates.Visible : ViewStates.Gone;
                checkBox.Checked = item.IsChecked;
                titleText.Text = item.Title;
                metaText.Text = item.Meta;
                moreBtn.ContentDescription = L.T("更多操作");

                if (!string.IsNullOrWhiteSpace(item.Preview))
                {
                    previewText.Text = item.Preview;
                    previewText.Visibility = ViewStates.Visible;
                }
                else
                {
                    previewText.Text = "";
                    previewText.Visibility = ViewStates.Gone;
                }

                liveText.Text = L.T("收听中");
                liveBadge.Visibility = item.IsLive ? ViewStates.Visible : ViewStates.Gone;

                if (!string.IsNullOrEmpty(item.GroupName))
                {
                    groupBadge.Text = item.GroupName;
                    groupBadge.Visibility = ViewStates.Visible;
                }
                else
                {
                    groupBadge.Text = "";
                    groupBadge.Visibility = ViewStates.Gone;
                }

                archivedBadge.Text = L.T("已归档");
                archivedBadge.Visibility = item.IsArchived ? ViewStates.Visible : ViewStates.Gone;

                var anyBadge = item.IsLive || !string.IsNullOrEmpty(item.GroupName) || item.IsArchived;
                badgesRow.Visibility = anyBadge ? ViewStates.Visible : ViewStates.Gone;

                var dp = ItemView.Resources!.DisplayMetrics!.Density;
                card.StrokeColor = item.IsChecked ? ColorPrimary : (item.IsLive ? ColorOnAir : ColorLine);
                card.StrokeWidth = (int)Math.Max(1, (item.IsChecked || item.IsLive ? 1.5f : 1f) * dp);
            }
        }

        private sealed class CardDiffCallback(List<IRecordsListItem> oldList, List<IRecordsListItem> newList)
            : DiffUtil.Callback
        {
            public override int OldListSize => oldList.Count;
            public override int NewListSize => newList.Count;

            public override bool AreItemsTheSame(int oldItemPosition, int newItemPosition) =>
                oldList[oldItemPosition].ItemKey == newList[newItemPosition].ItemKey;

            public override bool AreContentsTheSame(int oldItemPosition, int newItemPosition) =>
                Equals(oldList[oldItemPosition], newList[newItemPosition]);
        }
    }

    /// Back while meetings are selected leaves selection mode instead of leaving the screen.
    private sealed class SelectionBackCallback(RecordsFragment owner) : AndroidX.Activity.OnBackPressedCallback(false)
    {
        public override void HandleOnBackPressed() => owner.SetMergeMode(false);
    }

    private sealed class OpenDocumentResultCallback(RecordsFragment owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            if (result is ActivityResult activityResult)
                owner.HandleOpenDocumentResult(activityResult);
        }
    }

    private sealed class OpenMediaResultCallback(RecordsFragment owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            if (result is ActivityResult activityResult)
                owner.HandleOpenMediaResult(activityResult);
        }
    }

    private sealed class InlineProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed record MediaImportSnapshot(
        string FileTitle,
        string StatusText,
        bool IsIndeterminate,
        double Progress,
        bool IsCanceling);

    private sealed class MediaImportState(string fileTitle)
    {
        private readonly object gate = new();
        private readonly object ctsGate = new();
        private readonly CancellationTokenSource cts = new();
        private string fileTitle = fileTitle;
        private string statusText = L.T("正在准备识别模型…");
        private bool isIndeterminate = true;
        private double progress;
        private bool isCanceling;
        private bool ctsDisposed;
        private int completedFlag;
        private long lastUiNotifyMs;
        private int lastNotifiedPercent = -1;

        public CancellationToken Token => cts.Token;
        public bool IsCanceled { get { lock (gate) return isCanceling; } }

        public void SetTitle(string nextTitle, AndroidAppModel model)
        {
            if (string.IsNullOrWhiteSpace(nextTitle)) return;
            lock (gate)
            {
                if (fileTitle == nextTitle) return;
                fileTitle = nextTitle;
            }
            model.Ui(() => MediaImportUpdated?.Invoke());
        }

        public void Update(string nextStatus, bool indeterminate, double progress, AndroidAppModel model)
        {
            bool shouldNotify;
            lock (gate)
            {
                var modeChanged = isIndeterminate != indeterminate || statusText != nextStatus;
                statusText = nextStatus;
                isIndeterminate = indeterminate;
                this.progress = progress;

                var pct = indeterminate ? -1 : (int)Math.Round(Math.Clamp(progress, 0.0, 1.0) * 100.0);
                var now = SystemClock.ElapsedRealtime();
                shouldNotify = modeChanged
                    || pct != lastNotifiedPercent
                    || now - lastUiNotifyMs >= 150;
                if (shouldNotify)
                {
                    lastUiNotifyMs = now;
                    lastNotifiedPercent = pct;
                }
            }
            if (shouldNotify)
            {
                model.Ui(() => MediaImportUpdated?.Invoke());
            }
        }

        public void RequestCancel()
        {
            lock (gate)
            {
                isCanceling = true;
            }
            lock (ctsGate)
            {
                if (!ctsDisposed)
                {
                    try { cts.Cancel(); } catch { }
                }
            }
        }

        public bool TryMarkCompleted() => Interlocked.Exchange(ref completedFlag, 1) == 0;

        public void DisposeCts()
        {
            lock (ctsGate)
            {
                if (ctsDisposed) return;
                ctsDisposed = true;
                cts.Dispose();
            }
        }

        public MediaImportSnapshot Snapshot()
        {
            lock (gate)
            {
                return new MediaImportSnapshot(fileTitle, statusText, isIndeterminate, progress, isCanceling);
            }
        }
    }
}
