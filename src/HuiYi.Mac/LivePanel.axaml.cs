using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HuiYi.Localization;
using HuiYi.Speak;
using HuiYi.Speech;

namespace HuiYi.Mac;

/// 实时面板 (the Windows app's NotesWindow): the transcript as it is said and the notes the AI keeps.
/// A panel that never takes focus from the meeting app and stays out of screen captures unless the
/// user lets it show (then it wears a badge).
public partial class LivePanel : FloatingWindow
{
    private readonly ObservableCollection<LineVM> lines = [];
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? sessionId;
    private DateTime startedAt;
    private MeetingEndWatch.Pending? pending;
    private bool placed;
    private bool syncingOpacity = true;

    /// For the XAML previewer only.
    public LivePanel() : this(null!) { }

    public LivePanel(MacAppModel model) : base(model)
    {
        InitializeComponent();
        if (model == null) return;
        CanResize = true;
        LinesList.ItemsSource = lines;
        ModeIcon.Content = Glyphs.Icon(Glyphs.Subtitles);
        OpacityBtn.Content = Glyphs.Icon(Glyphs.Opacity, 13);
        ReadyMic.Content = Glyphs.Icon(Glyphs.Mic, 24, 1.6);
        ScratchpadIcon.Content = Glyphs.Icon(Glyphs.Pencil, 13);
        SnipIcon.Content = Glyphs.Icon(Glyphs.Snip, 13);
        // Not only the header: the margins, the tabs row and the strip at the bottom move the panel too.
        DragByBlank(Root);
        // The three dots in the corner (Grip) resize it.
        ResizeFromCorner(Root);
        Header.SizeChanged += (_, _) => FitHeader();
        HeaderRight.SizeChanged += (_, _) => FitHeader();
        QuickOpacitySlider.ValueChanged += (_, _) => QuickOpacityChanged();
        OpacityBtn.Click += (_, _) =>
        {
            ApplyOpacity();
            ApplyTextSizeValue();
        };
        // At the current size from the start: a slider first shown at 0 is pulled up to its minimum,
        // and that change would be taken for the user's.
        ApplyTextSizeValue();
        QuickTextSizeSlider.ValueChanged += (_, _) => QuickTextSizeChanged();
        L.Changed += LanguageChanged;
        model.LineChanged += OnLine;
        // Speaker names (the user's or the AI's) change labels on lines already shown.
        model.Store.Changed += () => Dispatcher.UIThread.Post(() => OnLine(""));
        model.Subtitle += OnSubtitle;
        model.NotesChanged += RenderNotes;
        model.StateChanged += RenderTranslate;
        model.StateChanged += RenderMic;
        model.StateChanged += RenderPauseState;
        model.StateChanged += RenderNotes;
        model.StateChanged += RenderSpeak;
        model.SpeakChanged += RenderSpeak;
        // The panel never takes the keyboard, except while the user types something to say.
        SpeakInput.GotFocus += (_, _) => AllowKey(true);
        SpeakInput.LostFocus += (_, _) => AllowKey(false);
        SpeakInput.AddHandler(PointerPressedEvent, (_, _) => AllowKey(true), RoutingStrategies.Tunnel);
        SpeakInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { e.Handled = true; SendSpeak(); }
            else if (e.Key == Key.Escape) { e.Handled = true; AllowKey(false); }
        };
        clock.Tick += (_, _) => Tick();
        RenderTranslate();
        RenderMic();
        RenderPauseState();
        RenderSpeak();
        ApplyOpacityValue();
    }

    /// 同声传译's strip: shown while it is on; what the key does now, and the typed-text line.
    private void RenderSpeak()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(RenderSpeak); return; }
        var on = Model.Settings.SpeakEnabled;
        SpeakSection.IsVisible = on;
        if (!on) return;
        var key = Model.Settings.SpeakKey == SpeakKey.RightCommand ? L.T("右 Command") : L.T("右 Option");
        var state = Model.Speak?.Status ?? SpeakEngine.State.Idle;
        var mic = MacVirtualMic.Installed;
        Model.VirtualMicSeen(mic);
        SpeakDot.Fill = state == SpeakEngine.State.Idle ? Palette.NightMuted : Palette.Primary;
        SpeakText.Text = state switch
        {
            SpeakEngine.State.Recording => L.T("录音中 · 松开按键后翻译"),
            SpeakEngine.State.Working => L.T("正在翻译…"),
            SpeakEngine.State.Speaking => L.T("正在播报给对方"),
            _ when !mic && MacVirtualMic.NeedsReload => L.F("同声传译：BlackHole 还没生效，在「终端」里运行 {0} 或重启电脑", MacVirtualMic.Reload),
            _ when !mic => L.T("同声传译：需要先安装虚拟麦克风（设置 › 同声传译）"),
            _ when Model.SpeakKeyBlocked => L.T("同声传译：按键需要「输入监控」权限（设置 › 同声传译）；也可以在下面打字转译"),
            _ => L.F("同声传译：按住 {0} 说，松开后译成{1}播报", key, L.T(Languages.ChineseName(Model.Speak?.Target() ?? "en"))),
        };
        SpeakInputBar.IsVisible = mic;
        var idle = state == SpeakEngine.State.Idle;
        SpeakSendBtn.IsEnabled = idle;
        SpeakInput.IsEnabled = idle;
    }

    private void SpeakSend_Click(object? sender, RoutedEventArgs e) => SendSpeak();

    private void SendSpeak()
    {
        var text = (SpeakInput.Text ?? "").Trim();
        if (text.Length == 0)
        {
            AllowKey(true);
            SpeakInput.Focus();
            return;
        }
        if (Model.Speak?.SpeakText(text) != true) return;
        SpeakInput.Text = "";
        AllowKey(false);
    }

    private void LanguageChanged()
    {
        OnLine("");
        RenderNotes();
        RenderSpeak();
    }

    /// A click on a speaker's name: reassign this line's speaker or rename them for the whole meeting.
    private void Who_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: LineVM vm } chip || sessionId is not { } id) return;
        e.Handled = true;
        LineSpeakerMenu.Open(chip, this, Model, id, vm, () =>
        {
            if (Model.Store.Snapshot(id) is { } s)
                LineVM.Sync(lines, s, Model.Settings.TranslationOn, Model.Meeting is { } m ? m.Shown : null, Model.SpeakerDisplayFor(s));
            RefreshScratchpadDot();
        });
    }

    /// The translation switch follows the setting (the menu bar and settings change it too);
    /// switched off, the transcript shows only what was said.
    private void RenderTranslate()
    {
        TranslateSwitch.IsChecked = Model.Settings.TranslationOn;
        OnLine("");
    }

    private void Translate_Click(object? sender, RoutedEventArgs e) => Model.SetTranslation(TranslateSwitch.IsChecked == true);

    /// The microphone button: a mic, or a crossed-out one in red while it is closed.
    private void RenderMic()
    {
        var on = Model.Settings.ListenMic;
        MicBtn.Content = Glyphs.Icon(on ? Glyphs.Mic : Glyphs.MicOff);
        MicBtn.Foreground = on ? Palette.NightMuted : Palette.MicOff;
        UiText.Set(MicBtn, ToolTip.TipProperty, () => on
            ? L.T("麦克风开着：点一下闭麦，只听电脑里的声音")
            : L.T("麦克风已关闭：点一下开启，同时收听你和会议室里的声音"));
        if (ReadyPanel.IsVisible) RenderFrom();
    }

    private void Mic_Click(object? sender, RoutedEventArgs e) => Model.SetMic(!Model.Settings.ListenMic);

    private void Pause_Click(object? sender, RoutedEventArgs e) => Model.TogglePaused();

    private void RenderPauseState()
    {
        if (!Model.IsListening) return;
        var paused = Model.IsPaused;
        LiveDot.IsVisible = true;
        LiveDot.Fill = paused ? Palette.PauseDot : Palette.LiveDot;
        UiText.Set(StateText, TextBlock.TextProperty, () => paused ? L.T("已暂停") : L.T("收听中"));
        StateText.Foreground = paused ? Palette.PauseText : Palette.NightText;
        OnAirPill.Background = paused ? Palette.PauseFill : Palette.NightPill;
        PauseBtn.IsVisible = true;
        UiText.Set(PauseBtn, ContentProperty, () => paused ? L.T("继续") : L.T("暂停"));
        UiText.Set(PauseBtn, ToolTip.TipProperty, () => paused ? L.T("继续收听本场会议") : L.T("暂停收听（不结束本场会议）"));
        PauseBtn.Foreground = paused ? Palette.PauseText : Palette.NightText;
        if (paused) LiveBox.IsVisible = false;
        Tick();
        FitHeader();
    }

    private void Mode_Click(object? sender, RoutedEventArgs e) => App.Instance.SetDisplay(DisplayMode.Subtitles);

    public override void ApplyCapturable()
    {
        base.ApplyCapturable();
        Shared.IsVisible = Model.Settings.HideFromCaptures;
        FitHeader();
    }

    public new void ApplyOpacity()
    {
        base.ApplyOpacity();
        ApplyOpacityValue();
    }

    private void ApplyOpacityValue()
    {
        var pct = Math.Round(AppSettings.ClampOpacity(Model.Settings.OverlayOpacity) * 100);
        syncingOpacity = true;
        QuickOpacitySlider.Value = pct;
        QuickOpacityValue.Text = $"{pct:0}%";
        syncingOpacity = false;
    }

    private bool syncingTextSize;

    private void ApplyTextSizeValue()
    {
        var pct = Math.Round(Model.Settings.EffectiveLivePanelReadingScale() * 100);
        syncingTextSize = true;
        QuickTextSizeSlider.Value = pct;
        QuickTextSizeValue.Text = $"{pct:0}%";
        syncingTextSize = false;
    }

    private void QuickTextSizeChanged()
    {
        QuickTextSizeValue.Text = $"{QuickTextSizeSlider.Value:0}%";
        if (syncingTextSize || Model == null) return;
        Model.SetLivePanelReadingScale(QuickTextSizeSlider.Value / 100.0);
    }

    private void QuickOpacityChanged()
    {
        QuickOpacityValue.Text = $"{QuickOpacitySlider.Value:0}%";
        if (syncingOpacity) return;
        Model.Settings.OverlayOpacity = AppSettings.ClampOpacity(QuickOpacitySlider.Value / 100.0);
        Model.SaveSettings();
        App.Instance.ApplyOverlayOpacity();
    }

    /// 对方看不到 keeps only its badge when the words would not fit beside the buttons.
    private void FitHeader()
    {
        if (!Shared.IsVisible || Header.Bounds.Width <= 0) return;
        SharedText.IsVisible = true;
        HeaderLeft.Measure(Size.Infinity);
        var room = Header.Bounds.Width - HeaderRight.Bounds.Width - HeaderRight.Margin.Left;
        if (HeaderLeft.DesiredSize.Width > room) SharedText.IsVisible = false;
    }

    /// Top right of the work area, fully on screen (shorter than the screen when it must be).
    private void PlaceTopRight()
    {
        var area = WorkArea;
        var scale = Scale;
        Height = Math.Min(Height, area.Height / scale - 48);
        Position = new PixelPoint(area.Right - (int)((Width + 24) * scale), area.Y + (int)(24 * scale));
    }

    /// Opened from the menu bar with no meeting going: the panel waits, and nothing records until
    /// 开始会议.
    public void ShowReady(bool show = true)
    {
        RenderFrom();
        ReadyPanel.IsVisible = true;
        // Nothing behind the button: not the last meeting's transcript, not its notes.
        LinesScroll.IsVisible = false;
        NotesScroll.IsVisible = false;
        LiveDot.IsVisible = false;
        UiText.Set(StateText, TextBlock.TextProperty, () => L.T("未开始"));
        StateText.Foreground = Palette.NightMuted;
        OnAirPill.Background = Palette.NightRaised;
        ClockText.Text = DateTime.Now.ToString("HH:mm");
        clock.Stop();
        PauseBtn.IsVisible = false;
        StopBtn.IsVisible = false;
        ScratchpadBtn.IsVisible = SnipBtn.IsVisible = false;
        StartBtn.IsVisible = false;
        ModeBtn.IsVisible = false;
        EndBanner.IsVisible = false;
        if (!show) return;
        Place();
        ShowNoFocusWindow();
    }

    private void Place()
    {
        if (placed) return;
        placed = true;
        PlaceTopRight();
    }

    private void RenderFrom()
    {
        ReadyText.Text = Model.Settings.ListenMic
            ? L.T("点「开始会议」后，会译同时收听电脑里的声音和你的麦克风，实时出字幕、整理纪要。")
            : L.T("点「开始会议」后，会译开始收听电脑里的声音，实时出字幕、整理纪要。");
        if (Model.Settings.UseSonioxAsr)
        {
            ReadyModelBadge.IsVisible = true;
            ReadyModelText.Text = L.F("当前模型：Soniox · {0}", Model.Settings.SonioxAsrModel);
        }
        else if (Model.Settings.UseRemoteAsr)
        {
            var preset = RemoteAsrPresets.Find(Model.Settings.RemoteAsr.Provider);
            ReadyModelBadge.IsVisible = true;
            ReadyModelText.Text = L.F("当前模型：远程 · {0}", L.T(preset.NameKey));
        }
        else if (AsrModels.IsWhisper(Model.ActiveAsrModel))
        {
            ReadyModelBadge.IsVisible = true;
            ReadyModelText.Text = L.F("当前模型：{0}", L.T(AsrModels.InfoOf(Model.ActiveAsrModel).NameKey));
        }
        else
        {
            ReadyModelBadge.IsVisible = false;
        }
    }

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (Model.IsListening) return;
        await App.Instance.StartListening();
    }

    /// The meeting's view: a new meeting starts from an empty page.
    public void ShowLive()
    {
        ReadyPanel.IsVisible = false;
        StartBtn.IsVisible = false;
        LinesScroll.IsVisible = TabNotes.IsChecked != true;
        NotesScroll.IsVisible = TabNotes.IsChecked == true;
        if (Model.LiveSessionId != sessionId)
        {
            sessionId = Model.LiveSessionId;
            startedAt = DateTime.Now;
            lines.Clear();
            LiveBox.IsVisible = false;
            EndBanner.IsVisible = false;
            TabLines.IsChecked = true;
            EmptyHint.IsVisible = true;
        }
        StopBtn.IsVisible = true;
        ModeBtn.IsVisible = true;
        RefreshScratchpadDot();
        RenderPauseState();
        clock.Start();
        ApplyOpacity();
        RenderNotes();
        Place();
        ShowNoFocusWindow();
    }

    private ScratchpadWindow? scratchpad;

    /// 随手记: a normal window that takes the keyboard (this panel never does).
    private async void Snip_Click(object? sender, RoutedEventArgs e)
    {
        if (sessionId is not { } id) return;
        var wasVisible = IsVisible;
        await Model.Snip(id, () => { if (wasVisible) Hide(); }, () => { if (wasVisible) ShowNoFocusWindow(); });
    }

    private void Scratchpad_Click(object? sender, RoutedEventArgs e)
    {
        if (sessionId is not { } id || Model.Store.Snapshot(id) is not { } s) return;
        if (scratchpad is { IsVisible: true })
        {
            scratchpad.ShowInFront(null);
            return;
        }
        scratchpad = new ScratchpadWindow(s, text =>
        {
            Model.Store.SetUserNotes(id, string.IsNullOrWhiteSpace(text) ? null : text);
            RefreshScratchpadDot();
        });
        scratchpad.Closed += (_, _) => scratchpad = null;
        scratchpad.ShowInFront(null);
    }

    private void RefreshScratchpadDot()
    {
        ScratchpadBtn.IsVisible = SnipBtn.IsVisible = sessionId != null;
        ScratchpadDot.IsVisible = sessionId != null && !string.IsNullOrWhiteSpace(Model.Store.Snapshot(sessionId)?.UserNotes);
    }

    /// Developer snapshot: a stored meeting's lines and notes as the live panel would show them.
    public void Preview(string id, bool notesTab)
    {
        sessionId = id;
        if (Model.Store.Snapshot(id) is { } s) LineVM.Sync(lines, s, Model.Settings.TranslationOn, null, Model.SpeakerDisplayFor(s));
        EmptyHint.IsVisible = lines.Count == 0;
        RefreshScratchpadDot();
        Model.Notes.Show(id);
        RenderNotes();
        TabNotes.IsChecked = notesTab;
        TabLines.IsChecked = !notesTab;
        LinesScroll.IsVisible = !notesTab;
        NotesScroll.IsVisible = notesTab;
        ClockText.Text = "12:34";
        StopBtn.IsVisible = true;
        ModeBtn.IsVisible = true;
    }

    public void OnStopped()
    {
        clock.Stop();
        LiveDot.IsVisible = false;
        UiText.Set(StateText, TextBlock.TextProperty, () => Model.Ai.HasKey ? L.T("已结束 · 正在整理纪要") : L.T("已结束"));
        StateText.Foreground = Palette.NightMuted;
        OnAirPill.Background = Palette.NightRaised;
        PauseBtn.IsVisible = false;
        StopBtn.IsVisible = false;
        ModeBtn.IsVisible = false;
        StartBtn.IsVisible = true;
        LiveBox.IsVisible = false;
        EndBanner.IsVisible = false;
        // The notes are being rewritten over the whole meeting: show them.
        if (IsVisible && Model.Ai.HasKey) TabNotes.IsChecked = true;
    }

    private void Tick()
    {
        var elapsed = Model.Meeting?.IsListening == true ? Model.Meeting.ElapsedSeconds : (DateTime.Now - startedAt).TotalSeconds;
        ClockText.Text = TranscriptExport.Clock(elapsed);
        if (pending != null)
        {
            var left = Math.Max(0, (int)(pending.Deadline - DateTime.Now).TotalSeconds);
            var why = pending.Reason is MeetingEndWatch.Reason.AppLeft a ? L.F("看起来 {0} 的会议已经结束", a.Name) : L.T("已经有一阵没人说话了");
            UiText.Set(EndText, TextBlock.TextProperty, () => L.F("{0}，{1} 秒后自动结束本场记录。", why, left));
        }
    }

    public void ShowEndPending(MeetingEndWatch.Pending? p)
    {
        pending = p;
        EndBanner.IsVisible = p != null;
        Tick();
    }

    private void Star_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control { DataContext: LineVM vm } || sessionId is not { } id) return;
        e.Handled = true;
        vm.Starred = Model.Store.ToggleLineStar(id, vm.Id);
    }

    private bool AtBottom => LinesScroll.Offset.Y >= LinesScroll.Extent.Height - LinesScroll.Viewport.Height - 30;

    private void OnLine(string id)
    {
        if (sessionId == null) return;
        var atBottom = AtBottom;
        if (Model.Store.Snapshot(sessionId) is { } s)
            LineVM.Sync(lines, s, Model.Settings.TranslationOn, Model.Meeting is { } m ? m.Shown : null, Model.SpeakerDisplayFor(s));
        EmptyHint.IsVisible = lines.Count == 0 && !LiveBox.IsVisible;
        if (atBottom) Dispatcher.UIThread.Post(LinesScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void OnSubtitle(MeetingController.Subtitle s)
    {
        if (!IsVisible) return;
        // Only the line being said shows here; finished lines are in the list.
        if (s.Live)
        {
            var atBottom = AtBottom;
            LiveBox.IsVisible = true;
            EmptyHint.IsVisible = false;
            LiveSrc.Text = s.Partial;
            LiveDst.Text = Model.Settings.TranslationOn ? s.PartialTranslation : "";
            LiveDst.IsVisible = LiveDst.Text.Length > 0;
            if (atBottom) Dispatcher.UIThread.Post(LinesScroll.ScrollToEnd, DispatcherPriority.Background);
        }
        else
        {
            LiveBox.IsVisible = false;
        }
    }

    private void RenderNotes()
    {
        var n = Model.Notes;
        NotesHost.Content = n.Notes.IsEmpty
            ? new TextBlock
            {
                FontSize = 13, Foreground = Palette.NightMuted, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
                Text = !Model.Ai.HasKey ? L.T("在「设置 › AI 服务」里接入一个大模型，开会时就会自动整理纪要。")
                    : Model.Settings.LiveNotes ? L.T("聊上几句后，AI 会在这里整理纪要，之后大约每 45 秒刷新一次。")
                    : L.T("开会时不实时整理纪要，会议结束后会整理一次（可以在「设置 › AI 服务」里打开）。"),
            }
            : NotesRenderer.Build(n.Notes, (n.ShownId is { } shown ? Model.Store.Get(shown)?.StartedAt : null) ?? DateTime.Now,
                names: n.ShownId is { } named && Model.Store.Snapshot(named) is { } s ? SpeakerLabels.Names(s) : null,
                localizeHeadings: Model.TemplateFor(n.ShownId is { } templateSession ? Model.Store.Get(templateSession) : null).BuiltIn,
                displayMode: Model.SpeakerDisplayFor(n.ShownId is { } ds ? Model.Store.Get(ds) : null));
        UiText.Set(NotesState, TextBlock.TextProperty, () => n.Status switch
        {
            NotesEngine.State.Updating => L.T("纪要整理中…"),
            NotesEngine.State.RateLimited => L.T("请求太多，稍后再试"),
            NotesEngine.State.InvalidKey => L.T("AI 服务的 key 不可用"),
            NotesEngine.State.Failed => L.T("纪要这次没刷新"),
            _ => "",
        });
    }

    private void Tab_Checked(object? sender, RoutedEventArgs e)
    {
        // Waiting for 开始会议: the tabs don't uncover the last meeting behind the button.
        if (LinesScroll == null || ReadyPanel.IsVisible) return;
        var notes = TabNotes.IsChecked == true;
        LinesScroll.IsVisible = !notes;
        NotesScroll.IsVisible = notes;
    }

    private void Stop_Click(object? sender, RoutedEventArgs e) =>
        App.Instance.RequestEndMeeting(Model.ListeningRun, sender as Control);

    private void Hide_Click(object? sender, RoutedEventArgs e)
    {
        Hide();
        if (Model.IsListening) App.Instance.PanelHidden();
    }

    private void KeepGoing_Click(object? sender, RoutedEventArgs e)
    {
        Model.KeepGoing();
        ShowEndPending(null);
    }
}
