using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Runtime;
using Android.Util;
using Android.Views;
using Android.Widget;
using AndroidX.Activity;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;
using HuiYi.App.Core;
using HuiYi.Localization;
using HuiYi.Speech;

namespace HuiYi.App.UI;

/// 3-step first-run wizard: welcome and privacy -> on-device model download -> optional AI setup.
[Register("io.github.lingyichen.huiyi.UI.SetupActivity")]
public sealed class SetupActivity : AppCompatActivity
{
    private const string StateStep = "setup_step";
    private const string StatePreset = "setup_preset";
    private const int TotalSteps = 3;

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private TextView? headerTitle;
    private TextView? stepBadge;
    private LinearProgressIndicator? stepProgress;
    private View? pageWelcome;
    private View? pageModels;
    private View? pageAi;

    private TextView? welcomeBrandTitle;
    private TextView? welcomeTagline;
    private TextView? privacyTitle;
    private TextView? privacyBody1;
    private TextView? privacyBody2;

    private TextView? modelsTitle;
    private TextView? modelsSizeDesc;
    private TextView? modelsDesc;
    private LinearLayout? setupModelChoices;
    private View? setupLocalDownloadCard;
    private View? setupRemoteCard;
    private LinearLayout? setupRemoteContainer;
    private RemoteAsrFormView? setupRemoteForm;
    private TextView? setupRemoteStatusText;
    private MaterialButton? setupRemoteTestBtn;
    private MaterialButton? setupRemoteSaveBtn;
    private TextView? modelsRecommendHint;
    private LinearProgressIndicator? modelsProgress;
    private TextView? modelsStatusText;
    private TextView? modelsDetailText;
    private TextView? modelsMirrorTitle;
    private TextView? modelsMirrorSub;
    private MaterialSwitch? modelsMirrorSwitch;
    private MaterialButton? modelsStartBtn;
    private MaterialButton? modelsCancelBtn;

    private TextView? aiTitle;
    private TextView? aiSubtitle;
    private TextInputLayout? aiPresetLayout;
    private TextInputEditText? aiPresetInput;
    private TextView? aiPresetHint;
    private TextInputLayout? aiUrlLayout;
    private TextInputEditText? aiUrlInput;
    private TextInputLayout? aiModelLayout;
    private MaterialAutoCompleteTextView? aiModelInput;
    private TextView? aiModelHint;
    private MaterialButton? aiFetchModelsBtn;
    private TextInputLayout? aiKeyLayout;
    private TextInputEditText? aiKeyInput;
    private TextView? aiKeyHint;
    private MaterialButton? aiGetKeyBtn;
    private TextView? aiPrivacyNote;
    private MaterialButton? aiTestSaveBtn;
    private TextView? aiStatusText;

    private MaterialButton? backBtn;
    private MaterialButton? skipBtn;
    private MaterialButton? primaryBtn;

