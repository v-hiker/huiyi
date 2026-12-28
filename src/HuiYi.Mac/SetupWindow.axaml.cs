using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speak;
using HuiYi.Speech;

namespace HuiYi.Mac;

/// First run (the Windows app's SetupWindow): the recognizer, the Mac's permissions, a try with
/// whatever the Mac plays, and an AI service (optional).
public partial class SetupWindow : Window
{
    private const string CustomModelTag = "__custom__";
    private static readonly string[] StepNames = ["识别方式", "授权", "试听", "AI 服务", "同声传译"];
    private readonly MacAppModel model;
    private readonly Control[] pages;
    private CancellationTokenSource? download;
    private int page;
    private bool selectingRemote;
    private bool loadingRemoteUi;
    private bool remoteKeyDirty;
    private bool remoteBusy;
    private bool asking;

    public SetupWindow() : this(null!) { }

    public SetupWindow(MacAppModel model)
    {
        this.model = model;
        InitializeComponent();
        pages = [Page0, Page1, Page2, Page3, Page4];
        if (model == null) return;
        L.Changed += LanguageChanged;
        UiText.Set(this, TitleProperty, () => L.F("{0} · 开始使用", L.T("会译")));
        Heading.Text = Brand.Name;
        Icon = Icons.Window();
        Logo.Source = Icons.Mark(80, true);
        model.Subtitle += OnSubtitle;
        model.StateChanged += OnStateChanged;
        model.Ai.Changed += () => Dispatcher.UIThread.Post(RenderKey);
        FillPresets();
        // Back from System Settings with a permission switched on: show it.
        Activated += (_, _) =>
        {
            RenderPermissions();
            RenderVirtualMic();
        };
        Closed += (_, _) =>
        {
            model.Subtitle -= OnSubtitle;
            model.StateChanged -= OnStateChanged;
            L.Changed -= LanguageChanged;
            download?.Cancel();
        };
        selectingRemote = model.Settings.UseRemoteAsr;
        InitSetupRemoteUi();
        RenderModels();
        RenderKey();
        RenderPermissions();
        RenderVirtualMic();
        Go(0);
        if (!selectingRemote && !model.ModelsReady) _ = Download();
    }

    private void LanguageChanged()
    {
        Heading.Text = Brand.Name;
        RenderSteps();
        RenderModels();
        RenderPermissions();
    }

    /// Developer snapshot: open on a given step.
    public void ShowStep(int step) => Go(step);

    private void Go(int to)
    {
        page = Math.Clamp(to, 0, pages.Length - 1);
        for (var i = 0; i < pages.Length; i++) pages[i].IsVisible = i == page;
        BackBtn.IsVisible = page != 0;
        UiText.Set(NextBtn, ContentProperty, () => page == pages.Length - 1 ? L.T("完成") : page >= 3 ? L.T("下一步（可跳过）") : L.T("下一步"));
        RenderSteps();
        RenderModels();
        RenderPermissions();
    }

