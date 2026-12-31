using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using HuiYi.App.Core;
using HuiYi.App.Platform;
using HuiYi.Localization;
using HuiYi.Speech;
using HuiYi.Sync;
using Fragment = AndroidX.Fragment.App.Fragment;

namespace HuiYi.App.UI;

/// Settings tab: AI providers, templates, glossary entry, languages/translators, meeting behavior, and system tools.
[Register("io.github.lingyichen.huiyi.UI.SettingsFragment")]
public sealed class SettingsFragment : Fragment
{
    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorFaint => AppColors.Faint();
    private static int ColorGround => AppColors.Ground();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorOnAirSoft => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorWarnSoft => AppColors.WarnSoft();
    private static int ColorDanger => AppColors.Danger();
    private static int ColorDangerSoft => AppColors.DangerSoft();

    private static readonly int[] SilenceMinuteChoices = [5, 10, 15, 30];

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private View? rowAi;
    private View? rowTemplates;
    private View? rowGlossary;
    private View? rowSync;
    private View? rowTheme;
    private View? rowUiLang;
    private View? rowTargetLang;
    private View? rowNotesLang;
    private View? rowTranslator;
    private View? rowSilenceEnd;
    private View? rowSpeakerDisplay;
    private View? rowSpeakerKeywords;
    private View? rowVoiceLibrary;
    private View? rowSilenceMinutes;
    private View? rowModels;
    private View? rowBattery;
    private View? rowExportLog;
    private View? rowUpdate;
    private View? rowGitHub;

    private TextView? shortcutsHeader;
    private TextView? aiTitle;
    private TextView? aiSub;
    private TextView? aiBadge;
    private TextView? templatesTitle;
    private TextView? templatesSub;
    private TextView? glossaryTitle;
    private TextView? glossarySub;
    private TextView? syncTitle;
    private TextView? syncSub;
    private TextView? syncBadge;

    private TextView? langHeader;
    private TextView? themeTitle;
    private TextView? themeSub;
    private TextView? themeValue;
    private TextView? uiLangTitle;
    private TextView? uiLangSub;
    private TextView? uiLangValue;
    private TextView? targetLangTitle;
    private TextView? targetLangSub;
    private TextView? targetLangValue;
    private TextView? notesLangTitle;
    private TextView? notesLangValue;
    private TextView? translatorTitle;
    private TextView? translatorSub;
    private TextView? translatorValue;
    private TextView? floatingSubTitle;
    private TextView? floatingSubSub;
    private MaterialSwitch? floatingSubSwitch;
    private View? rowFloatingOpacity;
    private TextView? floatingOpacityTitle;
    private TextView? floatingOpacitySub;
    private TextView? floatingOpacityValue;
    private View? rowLiveReadingScale;
    private TextView? liveReadingScaleTitle;
    private TextView? liveReadingScaleSub;
    private TextView? liveReadingScaleValue;
    private View? rowReadingScale;
    private TextView? readingScaleTitle;
    private TextView? readingScaleSub;
    private TextView? readingScaleValue;

    private TextView? meetingHeader;
    private TextView? liveNotesTitle;
    private TextView? liveNotesSub;
    private MaterialSwitch? liveNotesSwitch;
    private TextView? cleanupTitle;
    private TextView? cleanupSub;
    private MaterialSwitch? cleanupSwitch;
    private TextView? speakerVoicesTitle;
    private TextView? speakerVoicesSub;
    private MaterialSwitch? speakerVoicesSwitch;
    private TextView? redoSpeakersTitle;
    private TextView? redoSpeakersSub;
    private MaterialSwitch? redoSpeakersSwitch;
    private TextView? keepAudioTitle;
    private TextView? keepAudioSub;
    private MaterialSwitch? keepAudioSwitch;
    private TextView? keepScreenOnTitle;
    private TextView? keepScreenOnSub;
    private MaterialSwitch? keepScreenOnSwitch;
    private TextView? speakerDisplayTitle;
    private TextView? speakerDisplaySub;
    private TextView? speakerDisplayValue;
    private TextView? speakerKeywordsTitle;
    private TextView? speakerKeywordsSub;
    private TextView? speakerKeywordsValue;
    private TextView? voiceLibraryTitle;
    private TextView? voiceLibrarySub;
    private TextView? voiceLibraryValue;
    private TextView? silenceEndTitle;
    private TextView? silenceEndValue;
    private TextView? silenceMinutesTitle;
    private TextView? silenceMinutesValue;

    private TextView? systemHeader;
    private TextView? modelsTitle;
    private TextView? modelsSub;
    private TextView? modelsBadge;
    private TextView? mirrorTitle;
    private TextView? mirrorSub;
    private MaterialSwitch? mirrorSwitch;
    private TextView? batteryTitle;
    private TextView? batterySub;
    private TextView? batteryBadge;
    private TextView? exportLogTitle;
    private TextView? exportLogSub;
    private TextView? updateTitle;
    private TextView? updateSub;
    private TextView? updateBadge;
    private TextView? githubTitle;
    private TextView? githubSub;

    private AndroidX.AppCompat.App.AlertDialog? activeDialog;
    private bool isStarted;
    private bool suppressEvents;

