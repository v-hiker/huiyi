using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speak;
using HuiYi.Speech;
using HuiYi.Sync;

namespace HuiYi.Mac;

/// Settings (the Windows app's SettingsWindow), page for page: 字幕, AI 服务, 同声传译, 会议, 云同步,
/// 通用. The meeting-app watch, launch at login and updates come with phases 4 and 6
/// (docs/superpowers/plans/2026-12-10-mac-03-settings.md). Every page is built from the settings,
/// so a new interface language builds them again, on the same page.
public sealed partial class SettingsWindow : Window
{
    /// The Windows app's tab numbers, which `App.OpenSettings` callers use.
    public const int Subtitles = 0, AiServices = 1, Interpreting = 2, Meetings = 3, Sync = 4, General = 5;

    private readonly MacAppModel model;
    private bool loading = true;
    private bool closing;
    private int page;
    private readonly ContentControl pageHost = new();
    private readonly StackPanel tabs = new() { Orientation = Orientation.Horizontal };

    public SettingsWindow(MacAppModel model)
    {
        this.model = model;
        UiText.Set(this, TitleProperty, () => L.F("{0} · 设置", Brand.Name));
        Icon = Icons.Window();
        Width = 660;
        Height = 680;
        MinWidth = 580;
        MinHeight = 480;
        Background = Palette.Ground;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var tabBar = new Border
        {
            Background = Palette.SegTrack, CornerRadius = new CornerRadius(7), Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 4), Child = tabs,
        };
        DockPanel.SetDock(tabBar, Dock.Top);
        Content = new LayoutTransformControl
        {
            LayoutTransform = ReadingScale.UiTransform,
            Child = new DockPanel { Children = { tabBar, pageHost } },
        };

