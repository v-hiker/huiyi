using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// Lives in the menu bar (the Windows app's tray) and in the Dock. The menu starts and ends meetings
/// and opens the rest; the live panel and the subtitles float over the meeting app; a click on the
/// Dock icon opens the meeting records.
public partial class App : Application
{
    public static App Instance => (App)Current!;
    public MacAppModel Model { get; private set; } = null!;
    /// New versions from the GitHub releases (Velopack's osx-arm64 / osx-x64 channels), as on Windows.
    public static HuiYi.App.Updates Updates { get; } = new();

    private TrayIcon? tray;
    private LivePanel? livePanel;
    private SubtitleWindow? subtitles;
    private SetupWindow? setupWindow;
    private RecordsWindow? records;
    private TemplateWindow? templates;
    private GlossaryWindow? glossary;
    private StickyNotesWindow? stickyNotes;
    private SettingsWindow? settings;
    private ToastWindow? toast;
    private Dialog? endMeetingDialog;
    private object? endMeetingRun;
    private Control? endMeetingClosedBy;
    private DateTime endMeetingClosedAt;
    private IClassicDesktopStyleApplicationLifetime? desktop;
    private readonly MeetingStartWatch meetingStartWatch = new();
    private Timer? meetingDetectTimer;
    private int meetingDetectBusy;
    private MeetingPromptWindow? meetingPrompt;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime lifetime) return;
        desktop = lifetime;
        var args = lifetime.Args ?? [];
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        // --data <folder>: settings, meetings and the glossary in that folder (tests, demos); the models stay shared.
        if (Arg("--data") is { } data)
        {
            Directory.CreateDirectory(data);
            Paths.Roaming = Path.GetFullPath(data);
        }
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Debug($"app: unhandled {e.Exception}");
            e.Handled = true;
        };
        Model = new MacAppModel();
        if (Arg("--ui-language") is { } language) L.SetLanguage(language);
        ActualThemeVariantChanged += (_, _) => Palette.ApplyTheme(ActualThemeVariant == ThemeVariant.Dark);
        ApplyTheme();
        // However the app quits (the menu, the Dock, ⌘Q, logging out, the system reopening it after a
        // permission): the meeting ends, the records are written and the system mic is given back.
        lifetime.ShutdownRequested += (_, _) => Model.Shutdown();
        // A version the user already downloaded goes in once we have quit.
        lifetime.Exit += (_, _) =>
        {
            Model.StopCli();
            Model.Shutdown();
            ApplyUpdateOnExit();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Model.Shutdown();
        MacWindows.SetDockIcon(true);
        // Text you can select (lines, translations, notes): 复制 and 全选 on a right click, as the
        // Windows app's read-only text boxes have.
        Control.ContextRequestedEvent.AddClassHandler<SelectableTextBlock>((text, e) =>
        {
            if (text.ContextMenu != null || text.ContextFlyout != null) return;
            e.Handled = true;
            var copy = new MenuItem { Header = L.T("复制"), IsEnabled = !string.IsNullOrEmpty(text.SelectedText) };
            copy.Click += (_, _) => text.Copy();
            var all = new MenuItem { Header = L.T("全选") };
            all.Click += (_, _) => text.SelectAll();
            new ContextMenu { Items = { copy, all } }.Open(text);
        });
        Model.StateChanged += UpdateTray;
        Model.SpeakChanged += UpdateTray;
        Model.Toast += Say;
        Model.EndPending += OnEndPending;
        Model.Subtitle += s => subtitles?.Show(s);
        // Developer switches, for checking the app without clicking: --listen, --show setup|ready,
        // --feed <audio> (listen to a file instead of the Mac, silently), --feed-mic <audio>.
        Model.FeedFile = Arg("--feed");
        Model.FeedMicFile = Arg("--feed-mic");
        CreateTray();
        L.Changed += UpdateTray;
        // A click on the Dock icon: the meeting records (the setup, until it is done).
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) =>
            {
                if (e.Kind != ActivationKind.Reopen) return;
                if (!Model.Settings.OnboardingDone || !Model.ModelsReady) OpenSetup();
                else OpenRecords();
            };
        Log.Debug("app: started");
        // The command-line tool talks to this app: also when started in the menu bar.
        Model.StartCli();

        var show = Arg("--show");
        if (show == "setup" || !Model.Settings.OnboardingDone || !Model.ModelsReady) OpenSetup();
        else if (show == "main") OpenRecords();
        else if (show == "sticky") OpenStickyNotes();
        else if (show == "settings") OpenSettings();
        else if (show == "interpreting") OpenSettings(SettingsWindow.Interpreting);
        else if (show == "ready") ShowReady();
        else if (!args.Contains("--background"))
        {
            // Opened by the user: the meeting records, with the live panel ready for 开始会议 beside them.
            ShowReady();
            OpenRecords();
        }
        if (args.Contains("--listen")) _ = StartListening();
        StartMeetingDetection();
        MacLoginItem.Refresh();
        Updates.Changed += () => Dispatcher.UIThread.Post(UpdateTray);
        // --update-now (developers): check, download and restart into a newer version at once.
        if (args.Contains("--update-now")) _ = UpdateNow();
        else StartUpdateChecks();
        // --say <text> [--say-language en]: 同声传译's voice says it, in my ears (--into-room: into BlackHole).
        if (Arg("--say") is { } say) _ = SayForDeveloper(say, Arg("--say-language") ?? "en", args.Contains("--into-room"));
    }

    public void ApplyTheme()
    {
        RequestedThemeVariant = Model.Settings.Theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        Palette.ApplyTheme(ActualThemeVariant == ThemeVariant.Dark);
    }

    private async Task SayForDeveloper(string text, string language, bool intoRoom)
    {
        try
        {
            if (!await Model.EnsureEngines() || Model.Speak is not { } speak) { Log.Debug("app: say: no engines"); return; }
            await speak.SayIntoRoom(text, language, intoRoom);
            Log.Debug("app: say: done");
        }
        catch (Exception e) { Log.Debug($"app: say: {e.GetType().Name} {e.Message}"); }
    }

    // MARK: 开会检测

    /// Every 3 seconds (off the UI thread): a meeting app newly in a call while nothing records
    /// brings up the prompt, once per call (the Windows app's StartMeetingDetection).
    private void StartMeetingDetection()
    {
        meetingDetectTimer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref meetingDetectBusy, 1) == 1) return;
            try
            {
                if (!Model.ModelsReady || !Model.Settings.OnboardingDone) return;
                var active = MeetingController.DefaultMeetingApps();
                var hit = meetingStartWatch.Tick(DateTime.UtcNow, active, Model.IsListening, Model.Settings.MeetingDetectPrompt);
                if (hit is { } detected) Dispatcher.UIThread.Post(() => ShowMeetingPrompt(detected.AppId, detected.AppName));
            }
            catch (Exception e)
            {
                Log.Debug($"detect: failed ({e.GetType().Name})");
            }
            finally
            {
                Interlocked.Exchange(ref meetingDetectBusy, 0);
            }
        }, null, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(3));
    }

    private void ShowMeetingPrompt(string appId, string appName)
    {
        if (Model.IsListening || meetingPrompt is { IsVisible: true }) return;
        Log.Debug($"detect: {appName} in a call");
        meetingPrompt = new MeetingPromptWindow(Model, appName,
            onStart: () => _ = StartListening(),
            onDismiss: () => meetingStartWatch.Dismiss(appId));
        meetingPrompt.Closed += (_, _) => meetingPrompt = null;
        meetingPrompt.ShowPrompt();
    }

    // MARK: The menu bar

    private void CreateTray()
    {
        tray = new TrayIcon { Icon = new WindowIcon(Icons.MenuBar(false)), Menu = new NativeMenu() };
        // The items depend on whether a meeting is on: refill them each time the menu opens.
        tray.Menu.NeedsUpdate += (_, _) => FillMenu(tray.Menu);
        FillMenu(tray.Menu);
        TrayIcon.SetIcons(this, [tray]);
        UpdateTray();
    }

    private void FillMenu(NativeMenu menu)
    {
        menu.Items.Clear();
        NativeMenuItem Item(string header, Action click, bool enabled = true)
        {
            var item = new NativeMenuItem(header) { IsEnabled = enabled };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        // The Windows tray's menu, item for item. A click on the Mac's menu-bar icon opens this menu
        // (Windows starts listening or opens the panel on a left click), so 打开实时面板 also works
        // before a meeting: it opens the panel waiting for 开始会议.
        var run = Model.ListeningRun;
        var listening = run != null;
        if (run != null) Item(L.T("结束本场会议"), () => RequestEndMeeting(run));
        else Item(L.T("开始收听"), () => _ = StartListening());
        if (listening) Item(Model.IsPaused ? L.T("继续会议") : L.T("暂停会议"), Model.TogglePaused);
        Item(Model.Settings.Display == DisplayMode.Notes || !listening ? L.T("打开实时面板") : L.T("打开悬浮字幕"), listening ? ShowLive : ShowReady);
        var translate = Item(L.T("翻译字幕"), () => Model.SetTranslation(!Model.Settings.TranslationOn));
        translate.ToggleType = MenuItemToggleType.CheckBox;
        translate.IsChecked = Model.Settings.TranslationOn;
        var speak = Item(L.T("同声传译"), () => Model.SetSpeak(!Model.Settings.SpeakEnabled));
        speak.ToggleType = MenuItemToggleType.CheckBox;
        speak.IsChecked = Model.Settings.SpeakEnabled;
        menu.Items.Add(new NativeMenuItemSeparator());
        Item(L.T("会议记录"), () => OpenRecords());
        Item(L.T("会议便签"), OpenStickyNotes);
        Item(L.T("纪要模板"), () => OpenTemplates());
        Item(L.T("词库"), OpenGlossary);
        Item(L.T("设置"), () => OpenSettings());
        if (Updates.ReadyVersion is { } next) Item(L.F("重启并更新到 {0}", next), RestartToUpdate);
        else if (Updates.AvailableVersion is { } found) Item(L.F("发现新版本 {0}", found), () => UpdateWindow.ShowFor(Model, Updates));
        menu.Items.Add(new NativeMenuItemSeparator());
        Item(L.F("退出{0}", Brand.Name), Quit);
    }

    private void UpdateTray()
    {
        if (!ReferenceEquals(endMeetingRun, Model.ListeningRun)) endMeetingDialog?.Close();
        if (tray == null) return;
        var live = Model.IsListening;
        tray.Icon = new WindowIcon(Icons.MenuBar(live));
        tray.ToolTipText = live
            ? (Model.IsPaused ? L.F("{0} · 已暂停", Brand.Name) : L.F("{0} · 收听中", Brand.Name))
            : $"{Brand.Name} · {Brand.Tagline}";
        if (tray.Menu is { } menu) FillMenu(menu);
        if (!live)
        {
            subtitles?.Hide();
            livePanel?.OnStopped();
        }
    }

    // MARK: Meetings

    /// The live panel, waiting for 开始会议.
    public void ShowReady()
    {
        if (Model.IsListening)
        {
            ShowLive();
            return;
        }
        subtitles?.Hide();
        livePanel ??= new LivePanel(Model);
        livePanel.ShowReady();
    }

    /// `showLive`: false from the setup's try, which shows the words itself.
    public async Task StartListening(string? project = null, bool showLive = true)
    {
        if (Model.IsListening) return;
        if (!Model.ModelsReady)
        {
            OpenSetup();
            return;
        }
        if (await Model.StartListening(project: project) && showLive) ShowLive();
    }

    /// `anchor`: the 结束会议 button that asked; the confirmation opens beside it. None (the menu bar):
    /// centred on the screen.
    internal void RequestEndMeeting(object? run, Control? anchor = null)
    {
        if (run == null || !ReferenceEquals(run, Model.ListeningRun)) return;
        // The press that started this click on the same button just closed the card: a second press closes it, as on Windows.
        if (anchor != null && ReferenceEquals(anchor, endMeetingClosedBy) && DateTime.UtcNow - endMeetingClosedAt < TimeSpan.FromSeconds(1))
        {
            endMeetingClosedBy = null;
            return;
        }
        if (endMeetingDialog is { } open)
        {
            if (ReferenceEquals(endMeetingRun, run))
            {
                MacWindows.ActivateApp();
                open.Activate();
                return;
            }
            open.Close();
        }

        // Stay independent of the opening window so the menu bar can bring the confirmation back.
        // Keep it modeless: the user can still cancel an automatic end on the live panel.
        var dialog = Dialog.EndMeeting(() => Model.StopListening(run), compact: anchor != null);
        if (anchor != null) dialog.PlaceBeside(anchor);
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Topmost = true;
        dialog.Opened += (_, _) => ApplyCapturable(dialog);
        endMeetingRun = run;
        endMeetingDialog = dialog;
        // The live panel and the subtitles never become key, so a click on them doesn't deactivate the
        // card: close it on one (keep recording), like a click anywhere else.
        EventHandler<PointerPressedEventArgs>? outside = null;
        var owner = anchor == null ? null : TopLevel.GetTopLevel(anchor);
        if (owner != null)
        {
            outside = (_, e) =>
            {
                if (e.Source is Visual v && (ReferenceEquals(v, anchor) || Avalonia.VisualTree.VisualExtensions.IsVisualAncestorOf(anchor!, v)))
                {
                    endMeetingClosedBy = anchor;
                    endMeetingClosedAt = DateTime.UtcNow;
                }
                dialog.Close();
            };
            owner.AddHandler(InputElement.PointerPressedEvent, outside, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        dialog.Closed += (_, _) =>
        {
            if (owner != null && outside != null) owner.RemoveHandler(InputElement.PointerPressedEvent, outside);
            endMeetingDialog = null;
            endMeetingRun = null;
        };
        dialog.Show();
        MacWindows.ActivateApp();
        dialog.Activate();
    }

    /// Continues an ended meeting: its record grows on.
    public async Task ResumeMeeting(string sessionId)
    {
        if (Model.IsListening) return;
        if (!Model.ModelsReady)
        {
            OpenSetup();
            return;
        }
        if (await Model.ResumeMeeting(sessionId)) ShowLive();
    }

    public void ShowLive()
    {
        if (Model.Settings.Display == DisplayMode.Notes)
        {
            subtitles?.Hide();
            livePanel ??= new LivePanel(Model);
            livePanel.ShowLive();
        }
        else
        {
            livePanel?.Hide();
            subtitles ??= new SubtitleWindow(Model);
            subtitles.ShowLive();
        }
    }

    /// The switch on the panel and the subtitles: the other view, now and for the next meetings.
    public void SetDisplay(DisplayMode mode)
    {
        if (Model.Settings.Display == mode) return;
        Model.Settings.Display = mode;
        Model.Settings.Save();
        Log.Debug($"display: {mode}");
        if (Model.IsListening) ShowLive();
        ApplyCapturable();
    }

    /// Shown or hidden in screenshots and screen sharing, as the setting now says.
    public void ApplyCapturable()
    {
        livePanel?.ApplyCapturable();
        subtitles?.ApplyCapturable();
        if (endMeetingDialog is { } dialog) ApplyCapturable(dialog);
    }

    private void ApplyCapturable(Window window)
    {
        if (window.TryGetPlatformHandle() is { HandleDescriptor: "NSWindow" } h && h.Handle != IntPtr.Zero)
            MacWindows.SetCapturable(h.Handle, !Model.Settings.HideFromCaptures);
    }

    /// Applies the saved opacity to the live panel and the subtitles at once.
    public void ApplyOverlayOpacity()
    {
        livePanel?.ApplyOpacity();
        subtitles?.ApplyOpacity();
    }

    private bool hintedHidden;

    /// The panel was put away mid-meeting: say once where it went and that recording goes on.
    public void PanelHidden()
    {
        if (hintedHidden) return;
        hintedHidden = true;
        Say(L.T("面板已收起，会议仍在记录。点菜单栏里的会译图标可重新打开。"));
    }

    private void OnEndPending(MeetingEndWatch.Pending? p)
    {
        livePanel?.ShowEndPending(p);
        if (p != null && Model.Settings.Display == DisplayMode.Subtitles)
        {
            var why = p.Reason is MeetingEndWatch.Reason.AppLeft a ? L.F("{0} 的会议似乎已结束", a.Name) : L.T("已经有一阵没人说话");
            Say(L.F("{0}，稍后将自动结束本场记录。如需继续，请打开实时面板点「不结束，继续」。", why));
        }
    }

    public void Say(string message)
    {
        toast ??= new ToastWindow(Model);
        toast.Say(message);
    }

    // MARK: Normal windows

    public void OpenSetup()
    {
        setupWindow ??= new SetupWindow(Model);
        setupWindow.Closed += (_, _) => setupWindow = null;
        Bring(setupWindow);
    }

    /// The meeting records, on `sessionId` when given (its notes, or its transcript).
    public void OpenRecords(string? sessionId = null, bool notes = true)
    {
        if (records == null)
        {
            records = new RecordsWindow(Model);
            records.Closed += (_, _) => records = null;
        }
        Bring(records);
        if (sessionId != null) records.ShowSession(sessionId, notes);
    }

    public void OpenTemplates(string? select = null)
    {
        if (templates == null)
        {
            templates = new TemplateWindow(Model, select);
            templates.Closed += (_, _) => templates = null;
        }
        Bring(templates);
    }

    public void OpenGlossary() => OpenGlossary(null);

    public void OpenGlossary(string? project)
    {
        if (glossary == null)
        {
            glossary = new GlossaryWindow(Model, project: project);
            glossary.Closed += (_, _) => glossary = null;
        }
        else if (project != null)
        {
            _ = glossary.SelectProjectAsync(project);
        }
        Bring(glossary);
    }

    public void OpenStickyNotes()
    {
        if (stickyNotes == null)
        {
            stickyNotes = new StickyNotesWindow();
            stickyNotes.Closed += (_, _) => stickyNotes = null;
        }
        Bring(stickyNotes);
    }

    /// A normal window, in front.
    private void Bring(Window w)
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        MacWindows.ActivateApp();
        w.Activate();
    }

    /// Settings, on one page (the Windows app's tab numbers: 1 is AI 服务).
    public void OpenSettings(int tab = 0)
    {
        if (settings == null)
        {
            settings = new SettingsWindow(Model);
            settings.Closed += (_, _) => settings = null;
        }
        settings.ShowPage(tab);
        Bring(settings);
    }

    // MARK: Updates

    private DispatcherTimer? updateTimer;
    private string? toldAbout;
    private int appliedOnExit;

    /// Half a minute after start, then every six hours: check GitHub; a newer version opens the
    /// 发现新版本 box once per version per run (下次提醒 means "next time I start").
    private void StartUpdateChecks()
    {
        if (!Updates.Installed) return;
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            if (await Updates.Check() && Updates.AvailableVersion != toldAbout)
            {
                toldAbout = Updates.AvailableVersion;
                UpdateWindow.ShowFor(Model, Updates);
            }
        };
        updateTimer.Start();
    }

    private async Task UpdateNow()
    {
        Log.Debug($"updates: --update-now from {Updates.Version}");
        if (await Updates.Check() && await Updates.Download(_ => { })) RestartToUpdate();
    }

    /// Stops everything cleanly, then lets Velopack swap in the new version and start it.
    public void RestartToUpdate()
    {
        if (Updates.ReadyVersion == null) return;
        Model.StopCli();
        Model.Shutdown();
        if (tray != null) tray.IsVisible = false;
        Interlocked.Exchange(ref appliedOnExit, 1);
        Updates.ApplyAndRestart();
    }

    private void ApplyUpdateOnExit()
    {
        if (Interlocked.Exchange(ref appliedOnExit, 1) == 1) return;
        Updates.ApplyOnExit();
    }

    public void Quit()
    {
        endMeetingDialog?.Close();
        Model.StopCli();
        Model.Shutdown();
        if (tray != null) tray.IsVisible = false;
        desktop?.Shutdown();
    }
}