    /// The left rail: done steps get a tick, the current one is bright.
    private void RenderSteps()
    {
        Steps.Children.Clear();
        for (var i = 0; i < StepNames.Length; i++)
        {
            var current = i == page;
            var done = i < page || (i == 0 && model.ModelsReady) || (i == 1 && PermissionsAllowed);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            row.Children.Add(new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 10, 0),
                Background = current ? Palette.Primary : done ? Palette.OnAir : Palette.NightRaised,
                Child = new TextBlock
                {
                    Text = done && !current ? "✓" : (i + 1).ToString(), Foreground = Brushes.White, FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
            row.Children.Add(new TextBlock
            {
                Text = L.T(StepNames[i]), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                Foreground = current ? Brushes.White : Palette.NightMuted, FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal,
            });
            Steps.Children.Add(row);
        }
    }

    // MARK: Permissions

    private static bool PermissionsAllowed =>
        MacPermissions.SystemAudio == MacPermission.Allowed && MacPermissions.Microphone == MacPermission.Allowed;

    private void RenderPermissions()
    {
        if (model == null) return;
        RenderPermission(MacPermissions.SystemAudio, SystemAudioBtn, SystemAudioText,
            L.T("听到会议软件和视频里对方的声音。macOS 里叫「屏幕与系统录音」中的「仅系统录音」。"));
        RenderPermission(MacPermissions.Microphone, MicPermBtn, MicPermText,
            L.T("听到你自己和会议室里的人。不需要时，开会时可以随时闭麦。"));
        if (page == 1) RenderSteps();
    }

    private void RenderPermission(MacPermission state, Button button, TextBlock text, string what)
    {
        var allowed = state == MacPermission.Allowed;
        var refused = state is MacPermission.Denied or MacPermission.Restricted;
        text.Text = allowed ? L.T("✓ 已允许") : refused ? L.T("已被拒绝：点「去系统设置」打开会译的开关") : what;
        text.Foreground = allowed ? Palette.OnAir : refused ? Palette.Warn : Palette.Grey;
        button.IsVisible = !allowed;
        button.IsEnabled = !asking;
        button.Content = refused ? L.T("去系统设置") : L.T("允许");
        button.Classes.Set("primary", !refused);
    }

    private async void SystemAudio_Click(object? sender, RoutedEventArgs e)
    {
        if (MacPermissions.SystemAudio is MacPermission.Denied or MacPermission.Restricted)
        {
            MacWindows.Open(MacPermissions.SettingsUrl(MacPermissionKind.SystemAudio));
            return;
        }
        await Ask(() => MacPermissions.RequestSystemAudio());
    }

    private async void MicPerm_Click(object? sender, RoutedEventArgs e)
    {
        if (MacPermissions.Microphone is MacPermission.Denied or MacPermission.Restricted)
        {
            MacWindows.Open(MacPermissions.SettingsUrl(MacPermissionKind.Microphone));
            return;
        }
        await Ask(() => MacPermissions.RequestMicrophone());
    }

    /// The system's prompt waits for the user's answer: off the UI thread.
    private async Task Ask(Action request)
    {
        asking = true;
        RenderPermissions();
        try { await Task.Run(request); }
        finally
        {
            asking = false;
            RenderPermissions();
        }
    }

    // MARK: The recognizer

    private void RenderModels()
    {
        if (model == null) return;
        var active = model.ActiveAsrModel;
        var ready = model.ModelsReady;
        var localReady = model.Models.IsReady(active);
        if (selectingRemote)
            UiText.Set(ModelSummary, TextBlock.TextProperty, () => L.T("仅需约 1.8 MB 轻量语音检测 · 极低 CPU 占用 · 可随时在设置中切回本地"));
        else
        {
            var totalMb = model.Models.TotalBytesFor(active) / 1_048_576.0;
            UiText.Set(ModelSummary, TextBlock.TextProperty, () => L.F("约 {0:0} MB · 可随时在设置中切换或增删模型", totalMb));
        }

        RenderModelChoices(active);
        SetupLocalHint.IsVisible = !selectingRemote;
        SetupLocalDownloadPanel.IsVisible = !selectingRemote;
        SetupRemotePanel.IsVisible = selectingRemote;
        SetupRemoteTestBtn.IsEnabled = !remoteBusy;
        SetupRemoteSaveBtn.IsEnabled = !remoteBusy;

        if (!selectingRemote)
        {
            if (localReady) ModelProgress.Value = 1;
            else if (download == null) ModelProgress.Value = (double)model.Models.VerifiedBytesFor(active) / Math.Max(1, model.Models.TotalBytesFor(active));
            if (localReady) UiText.Set(ModelText, TextBlock.TextProperty, () => L.T("✓ 模型已就绪"));
            else if (download == null) UiText.Set(ModelText, TextBlock.TextProperty, () => L.T("尚未下载"));
            ModelBtn.IsVisible = !localReady && download == null;
        }

        RenderTryButton();
        NextBtn.IsEnabled = page != 0 || ready;
        UiText.Set(DoneHint, TextBlock.TextProperty, () => page == 0 && !ready
            ? (selectingRemote ? L.T("保存并启用远程 ASR 后即可继续") : L.T("下载完成后才能继续"))
            : "");
    }

    private void RenderModelChoices(AsrModel active)
    {
        SetupModelList.Children.Clear();
        foreach (var info in AsrModels.All)
        {
            var picked = info.Model;
            SetupModelList.Children.Add(ModelCard(L.T(info.NameKey), L.T(info.DescKey), !selectingRemote && info.Model == active,
                model.Models.IsReady(info.Model) ? L.T("✓ 模型已就绪") : "", () => _ = PickSetupModel(picked)));
        }
        var remoteReady = model.Settings.UseRemoteAsr && model.ModelsReady;
        SetupModelList.Children.Add(ModelCard(
            L.T("远程 ASR（低 CPU · 云端或自建）"),
            L.T("支持 DeepSeek ASR、硅基流动、Groq 及自建服务 · 仅需下载约 1.8 MB 语音检测"),
            selectingRemote, remoteReady ? L.T("✓ 远程已就绪") : "", PickSetupRemote));
    }

    private static Border ModelCard(string titleText, string descText, bool selected, string badgeText, Action onClick)
    {
        var row = new DockPanel();
        var badge = new TextBlock
        {
            Text = badgeText, Foreground = Palette.OnAir, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(badge, Dock.Right);
        row.Children.Add(badge);
        var radio = new Ellipse
        {
            Width = 14, Height = 14, Stroke = selected ? Palette.Primary : Palette.LineStrong,
            StrokeThickness = selected ? 4.5 : 1.5, Fill = Palette.Surface, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
        };
        DockPanel.SetDock(radio, Dock.Left);
        row.Children.Add(radio);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = titleText, FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink });
        text.Children.Add(new TextBlock { Text = descText, FontSize = 11.5, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        row.Children.Add(text);
        var card = new Border
        {
            Background = selected ? Palette.PrimarySoft : Palette.Surface,
            BorderBrush = selected ? Palette.Primary : Palette.Line,
            BorderThickness = new Thickness(selected ? 1.5 : 1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 7), Cursor = new Cursor(StandardCursorType.Hand),
            Child = row,
        };
        card.PointerReleased += (_, _) => onClick();
        return card;
    }

    private void PickSetupRemote()
    {
        if (selectingRemote) return;
        download?.Cancel();
        download = null;
        selectingRemote = true;
        RenderModels();
        RenderSteps();
    }

    private async Task PickSetupModel(AsrModel picked)
    {
        if (!selectingRemote && picked == model.ActiveAsrModel) return;
        download?.Cancel();
        selectingRemote = false;
        await model.SwitchAsrModel(picked);
        RenderModels();
        RenderSteps();
        if (!model.ModelsReady) _ = Download();
    }

    private static void FillCombo(ComboBox box, (string Tag, string Text)[] items, string selected)
    {
        box.Items.Clear();
        foreach (var (tag, text) in items)
        {
            var item = new ComboBoxItem { Content = text, Tag = tag };
            box.Items.Add(item);
            if (tag == selected) box.SelectedItem = item;
        }
        if (box.SelectedItem == null && box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static string ComboTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private static readonly (string, string)[] Protocols =
    [
        (RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"),
        (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"),
        (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)"),
    ];

    private void InitSetupRemoteUi()
    {
        loadingRemoteUi = true;
        var cfg = model.Settings.RemoteAsr;
        FillCombo(SetupRemoteProviderBox, RemoteAsrPresets.All.Select(p => (p.Id, L.T(p.NameKey))).ToArray(), cfg.Provider);
        FillCombo(SetupRemoteProtocolBox, Protocols, RemoteAsrProtocols.Normalize(cfg.Protocol));
        SetupRemoteUrlBox.Text = cfg.BaseUrl;
        FillSetupRemoteModels(cfg.Provider, cfg.Model);
        SetupRemoteKeyBox.Text = "";
        remoteKeyDirty = false;
        SyncSetupRemoteVisibility();
        loadingRemoteUi = false;
    }

    private void FillSetupRemoteModels(string providerId, string? selectedModel)
    {
        var preset = RemoteAsrPresets.Find(providerId);
        var items = preset.Models.Select(opt => (opt.Id, L.T(opt.LabelKey))).ToList();
        items.Add((CustomModelTag, L.T("自定义模型 ID…")));
        var clean = (selectedModel ?? "").Trim();
        var matched = preset.Models.FirstOrDefault(m => m.Id.Equals(clean, StringComparison.OrdinalIgnoreCase));
        var tag = matched != null ? matched.Id : clean.Length == 0 && preset.Models.Length > 0 ? preset.Models[0].Id : CustomModelTag;
        FillCombo(SetupRemoteModelBox, items.ToArray(), tag);
        SetupRemoteCustomModelBox.Text = matched != null ? "" : clean;
        SetupRemoteCustomModelRow.IsVisible = tag == CustomModelTag;
    }

    private void SyncSetupRemoteVisibility()
    {
        var isDs = RemoteAsrProtocols.Normalize(ComboTag(SetupRemoteProtocolBox)) == RemoteAsrProtocols.DeepSeek;
        SetupRemoteModelRow.IsVisible = !isDs;
        if (!isDs) SetupRemoteCustomModelRow.IsVisible = ComboTag(SetupRemoteModelBox) == CustomModelTag;
    }

    private void SetupRemoteProvider_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (loadingRemoteUi) return;
        var preset = RemoteAsrPresets.Find(ComboTag(SetupRemoteProviderBox));
        loadingRemoteUi = true;
        FillCombo(SetupRemoteProtocolBox, Protocols, preset.Protocol);
        SetupRemoteUrlBox.Text = preset.DefaultBaseUrl;
        FillSetupRemoteModels(preset.Id, preset.DefaultModel);
        SyncSetupRemoteVisibility();
        loadingRemoteUi = false;
        SetupRemoteStatus.Text = "";
    }

    private void SetupRemoteProtocol_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!loadingRemoteUi) SyncSetupRemoteVisibility();
    }

    private void SetupRemoteModel_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!loadingRemoteUi) SyncSetupRemoteVisibility();
    }

    private void SetupRemoteKey_Changed(object? sender, TextChangedEventArgs e)
    {
        if (!loadingRemoteUi) remoteKeyDirty = true;
    }

    private RemoteAsrSettings ReadSetupRemoteForm()
    {
        var proto = RemoteAsrProtocols.Normalize(ComboTag(SetupRemoteProtocolBox));
        var modelId = "";
        if (proto != RemoteAsrProtocols.DeepSeek)
        {
            var tag = ComboTag(SetupRemoteModelBox);
            modelId = tag == CustomModelTag ? (SetupRemoteCustomModelBox.Text ?? "").Trim() : tag;
        }
        var provider = ComboTag(SetupRemoteProviderBox);
        return new RemoteAsrSettings
        {
            Provider = string.IsNullOrWhiteSpace(provider) ? RemoteAsrPresets.DeepSeek : provider,
            Protocol = proto,
            BaseUrl = (SetupRemoteUrlBox.Text ?? "").Trim(),
            Model = modelId,
            Language = model.Settings.RemoteAsr.Language,
            TimeoutSeconds = model.Settings.RemoteAsr.EffectiveTimeoutSeconds(),
            FallbackToLocal = model.Settings.RemoteAsr.FallbackToLocal,
        };
    }

    private string TypedRemoteKey => (SetupRemoteKeyBox.Text ?? "").Trim();

    private string? EffectiveSetupRemoteKey() => TypedRemoteKey.Length > 0 ? TypedRemoteKey : AIKey.Read(RemoteAsrSettings.KeyId);

    private async void SetupRemoteTest_Click(object? sender, RoutedEventArgs e)
    {
        if (remoteBusy) return;
        remoteBusy = true;
        SetupRemoteStatus.Foreground = Palette.Grey;
        SetupRemoteStatus.Text = L.T("正在测试连接…");
        RenderModels();
        try
        {
            var res = await RemoteAsrRecognizer.TestConnectionAsync(ReadSetupRemoteForm(), EffectiveSetupRemoteKey());
            SetupRemoteStatus.Foreground = res.Ok ? Palette.OnAir : Palette.Warn;
            SetupRemoteStatus.Text = res.Message;
        }
        finally
        {
            remoteBusy = false;
            RenderModels();
        }
    }

    private async void SetupRemoteSave_Click(object? sender, RoutedEventArgs e)
    {
        if (remoteBusy) return;
        var cfg = ReadSetupRemoteForm();
        if (!cfg.HasValidEndpoint())
        {
            SetupRemoteStatus.Foreground = Palette.Warn;
            SetupRemoteStatus.Text = L.T("请输入有效的远程 ASR 接口地址");
            return;
        }
        var preset = RemoteAsrPresets.Find(cfg.Provider);
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(EffectiveSetupRemoteKey()))
        {
            SetupRemoteStatus.Foreground = Palette.Warn;
            SetupRemoteStatus.Text = L.T("请先填写远程 ASR 的 API Key");
            return;
        }
        remoteBusy = true;
        SetupRemoteStatus.Foreground = Palette.Grey;
        SetupRemoteStatus.Text = model.Models.IsVadReady ? L.T("正在保存并应用…") : L.T("正在下载轻量语音检测模型（约 1.8 MB）…");
        RenderModels();
        try
        {
            var typed = TypedRemoteKey;
            var saveKey = remoteKeyDirty && (typed.Length > 0 || !preset.RequiresKey);
            var ok = await model.ApplyRemoteAsrSettings(useRemote: true, cfg, typed, apiKeyTouched: saveKey);
            if (ok)
            {
                if (saveKey)
                {
                    loadingRemoteUi = true;
                    SetupRemoteKeyBox.Text = "";
                    loadingRemoteUi = false;
                    remoteKeyDirty = false;
                }
                SetupRemoteStatus.Foreground = Palette.OnAir;
                SetupRemoteStatus.Text = L.T("✓ 远程已就绪");
            }
            else
            {
                SetupRemoteStatus.Foreground = Palette.Warn;
                SetupRemoteStatus.Text = L.T("下载语音检测模型失败，请检查网络后重试");
            }
        }
        finally
        {
            remoteBusy = false;
            RenderModels();
            RenderSteps();
        }
    }

