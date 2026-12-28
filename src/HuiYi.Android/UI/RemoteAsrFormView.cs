using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using Google.Android.Material.MaterialSwitch;
using HuiYi.Localization;
using HuiYi.Speech;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Reusable Android form for configuring Remote ASR using native dropdown Spinners (no nested dialogs),
/// shared between `SettingsFragment` and `SetupActivity`.
internal sealed class RemoteAsrFormView
{
    private const string CustomModelTag = "__custom__";

    private int ColorInk => AppColors.Ink(ctx);
    private int ColorMuted => AppColors.Muted(ctx);
    private int ColorLine => AppColors.Line(ctx);

    private readonly Context ctx;
    private readonly float dp;
    private readonly Spinner providerSpinner;
    private readonly Spinner protocolSpinner;
    private readonly EditText urlInput;
    private readonly EditText keyInput;
    private readonly TextView modelLabel;
    private readonly Spinner modelSpinner;
    private readonly EditText customModelInput;
    private readonly MaterialSwitch? fallbackSwitch;

    private string[] currentModelIds = [];
    private string currentLanguage;
    private int currentTimeoutSeconds;
    private bool suppressSpinnerEvents;

    public LinearLayout Root { get; }
    public bool KeyDirty { get; private set; }

    public RemoteAsrFormView(Context context, RemoteAsrSettings initial, bool showFallbackSwitch, bool showPrivacyHint = true)
    {
        ctx = context;
        dp = ctx.Resources!.DisplayMetrics!.Density;
        var draft = initial.Clone();
        currentLanguage = draft.Language;
        currentTimeoutSeconds = draft.EffectiveTimeoutSeconds();

        Root = new LinearLayout(ctx) { Orientation = Orientation.Vertical };

        if (showPrivacyHint)
        {
            var privacyHint = new TextView(ctx)
            {
                Text = L.T("启用远程识别后，本机仅运行轻量语音检测（几乎不占 CPU），语音片段将发往所选服务商完成转写；请注意隐私与接口费用。"),
                TextSize = 12f,
            };
            privacyHint.SetTextColor(new Color(ColorMuted));
            var phLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            phLp.SetMargins(0, 0, 0, Dp(6));
            privacyHint.LayoutParameters = phLp;
            Root.AddView(privacyHint);
        }

        AddLabel(L.T("远程服务商"));
        providerSpinner = MakeDropdownSpinner(RemoteAsrPresets.All.Select(p => L.T(p.NameKey)).ToArray());
        var providerIdx = Array.FindIndex(RemoteAsrPresets.All, p => p.Id.Equals(draft.Provider, StringComparison.OrdinalIgnoreCase));
        suppressSpinnerEvents = true;
        providerSpinner.SetSelection(Math.Max(0, providerIdx));
        Root.AddView(providerSpinner);

        AddLabel(L.T("接口协议"));
        protocolSpinner = MakeDropdownSpinner(["DeepSeek (/v1/tools/asr)", "OpenAI (/audio/transcriptions)", "百炼 (/chat/completions)"]);
        protocolSpinner.SetSelection(ProtocolToIndex(draft.Protocol));
        Root.AddView(protocolSpinner);

        AddLabel(L.T("接口地址"));
        urlInput = MakeEditText(draft.BaseUrl, "https://api.deepseek.com", InputTypes.ClassText | InputTypes.TextVariationUri);
        Root.AddView(urlInput);

        AddLabel(L.T("API Key"));
        var hasSavedKey = !string.IsNullOrWhiteSpace(AIKey.Read(RemoteAsrSettings.KeyId));
        keyInput = MakeEditText(
            "",
            hasSavedKey ? L.T("已保存加密密钥（留空保持不变）") : "sk-...",
            InputTypes.ClassText | InputTypes.TextVariationPassword);
        keyInput.TextChanged += (_, _) => KeyDirty = true;
        Root.AddView(keyInput);

        modelLabel = AddLabel(L.T("模型名称"));
        modelSpinner = MakeDropdownSpinner([]);
        Root.AddView(modelSpinner);

        customModelInput = MakeEditText("", L.T("输入自定义模型 ID"), InputTypes.ClassText);
        customModelInput.Visibility = ViewStates.Gone;
        var cmLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        cmLp.SetMargins(0, Dp(6), 0, 0);
        customModelInput.LayoutParameters = cmLp;
        Root.AddView(customModelInput);

        PopulateModels(draft.Provider, draft.Model);
        SyncProtocolVisibility();
        suppressSpinnerEvents = false;

        providerSpinner.ItemSelected += (_, args) =>
        {
            if (suppressSpinnerEvents) return;
            var pos = args.Position;
            if (pos < 0 || pos >= RemoteAsrPresets.All.Length) return;
            var picked = RemoteAsrPresets.All[pos];
            suppressSpinnerEvents = true;
            protocolSpinner.SetSelection(ProtocolToIndex(picked.Protocol));
            urlInput.Text = picked.DefaultBaseUrl;
            PopulateModels(picked.Id, picked.DefaultModel);
            SyncProtocolVisibility();
            suppressSpinnerEvents = false;
        };

        protocolSpinner.ItemSelected += (_, _) =>
        {
            if (suppressSpinnerEvents) return;
            SyncProtocolVisibility();
        };

        modelSpinner.ItemSelected += (_, _) =>
        {
            if (suppressSpinnerEvents) return;
            SyncCustomModelVisibility();
        };

        if (showFallbackSwitch)
        {
            var fallbackRow = new LinearLayout(ctx) { Orientation = Orientation.Horizontal };
            fallbackRow.SetGravity(GravityFlags.CenterVertical);
            var fLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
            fLp.SetMargins(0, Dp(10), 0, Dp(4));
            fallbackRow.LayoutParameters = fLp;
            var fbText = new TextView(ctx)
            {
                Text = L.T("远程失败时自动回退本地模型"),
                TextSize = 13f,
                LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
            };
            fbText.SetTextColor(new Color(ColorInk));
            fallbackSwitch = new MaterialSwitch(ctx) { Checked = draft.FallbackToLocal };
            fallbackRow.AddView(fbText);
            fallbackRow.AddView(fallbackSwitch);
            Root.AddView(fallbackRow);
        }
    }