    private int currentStep;
    private string selectedPresetId = "ucloud";
    private bool isDownloading;
    private bool selectingRemote;
    private bool isRemoteBusy;
    private bool suppressMirrorEvent;
    private bool wasCanceled;
    private string? downloadError;
    private long lastDoneBytes;
    private long lastProgressUiTick;
    private bool isCheckingAi;
    private bool isFetchingModels;
    private string? transientAiError;
    private string? transientModelHint;
    private CancellationTokenSource? downloadCts;
    private StepBackCallback? backCallback;
    private AndroidX.AppCompat.App.AlertDialog? activeDialog;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_setup);

        BindViews();
        SetupInsets();

        backCallback = new StepBackCallback(this);
        OnBackPressedDispatcher.AddCallback(this, backCallback);

        if (savedInstanceState != null)
        {
            currentStep = Math.Clamp(savedInstanceState.GetInt(StateStep, 0), 0, TotalSteps - 1);
            selectedPresetId = savedInstanceState.GetString(StatePreset) ?? ResolveInitialPresetId();
        }
        else
        {
            selectedPresetId = ResolveInitialPresetId();
            if (Model.Settings.OnboardingDone && !Model.ModelsReady) currentStep = 1;
        }

        LoadPresetIntoEditor(ProviderPreset.Find(selectedPresetId), preserveInputs: false);
        WireEvents();

        L.Changed += OnLanguageChanged;
        Model.Ai.Changed += OnAiChanged;

        ApplyLocalizedCopy();
        GoToStep(currentStep);
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutInt(StateStep, currentStep);
        outState.PutString(StatePreset, selectedPresetId);
    }

    protected override void OnDestroy()
    {
        L.Changed -= OnLanguageChanged;
        Model.Ai.Changed -= OnAiChanged;
        activeDialog?.Dismiss();
        activeDialog = null;
        // Cancel only; StartModelDownloadAsync's finally block disposes the CTS after Task.Run unwinds.
        downloadCts?.Cancel();
        base.OnDestroy();
    }

    private void BindViews()
    {
        headerTitle = FindViewById<TextView>(Resource.Id.setupHeaderTitle);
        stepBadge = FindViewById<TextView>(Resource.Id.setupStepBadge);
        stepProgress = FindViewById<LinearProgressIndicator>(Resource.Id.setupStepProgress);
        pageWelcome = FindViewById<View>(Resource.Id.setupPageWelcome);
        pageModels = FindViewById<View>(Resource.Id.setupPageModels);
        pageAi = FindViewById<View>(Resource.Id.setupPageAi);

        welcomeBrandTitle = FindViewById<TextView>(Resource.Id.welcomeBrandTitle);
        welcomeTagline = FindViewById<TextView>(Resource.Id.welcomeTagline);
        privacyTitle = FindViewById<TextView>(Resource.Id.privacyTitle);
        privacyBody1 = FindViewById<TextView>(Resource.Id.privacyBody1);
        privacyBody2 = FindViewById<TextView>(Resource.Id.privacyBody2);

        modelsTitle = FindViewById<TextView>(Resource.Id.modelsTitle);
        modelsSizeDesc = FindViewById<TextView>(Resource.Id.modelsSizeDesc);
        modelsDesc = FindViewById<TextView>(Resource.Id.modelsDesc);
        setupModelChoices = FindViewById<LinearLayout>(Resource.Id.setupModelChoices);
        setupLocalDownloadCard = FindViewById<View>(Resource.Id.setupLocalDownloadCard);
        setupRemoteCard = FindViewById<View>(Resource.Id.setupRemoteCard);
        setupRemoteContainer = FindViewById<LinearLayout>(Resource.Id.setupRemoteContainer);
        modelsRecommendHint = FindViewById<TextView>(Resource.Id.modelsRecommendHint);
        selectingRemote = Model.Settings.UseRemoteAsr;
        BuildSetupRemoteCard();
        modelsProgress = FindViewById<LinearProgressIndicator>(Resource.Id.modelsProgress);
        modelsStatusText = FindViewById<TextView>(Resource.Id.modelsStatusText);
        modelsDetailText = FindViewById<TextView>(Resource.Id.modelsDetailText);
        modelsMirrorTitle = FindViewById<TextView>(Resource.Id.modelsMirrorTitle);
        modelsMirrorSub = FindViewById<TextView>(Resource.Id.modelsMirrorSub);
        modelsMirrorSwitch = FindViewById<MaterialSwitch>(Resource.Id.modelsMirrorSwitch);
        modelsStartBtn = FindViewById<MaterialButton>(Resource.Id.modelsStartBtn);
        modelsCancelBtn = FindViewById<MaterialButton>(Resource.Id.modelsCancelBtn);

        aiTitle = FindViewById<TextView>(Resource.Id.aiTitle);
        aiSubtitle = FindViewById<TextView>(Resource.Id.aiSubtitle);
        aiPresetLayout = FindViewById<TextInputLayout>(Resource.Id.aiPresetLayout);
        aiPresetInput = FindViewById<TextInputEditText>(Resource.Id.aiPresetInput);
        aiPresetHint = FindViewById<TextView>(Resource.Id.aiPresetHint);
        aiUrlLayout = FindViewById<TextInputLayout>(Resource.Id.aiUrlLayout);
        aiUrlInput = FindViewById<TextInputEditText>(Resource.Id.aiUrlInput);
        aiModelLayout = FindViewById<TextInputLayout>(Resource.Id.aiModelLayout);
        aiModelInput = FindViewById<MaterialAutoCompleteTextView>(Resource.Id.aiModelInput);
        aiModelHint = FindViewById<TextView>(Resource.Id.aiModelHint);
        aiFetchModelsBtn = FindViewById<MaterialButton>(Resource.Id.aiFetchModelsBtn);
        aiKeyLayout = FindViewById<TextInputLayout>(Resource.Id.aiKeyLayout);
        aiKeyInput = FindViewById<TextInputEditText>(Resource.Id.aiKeyInput);
        aiKeyHint = FindViewById<TextView>(Resource.Id.aiKeyHint);
        aiGetKeyBtn = FindViewById<MaterialButton>(Resource.Id.aiGetKeyBtn);
        aiPrivacyNote = FindViewById<TextView>(Resource.Id.aiPrivacyNote);
        aiTestSaveBtn = FindViewById<MaterialButton>(Resource.Id.aiTestSaveBtn);
        aiStatusText = FindViewById<TextView>(Resource.Id.aiStatusText);

        backBtn = FindViewById<MaterialButton>(Resource.Id.setupBackBtn);
        skipBtn = FindViewById<MaterialButton>(Resource.Id.setupSkipBtn);
        primaryBtn = FindViewById<MaterialButton>(Resource.Id.setupPrimaryBtn);

        if (stepBadge != null)
        {
            var dp = TypedValue.ApplyDimension(ComplexUnitType.Dip, 1, Resources!.DisplayMetrics!);
            var badgeBg = new GradientDrawable();
            badgeBg.SetColor(AppColors.PrimarySoft(this));
            badgeBg.SetCornerRadius(12f * dp);
            stepBadge.Background = badgeBg;
        }
    }

    private void SetupInsets()
    {
        var root = FindViewById<View>(Resource.Id.setupRoot);
        var topBar = FindViewById<View>(Resource.Id.setupTopBar);
        var scroll = FindViewById<View>(Resource.Id.setupScroll);
        var bottomBar = FindViewById<View>(Resource.Id.setupBottomBar);

        if (root != null)
        {
            ViewCompat.SetOnApplyWindowInsetsListener(root, new SetupInsetsListener(topBar, scroll, bottomBar));
            ViewCompat.RequestApplyInsets(root);
        }
    }

    private void WireEvents()
    {
        if (modelsStartBtn != null) modelsStartBtn.Click += (_, _) => _ = StartModelDownloadAsync();
        if (modelsCancelBtn != null) modelsCancelBtn.Click += (_, _) => CancelModelDownload();
        if (modelsMirrorSwitch != null)
        {
            modelsMirrorSwitch.CheckedChange += (_, args) =>
            {
                if (suppressMirrorEvent) return;
                Model.Settings.ChinaMirror = args.IsChecked;
                Model.SaveSettings();
            };
        }
        if (aiPresetInput != null) aiPresetInput.Click += (_, _) => ShowPresetPicker();
        if (aiFetchModelsBtn != null) aiFetchModelsBtn.Click += (_, _) => _ = FetchModelsAsync();
        if (aiGetKeyBtn != null) aiGetKeyBtn.Click += (_, _) => OpenKeyUrl();
        if (aiTestSaveBtn != null) aiTestSaveBtn.Click += (_, _) => _ = SaveAndTestAiAsync();
        if (backBtn != null) backBtn.Click += (_, _) => GoToStep(currentStep - 1);
        if (skipBtn != null) skipBtn.Click += (_, _) => FinishOnboarding();
        if (primaryBtn != null) primaryBtn.Click += (_, _) => OnPrimaryClicked();
    }

    private void OnLanguageChanged() => Model.Ui(ApplyLocalizedCopy);

    private void OnAiChanged() => Model.Ui(() =>
    {
        if (IsDestroyed || IsFinishing) return;
        RenderAiSection();
        UpdateNavigation();
    });

    private void ApplyLocalizedCopy()
    {
        if (IsDestroyed || IsFinishing) return;

        if (headerTitle != null) headerTitle.Text = L.F("{0} · 开始使用", Brand.Name);
        if (welcomeBrandTitle != null) welcomeBrandTitle.Text = Brand.Name;
        if (welcomeTagline != null) welcomeTagline.Text = Brand.Tagline;
        if (privacyTitle != null) privacyTitle.Text = L.T("本机识别，隐私优先");
        if (privacyBody1 != null) privacyBody1.Text = L.T("语音识别与声纹区分全部在本机完成，会议录音只保存在你的手机里，绝不上传。");
        if (privacyBody2 != null) privacyBody2.Text = L.T("支持中文、英语、日语、韩语、粤语，配合免费翻译源即可实时看双语字幕与记录。");

        if (modelsTitle != null) modelsTitle.Text = L.T("选择本机语音识别模型");
        if (modelsSizeDesc != null) modelsSizeDesc.Text = L.F("约 {0:0} MB · 可随时在设置中切换或增删模型", Model.Models.TotalBytesFor(Model.ActiveAsrModel) / 1_000_000.0);
        if (modelsDesc != null) modelsDesc.Text = L.T("包含 SenseVoice 语音识别、Silero VAD 语音检测与 3D-Speaker 声纹模型，全部校验 SHA-256。");
        if (modelsRecommendHint != null) modelsRecommendHint.Text = L.T("推荐：日常中/英/日/韩/粤会议请优先用 SenseVoice（标点全、速度最快）；遇到俄语、德语、法语等小语种时再切到 Whisper。");
        if (modelsMirrorTitle != null) modelsMirrorTitle.Text = L.T("中国加速通道");
        if (modelsMirrorSub != null) modelsMirrorSub.Text = L.T("优先通过国内镜像高速下载模型，失败时自动回退官方源");
        if (modelsCancelBtn != null) modelsCancelBtn.Text = L.T("取消");

        if (aiTitle != null) aiTitle.Text = L.T("接入一个大模型");
        if (aiSubtitle != null) aiSubtitle.Text = L.T("不接大模型也能正常用字幕、免费翻译和会议记录。接入后可自动生成纪要，人名和术语也更准。");
        if (aiPresetLayout != null) aiPresetLayout.Hint = L.T("平台");
        if (aiUrlLayout != null) aiUrlLayout.Hint = "Base URL";
        if (aiModelLayout != null) aiModelLayout.Hint = L.T("模型");
        if (aiFetchModelsBtn != null) aiFetchModelsBtn.Text = L.T("获取模型列表");
        if (aiKeyLayout != null) aiKeyLayout.Hint = "API Key";
        if (aiPrivacyNote != null) aiPrivacyNote.Text = L.T("API Key 仅用 Android Keystore 加密保存于本机，绝不写入配置或日志。");
        if (aiTestSaveBtn != null) aiTestSaveBtn.Text = L.T("保存并验证");

        if (backBtn != null) backBtn.Text = L.T("上一步");
        if (skipBtn != null) skipBtn.Text = L.T("稍后设置，立即开始");

        RenderModelSection();
        RenderAiSection();
        UpdateNavigation();
    }

    private void GoToStep(int step)
    {
        currentStep = Math.Clamp(step, 0, TotalSteps - 1);

        if (pageWelcome != null) pageWelcome.Visibility = currentStep == 0 ? ViewStates.Visible : ViewStates.Gone;
        if (pageModels != null) pageModels.Visibility = currentStep == 1 ? ViewStates.Visible : ViewStates.Gone;
        if (pageAi != null) pageAi.Visibility = currentStep == 2 ? ViewStates.Visible : ViewStates.Gone;

        if (stepBadge != null) stepBadge.Text = L.F("第 {0} / {1} 步", currentStep + 1, TotalSteps);
        if (stepProgress != null)
        {
            stepProgress.Max = TotalSteps;
            stepProgress.Progress = currentStep + 1;
        }

        RenderModelSection();
        RenderAiSection();
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        if (backCallback != null) backCallback.Enabled = currentStep > 0;
        if (backBtn != null)
        {
            backBtn.Visibility = currentStep > 0 ? ViewStates.Visible : ViewStates.Gone;
            backBtn.Enabled = !isDownloading;
        }

        if (currentStep == 0)
        {
            if (skipBtn != null) skipBtn.Visibility = ViewStates.Gone;
            if (primaryBtn != null)
            {
                primaryBtn.Visibility = ViewStates.Visible;
                primaryBtn.Enabled = true;
                primaryBtn.Text = L.T("下一步");
            }
        }
        else if (currentStep == 1)
        {
            if (skipBtn != null) skipBtn.Visibility = ViewStates.Gone;
            if (primaryBtn != null)
            {
                primaryBtn.Visibility = ViewStates.Visible;
                primaryBtn.Enabled = Model.ModelsReady;
                primaryBtn.Text = L.T("下一步");
            }
        }
        else
        {
            var aiReady = Model.Ai.State == AiClient.KeyState.Ok;
            if (skipBtn != null) skipBtn.Visibility = aiReady ? ViewStates.Gone : ViewStates.Visible;
            if (primaryBtn != null)
            {
                primaryBtn.Visibility = aiReady ? ViewStates.Visible : ViewStates.Gone;
                primaryBtn.Enabled = true;
                primaryBtn.Text = L.T("完成");
            }
        }
    }

    private void OnPrimaryClicked()
    {
        if (currentStep < TotalSteps - 1)
        {
            if (currentStep == 1 && !Model.ModelsReady) return;
            GoToStep(currentStep + 1);
            return;
        }
        FinishOnboarding();
    }

    private void FinishOnboarding()
    {
        Model.Settings.OnboardingDone = true;
        Model.SaveSettings();
        Log.Debug($"setup: onboarding done models={(Model.ModelsReady ? "ready" : "missing")} ai={Model.Ai.State}");
        SetResult(Result.Ok);
        Finish();
    }

    // MARK: Step 2 - On-device Models

    private long GetVerifiedBytes() => Model.Models.VerifiedBytesFor(Model.ActiveAsrModel);

    private void BuildSetupRemoteCard()
    {
        if (setupRemoteContainer == null) return;
        setupRemoteContainer.RemoveAllViews();
        var dp = TypedValue.ApplyDimension(ComplexUnitType.Dip, 1, Resources!.DisplayMetrics!);
        int Dp(float v) => (int)Math.Round(v * dp);

        setupRemoteForm = new RemoteAsrFormView(this, Model.Settings.RemoteAsr, showFallbackSwitch: false, showPrivacyHint: true);
        setupRemoteContainer.AddView(setupRemoteForm.Root);

        setupRemoteStatusText = new TextView(this)
        {
            TextSize = 12.5f,
            Visibility = ViewStates.Gone,
        };
        var stLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        stLp.SetMargins(0, Dp(8), 0, Dp(4));
        setupRemoteStatusText.LayoutParameters = stLp;
        setupRemoteContainer.AddView(setupRemoteStatusText);

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical | GravityFlags.End);
        var rLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        rLp.SetMargins(0, Dp(10), 0, 0);
        row.LayoutParameters = rLp;

        setupRemoteTestBtn = new MaterialButton(this)
        {
            Text = L.T("测试连接"),
            TextSize = 13f,
        };
        setupRemoteTestBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(AppColors.PrimarySoft(this)));
        setupRemoteTestBtn.SetTextColor(new Color(AppColors.Primary(this)));
        setupRemoteTestBtn.CornerRadius = Dp(10);
        var tbLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        tbLp.SetMargins(0, 0, Dp(8), 0);
        setupRemoteTestBtn.LayoutParameters = tbLp;
        setupRemoteTestBtn.Click += async (_, _) => await TestSetupRemoteAsync();
        row.AddView(setupRemoteTestBtn);

        setupRemoteSaveBtn = new MaterialButton(this)
        {
            Text = L.T("保存并启用"),
            TextSize = 13f,
        };
        setupRemoteSaveBtn.BackgroundTintList = Android.Content.Res.ColorStateList.ValueOf(new Color(AppColors.Primary(this)));
        setupRemoteSaveBtn.SetTextColor(Color.White);
        setupRemoteSaveBtn.CornerRadius = Dp(10);
        setupRemoteSaveBtn.Click += async (_, _) => await SaveSetupRemoteAsync();
        row.AddView(setupRemoteSaveBtn);

        setupRemoteContainer.AddView(row);
    }

    private async Task TestSetupRemoteAsync()
    {
        if (isRemoteBusy || setupRemoteForm == null || setupRemoteStatusText == null) return;
        isRemoteBusy = true;
        if (setupRemoteTestBtn != null) setupRemoteTestBtn.Enabled = false;
        if (setupRemoteSaveBtn != null) setupRemoteSaveBtn.Enabled = false;
        setupRemoteStatusText.Visibility = ViewStates.Visible;
        setupRemoteStatusText.SetTextColor(new Color(AppColors.Muted(this)));
        setupRemoteStatusText.Text = L.T("正在测试连接…");
        try
        {
            var res = await RemoteAsrRecognizer.TestConnectionAsync(setupRemoteForm.CollectSettings(), setupRemoteForm.EffectiveApiKey());
            if (IsDestroyed || IsFinishing) return;
            setupRemoteStatusText.SetTextColor(new Color(res.Ok ? AppColors.OnAir(this) : AppColors.Danger(this)));
            setupRemoteStatusText.Text = res.Message;
        }
        finally
        {
            isRemoteBusy = false;
            if (!IsDestroyed && !IsFinishing)
            {
                if (setupRemoteTestBtn != null) setupRemoteTestBtn.Enabled = true;
                if (setupRemoteSaveBtn != null) setupRemoteSaveBtn.Enabled = true;
            }
        }
    }

    private async Task SaveSetupRemoteAsync()
    {
        if (isRemoteBusy || setupRemoteForm == null || setupRemoteStatusText == null) return;
        var cfg = setupRemoteForm.CollectSettings();
        if (!cfg.HasValidEndpoint())
        {
            setupRemoteStatusText.Visibility = ViewStates.Visible;
            setupRemoteStatusText.SetTextColor(new Color(AppColors.Danger(this)));
            setupRemoteStatusText.Text = L.T("请输入有效的远程 ASR 接口地址");
            return;
        }
        var preset = RemoteAsrPresets.Find(cfg.Provider);
        if (preset.RequiresKey && string.IsNullOrWhiteSpace(setupRemoteForm.EffectiveApiKey()))
        {
            setupRemoteStatusText.Visibility = ViewStates.Visible;
            setupRemoteStatusText.SetTextColor(new Color(AppColors.Danger(this)));
            setupRemoteStatusText.Text = L.T("请先填写远程 ASR 的 API Key");
            return;
        }

        isRemoteBusy = true;
        if (setupRemoteTestBtn != null) setupRemoteTestBtn.Enabled = false;
        if (setupRemoteSaveBtn != null) setupRemoteSaveBtn.Enabled = false;
        setupRemoteStatusText.Visibility = ViewStates.Visible;
        setupRemoteStatusText.SetTextColor(new Color(AppColors.Muted(this)));
        setupRemoteStatusText.Text = Model.Models.IsVadReady
            ? L.T("正在保存并应用…")
            : L.T("正在下载轻量语音检测模型（约 1.8 MB）…");
        try
        {
            var typed = setupRemoteForm.TypedApiKey;
            var touchKey = setupRemoteForm.KeyDirty && (typed.Length > 0 || !preset.RequiresKey);
            var ok = await Model.ApplyRemoteAsrSettingsAsync(useRemote: true, cfg, typed, apiKeyTouched: touchKey);
            if (IsDestroyed || IsFinishing) return;
            if (ok)
            {
                setupRemoteForm.ClearTypedKeyAfterSave();
                setupRemoteStatusText.SetTextColor(new Color(AppColors.OnAir(this)));
                setupRemoteStatusText.Text = L.T("✓ 远程已就绪");
            }
            else
            {
                setupRemoteStatusText.SetTextColor(new Color(AppColors.Danger(this)));
                setupRemoteStatusText.Text = L.T("下载语音检测模型失败，请检查网络后重试");
            }
        }
        finally
        {
            isRemoteBusy = false;
            if (!IsDestroyed && !IsFinishing)
            {
                if (setupRemoteTestBtn != null) setupRemoteTestBtn.Enabled = true;
                if (setupRemoteSaveBtn != null) setupRemoteSaveBtn.Enabled = true;
                RenderModelSection();
                UpdateNavigation();
            }
        }
    }

    private void RenderModelChoices(AsrModel active)
    {
        if (setupModelChoices == null) return;
        setupModelChoices.RemoveAllViews();
        var dp = TypedValue.ApplyDimension(ComplexUnitType.Dip, 1, Resources!.DisplayMetrics!);
        int Dp(float v) => (int)Math.Round(v * dp);

        void AddChoiceCard(string titleText, string descText, bool selected, string badgeText, Action onClick)
        {
            var card = new LinearLayout(this)
            {
                Orientation = Orientation.Horizontal,
                Clickable = !isDownloading,
                Focusable = !isDownloading,
            };
            card.SetGravity(GravityFlags.CenterVertical);
            var bg = new GradientDrawable();
            bg.SetColor(selected ? AppColors.PrimarySoft(this) : AppColors.Surface(this));
            bg.SetCornerRadius(12f * dp);
            bg.SetStroke(Dp(selected ? 1.5f : 1f), new Color(selected ? AppColors.Primary(this) : AppColors.Line(this)));
            card.Background = bg;
            card.SetPadding(Dp(14), Dp(11), Dp(14), Dp(11));
            var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            lp.SetMargins(0, 0, 0, Dp(8));
            card.LayoutParameters = lp;

            var radio = new View(this);
            var rBg = new GradientDrawable();
            rBg.SetShape(ShapeType.Oval);
            rBg.SetColor(AppColors.Surface(this));
            rBg.SetStroke(Dp(selected ? 4.5f : 1.5f), new Color(selected ? AppColors.Primary(this) : AppColors.LineStrong(this)));
            radio.Background = rBg;
            var rLp = new LinearLayout.LayoutParams(Dp(16), Dp(16));
            rLp.SetMargins(0, 0, Dp(12), 0);
            radio.LayoutParameters = rLp;
            card.AddView(radio);

            var col = new LinearLayout(this) { Orientation = Orientation.Vertical };
            col.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
            var title = new TextView(this) { Text = titleText, TextSize = 14.5f };
            title.SetTextColor(new Color(AppColors.Ink(this)));
            title.SetTypeface(null, TypefaceStyle.Bold);
            col.AddView(title);

            var desc = new TextView(this) { Text = descText, TextSize = 12f };
            desc.SetTextColor(new Color(AppColors.Muted(this)));
            var dLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            dLp.SetMargins(0, Dp(2), 0, 0);
            desc.LayoutParameters = dLp;
            col.AddView(desc);
            card.AddView(col);

            if (!string.IsNullOrEmpty(badgeText))
            {
                var badge = new TextView(this) { Text = badgeText, TextSize = 11.5f };
                badge.SetTextColor(new Color(AppColors.OnAir(this)));
                badge.SetTypeface(null, TypefaceStyle.Bold);
                var bLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
                bLp.SetMargins(Dp(8), 0, 0, 0);
                badge.LayoutParameters = bLp;
                card.AddView(badge);
            }

            card.Click += (_, _) => onClick();
            setupModelChoices.AddView(card);
        }

        foreach (var info in AsrModels.All)
        {
            var selected = !selectingRemote && info.Model == active;
            var installed = Model.Models.IsReady(info.Model);
            var picked = info.Model;
            AddChoiceCard(
                L.T(info.NameKey),
                L.T(info.DescKey),
                selected,
                installed ? L.T("✓ 模型已就绪") : "",
                () =>
                {
                    if (isDownloading || (!selectingRemote && picked == Model.ActiveAsrModel)) return;
                    selectingRemote = false;
                    wasCanceled = false;
                    downloadError = null;
                    _ = SelectSetupModelAsync(picked);
                });
        }

        var remoteReady = Model.Settings.UseRemoteAsr && Model.ModelsReady;
        AddChoiceCard(
            L.T("远程 ASR（低 CPU · 云端或自建）"),
            L.T("支持 DeepSeek ASR、硅基流动、Groq 及自建服务 · 仅需下载约 1.8 MB 语音检测"),
            selectingRemote,
            remoteReady ? L.T("✓ 远程已就绪") : "",
            () =>
            {
                if (isDownloading || selectingRemote) return;
                selectingRemote = true;
                RenderModelSection();
                UpdateNavigation();
            });
    }

    private async Task SelectSetupModelAsync(AsrModel picked)
    {
        await Model.SwitchAsrModelAsync(picked);
        if (IsDestroyed || IsFinishing) return;
        RenderModelSection();
        UpdateNavigation();
    }

    private void RenderModelSection()
    {
        if (modelsProgress == null || modelsStatusText == null || modelsDetailText == null
            || modelsStartBtn == null || modelsCancelBtn == null)
        {
            return;
        }

        var active = Model.ActiveAsrModel;
        var activeInfo = AsrModels.InfoOf(active);
        var totalBytes = Model.Models.TotalBytesFor(active);
        var ready = Model.Models.IsReady(active);
        var verified = ready ? totalBytes : GetVerifiedBytes();
        if (modelsSizeDesc != null)
        {
            modelsSizeDesc.Text = selectingRemote
                ? L.T("仅需约 1.8 MB 轻量语音检测 · 极低 CPU 占用 · 可随时在设置中切回本地")
                : L.F("约 {0:0} MB · 可随时在设置中切换或增删模型", totalBytes / 1_000_000.0);
        }
        if (modelsRecommendHint != null)
            modelsRecommendHint.Visibility = selectingRemote ? ViewStates.Gone : ViewStates.Visible;
        if (setupLocalDownloadCard != null)
            setupLocalDownloadCard.Visibility = selectingRemote ? ViewStates.Gone : ViewStates.Visible;
        if (setupRemoteCard != null)
            setupRemoteCard.Visibility = selectingRemote ? ViewStates.Visible : ViewStates.Gone;
        RenderModelChoices(active);
        if (selectingRemote) return;

        if (modelsMirrorSwitch != null)
        {
            suppressMirrorEvent = true;
            modelsMirrorSwitch.Checked = Model.Settings.ChinaMirror;
            modelsMirrorSwitch.Enabled = !isDownloading;
            suppressMirrorEvent = false;
        }

        if (ready)
        {
            modelsProgress.SetIndicatorColor(AppColors.OnAir(this));
            modelsProgress.Progress = 1000;
            modelsStatusText.Text = L.T("✓ 模型已就绪");
            modelsStatusText.SetTextColor(new Color(AppColors.OnAir(this)));
            modelsDetailText.Text = L.F("当前模型：{0}", L.T(activeInfo.NameKey));
            modelsStartBtn.Visibility = ViewStates.Gone;
            modelsCancelBtn.Visibility = ViewStates.Gone;
        }
        else if (isDownloading)
        {
            var done = Math.Max(Volatile.Read(ref lastDoneBytes), verified);
            var permille = totalBytes > 0 ? (int)Math.Clamp(done * 1000L / totalBytes, 0, 1000) : 0;
            modelsProgress.SetIndicatorColor(AppColors.Primary(this));
            modelsProgress.Progress = permille;
            modelsStatusText.Text = L.F("已下载 {0:0.0} / {1:0.0} MB", done / 1_000_000.0, totalBytes / 1_000_000.0);
            modelsStatusText.SetTextColor(new Color(AppColors.Ink(this)));
            modelsDetailText.Text = L.T("下载完成后才能继续");
            modelsStartBtn.Visibility = ViewStates.Gone;
            modelsCancelBtn.Visibility = ViewStates.Visible;
        }
        else
        {
            var permille = totalBytes > 0 ? (int)Math.Clamp(verified * 1000L / totalBytes, 0, 1000) : 0;
            modelsProgress.Progress = permille;

            if (downloadError != null)
            {
                modelsProgress.SetIndicatorColor(AppColors.Warn(this));
                modelsStatusText.Text = L.T("下载失败：") + downloadError;
                modelsStatusText.SetTextColor(new Color(AppColors.Warn(this)));
            }
            else if (wasCanceled)
            {
                modelsProgress.SetIndicatorColor(AppColors.Primary(this));
                modelsStatusText.Text = L.T("已取消下载，可随时继续");
                modelsStatusText.SetTextColor(new Color(AppColors.Muted(this)));
            }
            else if (verified > 0)
            {
                modelsProgress.SetIndicatorColor(AppColors.Primary(this));
                modelsStatusText.Text = L.F("已下载 {0:0.0} / {1:0.0} MB", verified / 1_000_000.0, totalBytes / 1_000_000.0);
                modelsStatusText.SetTextColor(new Color(AppColors.Ink(this)));
            }
            else
            {
                modelsProgress.SetIndicatorColor(AppColors.Primary(this));
                modelsStatusText.Text = L.T("尚未下载");
                modelsStatusText.SetTextColor(new Color(AppColors.Ink(this)));
            }

            modelsDetailText.Text = verified > 0
                ? L.F("已下载 {0:0.0} / {1:0.0} MB", verified / 1_000_000.0, totalBytes / 1_000_000.0) + " · " + L.T("下载完成后才能继续")
                : L.T("下载完成后才能继续");
            modelsStartBtn.Text = wasCanceled || downloadError != null || verified > 0
                ? L.T("重试")
                : L.T("开始下载");
            modelsStartBtn.Visibility = ViewStates.Visible;
            modelsCancelBtn.Visibility = ViewStates.Gone;
        }
    }

    private async Task StartModelDownloadAsync()
    {
        var target = Model.ActiveAsrModel;
        if (isDownloading || Model.Models.IsReady(target)) return;

        var cts = new CancellationTokenSource();
        downloadCts = cts;
        var ct = cts.Token;

        isDownloading = true;
        wasCanceled = false;
        downloadError = null;
        Volatile.Write(ref lastDoneBytes, GetVerifiedBytes());
        lastProgressUiTick = 0;
        if (modelsCancelBtn != null) modelsCancelBtn.Enabled = true;

        Log.Debug($"setup: model download started ({AsrModels.IdOf(target)})");
        RenderModelSection();
        UpdateNavigation();

        var progress = new InlineProgress<(long Done, long Total)>(report =>
        {
            Volatile.Write(ref lastDoneBytes, report.Done);
            var now = System.Environment.TickCount64;
            if (report.Done < report.Total && now - Interlocked.Read(ref lastProgressUiTick) < 80)
                return;
            Interlocked.Exchange(ref lastProgressUiTick, now);
            Model.Ui(() =>
            {
                if (IsDestroyed || IsFinishing || !isDownloading) return;
                RenderModelSection();
            });
        });

        try
        {
            var preferChina = Model.Settings.ChinaMirror;
            await Task.Run(() => Model.Models.Download(target, progress, ct, preferChina));
            Log.Debug($"setup: model download completed ({AsrModels.IdOf(target)})");
            await Model.SwitchAsrModelAsync(target);
        }
        catch (System.OperationCanceledException)
        {
            wasCanceled = true;
            Log.Debug("setup: model download canceled");
        }
        catch (Exception e)
        {
            downloadError = e.InnerException?.Message ?? e.Message;
            Log.Debug($"setup: model download failed ({e.GetType().Name})");
        }
        finally
        {
            isDownloading = false;
            if (ReferenceEquals(downloadCts, cts)) downloadCts = null;
            cts.Dispose();
        }

        if (IsDestroyed || IsFinishing) return;
        RenderModelSection();
        UpdateNavigation();
    }

    private void CancelModelDownload()
    {
        if (!isDownloading) return;
        if (modelsCancelBtn != null) modelsCancelBtn.Enabled = false;
        downloadCts?.Cancel();
    }

    // MARK: Step 3 - Optional AI Setup

    private string ResolveInitialPresetId() =>
        Model.Settings.ActiveProvider()?.Preset ?? "ucloud";

    private ProviderPreset SelectedPreset => ProviderPreset.Find(selectedPresetId);

    private void ShowPresetPicker()
    {
        if (isCheckingAi || isFetchingModels) return;
        var presets = ProviderPreset.All;
        var names = presets.Select(p => L.T(p.Name)).ToArray();
        var checkedIndex = Array.FindIndex(presets, p => p.Id == selectedPresetId);
        if (checkedIndex < 0) checkedIndex = 0;

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("选择平台"))!
            .SetSingleChoiceItems(names, checkedIndex, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < presets.Length)
                {
                    var chosen = presets[args.Which];
                    selectedPresetId = chosen.Id;
                    transientAiError = null;
                    transientModelHint = null;
                    LoadPresetIntoEditor(chosen, preserveInputs: false);
                    RenderAiSection();
                }
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void LoadPresetIntoEditor(ProviderPreset preset, bool preserveInputs)
    {
        selectedPresetId = preset.Id;
        if (aiPresetInput != null) aiPresetInput.Text = L.T(preset.Name);

        if (!preserveInputs)
        {
            var existing = Model.Settings.Providers.FirstOrDefault(p => p.Preset == preset.Id);
            if (aiUrlInput != null)
            {
                aiUrlInput.Text = existing?.BaseUrl is { Length: > 0 } u ? u : preset.BaseUrl;
            }
            if (aiModelInput != null)
            {
                var modelName = existing?.Model is { Length: > 0 } m
                    ? m
                    : preset.Models.FirstOrDefault() ?? "";
                aiModelInput.SetText(modelName, false);
            }
            if (aiKeyInput != null) aiKeyInput.Text = "";
        }

        UpdateModelAdapter(preset.Models);
    }

    private void UpdateModelAdapter(IEnumerable<string> models)
    {
        if (aiModelInput == null) return;
        var list = models.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToArray();
        var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleDropDownItem1Line, list);
        aiModelInput.Adapter = adapter;
    }

    private void RenderAiSection()
    {
        var preset = SelectedPreset;
        if (aiPresetInput != null) aiPresetInput.Text = L.T(preset.Name);

        if (aiPresetHint != null)
        {
            var hint = preset.Hint != null ? L.T(preset.Hint) : "";
            aiPresetHint.Text = hint;
            aiPresetHint.Visibility = hint.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
        }

        var existing = Model.Settings.Providers.FirstOrDefault(p => p.Preset == preset.Id);
        var savedKey = existing != null ? AIKey.Read(existing.Id) : null;

        if (aiKeyHint != null)
        {
            aiKeyHint.Text = preset.KeyOptional
                ? L.T("这个服务不需要 key")
                : savedKey != null
                    ? L.F("已保存 {0}，留空则不修改", AIKey.Masked(savedKey))
                    : L.T("还没有填写");
        }

        if (aiGetKeyBtn != null)
        {
            aiGetKeyBtn.Visibility = preset.KeyUrl.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
            aiGetKeyBtn.Text = preset.KeyOptional ? L.T("打开服务官网 ↗") : L.T("去申请 key ↗");
        }

        if (aiModelHint != null)
        {
            if (transientModelHint != null)
            {
                aiModelHint.Text = transientModelHint;
                aiModelHint.SetTextColor(new Color(AppColors.Warn(this)));
            }
            else
            {
                aiModelHint.Text = preset.Models.Length > 0
                    ? L.T("可以从列表里选，也可以直接输入模型名")
                    : L.T("直接输入模型名，或先填 key 再获取列表");
                aiModelHint.SetTextColor(new Color(AppColors.Muted(this)));
            }
        }

        if (aiPresetInput != null) aiPresetInput.Enabled = !isCheckingAi && !isFetchingModels;
        if (aiTestSaveBtn != null) aiTestSaveBtn.Enabled = !isCheckingAi && !isFetchingModels;
        if (aiFetchModelsBtn != null) aiFetchModelsBtn.Enabled = !isCheckingAi && !isFetchingModels;

        RenderAiStatus(preset);
    }

    private void RenderAiStatus(ProviderPreset preset)
    {
        if (aiStatusText == null) return;

        if (transientAiError != null)
        {
            aiStatusText.Text = transientAiError;
            aiStatusText.SetTextColor(new Color(AppColors.Warn(this)));
            aiStatusText.Visibility = ViewStates.Visible;
            return;
        }

        var ai = Model.Ai;
        if (ai.Current?.Preset != preset.Id)
        {
            aiStatusText.Visibility = ViewStates.Gone;
            return;
        }

        string? message = ai.State switch
        {
            AiClient.KeyState.Checking => L.T("验证中…"),
            AiClient.KeyState.Ok => L.F("✓ {0} 可用 · 响应 {1:0.0} 秒", ai.Describe, ai.CheckSeconds),
            AiClient.KeyState.Invalid => L.T("这个 key 不可用"),
            AiClient.KeyState.Unreachable => ai.CheckError ?? L.T("暂时连不上，请检查网络"),
            AiClient.KeyState.Unchecked => L.T("已保存"),
            _ => null,
        };

        if (string.IsNullOrEmpty(message))
        {
            aiStatusText.Visibility = ViewStates.Gone;
            return;
        }

        var color = ai.State switch
        {
            AiClient.KeyState.Ok => AppColors.OnAir(this),
            AiClient.KeyState.Invalid or AiClient.KeyState.Unreachable => AppColors.Warn(this),
            _ => AppColors.Muted(this),
        };
        aiStatusText.Text = message;
        aiStatusText.SetTextColor(new Color(color));
        aiStatusText.Visibility = ViewStates.Visible;
    }

    private bool TryReadBaseUrl(ProviderPreset preset, out string normalizedUrl)
    {
        var rawUrl = aiUrlInput?.Text?.Trim() ?? "";
        if (rawUrl.Length == 0 && preset.BaseUrl.Length > 0) rawUrl = preset.BaseUrl;
        normalizedUrl = preset.NormalizeBaseUrl(rawUrl).TrimEnd('/');

        if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            transientAiError = L.T("Base URL 不对，应该像 https://api.example.com/v1");
            RenderAiSection();
            return false;
        }

        if (aiUrlInput != null) aiUrlInput.Text = normalizedUrl;
        return true;
    }

    private bool TryApplyEditorToProvider()
    {
        transientAiError = null;
        transientModelHint = null;

        var preset = SelectedPreset;
        if (!TryReadBaseUrl(preset, out var normalizedUrl)) return false;

        var modelName = aiModelInput?.Text?.Trim() ?? "";
        if (modelName.Length == 0)
        {
            transientModelHint = L.T("请先选择或输入一个模型");
            RenderAiSection();
            return false;
        }

        var target = Model.Settings.Providers.FirstOrDefault(p => p.Preset == preset.Id);
        var isNew = target == null;
        target ??= preset.Create();

        var enteredKey = aiKeyInput?.Text?.Trim() ?? "";
        var hasExistingKey = !isNew && AIKey.Read(target.Id) != null;
        if (!preset.KeyOptional && enteredKey.Length == 0 && !hasExistingKey)
        {
            transientAiError = L.F("{0}：还没有填写 API key", L.T(preset.Name));
            RenderAiSection();
            return false;
        }

        target.Preset = preset.Id;
        if (string.IsNullOrWhiteSpace(target.Name)) target.Name = preset.Name;
        target.BaseUrl = normalizedUrl;
        target.Model = modelName;

        if (isNew) Model.Settings.Providers.Add(target);

        if (enteredKey.Length > 0)
        {
            if (!AIKey.Save(target.Id, enteredKey))
            {
                if (isNew) Model.Settings.Providers.Remove(target);
                transientAiError = L.T("密钥保存失败，请重试");
                RenderAiSection();
                return false;
            }
            if (aiKeyInput != null) aiKeyInput.Text = "";
        }

        Model.Settings.ActiveProviderId = target.Id;
        Model.SaveSettings();
        return true;
    }

    private async Task SaveAndTestAiAsync()
    {
        if (isCheckingAi || isFetchingModels) return;
        if (!TryApplyEditorToProvider()) return;

        isCheckingAi = true;
        Model.Ai.Refresh();
        RenderAiSection();

        try
        {
            await Model.Ai.Check();
            Log.Debug($"setup: ai check -> {Model.Ai.State}");
        }
        finally
        {
            isCheckingAi = false;
        }

        if (IsDestroyed || IsFinishing) return;
        RenderAiSection();
        UpdateNavigation();
    }

    private async Task FetchModelsAsync()
    {
        if (isCheckingAi || isFetchingModels) return;

        transientAiError = null;
        transientModelHint = null;

        var preset = SelectedPreset;
        var expectedPresetId = selectedPresetId;
        if (!TryReadBaseUrl(preset, out var normalizedUrl)) return;

        var existing = Model.Settings.Providers.FirstOrDefault(p => p.Preset == preset.Id);
        var enteredKey = aiKeyInput?.Text?.Trim() ?? "";
        const string tempProbeId = "__huiyi_setup_probe__";
        var usedTempKey = false;

        string probeId;
        if (enteredKey.Length > 0)
        {
            if (!AIKey.Save(tempProbeId, enteredKey))
            {
                transientAiError = L.T("密钥保存失败，请重试");
                RenderAiSection();
                return;
            }
            probeId = tempProbeId;
            usedTempKey = true;
        }
        else
        {
            probeId = existing?.Id ?? ("probe-" + Guid.NewGuid().ToString("N")[..6]);
        }

        var probeProvider = new AiProvider
        {
            Id = probeId,
            Preset = preset.Id,
            Name = preset.Name,
            BaseUrl = normalizedUrl,
        };

        isFetchingModels = true;
        transientModelHint = L.T("正在获取…");
        RenderAiSection();

        try
        {
            var models = await AiClient.ListModels(probeProvider);
            if (IsDestroyed || IsFinishing) return;

            if (selectedPresetId == expectedPresetId)
            {
                UpdateModelAdapter(models);
                if (models.Count == 0)
                {
                    transientModelHint = L.T("这个服务没有返回模型，请直接输入模型名");
                }
                else
                {
                    transientModelHint = L.F("共 {0} 个模型，点击选择", models.Count);
                    ShowFetchedModelsDialog(models);
                }
            }
        }
        catch (AiException ex) when (ex.Failure == AiFailure.InvalidKey)
        {
            if (selectedPresetId == expectedPresetId)
                transientModelHint = L.T("key 不对或没有权限，请检查");
        }
        catch (AiException ex) when (ex.Failure == AiFailure.Forbidden)
        {
            if (selectedPresetId == expectedPresetId)
                transientModelHint = AiClient.FormatForbiddenError(ex.Detail);
        }
        catch
        {
            if (selectedPresetId == expectedPresetId)
                transientModelHint = L.T("这个服务不支持获取模型列表，请直接输入模型名");
        }
        finally
        {
            if (usedTempKey) AIKey.Remove(tempProbeId);
            isFetchingModels = false;
        }

        if (IsDestroyed || IsFinishing) return;
        RenderAiSection();
    }

    private void ShowFetchedModelsDialog(List<string> models)
    {
        var items = models.ToArray();
        var currentModel = aiModelInput?.Text?.Trim() ?? "";
        var selected = Array.IndexOf(items, currentModel);

        activeDialog?.Dismiss();
        activeDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("选择模型"))!
            .SetSingleChoiceItems(items, selected, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < items.Length && aiModelInput != null)
                {
                    aiModelInput.SetText(items[args.Which], false);
                    transientModelHint = null;
                    RenderAiSection();
                }
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void OpenKeyUrl()
    {
        var url = SelectedPreset.KeyUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url)));
        }
        catch
        {
            Log.Debug("setup: no browser available for key url");
        }
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed class StepBackCallback(SetupActivity owner) : OnBackPressedCallback(false)
    {
        public override void HandleOnBackPressed()
        {
            if (owner.currentStep > 0)
            {
                if (owner.isDownloading) owner.CancelModelDownload();
                owner.GoToStep(owner.currentStep - 1);
            }
        }
    }

    private sealed class SetupInsetsListener(View? topBar, View? scroll, View? bottomBar)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly int topPadTop = topBar?.PaddingTop ?? 0;
        private readonly int topPadLeft = topBar?.PaddingLeft ?? 0;
        private readonly int topPadRight = topBar?.PaddingRight ?? 0;
        private readonly int topPadBottom = topBar?.PaddingBottom ?? 0;

        private readonly int scrollPadLeft = scroll?.PaddingLeft ?? 0;
        private readonly int scrollPadRight = scroll?.PaddingRight ?? 0;
        private readonly int scrollPadTop = scroll?.PaddingTop ?? 0;
        private readonly int scrollPadBottom = scroll?.PaddingBottom ?? 0;

        private readonly int bottomPadLeft = bottomBar?.PaddingLeft ?? 0;
        private readonly int bottomPadRight = bottomBar?.PaddingRight ?? 0;
        private readonly int bottomPadTop = bottomBar?.PaddingTop ?? 0;
        private readonly int bottomPadBottom = bottomBar?.PaddingBottom ?? 0;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            var ime = insets.GetInsets(WindowInsetsCompat.Type.Ime());
            if (bars == null) return insets;

            topBar?.SetPadding(
                topPadLeft + bars.Left,
                topPadTop + bars.Top,
                topPadRight + bars.Right,
                topPadBottom);

            scroll?.SetPadding(
                scrollPadLeft + bars.Left,
                scrollPadTop,
                scrollPadRight + bars.Right,
                scrollPadBottom);

            var bottomInset = Math.Max(bars.Bottom, ime?.Bottom ?? 0);
            bottomBar?.SetPadding(
                bottomPadLeft + bars.Left,
                bottomPadTop,
                bottomPadRight + bars.Right,
                bottomPadBottom + bottomInset);

            return insets;
        }
    }
}