        void OnLanguage() => Dispatcher.UIThread.Post(Rebuild);
        void OnAi() => Dispatcher.UIThread.Post(() =>
        {
            if (closing) return;
            RenderKey();
            RenderVoiceClone();
            RenderVoices();
        });
        void OnSpeak() => Dispatcher.UIThread.Post(RenderSpeakState);
        void OnState() => Dispatcher.UIThread.Post(() =>
        {
            if (closing) return;
            var was = loading;
            loading = true;
            if (translateOn != null) translateOn.IsChecked = model.Settings.TranslationOn;
            if (templateDefaultBox is { IsDropDownOpen: false }) FillTemplates();
            loading = was;
            RenderModels();
            RenderSyncStatus();
        });
        void OnVoices() => Dispatcher.UIThread.Post(RenderVoiceLibraryCount);
        void OnGlossary() => Dispatcher.UIThread.Post(RenderGlossaryHelp);
        L.Changed += OnLanguage;
        model.Ai.Changed += OnAi;
        model.StateChanged += OnState;
        model.SpeakChanged += OnSpeak;
        model.Voices.Changed += OnVoices;
        model.Glossary.Changed += OnGlossary;
        App.Updates.Changed += OnUpdates;
        Activated += (_, _) =>
        {
            _ = RefreshMics();
            MacVoices.Refresh();
            RenderVoices();
            RenderVoiceLibraryCount();
            RenderModels();
            RenderSyncStatus();
        };
        Closing += (_, _) => closing = true;
        Closed += (_, _) =>
        {
            L.Changed -= OnLanguage;
            model.Ai.Changed -= OnAi;
            model.StateChanged -= OnState;
            model.SpeakChanged -= OnSpeak;
            model.Voices.Changed -= OnVoices;
            model.Glossary.Changed -= OnGlossary;
            App.Updates.Changed -= OnUpdates;
            modelDownloadCts?.Cancel();
            FlushCloneVoiceId();
            StopAndDisposeRecorder();
            try { voiceCloneCts?.Cancel(); } catch (ObjectDisposedException) { }
        };
        Rebuild();
    }

    /// Opens one page (a Windows tab number).
    public void ShowPage(int tab)
    {
        page = tab is AiServices or Interpreting or Meetings or Sync or General ? tab : Subtitles;
        RenderTabs();
        pageHost.Content = pages.GetValueOrDefault(page);
    }

    private readonly Dictionary<int, Control> pages = [];

    private void Rebuild()
    {
        loading = true;
        pages.Clear();
        pages[Subtitles] = Scroll(BuildSubtitles());
        pages[AiServices] = Scroll(BuildAi());
        pages[Interpreting] = Scroll(BuildInterpreting());
        pages[Meetings] = Scroll(BuildMeetings());
        pages[Sync] = Scroll(BuildSync());
        pages[General] = Scroll(BuildGeneral());
        loading = false;
        ShowPage(page);
        _ = RefreshMics();
    }

    private void RenderTabs()
    {
        tabs.Children.Clear();
        foreach (var (tab, name) in new[] { (Subtitles, "字幕"), (AiServices, "AI 服务"), (Interpreting, "同声传译"), (Meetings, "会议"), (Sync, "云同步"), (General, "通用") })
        {
            var button = new RadioButton { Classes = { "tab" }, Content = L.T(name), GroupName = "settings-page", IsChecked = tab == page, Padding = new Thickness(16, 5) };
            button.IsCheckedChanged += (_, _) => { if (button.IsChecked == true && page != tab) ShowPage(tab); };
            tabs.Children.Add(button);
        }
    }

    private static ScrollViewer Scroll(Control content) => new()
    {
        Content = new StackPanel { Margin = new Thickness(24, 10, 24, 16), Spacing = 12, Children = { content } },
    };

    // MARK: Pieces

    private sealed record Choice(string Tag, string Label)
    {
        public override string ToString() => Label;
    }

    private static Border Panel(params Control[] children)
    {
        var stack = new StackPanel();
        foreach (var c in children) stack.Children.Add(c);
        return new Border { Classes = { "panel" }, Child = stack };
    }

    private static StackPanel Pages(params Control[] children)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var c in children) stack.Children.Add(c);
        return stack;
    }

    private static TextBlock Overline(string text) => new() { Text = text, Classes = { "overline" } };

    private static TextBlock Helper(string text = "") => new() { Text = text, Classes = { "helper" } };

    private static TextBlock Plain(string text) => new() { Text = text, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    /// A label at left and its control at right.
    private static DockPanel Row(string label, Control control, double top = 8)
    {
        DockPanel.SetDock(control, Dock.Right);
        control.VerticalAlignment = VerticalAlignment.Center;
        var row = new DockPanel { Margin = new Thickness(0, top, 0, 0), Children = { control } };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, FontSize = 13, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap });
        return row;
    }

    private CheckBox Switch(string label, bool value, Action<bool> changed, double top = 0)
    {
        var c = new CheckBox { Classes = { "switch" }, Content = label, IsChecked = value, Margin = new Thickness(0, top, 0, 0) };
        c.IsCheckedChanged += (_, _) => { if (!loading) changed(c.IsChecked == true); };
        return c;
    }

    private ComboBox Combo(IEnumerable<(string Tag, string Label)> items, string selected, Action<string>? changed = null, double minWidth = 200)
    {
        var box = new ComboBox { MinWidth = minWidth, MaxDropDownHeight = 360 };
        Fill(box, items, selected);
        if (changed != null) box.SelectionChanged += (_, _) => { if (!loading && box.SelectedItem is Choice c) changed(c.Tag); };
        return box;
    }

    private void Fill(ComboBox box, IEnumerable<(string Tag, string Label)> items, string selected)
    {
        var was = loading;
        loading = true;
        var list = items.Select(i => new Choice(i.Tag, i.Label)).ToList();
        box.ItemsSource = list;
        box.SelectedItem = list.FirstOrDefault(c => c.Tag == selected) ?? list.FirstOrDefault();
        loading = was;
    }

    private static string TagOf(ComboBox? box) => (box?.SelectedItem as Choice)?.Tag ?? "";

    private static Button Btn(string text, string? cls, Action click)
    {
        var b = new Button { Content = text };
        if (cls != null) b.Classes.Add(cls);
        b.Click += (_, _) => click();
        return b;
    }

    private static RadioButton Seg(string text, string group, bool on, Action picked)
    {
        var r = new RadioButton { Classes = { "tab" }, Content = text, GroupName = group, IsChecked = on, Padding = new Thickness(12, 3) };
        r.IsCheckedChanged += (_, _) => { if (r.IsChecked == true) picked(); };
        return r;
    }

    private static Border SegBar(params RadioButton[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in buttons) row.Children.Add(b);
        return new Border { Background = Palette.SegTrack, CornerRadius = new CornerRadius(5), Padding = new Thickness(2), Child = row };
    }

    private static TextBox Secret() => new() { PasswordChar = '•', Width = 280 };

    private void Save() => model.SaveSettings();

    // MARK: 字幕

    private CheckBox? translateOn;
    private ComboBox? listenMicBox;
    private DockPanel? listenMicRow;
    private TextBlock? fromHelp;
    private TextBlock? glossaryHelp;
    private TextBlock? speakerKeywordsCount;
    private TextBlock? voiceLibraryCount;
    private TextBlock? fontText;
    private TextBlock? opacityText;
    private ComboBox? machineBox;
    private TextBlock? machineFallbackHint;

    /// 翻译源: 自动, the free engines, then each AI service added as "{Name} · {Model}" (`ai:<id>`).
    /// The old plain "AI 大模型" choice shows as the service in use, which is what it meant.
    private void FillMachines()
    {
        if (machineBox == null) return;
        var s = model.Settings;
        var selected = s.MachineTranslator;
        if (selected == MachineTranslators.Ai)
            selected = s.ActiveProvider() is { } provider ? MachineTranslators.AiSource(provider.Id) : MachineTranslators.Auto;
        var free = MachineTranslators.All.Select(e => (e.Id, L.T(e.Name)));
        var services = s.Providers.Select(p => (MachineTranslators.AiSource(p.Id), $"{p.Name} · {p.Model}"));
        Fill(machineBox, [(MachineTranslators.Auto, L.T("自动（推荐）")), .. free, .. services], selected);
        if (machineBox.SelectedItem is Choice c) ToolTip.SetTip(machineBox, c.Label);
        machineFallbackHint!.IsVisible = model.TranslationSourceWasRemoved;
    }

    /// Developer snapshot: the translation source picker and its fallback note.
    internal (ComboBox? Box, bool HintShown) MachineForSnapshot => (machineBox, machineFallbackHint?.IsVisible == true);

    private void MachineChanged(string source)
    {
        model.Settings.MachineTranslator = source.Length > 0 ? source : MachineTranslators.Auto;
        model.TranslationSourceWasRemoved = false;
        machineFallbackHint!.IsVisible = false;
        if (machineBox?.SelectedItem is Choice c) ToolTip.SetTip(machineBox, c.Label);
        Save();
    }

    private Control BuildSubtitles()
    {
        var s = model.Settings;

        // 收听
        listenMicBox = Combo([("", L.T("自动（系统麦克风）"))], s.ListenMicId ?? "", tag => { s.ListenMicId = tag.Length > 0 ? tag : null; Save(); }, 220);
        listenMicBox.MaxWidth = 300;
        listenMicRow = Row(L.T("用哪个麦克风"), listenMicBox);
        fromHelp = Helper();
        var listen = Panel(Overline(L.T("收听")),
            Switch(L.T("同时收听麦克风"), s.ListenMic, on => { s.ListenMic = on; Save(); RenderFrom(); }),
            listenMicRow, fromHelp);
        RenderFrom();

        // 翻译
        machineBox = Combo([], "", MachineChanged);
        machineBox.MaxWidth = 300;
        machineFallbackHint = Helper(L.T("所选 AI 服务已删除，翻译源已切换为自动。"));
        FillMachines();
        translateOn = Switch(L.T("翻译字幕"), s.TranslationOn, on => model.SetTranslation(on));
        var translate = Panel(Overline(L.T("翻译")), translateOn,
            Helper(L.T("默认关闭，只显示原文。开会时也可以在实时面板右上角或菜单栏菜单里随时打开。")),
            Row(L.T("译成"), Combo([("auto", L.T("自动")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.Target, tag => { s.Target = tag; Save(); }), 10),
            Helper(L.T("自动：外语译成你的系统语言；对方说你的语言时，译成你的第二语言。")),
            Row(L.T("翻译源"), machineBox, 10),
            Helper(L.T("自动切换免费源。选 AI 后，实时字幕、整句和同传回说都优先用该模型。")),
            machineFallbackHint);

        // 显示
        var display = SegBar(
            Seg(L.T("实时面板"), "display", s.Display == DisplayMode.Notes, () => { if (!loading) App.Instance.SetDisplay(DisplayMode.Notes); }),
            Seg(L.T("悬浮字幕"), "display", s.Display == DisplayMode.Subtitles, () => { if (!loading) App.Instance.SetDisplay(DisplayMode.Subtitles); }));
        var font = new Slider { Classes = { "light" }, Width = 190, Minimum = 16, Maximum = 72, TickFrequency = 2, IsSnapToTickEnabled = true, Value = s.SubtitleFontSize };
        fontText = Plain(L.F("悬浮字幕字号  {0:0}", s.SubtitleFontSize));
        font.ValueChanged += (_, _) =>
        {
            fontText.Text = L.F("悬浮字幕字号  {0:0}", font.Value);
            if (loading) return;
            s.SubtitleFontSize = font.Value;
            Save();
        };
        // Independent reading scales for Records vs Live Panel.
        var readScale = new Slider
        {
            Classes = { "light" }, Width = 190, Minimum = 80, Maximum = 200, TickFrequency = 10, IsSnapToTickEnabled = true,
            Value = Math.Round(AppSettings.ClampReadingScale(s.ReadingScale) * 100),
        };
        var readScaleText = Plain($"{L.T("会议记录文字大小")}  {readScale.Value:0}%");
        readScale.ValueChanged += (_, _) =>
        {
            readScaleText.Text = $"{L.T("会议记录文字大小")}  {readScale.Value:0}%";
            if (loading) return;
            model.SetReadingScale(readScale.Value / 100.0);
        };
        var liveReadScale = new Slider
        {
            Classes = { "light" }, Width = 190, Minimum = 80, Maximum = 200, TickFrequency = 10, IsSnapToTickEnabled = true,
            Value = Math.Round(s.EffectiveLivePanelReadingScale() * 100),
        };
        var liveReadScaleText = Plain($"{L.T("实时面板文字大小")}  {liveReadScale.Value:0}%");
        liveReadScale.ValueChanged += (_, _) =>
        {
            liveReadScaleText.Text = $"{L.T("实时面板文字大小")}  {liveReadScale.Value:0}%";
            if (loading) return;
            model.SetLivePanelReadingScale(liveReadScale.Value / 100.0);
        };
        var opacity = new Slider
        {
            Classes = { "light" }, Width = 190, Minimum = 35, Maximum = 100, TickFrequency = 5, IsSnapToTickEnabled = true,
            Value = Math.Round(AppSettings.ClampOpacity(s.OverlayOpacity) * 100),
        };
        opacityText = Plain(L.F("窗口不透明度  {0:0}%", opacity.Value));
        opacity.ValueChanged += (_, _) =>
        {
            opacityText.Text = L.F("窗口不透明度  {0:0}%", opacity.Value);
            if (loading) return;
            s.OverlayOpacity = AppSettings.ClampOpacity(opacity.Value / 100.0);
            Save();
            App.Instance.ApplyOverlayOpacity();
        };
        DockPanel SliderRow(TextBlock label, Slider slider, double top)
        {
            DockPanel.SetDock(slider, Dock.Right);
            return new DockPanel { Margin = new Thickness(0, top, 0, 0), Children = { slider, label } };
        }
        var show = Panel(Overline(L.T("显示")),
            Row(L.T("收听时打开"), display, 0),
            SliderRow(fontText, font, 8),
            SliderRow(readScaleText, readScale, 4),
            SliderRow(liveReadScaleText, liveReadScale, 4),
            Helper(L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。")),
            SliderRow(opacityText, opacity, 4),
            Helper(L.T("调整实时面板和悬浮字幕的整体不透明度，方便透视查看背后的演示或会议画面。")),
            Switch(L.T("共享屏幕时，对对方隐藏实时面板和字幕"), s.HideFromCaptures, on => { s.HideFromCaptures = on; Save(); App.Instance.ApplyCapturable(); }, 10),
            Helper(L.T("打开后截图、录屏和屏幕共享里都看不到它们，只有你自己看得到（窗口上会标「对方看不到」）。默认关闭，可以正常截图。")));

        // 发言人
        speakerKeywordsCount = new TextBlock { Foreground = Palette.Grey, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        voiceLibraryCount = new TextBlock { Foreground = Palette.Grey, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        RenderSpeakerKeywordsCount();
        RenderVoiceLibraryCount();
        var keywords = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { speakerKeywordsCount, Btn(L.T("管理触发词"), null, () => _ = EditKeywords()) } };
        var library = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { voiceLibraryCount, Btn(L.T("管理声纹库"), null, async () => { await new VoiceLibraryWindow(model).ShowDialog(this); RenderVoiceLibraryCount(); }) },
        };
        var speakers = Panel(Overline(L.T("发言人")),
            Switch(L.T("按声音区分不同发言人（发言人 1、发言人 2…）"), s.SpeakerVoices, on => { s.SpeakerVoices = on; Save(); }),
            Helper(L.T("同一个声音说过两句后开始编号（之前的句子会一起补上）；太短的话（如“嗯”“好的”）不计入。")),
            Switch(L.T("会议结束后，用整场录音重新校对发言人"), s.RedoSpeakers, on => { s.RedoSpeakers = on; Save(); }, 10),
            Helper(L.T("开会时只能根据已经听到的声音判断，开头几分钟和抢话容易分错；会后会拿整场的声音重新核对一遍，并更新纪要。录音只临时存在本机，校对完立即删除。")),
            Row(L.T("发言人显示"), Combo(
                [(nameof(SpeakerDisplayMode.Name), L.T("仅姓名")), (nameof(SpeakerDisplayMode.NameWithNumber), L.T("姓名（编号）")), (nameof(SpeakerDisplayMode.NumberOnly), L.T("仅编号（匿名）"))],
                s.SpeakerDisplay.ToString(), tag => { if (Enum.TryParse<SpeakerDisplayMode>(tag, out var m)) { s.SpeakerDisplay = m; Save(); } }, 180), 10),
            Helper(L.T("选择逐字稿、纪要和导出文件中发言人的显示方式；单场会议也可在详情页单独切换。")),
            Row(L.T("姓名识别触发词"), keywords, 10),
            Helper(L.T("对话中出现这些词时，会更快触发 AI 识别发言人姓名，并将其作为提取线索。")),
            Row(L.T("跨会议全局声纹库"), library, 10),
            Helper(L.T("仅存声纹特征向量，不保留录音；跨会议自动认出老面孔")));

        // 词库
        glossaryHelp = Helper();
        RenderGlossaryHelp();
        var openGlossary = Btn(L.T("打开词库"), null, App.Instance.OpenGlossary);
        openGlossary.HorizontalAlignment = HorizontalAlignment.Left;
        openGlossary.Margin = new Thickness(0, 10, 0, 0);
        var glossary = Panel(Overline(L.T("词库")),
            Switch(L.T("识别后按词库纠正"), s.GlossaryOn, on => { s.GlossaryOn = on; Save(); }),
            glossaryHelp,
            Switch(L.T("疑似认错时让 AI 核对"), s.GlossaryAiCheck, on => { s.GlossaryAiCheck = on; Save(); }, 10),
            Helper(L.T("一句话里有读音接近词条、但没到自动替换程度的字时，让大模型判断要不要改。只采纳改成词库写法的改动；会消耗你的大模型额度，默认关闭。")),
            openGlossary);

        return Pages(listen, BuildRecognition(), translate, show, speakers, glossary);
    }

    private void RenderFrom()
    {
        if (fromHelp == null || listenMicRow == null) return;
        var mic = model.Settings.ListenMic;
        listenMicRow.IsVisible = mic;
        fromHelp.Text = model.IsListening ? L.T("改动从下一场会议开始生效。")
            : mic ? L.T("电脑放出来的声音（对方）和麦克风（你自己、会议室里的人）分开识别，两边同时说话也都能记下。用音箱外放时，麦克风收到的回声会自动去掉，同一句不会记两遍。")
            : L.T("只听电脑放出来的声音，你自己和身边的人说的话不会记下来。");
    }

    /// The microphones, read off the UI thread (Core Audio can take a moment with many devices).
    private async Task RefreshMics()
    {
        IReadOnlyList<MacInputDevice> inputs;
        try { inputs = await Task.Run(MacAudioDevices.Inputs); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            Log.Debug($"settings: inputs {e.GetType().Name}");
            return;
        }
        // BlackHole too, now: installed while the window was open.
        RenderVirtualMic();
        FillSpeakMics(inputs);
        if (listenMicBox == null || listenMicBox.IsDropDownOpen) return;
        Fill(listenMicBox, [("", L.T("自动（系统麦克风）")), .. inputs.Where(d => !MacVirtualMic.IsVirtual(d.Name)).Select(d => (d.Id, d.Name))],
            model.Settings.ListenMicId ?? "");
    }

    private void RenderGlossaryHelp()
    {
        if (glossaryHelp != null)
            glossaryHelp.Text = L.F("词库里有 {0} 个词条。人名、产品名、术语被认错时会自动改对，翻译和纪要也按词库的写法和译法来。", model.Glossary.Terms.Count);
    }

    private void RenderSpeakerKeywordsCount()
    {
        if (speakerKeywordsCount != null) speakerKeywordsCount.Text = L.F("{0} 个触发词", SpeakerNameGuess.EffectiveKeywords(model.Settings.SpeakerNameKeywords).Count);
    }

    private void RenderVoiceLibraryCount()
    {
        if (voiceLibraryCount != null) voiceLibraryCount.Text = L.F("已记住 {0} 人", model.Voices.Count);
    }

    private async Task EditKeywords()
    {
        if (await KeywordsWindow.Ask(this, SpeakerNameGuess.EffectiveKeywords(model.Settings.SpeakerNameKeywords).ToList()) is not { } items) return;
        var isDefault = items.SequenceEqual(SpeakerNameGuess.DefaultKeywords, StringComparer.OrdinalIgnoreCase);
        model.Settings.SpeakerNameKeywords = isDefault ? null : items;
        Save();
        RenderSpeakerKeywordsCount();
        model.Say(isDefault ? L.T("已恢复默认触发词") : L.T("已保存触发词"));
    }

    // MARK: 字幕 › 语音识别模型

    private AsrModel? downloadingModel;
    private int downloadPercent;
    private CancellationTokenSource? modelDownloadCts;
    private bool remoteAsrTesting;
    private bool remoteAsrKeyDirty;
    private bool asrSettingsApplying;
    private const string CustomModelTag = "__custom__";

    private RadioButton? asrLocal, asrRemote, asrSoniox;
    /// Which engine's settings are on show (0 = Local, 1 = Remote, 2 = Soniox). Kept here, not read
    /// from the radio buttons: a radio button in a group reports being checked before the other one
    /// is unchecked.
    private int showingAsrTab;
    private TextBlock? asrBusyHint;
    private StackPanel? localAsrPanel, remoteAsrPanel, sonioxAsrPanel, asrModelList, asrLangPanel, remoteAsrModelRow;
    private ComboBox? asrThreadsBox;
    private ComboBox? asrLangBox, remoteProviderBox, remoteProtocolBox, remoteModelBox, remoteLangBox, remoteTimeoutBox;
    private TextBox? remoteUrlBox, remoteKeyBox, remoteCustomModelBox;
    private TextBox? sonioxKeyBox, sonioxModelBox, sonioxLangBox;
    private DockPanel? remoteCustomModelRow, refineWarnRow;
    private TextBlock? refineHint, remoteKeyHint, remoteStatus, sonioxKeyHint, sonioxStatus;
    private CheckBox? remoteFallbackOn, sonioxContinuousOn;
    private Button? remoteTestBtn, remoteSaveBtn, sonioxSaveBtn;

    private Control BuildRecognition()
    {
        var s = model.Settings;
        var cfg = s.RemoteAsr;
        showingAsrTab = s.UseSonioxAsr ? 2 : s.UseRemoteAsr ? 1 : 0;
        asrLocal = Seg(L.T("本地识别"), "asr", showingAsrTab == 0, () => _ = AsrEngineChanged(0));
        asrRemote = Seg(L.T("远程 ASR"), "asr", showingAsrTab == 1, () => _ = AsrEngineChanged(1));
        asrSoniox = Seg(L.T("Soniox 实时"), "asr", showingAsrTab == 2, () => _ = AsrEngineChanged(2));
        var engine = SegBar(asrLocal, asrRemote, asrSoniox);
        DockPanel.SetDock(engine, Dock.Right);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { engine, new TextBlock { Text = L.T("语音识别模型"), Classes = { "overline" }, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap } } };
        asrBusyHint = new TextBlock { Classes = { "helper" }, Foreground = Palette.Solid(0xC0, 0x7A, 0x22), Text = L.T("结束当前会议后可切换或删除模型"), IsVisible = false };

        // Local
        asrModelList = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        asrLangBox = Combo(Languages.WhisperSource.Select(l => (l.Code, l.Code == "auto" ? L.T(l.Name) : l.Name)), s.AsrLanguage, tag => _ = AsrLangChanged(tag));
        asrLangPanel = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0), IsVisible = false,
            Children = { Row(L.T("识别语言"), asrLangBox, 0), Helper(L.T("仅 Whisper 模型生效。听固定小语种会议时指定语种，识别更准")) },
        };
        refineHint = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 11.5, Foreground = Palette.Solid(0xC0, 0x7A, 0x22), TextWrapping = TextWrapping.Wrap };
        var goRemote = new Button { Content = L.T("去配置远程 ASR"), Classes = { "ghost" }, Padding = new Thickness(8, 2), FontSize = 11.5 };
        goRemote.Click += (_, _) => asrRemote!.IsChecked = true;
        DockPanel.SetDock(goRemote, Dock.Right);
        refineWarnRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0), IsVisible = false, Children = { goRemote, refineHint } };
        var refine = Switch(L.T("本地识别后用远程 ASR 后台精修"), s.RefineWithRemoteAsr, on => { s.RefineWithRemoteAsr = on; Save(); UpdateRefineHint(); });
        refine.FontWeight = FontWeight.SemiBold;
        var refineCard = new Border
        {
            Background = Palette.Ground, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10), Margin = new Thickness(0, 10, 0, 0),
            Child = new StackPanel
            {
                Children = { refine, Helper(L.T("保持本地低延迟出字，每句说完后在后台交由远程 ASR 复核纠错，并同步更新译文、发言人识别与纪要。")), refineWarnRow },
            },
        };
        // CPU threads for on-device recognition: fewer leave room for other apps (the Windows setting).
        asrThreadsBox = Combo(AsrThreadChoices(), AppSettings.ClampAsrThreads(s.AsrThreads).ToString(), tag => _ = AsrThreadsChanged(tag), 80);
        localAsrPanel = new StackPanel
        {
            Children =
            {
                Row(L.T("识别线程数"), asrThreadsBox, 4),
                Helper(L.T("线程越少越安静省电，越多识别越快。默认 4，修改后会自动重新加载模型")),
                asrModelList,
                Helper(L.T("推荐：日常中/英/日/韩/粤会议请优先用 SenseVoice（标点全、速度最快）；遇到俄语、德语、法语等小语种时再切到 Whisper。")),
                asrLangPanel, refineCard,
            },
        };

        // Remote
        remoteProviderBox = Combo(RemoteAsrPresets.All.Select(p => (p.Id, L.T(p.NameKey))), cfg.Provider, _ => RemoteProviderChanged(), 240);
        remoteProtocolBox = Combo(Protocols(), RemoteAsrProtocols.Normalize(cfg.Protocol), _ => UpdateRemoteFieldStates(), 240);
        remoteUrlBox = new TextBox { Width = 280, Text = cfg.BaseUrl };
        remoteKeyBox = Secret();
        remoteKeyBox.TextChanged += (_, _) => { if (!loading) remoteAsrKeyDirty = true; };
        remoteKeyHint = Helper();
        remoteModelBox = Combo([], "", _ => UpdateRemoteCustomModelVisibility(), 280);
        remoteModelBox.Width = 280;
        remoteCustomModelBox = new TextBox { Width = 280 };
        remoteCustomModelRow = Row(L.T("自定义模型 ID"), remoteCustomModelBox, 6);
        remoteAsrModelRow = new StackPanel { Children = { Row(L.T("模型名称"), remoteModelBox), remoteCustomModelRow } };
        FillRemoteModels(cfg.Provider, cfg.Model);
        remoteLangBox = Combo([
            ("auto", L.T("自动检测")), ("zh", "中文 (zh)"), ("en", "English (en)"), ("ja", "日本語 (ja)"), ("ko", "한국어 (ko)"),
            ("yue", "粤语 (yue)"), ("fr", "Français (fr)"), ("de", "Deutsch (de)"), ("es", "Español (es)"), ("ru", "Русский (ru)"),
        ], cfg.Language, null, 180);
        remoteTimeoutBox = Combo(new[] { 10, 15, 20, 30, 45 }.Select(sec => (sec.ToString(), L.F("{0} 秒", sec))), cfg.EffectiveTimeoutSeconds().ToString(), null, 140);
        remoteFallbackOn = new CheckBox { Classes = { "switch" }, Content = L.T("远程失败时自动回退本地模型"), IsChecked = cfg.FallbackToLocal, Margin = new Thickness(0, 10, 0, 0) };
        remoteTestBtn = Btn(L.T("测试连接"), null, () => _ = TestRemote());
        remoteSaveBtn = Btn(L.T("保存并应用"), "primary", () => _ = SaveRemote());
        remoteStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 0) };
        remoteAsrPanel = new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 0), IsVisible = false,
            Children =
            {
                Helper(L.T("启用远程识别后，本机仅运行轻量语音检测（几乎不占 CPU），语音片段将发往所选服务商完成转写；请注意隐私与接口费用。")),
                Row(L.T("远程服务商"), remoteProviderBox, 10),
                Row(L.T("接口协议"), remoteProtocolBox),
                Row(L.T("接口地址"), remoteUrlBox),
                Row("API Key", remoteKeyBox),
                remoteKeyHint,
                remoteAsrModelRow,
                Row(L.T("识别语言"), remoteLangBox),
                Row(L.T("超时时间"), remoteTimeoutBox),
                remoteFallbackOn,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), Children = { remoteTestBtn, remoteSaveBtn, remoteStatus } },
            },
        };
        // Soniox
        sonioxKeyBox = Secret();
        sonioxKeyHint = Helper();
        sonioxModelBox = new TextBox { Width = 280, Text = s.SonioxAsrModel };
        sonioxLangBox = new TextBox { Width = 280, Text = s.SonioxAsrLanguage };
        sonioxContinuousOn = new CheckBox { Classes = { "switch" }, Content = L.T("持续连接（实验功能）"), IsChecked = s.SonioxContinuousStream, Margin = new Thickness(0, 10, 0, 0) };
        sonioxSaveBtn = Btn(L.T("保存并应用"), "primary", () => _ = SaveSoniox());
        sonioxStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 0, 0) };
        sonioxAsrPanel = new StackPanel
        {
            Margin = new Thickness(0, 4, 0, 0), IsVisible = false,
            Children =
            {
                Helper(L.T("Soniox 会接收会议音频用于实时转写，并可能按用量收费。")),
                Helper(L.T("启用 Soniox 前，请先下载本地识别模型。")),
                Row(L.T("API Key"), sonioxKeyBox, 10),
                sonioxKeyHint,
                Row(L.T("模型名称"), sonioxModelBox),
                Row(L.T("识别语言"), sonioxLangBox),
                Helper(L.T("默认 auto（自动检测），也可填写语言代码，如 zh 或 en。")),
                sonioxContinuousOn,
                Helper(L.T("默认逐段发送语音。开启后边说边显示草稿，并按连接时长计费（含静音）。")),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), Children = { sonioxSaveBtn, sonioxStatus } },
            },
        };
        UpdateRemoteFieldStates();
        UpdateSonioxKeyHint();
        RenderModels();
        return Panel(head, asrBusyHint, localAsrPanel, remoteAsrPanel, sonioxAsrPanel);
    }

    private static (string, string)[] Protocols() =>
        [(RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"), (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"), (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)")];

    private void RenderModels()
    {
        RenderModelState();
        if (asrModelList == null || closing) return;
        var s = model.Settings;
        var active = model.ActiveAsrModel;
        var busy = model.IsListening;
        var canChangeAsr = !busy && downloadingModel == null && !asrSettingsApplying;
        asrBusyHint!.IsVisible = busy;
        asrLocal!.IsEnabled = asrRemote!.IsEnabled = asrSoniox!.IsEnabled = canChangeAsr;
        var showingRemote = showingAsrTab == 1;
        var showingSoniox = showingAsrTab == 2;
        var showingLocal = !showingRemote && !showingSoniox;
        localAsrPanel!.IsVisible = showingLocal;
        remoteAsrPanel!.IsVisible = showingRemote;
        sonioxAsrPanel!.IsVisible = showingSoniox;
        sonioxAsrPanel.IsEnabled = canChangeAsr;
        remoteSaveBtn!.IsEnabled = canChangeAsr && !remoteAsrTesting;
        remoteTestBtn!.IsEnabled = !asrSettingsApplying && !remoteAsrTesting;
        sonioxSaveBtn!.IsEnabled = canChangeAsr;
        asrLangPanel!.IsVisible = showingLocal && AsrModels.IsWhisper(active);
        asrLangBox!.IsEnabled = canChangeAsr && !s.UseRemoteAsr && !s.UseSonioxAsr;
        asrThreadsBox!.IsEnabled = asrLangBox.IsEnabled;
        UpdateRefineHint();

        asrModelList.Children.Clear();
        foreach (var info in AsrModels.All)
        {
            var isActive = info.Model == active;
            var installed = model.Models.IsReady(info.Model);
            var isDownloading = downloadingModel == info.Model;
            var target = info.Model;
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            if (isDownloading)
            {
                actions.Children.Add(new TextBlock { Text = L.F("下载中 {0}%", downloadPercent), Foreground = Palette.Primary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) });
                actions.Children.Add(Btn(L.T("取消"), "ghost", () => modelDownloadCts?.Cancel()));
            }
            else if (isActive && installed)
                actions.Children.Add(new Border
                {
                    Background = Palette.PrimarySoft, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3),
                    Child = new TextBlock { Text = L.T("使用中"), Foreground = Palette.Primary, FontSize = 12, FontWeight = FontWeight.SemiBold },
                });
            else if (installed)
            {
                var use = Btn(L.T("切换"), "primary", () => _ = SwitchModel(target));
                use.IsEnabled = !busy && downloadingModel == null;
                var del = Btn(L.T("删除"), "ghost", () => DeleteModel(target));
                del.IsEnabled = !busy && downloadingModel == null;
                actions.Children.Add(use);
                actions.Children.Add(del);
            }
            else
            {
                var download = Btn(L.T("下载"), null, () => _ = DownloadAndSwitch(target));
                download.IsEnabled = !busy && downloadingModel == null;
                actions.Children.Add(download);
            }
            DockPanel.SetDock(actions, Dock.Right);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = L.T(info.NameKey), FontSize = 13.5, FontWeight = FontWeight.SemiBold });
            labels.Children.Add(new TextBlock { Text = L.T(info.DescKey), FontSize = 11.5, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            var stack = new StackPanel { Children = { new DockPanel { Children = { actions, labels } } } };
            if (isDownloading) stack.Children.Add(new ProgressBar { Height = 5, Margin = new Thickness(0, 8, 0, 0), Maximum = 100, Value = downloadPercent });
            asrModelList.Children.Add(new Border
            {
                Background = isActive ? Palette.PrimarySoft : Palette.Surface,
                BorderBrush = isActive ? Palette.Primary : Palette.Line,
                BorderThickness = new Thickness(isActive ? 1.5 : 1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10), Margin = new Thickness(0, 0, 0, 8), Child = stack,
            });
        }
    }

    private void UpdateRefineHint()
    {
        if (refineWarnRow == null || refineHint == null) return;
        var s = model.Settings;
        refineWarnRow.IsVisible = s.RefineWithRemoteAsr;
        if (!s.RefineWithRemoteAsr) return;
        if (s.RemoteAsr.IsConfigured())
        {
            refineHint.Text = L.F("✓ 将在后台使用 {0} 进行精修复核", L.T(RemoteAsrPresets.Find(s.RemoteAsr.Provider).NameKey));
            refineHint.Foreground = Palette.OnAir;
        }
        else
        {
            refineHint.Text = L.T("尚未配置远程 ASR，请先填写服务商与 API Key");
            refineHint.Foreground = Palette.Warn;
        }
    }

    private void SelectActiveAsrEngine()
    {
        if (asrLocal == null || asrRemote == null || asrSoniox == null) return;
        var was = loading;
        loading = true;
        var s = model.Settings;
        showingAsrTab = s.UseSonioxAsr ? 2 : s.UseRemoteAsr ? 1 : 0;
        asrLocal.IsChecked = showingAsrTab == 0;
        asrRemote.IsChecked = showingAsrTab == 1;
        asrSoniox.IsChecked = showingAsrTab == 2;
        loading = was;
    }

    private async Task AsrEngineChanged(int tab)
    {
        if (loading || asrRemote == null || asrSoniox == null || asrSettingsApplying) return;
        if (model.IsListening)
        {
            model.Say(L.T("结束当前会议后可切换或删除模型"));
            SelectActiveAsrEngine();
            return;
        }
        showingAsrTab = tab;
        var s = model.Settings;
        if (tab != 0 || (!s.UseSonioxAsr && !s.UseRemoteAsr))
        {
            // Choosing a cloud tab opens its form; only Save and Apply changes the active recognizer.
            if (tab == 2 && sonioxStatus != null) sonioxStatus.Text = "";
            RenderModels();
            return;
        }
        asrSettingsApplying = true;
        RenderModels();
        try
        {
            var ok = s.UseSonioxAsr
                ? await model.ApplySonioxAsrSettings(false, s.SonioxAsrModel, s.SonioxAsrLanguage, s.SonioxContinuousStream)
                : await model.ApplyRemoteAsrSettings(useRemote: false, s.RemoteAsr);
            SelectActiveAsrEngine();
            if (ok) model.Say(L.T("已切换回本机语音识别"));
        }
        finally
        {
            asrSettingsApplying = false;
            RenderModels();
        }
    }

    private static IEnumerable<(string, string)> AsrThreadChoices() => Enumerable.Range(1, 8).Select(n => (n.ToString(), n.ToString()));

    private async Task AsrThreadsChanged(string tag)
    {
        if (!int.TryParse(tag, out var threads)) return;
        threads = AppSettings.ClampAsrThreads(threads);
        if (threads == AppSettings.ClampAsrThreads(model.Settings.AsrThreads)) return;
        if (model.IsListening || model.Settings.UseRemoteAsr || model.Settings.UseSonioxAsr)
        {
            if (model.IsListening) model.Say(L.T("结束当前会议后可切换或删除模型"));
            Fill(asrThreadsBox!, AsrThreadChoices(), AppSettings.ClampAsrThreads(model.Settings.AsrThreads).ToString());
            return;
        }
        model.Settings.AsrThreads = threads;
        // Reloads the recognizer with the new thread count (and saves the setting).
        await model.SwitchAsrModel(model.ActiveAsrModel);
        RenderModels();
    }

    private async Task AsrLangChanged(string lang)
    {
        if (lang.Length == 0 || lang == model.Settings.AsrLanguage) return;
        if (model.IsListening)
        {
            model.Say(L.T("结束当前会议后可切换或删除模型"));
            Fill(asrLangBox!, Languages.WhisperSource.Select(l => (l.Code, l.Code == "auto" ? L.T(l.Name) : l.Name)), model.Settings.AsrLanguage);
            return;
        }
        await model.SwitchAsrModel(model.ActiveAsrModel, lang);
        RenderModels();
    }

    private void FillRemoteModels(string? providerId, string? selectedModel)
    {
        var preset = RemoteAsrPresets.Find(providerId);
        var items = preset.Models.Select(m => (m.Id, L.T(m.LabelKey))).Append((CustomModelTag, L.T("自定义模型 ID…"))).ToList();
        var clean = (selectedModel ?? "").Trim();
        var match = preset.Models.FirstOrDefault(m => m.Id.Equals(clean, StringComparison.OrdinalIgnoreCase));
        var tag = match != null ? match.Id : clean.Length == 0 && preset.Models.Length > 0 ? preset.Models[0].Id : CustomModelTag;
        Fill(remoteModelBox!, items, tag);
        remoteCustomModelBox!.Text = match != null ? "" : clean;
        UpdateRemoteCustomModelVisibility();
    }

    private void UpdateRemoteCustomModelVisibility()
    {
        if (remoteCustomModelRow != null) remoteCustomModelRow.IsVisible = TagOf(remoteModelBox) == CustomModelTag;
    }

    private void UpdateRemoteFieldStates()
    {
        if (remoteAsrModelRow == null) return;
        remoteAsrModelRow.IsVisible = RemoteAsrProtocols.Normalize(TagOf(remoteProtocolBox)) != RemoteAsrProtocols.DeepSeek;
        var preset = RemoteAsrPresets.Find(TagOf(remoteProviderBox));
        remoteKeyHint!.Text = !string.IsNullOrWhiteSpace(AIKey.Read(RemoteAsrSettings.KeyId))
            ? L.T("已保存加密密钥（留空则保持不变；输入新值保存可更新）。密钥仅加密存于本机，不会写入设置或日志。")
            : preset.RequiresKey ? L.T("密钥仅加密保存在本机，不会写入设置、日志或导出文件。") : L.T("自建内网服务若无需鉴权可留空。");
    }

    private void RemoteProviderChanged()
    {
        var preset = RemoteAsrPresets.Find(TagOf(remoteProviderBox));
        var was = loading;
        loading = true;
        Fill(remoteProtocolBox!, Protocols(), preset.Protocol);
        remoteUrlBox!.Text = preset.DefaultBaseUrl;
        FillRemoteModels(preset.Id, preset.DefaultModel);
        loading = was;
        UpdateRemoteFieldStates();
        remoteStatus!.Text = "";
    }

    private RemoteAsrSettings ReadRemoteForm() => new()
    {
        Provider = TagOf(remoteProviderBox) is { Length: > 0 } p ? p : RemoteAsrPresets.DeepSeek,
        Protocol = RemoteAsrProtocols.Normalize(TagOf(remoteProtocolBox)),
        BaseUrl = (remoteUrlBox!.Text ?? "").Trim(),
        Model = RemoteAsrProtocols.Normalize(TagOf(remoteProtocolBox)) == RemoteAsrProtocols.DeepSeek ? ""
            : TagOf(remoteModelBox) == CustomModelTag ? (remoteCustomModelBox!.Text ?? "").Trim() : TagOf(remoteModelBox),
        Language = TagOf(remoteLangBox) is { Length: > 0 } lang ? lang : "auto",
        TimeoutSeconds = int.TryParse(TagOf(remoteTimeoutBox), out var sec) ? sec : 15,
        FallbackToLocal = remoteFallbackOn!.IsChecked == true,
    };

    private string? RemoteKeyForForm() => (remoteKeyBox!.Text ?? "").Trim() is { Length: > 0 } typed ? typed : AIKey.Read(RemoteAsrSettings.KeyId);

    private async Task TestRemote()
    {
        if (remoteAsrTesting) return;
        remoteAsrTesting = true;
        remoteStatus!.Foreground = Palette.Grey;
        remoteStatus.Text = L.T("正在测试连接…");
        RenderModels();
        try
        {
            var result = await RemoteAsrRecognizer.TestConnectionAsync(ReadRemoteForm(), RemoteKeyForForm());
            remoteStatus.Foreground = result.Ok ? Palette.OnAir : Palette.Warn;
            remoteStatus.Text = result.Message;
        }
        finally
        {
            remoteAsrTesting = false;
            RenderModels();
        }
    }

    private async Task SaveRemote()
    {
        if (model.IsListening) { model.Say(L.T("结束当前会议后可切换或删除模型")); return; }
        if (asrSettingsApplying) return;
        var cfg = ReadRemoteForm();
        if (!cfg.HasValidEndpoint())
        {
            remoteStatus!.Foreground = Palette.Warn;
            remoteStatus.Text = L.T("请输入有效的远程 ASR 接口地址");
            return;
        }
        var preset = RemoteAsrPresets.Find(cfg.Provider);
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(RemoteKeyForForm()))
        {
            remoteStatus!.Foreground = Palette.Warn;
            remoteStatus.Text = L.T("请先填写远程 ASR 的 API Key");
            return;
        }
        asrSettingsApplying = true;
        remoteStatus!.Foreground = Palette.Grey;
        remoteStatus.Text = L.T("正在保存并应用…");
        RenderModels();
        try
        {
            var key = (remoteKeyBox!.Text ?? "").Trim();
            var saveKey = remoteAsrKeyDirty && (key.Length > 0 || !preset.RequiresKey);
            var ok = await model.ApplyRemoteAsrSettings(useRemote: true, cfg, key, apiKeyTouched: saveKey);
            if (saveKey)
            {
                var was = loading;
                loading = true;
                remoteKeyBox.Text = "";
                loading = was;
                remoteAsrKeyDirty = false;
            }
            UpdateRemoteFieldStates();
            if (ok)
            {
                remoteStatus.Foreground = Palette.OnAir;
                remoteStatus.Text = L.T("已启用远程 ASR");
                model.Say(L.F("已切换为远程 ASR：{0}", L.T(preset.NameKey)));
            }
        }
        finally
        {
            asrSettingsApplying = false;
            RenderModels();
        }
    }

    private void FillSonioxForm()
    {
        var s = model.Settings;
        if (sonioxModelBox != null) sonioxModelBox.Text = s.SonioxAsrModel;
        if (sonioxLangBox != null) sonioxLangBox.Text = s.SonioxAsrLanguage;
        if (sonioxContinuousOn != null) sonioxContinuousOn.IsChecked = s.SonioxContinuousStream;
    }

    private void UpdateSonioxKeyHint()
    {
        if (sonioxKeyHint == null) return;
        var hasKey = !string.IsNullOrWhiteSpace(AIKey.Read(SonioxRecognizer.KeyId));
        sonioxKeyHint.Text = hasKey
            ? L.T("已保存加密密钥（留空保持不变）")
            : L.T("密钥仅加密保存在本机，不会写入设置、日志或导出文件。");
    }

    private async Task SaveSoniox()
    {
        if (model.IsListening || asrSettingsApplying) return;
        var typedKey = (sonioxKeyBox!.Text ?? "").Trim();
        if (typedKey.Length == 0 && string.IsNullOrWhiteSpace(AIKey.Read(SonioxRecognizer.KeyId)))
        {
            sonioxStatus!.Foreground = Palette.Warn;
            sonioxStatus.Text = L.T("请先填写 Soniox 的 API Key");
            sonioxKeyBox.Focus();
            return;
        }
        var asrModel = (sonioxModelBox!.Text ?? "").Trim();
        var language = (sonioxLangBox!.Text ?? "").Trim();
        var continuousStream = sonioxContinuousOn!.IsChecked == true;
        asrSettingsApplying = true;
        sonioxStatus!.Foreground = Palette.Grey;
        sonioxStatus.Text = L.T("正在保存并应用…");
        RenderModels();
        try
        {
            var ok = await model.ApplySonioxAsrSettings(true,
                asrModel.Length == 0 ? SonioxRecognizer.DefaultModel : asrModel,
                language.Length == 0 ? "auto" : language, continuousStream,
                apiKey: typedKey.Length == 0 ? null : typedKey);
            if (ok)
            {
                sonioxKeyBox.Text = "";
                FillSonioxForm();
            }
            UpdateSonioxKeyHint();
            sonioxStatus.Foreground = ok ? Palette.OnAir : Palette.Warn;
            sonioxStatus.Text = ok
                ? L.T("已启用 Soniox 实时识别")
                : L.T("无法应用 Soniox 设置，请重试。");
        }
        finally
        {
            asrSettingsApplying = false;
            RenderModels();
        }
    }

    private async Task SwitchModel(AsrModel target)
    {
        if (model.IsListening) { model.Say(L.T("结束当前会议后可切换或删除模型")); return; }
        var ok = await model.SwitchAsrModel(target);
        RenderModels();
        if (ok) model.Say(L.F("已切换为 {0}", L.T(AsrModels.InfoOf(target).NameKey)));
    }

    private void DeleteModel(AsrModel target)
    {
        if (model.IsListening) { model.Say(L.T("结束当前会议后可切换或删除模型")); return; }
        if (target == model.ActiveAsrModel) { model.Say(L.T("无法删除当前正在使用的模型")); return; }
        if (!model.DeleteAsrModel(target)) return;
        RenderModels();
        model.Say(L.F("已删除 {0}", L.T(AsrModels.InfoOf(target).NameKey)));
    }

    private async Task DownloadAndSwitch(AsrModel target)
    {
        if (model.IsListening || downloadingModel != null) return;
        downloadingModel = target;
        downloadPercent = 0;
        var cts = new CancellationTokenSource();
        modelDownloadCts = cts;
        RenderModels();
        var lastPct = -1;
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            if (downloadingModel != target) return;
            var pct = (int)Math.Clamp(p.Done * 100L / Math.Max(1, p.Total), 0, 100);
            if (pct == lastPct) return;
            lastPct = downloadPercent = pct;
            RenderModels();
        });
        try
        {
            await model.Models.Download(target, progress, cts.Token);
            if (!cts.IsCancellationRequested && await model.SwitchAsrModel(target))
                model.Say(L.F("已切换为 {0}", L.T(AsrModels.InfoOf(target).NameKey)));
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidDataException or UnauthorizedAccessException)
        {
            model.Say(L.F("切换模型失败：{0}", e.InnerException?.Message ?? e.Message));
        }
        finally
        {
            if (modelDownloadCts == cts) modelDownloadCts = null;
            cts.Dispose();
            downloadingModel = null;
            RenderModels();
        }
    }

    // MARK: AI 服务

    /// The service being edited: always the one in use (switching the active one switches the editor).
    private AiProvider? editing;
    private ComboBox? activeBox, presetBox, templateDefaultBox;
    private TextBlock? keyState, presetHint, keyHint, modelHint;
    private Border? editorCard;
    private TextBox? nameBox, urlBox, keyBox, headersBox;
    private AutoCompleteBox? modelBox;
    private Button? keyLink, fetchBtn, saveProviderBtn;

    private Control BuildAi()
    {
        var s = model.Settings;
        activeBox = Combo([], "", id => ActiveChanged(id), 0);
        activeBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        var add = Btn(L.T("＋ 添加服务"), null, AddProvider);
        add.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(add, Dock.Right);
        keyState = new TextBlock { FontSize = 13, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
        var current = Panel(Overline(L.T("当前使用")), new DockPanel { Children = { add, activeBox } }, keyState,
            Helper(L.T("用于会议纪要、整句翻译和识别发言人姓名。可以添加多个，随时切换；不设置也能用，只是没有 AI 纪要，整句翻译改用免费翻译。")));

        presetBox = Combo(ProviderPreset.All.Select(p => (p.Id, L.T(p.Name))), "", _ => PresetChanged(), 280);
        presetBox.MaxDropDownHeight = 420;
        presetHint = new TextBlock { Classes = { "helper" }, Margin = new Thickness(0, 4, 0, 4) };
        nameBox = new TextBox { Width = 280 };
        urlBox = new TextBox { Width = 280 };
        keyBox = Secret();
        keyLink = Btn(L.T("去申请 key ↗"), "ghost", () =>
        {
            var url = ProviderPreset.Find(TagOf(presetBox)).KeyUrl;
            if (url.Length > 0) MacWindows.Open(url);
        });
        DockPanel.SetDock(keyLink, Dock.Right);
        keyHint = new TextBlock { Classes = { "helper" }, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        modelBox = new AutoCompleteBox { Width = 280, MinimumPrefixLength = 0, FilterMode = AutoCompleteFilterMode.None, MaxDropDownHeight = 360 };
        fetchBtn = Btn(L.T("获取模型列表"), "ghost", () => _ = FetchModels());
        DockPanel.SetDock(fetchBtn, Dock.Right);
        modelHint = new TextBlock { Classes = { "helper" }, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        headersBox = new TextBox { Width = 280, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 56, MaxHeight = 100 };
        saveProviderBtn = Btn(L.T("保存并验证"), "primary", () => _ = SaveProvider());
        DockPanel.SetDock(saveProviderBtn, Dock.Right);
        var delete = Btn(L.T("删除这个服务"), "deleteText", () => _ = DeleteProvider());
        delete.HorizontalAlignment = HorizontalAlignment.Left;
        editorCard = Panel(Overline(L.T("服务设置")),
            Row(L.T("平台"), presetBox, 0), presetHint,
            Row(L.T("名称"), nameBox),
            Row("Base URL", urlBox),
            Row("API key", keyBox),
            new DockPanel { Margin = new Thickness(0, 4, 0, 4), Children = { keyLink, keyHint } },
            Row(L.T("模型"), modelBox),
            new DockPanel { Margin = new Thickness(0, 2, 0, 0), Children = { fetchBtn, modelHint } },
            Row(L.T("自定义请求头"), headersBox),
            Helper(L.T("每行一条，格式为 名称: 值（可选，用于兼容服务）")),
            new DockPanel { Margin = new Thickness(0, 14, 0, 0), Children = { saveProviderBtn, delete } },
            Helper(L.T("key 加密保存在这台电脑上，不会出现在日志和导出文件里。")));

        templateDefaultBox = Combo([], "", tid => { s.DefaultTemplateId = tid; Save(); }, 220);
        templateDefaultBox.MaxDropDownHeight = 420;
        FillTemplates();
        var openTemplates = Btn(L.T("打开模板中心"), "ghost", () => App.Instance.OpenTemplates());
        DockPanel.SetDock(openTemplates, Dock.Right);
        var notes = Panel(Overline(L.T("纪要")),
            Row(L.T("默认模板"), templateDefaultBox, 0),
            new DockPanel
            {
                Margin = new Thickness(0, 2, 0, 6),
                Children = { openTemplates, new TextBlock { Classes = { "helper" }, Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center, Text = L.T("15 个内置模板：项目周会、站会、需求评审、复盘、客户拜访、面试……也可以自己做。") } },
            },
            Row(L.T("纪要用的语言"), Combo([("auto", L.T("跟字幕一致")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.NotesLanguage, tag => { s.NotesLanguage = tag; Save(); })),
            Switch(L.T("开会时实时整理纪要"), s.LiveNotes, on => { s.LiveNotes = on; Save(); }, 10),
            Helper(L.T("打开时，开会期间大约每 45 秒请 AI 更新一次纪要。关掉可以省下大部分 token：会议结束后整理一次，也可以随时点「生成纪要」。")),
            Switch(L.T("生成纪要时一并生成整理稿"), s.CleanupWithNotes, on => { s.CleanupWithNotes = on; Save(); }, 10),
            Helper(L.T("整理稿接近逐字稿的长度，会额外消耗与逐字稿相当的 AI 用量。")));

        RenderProviders();
        RenderKey();
        return Pages(current, editorCard, notes);
    }

    private void FillTemplates()
    {
        if (templateDefaultBox == null) return;
        Fill(templateDefaultBox, model.Templates.Select(t => (t.Id, $"{(t.BuiltIn ? L.T(t.Name) : t.Name)}　· {L.T(t.Category)}")), model.Settings.DefaultTemplateId);
    }

    private void RenderProviders()
    {
        var s = model.Settings;
        if (s.Providers.Count == 0)
        {
            Fill(activeBox!, [("", L.T("还没有添加 AI 服务"))], "");
            activeBox!.IsEnabled = false;
        }
        else
        {
            Fill(activeBox!, s.Providers.Select(p => (p.Id, $"{p.Name} · {p.Model}")), s.ActiveProvider()?.Id ?? "");
            activeBox!.IsEnabled = true;
        }
        FillMachines();
        LoadEditor(s.ActiveProvider());
    }

    private void LoadEditor(AiProvider? p)
    {
        editing = p;
        editorCard!.IsVisible = p != null;
        if (p == null) return;
        var was = loading;
        loading = true;
        presetBox!.SelectedItem = (presetBox.ItemsSource as IEnumerable<Choice>)?.FirstOrDefault(c => c.Tag == p.Preset);
        nameBox!.Text = p.Name;
        urlBox!.Text = p.BaseUrl;
        keyBox!.Text = "";
        headersBox!.Text = p.CustomHeaders ?? "";
        SetModels(p.Info.Models, p.Model);
        loading = was;
        RenderPresetHints(p.Info, p.Id);
    }

    private void SetModels(IEnumerable<string> models, string current)
    {
        modelBox!.ItemsSource = models.ToList();
        modelBox.Text = current;
    }

    private void RenderPresetHints(ProviderPreset info, string providerId)
    {
        presetHint!.Text = L.T(info.Hint ?? "");
        presetHint.IsVisible = info.Hint != null;
        var saved = AIKey.Read(providerId);
        keyHint!.Text = info.KeyOptional ? L.T("这个服务不需要 key") : saved != null ? L.F("已保存 {0}，留空则不修改", AIKey.Masked(saved)) : L.T("还没有填写");
        keyLink!.Content = info.KeyOptional ? L.T("打开服务官网 ↗") : L.T("去申请 key ↗");
        keyLink.IsVisible = info.KeyUrl.Length > 0;
        modelHint!.Text = info.Models.Length > 0 ? L.T("可以从列表里选，也可以直接输入模型名") : L.T("直接输入模型名，或先填 key 再获取列表");
        modelHint.Foreground = Palette.Grey2;
    }

    private void RenderKey()
    {
        if (keyState == null) return;
        var ai = model.Ai;
        keyState.Text = ai.Current == null ? L.T("未设置：添加一个 AI 服务后即可生成纪要") : ai.State switch
        {
            AiClient.KeyState.None => L.F("{0}：还没有填写 API key", ai.Current.Name),
            AiClient.KeyState.Checking => L.F("正在验证 {0}…", ai.Describe),
            AiClient.KeyState.Ok => L.F("✓ {0} 可用 · 响应 {1:0.0} 秒", ai.Describe, ai.CheckSeconds),
            AiClient.KeyState.Invalid => L.F("{0}：key 不可用，请检查后重新填写", ai.Current.Name),
            AiClient.KeyState.Unreachable => $"{ai.Current.Name}：{ai.CheckError ?? L.T("暂时连不上，请检查网络或代理")}",
            _ => L.F("{0}（尚未验证）", ai.Describe),
        };
        keyState.Foreground = ai.State is AiClient.KeyState.Invalid or AiClient.KeyState.Unreachable ? Palette.Warn
            : ai.State == AiClient.KeyState.Ok ? Palette.OnAir : Palette.Ink;
    }

    private void ActiveChanged(string id)
    {
        if (id.Length == 0) return;
        model.Settings.ActiveProviderId = id;
        Save();
        if (model.Settings.MachineTranslator == MachineTranslators.Ai) FillMachines();
        model.Ai.Refresh();
        _ = model.Ai.Check();
        LoadEditor(model.Settings.ActiveProvider());
    }

    private void AddProvider()
    {
        // A new service starts as the aggregator (one key, many models); the platform is one click away.
        var p = ProviderPreset.Find("ucloud").Create();
        if (model.Settings.Providers.Any(x => x.Name == p.Name)) p.Name += $" {model.Settings.Providers.Count + 1}";
        model.Settings.Providers.Add(p);
        model.Settings.ActiveProviderId = p.Id;
        Save();
        model.Ai.Refresh();
        RenderProviders();
        RenderKey();
        presetBox!.Focus();
    }

    /// Picking a platform fills in its address and a model; the name follows unless the user set one.
    private void PresetChanged()
    {
        if (editing == null) return;
        var info = ProviderPreset.Find(TagOf(presetBox));
        var oldInfo = editing.Info;
        var name = nameBox!.Text ?? "";
        if (name.Trim().Length == 0 || name.StartsWith(oldInfo.Name)) nameBox.Text = info.Name;
        if (info.BaseUrl.Length > 0 || oldInfo.Id != "custom") urlBox!.Text = info.BaseUrl;
        SetModels(info.Models, info.Models.FirstOrDefault() ?? "");
        RenderPresetHints(info, editing.Id);
    }

    /// The editor's values into the service (the key only when one was typed).
    private bool ApplyEditor()
    {
        if (editing == null) return false;
        var info = ProviderPreset.Find(TagOf(presetBox));
        var url = info.NormalizeBaseUrl(urlBox!.Text ?? "");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            modelHint!.Text = L.T("Base URL 不对，应该像 https://api.example.com/v1");
            modelHint.Foreground = Palette.Warn;
            return false;
        }
        modelHint!.Foreground = Palette.Grey2;
        editing.Preset = TagOf(presetBox) is { Length: > 0 } preset ? preset : "custom";
        editing.Name = (nameBox!.Text ?? "").Trim() is { Length: > 0 } n ? n : editing.Info.Name;
        editing.BaseUrl = url.TrimEnd('/');
        urlBox.Text = editing.BaseUrl;
        editing.Model = (modelBox!.Text ?? "").Trim();
        editing.CustomHeaders = string.IsNullOrWhiteSpace(headersBox!.Text) ? null : headersBox.Text.Trim();
        if ((keyBox!.Text ?? "").Trim() is { Length: > 0 } key) AIKey.Save(editing.Id, key);
        keyBox.Text = "";
        model.SaveSettings(editing.Id);
        FillMachines();
        return true;
    }

    private async Task SaveProvider()
    {
        if (!ApplyEditor() || editing == null) return;
        if (editing.Model.Length == 0)
        {
            modelHint!.Text = L.T("请先选择或输入一个模型");
            modelHint.Foreground = Palette.Warn;
            return;
        }
        model.Settings.ActiveProviderId = editing.Id;
        Save();
        saveProviderBtn!.IsEnabled = false;
        model.Ai.Refresh();
        RenderProviders();
        await model.Ai.Check();
        saveProviderBtn.IsEnabled = true;
        RenderKey();
    }

    private async Task FetchModels()
    {
        if (!ApplyEditor() || editing == null) return;
        fetchBtn!.IsEnabled = false;
        modelHint!.Text = L.T("正在获取…");
        try
        {
            var list = await AiClient.ListModels(editing);
            SetModels(list, editing.Model);
            modelHint.Text = list.Count == 0 ? L.T("这个服务没有返回模型，请直接输入模型名") : L.F("共 {0} 个模型，点右侧箭头选择", list.Count);
            if (list.Count > 0)
            {
                modelBox!.Focus();
                modelBox.IsDropDownOpen = true;
            }
        }
        catch (AiException ex) when (ex.Failure == AiFailure.InvalidKey)
        {
            modelHint.Text = L.T("key 不对或没有权限，请检查");
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Forbidden)
        {
            modelHint.Text = AiClient.FormatForbiddenError(ex.Detail);
        }
        catch (Exception e) when (e is AiException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            modelHint.Text = L.T("这个服务不支持获取模型列表，请直接输入模型名");
        }
        fetchBtn.IsEnabled = true;
    }

    private async Task DeleteProvider()
    {
        if (editing == null) return;
        var detail = L.T("这个 AI 服务和它的 API key 会一起删除。");
        if (MachineTranslators.AiSourceServiceId(model.Settings.MachineTranslator) == editing.Id)
            detail += Environment.NewLine + Environment.NewLine + L.T("删除后，翻译源将切换为自动。");
        if (!await Dialog.Confirm(this, L.F("删除「{0}」？", editing.Name), detail, L.T("删除"), danger: true)) return;
        AIKey.Remove(editing.Id);
        model.Settings.Providers.Remove(editing);
        if (model.Settings.ActiveProviderId == editing.Id) model.Settings.ActiveProviderId = model.Settings.Providers.FirstOrDefault()?.Id;
        Save();
        model.Ai.Refresh();
        if (model.Ai.HasKey) _ = model.Ai.Check();
        RenderProviders();
        RenderKey();
    }

    // MARK: 会议

    private Control BuildMeetings()
    {
        var s = model.Settings;
        var minutes = Combo(new[] { 5, 10, 15, 30 }.Select(m => (m.ToString(), L.F("{0} 分钟", m))), s.SilenceMinutes.ToString(),
            tag => { s.SilenceMinutes = int.TryParse(tag, out var m) ? m : 10; Save(); }, 90);
        var action = Combo([("Prompt", L.T("先提醒再结束")), ("End", L.T("直接结束")), ("Off", L.T("不处理"))], s.SilenceEnd.ToString(),
            tag => { s.SilenceEnd = Enum.TryParse<MeetingEndWatch.Silence>(tag, out var v) ? v : MeetingEndWatch.Silence.Prompt; Save(); }, 130);
        var end = Panel(Overline(L.T("自动结束")),
            Switch(L.T("会议软件挂断后，自动结束本场记录"), s.FollowMeetingApps, on => { s.FollowMeetingApps = on; Save(); }),
            Helper(L.T("识别 Zoom、Teams、腾讯会议、飞书、钉钉、Webex 等：它们不再占用麦克风，就当作会议结束。")),
            Row(L.T("没人说话超过"), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { minutes, action } }, 12));
        var detect = Panel(Overline(L.T("开会检测提醒")),
            Switch(L.T("检测到会议软件通话时，提醒我开始记录"), s.MeetingDetectPrompt, on => { s.MeetingDetectPrompt = on; Save(); }),
            Helper(L.T("当 Zoom、Teams、腾讯会议、飞书、钉钉等占用麦克风且会译未在录制时，弹出轻量提示，绝不自动偷录。")));
        var screen = Panel(Overline(L.T("屏幕常亮")),
            Switch(L.T("开会时保持屏幕常亮"), s.KeepScreenOn, on => { s.KeepScreenOn = on; Save(); }),
            Helper(L.T("收听会议期间防止自动息屏或休眠，方便持续查看实时字幕和逐字稿；结束会议后恢复系统默认设置。")));
        var audio = Panel(Overline(L.T("本机录音回听")),
            Switch(L.T("会后保留本机压缩录音，支持逐字稿点句回听（默认关闭）"), s.KeepAudio, on => { s.KeepAudio = on; Save(); }),
            Helper(L.T("录音只保存在本机，从不同步。压缩录音每小时约 20 MB，默认保留 30 天，可在下方调整。")),
            Row(L.T("录音自动清理"), Combo([("7", L.T("7 天后自动清理")), ("30", L.T("30 天后自动清理")), ("90", L.T("90 天后自动清理")), ("0", L.T("不自动清理"))],
                s.AudioRetentionDays.ToString(), tag => { s.AudioRetentionDays = int.TryParse(tag, out var d) ? d : 30; Save(); }, 160), 10));
        return Pages(end, detect, screen, audio);
    }

    // MARK: 云同步

    private CheckBox? syncEnabledOn, syncAutoOn, syncPathStyleOn, syncEncryptOn;
    private Button? syncNowBtn, syncSaveBtn;
    private TextBlock? syncStateText, syncFeedback, syncUrlLabel, syncFolderLabel, syncUserLabel, syncPassLabel, syncS3Hint, syncPassHint, syncPassphraseHint;
    private ComboBox? syncPresetBox;
    private TextBox? syncUrlBox, syncBucketBox, syncRegionBox, syncFolderBox, syncUserBox, syncPassBox, syncPassphraseBox;
    private StackPanel? syncS3Fields, syncEncryptPanel;
    private Button? syncHelpLink;

    private Control BuildSync()
    {
        var cfg = model.Settings.Sync;
        syncEnabledOn = Switch(L.T("开启云同步（Mac、Windows 与 Android 免费共享会议记录、词库与模板）"), cfg.Enabled, _ => SyncToggled());
        syncAutoOn = Switch(L.T("启动与会议结束后自动同步"), cfg.AutoSync, on => { model.Settings.Sync.AutoSync = on; Save(); }, 10);
        syncNowBtn = Btn(L.T("立即同步"), null, () => _ = RunSync());
        var pair = Btn(L.T("同步配置到手机"), null, () => _ = new PairingWindow(model).ShowDialog(this));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pair, syncNowBtn } };
        DockPanel.SetDock(buttons, Dock.Right);
        syncStateText = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
        var top = Panel(Overline(L.T("多端云同步")), syncEnabledOn, syncAutoOn, new DockPanel { Margin = new Thickness(0, 12, 0, 0), Children = { buttons, syncStateText } });

        DockPanel Field(TextBlock label, Control box)
        {
            box.Width = 310;
            DockPanel.SetDock(box, Dock.Right);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.FontSize = 13;
            return new DockPanel { Margin = new Thickness(0, 5), Children = { box, label } };
        }
        syncPresetBox = Combo(SyncPresets.All.Select(p => (p.Id, L.T(p.NameKey))), string.IsNullOrWhiteSpace(cfg.Preset) ? SyncPresets.NutstoreId : cfg.Preset, _ => SyncPresetChanged());
        syncUrlLabel = new TextBlock();
        syncUrlBox = new TextBox { Text = string.IsNullOrWhiteSpace(cfg.ServerUrl) ? SyncPresets.Find(cfg.Preset).DefaultEndpoint : cfg.ServerUrl };
        syncBucketBox = new TextBox { Text = cfg.Bucket };
        syncRegionBox = new TextBox { Text = cfg.Region };
        syncS3Hint = Helper();
        syncS3Fields = new StackPanel
        {
            Children = { Field(new TextBlock { Text = L.T("存储桶 (Bucket)") }, syncBucketBox), Field(new TextBlock { Text = L.T("地域 (Region)") }, syncRegionBox), syncS3Hint },
        };
        syncFolderLabel = new TextBlock();
        syncFolderBox = new TextBox { Text = cfg.NormalizedFolder() };
        syncUserLabel = new TextBlock();
        syncUserBox = new TextBox { Text = cfg.Username };
        syncPassLabel = new TextBlock();
        syncPassBox = Secret();
        syncHelpLink = Btn(L.T("打开控制台获取凭据 ↗"), "ghost", () =>
        {
            var url = SyncPresets.Find(TagOf(syncPresetBox)).HelpUrl;
            if (!string.IsNullOrEmpty(url)) MacWindows.Open(url);
        });
        DockPanel.SetDock(syncHelpLink, Dock.Right);
        syncPassHint = new TextBlock { Classes = { "helper" }, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        syncPathStyleOn = new CheckBox
        {
            Classes = { "switch" }, Content = L.T("使用 Path-Style 路径模式（Cloudflare R2 / MinIO 等需要；阿里云与腾讯云请保持关闭）"),
            IsChecked = cfg.PathStyle, Margin = new Thickness(0, 4, 0, 6),
        };
        syncEncryptOn = Switch(L.T("端到端加密（本地加密后再上传，云端无法读取内容）"), cfg.EncryptEnabled, on => { syncEncryptPanel!.IsVisible = on; RenderSyncFields(); }, 6);
        syncPassphraseBox = Secret();
        syncPassphraseHint = Helper();
        syncEncryptPanel = new StackPanel
        {
            Margin = new Thickness(0, 6, 0, 0), IsVisible = cfg.EncryptEnabled,
            Children = { Field(new TextBlock { Text = L.T("加密口令") }, syncPassphraseBox), syncPassphraseHint },
        };
        syncSaveBtn = Btn(L.T("保存并测试连接"), "primary", () => _ = SaveSync());
        DockPanel.SetDock(syncSaveBtn, Dock.Right);
        var clear = Btn(L.T("清除凭据"), "ghost", () => _ = ClearSync());
        clear.HorizontalAlignment = HorizontalAlignment.Left;
        syncFeedback = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var service = Panel(Overline(L.T("同步服务配置")),
            Field(new TextBlock { Text = L.T("服务类型") }, syncPresetBox),
            Field(syncUrlLabel, syncUrlBox),
            syncS3Fields,
            Field(syncFolderLabel, syncFolderBox),
            Field(syncUserLabel, syncUserBox),
            Field(syncPassLabel, syncPassBox),
            new DockPanel { Margin = new Thickness(0, 2, 0, 6), Children = { syncHelpLink, syncPassHint } },
            syncPathStyleOn, syncEncryptOn, syncEncryptPanel,
            new DockPanel { Margin = new Thickness(0, 16, 0, 2), Children = { syncSaveBtn, clear } },
            syncFeedback,
            Helper(L.T("开启同步前需先填写完整信息并测试连接。仅同步已结束的会议记录、分组、词库和自定义模板；API key 与临时录音不会上传。凭据加密保存在本机，不会出现在日志和导出文件里。")));
        RenderSyncFields();
        RenderSyncStatus();
        return Pages(top, service);
    }

    private void RenderSyncFields()
    {
        if (syncPresetBox == null) return;
        var preset = SyncPresets.Find(TagOf(syncPresetBox));
        var isS3 = preset.Kind == SyncBackendKind.S3;
        syncS3Fields!.IsVisible = isS3;
        syncPathStyleOn!.IsVisible = isS3;
        syncUrlLabel!.Text = isS3 ? L.T("Endpoint 地址") : L.T("服务器地址");
        syncFolderLabel!.Text = isS3 ? L.T("同步前缀") : L.T("同步目录");
        syncUserLabel!.Text = preset.Id switch { SyncPresets.TencentCosId => "SecretId", _ when isS3 => "Access Key ID", _ => L.T("账号") };
        syncPassLabel!.Text = preset.Id switch { SyncPresets.TencentCosId => "SecretKey", _ when isS3 => "Secret Access Key", _ => L.T("应用密码") };
        if (isS3)
            syncS3Hint!.Text = preset.Id switch
            {
                SyncPresets.AliyunOssId => L.T("阿里云示例：Endpoint 填 https://oss-cn-hangzhou.aliyuncs.com，Region 留空可自动识别（如 cn-hangzhou）。"),
                SyncPresets.TencentCosId => L.T("腾讯云示例：Endpoint 填 https://cos.ap-shanghai.myqcloud.com，Bucket 需带 -APPID（如 huiyi-1250000000），Region 留空自动识别。"),
                SyncPresets.CloudflareR2Id => L.T("Cloudflare R2 示例：Endpoint 填 https://<AccountID>.r2.cloudflarestorage.com，Region 填 auto，保持开启 Path-Style。"),
                _ => L.T("支持 AWS S3、MinIO、RustFS、Backblaze B2 等兼容 S3 的对象存储；自建 MinIO 请开启下方 Path-Style。"),
            };
        syncPassHint!.Text = !string.IsNullOrEmpty(SyncSecrets.ReadPassword()) ? L.T("密钥/密码已加密保存，留空则保持不变")
            : isS3 ? L.T("建议使用仅拥有当前存储桶读写权限的子账号密钥（RAM / CAM / R2 API Token）")
            : preset.Id == SyncPresets.NutstoreId ? L.T("坚果云请填写「第三方应用管理」生成的专用应用密码")
            : L.T("填写对应 WebDAV 服务的密码或访问令牌");
        syncPassphraseHint!.Text = !string.IsNullOrEmpty(SyncSecrets.ReadPassphrase())
            ? L.T("加密口令已加密保存，留空则保持不变。多台设备必须填写完全相同的口令。")
            : L.T("所有设备必须填写完全相同的口令；忘记口令将无法解密云端历史数据。");
        syncHelpLink!.IsVisible = !string.IsNullOrEmpty(preset.HelpUrl);
        syncHelpLink.Content = preset.Id == SyncPresets.NutstoreId ? L.T("去坚果云获取应用密码 ↗") : L.T("打开控制台 ↗");
    }

    private void RenderSyncStatus()
    {
        if (syncStateText == null || closing) return;
        var cfg = model.Settings.Sync;
        var st = model.Sync.Status;
        syncStateText.Text = SyncText.FormatStatus(cfg, st);
        syncStateText.Foreground = st.State switch { SyncState.Succeeded => Palette.OnAir, SyncState.Failed => Palette.Warn, _ => Palette.Grey };
        syncNowBtn!.IsEnabled = cfg.Enabled && st.State != SyncState.Syncing;
    }

    private void ShowSyncFeedback(string message, IBrush brush)
    {
        syncFeedback!.Text = message;
        syncFeedback.Foreground = brush;
        syncFeedback.IsVisible = true;
    }

    private void SyncPresetChanged()
    {
        var preset = SyncPresets.Find(TagOf(syncPresetBox));
        syncUrlBox!.Text = preset.DefaultEndpoint;
        syncRegionBox!.Text = preset.DefaultRegion;
        syncPathStyleOn!.IsChecked = preset.DefaultPathStyle;
        RenderSyncFields();
    }

    private SyncSettings ReadSyncDraft() => new()
    {
        Enabled = syncEnabledOn!.IsChecked == true,
        Preset = TagOf(syncPresetBox) is { Length: > 0 } p ? p : SyncPresets.NutstoreId,
        ServerUrl = (syncUrlBox!.Text ?? "").Trim(),
        Bucket = (syncBucketBox!.Text ?? "").Trim(),
        Region = (syncRegionBox!.Text ?? "").Trim(),
        PathStyle = syncPathStyleOn!.IsChecked == true,
        RemoteFolder = (syncFolderBox!.Text ?? "").Trim(),
        Username = (syncUserBox!.Text ?? "").Trim(),
        AutoSync = syncAutoOn!.IsChecked == true,
        EncryptEnabled = syncEncryptOn!.IsChecked == true,
        DeviceId = model.Settings.Sync.EnsureDeviceId(),
    };

    private (string? Password, string? Passphrase) SyncSecretsForForm() =>
        (string.IsNullOrWhiteSpace(syncPassBox!.Text) ? SyncSecrets.ReadPassword() : syncPassBox.Text.Trim(),
         string.IsNullOrWhiteSpace(syncPassphraseBox!.Text) ? SyncSecrets.ReadPassphrase() : syncPassphraseBox.Text.Trim());

    private void SyncToggled()
    {
        if (syncEnabledOn!.IsChecked != true)
        {
            model.Settings.Sync.Enabled = false;
            Save();
            RenderSyncStatus();
            return;
        }
        var draft = ReadSyncDraft();
        var (pwd, phrase) = SyncSecretsForForm();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            var was = loading;
            loading = true;
            syncEnabledOn.IsChecked = false;
            loading = was;
            ShowSyncFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), Palette.Warn);
            (check.Error switch
            {
                SyncValidationError.MissingBucket => syncBucketBox,
                SyncValidationError.MissingUsername => syncUserBox,
                SyncValidationError.MissingPassword => syncPassBox,
                SyncValidationError.MissingPassphrase => syncPassphraseBox,
                _ => syncUrlBox,
            })?.Focus();
            return;
        }
        ApplySyncDraft(draft, pwd!, phrase, enable: true);
        ShowSyncFeedback(L.T("已开启云同步，正在同步…"), Palette.OnAir);
        _ = RunSync();
    }

    private void ApplySyncDraft(SyncSettings draft, string password, string? passphrase, bool enable)
    {
        var cfg = model.Settings.Sync;
        cfg.Preset = draft.Preset;
        cfg.ServerUrl = draft.NormalizedServerUrl();
        cfg.Bucket = draft.Bucket.Trim();
        cfg.Region = draft.Region.Trim();
        cfg.PathStyle = draft.PathStyle;
        cfg.RemoteFolder = draft.NormalizedFolder();
        cfg.Username = draft.Username.Trim();
        cfg.AutoSync = draft.AutoSync;
        cfg.EncryptEnabled = draft.EncryptEnabled;
        cfg.Enabled = enable;
        cfg.EnsureDeviceId();
        SyncSecrets.SavePassword(password);
        if (cfg.EncryptEnabled && !string.IsNullOrWhiteSpace(passphrase)) SyncSecrets.SavePassphrase(passphrase);
        else if (!cfg.EncryptEnabled) SyncSecrets.RemovePassphrase();
        syncPassBox!.Text = "";
        syncPassphraseBox!.Text = "";
        syncUrlBox!.Text = cfg.ServerUrl;
        syncFolderBox!.Text = cfg.RemoteFolder;
        Save();
        RenderSyncFields();
        RenderSyncStatus();
    }

    private async Task SaveSync()
    {
        var draft = ReadSyncDraft();
        var (pwd, phrase) = SyncSecretsForForm();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            ShowSyncFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), Palette.Warn);
            return;
        }
        syncSaveBtn!.IsEnabled = false;
        syncNowBtn!.IsEnabled = false;
        ShowSyncFeedback(L.T("正在测试连接…"), Palette.Grey);
        try
        {
            var test = await model.Sync.TestConnectionAsync(draft, pwd, phrase);
            if (!test.Ok)
            {
                ShowSyncFeedback(SyncText.FailureMessage(test.Failure, draft.BackendKind), Palette.Warn);
                return;
            }
            ApplySyncDraft(draft, pwd!, phrase, enable: true);
            var was = loading;
            loading = true;
            syncEnabledOn!.IsChecked = true;
            loading = was;
            ShowSyncFeedback(L.T("连接成功，已开启云同步，正在首次同步…"), Palette.OnAir);
            await RunSync();
        }
        finally
        {
            syncSaveBtn.IsEnabled = true;
            RenderSyncStatus();
        }
    }

    private async Task RunSync()
    {
        syncNowBtn!.IsEnabled = false;
        RenderSyncStatus();
        var result = await model.Sync.SyncNowAsync();
        RenderSyncStatus();
        if (result.Ok) ShowSyncFeedback(SyncText.FormatStatus(model.Settings.Sync, model.Sync.Status), Palette.OnAir);
        else ShowSyncFeedback(SyncText.FailureMessage(result.Failure, model.Settings.Sync.BackendKind), Palette.Warn);
    }

    private async Task ClearSync()
    {
        if (!await Dialog.Confirm(this, L.T("清除云同步配置？"), L.T("仅清除本机保存的同步账号与密码，不会删除本地或云端已有的会议记录。"), L.T("清除"), danger: true)) return;
        SyncSecrets.RemovePassword();
        SyncSecrets.RemovePassphrase();
        var cfg = model.Settings.Sync;
        cfg.Enabled = false;
        cfg.Username = "";
        cfg.Bucket = "";
        cfg.EncryptEnabled = false;
        Save();
        var was = loading;
        loading = true;
        syncEnabledOn!.IsChecked = false;
        syncUserBox!.Text = "";
        syncBucketBox!.Text = "";
        syncPassBox!.Text = "";
        syncPassphraseBox!.Text = "";
        syncEncryptOn!.IsChecked = false;
        syncEncryptPanel!.IsVisible = false;
        loading = was;
        syncFeedback!.IsVisible = false;
        RenderSyncFields();
        RenderSyncStatus();
    }

    // MARK: 通用

    private TextBlock? modelState;

    private Control BuildGeneral()
    {
        var s = model.Settings;
        var themeSeg = SegBar(
            Seg(L.T("跟随系统"), "apptheme", s.Theme == AppTheme.System, () => { if (!loading) model.SetTheme(AppTheme.System); }),
            Seg(L.T("日间"), "apptheme", s.Theme == AppTheme.Light, () => { if (!loading) model.SetTheme(AppTheme.Light); }),
            Seg(L.T("夜间"), "apptheme", s.Theme == AppTheme.Dark, () => { if (!loading) model.SetTheme(AppTheme.Dark); }));
        var uiScale = new Slider
        {
            Classes = { "light" }, Width = 150, Minimum = 80, Maximum = 200, TickFrequency = 5, IsSnapToTickEnabled = true,
            Value = Math.Round(AppSettings.ClampUiScale(s.UiScale) * 100),
        };
        var uiScaleText = Plain(L.F("界面缩放  {0:0}%", uiScale.Value));
        var uiScaleReset = Btn(L.T("重置为 100%"), "ghost", () => uiScale.Value = 100);
        uiScaleReset.IsVisible = Math.Abs(uiScale.Value - 100) >= 0.5;
        uiScale.ValueChanged += (_, _) =>
        {
            uiScaleText.Text = L.F("界面缩放  {0:0}%", uiScale.Value);
            uiScaleReset.IsVisible = Math.Abs(uiScale.Value - 100) >= 0.5;
            if (loading) return;
            model.SetUiScale(uiScale.Value / 100.0);
        };
        var uiScaleRight = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children = { uiScale, uiScaleReset },
        };
        DockPanel.SetDock(uiScaleRight, Dock.Right);
        var uiScaleRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0), Children = { uiScaleRight, uiScaleText } };
        var language = Panel(
            Row(L.T("界面语言"), Combo([("auto", L.T("跟随系统")), ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"), ("en", "English"), ("ja", "日本語"), ("ko", "한국어")],
                s.UiLanguage, tag =>
                {
                    s.UiLanguage = tag;
                    s.Save();
                    // After this event: the pages are built again, this box with them.
                    Dispatcher.UIThread.Post(() => L.SetLanguage(tag));
                }, 210), 0),
            Helper(L.T("切换后立即生效。字幕和纪要语言可分别设置。")),
            Row(L.T("界面主题"), themeSeg, 12),
            Helper(L.T("切换界面主题后立即生效；实时面板和悬浮字幕保持深色悬浮风格。")),
            uiScaleRow,
            Helper(L.T("按比例缩放会议记录、设置等桌面窗口，高分屏下更易阅读；过窄屏幕会自动收窄避免超出桌面。")));
        // The switch reads the launch agent itself: it can be removed in System Settings › Login Items too.
        var inBundle = MacLoginItem.AppPath() != null;
        var login = Switch(L.T("登录 Mac 后自动启动"), MacLoginItem.Enabled, on =>
        {
            s.LaunchAtLogin = MacLoginItem.Set(on) && on;
            Save();
        });
        login.IsEnabled = inBundle;
        var startup = Panel(Overline(L.T("启动")), login,
            Helper(inBundle ? L.T("登录后在菜单栏待命，不打开窗口。") : L.T("当前不是安装版（开发版），不能开机自启。")));
        modelState = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        RenderModelState();
        var data = Panel(Overline(L.T("本机模型与数据")), modelState,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0),
                Children = { Btn(L.T("打开数据文件夹"), null, () => MacWindows.Open(Paths.Roaming)), Btn(L.T("查看运行日志"), "ghost", () => MacWindows.Open(Paths.DebugLog)) },
            });
        var github = Btn(L.T("GitHub 开源仓库 ↗"), "ghost", () => MacWindows.Open(ReleaseCheck.RepoUrl));
        github.HorizontalAlignment = HorizontalAlignment.Left;
        github.Margin = new Thickness(-6, 4, 0, 0);
        versionText = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        updateText = Helper();
        updateBtn = new Button();
        updateBtn.Click += async (_, _) =>
        {
            // A newer version opens the 发现新版本 box, where the user decides.
            updateBtn.IsEnabled = false;
            var found = App.Updates.AvailableVersion != null || await App.Updates.Check();
            updateBtn.IsEnabled = true;
            if (found) UpdateWindow.ShowFor(model, App.Updates);
        };
        DockPanel.SetDock(updateBtn, Dock.Right);
        RenderUpdates();
        var about = Panel(Overline(L.T("版本与更新")), new DockPanel { Children = { updateBtn, versionText } }, updateText, github);
        return Pages(language, startup, BuildCli(), data, about,
            new TextBlock { Classes = { "helper" }, Margin = new Thickness(2, 0, 0, 0), Text = L.T("语音识别与发言人区分都在本机完成。开源组件与许可见安装目录里的 NOTICE。") });
    }

    private TextBlock? versionText, updateText;
    private Button? updateBtn;

    private void RenderUpdates()
    {
        if (versionText == null || updateText == null || updateBtn == null) return;
        var u = App.Updates;
        versionText.Text = $"{Brand.Name} {u.Version}";
        var found = u.AvailableVersion;
        updateBtn.Content = found != null ? L.F("查看新版本 {0}", found) : L.T("检查更新");
        updateBtn.Classes.Set("primary", found != null);
        updateText.Text = u.Status.Length > 0 ? u.Status
            : u.Installed ? L.T("每 6 小时自动检查一次新版本，发现后会问你要不要更新。") : L.T("当前不是安装版（开发版），不能自动更新。");
    }

    private void OnUpdates() => Dispatcher.UIThread.Post(RenderUpdates);

    private void RenderModelState()
    {
        if (modelState == null) return;
        var s = model.Settings;
        modelState.Text = s.UseSonioxAsr ? L.F("当前模型：Soniox · {0}", s.SonioxAsrModel)
            : s.UseRemoteAsr ? L.F("当前模型：远程 · {0}", L.T(RemoteAsrPresets.Find(s.RemoteAsr.Provider).NameKey))
            : model.ModelsReady ? L.F("当前模型：{0}", L.T(AsrModels.InfoOf(model.ActiveAsrModel).NameKey))
            : L.T("识别模型未下载，首次收听前会自动下载");
    }
}