    public RemoteAsrSettings CollectSettings()
    {
        var providerIdx = Math.Clamp(providerSpinner.SelectedItemPosition, 0, RemoteAsrPresets.All.Length - 1);
        var provider = RemoteAsrPresets.All[providerIdx];
        var protocol = IndexToProtocol(protocolSpinner.SelectedItemPosition);
        var model = "";
        if (protocol != RemoteAsrProtocols.DeepSeek && currentModelIds.Length > 0)
        {
            var mIdx = Math.Clamp(modelSpinner.SelectedItemPosition, 0, currentModelIds.Length - 1);
            var tag = currentModelIds[mIdx];
            model = tag == CustomModelTag ? (customModelInput.Text?.Trim() ?? "") : tag;
        }
        return new RemoteAsrSettings
        {
            Provider = provider.Id,
            Protocol = protocol,
            BaseUrl = urlInput.Text?.Trim() ?? "",
            Model = model,
            Language = currentLanguage,
            TimeoutSeconds = currentTimeoutSeconds,
            FallbackToLocal = fallbackSwitch?.Checked ?? true,
        };
    }

    public string TypedApiKey => keyInput.Text?.Trim() ?? "";

    private static int ProtocolToIndex(string? protocol) => RemoteAsrProtocols.Normalize(protocol) switch
    {
        RemoteAsrProtocols.DeepSeek => 0,
        RemoteAsrProtocols.Bailian => 2,
        _ => 1,
    };

    private static string IndexToProtocol(int index) => index switch
    {
        0 => RemoteAsrProtocols.DeepSeek,
        2 => RemoteAsrProtocols.Bailian,
        _ => RemoteAsrProtocols.OpenAi,
    };

    public string? EffectiveApiKey()
    {
        var typed = TypedApiKey;
        return typed.Length > 0 ? typed : AIKey.Read(RemoteAsrSettings.KeyId);
    }

    public void ClearTypedKeyAfterSave()
    {
        keyInput.Text = "";
        keyInput.Hint = !string.IsNullOrWhiteSpace(AIKey.Read(RemoteAsrSettings.KeyId))
            ? L.T("已保存加密密钥（留空保持不变）")
            : "sk-...";
        KeyDirty = false;
    }

