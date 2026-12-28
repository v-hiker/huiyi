using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;
using HuiYi.App.Core;
using HuiYi.Localization;
using ColorStateList = Android.Content.Res.ColorStateList;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Manages configured OpenAI-compatible AI providers, encrypted API keys, model discovery, and live verification.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.AiProvidersActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.AiProvidersActivity")]
public sealed class AiProvidersActivity : AppCompatActivity
{
    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorFaint => AppColors.Faint();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorOnAirSoft => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorWarnSoft => AppColors.WarnSoft();
    private static int ColorDanger => AppColors.Danger();
    private static int ColorDangerSoft => AppColors.DangerSoft();
    private static int ColorDangerStroke => AppColors.DangerBorder();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    public static Intent CreateIntent(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Intent(context, typeof(AiProvidersActivity));
    }

    private ImageButton? backBtn;
    private TextView? titleText;
    private MaterialButton? addBtn;
    private ScrollView? scrollView;
    private TextView? currentHeader;
    private TextView? statusText;
    private TextView? descText;
    private TextView? privacyNote;
    private LinearLayout? listContainer;

    private AndroidX.AppCompat.App.AlertDialog? editorDialog;
    private AndroidX.AppCompat.App.AlertDialog? subDialog;

    private bool isStarted;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_ai_providers);

        BindViews();
        SetupInsets();
        ConfigureStatusBar();
        WireEvents();
    }

    protected override void OnStart()
    {
        base.OnStart();
        isStarted = true;
        SubscribeEvents(true);
        RefreshAll();
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (isStarted) RefreshAll();
    }

    protected override void OnStop()
    {
        isStarted = false;
        SubscribeEvents(false);
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        SubscribeEvents(false);
        subDialog?.Dismiss();
        subDialog = null;
        editorDialog?.Dismiss();
        editorDialog = null;
        base.OnDestroy();
    }

    private void BindViews()
    {
        backBtn = FindViewById<ImageButton>(Resource.Id.aiProvidersBackBtn);
        titleText = FindViewById<TextView>(Resource.Id.aiProvidersTitleText);
        addBtn = FindViewById<MaterialButton>(Resource.Id.aiProvidersAddBtn);
        scrollView = FindViewById<ScrollView>(Resource.Id.aiProvidersScroll);
        currentHeader = FindViewById<TextView>(Resource.Id.aiProvidersCurrentHeader);
        statusText = FindViewById<TextView>(Resource.Id.aiProvidersStatusText);
        descText = FindViewById<TextView>(Resource.Id.aiProvidersDescText);
        privacyNote = FindViewById<TextView>(Resource.Id.aiProvidersPrivacyNote);
        listContainer = FindViewById<LinearLayout>(Resource.Id.aiProvidersListContainer);
    }

    private void SetupInsets()
    {
        var root = FindViewById<View>(Resource.Id.aiProvidersRoot);
        var topBar = FindViewById<View>(Resource.Id.aiProvidersTopBar);
        if (root == null) return;

        ViewCompat.SetOnApplyWindowInsetsListener(root, new ProvidersInsetsListener(topBar, scrollView));
        ViewCompat.RequestApplyInsets(root);
    }

    private void ConfigureStatusBar() => AppColors.ApplyStatusBar(this);

    private void WireEvents()
    {
        if (backBtn != null) backBtn.Click += (_, _) => Finish();
        if (addBtn != null) addBtn.Click += (_, _) => ShowProviderEditorDialog(existing: null);
    }

    private void SubscribeEvents(bool subscribe)
    {
        if (subscribe)
        {
            L.Changed += OnLanguageChanged;
            Model.StateChanged += OnModelStateChanged;
        }
        else
        {
            L.Changed -= OnLanguageChanged;
            Model.StateChanged -= OnModelStateChanged;
        }
    }

    private void OnLanguageChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private void OnModelStateChanged() => Model.Ui(() =>
    {
        if (IsAlive()) RefreshAll();
    });

    private bool IsAlive() => isStarted && !IsDestroyed && !IsFinishing;

    private void RefreshAll()
    {
        if (IsDestroyed || IsFinishing) return;
        RenderLocalizedCopy();
        RenderSummary();
        RenderProviderList();
    }

    private void RenderLocalizedCopy()
    {
        if (backBtn != null) backBtn.ContentDescription = L.T("返回");
        if (titleText != null) titleText.Text = L.T("AI 服务");
        if (addBtn != null) addBtn.Text = L.T("＋ 添加服务");
        if (currentHeader != null) currentHeader.Text = L.T("当前使用");
        if (descText != null)
            descText.Text = L.T("用于会议纪要、整句翻译和识别发言人姓名。可以添加多个，随时切换；不设置也能用，只是没有 AI 纪要，整句翻译改用免费翻译。");
        if (privacyNote != null)
            privacyNote.Text = L.T("API Key 仅用 Android Keystore 加密保存于本机，绝不写入配置或日志。");
    }

    private void RenderSummary()
    {
        if (statusText == null) return;
        var ai = Model.Ai;
        var (text, color) = FormatAiSummary(ai);
        statusText.Text = text;
        statusText.SetTextColor(new Color(color));
    }

    private static (string Text, int Color) FormatAiSummary(AiClient ai)
    {
        if (ai.Current == null)
            return (L.T("未设置：添加一个 AI 服务后即可生成纪要"), ColorMuted);

        return ai.State switch
        {
            AiClient.KeyState.None => (L.F("{0}：还没有填写 API key", ai.Current.Name), ColorWarn),
            AiClient.KeyState.Checking => (L.F("正在验证 {0}…", ai.Describe), ColorPrimary),
            AiClient.KeyState.Ok => (L.F("✓ {0} 可用 · 响应 {1:0.0} 秒", ai.Describe, ai.CheckSeconds), ColorOnAir),
            AiClient.KeyState.Invalid => (L.F("{0}：key 不可用，请检查后重新填写", ai.Current.Name), ColorDanger),
            AiClient.KeyState.Unreachable => ($"{ai.Current.Name}：{ai.CheckError ?? L.T("暂时连不上，请检查网络")}", ColorWarn),
            _ => (L.F("{0}（尚未验证）", ai.Describe), ColorInk),
        };
    }

    private void RenderProviderList()
    {
        if (listContainer == null) return;
        listContainer.RemoveAllViews();

        var dp = Resources!.DisplayMetrics!.Density;
        var providers = Model.Settings.Providers;
        var activeId = Model.Settings.ActiveProvider()?.Id;

        if (providers.Count == 0)
        {
            listContainer.AddView(CreateEmptyCard(dp));
            return;
        }

        foreach (var provider in providers)
            listContainer.AddView(CreateProviderCard(provider, provider.Id == activeId, dp));
    }

    private View CreateEmptyCard(float dp)
    {
        var card = new MaterialCardView(this)
        {
            Radius = 14f * dp,
            CardElevation = 0f,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = ColorLine,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));

        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(18 * dp), (int)(18 * dp), (int)(18 * dp), (int)(18 * dp));

        var title = new TextView(this)
        {
            Text = L.T("还没有添加 AI 服务"),
            TextSize = 15.5f,
        };
        title.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorInk));
        body.AddView(title);

        var hint = new TextView(this)
        {
            Text = L.T("点右上角「＋ 添加服务」接入大模型，或使用本地 Ollama。"),
            TextSize = 13f,
        };
        hint.SetTextColor(new Color(ColorMuted));
        hint.SetLineSpacing(0f, 1.35f);
        hint.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * dp),
        };
        body.AddView(hint);

        var btn = new MaterialButton(this)
        {
            Text = L.T("＋ 添加服务"),
            CornerRadius = (int)(10 * dp),
            InsetTop = 0,
            InsetBottom = 0,
        };
        btn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimary));
        btn.SetTextColor(Color.White);
        btn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(14 * dp),
        };
        btn.Click += (_, _) => ShowProviderEditorDialog(existing: null);
        body.AddView(btn);

        card.AddView(body);
        return card;
    }

    private View CreateProviderCard(AiProvider provider, bool isActive, float dp)
    {
        var card = new MaterialCardView(this)
        {
            Radius = 14f * dp,
            CardElevation = 0f,
            StrokeWidth = (int)Math.Max(1, (isActive ? 1.5f : 1f) * dp),
            StrokeColor = isActive ? ColorPrimary : ColorLine,
            Clickable = true,
            Focusable = true,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));
        card.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(10 * dp),
        };

        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(14 * dp), (int)(14 * dp), (int)(14 * dp), (int)(12 * dp));

        // Top row: RadioButton + Name + Active Badge
        var topRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        topRow.SetGravity(GravityFlags.CenterVertical);

        var radio = new Android.Widget.RadioButton(this)
        {
            Checked = isActive,
            Clickable = true,
            Focusable = false,
            ButtonTintList = ColorStateList.ValueOf(new Color(isActive ? ColorPrimary : ColorFaint)),
        };
        radio.Click += (_, _) => SelectActiveProvider(provider);
        topRow.AddView(radio);

        var infoCol = new LinearLayout(this) { Orientation = Orientation.Vertical };
        infoCol.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        {
            LeftMargin = (int)(4 * dp),
        };

        var nameRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        nameRow.SetGravity(GravityFlags.CenterVertical);

        var nameView = new TextView(this)
        {
            Text = string.IsNullOrWhiteSpace(provider.Name) ? L.T(provider.Info.Name) : provider.Name,
            TextSize = 15.5f,
        };
        nameView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        nameView.SetTextColor(new Color(ColorInk));
        nameView.SetMaxLines(1);
        nameView.Ellipsize = TextUtils.TruncateAt.End;
        nameView.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        nameRow.AddView(nameView);

        if (isActive)
        {
            var badge = MakeBadge(L.T("当前使用"), ColorPrimary, ColorPrimarySoft, dp);
            badge.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = (int)(8 * dp),
            };
            nameRow.AddView(badge);
        }

        infoCol.AddView(nameRow);

        var presetAndModel = $"{L.T(provider.Info.Name)} · {provider.Model}";
        var modelView = new TextView(this)
        {
            Text = presetAndModel,
            TextSize = 13f,
        };
        modelView.SetTextColor(new Color(ColorInk));
        modelView.SetMaxLines(1);
        modelView.Ellipsize = TextUtils.TruncateAt.End;
        modelView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(3 * dp),
        };
        infoCol.AddView(modelView);

        var urlView = new TextView(this)
        {
            Text = provider.BaseUrl,
            TextSize = 12f,
        };
        urlView.SetTextColor(new Color(ColorMuted));
        urlView.SetMaxLines(1);
        urlView.Ellipsize = TextUtils.TruncateAt.End;
        urlView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(2 * dp),
        };
        infoCol.AddView(urlView);

        var savedKey = AIKey.Read(provider.Id);
        var keyText = savedKey != null
            ? L.F("已保存：{0}", AIKey.Masked(savedKey))
            : provider.Info.KeyOptional
                ? L.T("这个服务不需要 key")
                : L.T("还没有填写");
        var keyColor = savedKey == null && !provider.Info.KeyOptional ? ColorWarn : ColorMuted;
        var keyView = new TextView(this)
        {
            Text = keyText,
            TextSize = 12f,
        };
        keyView.SetTextColor(new Color(keyColor));
        keyView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(3 * dp),
        };
        infoCol.AddView(keyView);

        if (isActive)
        {
            var (badgeText, badgeFg, badgeBg) = FormatAiStateBadge(Model.Ai);
            var stateBadge = MakeBadge(badgeText, badgeFg, badgeBg, dp);
            stateBadge.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(6 * dp),
            };
            infoCol.AddView(stateBadge);
        }

        topRow.AddView(infoCol);
        body.AddView(topRow);

        // Action row: Edit & Delete
        var actionRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        actionRow.SetGravity(GravityFlags.End | GravityFlags.CenterVertical);
        actionRow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };

        var editBtn = MakeActionButton(L.T("编辑"), ColorPrimary, ColorLine, dp);
        editBtn.Click += (_, _) => ShowProviderEditorDialog(provider);
        actionRow.AddView(editBtn);

        var deleteBtn = MakeActionButton(L.T("删除"), ColorDanger, ColorDangerStroke, dp);
        deleteBtn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(8 * dp),
        };
        deleteBtn.Click += (_, _) => ConfirmDeleteProvider(provider);
        actionRow.AddView(deleteBtn);

        body.AddView(actionRow);

        card.AddView(body);
        card.Click += (_, _) => SelectActiveProvider(provider);
        return card;
    }

    private static (string Text, int Fg, int Bg) FormatAiStateBadge(AiClient ai)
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

    private void SelectActiveProvider(AiProvider provider)
    {
        var activeId = Model.Settings.ActiveProvider()?.Id;
        if (provider.Id == activeId) return;

        Model.Settings.ActiveProviderId = provider.Id;
        Model.SaveSettings();
        Model.Ai.Refresh();
        ShowToast(L.F("已切换到 {0}", provider.Name));

        if (Model.Ai.HasKey)
            _ = RunActiveAiCheckAsync();
    }

    private async Task RunActiveAiCheckAsync()
    {
        try
        {
            await Task.Run(() => Model.Ai.Check());
            Log.Debug($"ai providers: active check -> {Model.Ai.State}");
        }
        catch (Exception ex)
        {
            Log.Debug($"ai providers: active check error ({ex.GetType().Name})");
        }
    }

    private void ConfirmDeleteProvider(AiProvider provider)
    {
        subDialog?.Dismiss();
        var detail = L.T("这个 AI 服务和它的 API key 会一起删除。");
        if (MachineTranslators.AiSourceServiceId(Model.Settings.MachineTranslator) == provider.Id)
            detail += "\n\n" + L.T("删除后，翻译源将切换为自动。");
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.F("删除「{0}」？", provider.Name))!
            .SetMessage(detail)!
            .SetPositiveButton(L.T("删除"), (_, _) =>
            {
                AIKey.Remove(provider.Id);
                Model.Settings.Providers.RemoveAll(p => p.Id == provider.Id);
                if (Model.Settings.ActiveProviderId == provider.Id)
                    Model.Settings.ActiveProviderId = Model.Settings.Providers.FirstOrDefault()?.Id;
                Model.SaveSettings();
                Model.Ai.Refresh();
                Log.Debug($"ai providers: deleted preset={provider.Preset}");
                ShowToast(L.T("已删除服务"));
                if (Model.Ai.HasKey)
                    _ = RunActiveAiCheckAsync();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();

        subDialog = dialog;
        dialog?.GetButton((int)DialogButtonType.Positive)?.SetTextColor(new Color(ColorDanger));
    }

    // MARK: Add / Edit Provider Dialog

    private void ShowProviderEditorDialog(AiProvider? existing)
    {
        subDialog?.Dismiss();
        subDialog = null;
        editorDialog?.Dismiss();
        editorDialog = null;

        var view = LayoutInflater.Inflate(Resource.Layout.dialog_ai_provider, null)!;
        var presetLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerPresetLayout)!;
        var presetInput = view.FindViewById<TextInputEditText>(Resource.Id.providerPresetInput)!;
        var presetHint = view.FindViewById<TextView>(Resource.Id.providerPresetHint)!;
        var nameLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerNameLayout)!;
        var nameInput = view.FindViewById<TextInputEditText>(Resource.Id.providerNameInput)!;
        var urlLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerUrlLayout)!;
        var urlInput = view.FindViewById<TextInputEditText>(Resource.Id.providerUrlInput)!;
        var modelLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerModelLayout)!;
        var modelInput = view.FindViewById<MaterialAutoCompleteTextView>(Resource.Id.providerModelInput)!;
        var modelHint = view.FindViewById<TextView>(Resource.Id.providerModelHint)!;
        var fetchModelsBtn = view.FindViewById<MaterialButton>(Resource.Id.providerFetchModelsBtn)!;
        var keyLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerKeyLayout)!;
        var keyInput = view.FindViewById<TextInputEditText>(Resource.Id.providerKeyInput)!;
        var keyHint = view.FindViewById<TextView>(Resource.Id.providerKeyHint)!;
        var clearKeyBtn = view.FindViewById<MaterialButton>(Resource.Id.providerClearKeyBtn)!;
        var getKeyBtn = view.FindViewById<MaterialButton>(Resource.Id.providerGetKeyBtn)!;
        var headersLayout = view.FindViewById<TextInputLayout>(Resource.Id.providerHeadersLayout)!;
        var headersInput = view.FindViewById<TextInputEditText>(Resource.Id.providerHeadersInput)!;
        var activeLabel = view.FindViewById<TextView>(Resource.Id.providerActiveLabel)!;
        var activeSwitch = view.FindViewById<MaterialSwitch>(Resource.Id.providerActiveSwitch)!;
        var dialogPrivacy = view.FindViewById<TextView>(Resource.Id.providerPrivacyNote)!;
        var dialogStatus = view.FindViewById<TextView>(Resource.Id.providerDialogStatus)!;

        presetLayout.Hint = L.T("平台");
        nameLayout.Hint = L.T("名称");
        urlLayout.Hint = "Base URL";
        modelLayout.Hint = L.T("模型");
        fetchModelsBtn.Text = L.T("获取模型列表");
        keyLayout.Hint = "API Key";
        headersLayout.Hint = L.T("自定义请求头");
        headersLayout.HelperText = L.T("每行一条，格式为 名称: 值（可选，用于兼容服务）");
        clearKeyBtn.Text = L.T("清除 Key");
        activeLabel.Text = L.T("设为当前使用");
        dialogPrivacy.Text = L.T("API Key 仅用 Android Keystore 加密保存于本机，绝不写入配置或日志。");

        var isNew = existing == null;
        var currentActiveId = Model.Settings.ActiveProvider()?.Id;
        var draftPresetId = existing?.Preset ?? "ucloud";
        var nameManuallyEdited = !isNew;
        var clearSavedKey = false;
        var isBusy = false;
        var suppressFieldEvents = true;
        string? customModelHint = null;

        var initialPreset = ProviderPreset.Find(draftPresetId);
        nameInput.Text = existing?.Name ?? L.T(initialPreset.Name);
        urlInput.Text = existing?.BaseUrl ?? initialPreset.BaseUrl;
        modelInput.SetText(existing?.Model ?? initialPreset.Models.FirstOrDefault() ?? "", false);
        // Never prefill plaintext API key into the input field.
        keyInput.Text = "";
        headersInput.Text = existing?.CustomHeaders ?? "";

        var isFirstProvider = Model.Settings.Providers.Count == 0;
        var isAlreadyActive = existing?.Id == currentActiveId;
        var isOnlyExisting = Model.Settings.Providers.Count == 1 && !isNew;
        activeSwitch.Checked = isNew || isAlreadyActive || isFirstProvider;
        activeSwitch.Enabled = !(isFirstProvider || isAlreadyActive || isOnlyExisting);
        suppressFieldEvents = false;

        void UpdateModelAdapter(IEnumerable<string> models)
        {
            var items = models.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToArray();
            modelInput.Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleDropDownItem1Line, items);
        }

        void SyncKeyUi(ProviderPreset preset)
        {
            var savedKey = existing != null && !clearSavedKey ? AIKey.Read(existing.Id) : null;
            // Show only the masked value as placeholder/hint, never plaintext in EditText.
            keyLayout.PlaceholderText = savedKey != null ? AIKey.Masked(savedKey) : "";

            if (clearSavedKey)
            {
                keyHint.Text = L.T("保存后将清除已存的 API Key");
                keyHint.SetTextColor(new Color(ColorWarn));
            }
            else if (savedKey != null)
            {
                keyHint.Text = L.F("已保存 {0}，留空则不修改", AIKey.Masked(savedKey));
                keyHint.SetTextColor(new Color(ColorMuted));
            }
            else if (preset.KeyOptional)
            {
                keyHint.Text = L.T("这个服务不需要 key");
                keyHint.SetTextColor(new Color(ColorMuted));
            }
            else
            {
                keyHint.Text = L.T("还没有填写");
                keyHint.SetTextColor(new Color(ColorMuted));
            }

            clearKeyBtn.Visibility = preset.KeyOptional && savedKey != null && !clearSavedKey
                ? ViewStates.Visible
                : ViewStates.Gone;

            getKeyBtn.Visibility = preset.KeyUrl.Length > 0 ? ViewStates.Visible : ViewStates.Gone;
            getKeyBtn.Text = preset.KeyOptional ? L.T("打开服务官网 ↗") : L.T("去申请 key ↗");
        }

        void SyncPresetUi(bool applyDefaults, ProviderPreset? previousPreset)
        {
            var preset = ProviderPreset.Find(draftPresetId);
            presetInput.Text = L.T(preset.Name);

            var hintText = preset.Hint != null ? L.T(preset.Hint) : "";
            presetHint.Text = hintText;
            presetHint.Visibility = hintText.Length > 0 ? ViewStates.Visible : ViewStates.Gone;

            urlLayout.HelperText = preset.Id == "ollama"
                ? L.T("局域网示例：http://192.168.1.100:11434（保存时自动补全 /v1）")
                : null;

            if (applyDefaults)
            {
                suppressFieldEvents = true;
                if (isNew && !nameManuallyEdited)
                    nameInput.Text = L.T(preset.Name);
                if (preset.BaseUrl.Length > 0 || previousPreset?.Id != "custom")
                    urlInput.Text = preset.BaseUrl;
                modelInput.SetText(preset.Models.FirstOrDefault() ?? "", false);
                customModelHint = null;
                urlLayout.Error = null;
                modelLayout.Error = null;
                keyLayout.Error = null;
                suppressFieldEvents = false;
            }

            UpdateModelAdapter(preset.Models);

            if (customModelHint != null)
            {
                modelHint.Text = customModelHint;
                modelHint.SetTextColor(new Color(ColorWarn));
            }
            else
            {
                modelHint.Text = preset.Models.Length > 0
                    ? L.T("可以从列表里选，也可以直接输入模型名")
                    : L.T("直接输入模型名，或先填 key 再获取列表");
                modelHint.SetTextColor(new Color(ColorMuted));
            }

            SyncKeyUi(preset);
        }

        void SetBusyState(bool busy, AndroidX.AppCompat.App.AlertDialog dialog)
        {
            isBusy = busy;
            fetchModelsBtn.Enabled = !busy;
            presetInput.Enabled = !busy;
            clearKeyBtn.Enabled = !busy;
            if (dialog.GetButton((int)DialogButtonType.Positive) is { } posBtn)
                posBtn.Enabled = !busy;
        }

        SyncPresetUi(applyDefaults: false, previousPreset: null);

        nameInput.TextChanged += (_, _) =>
        {
            if (suppressFieldEvents) return;
            nameManuallyEdited = !string.IsNullOrWhiteSpace(nameInput.Text);
        };

        urlInput.TextChanged += (_, _) =>
        {
            if (suppressFieldEvents) return;
            urlLayout.Error = null;
        };

        modelInput.TextChanged += (_, _) =>
        {
            if (suppressFieldEvents) return;
            modelLayout.Error = null;
            customModelHint = null;
        };

        keyInput.TextChanged += (_, _) =>
        {
            if (suppressFieldEvents) return;
            keyLayout.Error = null;
            if (!string.IsNullOrEmpty(keyInput.Text) && clearSavedKey)
            {
                clearSavedKey = false;
                SyncKeyUi(ProviderPreset.Find(draftPresetId));
            }
        };

        presetInput.Click += (_, _) =>
        {
            if (isBusy) return;
            ShowPresetPickerDialog(draftPresetId, chosen =>
            {
                var prev = ProviderPreset.Find(draftPresetId);
                draftPresetId = chosen.Id;
                clearSavedKey = false;
                dialogStatus.Visibility = ViewStates.Gone;
                SyncPresetUi(applyDefaults: true, previousPreset: prev);
            });
        };

        clearKeyBtn.Click += (_, _) =>
        {
            clearSavedKey = true;
            suppressFieldEvents = true;
            keyInput.Text = "";
            suppressFieldEvents = false;
            SyncKeyUi(ProviderPreset.Find(draftPresetId));
        };

        getKeyBtn.Click += (_, _) =>
        {
            var url = ProviderPreset.Find(draftPresetId).KeyUrl;
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url)));
            }
            catch
            {
                Log.Debug("ai providers: no browser available for key url");
            }
        };

        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(isNew ? L.T("添加 AI 服务") : L.T("编辑 AI 服务"))!
            .SetView(view)!
            .SetPositiveButton(L.T("保存并验证"), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Create()!;

        dialog.Show();
        editorDialog = dialog;

        fetchModelsBtn.Click += async (_, _) =>
        {
            if (isBusy) return;
            var preset = ProviderPreset.Find(draftPresetId);
            var rawUrl = urlInput.Text?.Trim() ?? "";
            if (rawUrl.Length == 0 && preset.BaseUrl.Length > 0) rawUrl = preset.BaseUrl;
            var normalizedUrl = preset.NormalizeBaseUrl(rawUrl).TrimEnd('/');
            if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                urlLayout.Error = L.T("Base URL 不对，应该像 https://api.example.com/v1");
                return;
            }
            urlLayout.Error = null;
            suppressFieldEvents = true;
            urlInput.Text = normalizedUrl;
            suppressFieldEvents = false;

            var enteredKey = keyInput.Text?.Trim() ?? "";
            var tempProbeId = "__huiyi_provider_probe_" + Guid.NewGuid().ToString("N")[..8];
            var usedTempKey = false;
            string probeId;
            if (enteredKey.Length > 0)
            {
                if (!AIKey.Save(tempProbeId, enteredKey))
                {
                    keyLayout.Error = L.T("密钥保存失败，请重试");
                    return;
                }
                probeId = tempProbeId;
                usedTempKey = true;
            }
            else if (existing != null && !clearSavedKey)
            {
                probeId = existing.Id;
            }
            else
            {
                probeId = "probe-" + Guid.NewGuid().ToString("N")[..6];
            }

            var probeProvider = new AiProvider
            {
                Id = probeId,
                Preset = preset.Id,
                Name = preset.Name,
                BaseUrl = normalizedUrl,
                CustomHeaders = string.IsNullOrWhiteSpace(headersInput.Text) ? null : headersInput.Text.Trim(),
            };

            SetBusyState(true, dialog);
            customModelHint = L.T("正在获取…");
            modelHint.Text = customModelHint;
            modelHint.SetTextColor(new Color(ColorMuted));

            try
            {
                var models = await Task.Run(() => AiClient.ListModels(probeProvider));
                if (IsDestroyed || IsFinishing || !dialog.IsShowing) return;

                UpdateModelAdapter(models);
                if (models.Count == 0)
                {
                    customModelHint = L.T("这个服务没有返回模型，请直接输入模型名");
                    modelHint.Text = customModelHint;
                    modelHint.SetTextColor(new Color(ColorWarn));
                }
                else
                {
                    customModelHint = L.F("共 {0} 个模型，点击选择", models.Count);
                    modelHint.Text = customModelHint;
                    modelHint.SetTextColor(new Color(ColorPrimary));
                    ShowSearchableModelPickerDialog(models, modelInput.Text?.Trim() ?? "", chosenModel =>
                    {
                        suppressFieldEvents = true;
                        modelInput.SetText(chosenModel, false);
                        modelLayout.Error = null;
                        customModelHint = null;
                        suppressFieldEvents = false;
                        modelHint.Text = preset.Models.Length > 0
                            ? L.T("可以从列表里选，也可以直接输入模型名")
                            : L.T("直接输入模型名，或先填 key 再获取列表");
                        modelHint.SetTextColor(new Color(ColorMuted));
                    });
                }
            }
            catch (AiException ex) when (ex.Failure == AiFailure.InvalidKey)
            {
                if (!IsDestroyed && !IsFinishing && dialog.IsShowing)
                {
                    customModelHint = L.T("key 不对或没有权限，请检查");
                    modelHint.Text = customModelHint;
                    modelHint.SetTextColor(new Color(ColorWarn));
                }
            }
            catch (AiException ex) when (ex.Failure == AiFailure.Forbidden)
            {
                if (!IsDestroyed && !IsFinishing && dialog.IsShowing)
                {
                    customModelHint = AiClient.FormatForbiddenError(ex.Detail);
                    modelHint.Text = customModelHint;
                    modelHint.SetTextColor(new Color(ColorWarn));
                }
            }
            catch
            {
                if (!IsDestroyed && !IsFinishing && dialog.IsShowing)
                {
                    customModelHint = L.T("这个服务不支持获取模型列表，请直接输入模型名");
                    modelHint.Text = customModelHint;
                    modelHint.SetTextColor(new Color(ColorWarn));
                }
            }
            finally
            {
                if (usedTempKey) AIKey.Remove(tempProbeId);
                if (!IsDestroyed && !IsFinishing && dialog.IsShowing)
                    SetBusyState(false, dialog);
            }
        };

        var positiveBtn = dialog.GetButton((int)DialogButtonType.Positive);
        if (positiveBtn != null)
        {
            positiveBtn.Click += async (_, _) =>
            {
                if (isBusy) return;
                dialogStatus.Visibility = ViewStates.Gone;
                dialogStatus.Text = "";

                var preset = ProviderPreset.Find(draftPresetId);
                var rawUrl = urlInput.Text?.Trim() ?? "";
                if (rawUrl.Length == 0 && preset.BaseUrl.Length > 0) rawUrl = preset.BaseUrl;
                var normalizedUrl = preset.NormalizeBaseUrl(rawUrl).TrimEnd('/');

                if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                {
                    urlLayout.Error = L.T("Base URL 不对，应该像 https://api.example.com/v1");
                    return;
                }
                urlLayout.Error = null;
                suppressFieldEvents = true;
                urlInput.Text = normalizedUrl;
                suppressFieldEvents = false;

                var modelName = modelInput.Text?.Trim() ?? "";
                if (modelName.Length == 0)
                {
                    modelLayout.Error = L.T("请先选择或输入一个模型");
                    return;
                }
                modelLayout.Error = null;

                var enteredKey = keyInput.Text?.Trim() ?? "";
                var hasExistingKey = existing != null && !clearSavedKey && AIKey.Read(existing.Id) != null;
                if (!preset.KeyOptional && enteredKey.Length == 0 && !hasExistingKey)
                {
                    keyLayout.Error = L.F("{0}：还没有填写 API key", L.T(preset.Name));
                    return;
                }
                keyLayout.Error = null;

                var rawName = nameInput.Text?.Trim() ?? "";
                var resolvedName = rawName.Length > 0 ? rawName : L.T(preset.Name);

                var addingNew = existing == null;
                var target = existing ?? new AiProvider();
                target.Preset = preset.Id;
                target.Name = resolvedName;
                target.BaseUrl = normalizedUrl;
                target.Model = modelName;
                target.CustomHeaders = string.IsNullOrWhiteSpace(headersInput.Text) ? null : headersInput.Text.Trim();

                if (addingNew) Model.Settings.Providers.Add(target);

                if (enteredKey.Length > 0)
                {
                    if (!AIKey.Save(target.Id, enteredKey))
                    {
                        if (addingNew) Model.Settings.Providers.Remove(target);
                        dialogStatus.Text = L.T("密钥保存失败，请重试");
                        dialogStatus.SetTextColor(new Color(ColorDanger));
                        dialogStatus.Visibility = ViewStates.Visible;
                        return;
                    }
                    suppressFieldEvents = true;
                    keyInput.Text = "";
                    suppressFieldEvents = false;
                }
                else if (clearSavedKey)
                {
                    AIKey.Remove(target.Id);
                }

                if (Model.Settings.Providers.Count == 1 || activeSwitch.Checked)
                    Model.Settings.ActiveProviderId = target.Id;

                existing = target;
                isNew = false;
                clearSavedKey = false;

                Model.SaveSettings(target.Id);
                Model.Ai.Refresh();
                SyncKeyUi(preset);
                activeSwitch.Enabled = !(target.Id == Model.Settings.ActiveProvider()?.Id || Model.Settings.Providers.Count == 1);
                HideKeyboard(view);

                SetBusyState(true, dialog);
                dialogStatus.Text = L.T("验证中…");
                dialogStatus.SetTextColor(new Color(ColorPrimary));
                dialogStatus.Visibility = ViewStates.Visible;
                if (view is ScrollView sv1) sv1.Post(() => sv1.FullScroll(FocusSearchDirection.Down));

                AiClient.KeyState checkState;
                double checkSeconds;
                string? checkError;
                try
                {
                    if (target.Id == Model.Settings.ActiveProvider()?.Id)
                    {
                        await Task.Run(() => Model.Ai.Check());
                        checkState = Model.Ai.State;
                        checkSeconds = Model.Ai.CheckSeconds;
                        checkError = Model.Ai.CheckError;
                    }
                    else
                    {
                        var probeClient = new AiClient { Provider = () => target };
                        await Task.Run(() => probeClient.Check());
                        checkState = probeClient.State;
                        checkSeconds = probeClient.CheckSeconds;
                        checkError = probeClient.CheckError;
                        if (Model.Ai.HasKey && Model.Ai.State == AiClient.KeyState.Unchecked)
                            _ = RunActiveAiCheckAsync();
                    }
                    Log.Debug($"ai providers: saved preset={target.Preset} check={checkState}");
                }
                finally
                {
                    if (!IsDestroyed && !IsFinishing && dialog.IsShowing)
                        SetBusyState(false, dialog);
                }

                if (IsDestroyed || IsFinishing || !dialog.IsShowing) return;

                if (checkState == AiClient.KeyState.Ok)
                {
                    var okMsg = L.F("✓ {0} 可用 · 响应 {1:0.0} 秒", $"{target.Name} · {target.Model}", checkSeconds);
                    ShowToast(okMsg);
                    dialog.Dismiss();
                    if (ReferenceEquals(editorDialog, dialog)) editorDialog = null;
                    return;
                }

                var (statusMsg, statusColor) = checkState switch
                {
                    AiClient.KeyState.Invalid => (L.T("这个 key 不可用"), ColorDanger),
                    AiClient.KeyState.Unreachable => (checkError ?? L.T("暂时连不上，请检查网络"), ColorWarn),
                    AiClient.KeyState.None => (L.F("{0}：还没有填写 API key", target.Name), ColorWarn),
                    _ => (L.T("已保存"), ColorMuted),
                };

                dialogStatus.Text = statusMsg;
                dialogStatus.SetTextColor(new Color(statusColor));
                dialogStatus.Visibility = ViewStates.Visible;
                dialog.SetTitle(L.T("编辑 AI 服务"));
                if (view is ScrollView sv2) sv2.Post(() => sv2.FullScroll(FocusSearchDirection.Down));

                if (dialog.GetButton((int)DialogButtonType.Negative) is { } negBtn)
                    negBtn.Text = L.T("关闭");
            };
        }
    }

    private void ShowPresetPickerDialog(string selectedPresetId, Action<ProviderPreset> onPicked)
    {
        var presets = ProviderPreset.All;
        var names = presets.Select(p => L.T(p.Name)).ToArray();
        var checkedIndex = Array.FindIndex(presets, p => p.Id == selectedPresetId);
        if (checkedIndex < 0) checkedIndex = 0;

        subDialog?.Dismiss();
        subDialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("选择平台"))!
            .SetSingleChoiceItems(names, checkedIndex, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < presets.Length)
                    onPicked(presets[args.Which]);
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private void ShowSearchableModelPickerDialog(List<string> models, string currentModel, Action<string> onPicked)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding((int)(20 * dp), (int)(10 * dp), (int)(20 * dp), (int)(4 * dp));

        var searchInput = new TextInputEditText(this)
        {
            Hint = L.T("搜索模型"),
            TextSize = 14f,
            InputType = InputTypes.ClassText,
        };
        searchInput.SetSingleLine(true);
        searchInput.SetTextColor(new Color(ColorInk));
        searchInput.SetHintTextColor(new Color(ColorFaint));
        var searchBg = LiveNotesViewBuilder.MakeRounded(ColorGround, 10 * dp);
        searchBg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
        searchInput.Background = searchBg;
        searchInput.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
        root.AddView(searchInput);

        var countText = new TextView(this)
        {
            Text = L.F("共 {0} 个模型，点击选择", models.Count),
            TextSize = 12f,
        };
        countText.SetTextColor(new Color(ColorMuted));
        countText.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
            BottomMargin = (int)(6 * dp),
        };
        root.AddView(countText);

        var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleListItemSingleChoice, new List<string>(models));
        var listView = new Android.Widget.ListView(this)
        {
            Adapter = adapter,
            ChoiceMode = ChoiceMode.Single,
            DividerHeight = (int)Math.Max(1, dp),
        };
        var maxListHeight = Math.Max((int)(220 * dp), Resources.DisplayMetrics.HeightPixels * 45 / 100);
        listView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            maxListHeight);
        root.AddView(listView);

        void SyncSelection()
        {
            listView.ClearChoices();
            for (var i = 0; i < adapter.Count; i++)
            {
                if (string.Equals(adapter.GetItem(i), currentModel, StringComparison.Ordinal))
                {
                    listView.SetItemChecked(i, true);
                    break;
                }
            }
        }

        SyncSelection();

        searchInput.TextChanged += (_, _) =>
        {
            var q = searchInput.Text?.Trim() ?? "";
            adapter.SetNotifyOnChange(false);
            adapter.Clear();
            foreach (var m in models)
            {
                if (q.Length == 0 || m.Contains(q, StringComparison.OrdinalIgnoreCase))
                    adapter.Add(m);
            }
            listView.ClearChoices();
            adapter.NotifyDataSetChanged();
            SyncSelection();

            countText.Text = adapter.Count == 0
                ? L.T("没有匹配的模型")
                : L.F("共 {0} 个模型，点击选择", adapter.Count);
        };

        subDialog?.Dismiss();
        var picker = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("选择模型"))!
            .SetView(root)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;

        subDialog = picker;

        listView.ItemClick += (_, args) =>
        {
            if (args.Position >= 0 && args.Position < adapter.Count && adapter.GetItem(args.Position) is { } picked)
                onPicked(picked);
            picker.Dismiss();
            if (ReferenceEquals(subDialog, picker)) subDialog = null;
        };
    }

    // MARK: Helpers

    private TextView MakeBadge(string text, int fg, int bg, float dp)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = 11f,
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(new Color(fg));
        tv.Background = LiveNotesViewBuilder.MakeRounded(bg, 8 * dp);
        tv.SetPadding((int)(8 * dp), (int)(3 * dp), (int)(8 * dp), (int)(3 * dp));
        return tv;
    }

    private MaterialButton MakeActionButton(string text, int fgColor, int strokeColor, float dp)
    {
        var btn = new MaterialButton(this)
        {
            Text = text,
            TextSize = 12.5f,
            InsetTop = 0,
            InsetBottom = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            Elevation = 0f,
            StateListAnimator = null,
        };
        btn.SetMinWidth((int)(52 * dp));
        btn.SetMinimumWidth((int)(52 * dp));
        btn.SetMinHeight((int)(34 * dp));
        btn.SetMinimumHeight((int)(34 * dp));
        btn.SetPadding((int)(12 * dp), (int)(4 * dp), (int)(12 * dp), (int)(4 * dp));
        btn.CornerRadius = (int)(8 * dp);
        btn.StrokeColor = ColorStateList.ValueOf(new Color(strokeColor));
        btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.Surface(this)));
        btn.SetTextColor(new Color(fgColor));
        return btn;
    }

    private void HideKeyboard(View target)
    {
        if (target.WindowToken == null) return;
        var imm = GetSystemService(InputMethodService) as InputMethodManager;
        imm?.HideSoftInputFromWindow(target.WindowToken, HideSoftInputFlags.None);
    }

    private void ShowToast(string message)
    {
        if (IsDestroyed || IsFinishing || string.IsNullOrWhiteSpace(message)) return;
        Toast.MakeText(this, message, ToastLength.Short)?.Show();
    }

    private sealed class ProvidersInsetsListener(View? topBar, View? scroll)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly int topLeft = topBar?.PaddingLeft ?? 0;
        private readonly int topTop = topBar?.PaddingTop ?? 0;
        private readonly int topRight = topBar?.PaddingRight ?? 0;
        private readonly int topBottom = topBar?.PaddingBottom ?? 0;

        private readonly int scrollLeft = scroll?.PaddingLeft ?? 0;
        private readonly int scrollTop = scroll?.PaddingTop ?? 0;
        private readonly int scrollRight = scroll?.PaddingRight ?? 0;
        private readonly int scrollBottom = scroll?.PaddingBottom ?? 0;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            if (bars == null) return insets;

            topBar?.SetPadding(topLeft + bars.Left, topTop + bars.Top, topRight + bars.Right, topBottom);
            scroll?.SetPadding(scrollLeft + bars.Left, scrollTop, scrollRight + bars.Right, scrollBottom + bars.Bottom);
            return insets;
        }
    }
}
