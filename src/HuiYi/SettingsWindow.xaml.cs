using System.IO;
using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HuiYi.Speak;
using HuiYi.Speech;
using HuiYi.Sync;

namespace HuiYi.App;

public partial class SettingsWindow : Window
{
    private readonly AppModel model;
    private bool loading = true;
    private AsrModel? downloadingModel;
    private int downloadPercent;
    private CancellationTokenSource? modelDownloadCts;
    private VoiceSampleRecorder? voiceRecorder;
    private VoiceSampleRecorder? failedVoiceRecorder;
    private string? failedVoiceRecorderError;
    private CancellationTokenSource? voiceCloneCts;
    private bool cloneEnrolling;
    private bool clonePreviewing;
    private bool cloneVoiceIdDirty;
    private bool remoteAsrKeyDirty;
    private bool remoteAsrTesting;
    private bool asrSettingsApplying;
    private bool closing;

    public SettingsWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        UiText.Set(this, "Title", () => L.F("{0} · 设置", L.T("会译")));
        Icon = Icons.Mark(64, false);
        var s = model.Settings;
        FillUiLanguages();
        PropertyChangedEventManager.AddHandler(L.Instance, LanguageChanged, "Item[]");

        Fill(TargetBox, [("auto", L.T("自动")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.Target);
        FillMachines();
        ModeNotes.IsChecked = s.Display == DisplayMode.Notes;
        ModeSubs.IsChecked = s.Display == DisplayMode.Subtitles;
        FontSlider.Value = s.SubtitleFontSize;
        UiText.Set(FontText, "Text", () => L.F("悬浮字幕字号  {0:0}", s.SubtitleFontSize));
        ReadScaleSlider.Value = Math.Round(AppSettings.ClampReadingScale(s.ReadingScale) * 100);
        UiText.Set(ReadScaleText, "Text", () => $"{L.T("会议记录文字大小")}  {ReadScaleSlider.Value:0}%");
        LiveReadScaleSlider.Value = Math.Round(s.EffectiveLivePanelReadingScale() * 100);
        UiText.Set(LiveReadScaleText, "Text", () => $"{L.T("实时面板文字大小")}  {LiveReadScaleSlider.Value:0}%");
        ThemeSystem.IsChecked = s.Theme == AppTheme.System;
        ThemeLight.IsChecked = s.Theme == AppTheme.Light;
        ThemeDark.IsChecked = s.Theme == AppTheme.Dark;
        UiScaleSlider.Value = Math.Round(AppSettings.ClampUiScale(s.UiScale) * 100);
        UiText.Set(UiScaleText, "Text", () => L.F("界面缩放  {0:0}%", UiScaleSlider.Value));
        UiScaleResetBtn.Visibility = Math.Abs(UiScaleSlider.Value - 100) < 0.5 ? Visibility.Collapsed : Visibility.Visible;
        var opacityPct = Math.Round(AppSettings.ClampOpacity(s.OverlayOpacity) * 100);
        OpacitySlider.Value = opacityPct;
        UiText.Set(OpacityText, "Text", () => L.F("窗口不透明度  {0:0}%", OpacitySlider.Value));
        TranslateOn.IsChecked = s.TranslationOn;
        VoicesOn.IsChecked = s.SpeakerVoices;
        RedoOn.IsChecked = s.RedoSpeakers;
        FillSpeakerDisplay();
        RenderSpeakerKeywordsCount();
        RenderVoiceLibraryCount();
        FillAsrLanguages();
        FillAsrThreads();
        LiveNotesOn.IsChecked = s.LiveNotes;
        CleanupWithNotesOn.IsChecked = s.CleanupWithNotes;
        GlossaryOn.IsChecked = s.GlossaryOn;
        GlossaryAiOn.IsChecked = s.GlossaryAiCheck;
        UiText.Set(GlossaryHelp, "Text", () => L.F("词库里有 {0} 个词条。人名、产品名、术语被认错时会自动改对，翻译和纪要也按词库的写法和译法来。", model.Glossary.Terms.Count));
        model.Glossary.Changed += () => Dispatcher.BeginInvoke(() => UiText.Set(GlossaryHelp, "Text", () => L.F("词库里有 {0} 个词条。人名、产品名、术语被认错时会自动改对，翻译和纪要也按词库的写法和译法来。", model.Glossary.Terms.Count)));
        Capturable.IsChecked = s.HideFromCaptures;
        RenderFrom();

        Fill(PresetBox, ProviderPreset.All.Select(p => (p.Id, L.T(p.Name))).ToArray(), "");
        FillTemplates();
        Fill(NotesLangBox, [("auto", L.T("跟字幕一致")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.NotesLanguage);

        SpeakOn.IsChecked = s.SpeakEnabled;
        Fill(SpeakKeyBox, SpeakKeys.WindowsChoices.Select(k => (k.ToString(), SpeakKeys.Label(k))).ToArray(),
            (SpeakKeys.WindowsChoices.Contains(s.SpeakKey) ? s.SpeakKey : SpeakKey.RightCtrl).ToString());
        Fill(SpeakTargetBox, [("auto", L.T("自动（对方用的语言）")), .. Languages.Target.Select(l => (l.Code, l.Name))], s.SpeakTarget);
        var speedLevel = AppSettings.ClampSpeakSpeed(s.SpeakSpeed);
        Speed1.IsChecked = speedLevel == 1;
        Speed2.IsChecked = speedLevel == 2;
        Speed3.IsChecked = speedLevel == 3;
        Speed4.IsChecked = speedLevel == 4;
        Speed5.IsChecked = speedLevel == 5;
        MonitorOn.IsChecked = s.SpeakMonitor;
        RouteOn.IsChecked = s.SpeakRouteMic;
        FillMics();

        FollowApps.IsChecked = s.FollowMeetingApps;
        MeetingDetectOn.IsChecked = s.MeetingDetectPrompt;
        KeepScreenOnBox.IsChecked = s.KeepScreenOn;
        KeepAudioOn.IsChecked = s.KeepAudio;
        ReduceArchiveEchoOn.IsChecked = s.ReduceArchiveEcho;
        Fill(AudioRetentionBox, [("7", L.T("7 天后自动清理")), ("30", L.T("30 天后自动清理")), ("90", L.T("90 天后自动清理")), ("0", L.T("不自动清理"))], s.AudioRetentionDays.ToString());
        Fill(SilenceBox, [("Prompt", L.T("先提醒再结束")), ("End", L.T("直接结束")), ("Off", L.T("不处理"))], s.SilenceEnd.ToString());
        Fill(SilenceMinBox, new[] { 5, 10, 15, 30 }.Select(m => (m.ToString(), L.F("{0} 分钟", m))).ToArray(), s.SilenceMinutes.ToString());
        LoginOn.IsChecked = s.LaunchAtLogin;
        TrayStartOn.IsChecked = s.TrayClickStarts;
        FillUpdateModes();
        UiText.Set(AboutText, "Text", () => L.T("选择本地识别时，语音识别与发言人区分都在本机完成。开源组件与许可见安装目录里的 NOTICE。"));
        App.Updates.Changed += () => Dispatcher.BeginInvoke(RenderUpdates);
        Action onThemeChanged = () => Dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            var was = loading;
            loading = true;
            ThemeSystem.IsChecked = model.Settings.Theme == AppTheme.System;
            ThemeLight.IsChecked = model.Settings.Theme == AppTheme.Light;
            ThemeDark.IsChecked = model.Settings.Theme == AppTheme.Dark;
            loading = was;
            RenderModels();
        });
        Theme.Changed += onThemeChanged;
        Closed += (_, _) => Theme.Changed -= onThemeChanged;
        RenderUpdates();
        RenderCli();

        model.Ai.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (closing) return;
            RenderKey();
            RenderVoiceClone();
        });
        // The translation switch also lives in the panel and the tray menu.
        model.StateChanged += () =>
        {
            // Templates may have changed in the template center.
            if (!TemplateDefaultBox.IsDropDownOpen) FillTemplates();
            var was = loading;
            loading = true;
            TranslateOn.IsChecked = model.Settings.TranslationOn;
            loading = was;
            RenderModels();
            RenderSyncStatus();
        };
        model.Voices.Changed += OnVoicesChanged;
        Closing += (_, _) =>
        {
            closing = true;
            FlushCloneVoiceId();
            StopAndDisposeRecorder();
            CancelVoiceCloneTask();
        };
        Deactivated += (_, _) => FlushCloneVoiceId();
        Closed += (_, _) =>
        {
            model.Voices.Changed -= OnVoicesChanged;
            modelDownloadCts?.Cancel();
        };
        Activated += (_, _) => { _ = RefreshDevices(); RenderVoices(); RenderVoiceClone(); RenderVoiceLibraryCount(); RenderModels(); RenderSyncStatus(); };
        ClonePromptBox.Text = VoiceCloneProvider.DefaultSampleText;
        RenderProviders();
        RenderKey();
        RenderCable();
        _ = RefreshDevices();
        RenderVoices();
        RenderVoiceClone(reloadFields: true);
        InitRemoteAsrUi();
        FillSonioxAsrForm();
        UpdateSonioxAsrKeyHint();
        SelectActiveAsrEngine();
        RenderModels();
        InitSyncUi();
        loading = false;
    }

    private static void Fill(ComboBox box, (string Tag, string Text)[] items, string selected)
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

    private void FillMachines()
    {
        var was = loading;
        loading = true;
        try
        {
            var s = model.Settings;
            var selected = s.MachineTranslator;
            if (selected == MachineTranslators.Ai)
                selected = s.ActiveProvider() is { } provider ? MachineTranslators.AiSource(provider.Id) : MachineTranslators.Auto;
            var free = MachineTranslators.All.Select(e => (e.Id, L.T(e.Name))).ToArray();
            var services = s.Providers.Select(p => (MachineTranslators.AiSource(p.Id), $"{p.Name} · {p.Model}"));
            Fill(MachineBox, [(MachineTranslators.Auto, L.T("自动（推荐）")), .. free, .. services], selected);
            if (s.Providers.Count > 0)
            {
                var line = new Border { Height = 1, Margin = new(0, 2, 0, 2) };
                line.Background = Theme.Grey2;
                MachineBox.Items.Insert(1 + free.Length, new ComboBoxItem
                {
                    Content = line, ContentTemplate = null, IsEnabled = false, Focusable = false,
                    MinHeight = 0, Padding = new(11, 0, 11, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                });
            }
            MachineFallbackHint.Visibility = model.TranslationSourceWasRemoved ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { loading = was; }
    }

    private void Machine_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || TagOf(MachineBox) is not { Length: > 0 } source) return;
        model.Settings.MachineTranslator = source;
        model.TranslationSourceWasRemoved = false;
        MachineFallbackHint.Visibility = Visibility.Collapsed;
        model.SaveSettings();
    }

    private void FillSpeakerDisplay() => Fill(SpeakerDisplayBox,
        [(nameof(SpeakerDisplayMode.Name), L.T("仅姓名")),
         (nameof(SpeakerDisplayMode.NameWithNumber), L.T("姓名（编号）")),
         (nameof(SpeakerDisplayMode.NumberOnly), L.T("仅编号（匿名）"))],
        model.Settings.SpeakerDisplay.ToString());

    private void RenderSpeakerKeywordsCount() =>
        UiText.Set(SpeakerKeywordsCount, "Text", () => L.F("{0} 个触发词", SpeakerNameGuess.EffectiveKeywords(model.Settings.SpeakerNameKeywords).Count));

    private void OnVoicesChanged() => Dispatcher.BeginInvoke(RenderVoiceLibraryCount);

    private void RenderVoiceLibraryCount() =>
        UiText.Set(VoiceLibraryCount, "Text", () => L.F("已记住 {0} 人", model.Voices.Count));

    private void VoiceLibrary_Click(object sender, RoutedEventArgs e)
    {
        new VoiceLibraryWindow(model) { Owner = this }.ShowDialog();
        RenderVoiceLibraryCount();
    }

    private static string TagOf(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void FillUiLanguages() => Fill(UiLanguageBox,
        [("auto", L.T("跟随系统")), ("zh-CN", "简体中文"), ("zh-TW", "繁體中文"),
         ("en", "English"), ("ja", "日本語"), ("ko", "한국어")], model.Settings.UiLanguage);

    private void UiLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        model.Settings.UiLanguage = TagOf(UiLanguageBox);
        model.Settings.Save();
        L.SetLanguage(model.Settings.UiLanguage);
    }

    private void LanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var wasLoading = loading;
        loading = true;
        FillUiLanguages();
        Fill(TargetBox, [("auto", L.T("自动")), .. Languages.Target.Select(l => (l.Code, l.Name))], model.Settings.Target);
        FillMachines();
        FillSpeakerDisplay();
        RenderSpeakerKeywordsCount();
        RenderVoiceLibraryCount();
        FillAsrLanguages();
        RenderModels();
        Fill(NotesLangBox, [("auto", L.T("跟字幕一致")), .. Languages.Target.Select(l => (l.Code, l.Name))], model.Settings.NotesLanguage);
        Fill(SpeakTargetBox, [("auto", L.T("自动（对方用的语言）")), .. Languages.Target.Select(l => (l.Code, l.Name))], model.Settings.SpeakTarget);
        Fill(SilenceBox, [("Prompt", L.T("先提醒再结束")), ("End", L.T("直接结束")), ("Off", L.T("不处理"))], model.Settings.SilenceEnd.ToString());
        Fill(SilenceMinBox, new[] { 5, 10, 15, 30 }.Select(m => (m.ToString(), L.F("{0} 分钟", m))).ToArray(), model.Settings.SilenceMinutes.ToString());
        FillMics();
        FillTemplates();
        var preset = TagOf(PresetBox);
        Fill(PresetBox, ProviderPreset.All.Select(p => (p.Id, L.T(p.Name))).ToArray(), preset);
        FillUpdateModes();
        RenderUpdates();
        RenderVoices();
        RenderVoiceClone();
        RenderKey();
        FillSyncPresets();
        RenderSyncFieldsForPreset();
        RenderSyncStatus();
        loading = wasLoading;
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        // Applied first: saving raises StateChanged, which puts the switch back to the stored value.
        model.SetTranslation(TranslateOn.IsChecked == true);
        var s = model.Settings;
        var oldDisplay = s.Display;
        var oldCapturable = s.HideFromCaptures;
        var oldUpdateMode = s.UpdateMode;
        s.Target = TagOf(TargetBox);
        s.Display = ModeSubs.IsChecked == true ? DisplayMode.Subtitles : DisplayMode.Notes;
        s.SpeakerVoices = VoicesOn.IsChecked == true;
        s.RedoSpeakers = RedoOn.IsChecked == true;
        if (Enum.TryParse<SpeakerDisplayMode>(TagOf(SpeakerDisplayBox), out var spMode)) s.SpeakerDisplay = spMode;
        s.LiveNotes = LiveNotesOn.IsChecked == true;
        s.CleanupWithNotes = CleanupWithNotesOn.IsChecked == true;
        s.GlossaryOn = GlossaryOn.IsChecked == true;
        s.GlossaryAiCheck = GlossaryAiOn.IsChecked == true;
        s.HideFromCaptures = Capturable.IsChecked == true;
        s.NotesLanguage = TagOf(NotesLangBox);
        if (TagOf(TemplateDefaultBox) is { Length: > 0 } tid) s.DefaultTemplateId = tid;
        s.SpeakEnabled = SpeakOn.IsChecked == true;
        s.SpeakKey = Enum.TryParse<SpeakKey>(TagOf(SpeakKeyBox), out var sk) ? sk : SpeakKey.RightCtrl;
        s.SpeakTarget = TagOf(SpeakTargetBox);
        s.SpeakSpeed = Speed1.IsChecked == true ? 1
            : Speed2.IsChecked == true ? 2
            : Speed4.IsChecked == true ? 4
            : Speed5.IsChecked == true ? 5
            : 3;
        s.SpeakMonitor = MonitorOn.IsChecked == true;
        s.SpeakRouteMic = RouteOn.IsChecked == true;
        s.SpeakMicId = TagOf(MicBox) is { Length: > 0 } mic ? mic : null;
        s.ListenMicId = TagOf(ListenMicBox) is { Length: > 0 } room ? room : null;
        s.FollowMeetingApps = FollowApps.IsChecked == true;
        s.MeetingDetectPrompt = MeetingDetectOn.IsChecked == true;
        s.KeepScreenOn = KeepScreenOnBox.IsChecked == true;
        s.KeepAudio = KeepAudioOn.IsChecked == true;
        s.ReduceArchiveEcho = ReduceArchiveEchoOn.IsChecked == true;
        s.AudioRetentionDays = int.TryParse(TagOf(AudioRetentionBox), out var rd) ? rd : 30;
        s.SilenceEnd = Enum.TryParse<MeetingEndWatch.Silence>(TagOf(SilenceBox), out var sil) ? sil : MeetingEndWatch.Silence.Prompt;
        s.SilenceMinutes = int.TryParse(TagOf(SilenceMinBox), out var m) ? m : 10;
        s.TrayClickStarts = TrayStartOn.IsChecked == true;
        if (Enum.TryParse<UpdateCheckMode>(TagOf(UpdateModeBox), out var um)) s.UpdateMode = um;
        if (s.LaunchAtLogin != (LoginOn.IsChecked == true))
        {
            s.LaunchAtLogin = LoginOn.IsChecked == true;
            Native.SetLaunchAtLogin(s.LaunchAtLogin);
        }
        model.SaveSettings();
        if (oldUpdateMode != s.UpdateMode)
        {
            ((App)Application.Current).RefreshUpdateChecks();
            RenderUpdates();
        }
        if (oldDisplay != s.Display || oldCapturable != s.HideFromCaptures) ((App)Application.Current).SwitchDisplay();
        if (sender == SpeakTargetBox) RenderVoices();
    }

    private void Font_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontText == null) return;
        UiText.Set(FontText, "Text", () => L.F("悬浮字幕字号  {0:0}", FontSlider.Value));
        if (loading) return;
        model.Settings.SubtitleFontSize = FontSlider.Value;
        model.SaveSettings();
    }

    private void ReadScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ReadScaleText == null) return;
        UiText.Set(ReadScaleText, "Text", () => $"{L.T("会议记录文字大小")}  {ReadScaleSlider.Value:0}%");
        if (loading) return;
        model.SetReadingScale(ReadScaleSlider.Value / 100.0);
    }

    private void LiveReadScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LiveReadScaleText == null) return;
        UiText.Set(LiveReadScaleText, "Text", () => $"{L.T("实时面板文字大小")}  {LiveReadScaleSlider.Value:0}%");
        if (loading) return;
        model.SetLivePanelReadingScale(LiveReadScaleSlider.Value / 100.0);
    }

    private void Theme_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var mode = ThemeDark.IsChecked == true ? AppTheme.Dark
            : ThemeLight.IsChecked == true ? AppTheme.Light
            : AppTheme.System;
        model.SetTheme(mode);
    }

    private void UiScale_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (UiScaleText == null) return;
        UiText.Set(UiScaleText, "Text", () => L.F("界面缩放  {0:0}%", UiScaleSlider.Value));
        if (UiScaleResetBtn != null)
            UiScaleResetBtn.Visibility = Math.Abs(UiScaleSlider.Value - 100) < 0.5 ? Visibility.Collapsed : Visibility.Visible;
        if (loading) return;
        model.SetUiScale(UiScaleSlider.Value / 100.0);
    }

    private void UiScaleReset_Click(object sender, RoutedEventArgs e) => UiScaleSlider.Value = 100;

    private void Opacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText == null) return;
        UiText.Set(OpacityText, "Text", () => L.F("窗口不透明度  {0:0}%", OpacitySlider.Value));
        if (loading) return;
        model.Settings.OverlayOpacity = AppSettings.ClampOpacity(OpacitySlider.Value / 100.0);
        model.SaveSettings();
        ((App)Application.Current).ApplyOverlayOpacity();
    }

    // MARK: Notes templates

    private void FillTemplates()
    {
        var was = loading;
        loading = true;
        Fill(TemplateDefaultBox, model.Templates.Select(t => (t.Id, $"{(t.BuiltIn ? L.T(t.Name) : t.Name)}　· {L.T(t.Category)}")).ToArray(), model.Settings.DefaultTemplateId);
        loading = was;
    }

    private void Templates_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).OpenTemplates();

    private void SpeakerKeywords_Click(object sender, RoutedEventArgs e)
    {
        var items = SpeakerNameGuess.EffectiveKeywords(model.Settings.SpeakerNameKeywords).ToList();
        var dlg = new Window
        {
            Owner = this,
            Title = L.T("姓名识别触发词"),
            Width = 480,
            Height = 420,
            MinWidth = 420,
            MinHeight = 350,
            Background = Background,
            Foreground = Theme.Ink,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = Icons.Mark(64, false),
        };

        var chipBg = Theme.PrimarySoft;
        var chipBorder = Theme.LineStrong;
        var chipInk = Theme.Primary;

        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };

        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        top.Children.Add(new TextBlock
        {
            Text = L.T("对话中出现这些词时，会更快触发 AI 识别发言人姓名，并将其作为提取线索。"),
            Style = (Style)FindResource("Helper"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var addRow = new DockPanel();
        var addBtn = new Button
        {
            Content = L.T("添加"),
            Style = (Style)FindResource("PrimaryBtn"),
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(14, 6, 14, 6),
        };
        DockPanel.SetDock(addBtn, Dock.Right);
        addRow.Children.Add(addBtn);

        var inputGrid = new Grid();
        var addBox = new TextBox { FontSize = 13, Padding = new Thickness(10, 6, 10, 6), VerticalContentAlignment = VerticalAlignment.Center };
        var placeholder = new TextBlock
        {
            Text = L.T("输入触发词，如：有请、总、老师"),
            Foreground = Theme.Grey2,
            FontSize = 12.5,
            Margin = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        addBox.TextChanged += (_, _) => placeholder.Visibility = string.IsNullOrEmpty(addBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        inputGrid.Children.Add(addBox);
        inputGrid.Children.Add(placeholder);
        addRow.Children.Add(inputGrid);
        top.Children.Add(addRow);

        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var bar = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var resetBtn = new Button { Content = L.T("恢复默认"), Style = (Style)FindResource("GhostBtn"), HorizontalAlignment = HorizontalAlignment.Left };
        DockPanel.SetDock(resetBtn, Dock.Left);
        bar.Children.Add(resetBtn);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button { Content = L.T("取消"), Style = (Style)FindResource("Btn"), Margin = new Thickness(0, 0, 8, 0) };
        cancelBtn.Click += (_, _) => dlg.DialogResult = false;
        var saveBtn = new Button { Content = L.T("保存"), Style = (Style)FindResource("PrimaryBtn") };
        actions.Children.Add(cancelBtn);
        actions.Children.Add(saveBtn);
        bar.Children.Add(actions);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);

        var card = new Border
        {
            Style = (Style)FindResource("Panel"),
            Margin = new Thickness(0),
            Padding = new Thickness(14, 12, 14, 12),
        };
        var cardDock = new DockPanel();
        var countText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(countText, Dock.Top);
        cardDock.Children.Add(countText);

        var chipsWrap = new WrapPanel();
        var emptyHint = new TextBlock
        {
            Text = L.T("暂无触发词，可在上方添加或点恢复默认"),
            Foreground = Theme.Grey2,
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 24),
        };
        var scrollContent = new Grid();
        scrollContent.Children.Add(chipsWrap);
        scrollContent.Children.Add(emptyHint);
        cardDock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = scrollContent });
        card.Child = cardDock;
        root.Children.Add(card);

        void RenderChips()
        {
            chipsWrap.Children.Clear();
            countText.Text = L.F("{0} 个触发词", items.Count);
            emptyHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var word in items.ToList())
            {
                var kw = word;
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(new TextBlock
                {
                    Text = kw,
                    FontSize = 12.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = chipInk,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var delBtn = new Button
                {
                    Content = "×",
                    FontSize = 13,
                    Foreground = Theme.Grey,
                    Background = System.Windows.Media.Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(5, 0, 2, 1),
                    Margin = new Thickness(2, 0, 0, 0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                delBtn.Click += (_, _) =>
                {
                    items.Remove(kw);
                    RenderChips();
                };
                row.Children.Add(delBtn);

                chipsWrap.Children.Add(new Border
                {
                    Background = chipBg,
                    BorderBrush = chipBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(10, 4, 6, 4),
                    Margin = new Thickness(0, 0, 8, 8),
                    Child = row,
                });
            }
        }

        void AddFromInput()
        {
            var added = SpeakerNameGuess.ParseKeywords(addBox.Text);
            if (added.Count == 0) return;
            foreach (var kw in added)
                if (!items.Any(x => string.Equals(x, kw, StringComparison.OrdinalIgnoreCase))) items.Add(kw);
            addBox.Clear();
            addBox.Focus();
            RenderChips();
        }

        addBtn.Click += (_, _) => AddFromInput();
        addBox.KeyDown += (_, ke) =>
        {
            if (ke.Key == System.Windows.Input.Key.Enter)
            {
                AddFromInput();
                ke.Handled = true;
            }
        };
        resetBtn.Click += (_, _) =>
        {
            items = SpeakerNameGuess.DefaultKeywords.ToList();
            RenderChips();
        };
        saveBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(addBox.Text)) AddFromInput();
            var isDefault = items.SequenceEqual(SpeakerNameGuess.DefaultKeywords, StringComparer.OrdinalIgnoreCase);
            model.Settings.SpeakerNameKeywords = isDefault ? null : items;
            model.SaveSettings();
            RenderSpeakerKeywordsCount();
            model.Say(isDefault ? L.T("已恢复默认触发词") : L.T("已保存触发词"));
            dlg.DialogResult = true;
        };

        RenderChips();
        dlg.Content = root;
        dlg.ShowDialog();
    }

    // MARK: AI services

    /// The service being edited: always the one in use (switching the active one switches the editor).
    private AiProvider? editing;

    private void RenderProviders()
    {
        var s = model.Settings;
        var was = loading;
        loading = true;
        Fill(ActiveBox, s.Providers.Select(p => (p.Id, $"{p.Name} · {p.Model}")).ToArray(), s.ActiveProvider()?.Id ?? "");
        if (s.Providers.Count == 0) ActiveBox.Items.Add(UiText.Bind(new ComboBoxItem { Content = L.T("还没有添加 AI 服务"), Tag = "", IsEnabled = false }, ("Content", () => L.T("还没有添加 AI 服务"))));
        if (s.Providers.Count == 0) ActiveBox.SelectedIndex = 0;
        loading = was;
        FillMachines();
        LoadEditor(s.ActiveProvider());
    }

    private void LoadEditor(AiProvider? p)
    {
        editing = p;
        EditorCard.Visibility = p == null ? Visibility.Collapsed : Visibility.Visible;
        if (p == null) return;
        var was = loading;
        loading = true;
        PresetBox.SelectedItem = PresetBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == p.Preset);
        NameBox.Text = p.Name;
        UrlBox.Text = p.BaseUrl;
        KeyBox.Clear();
        HeadersBox.Text = p.CustomHeaders ?? "";
        SetModels(p.Info.Models, p.Model);
        loading = was;
        RenderPresetHints(p.Info, p.Id);
    }

    private void SetModels(IEnumerable<string> models, string current)
    {
        ModelBox.Items.Clear();
        foreach (var m in models) ModelBox.Items.Add(new ComboBoxItem { Content = m, Tag = m });
        ModelBox.Text = current;
    }

    private void RenderPresetHints(ProviderPreset info, string providerId)
    {
        UiText.Set(PresetHint, "Text", () => L.T(info.Hint ?? ""));
        PresetHint.Visibility = info.Hint == null ? Visibility.Collapsed : Visibility.Visible;
        UrlBox.IsReadOnly = false;
        var saved = AIKey.Read(providerId);
        UiText.Set(KeyHint, "Text", () => info.KeyOptional ? L.T("这个服务不需要 key") : saved != null ? L.F("已保存 {0}，留空则不修改", AIKey.Masked(saved)) : L.T("还没有填写"));
        UiText.Set(KeyLink, "Content", () => info.KeyOptional ? L.T("打开服务官网 ↗") : L.T("去申请 key ↗"));
        KeyLink.Visibility = info.KeyUrl.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UiText.Set(ModelHint, "Text", () => info.Models.Length > 0 ? L.T("可以从列表里选，也可以直接输入模型名") : L.T("直接输入模型名，或先填 key 再获取列表"));
    }

    private void RenderKey()
    {
        var ai = model.Ai;
        UiText.Set(KeyState, "Text", () => ai.Current == null ? L.T("未设置：添加一个 AI 服务后即可生成纪要") : ai.State switch
        {
            AiClient.KeyState.None => L.F("{0}：还没有填写 API key", ai.Current.Name),
            AiClient.KeyState.Checking => L.F("正在验证 {0}…", ai.Describe),
            AiClient.KeyState.Ok => L.F("✓ {0} 可用 · 响应 {1:0.0} 秒", ai.Describe, ai.CheckSeconds),
            AiClient.KeyState.Invalid => L.F("{0}：key 不可用，请检查后重新填写", ai.Current.Name),
            AiClient.KeyState.Unreachable => $"{ai.Current.Name}：{ai.CheckError ?? "暂时连不上，请检查网络或代理"}",
            _ => L.F("{0}（尚未验证）", ai.Describe),
        });
        KeyState.Foreground = ai.State is AiClient.KeyState.Invalid or AiClient.KeyState.Unreachable ? Theme.Warn
            : ai.State == AiClient.KeyState.Ok ? Theme.OnAir : Theme.Ink;
    }

    private void Active_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || TagOf(ActiveBox) is not { Length: > 0 } id) return;
        model.Settings.ActiveProviderId = id;
        model.SaveSettings();
        if (model.Settings.MachineTranslator == MachineTranslators.Ai) FillMachines();
        model.Ai.Refresh();
        _ = model.Ai.Check();
        LoadEditor(model.Settings.ActiveProvider());
        RenderVoiceClone();
    }

    private void AddProvider_Click(object sender, RoutedEventArgs e)
    {
        // A new service starts as the aggregator (one key, many models); the platform is one click away.
        var p = ProviderPreset.Find("ucloud").Create();
        if (model.Settings.Providers.Any(x => x.Name == p.Name)) p.Name += $" {model.Settings.Providers.Count + 1}";
        model.Settings.Providers.Add(p);
        model.Settings.ActiveProviderId = p.Id;
        model.SaveSettings();
        model.Ai.Refresh();
        RenderProviders();
        RenderKey();
        RenderVoiceClone();
        PresetBox.Focus();
    }

    /// Picking a platform fills in its address and a model; the name follows unless the user set one.
    private void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || editing == null) return;
        var info = ProviderPreset.Find(TagOf(PresetBox));
        var oldInfo = editing.Info;
        if (NameBox.Text.Trim().Length == 0 || NameBox.Text.StartsWith(oldInfo.Name)) NameBox.Text = info.Name;
        if (info.BaseUrl.Length > 0 || oldInfo.Id != "custom") UrlBox.Text = info.BaseUrl;
        SetModels(info.Models, info.Models.FirstOrDefault() ?? "");
        RenderPresetHints(info, editing.Id);
    }

    /// The editor's values into the service (the key only when one was typed).
    private bool ApplyEditor()
    {
        if (editing == null) return false;
        var info = ProviderPreset.Find(TagOf(PresetBox));
        var url = info.NormalizeBaseUrl(UrlBox.Text);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            UiText.Set(ModelHint, "Text", () => L.T("Base URL 不对，应该像 https://api.example.com/v1"));
            ModelHint.Foreground = Theme.Warn;
            return false;
        }
        ModelHint.ClearValue(ForegroundProperty);
        editing.Preset = TagOf(PresetBox) is { Length: > 0 } preset ? preset : "custom";
        editing.Name = NameBox.Text.Trim() is { Length: > 0 } n ? n : editing.Info.Name;
        editing.BaseUrl = url.TrimEnd('/');
        UrlBox.Text = editing.BaseUrl;
        editing.Model = ModelBox.Text.Trim();
        editing.CustomHeaders = string.IsNullOrWhiteSpace(HeadersBox.Text) ? null : HeadersBox.Text.Trim();
        if (KeyBox.Password.Trim() is { Length: > 0 } key) AIKey.Save(editing.Id, key);
        KeyBox.Clear();
        model.SaveSettings(editing.Id);
        FillMachines();
        return true;
    }

    private async void SaveProvider_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyEditor() || editing == null) return;
        if (editing.Model.Length == 0)
        {
            UiText.Set(ModelHint, "Text", () => L.T("请先选择或输入一个模型"));
            ModelHint.Foreground = Theme.Warn;
            return;
        }
        model.Settings.ActiveProviderId = editing.Id;
        model.SaveSettings();
        SaveBtn.IsEnabled = false;
        model.Ai.Refresh();
        RenderProviders();
        await model.Ai.Check();
        SaveBtn.IsEnabled = true;
        RenderKey();
        RenderVoiceClone();
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyEditor() || editing == null) return;
        FetchBtn.IsEnabled = false;
        UiText.Set(ModelHint, "Text", () => L.T("正在获取…"));
        try
        {
            var list = await AiClient.ListModels(editing);
            SetModels(list, editing.Model);
            UiText.Set(ModelHint, "Text", () => list.Count == 0 ? L.T("这个服务没有返回模型，请直接输入模型名") : L.F("共 {0} 个模型，点右侧箭头选择", list.Count));
            if (list.Count > 0) ModelBox.IsDropDownOpen = true;
        }
        catch (AiException ex) when (ex.Failure == AiFailure.InvalidKey)
        {
            UiText.Set(ModelHint, "Text", () => L.T("key 不对或没有权限，请检查"));
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Forbidden)
        {
            var detail = ex.Detail;
            UiText.Set(ModelHint, "Text", () => AiClient.FormatForbiddenError(detail));
        }
        catch (Exception)
        {
            UiText.Set(ModelHint, "Text", () => L.T("这个服务不支持获取模型列表，请直接输入模型名"));
        }
        FetchBtn.IsEnabled = true;
    }

    private void DeleteProvider_Click(object sender, RoutedEventArgs e)
    {
        if (editing == null) return;
        var detail = L.T("这个 AI 服务和它的 API key 会一起删除。");
        if (MachineTranslators.AiSourceServiceId(model.Settings.MachineTranslator) == editing.Id)
            detail += Environment.NewLine + Environment.NewLine + L.T("删除后，翻译源将切换为自动。");
        if (!Dialog.Confirm(this, L.F("删除「{0}」？", editing.Name), detail, L.T("删除"), danger: true)) return;
        AIKey.Remove(editing.Id);
        model.Settings.Providers.Remove(editing);
        if (model.Settings.ActiveProviderId == editing.Id) model.Settings.ActiveProviderId = model.Settings.Providers.FirstOrDefault()?.Id;
        model.SaveSettings();
        model.Ai.Refresh();
        if (model.Ai.HasKey) _ = model.Ai.Check();
        RenderProviders();
        RenderKey();
        RenderVoiceClone();
    }

    private void GetKey_Click(object sender, RoutedEventArgs e)
    {
        var url = ProviderPreset.Find(TagOf(PresetBox)).KeyUrl;
        if (url.Length > 0) Native.Open(url);
    }

    // MARK: Speaking

    private string SpeakLanguage()
    {
        var t = TagOf(SpeakTargetBox);
        var resolved = string.IsNullOrWhiteSpace(t) || t.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? model.Speak?.Target() ?? "en"
            : t;
        return string.IsNullOrWhiteSpace(resolved) || resolved.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : resolved;
    }

    private void RenderVoices()
    {
        var lang = SpeakLanguage();
        var voices = Voices.All.Where(v => Voices.Fits(v, lang)).ToList();
        var was = loading;
        loading = true;
        VoiceBox.Items.Clear();
        var preferred = Voices.For(lang, model.Settings.Voices.GetValueOrDefault(lang));
        foreach (var v in voices)
        {
            var item = new ComboBoxItem { Content = v.DisplayName, Tag = v.Id };
            VoiceBox.Items.Add(item);
            if (v.Id == preferred?.Id) VoiceBox.SelectedItem = item;
        }
        loading = was;
        var name = L.T(Languages.ChineseName(lang));
        var ming = model.Ai.HasMingVoices && SpeakEngine.MingVoice(lang) != null;
        var missing = voices.Count == 0;
        VoiceRow.Visibility = missing && !ming ? Visibility.Collapsed : Visibility.Visible;
        VoiceMissing.Visibility = missing && !ming ? Visibility.Visible : Visibility.Collapsed;
        VoiceSettingsBtn.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        if (!installingVoice)
        {
            UiText.Set(VoiceMissingText, "Text", () => L.F("这台电脑还没有{0}语音", name));
            UiText.Set(VoiceInstallBtn, "Content", () => L.F("一键安装{0}语音", name));
            VoiceInstallBtn.IsEnabled = true;
        }
        var cloneOn = model.Settings.VoiceClone.Enabled;
        UiText.Set(VoiceHelp, "Text", () => cloneOn
            ? missing
                ? L.F("已开启「我的声音」。如需离线兜底，可安装 Windows 自带的{0}语音包（从 Windows 更新下载，约几十 MB，需要管理员权限）。", name)
                : L.F("已开启「我的声音」：云端音色不可用时，自动回退到此 Windows {0}语音。", name)
            : ming && !model.Settings.Voices.ContainsKey(lang)
                ? L.F("当前使用蚂蚁百灵：{0}默认用 Ming 合成；选一个 Windows 声音则改用它。", name)
                : missing
                    ? L.F("安装 Windows 自带的{0}语音包（从 Windows 更新下载，约几十 MB，需要管理员权限）。装好后在这里选声音、试听。", name)
                    : L.F("播报{0}时使用的 Windows 语音。", name));
    }

    private bool installingVoice;

    private async void VoiceInstall_Click(object sender, RoutedEventArgs e)
    {
        var lang = SpeakLanguage();
        var name = L.T(Languages.ChineseName(lang));
        installingVoice = true;
        VoiceInstallBtn.IsEnabled = false;
        UiText.Set(VoiceInstallBtn, "Content", () => L.T("安装中…"));
        // Windows reports no progress to us: show the time so far, so a slow download doesn't look frozen.
        var started = DateTime.Now;
        var tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) =>
        {
            var t = DateTime.Now - started;
            UiText.Set(VoiceMissingText, "Text", () => L.F("正在从 Windows 更新下载{0}语音 · 已用 {1}:{2:00}", name, (int)t.TotalMinutes, t.Seconds));
        };
        tick.Start();
        UiText.Set(VoiceMissingText, "Text", () => L.F("正在从 Windows 更新下载{0}语音 · 已用 0:00", name));
        UiText.Set(VoiceHelp, "Text", () => L.T("Windows 更新有时较慢，可能要几分钟；可以先关掉这个窗口，装好后重新打开设置就能选声音。"));
        var result = await Voices.Install(lang);
        tick.Stop();
        installingVoice = false;
        RenderVoices();
        UiText.Set(VoiceHelp, "Text", () => result switch
        {
            Voices.InstallResult.Installed => L.F("✓ {0}语音装好了，可以试听。", name),
            Voices.InstallResult.NeedsRestart => L.F("{0}语音已经安装，重启会译后就能在这里选到。", name),
            Voices.InstallResult.Cancelled => L.T("安装已取消。"),
            _ => L.F("没能自动安装（可能是公司电脑限制了 Windows 更新）。可以点下面的按钮，在系统设置 › 语音 › 添加语音 里手动添加{0}。", name),
        });
    }

    private void VoiceSettings_Click(object sender, RoutedEventArgs e) => Native.Open("ms-settings:speech");

    private void Voice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading || VoiceBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        model.Settings.Voices[SpeakLanguage()] = id;
        model.SaveSettings();
    }

    private static string PreviewSampleFor(string lang) => lang switch
    {
        "zh-CN" => "你好，我这边能听清楚。",
        "zh-TW" => "你好，我這邊聽得很清楚。",
        "ja" => "こんにちは、よく聞こえています。",
        "ko" => "안녕하세요, 잘 들립니다.",
        "es" => "Hola, te escucho bien.",
        "fr" => "Bonjour, je vous entends bien.",
        "de" => "Hallo, ich höre Sie gut.",
        "pt" => "Olá, estou ouvindo bem.",
        _ => "Hi, I can hear you clearly.",
    };

    private async void TryVoice_Click(object sender, RoutedEventArgs e)
    {
        var lang = SpeakLanguage();
        if (!await model.EnsureEngines()) return;
        await model.Speak!.SayIntoRoom(PreviewSampleFor(lang), lang, intoRoom: false);
    }

    // MARK: Voice Cloning ("我的声音")

    private string CurrentCloneProvider() =>
        TagOf(CloneProviderBox) is { Length: > 0 } p ? p : VoiceCloneProvider.Find(model.Settings.VoiceClone.Provider).Id;

    private void RenderVoiceClone(bool reloadFields = false)
    {
        var vc = model.Settings.VoiceClone;
        var info = VoiceCloneProvider.Find(vc.Provider);
        var was = loading;
        loading = true;
        CloneVoiceOn.IsChecked = vc.Enabled;
        CloneVoicePanel.Visibility = vc.Enabled ? Visibility.Visible : Visibility.Collapsed;
        if (!CloneProviderBox.IsDropDownOpen)
            Fill(CloneProviderBox, VoiceCloneProvider.All.Select(p => (p.Id, L.T(p.Name))).ToArray(), info.Id);
        var currentModel = vc.ModelFor(info.Id);
        var models = info.Models.Contains(currentModel, StringComparer.Ordinal)
            ? info.Models
            : [currentModel, .. info.Models];
        if (!CloneModelBox.IsDropDownOpen)
            Fill(CloneModelBox, models.Select(m => (m, m)).ToArray(), currentModel);
        if (reloadFields || !CloneVoiceIdBox.IsKeyboardFocused)
            CloneVoiceIdBox.Text = vc.VoiceIdFor(info.Id) ?? "";
        loading = was;

        var hasStandalone = AIKey.Read(VoiceCloneProvider.KeyId(info.Id)) != null;
        var creds = VoiceCloneClient.ResolveCredentials(model.Settings, info.Id);
        if (hasStandalone)
        {
            UiText.Set(CloneKeyStatusText, "Text", () => L.T("✓ 已保存独立 Key"));
            CloneKeyStatusText.Foreground = Theme.OnAir;
        }
        else if (creds is { ReusedFromAi: true })
        {
            var providerName = info.Name;
            UiText.Set(CloneKeyStatusText, "Text", () => L.F("✓ 已复用 AI 服务中的 {0} Key", L.T(providerName)));
            CloneKeyStatusText.Foreground = Theme.OnAir;
        }
        else
        {
            UiText.Set(CloneKeyStatusText, "Text", () => L.T("未配置 Key，请先填写或到「AI 服务」添加"));
            CloneKeyStatusText.Foreground = Theme.Warn;
        }
        CloneKeyClearBtn.Visibility = hasStandalone ? Visibility.Visible : Visibility.Collapsed;
        CloneKeyLink.Visibility = info.KeyUrl.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateVoiceCloneButtons();
    }

    private void UpdateVoiceCloneButtons()
    {
        var recording = voiceRecorder?.IsRecording == true;
        var busy = cloneEnrolling || clonePreviewing;
        CloneProviderBox.IsEnabled = !recording && !busy;
        CloneModelBox.IsEnabled = !recording && !busy;
        CloneKeyBox.IsEnabled = !recording && !cloneEnrolling;
        CloneKeySaveBtn.IsEnabled = !recording && !cloneEnrolling;
        CloneKeyClearBtn.IsEnabled = !recording && !cloneEnrolling;
        CloneVoiceIdBox.IsEnabled = !recording && !cloneEnrolling;
        ClonePromptBox.IsEnabled = !recording && !cloneEnrolling;
        CloneRecordBtn.IsEnabled = !busy;
        CloneImportBtn.IsEnabled = !recording && !busy;
        ClonePreviewBtn.IsEnabled = !recording && !busy;

        if (recording)
        {
            var sec = (int)Math.Floor(voiceRecorder!.ElapsedSeconds);
            UiText.Set(CloneRecordBtn, "Content", () => L.F("⏹ 停止并复刻 ({0}:{1:00})", sec / 60, sec % 60));
            CloneRecordBtn.Style = (Style)FindResource("DangerBtn");
        }
        else
        {
            UiText.Set(CloneRecordBtn, "Content", () => L.T("🎙 录制复刻"));
            CloneRecordBtn.Style = (Style)FindResource("PrimaryBtn");
        }

        UiText.Set(ClonePreviewBtn, "Content", () => clonePreviewing ? L.T("试听中…") : L.T("▶ 试听我的声音"));
    }

    private void SetCloneStatus(Func<string> message, Brush brush)
    {
        UiText.Set(CloneStatusText, "Text", message);
        CloneStatusText.Foreground = brush;
        CloneStatusText.Visibility = Visibility.Visible;
    }

    private void ClearCloneStatus()
    {
        CloneStatusText.Visibility = Visibility.Collapsed;
    }

    private CancellationTokenSource ReplaceCloneCts()
    {
        CancelVoiceCloneTask();
        var cts = new CancellationTokenSource();
        voiceCloneCts = cts;
        return cts;
    }

    private void StopAndDisposeRecorder()
    {
        var recorder = voiceRecorder;
        voiceRecorder = null;
        if (recorder != null && ReferenceEquals(Volatile.Read(ref failedVoiceRecorder), recorder))
        {
            Volatile.Write(ref failedVoiceRecorder, null);
            Volatile.Write(ref failedVoiceRecorderError, null);
        }
        if (recorder == null) return;
        try { recorder.Dispose(); }
        catch (Exception ex) { Log.Debug($"voice-clone: recorder dispose failed {ex.GetType().Name}"); }
    }

    private void CancelVoiceCloneTask()
    {
        var cts = voiceCloneCts;
        voiceCloneCts = null;
        if (cts == null) return;
        try { cts.Cancel(); }
        catch { }
    }

    private void FlushCloneVoiceId()
    {
        if (!cloneVoiceIdDirty) return;
        cloneVoiceIdDirty = false;
        model.SaveSettings();
    }

    private void CloneVoiceOn_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        FlushCloneVoiceId();
        var on = CloneVoiceOn.IsChecked == true;
        if (!on && voiceRecorder != null)
        {
            StopAndDisposeRecorder();
            ClearCloneStatus();
        }
        model.Settings.VoiceClone.Enabled = on;
        model.SaveSettings();
        RenderVoiceClone();
        RenderVoices();
    }

    private void CloneProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var provider = TagOf(CloneProviderBox);
        if (provider.Length == 0) return;
        FlushCloneVoiceId();
        model.Settings.VoiceClone.Provider = provider;
        model.SaveSettings();
        CloneKeyBox.Clear();
        ClearCloneStatus();
        RenderVoiceClone(reloadFields: true);
    }

    private void CloneModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var provider = CurrentCloneProvider();
        var m = TagOf(CloneModelBox);
        if (m.Length == 0) return;
        FlushCloneVoiceId();
        model.Settings.VoiceClone.SetModel(provider, m);
        model.SaveSettings();
        ClearCloneStatus();
        RenderVoiceClone(reloadFields: true);
    }

    private void CloneKeySave_Click(object sender, RoutedEventArgs e)
    {
        var provider = CurrentCloneProvider();
        var key = CloneKeyBox.Password.Trim();
        if (key.Length == 0)
        {
            SetCloneStatus(() => L.T("请先输入 API Key"), Theme.Warn);
            CloneKeyBox.Focus();
            return;
        }
        if (!AIKey.Save(VoiceCloneProvider.KeyId(provider), key))
        {
            SetCloneStatus(() => L.T("保存 API Key 失败，请重试"), Theme.Warn);
            return;
        }
        CloneKeyBox.Clear();
        RenderVoiceClone();
        SetCloneStatus(() => L.T("✓ 已保存独立 API Key"), Theme.OnAir);
    }

    private void CloneKeyClear_Click(object sender, RoutedEventArgs e)
    {
        var provider = CurrentCloneProvider();
        AIKey.Remove(VoiceCloneProvider.KeyId(provider));
        CloneKeyBox.Clear();
        RenderVoiceClone();
        SetCloneStatus(() => L.T("已清除独立 API Key"), Theme.Grey);
    }

    private void CloneGetKey_Click(object sender, RoutedEventArgs e)
    {
        var url = VoiceCloneProvider.Find(CurrentCloneProvider()).KeyUrl;
        if (url.Length > 0) Native.Open(url);
    }

    private void CloneVoiceId_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        var provider = CurrentCloneProvider();
        var value = CloneVoiceIdBox.Text.Trim();
        var existing = model.Settings.VoiceClone.VoiceIdFor(provider) ?? "";
        if (value == existing) return;
        model.Settings.VoiceClone.SetVoiceId(provider, value);
        cloneVoiceIdDirty = true;
    }

    private void CloneVoiceId_LostFocus(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        FlushCloneVoiceId();
    }

    private async void CloneRecord_Click(object sender, RoutedEventArgs e)
    {
        if (cloneEnrolling || clonePreviewing) return;

        if (voiceRecorder is { } active)
        {
            // A failed recorder must never be enrolled even if a click lands before Failed's BeginInvoke runs.
            if (ReferenceEquals(Volatile.Read(ref failedVoiceRecorder), active))
            {
                var err = Volatile.Read(ref failedVoiceRecorderError);
                StopAndDisposeRecorder();
                if (!string.IsNullOrEmpty(err)) SetCloneStatus(() => err, Theme.Warn);
                UpdateVoiceCloneButtons();
                return;
            }
            await FinishRecordingAndEnrollAsync(active);
            return;
        }

        var provider = CurrentCloneProvider();
        var info = VoiceCloneProvider.Find(provider);
        if (VoiceCloneClient.ResolveCredentials(model.Settings, provider) == null)
        {
            SetCloneStatus(() => L.T("请先配置 API Key，或到「AI 服务」添加对应平台"), Theme.Warn);
            CloneKeyBox.Focus();
            return;
        }
        if (info.NeedsSampleText && string.IsNullOrWhiteSpace(ClonePromptBox.Text))
        {
            SetCloneStatus(() => L.T("硅基流动复刻音色需要填写参考音频对应的原文"), Theme.Warn);
            ClonePromptBox.Focus();
            return;
        }

        StopAndDisposeRecorder();
        var recorder = new VoiceSampleRecorder(model.Routing.MyMicId);
        // WASAPI capture callbacks run on a worker thread: always use async Dispatcher.BeginInvoke
        // (never synchronous Dispatcher.Invoke) so StopAndBuildWav() cannot deadlock the capture thread.
        recorder.ElapsedChanged += sec =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (closing || !ReferenceEquals(voiceRecorder, recorder) || !recorder.IsRecording) return;
                var totalSec = (int)Math.Floor(sec);
                UiText.Set(CloneRecordBtn, "Content", () => L.F("⏹ 停止并复刻 ({0}:{1:00})", totalSec / 60, totalSec % 60));
                SetCloneStatus(() => L.F("正在录制参考音频… {0}:{1:00}（建议朗读 10~15 秒，最长 30 秒）", totalSec / 60, totalSec % 60), Theme.Primary);
            });
        };
        recorder.AutoStopped += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (closing || !ReferenceEquals(voiceRecorder, recorder)) return;
                _ = FinishRecordingAndEnrollAsync(recorder);
            });
        };
        recorder.Failed += err =>
        {
            Volatile.Write(ref failedVoiceRecorderError, err);
            Volatile.Write(ref failedVoiceRecorder, recorder);
            Dispatcher.BeginInvoke(() =>
            {
                if (closing || !ReferenceEquals(voiceRecorder, recorder)) return;
                StopAndDisposeRecorder();
                SetCloneStatus(() => err, Theme.Warn);
                UpdateVoiceCloneButtons();
            });
        };

        voiceRecorder = recorder;
        recorder.Start();
        if (!recorder.IsRecording)
        {
            var startErr = ReferenceEquals(Volatile.Read(ref failedVoiceRecorder), recorder)
                ? Volatile.Read(ref failedVoiceRecorderError)
                : null;
            StopAndDisposeRecorder();
            if (!string.IsNullOrEmpty(startErr)) SetCloneStatus(() => startErr, Theme.Warn);
            UpdateVoiceCloneButtons();
            return;
        }
        UpdateVoiceCloneButtons();
        SetCloneStatus(() => L.F("正在录制参考音频… {0}:{1:00}（建议朗读 10~15 秒，最长 30 秒）", 0, 0), Theme.Primary);
    }

    private void ReleaseCloneOperation(CancellationTokenSource cts, ref bool flag)
    {
        if (ReferenceEquals(voiceCloneCts, cts))
        {
            voiceCloneCts = null;
            flag = false;
        }
        cts.Dispose();
        if (!closing) UpdateVoiceCloneButtons();
    }

    private async Task FinishRecordingAndEnrollAsync(VoiceSampleRecorder recorder)
    {
        if (closing || !ReferenceEquals(voiceRecorder, recorder) || ReferenceEquals(Volatile.Read(ref failedVoiceRecorder), recorder)) return;
        // Capture provider/prompt and lock the UI before awaiting StopAndBuildWav() so neither a fast
        // double-click nor a provider switch can race while WASAPI is stopping and encoding WAV.
        var provider = CurrentCloneProvider();
        var promptText = ClonePromptBox.Text.Trim();
        voiceRecorder = null;
        cloneEnrolling = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();

        var focusPrompt = false;
        try
        {
            (byte[] WavBytes, double Seconds) recorded;
            try
            {
                recorded = await Task.Run(() =>
                {
                    try { return recorder.StopAndBuildWav(); }
                    finally { recorder.Dispose(); }
                });
            }
            catch (Exception ex)
            {
                Log.Debug($"voice-clone: recorder stop failed {ex.GetType().Name}");
                if (!closing) SetCloneStatus(() => L.T("停止录音失败，请重试"), Theme.Warn);
                return;
            }

            if (closing || cts.IsCancellationRequested) return;
            if (recorded.Seconds < VoiceSampleRecorder.MinSeconds)
            {
                SetCloneStatus(() => L.F("录音时长不足 {0:0} 秒，请至少朗读 3 秒后重试", VoiceSampleRecorder.MinSeconds), Theme.Warn);
                return;
            }

            var info = VoiceCloneProvider.Find(provider);
            if (info.NeedsSampleText && string.IsNullOrEmpty(promptText))
            {
                SetCloneStatus(() => L.T("硅基流动复刻音色需要填写参考音频对应的原文"), Theme.Warn);
                focusPrompt = true;
                return;
            }

            await EnrollAudioCoreAsync(provider, recorded.WavBytes, "sample.wav", promptText, cts.Token);
        }
        finally
        {
            ReleaseCloneOperation(cts, ref cloneEnrolling);
            if (focusPrompt && !closing) ClonePromptBox.Focus();
        }
    }

    private async void CloneImport_Click(object sender, RoutedEventArgs e)
    {
        if (voiceRecorder != null || cloneEnrolling || clonePreviewing) return;

        var provider = CurrentCloneProvider();
        var info = VoiceCloneProvider.Find(provider);
        if (VoiceCloneClient.ResolveCredentials(model.Settings, provider) == null)
        {
            SetCloneStatus(() => L.T("请先配置 API Key，或到「AI 服务」添加对应平台"), Theme.Warn);
            CloneKeyBox.Focus();
            return;
        }
        var promptText = ClonePromptBox.Text.Trim();
        if (info.NeedsSampleText && string.IsNullOrEmpty(promptText))
        {
            SetCloneStatus(() => L.T("硅基流动复刻音色需要填写参考音频对应的原文"), Theme.Warn);
            ClonePromptBox.Focus();
            return;
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("选择参考音频文件"),
            Filter = $"{L.T("音频文件")} (*.wav;*.mp3;*.m4a)|*.wav;*.mp3;*.m4a|{L.T("所有文件")} (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) != true) return;
        if (closing || voiceRecorder != null || cloneEnrolling || clonePreviewing) return;

        const long MaxAudioBytes = 10L * 1024 * 1024;
        var path = dlg.FileName;
        if (!File.Exists(path))
        {
            SetCloneStatus(() => L.T("未找到所选音频文件"), Theme.Warn);
            return;
        }
        var fi = new FileInfo(path);
        if (fi.Length == 0)
        {
            SetCloneStatus(() => L.T("所选音频文件为空"), Theme.Warn);
            return;
        }
        if (fi.Length > MaxAudioBytes)
        {
            SetCloneStatus(() => L.T("音频文件不能超过 10 MB，请剪短后重试"), Theme.Warn);
            return;
        }

        cloneEnrolling = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();
        try
        {
            byte[] audioBytes;
            try
            {
                audioBytes = await File.ReadAllBytesAsync(path, cts.Token);
            }
            catch (OperationCanceledException)
            {
                if (!closing) SetCloneStatus(() => L.T("已取消音色复刻"), Theme.Grey);
                return;
            }
            catch (Exception ex)
            {
                Log.Debug($"voice-clone: read file failed {ex.GetType().Name}");
                if (!closing) SetCloneStatus(() => L.T("读取音频文件失败，请检查文件权限后重试"), Theme.Warn);
                return;
            }

            await EnrollAudioCoreAsync(provider, audioBytes, Path.GetFileName(path), promptText, cts.Token);
        }
        finally
        {
            ReleaseCloneOperation(cts, ref cloneEnrolling);
        }
    }

    private async Task EnrollAudioCoreAsync(string provider, byte[] audioBytes, string fileName, string? promptText, CancellationToken ct)
    {
        if (closing || ct.IsCancellationRequested) return;
        SetCloneStatus(() => L.T("正在上传参考音频并复刻音色，请稍候…"), Theme.Primary);
        try
        {
            var voiceId = await model.Ai.EnrollVoiceAsync(provider, audioBytes, fileName, promptText, ct);
            if (closing) return;
            model.Settings.VoiceClone.SetVoiceId(provider, voiceId);
            cloneVoiceIdDirty = false;
            model.SaveSettings();
            var was = loading;
            loading = true;
            if (CurrentCloneProvider() == provider)
                CloneVoiceIdBox.Text = voiceId;
            loading = was;
            SetCloneStatus(() => L.T("✓ 音色复刻成功，可点击「▶ 试听我的声音」确认效果"), Theme.OnAir);
        }
        catch (OperationCanceledException)
        {
            if (!closing) SetCloneStatus(() => L.T("已取消音色复刻"), Theme.Grey);
        }
        catch (Exception ex)
        {
            Log.Debug($"voice-clone: enroll failed {ex.GetType().Name}");
            if (!closing) SetCloneStatus(FormatVoiceCloneError(ex, isEnroll: true), Theme.Warn);
        }
    }

    private async void ClonePreview_Click(object sender, RoutedEventArgs e)
    {
        if (voiceRecorder != null || cloneEnrolling || clonePreviewing) return;
        FlushCloneVoiceId();
        var provider = CurrentCloneProvider();
        if (VoiceCloneClient.ResolveCredentials(model.Settings, provider) == null)
        {
            SetCloneStatus(() => L.T("请先配置 API Key，或到「AI 服务」添加对应平台"), Theme.Warn);
            CloneKeyBox.Focus();
            return;
        }
        var voiceId = model.Settings.VoiceClone.VoiceIdFor(provider);
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            SetCloneStatus(() => L.T("请先录制/导入复刻音色，或粘贴已有音色 ID"), Theme.Warn);
            CloneVoiceIdBox.Focus();
            return;
        }

        clonePreviewing = true;
        var cts = ReplaceCloneCts();
        UpdateVoiceCloneButtons();
        SetCloneStatus(() => L.T("正在合成试听语音…"), Theme.Primary);
        try
        {
            if (!await model.EnsureEngines())
            {
                if (!closing) SetCloneStatus(() => L.T("播报引擎尚未就绪，请先完成识别模型下载"), Theme.Warn);
                return;
            }
            if (closing || cts.IsCancellationRequested) return;
            var lang = SpeakLanguage();
            await model.Speak!.PreviewClonedVoiceAsync(PreviewSampleFor(lang), lang, cts.Token);
            if (!closing) SetCloneStatus(() => L.T("✓ 试听播放完成"), Theme.OnAir);
        }
        catch (OperationCanceledException)
        {
            if (!closing) ClearCloneStatus();
        }
        catch (Exception ex)
        {
            Log.Debug($"voice-clone: preview failed {ex.GetType().Name}");
            if (!closing) SetCloneStatus(FormatVoiceCloneError(ex, isEnroll: false), Theme.Warn);
        }
        finally
        {
            ReleaseCloneOperation(cts, ref clonePreviewing);
        }
    }

    private static Func<string> FormatVoiceCloneError(Exception ex, bool isEnroll) => ex switch
    {
        AiException { Failure: AiFailure.NoKey } => () => L.T("未配置 API Key 或音色 ID，请检查后重试"),
        AiException { Failure: AiFailure.InvalidKey } => () => L.T("API Key 无效或没有权限，请检查后重新填写"),
        AiException { Failure: AiFailure.Forbidden, Detail: var detail } => () => AiClient.FormatForbiddenError(detail),
        AiException { Failure: AiFailure.RateLimited } => () => L.T("请求过于频繁或额度不足，请稍后再试"),
        AiException { Failure: AiFailure.Timeout } => () => L.T("请求超时，请检查网络连接后重试"),
        AiException { Failure: AiFailure.Network } => () => L.T("无法连接到云端服务，请检查网络或代理设置"),
        AiException { Failure: AiFailure.Http } => () => isEnroll
            ? L.T("云端复刻请求被拒绝，请检查模型、音频格式或音色配额")
            : L.T("云端合成请求被拒绝，请检查模型与音色 ID 是否匹配"),
        AiException { Failure: AiFailure.Parse } => () => L.T("云端返回格式异常，请稍后重试"),
        InvalidDataException => () => L.T("云端未返回有效音频，请检查音色 ID 与模型"),
        _ => () => isEnroll
            ? L.T("音色复刻失败，请检查网络、Key 与参考音频后重试")
            : L.T("试听失败，请检查网络、Key 与音色 ID 后重试"),
    };

    private bool installing;

    private void ListenMic_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        model.Settings.ListenMic = ListenMicOn.IsChecked == true;
        model.SaveSettings();
        RenderFrom();
    }

    private void RenderFrom()
    {
        var mic = model.Settings.ListenMic;
        ListenMicOn.IsChecked = mic;
        ListenMicRow.Visibility = mic ? Visibility.Visible : Visibility.Collapsed;
        UiText.Set(FromHelp, "Text", () => mic
            ? L.T("电脑放出来的声音（对方）和麦克风（你自己、会议室里的人）分开识别，两边同时说话也都能记下。用音箱外放时，麦克风收到的回声会自动去掉，同一句不会记两遍。")
            : L.T("只听电脑放出来的声音，你自己和身边的人说的话不会记下来。"));
        if (model.IsListening) UiText.Set(FromHelp, "Text", () => L.T("改动从下一场会议开始生效。"));
    }


    // The microphones and the virtual cable as last read. Reading them asks Windows about every audio
    // device, about a tenth of a second each on a plain PC and far longer with many devices; done on
    // the UI thread at every activation (six reads), the window took a second or more to open (issue #1).
    private List<(string Id, string Name)> mics = [];
    private bool devicesKnown, cable, routed;
    private bool devicesBusy, devicesAgain;

    private async Task RefreshDevices()
    {
        if (devicesBusy)
        {
            devicesAgain = true;
            return;
        }
        devicesBusy = true;
        try
        {
            do
            {
                devicesAgain = false;
                (mics, cable, routed) = await Task.Run(() =>
                {
                    var installed = VirtualCable.Installed;
                    return (DefaultDevices.Mics(), installed, installed && model.Routing.Routed);
                });
                devicesKnown = true;
            } while (devicesAgain);
        }
        catch (Exception e) { Log.Debug($"settings: devices {e.GetType().Name}"); }
        finally { devicesBusy = false; }
        if (!installing) RenderCable();
        FillMics();
    }

    private void FillMics()
    {
        var was = loading;
        loading = true;
        Fill(ListenMicBox, [("", L.T("自动（系统麦克风）")), .. mics], model.Settings.ListenMicId ?? "");
        Fill(MicBox, [("", L.T("自动（系统原来的麦克风）")), .. mics], model.Settings.SpeakMicId ?? "");
        loading = was;
    }

    private void RenderCable()
    {
        // Until the first read, nothing rather than a wrong "还没有虚拟麦克风".
        CableRowVisible(devicesKnown);
        if (!devicesKnown) return;
        var ok = cable;
        UiText.Set(CableText, "Text", () => ok ? L.T("✓ 已安装 VB-CABLE 虚拟麦克风") : L.T("还没有虚拟麦克风"));
        UiText.Set(CableHelp, "Text", () => ok
            ? routed ? L.T("系统麦克风现在是 CABLE Output，播报会送进会议。") : L.T("同声传译打开后，播报会从 CABLE Output 送进会议。")
            : L.T("同声传译要靠它把译好的声音送进会议。点「一键安装」会从 VB-Audio 官网下载免费的 VB-CABLE，校验后打开它的安装程序，需要管理员权限。"));
        CableBtn.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
        CableBtn.IsEnabled = true;
        UiText.Set(CableBtn, "Content", () => L.T("一键安装"));
        RouteOn.IsEnabled = ok;
    }

    private void CableRowVisible(bool known)
    {
        var v = known ? Visibility.Visible : Visibility.Hidden;
        CableText.Visibility = v;
        CableHelp.Visibility = v;
        if (!known) CableBtn.Visibility = Visibility.Collapsed;
    }

    private async void Cable_Click(object sender, RoutedEventArgs e)
    {
        installing = true;
        CableBtn.IsEnabled = false;
        UiText.Set(CableBtn, "Content", () => L.T("安装中…"));
        var message = await model.InstallCable(new Progress<string>(m => CableHelp.Text = m));
        installing = false;
        await RefreshDevices();
        if (message != null) CableHelp.Text = message;
    }

    // MARK: Updates

    private void FillUpdateModes() => Fill(UpdateModeBox,
    [
        ("TrayOnly", L.T("仅托盘/设置内提示（不弹窗）")),
        ("PopupWhenIdle", L.T("空闲时弹窗（全屏/游戏免打扰）")),
        ("Manual", L.T("仅手动检查")),
    ], model.Settings.UpdateMode.ToString());

    private void RenderUpdates()
    {
        var u = App.Updates;
        VersionText.Text = $"{Brand.Name} {u.Version}";
        var found = u.AvailableVersion;
        UiText.Set(UpdateBtn, "Content", () => found != null ? L.F("查看新版本 {0}", found) : L.T("检查更新"));
        UpdateBtn.Style = (Style)FindResource(found != null ? "PrimaryBtn" : "Btn");
        var mode = model.Settings.UpdateMode;
        UiText.Set(UpdateText, "Text", () => u.Status.Length > 0 ? u.Status
            : !u.Installed ? L.T("当前不是安装版（开发版），不能自动更新。")
            : mode == UpdateCheckMode.Manual ? L.T("已关闭自动检查更新，需要时可点击「检查更新」。")
            : mode == UpdateCheckMode.PopupWhenIdle ? L.T("每 6 小时自动检查新版本，全屏或游戏时免打扰。")
            : L.T("每 6 小时静默检查新版本，仅在托盘菜单和此处提示，不主动弹窗。"));
    }

    /// Checks GitHub; a newer version opens the 发现新版本 box, where the user decides.
    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        UpdateBtn.IsEnabled = false;
        var found = App.Updates.AvailableVersion != null || await App.Updates.Check();
        UpdateBtn.IsEnabled = true;
        if (found) UpdateWindow.ShowFor(model, App.Updates);
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e) => Native.Open(ReleaseCheck.RepoUrl);

    // MARK: General & Speech Models

    private void FillAsrLanguages()
    {
        // SenseVoice 只支持 auto/zh/en/ja/ko/yue，语言列表跟当前本地模型走；Whisper 用完整多语列表。
        var source = AsrModels.IsWhisper(model.ActiveAsrModel)
            ? Languages.WhisperSource
            : Languages.Source.Prepend(new Lang("自动检测", "auto")).ToArray();
        var items = source.Select(l => (l.Code, l.Code == "auto" ? L.T(l.Name) : l.Name)).ToArray();
        var current = items.Any(i => i.Code == model.Settings.AsrLanguage) ? model.Settings.AsrLanguage : "auto";
        Fill(AsrLangBox, items, current);
    }

    private void FillAsrThreads() => Fill(AsrThreadsBox,
        Enumerable.Range(1, 8).Select(n => (n.ToString(), n.ToString())).ToArray(),
        AppSettings.ClampAsrThreads(model.Settings.AsrThreads).ToString());

    private async void AsrThreads_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        if (!int.TryParse(TagOf(AsrThreadsBox), out var threads)) return;
        threads = AppSettings.ClampAsrThreads(threads);
        if (threads == AppSettings.ClampAsrThreads(model.Settings.AsrThreads)) return;
        if (model.IsListening || model.Settings.UseRemoteAsr || model.Settings.UseSonioxAsr)
        {
            if (model.IsListening) model.Say(L.T("结束当前会议后可切换或删除模型"));
            var was = loading;
            loading = true;
            FillAsrThreads();
            loading = was;
            return;
        }
        model.Settings.AsrThreads = threads;
        // Reloads the recognizer so the new thread count takes effect.
        await model.SwitchAsrModel(model.ActiveAsrModel);
        RenderModels();
    }

    private async void AsrLang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var lang = TagOf(AsrLangBox);
        if (lang.Length == 0 || lang == model.Settings.AsrLanguage) return;
        if (model.IsListening)
        {
            model.Say(L.T("结束当前会议后可切换或删除模型"));
            var was = loading;
            loading = true;
            FillAsrLanguages();
            loading = was;
            return;
        }
        await model.SwitchAsrModel(model.ActiveAsrModel, lang);
        RenderModels();
    }

    private void RenderModels()
    {
        var active = model.ActiveAsrModel;
        var activeInfo = AsrModels.InfoOf(active);
        var s = model.Settings;
        var remotePreset = RemoteAsrPresets.Find(s.RemoteAsr.Provider);
        UiText.Set(ModelState, "Text", () => s.UseSonioxAsr
            ? L.F("当前模型：Soniox · {0}", s.SonioxAsrModel)
            : s.UseRemoteAsr
                ? L.F("当前模型：远程 · {0}", L.T(remotePreset.NameKey))
                : model.ModelsReady
                    ? L.F("当前模型：{0}", L.T(activeInfo.NameKey))
                    : L.T("识别模型未下载，首次收听前会自动下载"));

        var busy = model.IsListening;
        var canChangeAsr = !busy && !asrSettingsApplying && downloadingModel == null;
        AsrBusyHint.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AsrEngineLocal.IsEnabled = canChangeAsr;
        AsrEngineRemote.IsEnabled = canChangeAsr;
        AsrEngineSoniox.IsEnabled = canChangeAsr;
        var showingRemote = AsrEngineRemote.IsChecked == true;
        var showingSoniox = AsrEngineSoniox.IsChecked == true;
        var showingLocal = !showingRemote && !showingSoniox;
        LocalAsrPanel.Visibility = showingLocal ? Visibility.Visible : Visibility.Collapsed;
        RemoteAsrPanel.Visibility = showingRemote ? Visibility.Visible : Visibility.Collapsed;
        SonioxAsrPanel.Visibility = showingSoniox ? Visibility.Visible : Visibility.Collapsed;
        SonioxAsrPanel.IsEnabled = canChangeAsr;
        RemoteAsrSaveBtn.IsEnabled = canChangeAsr && !remoteAsrTesting;
        RemoteAsrTestBtn.IsEnabled = !asrSettingsApplying && !remoteAsrTesting;
        // SenseVoice 也可以指定识别语言（auto/zh/en/ja/ko/yue），语言面板对本地模型显示。
        AsrLangPanel.Visibility = showingLocal ? Visibility.Visible : Visibility.Collapsed;
        AsrLangBox.IsEnabled = canChangeAsr && !s.UseRemoteAsr && !s.UseSonioxAsr;
        var wasLoading = loading;
        loading = true;
        FillAsrLanguages();
        loading = wasLoading;
        UpdateLocalRemoteRefineHint();
        AsrThreadsBox.IsEnabled = AsrLangBox.IsEnabled;

        AsrModelList.Children.Clear();
        foreach (var info in AsrModels.All)
        {
            var isActive = info.Model == active;
            var installed = model.Models.IsReady(info.Model);
            var isDownloading = downloadingModel == info.Model;

            var card = new Border
            {
                Background = isActive ? Theme.PrimarySoft : Theme.Surface,
                BorderBrush = isActive ? Theme.Primary : Theme.Line,
                BorderThickness = new Thickness(isActive ? 1.5 : 1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
            };

            var stack = new StackPanel();
            var top = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            DockPanel.SetDock(actions, Dock.Right);

            var target = info.Model;
            if (isDownloading)
            {
                actions.Children.Add(new TextBlock
                {
                    Text = L.F("下载中 {0}%", downloadPercent),
                    Foreground = Theme.Primary,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                });
                var cancelBtn = new Button { Content = L.T("取消"), Style = (Style)FindResource("GhostBtn") };
                cancelBtn.Click += (_, _) => modelDownloadCts?.Cancel();
                actions.Children.Add(cancelBtn);
            }
            else if (isActive && installed)
            {
                actions.Children.Add(new Border
                {
                    Background = Theme.PrimarySoft,
                    BorderBrush = Theme.LineStrong,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 3, 10, 3),
                    Child = new TextBlock { Text = L.T("使用中"), Foreground = Theme.Primary, FontSize = 12, FontWeight = FontWeights.SemiBold },
                });
            }
            else if (installed)
            {
                var useBtn = new Button { Content = L.T("切换"), Style = (Style)FindResource("PrimaryBtn"), IsEnabled = canChangeAsr };
                useBtn.Click += (_, _) => _ = SwitchModelAsync(target);
                actions.Children.Add(useBtn);

                var delBtn = new Button { Content = L.T("删除"), Style = (Style)FindResource("GhostBtn"), Margin = new Thickness(4, 0, 0, 0), IsEnabled = canChangeAsr };
                delBtn.Click += (_, _) => DeleteModel(target);
                actions.Children.Add(delBtn);
            }
            else
            {
                var dlBtn = new Button { Content = L.T("下载"), Style = (Style)FindResource("Btn"), IsEnabled = canChangeAsr };
                dlBtn.Click += (_, _) => _ = DownloadAndSwitchModelAsync(target);
                actions.Children.Add(dlBtn);
            }

            top.Children.Add(actions);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = L.T(info.NameKey), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Theme.Ink });
            labels.Children.Add(new TextBlock { Text = L.T(info.DescKey), FontSize = 11.5, Foreground = Theme.Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
            top.Children.Add(labels);
            stack.Children.Add(top);

            if (isDownloading)
            {
                stack.Children.Add(new ProgressBar
                {
                    Height = 5,
                    Margin = new Thickness(0, 8, 0, 0),
                    Maximum = 100,
                    Value = downloadPercent,
                    Foreground = Theme.Primary,
                    Background = Theme.PrimarySoft,
                    BorderThickness = new Thickness(0),
                });
            }

            card.Child = stack;
            AsrModelList.Children.Add(card);
        }
    }

    private void InitRemoteAsrUi()
    {
        var prevLoading = loading;
        loading = true;
        var cfg = model.Settings.RemoteAsr;
        Fill(RemoteAsrProviderBox, RemoteAsrPresets.All.Select(p => (p.Id, L.T(p.NameKey))).ToArray(), cfg.Provider);
        Fill(RemoteAsrProtocolBox, [
            (RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"),
            (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"),
            (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)"),
        ], RemoteAsrProtocols.Normalize(cfg.Protocol));
        RemoteAsrUrlBox.Text = cfg.BaseUrl;
        FillRemoteAsrModels(cfg.Provider, cfg.Model);
        Fill(RemoteAsrLangBox, [
            ("auto", L.T("自动检测")),
            ("zh", "中文 (zh)"),
            ("en", "English (en)"),
            ("ja", "日本語 (ja)"),
            ("ko", "한국어 (ko)"),
            ("yue", "粤语 (yue)"),
            ("fr", "Français (fr)"),
            ("de", "Deutsch (de)"),
            ("es", "Español (es)"),
            ("ru", "Русский (ru)"),
        ], cfg.Language);
        Fill(RemoteAsrTimeoutBox, new[] { 10, 15, 20, 30, 45 }.Select(sec => (sec.ToString(), L.F("{0} 秒", sec))).ToArray(), cfg.EffectiveTimeoutSeconds().ToString());
        RemoteAsrFallbackOn.IsChecked = cfg.FallbackToLocal;
        LocalRemoteRefineOn.IsChecked = model.Settings.RefineWithRemoteAsr;
        RemoteAsrKeyBox.Password = "";
        remoteAsrKeyDirty = false;
        UpdateRemoteAsrFieldStates();
        UpdateLocalRemoteRefineHint();
        RemoteAsrStatus.Text = "";
        loading = prevLoading;
    }

    private void UpdateLocalRemoteRefineHint()
    {
        var on = model.Settings.RefineWithRemoteAsr;
        var configured = model.Settings.RemoteAsr.IsConfigured();
        if (!on)
        {
            LocalRemoteRefineWarnRow.Visibility = Visibility.Collapsed;
            return;
        }
        LocalRemoteRefineWarnRow.Visibility = Visibility.Visible;
        if (configured)
        {
            var preset = RemoteAsrPresets.Find(model.Settings.RemoteAsr.Provider);
            UiText.Set(LocalRemoteRefineHint, "Text", () => L.F("✓ 将在后台使用 {0} 进行精修复核", L.T(preset.NameKey)));
            LocalRemoteRefineHint.Foreground = Theme.OnAir;
        }
        else
        {
            UiText.Set(LocalRemoteRefineHint, "Text", () => L.T("尚未配置远程 ASR，请先填写服务商与 API Key"));
            LocalRemoteRefineHint.Foreground = Theme.Warn;
        }
    }

    private void LocalRemoteRefine_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        model.Settings.RefineWithRemoteAsr = LocalRemoteRefineOn.IsChecked == true;
        model.SaveSettings();
        UpdateLocalRemoteRefineHint();
    }

    private void GoRemoteAsrConfig_Click(object sender, RoutedEventArgs e)
    {
        if (!asrSettingsApplying) AsrEngineRemote.IsChecked = true;
    }

    private const string CustomModelTag = "__custom__";

    private void FillRemoteAsrModels(string? providerId, string? selectedModel)
    {
        var preset = RemoteAsrPresets.Find(providerId);
        var items = new List<(string Tag, string Text)>();
        foreach (var opt in preset.Models)
            items.Add((opt.Id, L.T(opt.LabelKey)));
        items.Add((CustomModelTag, L.T("自定义模型 ID…")));

        var clean = (selectedModel ?? "").Trim();
        var matched = preset.Models.Any(m => m.Id.Equals(clean, StringComparison.OrdinalIgnoreCase));
        var tagToSelect = matched
            ? preset.Models.First(m => m.Id.Equals(clean, StringComparison.OrdinalIgnoreCase)).Id
            : clean.Length == 0 && preset.Models.Length > 0
                ? preset.Models[0].Id
                : CustomModelTag;

        Fill(RemoteAsrModelBox, items.ToArray(), tagToSelect);
        RemoteAsrCustomModelBox.Text = matched ? "" : clean;
        UpdateRemoteAsrCustomModelVisibility();
    }

    private void UpdateRemoteAsrCustomModelVisibility()
    {
        var isCustom = TagOf(RemoteAsrModelBox) == CustomModelTag;
        RemoteAsrCustomModelRow.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RemoteAsrModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        UpdateRemoteAsrCustomModelVisibility();
    }

    private string ReadSelectedRemoteAsrModel()
    {
        var proto = RemoteAsrProtocols.Normalize(TagOf(RemoteAsrProtocolBox));
        if (proto == RemoteAsrProtocols.DeepSeek) return "";
        var tag = TagOf(RemoteAsrModelBox);
        return tag == CustomModelTag ? RemoteAsrCustomModelBox.Text.Trim() : tag;
    }

    private void UpdateRemoteAsrFieldStates()
    {
        var proto = RemoteAsrProtocols.Normalize(TagOf(RemoteAsrProtocolBox));
        var isDeepSeek = proto == RemoteAsrProtocols.DeepSeek;
        RemoteAsrModelRow.Visibility = isDeepSeek ? Visibility.Collapsed : Visibility.Visible;

        var preset = RemoteAsrPresets.Find(TagOf(RemoteAsrProviderBox));
        var hasSavedKey = !string.IsNullOrWhiteSpace(AIKey.Read(RemoteAsrSettings.KeyId));
        RemoteAsrKeyHint.Text = hasSavedKey
            ? L.T("已保存加密密钥（留空则保持不变；输入新值保存可更新）。密钥仅加密存于本机，不会写入设置或日志。")
            : preset.RequiresKey
                ? L.T("密钥仅加密保存在本机，不会写入设置、日志或导出文件。")
                : L.T("自建内网服务若无需鉴权可留空。");
    }

    private void SelectActiveAsrEngine()
    {
        var prev = loading;
        loading = true;
        var s = model.Settings;
        var activeEngine = s.UseSonioxAsr ? AsrEngineSoniox : s.UseRemoteAsr ? AsrEngineRemote : AsrEngineLocal;
        activeEngine.IsChecked = true;
        loading = prev;
    }

    private async void AsrEngine_Changed(object sender, RoutedEventArgs e)
    {
        if (loading || asrSettingsApplying) return;
        if (model.IsListening)
        {
            model.Say(L.T("结束当前会议后可切换或删除模型"));
            SelectActiveAsrEngine();
            RenderModels();
            return;
        }

        var s = model.Settings;
        if (AsrEngineLocal.IsChecked != true || (!s.UseSonioxAsr && !s.UseRemoteAsr))
        {
            // Choosing a cloud tab opens its form; only Save and Apply changes the active recognizer.
            if (AsrEngineSoniox.IsChecked == true) SonioxAsrStatus.Text = "";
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

    private void RemoteAsrProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var preset = RemoteAsrPresets.Find(TagOf(RemoteAsrProviderBox));
        var prev = loading;
        loading = true;
        Fill(RemoteAsrProtocolBox, [
            (RemoteAsrProtocols.DeepSeek, "DeepSeek (/v1/tools/asr)"),
            (RemoteAsrProtocols.OpenAi, "OpenAI (/audio/transcriptions)"),
            (RemoteAsrProtocols.Bailian, "百炼 (/chat/completions)"),
        ], preset.Protocol);
        RemoteAsrUrlBox.Text = preset.DefaultBaseUrl;
        FillRemoteAsrModels(preset.Id, preset.DefaultModel);
        loading = prev;
        UpdateRemoteAsrFieldStates();
        RemoteAsrStatus.Text = "";
    }

    private void RemoteAsrProtocol_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        UpdateRemoteAsrFieldStates();
    }

    private void RemoteAsrKey_Changed(object sender, RoutedEventArgs e)
    {
        if (!loading) remoteAsrKeyDirty = true;
    }

    private RemoteAsrSettings ReadRemoteAsrForm()
    {
        var timeoutSec = int.TryParse(TagOf(RemoteAsrTimeoutBox), out var sec) ? sec : 15;
        return new RemoteAsrSettings
        {
            Provider = string.IsNullOrWhiteSpace(TagOf(RemoteAsrProviderBox)) ? RemoteAsrPresets.DeepSeek : TagOf(RemoteAsrProviderBox),
            Protocol = RemoteAsrProtocols.Normalize(TagOf(RemoteAsrProtocolBox)),
            BaseUrl = RemoteAsrUrlBox.Text.Trim(),
            Model = ReadSelectedRemoteAsrModel(),
            Language = string.IsNullOrWhiteSpace(TagOf(RemoteAsrLangBox)) ? "auto" : TagOf(RemoteAsrLangBox),
            TimeoutSeconds = timeoutSec,
            FallbackToLocal = RemoteAsrFallbackOn.IsChecked == true,
        };
    }

    private string? EffectiveRemoteAsrKeyForForm()
    {
        var typed = RemoteAsrKeyBox.Password.Trim();
        if (typed.Length > 0) return typed;
        return AIKey.Read(RemoteAsrSettings.KeyId);
    }

    private async void RemoteAsrTest_Click(object sender, RoutedEventArgs e)
    {
        if (remoteAsrTesting) return;
        remoteAsrTesting = true;
        RemoteAsrStatus.Foreground = Theme.Grey;
        RemoteAsrStatus.Text = L.T("正在测试连接…");
        RenderModels();
        try
        {
            var cfg = ReadRemoteAsrForm();
            var result = await RemoteAsrRecognizer.TestConnectionAsync(cfg, EffectiveRemoteAsrKeyForForm());
            RemoteAsrStatus.Foreground = result.Ok ? Theme.OnAir : Theme.Warn;
            RemoteAsrStatus.Text = result.Message;
        }
        finally
        {
            remoteAsrTesting = false;
            RenderModels();
        }
    }

    private async void RemoteAsrSave_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsListening) { model.Say(L.T("结束当前会议后可切换或删除模型")); return; }
        if (asrSettingsApplying) return;
        var cfg = ReadRemoteAsrForm();
        if (!cfg.HasValidEndpoint())
        {
            RemoteAsrStatus.Foreground = Theme.Warn;
            RemoteAsrStatus.Text = L.T("请输入有效的远程 ASR 接口地址");
            return;
        }
        var preset = RemoteAsrPresets.Find(cfg.Provider);
        var effectiveKey = EffectiveRemoteAsrKeyForForm();
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(effectiveKey))
        {
            RemoteAsrStatus.Foreground = Theme.Warn;
            RemoteAsrStatus.Text = L.T("请先填写远程 ASR 的 API Key");
            return;
        }

        asrSettingsApplying = true;
        RemoteAsrStatus.Foreground = Theme.Grey;
        RemoteAsrStatus.Text = L.T("正在保存并应用…");
        RenderModels();
        try
        {
            var keyToSave = RemoteAsrKeyBox.Password.Trim();
            var saveKey = remoteAsrKeyDirty && (keyToSave.Length > 0 || !preset.RequiresKey);
            var ok = await model.ApplyRemoteAsrSettings(useRemote: true, cfg, keyToSave, apiKeyTouched: saveKey);
            if (saveKey)
            {
                RemoteAsrKeyBox.Password = "";
                remoteAsrKeyDirty = false;
            }
            UpdateRemoteAsrFieldStates();
            if (ok)
            {
                RemoteAsrStatus.Foreground = Theme.OnAir;
                RemoteAsrStatus.Text = L.T("已启用远程 ASR");
                model.Say(L.F("已切换为远程 ASR：{0}", L.T(preset.NameKey)));
            }
        }
        finally
        {
            asrSettingsApplying = false;
            RenderModels();
        }
    }

    private void FillSonioxAsrForm()
    {
        var s = model.Settings;
        SonioxAsrModelBox.Text = s.SonioxAsrModel;
        SonioxAsrLangBox.Text = s.SonioxAsrLanguage;
        SonioxAsrContinuousOn.IsChecked = s.SonioxContinuousStream;
    }

    private void UpdateSonioxAsrKeyHint()
    {
        var hasKey = !string.IsNullOrWhiteSpace(AIKey.Read(SonioxRecognizer.KeyId));
        UiText.Set(SonioxAsrKeyHint, "Text", () => hasKey
            ? L.T("已保存加密密钥（留空保持不变）")
            : L.T("密钥仅加密保存在本机，不会写入设置、日志或导出文件。"));
    }

    private async void SonioxAsrSave_Click(object sender, RoutedEventArgs e)
    {
        if (model.IsListening || asrSettingsApplying) return;
        var typedKey = SonioxAsrKeyBox.Password.Trim();
        if (typedKey.Length == 0 && string.IsNullOrWhiteSpace(AIKey.Read(SonioxRecognizer.KeyId)))
        {
            SonioxAsrStatus.Foreground = Theme.Warn;
            UiText.Set(SonioxAsrStatus, "Text", () => L.T("请先填写 Soniox 的 API Key"));
            SonioxAsrKeyBox.Focus();
            return;
        }

        var asrModel = SonioxAsrModelBox.Text.Trim();
        var language = SonioxAsrLangBox.Text.Trim();
        var continuousStream = SonioxAsrContinuousOn.IsChecked == true;
        asrSettingsApplying = true;
        SonioxAsrStatus.Foreground = Theme.Grey;
        UiText.Set(SonioxAsrStatus, "Text", () => L.T("正在保存并应用…"));
        RenderModels();
        try
        {
            var ok = await model.ApplySonioxAsrSettings(true,
                asrModel.Length == 0 ? SonioxRecognizer.DefaultModel : asrModel,
                language.Length == 0 ? "auto" : language, continuousStream,
                apiKey: typedKey.Length == 0 ? null : typedKey);
            if (ok)
            {
                SonioxAsrKeyBox.Password = "";
                FillSonioxAsrForm();
            }
            UpdateSonioxAsrKeyHint();
            SonioxAsrStatus.Foreground = ok ? Theme.OnAir : Theme.Warn;
            UiText.Set(SonioxAsrStatus, "Text", () => ok
                ? L.T("已启用 Soniox 实时识别")
                : L.T("无法应用 Soniox 设置，请重试。"));
        }
        finally
        {
            asrSettingsApplying = false;
            RenderModels();
        }
    }

    private async Task SwitchModelAsync(AsrModel target)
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
        if (model.DeleteAsrModel(target))
        {
            RenderModels();
            model.Say(L.F("已删除 {0}", L.T(AsrModels.InfoOf(target).NameKey)));
        }
    }

    private async Task DownloadAndSwitchModelAsync(AsrModel target)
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
            lastPct = pct;
            downloadPercent = pct;
            RenderModels();
        });
        try
        {
            await model.Models.Download(target, progress, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                var ok = await model.SwitchAsrModel(target);
                if (ok) model.Say(L.F("已切换为 {0}", L.T(AsrModels.InfoOf(target).NameKey)));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            model.Say(L.F("切换模型失败：{0}", e.InnerException?.Message ?? e.Message));
        }
        finally
        {
            if (modelDownloadCts == cts) modelDownloadCts = null;
            downloadingModel = null;
            RenderModels();
        }
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => Native.Open(Paths.Roaming);

    private void OpenLog_Click(object sender, RoutedEventArgs e) => Native.Open(Paths.DebugLog);

    private void Glossary_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).OpenGlossary();

    // MARK: Cloud sync (WebDAV / S3 / OSS / COS / R2)

    private void InitSyncUi()
    {
        var cfg = model.Settings.Sync;
        FillSyncPresets();
        SyncEnabledOn.IsChecked = cfg.Enabled;
        SyncAutoOn.IsChecked = cfg.AutoSync;
        SyncUrlBox.Text = string.IsNullOrWhiteSpace(cfg.ServerUrl) ? SyncPresets.Find(cfg.Preset).DefaultEndpoint : cfg.ServerUrl;
        SyncBucketBox.Text = cfg.Bucket;
        SyncRegionBox.Text = cfg.Region;
        SyncPathStyleOn.IsChecked = cfg.PathStyle;
        SyncFolderBox.Text = cfg.NormalizedFolder();
        SyncUserBox.Text = cfg.Username;
        SyncEncryptOn.IsChecked = cfg.EncryptEnabled;
        SyncEncryptPanel.Visibility = cfg.EncryptEnabled ? Visibility.Visible : Visibility.Collapsed;
        RenderSyncFieldsForPreset();
        RenderSyncStatus();
    }

    private void FillSyncPresets() => Fill(SyncPresetBox,
        SyncPresets.All.Select(p => (p.Id, L.T(p.NameKey))).ToArray(),
        string.IsNullOrWhiteSpace(model.Settings.Sync.Preset) ? SyncPresets.NutstoreId : model.Settings.Sync.Preset);

    private void RenderSyncFieldsForPreset()
    {
        var preset = SyncPresets.Find(TagOf(SyncPresetBox));
        var isS3 = preset.Kind == SyncBackendKind.S3;

        SyncS3Fields.Visibility = isS3 ? Visibility.Visible : Visibility.Collapsed;
        SyncPathStyleOn.Visibility = isS3 ? Visibility.Visible : Visibility.Collapsed;

        UiText.Set(SyncUrlLabel, "Text", () => isS3 ? L.T("Endpoint 地址") : L.T("服务器地址"));
        UiText.Set(SyncFolderLabel, "Text", () => isS3 ? L.T("同步前缀") : L.T("同步目录"));
        UiText.Set(SyncUserLabel, "Text", () => preset.Id switch
        {
            SyncPresets.TencentCosId => "SecretId",
            _ when isS3 => "Access Key ID",
            _ => L.T("账号"),
        });
        UiText.Set(SyncPassLabel, "Text", () => preset.Id switch
        {
            SyncPresets.TencentCosId => "SecretKey",
            _ when isS3 => "Secret Access Key",
            _ => L.T("应用密码"),
        });

        if (isS3)
        {
            UiText.Set(SyncS3Hint, "Text", () => preset.Id switch
            {
                SyncPresets.AliyunOssId => L.T("阿里云示例：Endpoint 填 https://oss-cn-hangzhou.aliyuncs.com，Region 留空可自动识别（如 cn-hangzhou）。"),
                SyncPresets.TencentCosId => L.T("腾讯云示例：Endpoint 填 https://cos.ap-shanghai.myqcloud.com，Bucket 需带 -APPID（如 huiyi-1250000000），Region 留空自动识别。"),
                SyncPresets.CloudflareR2Id => L.T("Cloudflare R2 示例：Endpoint 填 https://<AccountID>.r2.cloudflarestorage.com，Region 填 auto，保持开启 Path-Style。"),
                _ => L.T("支持 AWS S3、MinIO、RustFS、Backblaze B2 等兼容 S3 的对象存储；自建 MinIO 请开启下方 Path-Style。"),
            });
        }

        var hasPass = !string.IsNullOrEmpty(SyncSecrets.ReadPassword());
        UiText.Set(SyncPassHint, "Text", () => hasPass
            ? L.T("密钥/密码已加密保存，留空则保持不变")
            : isS3
                ? L.T("建议使用仅拥有当前存储桶读写权限的子账号密钥（RAM / CAM / R2 API Token）")
                : preset.Id == SyncPresets.NutstoreId
                    ? L.T("坚果云请填写「第三方应用管理」生成的专用应用密码")
                    : L.T("填写对应 WebDAV 服务的密码或访问令牌"));

        var hasPhrase = !string.IsNullOrEmpty(SyncSecrets.ReadPassphrase());
        UiText.Set(SyncPassphraseHint, "Text", () => hasPhrase
            ? L.T("加密口令已加密保存，留空则保持不变。多台设备必须填写完全相同的口令。")
            : L.T("所有设备必须填写完全相同的口令；忘记口令将无法解密云端历史数据。"));

        SyncHelpLink.Visibility = !string.IsNullOrEmpty(preset.HelpUrl) ? Visibility.Visible : Visibility.Collapsed;
        UiText.Set(SyncHelpLink, "Content", () => preset.Id == SyncPresets.NutstoreId
            ? L.T("去坚果云获取应用密码 ↗")
            : L.T("打开控制台 ↗"));
    }

    private void RenderSyncStatus()
    {
        var cfg = model.Settings.Sync;
        var st = model.Sync.Status;
        UiText.Set(SyncStateText, "Text", () => SyncText.FormatStatus(cfg, st));
        SyncStateText.Foreground = st.State switch
        {
            SyncState.Succeeded => Theme.OnAir,
            SyncState.Failed => Theme.Warn,
            _ => Theme.Grey,
        };
        SyncNowBtn.IsEnabled = cfg.Enabled && st.State != SyncState.Syncing;
    }

    private void ShowSyncFeedback(string message, Brush brush)
    {
        SyncFeedbackText.Text = message;
        SyncFeedbackText.Foreground = brush;
        SyncFeedbackText.Visibility = Visibility.Visible;
    }

    private void SyncPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        var preset = SyncPresets.Find(TagOf(SyncPresetBox));
        SyncUrlBox.Text = preset.DefaultEndpoint;
        SyncRegionBox.Text = preset.DefaultRegion;
        SyncPathStyleOn.IsChecked = preset.DefaultPathStyle;
        RenderSyncFieldsForPreset();
    }

    private void SyncEncrypt_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        SyncEncryptPanel.Visibility = SyncEncryptOn.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RenderSyncFieldsForPreset();
    }

    private void SyncAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        model.Settings.Sync.AutoSync = SyncAutoOn.IsChecked == true;
        model.SaveSettings();
    }

    private void SyncToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (loading) return;
        var wantOn = SyncEnabledOn.IsChecked == true;
        if (!wantOn)
        {
            model.Settings.Sync.Enabled = false;
            model.SaveSettings();
            RenderSyncStatus();
            return;
        }

        var draft = ReadSyncDraft();
        var pwd = string.IsNullOrWhiteSpace(SyncPassBox.Password) ? SyncSecrets.ReadPassword() : SyncPassBox.Password.Trim();
        var phrase = string.IsNullOrWhiteSpace(SyncPassphraseBox.Password) ? SyncSecrets.ReadPassphrase() : SyncPassphraseBox.Password.Trim();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            var was = loading;
            loading = true;
            SyncEnabledOn.IsChecked = false;
            loading = was;
            ShowSyncFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), Theme.Warn);
            if (check.Error == SyncValidationError.MissingBucket) SyncBucketBox.Focus();
            else if (check.Error == SyncValidationError.MissingUsername) SyncUserBox.Focus();
            else if (check.Error == SyncValidationError.MissingPassword) SyncPassBox.Focus();
            else if (check.Error == SyncValidationError.MissingPassphrase) SyncPassphraseBox.Focus();
            else SyncUrlBox.Focus();
            return;
        }

        ApplySyncDraft(draft, pwd!, phrase, enable: true);
        ShowSyncFeedback(L.T("已开启云同步，正在同步…"), Theme.OnAir);
        _ = RunSyncAndRefreshAsync();
    }

    private SyncSettings ReadSyncDraft() => new()
    {
        Enabled = SyncEnabledOn.IsChecked == true,
        Preset = TagOf(SyncPresetBox) is { Length: > 0 } p ? p : SyncPresets.NutstoreId,
        ServerUrl = SyncUrlBox.Text.Trim(),
        Bucket = SyncBucketBox.Text.Trim(),
        Region = SyncRegionBox.Text.Trim(),
        PathStyle = SyncPathStyleOn.IsChecked == true,
        RemoteFolder = SyncFolderBox.Text.Trim(),
        Username = SyncUserBox.Text.Trim(),
        AutoSync = SyncAutoOn.IsChecked == true,
        EncryptEnabled = SyncEncryptOn.IsChecked == true,
        DeviceId = model.Settings.Sync.EnsureDeviceId(),
    };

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
        if (cfg.EncryptEnabled && !string.IsNullOrWhiteSpace(passphrase))
            SyncSecrets.SavePassphrase(passphrase);
        else if (!cfg.EncryptEnabled)
            SyncSecrets.RemovePassphrase();
        SyncPassBox.Clear();
        SyncPassphraseBox.Clear();
        SyncUrlBox.Text = cfg.ServerUrl;
        SyncFolderBox.Text = cfg.RemoteFolder;
        model.SaveSettings();
        RenderSyncFieldsForPreset();
        RenderSyncStatus();
    }

    private async void SyncSave_Click(object sender, RoutedEventArgs e)
    {
        var draft = ReadSyncDraft();
        var pwd = string.IsNullOrWhiteSpace(SyncPassBox.Password) ? SyncSecrets.ReadPassword() : SyncPassBox.Password.Trim();
        var phrase = string.IsNullOrWhiteSpace(SyncPassphraseBox.Password) ? SyncSecrets.ReadPassphrase() : SyncPassphraseBox.Password.Trim();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            ShowSyncFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), Theme.Warn);
            return;
        }

        SyncSaveBtn.IsEnabled = false;
        SyncNowBtn.IsEnabled = false;
        ShowSyncFeedback(L.T("正在测试连接…"), Theme.Grey);
        try
        {
            var test = await model.Sync.TestConnectionAsync(draft, pwd, phrase);
            if (!test.Ok)
            {
                ShowSyncFeedback(SyncText.FailureMessage(test.Failure, draft.BackendKind), Theme.Warn);
                return;
            }

            ApplySyncDraft(draft, pwd!, phrase, enable: true);
            var was = loading;
            loading = true;
            SyncEnabledOn.IsChecked = true;
            loading = was;
            ShowSyncFeedback(L.T("连接成功，已开启云同步，正在首次同步…"), Theme.OnAir);
            await RunSyncAndRefreshAsync();
        }
        finally
        {
            SyncSaveBtn.IsEnabled = true;
            RenderSyncStatus();
        }
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e) => await RunSyncAndRefreshAsync();

    private void SyncPair_Click(object sender, RoutedEventArgs e)
    {
        var win = new PairingWindow(model) { Owner = this };
        win.ShowDialog();
    }

    private async Task RunSyncAndRefreshAsync()
    {
        SyncNowBtn.IsEnabled = false;
        RenderSyncStatus();
        var result = await model.Sync.SyncNowAsync();
        RenderSyncStatus();
        if (result.Ok)
            ShowSyncFeedback(SyncText.FormatStatus(model.Settings.Sync, model.Sync.Status), Theme.OnAir);
        else
            ShowSyncFeedback(SyncText.FailureMessage(result.Failure, model.Settings.Sync.BackendKind), Theme.Warn);
    }

    private void SyncClear_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(this, L.T("清除云同步配置？"), L.T("仅清除本机保存的同步账号与密码，不会删除本地或云端已有的会议记录。"), L.T("清除"), danger: true))
            return;
        SyncSecrets.RemovePassword();
        SyncSecrets.RemovePassphrase();
        var cfg = model.Settings.Sync;
        cfg.Enabled = false;
        cfg.Username = "";
        cfg.Bucket = "";
        cfg.EncryptEnabled = false;
        model.SaveSettings();

        var was = loading;
        loading = true;
        SyncEnabledOn.IsChecked = false;
        SyncUserBox.Text = "";
        SyncBucketBox.Text = "";
        SyncPassBox.Clear();
        SyncPassphraseBox.Clear();
        SyncEncryptOn.IsChecked = false;
        SyncEncryptPanel.Visibility = Visibility.Collapsed;
        loading = was;
        SyncFeedbackText.Visibility = Visibility.Collapsed;
        RenderSyncFieldsForPreset();
        RenderSyncStatus();
    }

    private void SyncHelp_Click(object sender, RoutedEventArgs e)
    {
        var url = SyncPresets.Find(TagOf(SyncPresetBox)).HelpUrl;
        if (!string.IsNullOrEmpty(url)) Native.Open(url);
    }
}