    private void PopulateModels(string providerId, string? selectedModel)
    {
        var preset = RemoteAsrPresets.Find(providerId);
        var ids = new List<string>();
        var labels = new List<string>();
        foreach (var opt in preset.Models)
        {
            ids.Add(opt.Id);
            labels.Add(L.T(opt.LabelKey));
        }
        ids.Add(CustomModelTag);
        labels.Add(L.T("自定义模型 ID…"));
        currentModelIds = ids.ToArray();

        var adapter = new ArrayAdapter<string>(ctx, Android.Resource.Layout.SimpleSpinnerItem, labels);
        adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        modelSpinner.Adapter = adapter;

        var clean = (selectedModel ?? "").Trim();
        var matchIdx = ids.FindIndex(id => id != CustomModelTag && id.Equals(clean, StringComparison.OrdinalIgnoreCase));
        if (matchIdx >= 0)
        {
            modelSpinner.SetSelection(matchIdx);
            customModelInput.Text = "";
        }
        else if (clean.Length == 0 && preset.Models.Length > 0)
        {
            modelSpinner.SetSelection(0);
            customModelInput.Text = "";
        }
        else
        {
            modelSpinner.SetSelection(ids.Count - 1);
            customModelInput.Text = clean;
        }
        SyncCustomModelVisibility();
    }

    private void SyncProtocolVisibility()
    {
        var isDs = protocolSpinner.SelectedItemPosition == 0;
        modelLabel.Visibility = isDs ? ViewStates.Gone : ViewStates.Visible;
        modelSpinner.Visibility = isDs ? ViewStates.Gone : ViewStates.Visible;
        if (isDs) customModelInput.Visibility = ViewStates.Gone;
        else SyncCustomModelVisibility();
    }

    private void SyncCustomModelVisibility()
    {
        var isDs = protocolSpinner.SelectedItemPosition == 0;
        if (isDs || currentModelIds.Length == 0)
        {
            customModelInput.Visibility = ViewStates.Gone;
            return;
        }
        var idx = Math.Clamp(modelSpinner.SelectedItemPosition, 0, currentModelIds.Length - 1);
        customModelInput.Visibility = currentModelIds[idx] == CustomModelTag ? ViewStates.Visible : ViewStates.Gone;
    }

    private TextView AddLabel(string text)
    {
        var tv = new TextView(ctx) { Text = text, TextSize = 12f };
        tv.SetTextColor(new Color(ColorMuted));
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        lp.SetMargins(0, Dp(8), 0, Dp(4));
        tv.LayoutParameters = lp;
        Root.AddView(tv);
        return tv;
    }

    private Spinner MakeDropdownSpinner(string[] items)
    {
        var spinner = new Spinner(ctx, SpinnerMode.Dropdown)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(44)),
        };
        var bg = new GradientDrawable();
        bg.SetColor(AppColors.SurfaceRaised(ctx));
        bg.SetCornerRadius(10f * dp);
        bg.SetStroke(Dp(1), new Color(ColorLine));
        spinner.Background = bg;
        spinner.SetPadding(Dp(10), 0, Dp(10), 0);
        var adapter = new ArrayAdapter<string>(ctx, Android.Resource.Layout.SimpleSpinnerItem, items);
        adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
        spinner.Adapter = adapter;
        return spinner;
    }

    private EditText MakeEditText(string text, string hint, InputTypes inputType)
    {
        var edit = new EditText(ctx)
        {
            Text = text,
            Hint = hint,
            InputType = inputType,
            TextSize = 13.5f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        edit.SetSingleLine(true);
        edit.SetTextColor(new Color(ColorInk));
        edit.SetHintTextColor(new Color(AppColors.Faint(ctx)));
        var bg = new GradientDrawable();
        bg.SetColor(AppColors.Surface(ctx));
        bg.SetCornerRadius(10f * dp);
        bg.SetStroke(Dp(1), new Color(ColorLine));
        edit.Background = bg;
        edit.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        return edit;
    }

    private int Dp(float v) => (int)Math.Round(v * dp);
}
