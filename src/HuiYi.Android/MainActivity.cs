using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using Android.Util;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.BottomNavigation;
using HuiYi.App.Core;
using HuiYi.App.Platform;
using HuiYi.App.UI;
using HuiYi.Localization;
using HuiYi.Speech;
using Fragment = AndroidX.Fragment.App.Fragment;

namespace HuiYi.App;

[Activity(
    Name = "io.github.lingyichen.huiyi.MainActivity",
    MainLauncher = true,
    Exported = true,
    LaunchMode = LaunchMode.SingleTask,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[IntentFilter(
    [Intent.ActionSend],
    Categories = [Intent.CategoryDefault],
    DataMimeTypes = ["audio/*", "video/*", "application/ogg", "text/plain"])]
[IntentFilter(
    [Intent.ActionView],
    Categories = [Intent.CategoryDefault],
    DataSchemes = [ContentResolver.SchemeContent, ContentResolver.SchemeFile],
    DataMimeTypes = ["audio/*", "video/*", "application/ogg"])]
[MetaData("android.app.shortcuts", Resource = "@xml/shortcuts")]
public sealed class MainActivity : AppCompatActivity
{
    public const string ActionStartMeeting = "io.github.lingyichen.huiyi.ACTION_START_MEETING";
    public const string ActionOpenRecords = "io.github.lingyichen.huiyi.ACTION_OPEN_RECORDS";

    private const string StateSelectedTab = "selected_tab";
    private const string StateSetupLaunched = "setup_launched";

    private View? rootLayout;
    private View? topBar;
    private View? topBarDivider;
    private View? tabContainer;
    private View? bottomNavDivider;
    private TextView? toolbarTitle;
    private BottomNavigationView? bottomNav;
    private ActivityResultLauncher? setupLauncher;
    private EdgeToEdgeInsetsListener? insetsListener;
    private int currentTabId = Resource.Id.nav_meeting;
    private bool setupLaunched;
    private bool isResumed;
    private AssetFileDescriptor? pendingSharedAfd;
    private ParcelFileDescriptor? pendingSharedFd;
    private string? pendingSharedTitle;
    private string? pendingSharedBilibiliText;
    private AndroidX.AppCompat.App.AlertDialog? updateDialog;
    private static bool keyStoreSelfTested;
    private static bool startupUpdateChecked;

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_main);

        setupLauncher = RegisterForActivityResult(
            new ActivityResultContracts.StartActivityForResult(),
            new SetupResultCallback(this));

        rootLayout = FindViewById<View>(Resource.Id.rootLayout);
        topBar = FindViewById<View>(Resource.Id.topBar);
        topBarDivider = FindViewById<View>(Resource.Id.topBarDivider);
        toolbarTitle = FindViewById<TextView>(Resource.Id.toolbarTitle);
        tabContainer = FindViewById<View>(Resource.Id.tabContainer);
        bottomNavDivider = FindViewById<View>(Resource.Id.bottomNavDivider);
        bottomNav = FindViewById<BottomNavigationView>(Resource.Id.bottomNav);

        if (rootLayout != null)
        {
            insetsListener = new EdgeToEdgeInsetsListener(this, topBar, tabContainer, bottomNav);
            ViewCompat.SetOnApplyWindowInsetsListener(rootLayout, insetsListener);
            ViewCompat.RequestApplyInsets(rootLayout);
        }

        if (savedInstanceState != null)
        {
            currentTabId = savedInstanceState.GetInt(StateSelectedTab, Resource.Id.nav_meeting);
            setupLaunched = savedInstanceState.GetBoolean(StateSetupLaunched, false);
        }

        if (bottomNav != null)
        {
            bottomNav.SelectedItemId = currentTabId;
            bottomNav.ItemSelected += OnNavItemSelected;
        }

        L.Changed += OnLanguageChanged;
        Model.StateChanged += OnModelStateChanged;
        Model.MeetingEnded += OnMeetingEnded;
        Model.Toast += OnModelToast;
        ApplyLanguage();
        if (SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer) == null)
        {
            ShowTab(currentTabId);
        }
        CoordinateChrome();
        RunKeyStoreSelfTestOnce();
        Log.Debug($"main: ready models={(Model.Models.Ready ? "ready" : "missing")} ai={Model.Ai.State}");

        if (!setupLaunched && (!Model.Settings.OnboardingDone || !Model.Models.Ready))
        {
            setupLaunched = true;
            OpenSetup();
        }
        else
        {
            ScheduleStartupUpdateCheckOnce();
        }

        if (savedInstanceState == null)
        {
            HandleLaunchIntent(Intent);
        }
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent != null) Intent = intent;
        HandleLaunchIntent(intent);
    }

    private void HandleLaunchIntent(Intent? intent)
    {
        var action = intent?.Action;
        if (string.IsNullOrEmpty(action)) return;

        if (action == ActionOpenRecords)
        {
            SelectTab(Resource.Id.nav_records);
            intent?.SetAction(null);
            return;
        }

        if (action == ActionStartMeeting)
        {
            intent?.SetAction(null);
            SelectTab(Resource.Id.nav_meeting);
            if (Model.IsListening) return;
            if (!Model.Settings.OnboardingDone || !Model.Models.Ready)
            {
                if (!setupLaunched)
                {
                    setupLaunched = true;
                    OpenSetup();
                }
                return;
            }
            if (!SupportFragmentManager.IsDestroyed)
            {
                SupportFragmentManager.ExecutePendingTransactions();
                if (SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer) is LiveFragment live)
                {
                    live.TriggerQuickStart();
                }
            }
            return;
        }

        if (action is Intent.ActionSend or Intent.ActionView)
        {
            HandleIncomingMediaIntent(intent!);
        }
    }

    private void HandleIncomingMediaIntent(Intent intent)
    {
        var uri = ExtractSharedMediaUri(intent);
        var sharedText = ExtractSharedText(intent);
        // Consume immediately so rotation or Activity recreation never re-imports the same shared item.
        intent.SetAction(null);
        intent.SetData(null);
        intent.RemoveExtra(Intent.ExtraStream);
        intent.RemoveExtra(Intent.ExtraText);
        intent.RemoveExtra(Intent.ExtraSubject);
        intent.ClipData = null;

        if (uri == null && !string.IsNullOrWhiteSpace(sharedText))
        {
            if (!BilibiliAudio.TryExtractReference(sharedText, out _))
            {
                Model.Say(L.T("未检测到有效的 B 站视频链接"));
                return;
            }

            if (Model.IsListening)
            {
                Model.Say(L.T("请先结束当前会议再导入音视频"));
                return;
            }

            if (!Model.Settings.OnboardingDone || !Model.Models.Ready)
            {
                Model.Say(L.T("请先完成识别模型下载"));
                if (!setupLaunched)
                {
                    setupLaunched = true;
                    OpenSetup();
                }
                return;
            }

            ClearPendingSharedMedia();
            pendingSharedBilibiliText = sharedText;
            TryDispatchPendingSharedMedia();
            return;
        }

        if (uri == null || !IsAllowedExternalMediaUri(uri))
        {
            Model.Say(L.T("无法读取所选文件，请重新选择"));
            return;
        }

        if (Model.IsListening)
        {
            Model.Say(L.T("请先结束当前会议再导入音视频"));
            return;
        }

        if (!Model.Settings.OnboardingDone || !Model.Models.Ready)
        {
            Model.Say(L.T("请先完成识别模型下载"));
            if (!setupLaunched)
            {
                setupLaunched = true;
                OpenSetup();
            }
            return;
        }

        // Open the descriptor immediately while the Activity holds the temporary URI grant
        // so OEM ROMs (MIUI/HyperOS, etc.) cannot revoke permission before background decoding starts.
        AssetFileDescriptor? afd = null;
        ParcelFileDescriptor? fd = null;
        var title = L.T("导入音视频");
        try
        {
            title = AndroidMediaDecoder.ResolveTitle(this, uri);
            afd = ContentResolver?.OpenAssetFileDescriptor(uri, "r");
            if (afd == null)
                fd = ContentResolver?.OpenFileDescriptor(uri, "r");
        }
        catch (Exception ex)
        {
            Log.Debug($"share: open failed ({ex.GetType().Name})");
        }

        if (afd == null && fd == null)
        {
            Model.Say(L.T("无法读取所选文件，请重新选择"));
            return;
        }

        ClearPendingSharedMedia();
        pendingSharedAfd = afd;
        pendingSharedFd = fd;
        pendingSharedTitle = title;
        TryDispatchPendingSharedMedia();
    }

    /// Dispatches a queued shared media import once the Activity is resumed and FragmentManager
    /// state is unlocked (OnNewIntent runs while IsStateSaved == true after returning from WeChat).
    private void TryDispatchPendingSharedMedia()
    {
        if (pendingSharedAfd == null && pendingSharedFd == null && string.IsNullOrWhiteSpace(pendingSharedBilibiliText)) return;
        if (!isResumed || IsDestroyed || IsFinishing || SupportFragmentManager.IsDestroyed || SupportFragmentManager.IsStateSaved)
            return;

        var afd = pendingSharedAfd;
        var fd = pendingSharedFd;
        var title = pendingSharedTitle ?? L.T("导入音视频");
        var bilibiliText = pendingSharedBilibiliText;
        pendingSharedAfd = null;
        pendingSharedFd = null;
        pendingSharedTitle = null;
        pendingSharedBilibiliText = null;

        SelectTab(Resource.Id.nav_records);
        if (SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer) is not RecordsFragment)
        {
            currentTabId = Resource.Id.nav_records;
            ShowTab(Resource.Id.nav_records);
            CoordinateChrome();
        }
        SupportFragmentManager.ExecutePendingTransactions();

        if (SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer) is RecordsFragment records)
        {
            if (!string.IsNullOrWhiteSpace(bilibiliText))
                records.ImportBilibiliLink(bilibiliText);
            else
                records.ImportSharedMedia(afd, fd, title);
        }
        else
        {
            try { afd?.Close(); } catch { }
            try { afd?.Dispose(); } catch { }
            try { fd?.Close(); } catch { }
            try { fd?.Dispose(); } catch { }
        }
    }

    private void ClearPendingSharedMedia()
    {
        try { pendingSharedAfd?.Close(); } catch { }
        try { pendingSharedAfd?.Dispose(); } catch { }
        try { pendingSharedFd?.Close(); } catch { }
        try { pendingSharedFd?.Dispose(); } catch { }
        pendingSharedAfd = null;
        pendingSharedFd = null;
        pendingSharedTitle = null;
        pendingSharedBilibiliText = null;
    }

    private static string? ExtractSharedText(Intent intent)
    {
        if (intent.Action != Intent.ActionSend) return null;
        var extraText = intent.GetStringExtra(Intent.ExtraText);
        if (!string.IsNullOrWhiteSpace(extraText)) return extraText.Trim();
        var clipText = intent.ClipData is { ItemCount: > 0 } clip ? clip.GetItemAt(0)?.Text?.ToString() : null;
        if (!string.IsNullOrWhiteSpace(clipText)) return clipText.Trim();
        var subject = intent.GetStringExtra(Intent.ExtraSubject);
        return !string.IsNullOrWhiteSpace(subject) ? subject.Trim() : null;
    }

    private static Android.Net.Uri? ExtractSharedMediaUri(Intent intent)
    {
        if (intent.Action == Intent.ActionSend)
        {
            Android.Net.Uri? extra = null;
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                extra = intent.GetParcelableExtra(Intent.ExtraStream, Java.Lang.Class.FromType(typeof(Android.Net.Uri))) as Android.Net.Uri;
            }
            else
            {
#pragma warning disable CA1422
                extra = intent.GetParcelableExtra(Intent.ExtraStream) as Android.Net.Uri;
#pragma warning restore CA1422
            }
            if (extra != null) return extra;
            return intent.ClipData is { ItemCount: > 0 } sendClip ? sendClip.GetItemAt(0)?.Uri : null;
        }

        if (intent.Action == Intent.ActionView)
        {
            if (intent.Data != null) return intent.Data;
            return intent.ClipData is { ItemCount: > 0 } viewClip ? viewClip.GetItemAt(0)?.Uri : null;
        }

        return null;
    }

    private bool IsAllowedExternalMediaUri(Android.Net.Uri uri)
    {
        var scheme = uri.Scheme;
        if (string.Equals(scheme, ContentResolver.SchemeContent, StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.Equals(scheme, ContentResolver.SchemeFile, StringComparison.OrdinalIgnoreCase))
            return false;

        var rawPath = uri.Path;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        try
        {
            var canonical = new Java.IO.File(rawPath).CanonicalPath;
            var privateRoot = ApplicationInfo?.DataDir is { Length: > 0 } dir
                ? new Java.IO.File(dir).CanonicalPath
                : null;
            if (!string.IsNullOrEmpty(privateRoot)
                && (canonical.Equals(privateRoot, StringComparison.Ordinal)
                    || canonical.StartsWith(privateRoot + "/", StringComparison.Ordinal)))
            {
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void OpenSetup()
    {
        var intent = new Intent(this, typeof(SetupActivity));
        if (setupLauncher != null) setupLauncher.Launch(intent);
        else StartActivity(intent);
    }

    public void SelectTab(int itemId)
    {
        if (bottomNav != null && bottomNav.SelectedItemId != itemId)
        {
            bottomNav.SelectedItemId = itemId;
        }
    }

    protected override void OnResume()
    {
        base.OnResume();
        isResumed = true;
        ApplyLanguage();
        SyncKeepScreenOn();
    }

    protected override void OnPostResume()
    {
        base.OnPostResume();
        TryDispatchPendingSharedMedia();
    }

    protected override void OnPause()
    {
        isResumed = false;
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        base.OnPause();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutInt(StateSelectedTab, currentTabId);
        outState.PutBoolean(StateSetupLaunched, setupLaunched);
    }

    protected override void OnDestroy()
    {
        Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        ClearPendingSharedMedia();
        updateDialog?.Dismiss();
        updateDialog = null;
        L.Changed -= OnLanguageChanged;
        Model.StateChanged -= OnModelStateChanged;
        Model.MeetingEnded -= OnMeetingEnded;
        Model.Toast -= OnModelToast;
        if (bottomNav != null) bottomNav.ItemSelected -= OnNavItemSelected;
        base.OnDestroy();
    }

    private void OnNavItemSelected(object? sender, BottomNavigationView.ItemSelectedEventArgs e)
    {
        e.Handled = true;
        if (currentTabId == e.Item.ItemId && SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer) != null)
            return;

        currentTabId = e.Item.ItemId;
        ShowTab(currentTabId);
        CoordinateChrome();
    }

    private void OnLanguageChanged() => Model.Ui(ApplyLanguage);

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        ApplyLanguage();
        SyncKeepScreenOn();
    });

    private void SyncKeepScreenOn()
    {
        if (IsDestroyed || IsFinishing || Window == null) return;
        if (isResumed && Model.IsListening && Model.Settings.KeepScreenOn)
            Window.AddFlags(WindowManagerFlags.KeepScreenOn);
        else
            Window.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    private void OnMeetingEnded(string sessionId) => Model.Ui(() =>
    {
        if (IsDestroyed || IsFinishing || !isResumed) return;
        if (string.IsNullOrWhiteSpace(sessionId) || Model.Store.Get(sessionId) == null) return;
        StartActivity(SessionDetailActivity.CreateIntent(this, sessionId, preferNotes: true));
    });

    private void OnModelToast(string message) => Model.Ui(() =>
    {
        if (IsDestroyed || IsFinishing || string.IsNullOrWhiteSpace(message)) return;
        Android.Widget.Toast.MakeText(this, message, ToastLength.Long)?.Show();
    });

    private void ApplyLanguage()
    {
        if (IsDestroyed || IsFinishing) return;

        if (toolbarTitle != null) toolbarTitle.Text = Brand.Name;
        if (bottomNav?.Menu is { } menu)
        {
            menu.FindItem(Resource.Id.nav_meeting)?.SetTitle(L.T("会议"));
            menu.FindItem(Resource.Id.nav_records)?.SetTitle(L.T("记录"));
            menu.FindItem(Resource.Id.nav_settings)?.SetTitle(L.T("设置"));
        }

        CoordinateChrome();

        if (!SupportFragmentManager.IsDestroyed)
        {
            var active = SupportFragmentManager.FindFragmentById(Resource.Id.tabContainer);
            if (active is LiveFragment live)
                live.RefreshLocalization();
            else if (active is RecordsFragment records)
                records.RefreshLocalization();
            else if (active is SettingsFragment settings)
                settings.RefreshLocalization();
        }
    }

    private sealed class SetupResultCallback(MainActivity owner)
        : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            owner.ApplyLanguage();
        }
    }

    private void ShowTab(int itemId)
    {
        var tag = itemId.ToString();
        Fragment fragment = itemId switch
        {
            var id when id == Resource.Id.nav_meeting =>
                SupportFragmentManager.FindFragmentByTag(tag) as LiveFragment ?? new LiveFragment(),
            var id when id == Resource.Id.nav_records =>
                SupportFragmentManager.FindFragmentByTag(tag) as RecordsFragment ?? new RecordsFragment(),
            var id when id == Resource.Id.nav_settings =>
                SupportFragmentManager.FindFragmentByTag(tag) as SettingsFragment ?? new SettingsFragment(),
            _ =>
                SupportFragmentManager.FindFragmentByTag(tag) as LiveFragment ?? new LiveFragment(),
        };

        SupportFragmentManager
            .BeginTransaction()
            .Replace(Resource.Id.tabContainer, fragment, tag)
            .Commit();
    }

    private void CoordinateChrome()
    {
        if (IsDestroyed || IsFinishing) return;

        var darkLiveChrome = currentTabId == Resource.Id.nav_meeting && Model.IsListening;
        if (topBar != null) topBar.Visibility = darkLiveChrome ? ViewStates.Gone : ViewStates.Visible;
        if (topBarDivider != null) topBarDivider.Visibility = darkLiveChrome ? ViewStates.Gone : ViewStates.Visible;

        var topBg = new Color(darkLiveChrome ? AppColors.Night : AppColors.Ground(this));
        rootLayout?.SetBackgroundColor(topBg);
        tabContainer?.SetBackgroundColor(topBg);
        bottomNavDivider?.SetBackgroundColor(new Color(darkLiveChrome ? Color.Rgb(0x2E, 0x33, 0x46) : AppColors.Line(this)));

        insetsListener?.ApplyCurrentPadding(darkLiveChrome);

        AppColors.ApplyStatusBar(this, forceDark: darkLiveChrome);
    }

    private void RunKeyStoreSelfTestOnce()
    {
        if (keyStoreSelfTested) return;
        keyStoreSelfTested = true;
        if (AIKey.Backend is AndroidKeyStore ks)
        {
            Task.Run(() => ks.RunSelfTest());
        }
    }

    private void ScheduleStartupUpdateCheckOnce()
    {
        if (startupUpdateChecked) return;
        startupUpdateChecked = true;
        _ = RunStartupUpdateCheckAsync();
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (IsDestroyed || IsFinishing) return;
            var hasNew = await Model.Updates.CheckAsync(silent: true);
            if (!hasNew || Model.Updates.Available is not { } release) return;
            Model.Ui(() =>
            {
                if (IsDestroyed || IsFinishing || !isResumed || Model.IsListening) return;
                updateDialog?.Dismiss();
                updateDialog = AndroidUpdateDialog.Show(this, Model.Updates, release, Model.Ui);
            });
        }
        catch (Exception e)
        {
            Log.Debug($"updates: startup check failed ({e.GetType().Name})");
        }
    }

    private sealed class EdgeToEdgeInsetsListener(
        MainActivity owner,
        View? topBar,
        View? tabContainer,
        View? bottomNav)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly int topBasePadTop = topBar?.PaddingTop ?? 0;
        private readonly int topBasePadLeft = topBar?.PaddingLeft ?? 0;
        private readonly int topBasePadRight = topBar?.PaddingRight ?? 0;
        private readonly int topBasePadBottom = topBar?.PaddingBottom ?? 0;
        private readonly int navBasePadBottom = bottomNav?.PaddingBottom ?? 0;
        private readonly int navBasePadLeft = bottomNav?.PaddingLeft ?? 0;
        private readonly int navBasePadRight = bottomNav?.PaddingRight ?? 0;
        private readonly int navBasePadTop = bottomNav?.PaddingTop ?? 0;

        private int barLeft;
        private int barTop;
        private int barRight;
        private int barBottom;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            if (bars == null) return insets;

            barLeft = bars.Left;
            barTop = bars.Top;
            barRight = bars.Right;
            barBottom = bars.Bottom;

            ApplyCurrentPadding(owner.currentTabId == Resource.Id.nav_meeting && owner.Model.IsListening);
            return insets;
        }

        public void ApplyCurrentPadding(bool darkLiveChrome)
        {
            topBar?.SetPadding(
                topBasePadLeft + barLeft,
                topBasePadTop + barTop,
                topBasePadRight + barRight,
                topBasePadBottom);

            tabContainer?.SetPadding(
                barLeft,
                darkLiveChrome ? barTop : 0,
                barRight,
                0);

            bottomNav?.SetPadding(
                navBasePadLeft + barLeft,
                navBasePadTop,
                navBasePadRight + barRight,
                navBasePadBottom + barBottom);
        }
    }
}