    private async Task Download()
    {
        var target = model.ActiveAsrModel;
        var cts = new CancellationTokenSource();
        download = cts;
        RenderModels();
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (download != cts) return;
            ModelProgress.Value = (double)p.Done / Math.Max(1, p.Total);
            UiText.Set(ModelText, TextBlock.TextProperty, () => L.F("下载中  {0} / {1} MB", p.Done / 1_048_576, p.Total / 1_048_576));
        });
        try
        {
            await model.Models.Download(target, progress, cts.Token);
            if (download != cts) return;
            UiText.Set(ModelText, TextBlock.TextProperty, () => L.T("正在加载模型…"));
            await model.EnsureEngines();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (download == cts)
                UiText.Set(ModelText, TextBlock.TextProperty, () => L.T("下载失败：") + (e.InnerException?.Message ?? e.Message) + L.T("。请检查网络后点「重新下载」。"));
        }
        if (download == cts) download = null;
        RenderModels();
        RenderSteps();
    }

    private void Model_Click(object? sender, RoutedEventArgs e) => _ = Download();

    // MARK: A try

    private void OnStateChanged() => Dispatcher.UIThread.Post(RenderTryButton);

    private void RenderTryButton()
    {
        var listening = model.IsListening;
        TryBtn.IsEnabled = listening || model.ModelsReady;
        UiText.Set(TryBtn, ContentProperty, () => L.T(listening ? "停止收听" : "开始收听"));
        TryBtn.Classes.Set("primary", !listening);
        TryBtn.Classes.Set("onair", listening);
    }

    private async void Try_Click(object? sender, RoutedEventArgs e)
    {
        if (model.ListeningRun is { } run)
        {
            App.Instance.RequestEndMeeting(run, sender as Control);
            return;
        }
        await App.Instance.StartListening(showLive: false);
        if (model.IsListening) UiText.Set(TryDst, TextBlock.TextProperty, () => L.T("收听中…现在播放一段视频"));
        RenderPermissions();
    }

    private void OnSubtitle(MeetingController.Subtitle s)
    {
        if (s.Source.Length == 0) return;
        UiText.Set(TryDst, TextBlock.TextProperty, () => s.Translation.Length > 0
            ? (s.Translation.Length > 80 ? "…" + s.Translation[^80..] : s.Translation) : L.T("（译文稍后出现）"));
        TrySrc.Text = s.Source.Length > 120 ? "…" + s.Source[^120..] : s.Source;
    }

    // MARK: An AI service

    /// Platforms offered here: those with a model to start from (the rest are set up in settings).
    private static readonly ProviderPreset[] Quick = ProviderPreset.All.Where(p => p.Models.Length > 0).ToArray();

    private ProviderPreset Chosen => Quick.FirstOrDefault(p => p.Id == (SetupPreset.SelectedItem as ComboBoxItem)?.Tag as string) ?? Quick[0];

    private void FillPresets()
    {
        foreach (var p in Quick)
            SetupPreset.Items.Add(UiText.Bind(new ComboBoxItem { Tag = p.Id }, (ContentProperty, () => L.T(p.Name))));
        var current = model.Settings.ActiveProvider()?.Preset;
        var items = SetupPreset.Items.Cast<ComboBoxItem>().ToList();
        SetupPreset.SelectedItem = items.FirstOrDefault(i => (string?)i.Tag == current) ?? items.FirstOrDefault(i => (string?)i.Tag == "ucloud") ?? items[0];
    }

    private void SetupPreset_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (model != null) RenderKey();
    }

    private void RenderKey()
    {
        var ai = model.Ai;
        var chosen = Chosen;
        UiText.Set(KeyText, TextBlock.TextProperty, () => ai.Current?.Preset != chosen.Id ? L.T(chosen.Hint ?? "") : ai.State switch
        {
            AiClient.KeyState.Ok => L.F("✓ {0} 可用", ai.Describe),
            AiClient.KeyState.Checking => L.T("验证中…"),
            AiClient.KeyState.Invalid => L.T("这个 key 不可用"),
            AiClient.KeyState.Unreachable => ai.CheckError ?? L.T("暂时连不上，请检查网络"),
            AiClient.KeyState.Unchecked => L.T("已保存"),
            _ => L.T(chosen.Hint ?? ""),
        });
        KeyText.Foreground = ai.Current?.Preset == chosen.Id && ai.State is AiClient.KeyState.Invalid or AiClient.KeyState.Unreachable
            ? Palette.Warn : Palette.Grey;
    }

    /// Sets up (or updates) the chosen platform as the service in use, with its first model.
    private async void Key_Click(object? sender, RoutedEventArgs e)
    {
        var k = (KeyBox.Text ?? "").Trim();
        if (k.Length == 0 && !Chosen.KeyOptional) return;
        var s = model.Settings;
        var p = s.Providers.FirstOrDefault(x => x.Preset == Chosen.Id);
        if (p == null)
        {
            p = Chosen.Create();
            s.Providers.Add(p);
        }
        if (k.Length > 0) AIKey.Save(p.Id, k);
        s.ActiveProviderId = p.Id;
        model.SaveSettings();
        KeyBox.Text = "";
        KeyBtn.IsEnabled = false;
        model.Ai.Refresh();
        await model.Ai.Check();
        KeyBtn.IsEnabled = true;
        RenderKey();
    }

    private void GetKey_Click(object? sender, RoutedEventArgs e) => MacWindows.Open(Chosen.KeyUrl);

    private void Back_Click(object? sender, RoutedEventArgs e) => Go(page - 1);

    // MARK: 同声传译

    /// BlackHole, there or not (installed while this window waited: seen when it comes back to the front).
    private void RenderVirtualMic()
    {
        var installed = MacVirtualMic.Installed;
        model.VirtualMicSeen(installed);
        var reload = MacVirtualMic.NeedsReload;
        UiText.Set(VirtualMicText, TextBlock.TextProperty, () => installed ? L.T("✓ 已安装 BlackHole 2ch 虚拟麦克风") : reload ? L.T("BlackHole 已安装，还没生效") : L.T("还没有虚拟麦克风"));
        VirtualMicText.Foreground = installed ? Palette.OnAir : Palette.Ink;
        UiText.Set(VirtualMicHelp, TextBlock.TextProperty, () => reload
            ? L.F("系统的音频服务还没加载它：在「终端」里运行 {0}（或重启电脑），再回到这里就能识别。", MacVirtualMic.Reload)
            : L.F("BlackHole 是免费开源的虚拟声卡：去官网下载安装，或在「终端」里运行 {0}。", MacVirtualMic.Brew));
        VirtualMicDownloadBtn.IsVisible = !reload;
        UiText.Set(VirtualMicCopyBtn, ContentProperty, () => reload ? L.T("复制命令") : L.T("复制安装命令"));
        VirtualMicHelp.IsVisible = !installed;
        VirtualMicButtons.IsVisible = !installed;
        var was = SpeakOn.Tag;
        SpeakOn.Tag = "loading";
        SpeakOn.IsChecked = model.Settings.SpeakEnabled;
        SpeakOn.Tag = was;
    }

    private void VirtualMicDownload_Click(object? sender, RoutedEventArgs e) => MacWindows.Open(MacVirtualMic.Download);

    private async void VirtualMicBrew_Click(object? sender, RoutedEventArgs e)
    {
        var command = MacVirtualMic.NeedsReload ? MacVirtualMic.Reload : MacVirtualMic.Brew;
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(command);
        model.Say(L.F("已复制：{0}", command));
    }

    private void Speak_Changed(object? sender, RoutedEventArgs e)
    {
        if (model == null || SpeakOn.Tag is "loading") return;
        model.SetSpeak(SpeakOn.IsChecked == true);
    }

    private void Next_Click(object? sender, RoutedEventArgs e)
    {
        if (page < pages.Length - 1)
        {
            Go(page + 1);
            return;
        }
        model.Settings.OnboardingDone = true;
        model.SaveSettings();
        Close();
        if (model.IsListening) App.Instance.ShowLive();
        else App.Instance.OpenRecords();
    }
}
