using HuiYi.Localization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HuiYi.Speak;
using HuiYi.Speech;

namespace HuiYi.App;

/// First run as a four-page wizard: the on-device models, a try with whatever the PC plays, the
/// Ling key (optional), and speaking into the meeting (optional, needs the virtual mic).
public partial class SetupWindow : Window
{
    private const string CustomModelTag = "__custom__";
    private static readonly string[] StepNames = ["识别方式", "试听", "AI 服务", "同声传译"];
    private readonly AppModel model;
    private readonly FrameworkElement[] pages;
    private CancellationTokenSource? download;
    private int page;
    private bool selectingRemote;
    private bool loadingRemoteUi;
    private bool remoteKeyDirty;
    private bool remoteBusy;

    public SetupWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        pages = [Page0, Page1, Page2, Page3];
        PropertyChangedEventManager.AddHandler(L.Instance, LanguageChanged, "Item[]");
        UiText.Set(this, "Title", () => L.F("{0} · 开始使用", L.T("会译")));
        Heading.Text = Brand.Name;
        Icon = Icons.Mark(64, false);
        Logo.Source = Icons.Mark(80, true);
        SpeakOn.IsChecked = model.Settings.SpeakEnabled;
        model.Subtitle += OnSubtitle;
        model.StateChanged += RenderTryButton;
        model.Ai.Changed += () => Dispatcher.BeginInvoke(RenderKey);
        FillPresets();
        Activated += (_, _) => RenderCable();
        Closed += (_, _) =>
        {
            model.Subtitle -= OnSubtitle;
            model.StateChanged -= RenderTryButton;
            download?.Cancel();
        };
        selectingRemote = model.Settings.UseRemoteAsr;
        InitSetupRemoteUi();
        RenderModels();
        RenderKey();
        RenderCable();
        Go(0);
        if (!selectingRemote && !model.ModelsReady) _ = Download();
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Heading.Text = Brand.Name;
        RenderSteps();
        RenderModels();
    }

    /// Developer snapshot: open on a given step.
    public void ShowStep(int step) => Go(step);

    private void Go(int to)
    {
        page = Math.Clamp(to, 0, pages.Length - 1);
        for (var i = 0; i < pages.Length; i++) pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = page == 0 ? Visibility.Collapsed : Visibility.Visible;
        UiText.Set(NextBtn, "Content", () => page == pages.Length - 1 ? L.T("完成") : page >= 2 ? L.T("下一步（可跳过）") : L.T("下一步"));
        RenderSteps();
        RenderModels();
    }

    /// The left rail: done steps get a tick, the current one is bright.
    private void RenderSteps()
    {
        Steps.Children.Clear();
        for (var i = 0; i < StepNames.Length; i++)
        {
            var current = i == page;
            var done = i < page || (i == 0 && model.ModelsReady);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            var dot = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 10, 0),
                Background = current ? Theme.Primary : done ? Theme.OnAir : Theme.NightRaised,
                Child = new TextBlock
                {
                    Text = done && !current ? "✓" : (i + 1).ToString(), Foreground = Brushes.White, FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            row.Children.Add(dot);
            row.Children.Add(new TextBlock
            {
                Text = L.T(StepNames[i]), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                Foreground = current ? Brushes.White : Theme.NightMuted, FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal,
            });
            Steps.Children.Add(row);
        }
    }

    private void RenderModels()
    {
        var active = model.ActiveAsrModel;
        var ready = model.ModelsReady;
        var localReady = model.Models.IsReady(active);
        if (selectingRemote)
        {
            UiText.Set(ModelSummary, "Text", () => L.T("仅需约 1.8 MB 轻量语音检测 · 极低 CPU 占用 · 可随时在设置中切回本地"));
        }
        else
        {
            var totalMb = model.Models.TotalBytesFor(active) / 1_048_576.0;
            UiText.Set(ModelSummary, "Text", () => L.F("约 {0:0} MB · 可随时在设置中切换或增删模型", totalMb));
        }

        RenderModelChoices(active);
        SetupLocalHint.Visibility = selectingRemote ? Visibility.Collapsed : Visibility.Visible;
        SetupLocalDownloadPanel.Visibility = selectingRemote ? Visibility.Collapsed : Visibility.Visible;
        SetupRemotePanel.Visibility = selectingRemote ? Visibility.Visible : Visibility.Collapsed;
        SetupRemoteTestBtn.IsEnabled = !remoteBusy;
        SetupRemoteSaveBtn.IsEnabled = !remoteBusy;

        if (!selectingRemote)
        {
            if (localReady) ModelProgress.Value = 1;
            else if (download == null) ModelProgress.Value = (double)model.Models.VerifiedBytesFor(active) / Math.Max(1, model.Models.TotalBytesFor(active));
            if (localReady) UiText.Set(ModelText, "Text", () => L.T("✓ 模型已就绪"));
            else if (download == null) UiText.Set(ModelText, "Text", () => L.T("尚未下载"));
            ModelBtn.Visibility = localReady || download != null ? Visibility.Collapsed : Visibility.Visible;
            UiText.Set(ModelBtn, "Content", () => L.T("下载"));
        }

        RenderTryButton();
        NextBtn.IsEnabled = page != 0 || ready;
        UiText.Set(DoneHint, "Text", () => page == 0 && !ready
            ? (selectingRemote ? L.T("保存并启用远程 ASR 后即可继续") : L.T("下载完成后才能继续"))
            : "");
    }

    private void RenderModelChoices(AsrModel active)
    {
        SetupModelList.Children.Clear();
        foreach (var info in AsrModels.All)
        {
            var selected = !selectingRemote && info.Model == active;
            var installed = model.Models.IsReady(info.Model);
            var picked = info.Model;
            SetupModelList.Children.Add(MakeModelChoiceCard(
                L.T(info.NameKey),
                L.T(info.DescKey),
                selected,
                installed ? L.T("✓ 模型已就绪") : "",
                () => _ = PickSetupModel(picked)));
        }

        var remoteReady = model.Settings.UseRemoteAsr && model.ModelsReady;
        SetupModelList.Children.Add(MakeModelChoiceCard(
            L.T("远程 ASR（低 CPU · 云端或自建）"),
            L.T("支持 DeepSeek ASR、硅基流动、Groq 及自建服务 · 仅需下载约 1.8 MB 语音检测"),
            selectingRemote,
            remoteReady ? L.T("✓ 远程已就绪") : "",
            PickSetupRemote));
    }

    private Border MakeModelChoiceCard(string titleText, string descText, bool selected, string badgeText, Action onClick)
    {
        var card = new Border
        {
            Background = selected ? Theme.PrimarySoft : Theme.Surface,
            BorderBrush = selected ? Theme.Primary : Theme.Line,
            BorderThickness = new Thickness(selected ? 1.5 : 1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 7),
            Cursor = Cursors.Hand,
        };
        var row = new DockPanel();
        var badge = new TextBlock
        {
            Text = badgeText,
            Foreground = Theme.OnAir,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
        };
        DockPanel.SetDock(badge, Dock.Right);
        row.Children.Add(badge);

        var radio = new Ellipse
        {
            Width = 14, Height = 14,
            Stroke = selected ? Theme.Primary : Theme.LineStrong,
            StrokeThickness = selected ? 4.5 : 1.5,
            Fill = Theme.Surface,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        DockPanel.SetDock(radio, Dock.Left);
        row.Children.Add(radio);

        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
        });
        text.Children.Add(new TextBlock
        {
            Text = descText,
            FontSize = 11.5,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        row.Children.Add(text);
        card.Child = row;
        card.MouseLeftButtonUp += (_, _) => onClick();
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

    private void InitSetupRemoteUi()
    {
        loadingRemoteUi = true;
        var cfg = model.Settings.RemoteAsr;
        FillCombo(SetupRemoteProviderBox, RemoteAsrPresets.All.Select(p => (p.Id, L.T(p.NameKey))).ToArray(), cfg.Provider);
        FillCombo(SetupRemoteProtocolBox, [
            (RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"),
            (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"),
            (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)"),
        ], RemoteAsrProtocols.Normalize(cfg.Protocol));
        SetupRemoteUrlBox.Text = cfg.BaseUrl;
        FillSetupRemoteModels(cfg.Provider, cfg.Model);
        SetupRemoteKeyBox.Password = "";
        remoteKeyDirty = false;
        SyncSetupRemoteVisibility();
        loadingRemoteUi = false;
    }

    private void FillSetupRemoteModels(string providerId, string? selectedModel)
    {
        var preset = RemoteAsrPresets.Find(providerId);
        var items = new List<(string Tag, string Text)>();
        foreach (var opt in preset.Models)
            items.Add((opt.Id, L.T(opt.LabelKey)));
        items.Add((CustomModelTag, L.T("自定义模型 ID…")));

        var clean = (selectedModel ?? "").Trim();
        var matched = preset.Models.FirstOrDefault(m => m.Id.Equals(clean, StringComparison.OrdinalIgnoreCase));
        var tag = matched != null
            ? matched.Id
            : clean.Length == 0 && preset.Models.Length > 0
                ? preset.Models[0].Id
                : CustomModelTag;
        FillCombo(SetupRemoteModelBox, items.ToArray(), tag);
        SetupRemoteCustomModelBox.Text = matched != null ? "" : clean;
        SetupRemoteCustomModelRow.Visibility = tag == CustomModelTag ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncSetupRemoteVisibility()
    {
        var isDs = RemoteAsrProtocols.Normalize(ComboTag(SetupRemoteProtocolBox)) == RemoteAsrProtocols.DeepSeek;
        SetupRemoteModelRow.Visibility = isDs ? Visibility.Collapsed : Visibility.Visible;
        if (!isDs)
            SetupRemoteCustomModelRow.Visibility = ComboTag(SetupRemoteModelBox) == CustomModelTag ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetupRemoteProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loadingRemoteUi) return;
        var preset = RemoteAsrPresets.Find(ComboTag(SetupRemoteProviderBox));
        loadingRemoteUi = true;
        FillCombo(SetupRemoteProtocolBox, [
            (RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"),
            (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"),
            (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)"),
        ], preset.Protocol);
        SetupRemoteUrlBox.Text = preset.DefaultBaseUrl;
        FillSetupRemoteModels(preset.Id, preset.DefaultModel);
        SyncSetupRemoteVisibility();
        loadingRemoteUi = false;
        SetupRemoteStatus.Text = "";
    }

    private void SetupRemoteProtocol_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingRemoteUi) SyncSetupRemoteVisibility();
    }

    private void SetupRemoteModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!loadingRemoteUi) SyncSetupRemoteVisibility();
    }

    private void SetupRemoteKey_Changed(object sender, RoutedEventArgs e)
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
            modelId = tag == CustomModelTag ? SetupRemoteCustomModelBox.Text.Trim() : tag;
        }
        return new RemoteAsrSettings
        {
            Provider = string.IsNullOrWhiteSpace(ComboTag(SetupRemoteProviderBox)) ? RemoteAsrPresets.DeepSeek : ComboTag(SetupRemoteProviderBox),
            Protocol = proto,
            BaseUrl = SetupRemoteUrlBox.Text.Trim(),
            Model = modelId,
            Language = model.Settings.RemoteAsr.Language,
            TimeoutSeconds = model.Settings.RemoteAsr.EffectiveTimeoutSeconds(),
            FallbackToLocal = model.Settings.RemoteAsr.FallbackToLocal,
        };
    }

    private string? EffectiveSetupRemoteKey()
    {
        var typed = SetupRemoteKeyBox.Password.Trim();
        return typed.Length > 0 ? typed : AIKey.Read(RemoteAsrSettings.KeyId);
    }

    private async void SetupRemoteTest_Click(object sender, RoutedEventArgs e)
    {
        if (remoteBusy) return;
        remoteBusy = true;
        SetupRemoteStatus.Foreground = Theme.Grey;
        SetupRemoteStatus.Text = L.T("正在测试连接…");
        RenderModels();
        try
        {
            var res = await RemoteAsrRecognizer.TestConnectionAsync(ReadSetupRemoteForm(), EffectiveSetupRemoteKey());
            SetupRemoteStatus.Foreground = res.Ok ? Theme.OnAir : Theme.Warn;
            SetupRemoteStatus.Text = res.Message;
        }
        finally
        {
            remoteBusy = false;
            RenderModels();
        }
    }

    private async void SetupRemoteSave_Click(object sender, RoutedEventArgs e)
    {
        if (remoteBusy) return;
        var cfg = ReadSetupRemoteForm();
        if (!cfg.HasValidEndpoint())
        {
            SetupRemoteStatus.Foreground = Theme.Warn;
            SetupRemoteStatus.Text = L.T("请输入有效的远程 ASR 接口地址");
            return;
        }
        var preset = RemoteAsrPresets.Find(cfg.Provider);
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(EffectiveSetupRemoteKey()))
        {
            SetupRemoteStatus.Foreground = Theme.Warn;
            SetupRemoteStatus.Text = L.T("请先填写远程 ASR 的 API Key");
            return;
        }

        remoteBusy = true;
        SetupRemoteStatus.Foreground = Theme.Grey;
        SetupRemoteStatus.Text = model.Models.IsVadReady ? L.T("正在保存并应用…") : L.T("正在下载轻量语音检测模型（约 1.8 MB）…");
        RenderModels();
        try
        {
            var typed = SetupRemoteKeyBox.Password.Trim();
            var saveKey = remoteKeyDirty && (typed.Length > 0 || !preset.RequiresKey);
            var ok = await model.ApplyRemoteAsrSettings(useRemote: true, cfg, typed, apiKeyTouched: saveKey);
            if (ok)
            {
                if (saveKey)
                {
                    SetupRemoteKeyBox.Password = "";
                    remoteKeyDirty = false;
                }
                SetupRemoteStatus.Foreground = Theme.OnAir;
                SetupRemoteStatus.Text = L.T("✓ 远程已就绪");
            }
            else
            {
                SetupRemoteStatus.Foreground = Theme.Warn;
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
            UiText.Set(ModelText, "Text", () => L.F("下载中  {0} / {1} MB", p.Done / 1_048_576, p.Total / 1_048_576));
        });
        try
        {
            await model.Models.Download(target, progress, cts.Token);
            if (download != cts) return;
            UiText.Set(ModelText, "Text", () => L.T("正在加载模型…"));
            await model.EnsureEngines();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (download == cts)
                UiText.Set(ModelText, "Text", () => L.T("下载失败：") + (e.InnerException?.Message ?? e.Message) + L.T("。请检查网络后点「重新下载」。"));
        }
        if (download == cts) download = null;
        RenderModels();
        RenderSteps();
    }

    private void Model_Click(object sender, RoutedEventArgs e) => _ = Download();

    private async void Try_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (model.ListeningRun is { } run)
        {
            app.RequestEndMeeting(run, sender as FrameworkElement);
            return;
        }
        await app.StartListening();
        if (model.IsListening) UiText.Set(TryDst, "Text", () => L.T("收听中…现在播放一段视频"));
    }

    private void RenderTryButton()
    {
        var listening = model.IsListening;
        TryBtn.IsEnabled = listening || model.ModelsReady;
        UiText.Set(TryBtn, "Content", () => L.T(listening ? "停止收听" : "开始收听"));
        TryBtn.Style = (Style)FindResource(listening ? "OnAirBtn" : "PrimaryBtn");
    }

    private void OnSubtitle(MeetingController.Subtitle s)
    {
        if (s.Source.Length == 0) return;
        UiText.Set(TryDst, "Text", () => s.Translation.Length > 0 ? (s.Translation.Length > 80 ? "…" + s.Translation[^80..] : s.Translation) : L.T("（译文稍后出现）"));
        TrySrc.Text = s.Source.Length > 120 ? "…" + s.Source[^120..] : s.Source;
    }

    /// Platforms offered here: those with a model to start from (the rest are set up in settings).
    private static readonly ProviderPreset[] Quick = ProviderPreset.All.Where(p => p.Models.Length > 0).ToArray();

    private ProviderPreset Chosen => Quick.FirstOrDefault(p => p.Id == (SetupPreset.SelectedItem as ComboBoxItem)?.Tag as string) ?? Quick[0];

    private void FillPresets()
    {
        foreach (var p in Quick) SetupPreset.Items.Add(UiText.Bind(new ComboBoxItem { Content = L.T(p.Name), Tag = p.Id }, ("Content", () => L.T(p.Name))));
        var current = model.Settings.ActiveProvider()?.Preset;
        SetupPreset.SelectedItem = SetupPreset.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current)
                                   ?? SetupPreset.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == "ucloud");
    }

    private void SetupPreset_Changed(object sender, SelectionChangedEventArgs e) => RenderKey();

    private void RenderKey()
    {
        var ai = model.Ai;
        UiText.Set(KeyText, "Text", () => ai.Current?.Preset != Chosen.Id ? L.T(Chosen.Hint ?? "") : ai.State switch
        {
            AiClient.KeyState.Ok => L.F("✓ {0} 可用", ai.Describe),
            AiClient.KeyState.Checking => L.T("验证中…"),
            AiClient.KeyState.Invalid => L.T("这个 key 不可用"),
            AiClient.KeyState.Unreachable => ai.CheckError ?? L.T("暂时连不上，请检查网络"),
            AiClient.KeyState.Unchecked => L.T("已保存"),
            _ => L.T(Chosen.Hint ?? ""),
        });
        KeyText.Foreground = ai.Current?.Preset == Chosen.Id && ai.State is AiClient.KeyState.Invalid or AiClient.KeyState.Unreachable
            ? Theme.Warn : Theme.Grey;
    }

    /// Sets up (or updates) the chosen platform as the service in use, with its first model.
    private async void Key_Click(object sender, RoutedEventArgs e)
    {
        var k = KeyBox.Password.Trim();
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
        KeyBox.Clear();
        KeyBtn.IsEnabled = false;
        model.Ai.Refresh();
        await model.Ai.Check();
        KeyBtn.IsEnabled = true;
        RenderKey();
    }

    private void GetKey_Click(object sender, RoutedEventArgs e) => Native.Open(Chosen.KeyUrl);

    private void RenderCable()
    {
        if (installing) return;
        var ok = VirtualCable.Installed;
        UiText.Set(CableText, "Text", () => ok ? L.T("✓ 已安装 VB-CABLE 虚拟麦克风") : L.T("还没有虚拟麦克风"));
        UiText.Set(CableHelp, "Text", () => ok ? "" : L.T("从 VB-Audio 官网下载免费的 VB-CABLE，校验后打开它的安装程序，需要管理员权限。"));
        CableHelp.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        CableBtn.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        CableBtn.IsEnabled = true;
        UiText.Set(CableBtn, "Content", () => L.T("一键安装"));
    }

    private bool installing;

    private async void Cable_Click(object sender, RoutedEventArgs e)
    {
        installing = true;
        CableBtn.IsEnabled = false;
        UiText.Set(CableBtn, "Content", () => L.T("安装中…"));
        var message = await model.InstallCable(new Progress<string>(m => CableHelp.Text = m));
        installing = false;
        RenderCable();
        if (message != null)
        {
            CableHelp.Visibility = Visibility.Visible;
            CableHelp.Text = message;
        }
    }

    private void Speak_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        model.Settings.SpeakEnabled = SpeakOn.IsChecked == true;
        model.SaveSettings();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => Go(page - 1);

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (page < pages.Length - 1)
        {
            Go(page + 1);
            return;
        }
        model.Settings.OnboardingDone = true;
        model.SaveSettings();
        Close();
        if (model.IsListening) ((App)Application.Current).ShowLive();
        else ((App)Application.Current).OpenMain();
    }
}