    public override View? OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState) =>
        inflater.Inflate(Resource.Layout.fragment_settings, container, false);

    public override void OnViewCreated(View view, Bundle? savedInstanceState)
    {
        base.OnViewCreated(view, savedInstanceState);
        BindViews(view);
        WireEvents();
    }

    public override void OnStart()
    {
        base.OnStart();
        isStarted = true;
        SubscribeEvents(true);
        RefreshAll();
    }

    public override void OnResume()
    {
        base.OnResume();
        if (isStarted) RefreshAll();
    }

    public override void OnStop()
    {
        isStarted = false;
        SubscribeEvents(false);
        base.OnStop();
    }

    public override void OnDestroyView()
    {
        SubscribeEvents(false);
        activeDialog?.Dismiss();
        activeDialog = null;

        rowAi = null;
        rowTemplates = null;
        rowGlossary = null;
        rowSync = null;
        rowTheme = null;
        rowUiLang = null;
        rowTargetLang = null;
        rowNotesLang = null;
        rowTranslator = null;
        rowSilenceEnd = null;
        rowSpeakerDisplay = null;
        rowSpeakerKeywords = null;
        rowVoiceLibrary = null;
        rowSilenceMinutes = null;
        rowModels = null;
        rowBattery = null;
        rowExportLog = null;
        rowUpdate = null;
        rowGitHub = null;

        shortcutsHeader = null;
        aiTitle = null;
        aiSub = null;
        aiBadge = null;
        templatesTitle = null;
        templatesSub = null;
        glossaryTitle = null;
        glossarySub = null;
        syncTitle = null;
        syncSub = null;
        syncBadge = null;

        langHeader = null;
        uiLangTitle = null;
        uiLangSub = null;
        uiLangValue = null;
        targetLangTitle = null;
        targetLangSub = null;
        targetLangValue = null;
        notesLangTitle = null;
        notesLangValue = null;
        translatorTitle = null;
        translatorSub = null;
        translatorValue = null;
        floatingSubTitle = null;
        floatingSubSub = null;
        floatingSubSwitch = null;
        rowFloatingOpacity = null;
        floatingOpacityTitle = null;
        floatingOpacitySub = null;
        floatingOpacityValue = null;
        rowLiveReadingScale = null;
        liveReadingScaleTitle = null;
        liveReadingScaleSub = null;
        liveReadingScaleValue = null;
        rowReadingScale = null;
        readingScaleTitle = null;
        readingScaleSub = null;
        readingScaleValue = null;

        meetingHeader = null;
        liveNotesTitle = null;
        liveNotesSub = null;
        liveNotesSwitch = null;
        cleanupTitle = null;
        cleanupSub = null;
        cleanupSwitch = null;
        speakerVoicesTitle = null;
        speakerVoicesSub = null;
        speakerVoicesSwitch = null;
        redoSpeakersTitle = null;
        redoSpeakersSub = null;
        redoSpeakersSwitch = null;
        keepAudioTitle = null;
        keepAudioSub = null;
        keepAudioSwitch = null;
        keepScreenOnTitle = null;
        keepScreenOnSub = null;
        keepScreenOnSwitch = null;
        speakerDisplayTitle = null;
        speakerDisplaySub = null;
        speakerDisplayValue = null;
        speakerKeywordsTitle = null;
        speakerKeywordsSub = null;
        speakerKeywordsValue = null;
        voiceLibraryTitle = null;
        voiceLibrarySub = null;
        voiceLibraryValue = null;
        silenceEndTitle = null;
        silenceEndValue = null;
        silenceMinutesTitle = null;
        silenceMinutesValue = null;

        systemHeader = null;
        modelsTitle = null;
        modelsSub = null;
        modelsBadge = null;
        mirrorTitle = null;
        mirrorSub = null;
        mirrorSwitch = null;
        batteryTitle = null;
        batterySub = null;
        batteryBadge = null;
        exportLogTitle = null;
        exportLogSub = null;
        updateTitle = null;
        updateSub = null;
        updateBadge = null;
        githubTitle = null;
        githubSub = null;

        base.OnDestroyView();
    }

    public void RefreshLocalization()
    {
        if (IsAlive()) RefreshAll();
    }

    private void BindViews(View root)
    {
        rowAi = root.FindViewById<View>(Resource.Id.settingsRowAi);
        rowTemplates = root.FindViewById<View>(Resource.Id.settingsRowTemplates);
        rowGlossary = root.FindViewById<View>(Resource.Id.settingsRowGlossary);
        rowSync = root.FindViewById<View>(Resource.Id.settingsRowSync);
        rowTheme = root.FindViewById<View>(Resource.Id.settingsRowTheme);
        rowUiLang = root.FindViewById<View>(Resource.Id.settingsRowUiLang);
        rowTargetLang = root.FindViewById<View>(Resource.Id.settingsRowTargetLang);
        rowNotesLang = root.FindViewById<View>(Resource.Id.settingsRowNotesLang);
        rowTranslator = root.FindViewById<View>(Resource.Id.settingsRowTranslator);
        rowSilenceEnd = root.FindViewById<View>(Resource.Id.settingsRowSilenceEnd);
        rowSpeakerDisplay = root.FindViewById<View>(Resource.Id.settingsRowSpeakerDisplay);
        rowSpeakerKeywords = root.FindViewById<View>(Resource.Id.settingsRowSpeakerKeywords);
        rowVoiceLibrary = root.FindViewById<View>(Resource.Id.settingsRowVoiceLibrary);
        rowSilenceMinutes = root.FindViewById<View>(Resource.Id.settingsRowSilenceMinutes);
        rowModels = root.FindViewById<View>(Resource.Id.settingsRowModels);
        rowBattery = root.FindViewById<View>(Resource.Id.settingsRowBattery);
        rowExportLog = root.FindViewById<View>(Resource.Id.settingsRowExportLog);
        rowUpdate = root.FindViewById<View>(Resource.Id.settingsRowUpdate);
        rowGitHub = root.FindViewById<View>(Resource.Id.settingsRowGitHub);

        shortcutsHeader = root.FindViewById<TextView>(Resource.Id.settingsShortcutsHeader);
        aiTitle = root.FindViewById<TextView>(Resource.Id.settingsAiTitle);
        aiSub = root.FindViewById<TextView>(Resource.Id.settingsAiSub);
        aiBadge = root.FindViewById<TextView>(Resource.Id.settingsAiBadge);
        templatesTitle = root.FindViewById<TextView>(Resource.Id.settingsTemplatesTitle);
        templatesSub = root.FindViewById<TextView>(Resource.Id.settingsTemplatesSub);
        glossaryTitle = root.FindViewById<TextView>(Resource.Id.settingsGlossaryTitle);
        glossarySub = root.FindViewById<TextView>(Resource.Id.settingsGlossarySub);
        syncTitle = root.FindViewById<TextView>(Resource.Id.settingsSyncTitle);
        syncSub = root.FindViewById<TextView>(Resource.Id.settingsSyncSub);
        syncBadge = root.FindViewById<TextView>(Resource.Id.settingsSyncBadge);

        langHeader = root.FindViewById<TextView>(Resource.Id.settingsLangHeader);
        themeTitle = root.FindViewById<TextView>(Resource.Id.settingsThemeTitle);
        themeSub = root.FindViewById<TextView>(Resource.Id.settingsThemeSub);
        themeValue = root.FindViewById<TextView>(Resource.Id.settingsThemeValue);
        uiLangTitle = root.FindViewById<TextView>(Resource.Id.settingsUiLangTitle);
        uiLangSub = root.FindViewById<TextView>(Resource.Id.settingsUiLangSub);
        uiLangValue = root.FindViewById<TextView>(Resource.Id.settingsUiLangValue);
        targetLangTitle = root.FindViewById<TextView>(Resource.Id.settingsTargetLangTitle);
        targetLangSub = root.FindViewById<TextView>(Resource.Id.settingsTargetLangSub);
        targetLangValue = root.FindViewById<TextView>(Resource.Id.settingsTargetLangValue);
        notesLangTitle = root.FindViewById<TextView>(Resource.Id.settingsNotesLangTitle);
        notesLangValue = root.FindViewById<TextView>(Resource.Id.settingsNotesLangValue);
        translatorTitle = root.FindViewById<TextView>(Resource.Id.settingsTranslatorTitle);
        translatorSub = root.FindViewById<TextView>(Resource.Id.settingsTranslatorSub);
        translatorValue = root.FindViewById<TextView>(Resource.Id.settingsTranslatorValue);
        floatingSubTitle = root.FindViewById<TextView>(Resource.Id.settingsFloatingSubTitle);
        floatingSubSub = root.FindViewById<TextView>(Resource.Id.settingsFloatingSubSub);
        floatingSubSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsFloatingSubSwitch);
        rowFloatingOpacity = root.FindViewById<View>(Resource.Id.rowFloatingOpacity);
        floatingOpacityTitle = root.FindViewById<TextView>(Resource.Id.settingsFloatingOpacityTitle);
        floatingOpacitySub = root.FindViewById<TextView>(Resource.Id.settingsFloatingOpacitySub);
        floatingOpacityValue = root.FindViewById<TextView>(Resource.Id.settingsFloatingOpacityValue);
        rowLiveReadingScale = root.FindViewById<View>(Resource.Id.settingsRowLiveReadingScale);
        liveReadingScaleTitle = root.FindViewById<TextView>(Resource.Id.settingsLiveReadingScaleTitle);
        liveReadingScaleSub = root.FindViewById<TextView>(Resource.Id.settingsLiveReadingScaleSub);
        liveReadingScaleValue = root.FindViewById<TextView>(Resource.Id.settingsLiveReadingScaleValue);
        rowReadingScale = root.FindViewById<View>(Resource.Id.settingsRowReadingScale);
        readingScaleTitle = root.FindViewById<TextView>(Resource.Id.settingsReadingScaleTitle);
        readingScaleSub = root.FindViewById<TextView>(Resource.Id.settingsReadingScaleSub);
        readingScaleValue = root.FindViewById<TextView>(Resource.Id.settingsReadingScaleValue);

        meetingHeader = root.FindViewById<TextView>(Resource.Id.settingsMeetingHeader);
        liveNotesTitle = root.FindViewById<TextView>(Resource.Id.settingsLiveNotesTitle);
        liveNotesSub = root.FindViewById<TextView>(Resource.Id.settingsLiveNotesSub);
        liveNotesSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsLiveNotesSwitch);
        cleanupTitle = root.FindViewById<TextView>(Resource.Id.settingsCleanupTitle);
        cleanupSub = root.FindViewById<TextView>(Resource.Id.settingsCleanupSub);
        cleanupSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsCleanupSwitch);
        speakerVoicesTitle = root.FindViewById<TextView>(Resource.Id.settingsSpeakerVoicesTitle);
        speakerVoicesSub = root.FindViewById<TextView>(Resource.Id.settingsSpeakerVoicesSub);
        speakerVoicesSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsSpeakerVoicesSwitch);
        redoSpeakersTitle = root.FindViewById<TextView>(Resource.Id.settingsRedoSpeakersTitle);
        redoSpeakersSub = root.FindViewById<TextView>(Resource.Id.settingsRedoSpeakersSub);
        redoSpeakersSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsRedoSpeakersSwitch);
        keepAudioTitle = root.FindViewById<TextView>(Resource.Id.settingsKeepAudioTitle);
        keepAudioSub = root.FindViewById<TextView>(Resource.Id.settingsKeepAudioSub);
        keepAudioSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsKeepAudioSwitch);
        keepScreenOnTitle = root.FindViewById<TextView>(Resource.Id.settingsKeepScreenOnTitle);
        keepScreenOnSub = root.FindViewById<TextView>(Resource.Id.settingsKeepScreenOnSub);
        keepScreenOnSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsKeepScreenOnSwitch);
        speakerDisplayTitle = root.FindViewById<TextView>(Resource.Id.settingsSpeakerDisplayTitle);
        speakerDisplaySub = root.FindViewById<TextView>(Resource.Id.settingsSpeakerDisplaySub);
        speakerDisplayValue = root.FindViewById<TextView>(Resource.Id.settingsSpeakerDisplayValue);
        speakerKeywordsTitle = root.FindViewById<TextView>(Resource.Id.settingsSpeakerKeywordsTitle);
        speakerKeywordsSub = root.FindViewById<TextView>(Resource.Id.settingsSpeakerKeywordsSub);
        speakerKeywordsValue = root.FindViewById<TextView>(Resource.Id.settingsSpeakerKeywordsValue);
        voiceLibraryTitle = root.FindViewById<TextView>(Resource.Id.settingsVoiceLibraryTitle);
        voiceLibrarySub = root.FindViewById<TextView>(Resource.Id.settingsVoiceLibrarySub);
        voiceLibraryValue = root.FindViewById<TextView>(Resource.Id.settingsVoiceLibraryValue);
        silenceEndTitle = root.FindViewById<TextView>(Resource.Id.settingsSilenceEndTitle);
        silenceEndValue = root.FindViewById<TextView>(Resource.Id.settingsSilenceEndValue);
        silenceMinutesTitle = root.FindViewById<TextView>(Resource.Id.settingsSilenceMinutesTitle);
        silenceMinutesValue = root.FindViewById<TextView>(Resource.Id.settingsSilenceMinutesValue);

        systemHeader = root.FindViewById<TextView>(Resource.Id.settingsSystemHeader);
        modelsTitle = root.FindViewById<TextView>(Resource.Id.settingsModelsTitle);
        modelsSub = root.FindViewById<TextView>(Resource.Id.settingsModelsSub);
        modelsBadge = root.FindViewById<TextView>(Resource.Id.settingsModelsBadge);
        mirrorTitle = root.FindViewById<TextView>(Resource.Id.settingsMirrorTitle);
        mirrorSub = root.FindViewById<TextView>(Resource.Id.settingsMirrorSub);
        mirrorSwitch = root.FindViewById<MaterialSwitch>(Resource.Id.settingsMirrorSwitch);
        batteryTitle = root.FindViewById<TextView>(Resource.Id.settingsBatteryTitle);
        batterySub = root.FindViewById<TextView>(Resource.Id.settingsBatterySub);
        batteryBadge = root.FindViewById<TextView>(Resource.Id.settingsBatteryBadge);
        exportLogTitle = root.FindViewById<TextView>(Resource.Id.settingsExportLogTitle);
        exportLogSub = root.FindViewById<TextView>(Resource.Id.settingsExportLogSub);
        updateTitle = root.FindViewById<TextView>(Resource.Id.settingsUpdateTitle);
        updateSub = root.FindViewById<TextView>(Resource.Id.settingsUpdateSub);
        updateBadge = root.FindViewById<TextView>(Resource.Id.settingsUpdateBadge);
        githubTitle = root.FindViewById<TextView>(Resource.Id.settingsGitHubTitle);
        githubSub = root.FindViewById<TextView>(Resource.Id.settingsGitHubSub);
    }

    private void WireEvents()
    {
        if (rowAi != null)
            rowAi.Click += (_, _) => { if (IsAlive()) StartActivity(AiProvidersActivity.CreateIntent(RequireContext())); };

        if (rowTemplates != null)
            rowTemplates.Click += (_, _) => { if (IsAlive()) StartActivity(TemplatesActivity.CreateIntent(RequireContext())); };

        if (rowGlossary != null)
            rowGlossary.Click += (_, _) => OnGlossaryClicked();

        if (rowSync != null)
            rowSync.Click += (_, _) => { if (IsAlive()) StartActivity(CloudSyncActivity.CreateIntent(RequireContext())); };

        if (rowTheme != null) rowTheme.Click += (_, _) => ShowThemePicker();
        if (rowUiLang != null) rowUiLang.Click += (_, _) => ShowUiLanguagePicker();
        if (rowTargetLang != null) rowTargetLang.Click += (_, _) => ShowTargetLanguagePicker();
        if (rowNotesLang != null) rowNotesLang.Click += (_, _) => ShowNotesLanguagePicker();
        if (rowTranslator != null) rowTranslator.Click += (_, _) => ShowTranslatorPicker();

        if (liveNotesSwitch != null)
        {
            liveNotesSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.LiveNotes = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (cleanupSwitch != null)
        {
            cleanupSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.CleanupWithNotes = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (speakerVoicesSwitch != null)
        {
            speakerVoicesSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.SpeakerVoices = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (redoSpeakersSwitch != null)
        {
            redoSpeakersSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.RedoSpeakers = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (keepAudioSwitch != null)
        {
            keepAudioSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.KeepAudio = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (keepScreenOnSwitch != null)
        {
            keepScreenOnSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.KeepScreenOn = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (floatingSubSwitch != null)
        {
            floatingSubSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                if (args.IsChecked && !FloatingSubtitleOverlay.HasOverlayPermission(RequireContext()))
                {
                    suppressEvents = true;
                    floatingSubSwitch.Checked = false;
                    suppressEvents = false;
                    PromptOverlayPermission();
                    return;
                }
                Model.Settings.AndroidFloatingSubtitles = args.IsChecked;
                Model.SaveSettings();
                if (args.IsChecked) FloatingSubtitleOverlay.ShowForSession();
                else FloatingSubtitleOverlay.Refresh();
            };
        }
        if (rowFloatingOpacity != null) rowFloatingOpacity.Click += (_, _) => ShowFloatingOpacityDialog();
        if (rowLiveReadingScale != null) rowLiveReadingScale.Click += (_, _) => ShowLiveReadingScaleDialog();
        if (rowReadingScale != null) rowReadingScale.Click += (_, _) => ShowReadingScaleDialog();

        if (rowSpeakerDisplay != null) rowSpeakerDisplay.Click += (_, _) => ShowSpeakerDisplayPicker();
        if (rowSpeakerKeywords != null) rowSpeakerKeywords.Click += (_, _) => ShowSpeakerKeywordsDialog();
        if (rowVoiceLibrary != null) rowVoiceLibrary.Click += (_, _) => ShowVoiceLibraryDialog();
        if (rowSilenceEnd != null) rowSilenceEnd.Click += (_, _) => ShowSilenceEndPicker();
        if (rowSilenceMinutes != null) rowSilenceMinutes.Click += (_, _) => ShowSilenceMinutesPicker();

        if (rowModels != null) rowModels.Click += (_, _) => OnModelsClicked();
        if (mirrorSwitch != null)
        {
            mirrorSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEvents) return;
                Model.Settings.ChinaMirror = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (rowBattery != null) rowBattery.Click += (_, _) => OnBatteryClicked();
        if (rowExportLog != null) rowExportLog.Click += (_, _) => OnExportLogClicked();
        if (rowUpdate != null) rowUpdate.Click += (_, _) => OnUpdateClicked();
        if (rowGitHub != null) rowGitHub.Click += (_, _) => OnGitHubClicked();
    }

    private void SubscribeEvents(bool subscribe)
    {
        if (subscribe)
        {
            L.Changed += OnLanguageChanged;
            Model.StateChanged += OnModelStateChanged;
            Model.ReadingScaleChanged += OnModelStateChanged;
            Model.Glossary.Changed += OnGlossaryChanged;
            Model.Voices.Changed += OnVoicesChanged;
            Model.Updates.Changed += OnUpdatesChanged;
        }
        else
        {
            L.Changed -= OnLanguageChanged;
            Model.StateChanged -= OnModelStateChanged;
            Model.ReadingScaleChanged -= OnModelStateChanged;
            Model.Glossary.Changed -= OnGlossaryChanged;
            Model.Voices.Changed -= OnVoicesChanged;
            Model.Updates.Changed -= OnUpdatesChanged;
        }
    }

    private void OnVoicesChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnLanguageChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnGlossaryChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnUpdatesChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private bool IsAlive() =>
        isStarted
        && IsAdded
        && View != null
        && Activity is { IsDestroyed: false, IsFinishing: false };

    private void RefreshAll()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var s = Model.Settings;

        // Card 1: Navigation Shortcuts
        if (shortcutsHeader != null) shortcutsHeader.Text = L.T("快捷入口");
        if (aiTitle != null) aiTitle.Text = L.T("AI 服务");
        if (aiSub != null)
        {
            aiSub.Text = Model.Ai.Current != null
                ? Model.Ai.Describe
                : L.T("未设置：添加一个 AI 服务后即可生成纪要");
        }
        if (aiBadge != null)
        {
            var (text, fg, bg) = FormatAiBadge(Model.Ai);
            ApplyBadge(aiBadge, text, fg, bg, dp);
        }

        if (templatesTitle != null) templatesTitle.Text = L.T("纪要模板中心");
        if (templatesSub != null)
        {
            var tpl = Model.TemplateFor(null);
            var tplName = tpl.BuiltIn ? L.T(tpl.Name) : tpl.Name;
            templatesSub.Text = L.F("当前默认：{0}", tplName);
        }

        if (glossaryTitle != null) glossaryTitle.Text = L.T("词库管理");
        if (glossarySub != null) glossarySub.Text = L.F("共 {0} 个词条", Model.Glossary.Terms.Count);

        if (syncTitle != null) syncTitle.Text = L.T("云同步");
        if (syncSub != null) syncSub.Text = SyncText.FormatStatus(s.Sync, Model.Sync.Status);
        if (syncBadge != null)
        {
            var (text, fg, bg) = FormatSyncBadge(s.Sync, Model.Sync.Status);
            ApplyBadge(syncBadge, text, fg, bg, dp);
        }

        // Card 2: 语言与字幕
        if (langHeader != null) langHeader.Text = L.T("语言与字幕");
        if (themeTitle != null) themeTitle.Text = L.T("界面主题");
        if (themeSub != null) themeSub.Text = L.T("切换界面主题后立即生效；实时面板和悬浮字幕保持深色悬浮风格。");
        if (themeValue != null) themeValue.Text = ThemeLabel(s.Theme);
        if (uiLangTitle != null) uiLangTitle.Text = L.T("界面语言");
        if (uiLangSub != null) uiLangSub.Text = L.T("切换后立即生效。字幕和纪要语言可分别设置。");
        if (uiLangValue != null) uiLangValue.Text = UiLanguageLabel(s.UiLanguage);

        if (targetLangTitle != null) targetLangTitle.Text = L.T("字幕目标语言");
        if (targetLangSub != null) targetLangSub.Text = L.T("自动：外语译成你的系统语言；对方说你的语言时，译成你的第二语言。");
        if (targetLangValue != null)
            targetLangValue.Text = s.Target == "auto" ? L.T("自动") : Languages.TargetName(s.Target);

        if (notesLangTitle != null) notesLangTitle.Text = L.T("纪要输出语言");
        if (notesLangValue != null)
            notesLangValue.Text = s.NotesLanguage == "auto" ? L.T("跟字幕一致") : Languages.TargetName(s.NotesLanguage);

        if (translatorTitle != null) translatorTitle.Text = L.T("翻译源");
        if (translatorSub != null)
        {
            var hint = L.T("自动切换免费源。选 AI 后，实时字幕、整句和同传回说都优先用该模型。");
            if (Model.TranslationSourceWasRemoved) hint += "\n" + L.T("所选 AI 服务已删除，翻译源已切换为自动。");
            translatorSub.Text = hint;
        }
        if (translatorValue != null) translatorValue.Text = MachineTranslatorLabel(s, s.MachineTranslator);
        if (floatingSubTitle != null) floatingSubTitle.Text = L.T("悬浮双语字幕条");
        if (floatingSubSub != null)
            floatingSubSub.Text = L.T("开会或看外语视频时，在屏幕顶层悬浮显示可拖动的双语字幕条（需授予悬浮窗权限）");
        if (floatingOpacityTitle != null) floatingOpacityTitle.Text = L.T("悬浮字幕不透明度");
        if (floatingOpacitySub != null)
            floatingOpacitySub.Text = L.T("调整悬浮字幕条的整体透明度，方便透视查看背后的视频或会议画面");
        if (floatingOpacityValue != null)
            floatingOpacityValue.Text = $"{Math.Round(AppSettings.ClampOpacity(s.OverlayOpacity) * 100):0}%";
        if (liveReadingScaleTitle != null) liveReadingScaleTitle.Text = L.T("实时面板文字大小");
        if (liveReadingScaleSub != null)
            liveReadingScaleSub.Text = L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。");
        if (liveReadingScaleValue != null)
            liveReadingScaleValue.Text = ReadingScaleDialog.FormatPercent(s.EffectiveLivePanelReadingScale());
        if (readingScaleTitle != null) readingScaleTitle.Text = L.T("会议记录文字大小");
        if (readingScaleSub != null)
            readingScaleSub.Text = L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。");
        if (readingScaleValue != null)
            readingScaleValue.Text = ReadingScaleDialog.FormatPercent(s.ReadingScale);

        // Card 3: 会议与纪要
        if (meetingHeader != null) meetingHeader.Text = L.T("会议与纪要");
        if (cleanupTitle != null) cleanupTitle.Text = L.T("生成纪要时一并生成整理稿");
        if (cleanupSub != null) cleanupSub.Text = L.T("整理稿接近逐字稿的长度，会额外消耗与逐字稿相当的 AI 用量。");
        if (liveNotesTitle != null) liveNotesTitle.Text = L.T("开会时实时整理纪要");
        if (liveNotesSub != null)
            liveNotesSub.Text = L.T("打开时，开会期间大约每 45 秒请 AI 更新一次纪要。关掉可以省下大部分 token：会议结束后整理一次，也可以随时点「生成纪要」。");
        if (speakerVoicesTitle != null) speakerVoicesTitle.Text = L.T("按声音区分不同发言人（发言人 1、发言人 2…）");
        if (speakerVoicesSub != null)
            speakerVoicesSub.Text = L.T("同一个声音说过两句后开始编号（之前的句子会一起补上）；太短的话（如“嗯”“好的”）不计入。");
        if (redoSpeakersTitle != null) redoSpeakersTitle.Text = L.T("会议结束后，用整场录音重新校对发言人");
        if (redoSpeakersSub != null)
            redoSpeakersSub.Text = L.T("开会时只能根据已经听到的声音判断，开头几分钟和抢话容易分错；会后会拿整场的声音重新核对一遍，并更新纪要。录音只临时存在本机，校对完立即删除。");
        if (keepAudioTitle != null) keepAudioTitle.Text = L.T("会后保留本机录音");
        if (keepAudioSub != null)
            keepAudioSub.Text = L.T("默认关闭；开启后仅保存在本机并按期自动清理，永不参与云同步。");
        if (keepScreenOnTitle != null) keepScreenOnTitle.Text = L.T("开会时保持屏幕常亮");
        if (keepScreenOnSub != null)
            keepScreenOnSub.Text = L.T("收听会议期间防止自动息屏或休眠，方便持续查看实时字幕和逐字稿；结束会议后恢复系统默认设置。");

        if (speakerDisplayTitle != null) speakerDisplayTitle.Text = L.T("发言人显示");
        if (speakerDisplaySub != null)
            speakerDisplaySub.Text = L.T("选择逐字稿、纪要和导出文件中发言人的显示方式；单场会议也可在详情页单独切换。");
        if (speakerDisplayValue != null) speakerDisplayValue.Text = SpeakerDisplayLabel(s.SpeakerDisplay);

        if (speakerKeywordsTitle != null) speakerKeywordsTitle.Text = L.T("姓名识别触发词");
        if (speakerKeywordsSub != null)
            speakerKeywordsSub.Text = L.T("对话中出现这些词时，会更快触发 AI 识别发言人姓名，并将其作为提取线索。");
        if (speakerKeywordsValue != null)
            speakerKeywordsValue.Text = L.F("{0} 个触发词", SpeakerNameGuess.EffectiveKeywords(s.SpeakerNameKeywords).Count);

        if (voiceLibraryTitle != null) voiceLibraryTitle.Text = L.T("声纹库管理");
        if (voiceLibrarySub != null)
            voiceLibrarySub.Text = L.T("仅存声纹特征向量，不保留录音；跨会议自动认出老面孔");
        if (voiceLibraryValue != null)
            voiceLibraryValue.Text = L.F("{0} 人", Model.Voices.Count);

        suppressEvents = true;
        if (liveNotesSwitch != null) liveNotesSwitch.Checked = s.LiveNotes;
        if (cleanupSwitch != null) cleanupSwitch.Checked = s.CleanupWithNotes;
        if (speakerVoicesSwitch != null) speakerVoicesSwitch.Checked = s.SpeakerVoices;
        if (redoSpeakersSwitch != null) redoSpeakersSwitch.Checked = s.RedoSpeakers;
        if (keepAudioSwitch != null) keepAudioSwitch.Checked = s.KeepAudio;
        if (keepScreenOnSwitch != null) keepScreenOnSwitch.Checked = s.KeepScreenOn;
        if (floatingSubSwitch != null) floatingSubSwitch.Checked = s.AndroidFloatingSubtitles && FloatingSubtitleOverlay.HasOverlayPermission(ctx);
        if (mirrorSwitch != null) mirrorSwitch.Checked = s.ChinaMirror;
        suppressEvents = false;

        if (silenceEndTitle != null) silenceEndTitle.Text = L.T("静音自动结束");
        if (silenceEndValue != null) silenceEndValue.Text = SilenceModeLabel(s.SilenceEnd);

        var silenceEnabled = s.SilenceEnd != MeetingEndWatch.Silence.Off;
        if (silenceMinutesTitle != null)
        {
            silenceMinutesTitle.Text = L.T("没人说话超过");
            silenceMinutesTitle.SetTextColor(new Color(silenceEnabled ? ColorInk : ColorFaint));
        }
        if (silenceMinutesValue != null)
        {
            silenceMinutesValue.Text = L.F("{0} 分钟", s.SilenceMinutes);
            silenceMinutesValue.SetTextColor(new Color(silenceEnabled ? ColorPrimary : ColorFaint));
        }
        if (rowSilenceMinutes != null)
        {
            rowSilenceMinutes.Enabled = silenceEnabled;
            rowSilenceMinutes.Alpha = silenceEnabled ? 1f : 0.55f;
        }

        // Card 4: 模型与系统
        if (systemHeader != null) systemHeader.Text = L.T("模型与系统");
        if (modelsTitle != null) modelsTitle.Text = L.T("语音识别模型");
        var activeAsr = Model.ActiveAsrModel;
        var activeInfo = AsrModels.InfoOf(activeAsr);
        var useRemoteAsr = Model.Settings.UseRemoteAsr;
        var useSonioxAsr = Model.Settings.UseSonioxAsr;
        var remotePreset = RemoteAsrPresets.Find(Model.Settings.RemoteAsr.Provider);
        var modelsReady = Model.ModelsReady;
        if (modelsSub != null)
        {
            modelsSub.Text = useSonioxAsr
                ? L.F("当前模型：Soniox · {0}", Model.Settings.SonioxAsrModel)
                : useRemoteAsr
                    ? L.F("当前模型：远程 · {0}", L.T(remotePreset.NameKey))
                    : modelsReady
                        ? L.F("当前模型：{0}", L.T(activeInfo.NameKey))
                        : L.T("选择本机语音识别模型");
        }
        if (modelsBadge != null)
        {
            ApplyBadge(
                modelsBadge,
                modelsReady
                    ? (useRemoteAsr || useSonioxAsr ? L.T("✓ 远程已就绪") : L.T("✓ 模型已就绪"))
                    : (useRemoteAsr || useSonioxAsr ? L.T("待配置") : L.T("尚未下载")),
                modelsReady ? ColorOnAir : ColorWarn,
                modelsReady ? ColorOnAirSoft : ColorWarnSoft,
                dp);
        }

        if (mirrorTitle != null) mirrorTitle.Text = L.T("中国加速通道");
        if (mirrorSub != null) mirrorSub.Text = L.T("优先通过国内镜像高速下载模型，失败时自动回退官方源");

        if (batteryTitle != null) batteryTitle.Text = L.T("后台运行与电池优化");
        var isIgnoringBattery = IsIgnoringBatteryOptimizations(ctx);
        if (batterySub != null)
        {
            batterySub.Text = isIgnoringBattery
                ? L.T("后台录音与息屏识别不易被系统中断")
                : L.T("允许后台运行并忽略电池优化，避免锁屏或国产系统中断录音");
        }
        if (batteryBadge != null)
        {
            ApplyBadge(
                batteryBadge,
                isIgnoringBattery ? L.T("已忽略电池优化") : L.T("去设置"),
                isIgnoringBattery ? ColorOnAir : ColorPrimary,
                isIgnoringBattery ? ColorOnAirSoft : ColorPrimarySoft,
                dp);
        }

        if (exportLogTitle != null) exportLogTitle.Text = L.T("导出调试日志");
        if (exportLogSub != null) exportLogSub.Text = L.T("分享脱敏运行日志（不含转写文本与密钥）");

        var updater = Model.Updates;
        if (updateTitle != null) updateTitle.Text = L.T("版本与更新");
        if (updateSub != null)
        {
            var status = updater.Status;
            updateSub.Text = string.IsNullOrWhiteSpace(status)
                ? $"v{updater.CurrentVersion}"
                : $"v{updater.CurrentVersion} · {status}";
        }
        if (updateBadge != null)
        {
            if (updater.Available is { } found)
            {
                ApplyBadge(updateBadge, $"v{found.Version}", ColorOnAir, ColorOnAirSoft, dp);
            }
            else if (updater.IsChecking)
            {
                ApplyBadge(updateBadge, L.T("正在检查更新…"), ColorPrimary, ColorPrimarySoft, dp);
            }
            else
            {
                ApplyBadge(updateBadge, L.T("检查更新"), ColorPrimary, ColorPrimarySoft, dp);
            }
        }

        if (githubTitle != null) githubTitle.Text = L.T("GitHub 开源仓库");
        if (githubSub != null) githubSub.Text = ReleaseCheck.RepoUrl.Replace("https://", "", StringComparison.OrdinalIgnoreCase);
    }

    // MARK: Actions & Pickers

    private void OnGlossaryClicked()
    {
        if (!IsAlive()) return;
        StartActivity(GlossaryActivity.CreateIntent(RequireContext()));
    }

    private static string ThemeLabel(AppTheme theme) => theme switch
    {
        AppTheme.Light => L.T("日间"),
        AppTheme.Dark => L.T("夜间"),
        _ => L.T("跟随系统"),
    };

    private void ShowThemePicker()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        AppTheme[] values = [AppTheme.System, AppTheme.Light, AppTheme.Dark];
        var labels = values.Select(ThemeLabel).ToArray();
        var checkedIndex = Array.IndexOf(values, Model.Settings.Theme);
        if (checkedIndex < 0) checkedIndex = 0;

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("界面主题"))!
            .SetSingleChoiceItems(labels, checkedIndex, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < values.Length)
                {
                    Model.SetTheme(values[args.Which]);
                    RefreshAll();
                }
                (sender as IDialogInterface)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Create();
        activeDialog.Show();
    }

    private void ShowFloatingOpacityDialog()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var original = AppSettings.ClampOpacity(Model.Settings.OverlayOpacity);
        var currentPct = (int)Math.Round(original * 100);
        const int minPct = 35;

        var dp = ctx.Resources!.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        var wrap = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        wrap.SetPadding(Dp(24), Dp(14), Dp(24), Dp(6));

        var desc = new TextView(ctx)
        {
            Text = L.T("调整悬浮字幕条的整体透明度，方便透视查看背后的视频或会议画面"),
            TextSize = 13f,
        };
        desc.SetTextColor(new Color(ColorMuted));
        wrap.AddView(desc);

        var valLabel = new TextView(ctx)
        {
            Text = $"{currentPct}%",
            TextSize = 22f,
            Gravity = GravityFlags.CenterHorizontal,
        };
        valLabel.SetTypeface(null, TypefaceStyle.Bold);
        valLabel.SetTextColor(new Color(ColorPrimary));
        var valLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        valLp.SetMargins(0, Dp(14), 0, Dp(8));
        valLabel.LayoutParameters = valLp;
        wrap.AddView(valLabel);

        var seek = new SeekBar(ctx)
        {
            Max = 100 - minPct,
            Progress = Math.Clamp(currentPct - minPct, 0, 100 - minPct),
        };
        seek.ProgressChanged += (_, e) =>
        {
            var pct = minPct + e.Progress;
            valLabel.Text = $"{pct}%";
            Model.Settings.OverlayOpacity = AppSettings.ClampOpacity(pct / 100.0);
            FloatingSubtitleOverlay.Refresh();
        };
        wrap.AddView(seek);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("悬浮字幕不透明度"))!
            .SetView(wrap)!
            .SetNegativeButton(L.T("取消"), (_, _) =>
            {
                Model.Settings.OverlayOpacity = original;
                FloatingSubtitleOverlay.Refresh();
            })!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var pct = minPct + seek.Progress;
                Model.Settings.OverlayOpacity = AppSettings.ClampOpacity(pct / 100.0);
                Model.SaveSettings();
                FloatingSubtitleOverlay.Refresh();
                RefreshAll();
            })!
            .Show();
    }

    private void ShowLiveReadingScaleDialog()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        activeDialog = ReadingScaleDialog.Show(
            RequireContext(),
            L.T("实时面板文字大小"),
            L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。"),
            Model.Settings.EffectiveLivePanelReadingScale(),
            scale => Model.SetLivePanelReadingScale(scale));
    }

    private void ShowReadingScaleDialog()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();
        activeDialog = ReadingScaleDialog.Show(
            RequireContext(),
            L.T("会议记录文字大小"),
            L.T("会议记录与实时面板的阅读文字大小各自独立，互不影响。"),
            AppSettings.ClampReadingScale(Model.Settings.ReadingScale),
            scale => Model.SetReadingScale(scale));
    }

    private void PromptOverlayPermission()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("需要悬浮窗权限"))!
            .SetMessage(L.T("开启悬浮双语字幕条需要允许「会译」显示在其他应用上层。授权后返回再打开此开关即可。"))!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("去授权"), (_, _) =>
            {
                try
                {
                    var intent = new Intent(
                        global::Android.Provider.Settings.ActionManageOverlayPermission,
                        global::Android.Net.Uri.Parse($"package:{ctx.PackageName}"));
                    StartActivity(intent);
                }
                catch
                {
                    Toast.MakeText(ctx, L.T("请在系统设置里手动开启悬浮窗权限"), ToastLength.Long)?.Show();
                }
            })!
            .Create();
        activeDialog.Show();
    }

    private void ShowVoiceLibraryDialog()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var profiles = Model.Voices.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        activeDialog?.Dismiss();

        if (profiles.Count == 0)
        {
            activeDialog = new MaterialAlertDialogBuilder(ctx)
                .SetTitle(L.T("声纹库管理"))!
                .SetMessage(L.T("还没有记住任何发言人声纹。在会议里给发言人起名后点「记住声纹」，以后开会即可自动认出。"))!
                .SetPositiveButton(L.T("知道了"), (_, _) => { })!
                .Create();
            activeDialog.Show();
            return;
        }

        var items = profiles.Select(p => $"{p.Name}  ·  {L.F("已学习 {0} 次发言", p.Samples)}").ToArray();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.F("声纹库（{0}）", profiles.Count))!
            .SetItems(items, (_, args) =>
            {
                if (args.Which < 0 || args.Which >= profiles.Count) return;
                ShowVoiceProfileActionsDialog(profiles[args.Which]);
            })!
            .SetNegativeButton(L.T("关闭"), (_, _) => { })!
            .Create();
        activeDialog.Show();
    }

    private void ShowVoiceProfileActionsDialog(VoiceProfile picked)
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var body = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(10 * dp), (int)(20 * dp), (int)(4 * dp));

        var input = new EditText(ctx)
        {
            Text = picked.Name,
            Hint = L.T("例如：张三、Daniel"),
            TextSize = 14.5f,
        };
        input.SetSingleLine(true);
        input.SetSelectAllOnFocus(true);
        body.AddView(input);

        var meta = new TextView(ctx)
        {
            Text = L.F("已学习 {0} 次发言", picked.Samples),
            TextSize = 12f,
        };
        meta.SetTextColor(new Color(ColorMuted));
        meta.SetPadding(0, (int)(6 * dp), 0, 0);
        body.AddView(meta);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(picked.Name)!
            .SetView(body)!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                var next = input.Text?.Trim() ?? "";
                if (next.Length > 0 && next != picked.Name) RenameVoiceProfile(picked, next);
            })!
            .SetNeutralButton(L.T("移除声纹"), (_, _) =>
            {
                new MaterialAlertDialogBuilder(ctx)
                    .SetTitle(L.T("移除声纹"))!
                    .SetMessage(L.F("确定移除「{0}」的声纹记录吗？移除后下次开会将不再自动识别。", picked.Name))!
                    .SetPositiveButton(L.T("移除"), (_, _) =>
                    {
                        Model.Voices.Remove(picked.Id);
                        RefreshAll();
                    })!
                    .SetNegativeButton(L.T("取消"), (_, _) => { })!
                    .Show();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Create();
        activeDialog.Show();
    }

    /// Renames a voiceprint as the desktop app does: a name another voiceprint already has asks to merge
    /// the two into one person (the existing one keeps its name and id), so a renamed speaker is never
    /// silently left as it was. Anything else that fails says so instead of closing quietly.
    private void RenameVoiceProfile(VoiceProfile picked, string next)
    {
        var result = Model.Voices.RenameWithResult(picked.Id, next, out var duplicateId);
        if (result == VoiceRenameResult.DuplicateName && duplicateId != null)
        {
            if (!IsAlive()) return;
            activeDialog = new MaterialAlertDialogBuilder(RequireContext())
                .SetTitle(L.T("声纹改名"))!
                .SetMessage(L.T("已有同名声纹，合并为一人？"))!
                .SetPositiveButton(L.T("合并"), (_, _) =>
                {
                    if (Model.Voices.Merge(picked.Id, duplicateId)) RefreshAll();
                    else ShowToast(L.T("保存失败，请检查数据目录的写入权限后重试。"));
                })!
                .SetNegativeButton(L.T("取消"), (_, _) => { })!
                .Create();
            activeDialog.Show();
            return;
        }
        if (result == VoiceRenameResult.Saved)
        {
            RefreshAll();
            return;
        }
        ShowToast(result == VoiceRenameResult.NotFound
            ? L.T("此声纹已不存在，请返回声纹库。")
            : L.T("保存失败，请检查数据目录的写入权限后重试。"));
    }

    private void ShowUiLanguagePicker()
    {
        var choices = new (string Code, string Label)[]
        {
            ("auto", L.T("跟随系统")),
            ("zh-CN", "简体中文"),
            ("zh-TW", "繁體中文"),
            ("en", "English"),
            ("ja", "日本語"),
            ("ko", "한국어"),
        };

        ShowChoiceDialog(L.T("界面语言"), choices, Model.Settings.UiLanguage, code =>
        {
            Model.Settings.UiLanguage = code;
            var resolved = code == "auto"
                ? L.Resolve(code, AndroidAppModel.SystemLanguages().FirstOrDefault())
                : code;
            L.SetLanguage(resolved);
            Model.SaveSettings();
            RefreshAll();
        });
    }

    private void ShowTargetLanguagePicker()
    {
        var choices = new List<(string Code, string Label)>(1 + Languages.Target.Length)
        {
            ("auto", L.T("自动")),
        };
        choices.AddRange(Languages.Target.Select(l => (l.Code, l.Name)));

        ShowChoiceDialog(L.T("字幕目标语言"), choices, Model.Settings.Target, code =>
        {
            Model.Settings.Target = code;
            Model.SaveSettings();
        });
    }

    private void ShowNotesLanguagePicker()
    {
        var choices = new List<(string Code, string Label)>(1 + Languages.Target.Length)
        {
            ("auto", L.T("跟字幕一致")),
        };
        choices.AddRange(Languages.Target.Select(l => (l.Code, l.Name)));

        ShowChoiceDialog(L.T("纪要输出语言"), choices, Model.Settings.NotesLanguage, code =>
        {
            Model.Settings.NotesLanguage = code;
            Model.SaveSettings();
        });
    }

    /// As on the desktop: auto, the free translators, then each AI service added in settings as
    /// "{Name} · {Model}" (`ai:&lt;id&gt;`), so translation can use a model other than the default one.
    /// The old plain "ai" choice shows as the default service it stood for.
    private void ShowTranslatorPicker()
    {
        var s = Model.Settings;
        var choices = new List<(string Id, string Label)>
        {
            (MachineTranslators.Auto, L.T("自动（推荐）")),
        };
        choices.AddRange(MachineTranslators.All.Select(e => (e.Id, L.T(e.Name))));
        choices.AddRange(s.Providers.Select(p => (MachineTranslators.AiSource(p.Id), AiSourceLabel(p))));

        var current = s.MachineTranslator;
        if (current == MachineTranslators.Ai)
            current = s.ActiveProvider() is { } active ? MachineTranslators.AiSource(active.Id) : MachineTranslators.Auto;
        ShowChoiceDialog(L.T("翻译源"), choices, current, id =>
        {
            Model.Settings.MachineTranslator = id;
            Model.TranslationSourceWasRemoved = false;
            Model.SaveSettings();
            RefreshAll();
        });
    }

    private static string AiSourceLabel(AiProvider provider) => $"{provider.Name} · {provider.Model}";

    private static string SpeakerDisplayLabel(SpeakerDisplayMode mode) => mode switch
    {
        SpeakerDisplayMode.NameWithNumber => L.T("姓名（编号）"),
        SpeakerDisplayMode.NumberOnly => L.T("仅编号（匿名）"),
        _ => L.T("仅姓名"),
    };

    private void ShowSpeakerDisplayPicker()
    {
        var choices = new (string Value, string Label)[]
        {
            (nameof(SpeakerDisplayMode.Name), L.T("仅姓名")),
            (nameof(SpeakerDisplayMode.NameWithNumber), L.T("姓名（编号）")),
            (nameof(SpeakerDisplayMode.NumberOnly), L.T("仅编号（匿名）")),
        };

        ShowChoiceDialog(L.T("发言人显示"), choices, Model.Settings.SpeakerDisplay.ToString(), value =>
        {
            if (Enum.TryParse<SpeakerDisplayMode>(value, out var mode))
            {
                Model.Settings.SpeakerDisplay = mode;
                Model.SaveSettings();
            }
        });
    }

    private void ShowSpeakerKeywordsDialog()
    {
        if (!IsAlive()) return;
        activeDialog?.Dismiss();

        var ctx = RequireContext();
        var dp = Resources.DisplayMetrics!.Density;
        var items = SpeakerNameGuess.EffectiveKeywords(Model.Settings.SpeakerNameKeywords).ToList();

        var body = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(4 * dp));

        var helper = new TextView(ctx)
        {
            Text = L.T("对话中出现这些词时，会更快触发 AI 识别发言人姓名，并将其作为提取线索。"),
            TextSize = 12.5f,
        };
        helper.SetTextColor(new Color(ColorMuted));
        helper.SetLineSpacing(0f, 1.3f);
        helper.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(10 * dp),
        };
        body.AddView(helper);

        // Input row + Add button
        var addRow = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Horizontal };
        addRow.SetGravity(GravityFlags.CenterVertical);
        addRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(12 * dp),
        };

        var inputLayout = new Google.Android.Material.TextField.TextInputLayout(ctx)
        {
            Hint = L.T("输入触发词，如：有请、总、老师"),
            BoxBackgroundMode = Google.Android.Material.TextField.TextInputLayout.BoxBackgroundOutline,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        inputLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var input = new Google.Android.Material.TextField.TextInputEditText(inputLayout.Context!)
        {
            InputType = global::Android.Text.InputTypes.ClassText,
        };
        input.SetSingleLine(true);
        inputLayout.AddView(input);
        addRow.AddView(inputLayout);

        var addBtn = new Google.Android.Material.Button.MaterialButton(ctx)
        {
            Text = L.T("添加"),
            TextSize = 13f,
            CornerRadius = (int)(10 * dp),
            InsetTop = 0,
            InsetBottom = 0,
        };
        addBtn.SetMinWidth(0);
        addBtn.SetMinimumWidth(0);
        addBtn.SetPadding((int)(14 * dp), (int)(10 * dp), (int)(14 * dp), (int)(10 * dp));
        addBtn.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(8 * dp),
        };
        addRow.AddView(addBtn);
        body.AddView(addRow);

        var chipsScroll = new ScrollView(ctx)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, (int)(190 * dp)),
        };
        var chipsContainer = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Vertical };
        var boxBg = LiveNotesViewBuilder.MakeRounded(AppColors.SurfaceRaised(ctx), 12 * dp);
        boxBg.SetStroke((int)Math.Max(1, dp), new Color(AppColors.Line(ctx)));
        chipsScroll.Background = boxBg;
        chipsScroll.SetPadding((int)(10 * dp), (int)(10 * dp), (int)(10 * dp), (int)(10 * dp));
        chipsScroll.AddView(chipsContainer);
        body.AddView(chipsScroll);

        var maxWidthPx = Math.Max((int)(240 * dp), Resources.DisplayMetrics.WidthPixels - (int)(104 * dp));
        var chipBgColor = AppColors.PrimarySoft(ctx);
        var chipStrokeColor = AppColors.PrimaryBorder(ctx);
        var chipTextColor = AppColors.Primary(ctx);

        void RenderChips()
        {
            chipsContainer.RemoveAllViews();
            if (items.Count == 0)
            {
                var empty = new TextView(ctx)
                {
                    Text = L.T("暂无触发词，可在上方添加或点恢复默认"),
                    TextSize = 12.5f,
                    Gravity = GravityFlags.Center,
                };
                empty.SetTextColor(new Color(ColorFaint));
                empty.SetPadding(0, (int)(24 * dp), 0, (int)(24 * dp));
                chipsContainer.AddView(empty);
                return;
            }

            var views = new List<View>(items.Count);
            foreach (var word in items.ToList())
            {
                var kw = word;
                var chip = new LinearLayout(ctx)
                {
                    Orientation = global::Android.Widget.Orientation.Horizontal,
                    Clickable = true,
                    Focusable = true,
                };
                chip.SetGravity(GravityFlags.CenterVertical);
                var bg = LiveNotesViewBuilder.MakeRounded(chipBgColor, 14 * dp);
                bg.SetStroke((int)Math.Max(1, dp), new Color(chipStrokeColor));
                chip.Background = bg;
                chip.SetPadding((int)(10 * dp), (int)(5 * dp), (int)(8 * dp), (int)(5 * dp));

                var tv = new TextView(ctx) { Text = kw, TextSize = 12.5f };
                tv.SetTextColor(new Color(chipTextColor));
                tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
                tv.SetSingleLine(true);
                chip.AddView(tv);

                var del = new TextView(ctx) { Text = "  ×", TextSize = 13f };
                del.SetTextColor(new Color(ColorMuted));
                chip.AddView(del);

                chip.Click += (_, _) =>
                {
                    items.Remove(kw);
                    RenderChips();
                };
                views.Add(chip);
            }

            // Flow-wrap chips into horizontal rows.
            LinearLayout? currentRow = null;
            var rowWidth = 0;
            var hGap = (int)(8 * dp);
            var vGap = (int)(8 * dp);
            var spec = View.MeasureSpec.MakeMeasureSpec(maxWidthPx, MeasureSpecMode.AtMost);
            var hSpec = View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified);
            foreach (var v in views)
            {
                v.Measure(spec, hSpec);
                var w = v.MeasuredWidth;
                if (currentRow == null || (rowWidth > 0 && rowWidth + hGap + w > maxWidthPx))
                {
                    currentRow = new LinearLayout(ctx) { Orientation = global::Android.Widget.Orientation.Horizontal };
                    currentRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
                    {
                        BottomMargin = vGap,
                    };
                    chipsContainer.AddView(currentRow);
                    rowWidth = 0;
                }
                var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    RightMargin = hGap,
                };
                v.LayoutParameters = lp;
                currentRow.AddView(v);
                rowWidth += w + hGap;
            }
        }

        void AddFromInput()
        {
            var added = SpeakerNameGuess.ParseKeywords(input.Text ?? "");
            if (added.Count == 0) return;
            foreach (var kw in added)
                if (!items.Any(x => string.Equals(x, kw, StringComparison.OrdinalIgnoreCase))) items.Add(kw);
            input.Text = "";
            RenderChips();
        }

        addBtn.Click += (_, _) => AddFromInput();
        RenderChips();

        var builder = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("姓名识别触发词"))!
            .SetView(body)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetNeutralButton(L.T("恢复默认"), (_, _) =>
            {
                Model.Settings.SpeakerNameKeywords = null;
                Model.SaveSettings();
                Model.Say(L.T("已恢复默认触发词"));
            })!
            .SetPositiveButton(L.T("保存"), (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(input.Text)) AddFromInput();
                var isDefault = items.SequenceEqual(SpeakerNameGuess.DefaultKeywords, StringComparer.OrdinalIgnoreCase);
                Model.Settings.SpeakerNameKeywords = isDefault ? null : items;
                Model.SaveSettings();
                Model.Say(isDefault ? L.T("已恢复默认触发词") : L.T("已保存触发词"));
            })!;

        activeDialog = builder.Create();
        activeDialog.Show();
    }

    private void ShowSilenceEndPicker()
    {
        var choices = new (string Value, string Label)[]
        {
            (nameof(MeetingEndWatch.Silence.Prompt), L.T("先提醒再结束")),
            (nameof(MeetingEndWatch.Silence.End), L.T("直接结束")),
            (nameof(MeetingEndWatch.Silence.Off), L.T("不处理")),
        };

        ShowChoiceDialog(L.T("静音自动结束"), choices, Model.Settings.SilenceEnd.ToString(), value =>
        {
            if (Enum.TryParse<MeetingEndWatch.Silence>(value, out var mode))
            {
                Model.Settings.SilenceEnd = mode;
                Model.SaveSettings();
            }
        });
    }

    private void ShowSilenceMinutesPicker()
    {
        if (Model.Settings.SilenceEnd == MeetingEndWatch.Silence.Off) return;
        var choices = SilenceMinuteChoices
            .Select(m => (m.ToString(), L.F("{0} 分钟", m)))
            .ToArray();

        ShowChoiceDialog(L.T("没人说话超过"), choices, Model.Settings.SilenceMinutes.ToString(), value =>
        {
            if (int.TryParse(value, out var minutes))
            {
                Model.Settings.SilenceMinutes = minutes;
                Model.SaveSettings();
            }
        });
    }

    private void OnModelsClicked()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var dp = ctx.Resources!.DisplayMetrics!.Density;
        int Dp(float v) => (int)Math.Round(v * dp);

        AsrModel? downloading = null;
        int downloadPct = 0;
        CancellationTokenSource? downloadCts = null;
        var remoteExpanded = Model.Settings.UseRemoteAsr;
        var remoteTesting = false;
        RemoteAsrFormView? inlineRemoteForm = null;
        string? inlineRemoteStatus = null;
        bool inlineRemoteStatusOk = false;

        var sonioxExpanded = Model.Settings.UseSonioxAsr;
        var sonioxApplying = false;
        string? inlineSonioxStatus = null;
        bool inlineSonioxStatusOk = false;
        string sonioxTypedKey = "";
        string sonioxModelDraft = string.IsNullOrWhiteSpace(Model.Settings.SonioxAsrModel)
            ? SonioxRecognizer.DefaultModel
            : Model.Settings.SonioxAsrModel;
        string sonioxLangDraft = string.IsNullOrWhiteSpace(Model.Settings.SonioxAsrLanguage)
            ? "auto"
            : Model.Settings.SonioxAsrLanguage;
        bool sonioxContinuousDraft = Model.Settings.SonioxContinuousStream;

        var scroll = new ScrollView(ctx);
        var root = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(18), Dp(12), Dp(18), Dp(4));
        scroll.AddView(root);

        var busyHint = new TextView(ctx)
        {
            Text = L.T("结束当前会议后可切换或删除模型"),
            TextSize = 12f,
            Visibility = Model.IsListening ? ViewStates.Visible : ViewStates.Gone,
        };
        busyHint.SetTextColor(new Color(ColorWarn));
        var busyLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        busyLp.SetMargins(0, 0, 0, Dp(10));
        busyHint.LayoutParameters = busyLp;
        root.AddView(busyHint);

        var cardsHost = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        root.AddView(cardsHost);

        var recommendHint = new TextView(ctx)
        {
            Text = L.T("推荐：日常中/英/日/韩/粤会议请优先用 SenseVoice（标点全、速度最快）；遇到俄语、德语、法语等小语种时再切到 Whisper。"),
            TextSize = 12f,
        };
        recommendHint.SetTextColor(new Color(ColorMuted));
        var recLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        recLp.SetMargins(Dp(2), 0, Dp(2), Dp(6));
        recommendHint.LayoutParameters = recLp;
        root.AddView(recommendHint);

        var langSection = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
        var langLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        langLp.SetMargins(0, Dp(6), 0, 0);
        langSection.LayoutParameters = langLp;
        root.AddView(langSection);

        void RenderDialog()
        {
            if (!IsAlive()) return;
            var active = Model.ActiveAsrModel;
            var useRemote = Model.Settings.UseRemoteAsr;
            var useSoniox = Model.Settings.UseSonioxAsr;
            var busy = Model.IsListening;
            busyHint.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;
            cardsHost.RemoveAllViews();

            // Remote ASR card (inline expandable dropdown form — no nested dialogs)
            {
                var remoteCfg = Model.Settings.RemoteAsr;
                var preset = RemoteAsrPresets.Find(remoteCfg.Provider);
                var remoteCard = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
                var rBg = new Android.Graphics.Drawables.GradientDrawable();
                rBg.SetColor(useRemote ? AppColors.PrimarySoft(ctx) : AppColors.Surface(ctx));
                rBg.SetCornerRadius(12f * dp);
                rBg.SetStroke(Dp(useRemote ? 1.5f : 1f), new Color(useRemote ? ColorPrimary : AppColors.Line(ctx)));
                remoteCard.Background = rBg;
                remoteCard.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
                var rLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                rLp.SetMargins(0, 0, 0, Dp(10));
                remoteCard.LayoutParameters = rLp;

                var rTitle = new TextView(ctx)
                {
                    Text = useRemote ? L.F("远程 ASR · {0}", L.T(preset.NameKey)) : L.T("远程 ASR"),
                    TextSize = 14.5f,
                };
                rTitle.SetTextColor(new Color(ColorInk));
                rTitle.SetTypeface(null, TypefaceStyle.Bold);
                remoteCard.AddView(rTitle);

                var rDesc = new TextView(ctx)
                {
                    Text = L.T("支持 DeepSeek ASR、硅基流动、Groq 及自建 OpenAI 兼容服务 · 极低本机 CPU 占用"),
                    TextSize = 12f,
                };
                rDesc.SetTextColor(new Color(ColorMuted));
                var rdLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                rdLp.SetMargins(0, Dp(2), 0, Dp(8));
                rDesc.LayoutParameters = rdLp;
                remoteCard.AddView(rDesc);

                var rRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                rRow.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
                rRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

                if (useRemote)
                {
                    var badge = new TextView(ctx) { Text = L.T("使用中"), TextSize = 12f };
                    badge.SetTypeface(null, TypefaceStyle.Bold);
                    badge.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
                    ApplyBadge(badge, L.T("使用中"), ColorPrimary, ColorPrimarySoft, dp);
                    var bLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                    bLp.SetMargins(0, 0, Dp(8), 0);
                    badge.LayoutParameters = bLp;
                    rRow.AddView(badge);
                }

                var toggleBtn = new MaterialButton(ctx)
                {
                    Text = remoteExpanded ? L.T("收起配置") : (useRemote ? L.T("修改配置") : L.T("配置并启用")),
                    TextSize = 12.5f,
                    Enabled = !busy && downloading == null,
                };
                toggleBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(remoteExpanded || useRemote ? ColorPrimarySoft : ColorPrimary));
                toggleBtn.SetTextColor(remoteExpanded || useRemote ? new Color(ColorPrimary) : Color.White);
                toggleBtn.CornerRadius = Dp(8);
                toggleBtn.Click += (_, _) =>
                {
                    remoteExpanded = !remoteExpanded;
                    RenderDialog();
                    if (remoteExpanded)
                    {
                        activeDialog?.Window?.ClearFlags(WindowManagerFlags.NotFocusable | WindowManagerFlags.AltFocusableIm);
                        activeDialog?.Window?.SetSoftInputMode(SoftInput.AdjustResize);
                    }
                };
                rRow.AddView(toggleBtn);
                remoteCard.AddView(rRow);

                if (remoteExpanded)
                {
                    inlineRemoteForm ??= new RemoteAsrFormView(ctx, remoteCfg, showFallbackSwitch: true, showPrivacyHint: true);
                    if (inlineRemoteForm.Root.Parent is ViewGroup oldParent)
                        oldParent.RemoveView(inlineRemoteForm.Root);
                    var formLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                    formLp.SetMargins(0, Dp(8), 0, 0);
                    inlineRemoteForm.Root.LayoutParameters = formLp;
                    remoteCard.AddView(inlineRemoteForm.Root);

                    var statusTv = new TextView(ctx)
                    {
                        Text = inlineRemoteStatus ?? "",
                        TextSize = 12f,
                        Visibility = string.IsNullOrEmpty(inlineRemoteStatus) ? ViewStates.Gone : ViewStates.Visible,
                    };
                    statusTv.SetTextColor(new Color(inlineRemoteStatusOk ? ColorOnAir : ColorDanger));
                    var stLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                    stLp.SetMargins(0, Dp(6), 0, Dp(4));
                    statusTv.LayoutParameters = stLp;
                    remoteCard.AddView(statusTv);

                    var btnRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                    btnRow.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
                    var brLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                    brLp.SetMargins(0, Dp(6), 0, 0);
                    btnRow.LayoutParameters = brLp;

                    var testBtn = new MaterialButton(ctx)
                    {
                        Text = L.T("测试连接"),
                        TextSize = 12.5f,
                        Enabled = !remoteTesting,
                    };
                    testBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(ColorPrimarySoft));
                    testBtn.SetTextColor(new Color(ColorPrimary));
                    testBtn.CornerRadius = Dp(8);
                    var tbLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                    tbLp.SetMargins(0, 0, Dp(8), 0);
                    testBtn.LayoutParameters = tbLp;
                    testBtn.Click += async (_, _) =>
                    {
                        if (remoteTesting || inlineRemoteForm == null) return;
                        remoteTesting = true;
                        testBtn.Enabled = false;
                        statusTv.Visibility = ViewStates.Visible;
                        statusTv.SetTextColor(new Color(ColorMuted));
                        statusTv.Text = L.T("正在测试连接…");
                        try
                        {
                            var res = await RemoteAsrRecognizer.TestConnectionAsync(inlineRemoteForm.CollectSettings(), inlineRemoteForm.EffectiveApiKey());
                            if (!IsAlive()) return;
                            inlineRemoteStatus = res.Message;
                            inlineRemoteStatusOk = res.Ok;
                            statusTv.SetTextColor(new Color(res.Ok ? ColorOnAir : ColorDanger));
                            statusTv.Text = res.Message;
                        }
                        finally
                        {
                            remoteTesting = false;
                            if (IsAlive()) testBtn.Enabled = true;
                        }
                    };
                    btnRow.AddView(testBtn);

                    var saveBtn = new MaterialButton(ctx)
                    {
                        Text = L.T("保存并应用"),
                        TextSize = 12.5f,
                        Enabled = !busy && !remoteTesting,
                    };
                    saveBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(ColorPrimary));
                    saveBtn.SetTextColor(Color.White);
                    saveBtn.CornerRadius = Dp(8);
                    saveBtn.Click += async (_, _) =>
                    {
                        if (inlineRemoteForm == null) return;
                        if (Model.IsListening) { ShowToast(L.T("结束当前会议后可切换或删除模型")); return; }
                        var cfg = inlineRemoteForm.CollectSettings();
                        if (!cfg.HasValidEndpoint())
                        {
                            inlineRemoteStatus = L.T("请输入有效的远程 ASR 接口地址");
                            inlineRemoteStatusOk = false;
                            statusTv.Visibility = ViewStates.Visible;
                            statusTv.SetTextColor(new Color(ColorDanger));
                            statusTv.Text = inlineRemoteStatus;
                            return;
                        }
                        var pickedPreset = RemoteAsrPresets.Find(cfg.Provider);
                        if (pickedPreset.RequiresKey && string.IsNullOrWhiteSpace(inlineRemoteForm.EffectiveApiKey()))
                        {
                            inlineRemoteStatus = L.T("请先填写远程 ASR 的 API Key");
                            inlineRemoteStatusOk = false;
                            statusTv.Visibility = ViewStates.Visible;
                            statusTv.SetTextColor(new Color(ColorDanger));
                            statusTv.Text = inlineRemoteStatus;
                            return;
                        }

                        saveBtn.Enabled = false;
                        statusTv.Visibility = ViewStates.Visible;
                        statusTv.SetTextColor(new Color(ColorMuted));
                        statusTv.Text = L.T("正在保存并应用…");
                        try
                        {
                            var typed = inlineRemoteForm.TypedApiKey;
                            var touchKey = inlineRemoteForm.KeyDirty && (typed.Length > 0 || !pickedPreset.RequiresKey);
                            var ok = await Model.ApplyRemoteAsrSettingsAsync(useRemote: true, cfg, typed, apiKeyTouched: touchKey);
                            if (!IsAlive()) return;
                            if (ok)
                            {
                                inlineRemoteForm.ClearTypedKeyAfterSave();
                                inlineRemoteStatus = L.T("已启用远程 ASR");
                                inlineRemoteStatusOk = true;
                                ShowToast(L.F("已切换为远程 ASR：{0}", L.T(pickedPreset.NameKey)));
                                RenderDialog();
                                RefreshAll();
                            }
                            else
                            {
                                saveBtn.Enabled = true;
                            }
                        }
                        catch
                        {
                            if (IsAlive()) saveBtn.Enabled = true;
                        }
                    };
                    btnRow.AddView(saveBtn);
                    remoteCard.AddView(btnRow);
                }

                cardsHost.AddView(remoteCard);
            }

            // Soniox Realtime ASR card
            {
                var sonioxCard = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
                var sBg = new Android.Graphics.Drawables.GradientDrawable();
                sBg.SetColor(useSoniox ? AppColors.PrimarySoft(ctx) : AppColors.Surface(ctx));
                sBg.SetCornerRadius(12f * dp);
                sBg.SetStroke(Dp(useSoniox ? 1.5f : 1f), new Color(useSoniox ? ColorPrimary : AppColors.Line(ctx)));
                sonioxCard.Background = sBg;
                sonioxCard.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
                var sLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                sLp.SetMargins(0, 0, 0, Dp(10));
                sonioxCard.LayoutParameters = sLp;

                var sTitle = new TextView(ctx)
                {
                    Text = useSoniox ? L.F("当前模型：Soniox · {0}", Model.Settings.SonioxAsrModel) : L.T("Soniox 实时"),
                    TextSize = 14.5f,
                };
                sTitle.SetTextColor(new Color(ColorInk));
                sTitle.SetTypeface(null, TypefaceStyle.Bold);
                sonioxCard.AddView(sTitle);

                var sDesc = new TextView(ctx)
                {
                    Text = L.T("Soniox 会接收会议音频用于实时转写，并可能按用量收费。"),
                    TextSize = 12f,
                };
                sDesc.SetTextColor(new Color(ColorMuted));
                var sdLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                sdLp.SetMargins(0, Dp(2), 0, Dp(8));
                sDesc.LayoutParameters = sdLp;
                sonioxCard.AddView(sDesc);

                var sRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                sRow.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
                sRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);

                if (useSoniox)
                {
                    var badge = new TextView(ctx) { Text = L.T("使用中"), TextSize = 12f };
                    badge.SetTypeface(null, TypefaceStyle.Bold);
                    badge.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
                    ApplyBadge(badge, L.T("使用中"), ColorPrimary, ColorPrimarySoft, dp);
                    var bLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                    bLp.SetMargins(0, 0, Dp(8), 0);
                    badge.LayoutParameters = bLp;
                    sRow.AddView(badge);
                }

                var toggleSonioxBtn = new MaterialButton(ctx)
                {
                    Text = sonioxExpanded ? L.T("收起配置") : (useSoniox ? L.T("修改配置") : L.T("配置并启用")),
                    TextSize = 12.5f,
                    Enabled = !busy && downloading == null,
                };
                toggleSonioxBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(sonioxExpanded || useSoniox ? ColorPrimarySoft : ColorPrimary));
                toggleSonioxBtn.SetTextColor(sonioxExpanded || useSoniox ? new Color(ColorPrimary) : Color.White);
                toggleSonioxBtn.CornerRadius = Dp(8);
                toggleSonioxBtn.Click += (_, _) =>
                {
                    sonioxExpanded = !sonioxExpanded;
                    RenderDialog();
                };
                sRow.AddView(toggleSonioxBtn);
                sonioxCard.AddView(sRow);

                if (sonioxExpanded)
                {
                    var hasSonioxKey = AIKey.Read(SonioxRecognizer.KeyId) != null;

                    var keyLabel = new TextView(ctx) { Text = "API Key", TextSize = 12f };
                    keyLabel.SetTextColor(new Color(ColorMuted));
                    keyLabel.SetTypeface(null, TypefaceStyle.Bold);
                    keyLabel.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(10) };
                    sonioxCard.AddView(keyLabel);

                    var keyInput = new EditText(ctx)
                    {
                        Text = sonioxTypedKey,
                        Hint = hasSonioxKey ? L.T("已保存加密密钥（留空保持不变）") : "API Key",
                        InputType = Android.Text.InputTypes.ClassText | Android.Text.InputTypes.TextVariationPassword,
                        TextSize = 13.5f,
                    };
                    keyInput.SetSingleLine(true);
                    keyInput.TextChanged += (_, _) => sonioxTypedKey = keyInput.Text ?? "";
                    sonioxCard.AddView(keyInput);

                    var keyHint = new TextView(ctx)
                    {
                        Text = L.T("密钥仅加密保存在本机，不会写入设置、日志或导出文件。"),
                        TextSize = 11.5f,
                    };
                    keyHint.SetTextColor(new Color(ColorMuted));
                    sonioxCard.AddView(keyHint);

                    var modelLabel = new TextView(ctx) { Text = L.T("模型名称"), TextSize = 12f };
                    modelLabel.SetTextColor(new Color(ColorMuted));
                    modelLabel.SetTypeface(null, TypefaceStyle.Bold);
                    modelLabel.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) };
                    sonioxCard.AddView(modelLabel);

                    var modelInput = new EditText(ctx)
                    {
                        Text = sonioxModelDraft,
                        Hint = SonioxRecognizer.DefaultModel,
                        InputType = Android.Text.InputTypes.ClassText,
                        TextSize = 13.5f,
                    };
                    modelInput.SetSingleLine(true);
                    modelInput.TextChanged += (_, _) => sonioxModelDraft = modelInput.Text ?? "";
                    sonioxCard.AddView(modelInput);

                    var langLabel = new TextView(ctx) { Text = L.T("识别语言"), TextSize = 12f };
                    langLabel.SetTextColor(new Color(ColorMuted));
                    langLabel.SetTypeface(null, TypefaceStyle.Bold);
                    langLabel.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) };
                    sonioxCard.AddView(langLabel);

                    var langInput = new EditText(ctx)
                    {
                        Text = sonioxLangDraft,
                        Hint = "auto",
                        InputType = Android.Text.InputTypes.ClassText,
                        TextSize = 13.5f,
                    };
                    langInput.SetSingleLine(true);
                    langInput.TextChanged += (_, _) => sonioxLangDraft = langInput.Text ?? "";
                    sonioxCard.AddView(langInput);

                    var langHelper = new TextView(ctx)
                    {
                        Text = L.T("默认 auto（自动检测），也可填写语言代码，如 zh 或 en。"),
                        TextSize = 11.5f,
                    };
                    langHelper.SetTextColor(new Color(ColorMuted));
                    sonioxCard.AddView(langHelper);

                    var contSwitch = new MaterialSwitch(ctx)
                    {
                        Text = L.T("持续连接（实验功能）"),
                        TextSize = 13f,
                        Checked = sonioxContinuousDraft,
                    };
                    contSwitch.SetTextColor(new Color(ColorInk));
                    contSwitch.SetTypeface(null, TypefaceStyle.Bold);
                    contSwitch.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(8) };
                    contSwitch.CheckedChange += (_, args) => sonioxContinuousDraft = args.IsChecked;
                    sonioxCard.AddView(contSwitch);

                    var contDesc = new TextView(ctx)
                    {
                        Text = L.T("默认逐段发送语音。开启后边说边显示草稿，并按连接时长计费（含静音）。"),
                        TextSize = 11.5f,
                    };
                    contDesc.SetTextColor(new Color(ColorMuted));
                    sonioxCard.AddView(contDesc);

                    var sStatusTv = new TextView(ctx)
                    {
                        Text = inlineSonioxStatus ?? "",
                        TextSize = 12f,
                        Visibility = string.IsNullOrEmpty(inlineSonioxStatus) ? ViewStates.Gone : ViewStates.Visible,
                    };
                    sStatusTv.SetTextColor(new Color(inlineSonioxStatusOk ? ColorOnAir : ColorDanger));
                    sStatusTv.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(6), BottomMargin = Dp(4) };
                    sonioxCard.AddView(sStatusTv);

                    var sBtnRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                    sBtnRow.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
                    sBtnRow.LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(6) };

                    var saveSonioxBtn = new MaterialButton(ctx)
                    {
                        Text = L.T("保存并应用"),
                        TextSize = 12.5f,
                        Enabled = !busy && !sonioxApplying,
                    };
                    saveSonioxBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(ColorPrimary));
                    saveSonioxBtn.SetTextColor(Color.White);
                    saveSonioxBtn.CornerRadius = Dp(8);
                    saveSonioxBtn.Click += async (_, _) =>
                    {
                        if (sonioxApplying) return;
                        if (Model.IsListening) { ShowToast(L.T("结束当前会议后可切换或删除模型")); return; }
                        if (!Model.Models.IsReady(Model.ActiveAsrModel))
                        {
                            inlineSonioxStatus = L.T("启用 Soniox 前，请先下载本地识别模型。");
                            inlineSonioxStatusOk = false;
                            sStatusTv.Visibility = ViewStates.Visible;
                            sStatusTv.SetTextColor(new Color(ColorDanger));
                            sStatusTv.Text = inlineSonioxStatus;
                            return;
                        }
                        var typed = sonioxTypedKey.Trim();
                        if (typed.Length == 0 && AIKey.Read(SonioxRecognizer.KeyId) == null)
                        {
                            inlineSonioxStatus = L.T("请先填写 Soniox 的 API Key");
                            inlineSonioxStatusOk = false;
                            sStatusTv.Visibility = ViewStates.Visible;
                            sStatusTv.SetTextColor(new Color(ColorDanger));
                            sStatusTv.Text = inlineSonioxStatus;
                            return;
                        }

                        sonioxApplying = true;
                        saveSonioxBtn.Enabled = false;
                        sStatusTv.Visibility = ViewStates.Visible;
                        sStatusTv.SetTextColor(new Color(ColorMuted));
                        sStatusTv.Text = L.T("正在保存并应用…");
                        try
                        {
                            var ok = await Model.ApplySonioxAsrSettingsAsync(
                                useSoniox: true,
                                model: sonioxModelDraft,
                                language: sonioxLangDraft,
                                continuousStream: sonioxContinuousDraft,
                                apiKey: typed.Length > 0 ? typed : null);
                            if (!IsAlive()) return;
                            if (ok)
                            {
                                sonioxTypedKey = "";
                                sonioxModelDraft = Model.Settings.SonioxAsrModel;
                                sonioxLangDraft = Model.Settings.SonioxAsrLanguage;
                                sonioxContinuousDraft = Model.Settings.SonioxContinuousStream;
                                inlineSonioxStatus = L.T("已启用 Soniox 实时识别");
                                inlineSonioxStatusOk = true;
                                ShowToast(L.T("已启用 Soniox 实时识别"));
                                RenderDialog();
                                RefreshAll();
                            }
                            else
                            {
                                inlineSonioxStatus = L.T("无法应用 Soniox 设置，请重试。");
                                inlineSonioxStatusOk = false;
                                sStatusTv.SetTextColor(new Color(ColorDanger));
                                sStatusTv.Text = inlineSonioxStatus;
                            }
                        }
                        catch
                        {
                            if (IsAlive())
                            {
                                inlineSonioxStatus = L.T("无法应用 Soniox 设置，请重试。");
                                inlineSonioxStatusOk = false;
                                sStatusTv.SetTextColor(new Color(ColorDanger));
                                sStatusTv.Text = inlineSonioxStatus;
                            }
                        }
                        finally
                        {
                            sonioxApplying = false;
                            if (IsAlive()) saveSonioxBtn.Enabled = !Model.IsListening;
                        }
                    };
                    sBtnRow.AddView(saveSonioxBtn);
                    sonioxCard.AddView(sBtnRow);
                }

                cardsHost.AddView(sonioxCard);
            }

            if (!useRemote && !useSoniox)
            {
                var refineCard = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
                var rfBg = new Android.Graphics.Drawables.GradientDrawable();
                rfBg.SetColor(AppColors.SurfaceRaised(ctx));
                rfBg.SetCornerRadius(12f * dp);
                rfBg.SetStroke(Dp(1), new Color(AppColors.Line(ctx)));
                refineCard.Background = rfBg;
                refineCard.SetPadding(Dp(14), Dp(10), Dp(14), Dp(10));
                var rfLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                rfLp.SetMargins(0, 0, 0, Dp(10));
                refineCard.LayoutParameters = rfLp;

                var rfSwitch = new Google.Android.Material.MaterialSwitch.MaterialSwitch(ctx)
                {
                    Text = L.T("本地识别后用远程 ASR 后台精修"),
                    TextSize = 13.5f,
                    Checked = Model.Settings.RefineWithRemoteAsr,
                };
                rfSwitch.SetTextColor(new Color(ColorInk));
                rfSwitch.SetTypeface(null, TypefaceStyle.Bold);
                rfSwitch.CheckedChange += (_, args) =>
                {
                    Model.Settings.RefineWithRemoteAsr = args.IsChecked;
                    Model.SaveSettings();
                    if (args.IsChecked && !Model.Settings.RemoteAsr.IsConfigured())
                        remoteExpanded = true;
                    RenderDialog();
                };
                refineCard.AddView(rfSwitch);

                var rfDesc = new TextView(ctx)
                {
                    Text = L.T("保持本地低延迟出字，每句说完后在后台交由远程 ASR 复核纠错，并同步更新译文、发言人识别与纪要。"),
                    TextSize = 11.5f,
                };
                rfDesc.SetTextColor(new Color(ColorMuted));
                var rfdLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                rfdLp.SetMargins(0, Dp(4), 0, 0);
                rfDesc.LayoutParameters = rfdLp;
                refineCard.AddView(rfDesc);

                if (Model.Settings.RefineWithRemoteAsr)
                {
                    var configured = Model.Settings.RemoteAsr.IsConfigured();
                    var preset = RemoteAsrPresets.Find(Model.Settings.RemoteAsr.Provider);
                    var rfStatus = new TextView(ctx)
                    {
                        Text = configured
                            ? L.F("✓ 将在后台使用 {0} 进行精修复核", L.T(preset.NameKey))
                            : L.T("尚未配置远程 ASR，请先在上方填写服务商与 API Key"),
                        TextSize = 11.5f,
                    };
                    rfStatus.SetTextColor(new Color(configured ? ColorOnAir : ColorWarn));
                    var rfsLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                    rfsLp.SetMargins(0, Dp(4), 0, 0);
                    rfStatus.LayoutParameters = rfsLp;
                    refineCard.AddView(rfStatus);
                }

                cardsHost.AddView(refineCard);
            }

            foreach (var info in AsrModels.All)
            {
                var isActive = !useRemote && !useSoniox && info.Model == active;
                var installed = Model.Models.IsReady(info.Model);
                var isDl = downloading == info.Model;

                var card = new LinearLayout(ctx) { Orientation = Orientation.Vertical };
                var bg = new Android.Graphics.Drawables.GradientDrawable();
                bg.SetColor(isActive ? AppColors.PrimarySoft(ctx) : AppColors.Surface(ctx));
                bg.SetCornerRadius(12f * dp);
                bg.SetStroke(Dp(isActive ? 1.5f : 1f), new Color(isActive ? ColorPrimary : AppColors.Line(ctx)));
                card.Background = bg;
                card.SetPadding(Dp(14), Dp(12), Dp(14), Dp(12));
                var cLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                cLp.SetMargins(0, 0, 0, Dp(10));
                card.LayoutParameters = cLp;

                var title = new TextView(ctx) { Text = L.T(info.NameKey), TextSize = 14.5f };
                title.SetTextColor(new Color(ColorInk));
                title.SetTypeface(null, TypefaceStyle.Bold);
                card.AddView(title);

                var desc = new TextView(ctx) { Text = L.T(info.DescKey), TextSize = 12f };
                desc.SetTextColor(new Color(ColorMuted));
                var dLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                dLp.SetMargins(0, Dp(2), 0, Dp(10));
                desc.LayoutParameters = dLp;
                card.AddView(desc);

                if (isDl)
                {
                    var bar = new LinearProgressIndicator(ctx)
                    {
                        Max = 100,
                        Progress = downloadPct,
                    };
                    bar.SetIndicatorColor(ColorPrimary);
                    bar.TrackColor = ColorPrimarySoft;
                    bar.TrackThickness = Dp(6);
                    bar.TrackCornerRadius = Dp(3);
                    card.AddView(bar);
                }

                var actionRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
                actionRow.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
                var aLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                if (isDl) aLp.SetMargins(0, Dp(8), 0, 0);
                actionRow.LayoutParameters = aLp;

                var target = info.Model;
                if (isDl)
                {
                    var pctText = new TextView(ctx) { Text = L.F("下载中 {0}%", downloadPct), TextSize = 12f };
                    pctText.SetTextColor(new Color(ColorPrimary));
                    pctText.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
                    actionRow.AddView(pctText);

                    var cancelBtn = new MaterialButton(ctx, null, Android.Resource.Attribute.BorderlessButtonStyle)
                    {
                        Text = L.T("取消"),
                        TextSize = 12.5f,
                    };
                    cancelBtn.SetTextColor(new Color(ColorMuted));
                    cancelBtn.Click += (_, _) => downloadCts?.Cancel();
                    actionRow.AddView(cancelBtn);
                }
                else if (isActive && installed)
                {
                    var badge = new TextView(ctx) { Text = L.T("使用中"), TextSize = 12f };
                    badge.SetTypeface(null, TypefaceStyle.Bold);
                    badge.SetPadding(Dp(10), Dp(4), Dp(10), Dp(4));
                    ApplyBadge(badge, L.T("使用中"), ColorPrimary, ColorPrimarySoft, dp);
                    actionRow.AddView(badge);
                }
                else if (installed)
                {
                    var delBtn = new MaterialButton(ctx, null, Android.Resource.Attribute.BorderlessButtonStyle)
                    {
                        Text = L.T("删除"),
                        TextSize = 12.5f,
                        Enabled = !busy && downloading == null,
                    };
                    delBtn.SetTextColor(new Color(ColorDanger));
                    delBtn.Click += (_, _) =>
                    {
                        if (Model.DeleteAsrModel(target))
                        {
                            ShowToast(L.F("已删除 {0}", L.T(info.NameKey)));
                            RenderDialog();
                            RefreshAll();
                        }
                    };
                    actionRow.AddView(delBtn);

                    var useBtn = new MaterialButton(ctx)
                    {
                        Text = L.T("切换"),
                        TextSize = 12.5f,
                        Enabled = !busy && downloading == null,
                    };
                    useBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(ColorPrimary));
                    useBtn.SetTextColor(Color.White);
                    useBtn.CornerRadius = Dp(8);
                    useBtn.Click += async (_, _) =>
                    {
                        if (Model.IsListening) { ShowToast(L.T("结束当前会议后可切换或删除模型")); return; }
                        var ok = await Model.SwitchAsrModelAsync(target);
                        if (!IsAlive()) return;
                        if (ok) ShowToast(L.F("已切换为 {0}", L.T(info.NameKey)));
                        RenderDialog();
                        RefreshAll();
                    };
                    actionRow.AddView(useBtn);
                }
                else
                {
                    var dlBtn = new MaterialButton(ctx)
                    {
                        Text = L.T("下载"),
                        TextSize = 12.5f,
                        Enabled = !busy && downloading == null,
                    };
                    dlBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(ColorPrimarySoft));
                    dlBtn.SetTextColor(new Color(ColorPrimary));
                    dlBtn.CornerRadius = Dp(8);
                    dlBtn.Click += async (_, _) =>
                    {
                        if (Model.IsListening || downloading != null) return;
                        downloading = target;
                        downloadPct = 0;
                        var cts = new CancellationTokenSource();
                        downloadCts = cts;
                        RenderDialog();
                        var lastPct = -1;
                        var progress = new Progress<(long Done, long Total)>(p =>
                        {
                            var pct = (int)Math.Clamp(p.Done * 100L / Math.Max(1, p.Total), 0, 100);
                            if (pct == lastPct) return;
                            lastPct = pct;
                            Model.Ui(() =>
                            {
                                if (downloading != target || !IsAlive()) return;
                                downloadPct = pct;
                                RenderDialog();
                            });
                        });
                        try
                        {
                            var preferChina = Model.Settings.ChinaMirror;
                            await Task.Run(() => Model.Models.Download(target, progress, cts.Token, preferChina));
                            if (!cts.IsCancellationRequested && IsAlive())
                            {
                                var ok = await Model.SwitchAsrModelAsync(target);
                                if (ok) ShowToast(L.F("已切换为 {0}", L.T(info.NameKey)));
                            }
                        }
                        catch (System.OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            if (IsAlive()) ShowToast(L.F("切换模型失败：{0}", ex.InnerException?.Message ?? ex.Message));
                        }
                        finally
                        {
                            if (ReferenceEquals(downloadCts, cts)) downloadCts = null;
                            cts.Dispose();
                            downloading = null;
                            if (IsAlive())
                            {
                                RenderDialog();
                                RefreshAll();
                            }
                        }
                    };
                    actionRow.AddView(dlBtn);
                }

                card.AddView(actionRow);
                cardsHost.AddView(card);
            }

            langSection.RemoveAllViews();
            if (AsrModels.IsWhisper(active))
            {
                var curCode = Model.Settings.AsrLanguage;
                var curLang = Languages.WhisperSource.FirstOrDefault(l => l.Code == curCode) ?? Languages.WhisperSource[0];
                var curLabel = curLang.Code == "auto" ? L.T(curLang.Name) : curLang.Name;

                var langCard = new LinearLayout(ctx)
                {
                    Orientation = Orientation.Horizontal,
                    Clickable = !busy && downloading == null,
                    Focusable = !busy && downloading == null,
                };
                langCard.SetGravity(GravityFlags.CenterVertical);
                var lBg = new Android.Graphics.Drawables.GradientDrawable();
                lBg.SetColor(new Color(ColorGround));
                lBg.SetCornerRadius(10f * dp);
                langCard.Background = lBg;
                langCard.SetPadding(Dp(14), Dp(11), Dp(14), Dp(11));

                var langTitle = new TextView(ctx) { Text = L.T("识别语言"), TextSize = 14f };
                langTitle.SetTextColor(new Color(ColorInk));
                langTitle.SetTypeface(null, TypefaceStyle.Bold);
                langTitle.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
                langCard.AddView(langTitle);

                var langVal = new TextView(ctx) { Text = curLabel + " ▾", TextSize = 13.5f };
                langVal.SetTextColor(new Color(ColorPrimary));
                langCard.AddView(langVal);

                langCard.Click += (_, _) =>
                {
                    if (Model.IsListening || downloading != null) return;
                    var labels = Languages.WhisperSource.Select(l => l.Code == "auto" ? L.T(l.Name) : l.Name).ToArray();
                    var checkedIdx = Array.FindIndex(Languages.WhisperSource, l => l.Code == Model.Settings.AsrLanguage);
                    if (checkedIdx < 0) checkedIdx = 0;
                    new MaterialAlertDialogBuilder(ctx)
                        .SetTitle(L.T("识别语言"))!
                        .SetSingleChoiceItems(labels, checkedIdx, async (s, args) =>
                        {
                            (s as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
                            var pickedLang = Languages.WhisperSource[args.Which].Code;
                            if (pickedLang == Model.Settings.AsrLanguage) return;
                            await Model.SwitchAsrModelAsync(Model.ActiveAsrModel, pickedLang);
                            if (IsAlive()) RenderDialog();
                        })!
                        .SetNegativeButton(L.T("取消"), (_, _) => { })!
                        .Show();
                };
                langSection.AddView(langCard);

                var langHint = new TextView(ctx)
                {
                    Text = L.T("仅 Whisper 模型生效。听固定小语种会议时指定语种，识别更准"),
                    TextSize = 11.5f,
                };
                langHint.SetTextColor(new Color(ColorMuted));
                var hLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
                hLp.SetMargins(Dp(2), Dp(6), Dp(2), 0);
                langHint.LayoutParameters = hLp;
                langSection.AddView(langHint);
            }
        }

        RenderDialog();

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("语音识别模型"))!
            .SetView(scroll)!
            .SetNeutralButton(L.T("打开模型向导"), (_, _) =>
            {
                downloadCts?.Cancel();
                if (IsAlive()) StartActivity(new Intent(RequireContext(), typeof(SetupActivity)));
            })!
            .SetPositiveButton(L.T("确定"), (_, _) => { })!
            .Create()!;
        dialog.DismissEvent += (_, _) => downloadCts?.Cancel();
        activeDialog = dialog;
        dialog.Show();
        // AlertDialog sets FLAG_NOT_FOCUSABLE / FLAG_ALT_FOCUSABLE_IM when shown without an EditText,
        // blocking the soft keyboard after the user later expands Remote ASR / Soniox key inputs (Issue #103).
        dialog.Window?.ClearFlags(WindowManagerFlags.NotFocusable | WindowManagerFlags.AltFocusableIm);
        dialog.Window?.SetSoftInputMode(SoftInput.AdjustResize);
    }

    private void OnBatteryClicked()
    {
        if (!IsAlive()) return;
        var ctx = RequireContext();
        var pkgUri = Android.Net.Uri.Parse($"package:{ctx.PackageName}");

        if (!IsIgnoringBatteryOptimizations(ctx))
        {
            try
            {
                StartActivity(new Intent(Android.Provider.Settings.ActionRequestIgnoreBatteryOptimizations, pkgUri));
                return;
            }
            catch (ActivityNotFoundException)
            {
                // Some OEM ROMs do not expose the direct exemption dialog; fall back below.
            }
        }

        try
        {
            StartActivity(new Intent(Android.Provider.Settings.ActionIgnoreBatteryOptimizationSettings));
        }
        catch (ActivityNotFoundException)
        {
            try
            {
                StartActivity(new Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, pkgUri));
            }
            catch (ActivityNotFoundException)
            {
                ShowToast(L.T("请在系统设置 › 应用 › 电池中允许后台运行"));
            }
        }
    }

    private void OnExportLogClicked()
    {
        if (!IsAlive()) return;
        var logPath = Paths.DebugLog;
        if (!File.Exists(logPath))
        {
            ShowToast(L.T("暂无调试日志"));
            return;
        }

        string content;
        try
        {
            content = File.ReadAllText(logPath);
        }
        catch (Exception ex)
        {
            Log.Debug($"settings: read debug log failed ({ex.GetType().Name})");
            ShowToast(L.T("暂无调试日志"));
            return;
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            ShowToast(L.T("暂无调试日志"));
            return;
        }

        try
        {
            var fileName = $"huiyi-debug-{DateTime.Now:yyyyMMdd-HHmmss}.log";
            AndroidExportHelper.ShareTextFile(RequireContext(), fileName, content, "text/plain");
        }
        catch (Exception ex)
        {
            Log.Debug($"settings: share debug log failed ({ex.GetType().Name})");
            ShowToast(L.T("打开分享面板失败"));
        }
    }

    private async void OnUpdateClicked()
    {
        if (!IsAlive()) return;
        var updater = Model.Updates;
        if (updater.IsChecking) return;

        if (updater.Available is { } existing)
        {
            ShowUpdateDialog(existing);
            return;
        }

        var hasNew = await updater.CheckAsync(silent: false);
        if (!IsAlive()) return;

        if (hasNew && updater.Available is { } found)
        {
            ShowUpdateDialog(found);
        }
        else if (!string.IsNullOrWhiteSpace(updater.Status))
        {
            ShowToast(updater.Status);
        }
    }

    private void ShowUpdateDialog(ReleaseInfo release)
    {
        if (!IsAlive() || Activity == null) return;
        activeDialog?.Dismiss();
        activeDialog = AndroidUpdateDialog.Show(Activity, Model.Updates, release, Model.Ui);
    }

    private void OnGitHubClicked()
    {
        if (!IsAlive()) return;
        try
        {
            StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(ReleaseCheck.RepoUrl)));
        }
        catch (ActivityNotFoundException)
        {
            ShowToast(L.T("无法打开浏览器"));
        }
    }

    // MARK: Helpers

    private void ShowChoiceDialog(
        string title,
        IReadOnlyList<(string Value, string Label)> choices,
        string currentValue,
        Action<string> onSelected)
    {
        if (!IsAlive()) return;
        var labels = choices.Select(c => c.Label).ToArray();
        var selectedIndex = -1;
        for (var i = 0; i < choices.Count; i++)
        {
            if (string.Equals(choices[i].Value, currentValue, StringComparison.Ordinal))
            {
                selectedIndex = i;
                break;
            }
        }

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(RequireContext())
            .SetTitle(title)!
            .SetSingleChoiceItems(labels, selectedIndex, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < choices.Count)
                    onSelected(choices[args.Which].Value);
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private static bool IsIgnoringBatteryOptimizations(Context ctx)
    {
        try
        {
            var pm = ctx.GetSystemService(Context.PowerService) as PowerManager;
            return pm != null && pm.IsIgnoringBatteryOptimizations(ctx.PackageName);
        }
        catch
        {
            return false;
        }
    }

    private static (string Text, int Fg, int Bg) FormatAiBadge(AiClient ai)
    {
        if (ai.Current == null) return (L.T("未设置"), ColorMuted, ColorGround);
        return ai.State switch
        {
            AiClient.KeyState.Ok => (L.F("可用 · {0:0.0}s", ai.CheckSeconds), ColorOnAir, ColorOnAirSoft),
            AiClient.KeyState.Checking => (L.T("验证中…"), ColorPrimary, ColorPrimarySoft),
            AiClient.KeyState.Invalid => (L.T("Key 无效"), ColorDanger, ColorDangerSoft),
            AiClient.KeyState.Unreachable => (L.T("无法连接"), ColorWarn, ColorWarnSoft),
            AiClient.KeyState.None => (L.T("缺少 Key"), ColorWarn, ColorWarnSoft),
            _ => (L.T("尚未验证"), ColorMuted, ColorGround),
        };
    }

    private static (string Text, int Fg, int Bg) FormatSyncBadge(SyncSettings cfg, SyncStatus st)
    {
        if (!cfg.Enabled) return (L.T("未开启"), ColorMuted, ColorGround);
        return st.State switch
        {
            SyncState.Syncing => (L.T("同步中…"), ColorPrimary, ColorPrimarySoft),
            SyncState.Succeeded => (L.T("已同步"), ColorOnAir, ColorOnAirSoft),
            SyncState.Failed => (L.T("同步异常"), ColorWarn, ColorWarnSoft),
            _ => (L.T("已开启"), ColorOnAir, ColorOnAirSoft),
        };
    }

    private static void ApplyBadge(TextView badge, string text, int fg, int bg, float dp)
    {
        badge.Text = text;
        badge.SetTextColor(new Color(fg));
        badge.Background = LiveNotesViewBuilder.MakeRounded(bg, 8 * dp);
    }

    private static string UiLanguageLabel(string code) => code switch
    {
        "zh-CN" => "简体中文",
        "zh-TW" => "繁體中文",
        "en" => "English",
        "ja" => "日本語",
        "ko" => "한국어",
        _ => L.T("跟随系统"),
    };

    /// The picked translation source by name; an AI service shows as "{Name} · {Model}", and the old
    /// plain "ai" choice as the default service. Anything unknown is treated as auto, as translation does.
    private static string MachineTranslatorLabel(AppSettings settings, string id)
    {
        if (id == MachineTranslators.Ai)
            return settings.ActiveProvider() is { } active ? AiSourceLabel(active) : L.T("自动（推荐）");
        if (settings.SelectedTranslationProvider() is { } picked) return AiSourceLabel(picked);
        return MachineTranslators.ById(id) is { } e ? L.T(e.Name) : L.T("自动（推荐）");
    }

    private static string SilenceModeLabel(MeetingEndWatch.Silence mode) => mode switch
    {
        MeetingEndWatch.Silence.End => L.T("直接结束"),
        MeetingEndWatch.Silence.Off => L.T("不处理"),
        _ => L.T("先提醒再结束"),
    };

    private void ShowToast(string message)
    {
        if (!IsAlive() || string.IsNullOrWhiteSpace(message)) return;
        Toast.MakeText(RequireContext(), message, ToastLength.Short)?.Show();
    }
}
