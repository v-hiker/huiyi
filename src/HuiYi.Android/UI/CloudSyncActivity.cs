using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using HuiYi.App.Core;
using HuiYi.Localization;
using HuiYi.Sync;
using ClipboardManager = Android.Content.ClipboardManager;
using ColorStateList = Android.Content.Res.ColorStateList;
using FileProvider = AndroidX.Core.Content.FileProvider;
using Orientation = Android.Widget.Orientation;

namespace HuiYi.App.UI;

/// Configures WebDAV and S3-compatible object storage sync (Nutstore, NAS, Aliyun OSS, Tencent COS, Cloudflare R2, S3/MinIO),
/// optional E2EE passphrase, connection testing, and manual sync.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.CloudSyncActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.CloudSyncActivity")]
public sealed class CloudSyncActivity : AppCompatActivity
{
    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorDanger => AppColors.Danger();

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private MaterialSwitch? enabledSwitch;
    private MaterialSwitch? autoSwitch;
    private TextView? statusText;
    private MaterialButton? syncNowBtn;

    private TextView? presetValue;
    private TextView? urlLabel;
    private EditText? urlInput;
    private LinearLayout? s3Box;
    private EditText? bucketInput;
    private EditText? regionInput;
    private TextView? s3Hint;
    private MaterialSwitch? pathStyleSwitch;
    private TextView? folderLabel;
    private EditText? folderInput;
    private TextView? userLabel;
    private EditText? userInput;
    private TextView? passLabel;
    private EditText? passInput;
    private TextView? passHint;
    private MaterialSwitch? encryptSwitch;
    private LinearLayout? passphraseBox;
    private EditText? passphraseInput;
    private TextView? passphraseHint;
    private MaterialButton? saveBtn;
    private MaterialButton? clearBtn;
    private TextView? feedbackText;

    private const int ReqScanCamera = 9101;
    private const int ReqPickQrImage = 9102;

    private string currentPreset = SyncPresets.NutstoreId;
    private string? pendingCameraPhotoPath;
    private bool suppress;

    public static Intent CreateIntent(Context context) => new(context, typeof(CloudSyncActivity));

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        BuildUi();
        LoadFromSettings();
    }

    protected override void OnStart()
    {
        base.OnStart();
        Model.StateChanged += OnModelChanged;
        RefreshStatus();
    }

    protected override void OnStop()
    {
        Model.StateChanged -= OnModelChanged;
        base.OnStop();
    }

    private void OnModelChanged() => Model.Ui(() =>
    {
        if (!IsFinishing && !IsDestroyed) RefreshStatus();
    });

    private int Dp(float value) => (int)Math.Round(value * Resources!.DisplayMetrics!.Density);

    private void BuildUi()
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var root = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent),
        };
        root.SetBackgroundColor(new Color(ColorGround));

        var topBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        topBar.SetGravity(GravityFlags.CenterVertical);
        topBar.SetBackgroundColor(new Color(AppColors.Surface(this)));
        topBar.SetPadding(Dp(8), Dp(10), Dp(16), Dp(10));

        var backBtn = new ImageButton(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(40), Dp(40)),
            ContentDescription = L.T("返回"),
        };
        backBtn.SetBackgroundColor(Color.Transparent);
        backBtn.SetImageResource(Resource.Drawable.ic_arrow_back);
        backBtn.Click += (_, _) => Finish();
        topBar.AddView(backBtn);

        var title = new TextView(this)
        {
            Text = L.T("云同步"),
            TextSize = 18f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        title.SetTypeface(null, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorInk));
        title.SetPadding(Dp(8), 0, 0, 0);
        topBar.AddView(title);

        root.AddView(topBar);
        root.AddView(MakeDivider());

        var scroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
        };
        scroll.SetClipToPadding(false);
        ViewCompat.SetOnApplyWindowInsetsListener(root, new InsetListener(topBar, Dp(10), scroll, Dp(12)));
        var body = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        body.SetPadding(Dp(16), Dp(14), Dp(16), Dp(32));

        // Card 0: One-Tap Encrypted Pairing Import from PC
        var (card0, c0) = MakeCard(dp, L.T("从电脑一键导入配置"));
        var pairHint = new TextView(this)
        {
            Text = L.T("在电脑端「设置 › 云同步」点「同步配置到手机」，用手机扫码、选截图或粘贴加密配对码，即可同步云同步与 AI 配置。"),
            TextSize = 12.5f,
        };
        pairHint.SetTextColor(new Color(ColorMuted));
        pairHint.SetLineSpacing(0f, 1.3f);
        pairHint.SetPadding(0, 0, 0, Dp(10));
        c0.AddView(pairHint);

        var pairRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        MaterialButton MakePairBtn(string label, bool primary, int rightMarginDp, EventHandler onClick)
        {
            var b = new MaterialButton(this)
            {
                Text = label,
                TextSize = 12.5f,
                CornerRadius = Dp(10),
                InsetTop = 0,
                InsetBottom = 0,
                LayoutParameters = new LinearLayout.LayoutParams(0, Dp(38), 1f)
                {
                    RightMargin = Dp(rightMarginDp),
                },
            };
            b.SetMinWidth(0);
            b.SetMinimumWidth(0);
            b.SetPadding(Dp(6), 0, Dp(6), 0);
            b.BackgroundTintList = ColorStateList.ValueOf(new Color(primary ? ColorPrimary : ColorPrimarySoft));
            b.SetTextColor(primary ? Color.White : new Color(ColorPrimary));
            b.Click += onClick;
            return b;
        }
        pairRow.AddView(MakePairBtn(L.T("拍照扫码"), primary: true, rightMarginDp: 6, (_, _) => StartCameraQrScan()));
        pairRow.AddView(MakePairBtn(L.T("选二维码图"), primary: false, rightMarginDp: 6, (_, _) => StartGalleryQrPick()));
        pairRow.AddView(MakePairBtn(L.T("粘贴配对码"), primary: false, rightMarginDp: 0, (_, _) => ShowPastePairingDialog()));
        c0.AddView(pairRow);
        body.AddView(card0);

        // Card 1: Status & Switches
        var (card1, c1) = MakeCard(dp, L.T("多端云同步"));
        ((LinearLayout.LayoutParams)card1.LayoutParameters!).TopMargin = Dp(12);
        enabledSwitch = AddSwitchRow(c1, L.T("开启云同步"), L.T("Windows 与 Android 免费共享会议记录、词库与模板"));
        enabledSwitch.CheckedChange += (_, args) => OnEnabledToggled(args.IsChecked);

        c1.AddView(MakeDivider(Dp(4)));
        autoSwitch = AddSwitchRow(c1, L.T("启动与会议结束后自动同步"), L.T("仅在非录制状态静默增量同步"));
        autoSwitch.CheckedChange += (_, args) =>
        {
            if (suppress) return;
            Model.Settings.Sync.AutoSync = args.IsChecked;
            Model.SaveSettings();
        };

        c1.AddView(MakeDivider(Dp(4)));
        statusText = new TextView(this) { TextSize = 13f };
        statusText.SetTextColor(new Color(ColorMuted));
        statusText.SetPadding(0, Dp(8), 0, Dp(8));
        c1.AddView(statusText);

        syncNowBtn = new MaterialButton(this)
        {
            Text = L.T("立即同步"),
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        syncNowBtn.CornerRadius = Dp(10);
        syncNowBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimarySoft));
        syncNowBtn.SetTextColor(new Color(ColorPrimary));
        syncNowBtn.Click += async (_, _) => await RunSyncAsync();
        c1.AddView(syncNowBtn);
        body.AddView(card1);

        // Card 2: Sync Service Configuration
        var (card2, c2) = MakeCard(dp, L.T("同步服务配置"));
        ((LinearLayout.LayoutParams)card2.LayoutParameters!).TopMargin = Dp(12);

        var presetRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        presetRow.SetGravity(GravityFlags.CenterVertical);
        presetRow.SetPadding(0, Dp(6), 0, Dp(8));
        var presetLabel = new TextView(this)
        {
            Text = L.T("服务类型"),
            TextSize = 14f,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        presetLabel.SetTypeface(null, TypefaceStyle.Bold);
        presetLabel.SetTextColor(new Color(ColorInk));
        presetValue = new TextView(this) { TextSize = 13.5f };
        presetValue.SetTextColor(new Color(ColorPrimary));
        presetValue.SetTypeface(null, TypefaceStyle.Bold);
        presetRow.AddView(presetLabel);
        presetRow.AddView(presetValue);
        presetRow.Click += (_, _) => ShowPresetPicker();
        c2.AddView(presetRow);

        (urlLabel, urlInput) = AddField(c2, L.T("服务器地址"), "https://dav.jianguoyun.com/dav/", InputTypes.ClassText | InputTypes.TextVariationUri);

        // S3-specific fields container
        s3Box = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        (_, bucketInput) = AddField(s3Box, L.T("存储桶 (Bucket)"), "huiyi-sync", InputTypes.ClassText);
        (_, regionInput) = AddField(s3Box, L.T("地域 (Region)"), "cn-hangzhou", InputTypes.ClassText);
        s3Hint = new TextView(this) { TextSize = 12f };
        s3Hint.SetTextColor(new Color(ColorMuted));
        s3Hint.SetPadding(0, Dp(4), 0, Dp(4));
        s3Box.AddView(s3Hint);
        pathStyleSwitch = AddSwitchRow(s3Box, L.T("使用 Path-Style 路径模式"), L.T("Cloudflare R2 / MinIO 等需要；阿里云与腾讯云请保持关闭"));
        c2.AddView(s3Box);

        (folderLabel, folderInput) = AddField(c2, L.T("同步目录"), "HuiYiSync", InputTypes.ClassText);
        (userLabel, userInput) = AddField(c2, L.T("账号"), "example@qq.com", InputTypes.ClassText | InputTypes.TextVariationEmailAddress);
        (passLabel, passInput) = AddField(c2, L.T("应用密码"), L.T("坚果云第三方应用密码"), InputTypes.ClassText | InputTypes.TextVariationPassword);

        passHint = new TextView(this) { TextSize = 12f };
        passHint.SetTextColor(new Color(ColorMuted));
        passHint.SetPadding(0, Dp(3), 0, Dp(8));
        c2.AddView(passHint);

        encryptSwitch = AddSwitchRow(c2, L.T("端到端加密"), L.T("本地加密后再上传，云端无法读取内容"));
        encryptSwitch.CheckedChange += (_, args) =>
        {
            if (passphraseBox != null)
                passphraseBox.Visibility = args.IsChecked ? ViewStates.Visible : ViewStates.Gone;
            RefreshPresetFields();
        };

        passphraseBox = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Visibility = ViewStates.Gone,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        (_, passphraseInput) = AddField(passphraseBox, L.T("加密口令"), L.T("所有设备填写相同口令"), InputTypes.ClassText | InputTypes.TextVariationPassword);
        passphraseHint = new TextView(this) { TextSize = 12f };
        passphraseHint.SetTextColor(new Color(ColorMuted));
        passphraseHint.SetPadding(0, Dp(3), 0, Dp(6));
        passphraseBox.AddView(passphraseHint);
        c2.AddView(passphraseBox);

        var btnRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        btnRow.SetPadding(0, Dp(14), 0, 0);

        clearBtn = new MaterialButton(this)
        {
            Text = L.T("清除凭据"),
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent),
        };
        clearBtn.CornerRadius = Dp(10);
        clearBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorGround));
        clearBtn.SetTextColor(new Color(ColorDanger));
        clearBtn.Click += (_, _) => OnClearClicked();
        btnRow.AddView(clearBtn);

        btnRow.AddView(new View(this) { LayoutParameters = new LinearLayout.LayoutParams(Dp(10), 1) });

        saveBtn = new MaterialButton(this)
        {
            Text = L.T("保存并测试连接"),
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        saveBtn.CornerRadius = Dp(10);
        saveBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimary));
        saveBtn.SetTextColor(Color.White);
        saveBtn.Click += async (_, _) => await OnSaveAndTestAsync();
        btnRow.AddView(saveBtn);
        c2.AddView(btnRow);

        feedbackText = new TextView(this)
        {
            TextSize = 12.5f,
            Visibility = ViewStates.Gone,
        };
        feedbackText.SetPadding(0, Dp(10), 0, 0);
        c2.AddView(feedbackText);

        var helper = new TextView(this)
        {
            Text = L.T("开启同步前需先填写完整信息并测试连接。仅同步已结束的会议记录、分组、词库和自定义模板；API key 与临时录音不会上传。凭据加密保存在本机，不会出现在日志和导出文件里。"),
            TextSize = 12f,
        };
        helper.SetTextColor(new Color(ColorMuted));
        helper.SetPadding(0, Dp(10), 0, 0);
        c2.AddView(helper);

        body.AddView(card2);
        scroll.AddView(body);
        root.AddView(scroll);
        SetContentView(root);
    }

    private (MaterialCardView Card, LinearLayout Content) MakeCard(float dp, string header)
    {
        var card = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
            Radius = 14 * dp,
            CardElevation = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = ColorLine,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));
        var box = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        box.SetPadding(Dp(16), Dp(14), Dp(16), Dp(14));
        var h = new TextView(this) { Text = header, TextSize = 12.5f };
        h.SetTypeface(null, TypefaceStyle.Bold);
        h.SetTextColor(new Color(ColorPrimary));
        h.SetPadding(0, 0, 0, Dp(8));
        box.AddView(h);
        card.AddView(box);
        return (card, box);
    }

    private View MakeDivider(int verticalMargin = 0)
    {
        var v = new View(this);
        var lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(0.8f)));
        lp.TopMargin = verticalMargin;
        lp.BottomMargin = verticalMargin;
        v.LayoutParameters = lp;
        v.SetBackgroundColor(new Color(ColorLine));
        return v;
    }

    private MaterialSwitch AddSwitchRow(LinearLayout parent, string title, string sub)
    {
        var row = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(0, Dp(6), 0, Dp(6));

        var left = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        left.SetPadding(0, 0, Dp(12), 0);
        var t = new TextView(this) { Text = title, TextSize = 14.5f };
        t.SetTypeface(null, TypefaceStyle.Bold);
        t.SetTextColor(new Color(ColorInk));
        var s = new TextView(this) { Text = sub, TextSize = 12f };
        s.SetTextColor(new Color(ColorMuted));
        left.AddView(t);
        left.AddView(s);

        var sw = new MaterialSwitch(this);
        row.AddView(left);
        row.AddView(sw);
        parent.AddView(row);
        return sw;
    }

    private (TextView Label, EditText Input) AddField(LinearLayout parent, string label, string hint, InputTypes inputType)
    {
        var lbl = new TextView(this) { Text = label, TextSize = 13f };
        lbl.SetTypeface(null, TypefaceStyle.Bold);
        lbl.SetTextColor(new Color(ColorInk));
        lbl.SetPadding(0, Dp(8), 0, Dp(4));
        parent.AddView(lbl);

        var edit = new EditText(this)
        {
            Hint = hint,
            TextSize = 14f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        edit.SetSingleLine(true);
        edit.InputType = inputType;
        if ((inputType & InputTypes.TextVariationPassword) == InputTypes.TextVariationPassword)
            edit.TransformationMethod = Android.Text.Method.PasswordTransformationMethod.Instance;
        edit.SetTextColor(new Color(ColorInk));
        edit.SetHintTextColor(new Color(ColorMuted));
        edit.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        edit.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, Dp(8));
        parent.AddView(edit);
        return (lbl, edit);
    }

    private void LoadFromSettings()
    {
        suppress = true;
        var cfg = Model.Settings.Sync;
        currentPreset = string.IsNullOrWhiteSpace(cfg.Preset) ? SyncPresets.NutstoreId : cfg.Preset;
        if (enabledSwitch != null) enabledSwitch.Checked = cfg.Enabled;
        if (autoSwitch != null) autoSwitch.Checked = cfg.AutoSync;
        if (urlInput != null) urlInput.Text = string.IsNullOrWhiteSpace(cfg.ServerUrl) ? SyncPresets.Find(currentPreset).DefaultEndpoint : cfg.ServerUrl;
        if (bucketInput != null) bucketInput.Text = cfg.Bucket;
        if (regionInput != null) regionInput.Text = cfg.Region;
        if (pathStyleSwitch != null) pathStyleSwitch.Checked = cfg.PathStyle;
        if (folderInput != null) folderInput.Text = cfg.NormalizedFolder();
        if (userInput != null) userInput.Text = cfg.Username;
        if (encryptSwitch != null) encryptSwitch.Checked = cfg.EncryptEnabled;
        if (passphraseBox != null) passphraseBox.Visibility = cfg.EncryptEnabled ? ViewStates.Visible : ViewStates.Gone;
        suppress = false;

        RefreshPresetFields();
        RefreshStatus();
    }

    private void RefreshPresetFields()
    {
        var preset = SyncPresets.Find(currentPreset);
        var isS3 = preset.Kind == SyncBackendKind.S3;

        if (presetValue != null) presetValue.Text = L.T(preset.NameKey) + " ▾";
        if (s3Box != null) s3Box.Visibility = isS3 ? ViewStates.Visible : ViewStates.Gone;

        if (urlLabel != null) urlLabel.Text = isS3 ? L.T("Endpoint 地址") : L.T("服务器地址");
        if (urlInput != null) urlInput.Hint = preset.DefaultEndpoint.Length > 0 ? preset.DefaultEndpoint : "https://...";
        if (folderLabel != null) folderLabel.Text = isS3 ? L.T("同步前缀") : L.T("同步目录");
        if (userLabel != null)
        {
            userLabel.Text = preset.Id switch
            {
                SyncPresets.TencentCosId => "SecretId",
                _ when isS3 => "Access Key ID",
                _ => L.T("账号"),
            };
        }
        if (passLabel != null)
        {
            passLabel.Text = preset.Id switch
            {
                SyncPresets.TencentCosId => "SecretKey",
                _ when isS3 => "Secret Access Key",
                _ => L.T("应用密码"),
            };
        }
        if (s3Hint != null && isS3)
        {
            s3Hint.Text = preset.Id switch
            {
                SyncPresets.AliyunOssId => L.T("阿里云示例：Endpoint 填 https://oss-cn-hangzhou.aliyuncs.com，Region 留空可自动识别（如 cn-hangzhou）。"),
                SyncPresets.TencentCosId => L.T("腾讯云示例：Endpoint 填 https://cos.ap-shanghai.myqcloud.com，Bucket 需带 -APPID（如 huiyi-1250000000），Region 留空自动识别。"),
                SyncPresets.CloudflareR2Id => L.T("Cloudflare R2 示例：Endpoint 填 https://<AccountID>.r2.cloudflarestorage.com，Region 填 auto，保持开启 Path-Style。"),
                _ => L.T("支持 AWS S3、MinIO、RustFS、Backblaze B2 等兼容 S3 的对象存储；自建 MinIO 请开启下方 Path-Style。"),
            };
        }

        if (passHint != null)
        {
            var hasPass = !string.IsNullOrEmpty(SyncSecrets.ReadPassword());
            passHint.Text = hasPass
                ? L.T("密钥/密码已加密保存，留空则保持不变")
                : isS3
                    ? L.T("建议使用仅拥有当前存储桶读写权限的子账号密钥（RAM / CAM / R2 API Token）")
                    : preset.Id == SyncPresets.NutstoreId
                        ? L.T("坚果云请填写「第三方应用管理」生成的专用应用密码")
                        : L.T("填写对应 WebDAV 服务的密码或访问令牌");
        }
        if (passphraseHint != null)
        {
            var hasPhrase = !string.IsNullOrEmpty(SyncSecrets.ReadPassphrase());
            passphraseHint.Text = hasPhrase
                ? L.T("加密口令已加密保存，留空则保持不变。多台设备必须填写完全相同的口令。")
                : L.T("所有设备必须填写完全相同的口令；忘记口令将无法解密云端历史数据。");
        }
    }

    private void RefreshStatus()
    {
        var cfg = Model.Settings.Sync;
        var st = Model.Sync.Status;
        if (statusText != null)
        {
            statusText.Text = SyncText.FormatStatus(cfg, st);
            statusText.SetTextColor(new Color(st.State switch
            {
                SyncState.Succeeded => ColorOnAir,
                SyncState.Failed => ColorWarn,
                _ => ColorMuted,
            }));
        }
        if (syncNowBtn != null)
            syncNowBtn.Enabled = cfg.Enabled && st.State != SyncState.Syncing;
    }

    private void ShowFeedback(string text, int color)
    {
        if (feedbackText == null) return;
        feedbackText.Text = text;
        feedbackText.SetTextColor(new Color(color));
        feedbackText.Visibility = ViewStates.Visible;
    }

    private void ShowPresetPicker()
    {
        var all = SyncPresets.All;
        var labels = all.Select(p => L.T(p.NameKey)).ToArray();
        var selected = Math.Max(0, all.ToList().FindIndex(p => string.Equals(p.Id, currentPreset, StringComparison.OrdinalIgnoreCase)));
        new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("服务类型"))!
            .SetSingleChoiceItems(labels, selected, (sender, args) =>
            {
                if (args.Which >= 0 && args.Which < all.Count)
                {
                    var picked = all[args.Which];
                    currentPreset = picked.Id;
                    if (urlInput != null) urlInput.Text = picked.DefaultEndpoint;
                    if (regionInput != null) regionInput.Text = picked.DefaultRegion;
                    if (pathStyleSwitch != null) pathStyleSwitch.Checked = picked.DefaultPathStyle;
                    RefreshPresetFields();
                }
                (sender as AndroidX.AppCompat.App.AlertDialog)?.Dismiss();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();
    }

    private SyncSettings ReadDraft() => new()
    {
        Enabled = enabledSwitch?.Checked == true,
        Preset = currentPreset,
        ServerUrl = urlInput?.Text?.Trim() ?? "",
        Bucket = bucketInput?.Text?.Trim() ?? "",
        Region = regionInput?.Text?.Trim() ?? "",
        PathStyle = pathStyleSwitch?.Checked == true,
        RemoteFolder = folderInput?.Text?.Trim() ?? "HuiYiSync",
        Username = userInput?.Text?.Trim() ?? "",
        AutoSync = autoSwitch?.Checked == true,
        EncryptEnabled = encryptSwitch?.Checked == true,
        DeviceId = Model.Settings.Sync.EnsureDeviceId(),
    };

    private void ApplyDraft(SyncSettings draft, string password, string? passphrase, bool enable)
    {
        var cfg = Model.Settings.Sync;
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

        if (passInput != null) passInput.Text = "";
        if (passphraseInput != null) passphraseInput.Text = "";
        if (urlInput != null) urlInput.Text = cfg.ServerUrl;
        if (folderInput != null) folderInput.Text = cfg.RemoteFolder;
        Model.SaveSettings();
        RefreshPresetFields();
        RefreshStatus();
    }

    private void OnEnabledToggled(bool wantOn)
    {
        if (suppress) return;
        if (!wantOn)
        {
            Model.Settings.Sync.Enabled = false;
            Model.SaveSettings();
            RefreshStatus();
            return;
        }

        var draft = ReadDraft();
        var pwd = string.IsNullOrWhiteSpace(passInput?.Text) ? SyncSecrets.ReadPassword() : passInput!.Text!.Trim();
        var phrase = string.IsNullOrWhiteSpace(passphraseInput?.Text) ? SyncSecrets.ReadPassphrase() : passphraseInput!.Text!.Trim();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            suppress = true;
            if (enabledSwitch != null) enabledSwitch.Checked = false;
            suppress = false;
            ShowFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), ColorWarn);
            return;
        }

        ApplyDraft(draft, pwd!, phrase, enable: true);
        ShowFeedback(L.T("已开启云同步，正在同步…"), ColorOnAir);
        _ = RunSyncAsync();
    }

    private async Task OnSaveAndTestAsync()
    {
        var draft = ReadDraft();
        var pwd = string.IsNullOrWhiteSpace(passInput?.Text) ? SyncSecrets.ReadPassword() : passInput!.Text!.Trim();
        var phrase = string.IsNullOrWhiteSpace(passphraseInput?.Text) ? SyncSecrets.ReadPassphrase() : passphraseInput!.Text!.Trim();
        var check = draft.Validate(pwd, phrase);
        if (!check.Ok)
        {
            ShowFeedback(SyncText.ValidationMessage(check.Error, draft.BackendKind), ColorWarn);
            return;
        }

        if (saveBtn != null) saveBtn.Enabled = false;
        if (syncNowBtn != null) syncNowBtn.Enabled = false;
        ShowFeedback(L.T("正在测试连接…"), ColorMuted);
        try
        {
            var test = await Model.Sync.TestConnectionAsync(draft, pwd, phrase);
            if (!test.Ok)
            {
                ShowFeedback(SyncText.FailureMessage(test.Failure, draft.BackendKind), ColorWarn);
                return;
            }

            ApplyDraft(draft, pwd!, phrase, enable: true);
            suppress = true;
            if (enabledSwitch != null) enabledSwitch.Checked = true;
            suppress = false;
            ShowFeedback(L.T("连接成功，已开启云同步，正在首次同步…"), ColorOnAir);
            await RunSyncAsync();
        }
        catch (Exception ex)
        {
            Log.Debug($"sync-ui: save/test failed ({ex.GetType().Name})");
            ShowFeedback(SyncText.FailureMessage(SyncFailure.NetworkError, draft.BackendKind), ColorWarn);
        }
        finally
        {
            if (saveBtn != null) saveBtn.Enabled = true;
            RefreshStatus();
        }
    }

    private async Task RunSyncAsync()
    {
        if (syncNowBtn != null) syncNowBtn.Enabled = false;
        RefreshStatus();
        try
        {
            var res = await Model.Sync.SyncNowAsync();
            RefreshStatus();
            if (res.Ok)
                ShowFeedback(SyncText.FormatStatus(Model.Settings.Sync, Model.Sync.Status), ColorOnAir);
            else
                ShowFeedback(SyncText.FailureMessage(res.Failure, Model.Settings.Sync.BackendKind), ColorWarn);
        }
        catch (Exception ex)
        {
            Log.Debug($"sync-ui: sync failed ({ex.GetType().Name})");
            RefreshStatus();
            ShowFeedback(SyncText.FailureMessage(SyncFailure.NetworkError, Model.Settings.Sync.BackendKind), ColorWarn);
        }
    }

    private void OnClearClicked()
    {
        new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("清除云同步配置？"))!
            .SetMessage(L.T("仅清除本机保存的同步账号与密码，不会删除本地或云端已有的会议记录。"))!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("清除"), (_, _) =>
            {
                SyncSecrets.RemovePassword();
                SyncSecrets.RemovePassphrase();
                var cfg = Model.Settings.Sync;
                cfg.Enabled = false;
                cfg.Username = "";
                cfg.Bucket = "";
                cfg.EncryptEnabled = false;
                Model.SaveSettings();
                if (feedbackText != null) feedbackText.Visibility = ViewStates.Gone;
                LoadFromSettings();
            })!
            .Show();
    }

    private void StartCameraQrScan()
    {
        try
        {
            var dir = System.IO.Path.Combine(CacheDir!.AbsolutePath, "exports");
            Directory.CreateDirectory(dir);
            var filePath = System.IO.Path.Combine(dir, $"pair-scan-{Guid.NewGuid():N}.jpg");
            pendingCameraPhotoPath = filePath;
            var javaFile = new Java.IO.File(filePath);
            var uri = FileProvider.GetUriForFile(this, $"{PackageName}.fileprovider", javaFile);
            var intent = new Intent(MediaStore.ActionImageCapture);
            intent.PutExtra(MediaStore.ExtraOutput, uri);
            intent.AddFlags(ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantReadUriPermission);
            StartActivityForResult(intent, ReqScanCamera);
        }
        catch
        {
            Toast.MakeText(this, L.T("无法调用相机，请改用「选二维码图」或「粘贴配对码」"), ToastLength.Long)?.Show();
        }
    }

    private void StartGalleryQrPick()
    {
        try
        {
            var intent = new Intent(Intent.ActionGetContent);
            intent.SetType("image/*");
            intent.AddCategory(Intent.CategoryOpenable);
            StartActivityForResult(Intent.CreateChooser(intent, L.T("选择配对二维码图片")), ReqPickQrImage);
        }
        catch
        {
            Toast.MakeText(this, L.T("无法打开相册"), ToastLength.Short)?.Show();
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok)
        {
            CleanupPendingPhoto();
            return;
        }

        if (requestCode == ReqScanCamera)
        {
            var path = pendingCameraPhotoPath;
            pendingCameraPhotoPath = null;
            _ = DecodeQrFromFileAsync(path);
        }
        else if (requestCode == ReqPickQrImage && data?.Data is { } uri)
        {
            _ = DecodeQrFromUriAsync(uri);
        }
    }

    private void CleanupPendingPhoto()
    {
        var p = pendingCameraPhotoPath;
        pendingCameraPhotoPath = null;
        if (!string.IsNullOrEmpty(p))
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    private async Task DecodeQrFromFileAsync(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Toast.MakeText(this, L.T("未识别到会译配对二维码，请重试或改用粘贴配对码"), ToastLength.Long)?.Show();
            return;
        }
        string? decoded = null;
        try
        {
            decoded = await Task.Run(() =>
            {
                using var bmp = DecodeSampledBitmap(() => BitmapFactory.DecodeFile(path), opts => BitmapFactory.DecodeFile(path, opts));
                return bmp != null ? DecodeQrBitmap(bmp) : null;
            });
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
        HandleScannedQr(decoded);
    }

    private async Task DecodeQrFromUriAsync(Android.Net.Uri uri)
    {
        var decoded = await Task.Run(() =>
        {
            try
            {
                using var bmp = DecodeSampledBitmap(
                    () =>
                    {
                        using var s = ContentResolver?.OpenInputStream(uri);
                        return s != null ? BitmapFactory.DecodeStream(s) : null;
                    },
                    opts =>
                    {
                        using var s = ContentResolver?.OpenInputStream(uri);
                        return s != null ? BitmapFactory.DecodeStream(s, null, opts) : null;
                    });
                return bmp != null ? DecodeQrBitmap(bmp) : null;
            }
            catch { return null; }
        });
        HandleScannedQr(decoded);
    }

    private static Bitmap? DecodeSampledBitmap(Func<Bitmap?> fallback, Func<BitmapFactory.Options, Bitmap?> decodeWithOpts)
    {
        var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
        decodeWithOpts(bounds);
        if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0) return fallback();
        var maxDim = Math.Max(bounds.OutWidth, bounds.OutHeight);
        var sample = 1;
        while (maxDim / sample > 1400) sample *= 2;
        var opts = new BitmapFactory.Options { InSampleSize = sample, InPreferredConfig = Bitmap.Config.Argb8888 };
        return decodeWithOpts(opts);
    }

    private static string? DecodeQrBitmap(Bitmap bitmap)
    {
        var w = bitmap.Width;
        var h = bitmap.Height;
        if (w <= 0 || h <= 0) return null;
        var pixels = new int[w * h];
        bitmap.GetPixels(pixels, 0, w, 0, 0, w, h);
        return ConfigPairing.DecodeQrArgb(pixels, w, h);
    }

    private void HandleScannedQr(string? decoded)
    {
        if (IsFinishing || IsDestroyed) return;
        if (!ConfigPairing.LooksLikePairingCode(decoded))
        {
            Toast.MakeText(this, L.T("未识别到会译配对二维码，请重试或改用粘贴配对码"), ToastLength.Long)?.Show();
            return;
        }
        ShowPairingPinDialog(decoded!.Trim());
    }

    private void ShowPairingPinDialog(string code)
    {
        var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
        wrap.SetPadding(Dp(20), Dp(12), Dp(20), Dp(4));

        var note = new TextView(this)
        {
            Text = L.T("已识别加密配对二维码，请输入电脑端显示的 6 位解锁码："),
            TextSize = 13f,
        };
        note.SetTextColor(new Color(ColorMuted));
        wrap.AddView(note);

        var pinBox = new EditText(this)
        {
            Hint = "000000",
            TextSize = 18f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10),
            },
        };
        pinBox.SetSingleLine(true);
        pinBox.InputType = InputTypes.ClassNumber;
        pinBox.SetTextColor(new Color(ColorInk));
        pinBox.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        pinBox.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, Dp(10));
        wrap.AddView(pinBox);

        new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("输入配对解锁码"))!
            .SetView(wrap)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("解密并导入"), (_, _) => _ = TryImportPairingAsync(code, pinBox.Text ?? ""))!
            .Show();
    }

    private void ShowPastePairingDialog()
    {
        var wrap = new LinearLayout(this) { Orientation = Orientation.Vertical };
        wrap.SetPadding(Dp(20), Dp(12), Dp(20), Dp(4));

        var clip = (GetSystemService(ClipboardService) as ClipboardManager)?.PrimaryClip?.GetItemAt(0)?.Text?.Trim();
        var prefill = ConfigPairing.LooksLikePairingCode(clip) ? clip : "";

        var codeBox = new EditText(this)
        {
            Text = prefill,
            Hint = L.T("先在电脑端点击「复制加密配对码」，再粘贴到这里"),
            TextSize = 13f,
            Gravity = GravityFlags.Top | GravityFlags.Start,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        codeBox.SetMinLines(3);
        codeBox.SetMaxLines(5);
        codeBox.SetTextColor(new Color(ColorInk));
        codeBox.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        codeBox.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, Dp(10));
        wrap.AddView(codeBox);

        var pinBox = new EditText(this)
        {
            Hint = L.T("输入电脑端显示的 6 位解锁码"),
            TextSize = 15f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(10),
            },
        };
        pinBox.SetSingleLine(true);
        pinBox.InputType = InputTypes.ClassNumber;
        pinBox.SetTextColor(new Color(ColorInk));
        pinBox.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        pinBox.Background = LiveNotesViewBuilder.MakeRounded(ColorGround, Dp(10));
        wrap.AddView(pinBox);

        new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("粘贴加密配对码"))!
            .SetView(wrap)!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .SetPositiveButton(L.T("解密并导入"), (_, _) => _ = TryImportPairingAsync(codeBox.Text ?? "", pinBox.Text ?? ""))!
            .Show();

        if (!string.IsNullOrEmpty(prefill)) pinBox.RequestFocus();
    }

    private async Task TryImportPairingAsync(string code, string pin)
    {
        var cleanPin = new string((pin ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        ShowFeedback(L.T("正在解密配对配置…"), ColorMuted);
        var payload = await Task.Run(() => ConfigPairing.Decode(code, cleanPin));
        if (IsFinishing || IsDestroyed) return;
        if (payload == null)
        {
            ShowFeedback(L.T("配对码或 6 位解锁码不正确，请检查后重试"), ColorWarn);
            Toast.MakeText(this, L.T("配对码或 6 位解锁码不正确，请检查后重试"), ToastLength.Long)?.Show();
            return;
        }

        var (syncOk, aiOk) = ConfigPairing.Apply(payload, Model.Settings, Model.Ai);
        LoadFromSettings();
        RefreshStatus();

        var imported = new List<string>();
        if (syncOk) imported.Add(L.T("云同步"));
        if (aiOk) imported.Add(L.T("AI 服务"));
        var summary = string.Join(" + ", imported);
        ShowFeedback(L.F("已导入：{0}，正在验证连接…", summary), ColorOnAir);
        Toast.MakeText(this, L.F("已成功导入：{0}", summary), ToastLength.Long)?.Show();

        if (aiOk) _ = Model.Ai.Check();
        if (syncOk) _ = RunSyncAsync();
    }

    private sealed class InsetListener(View topBar, int baseTopPad, View scroll, int baseBottomPad)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets != null)
            {
                var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
                if (bars != null)
                {
                    topBar.SetPadding(topBar.PaddingLeft, baseTopPad + bars.Top, topBar.PaddingRight, topBar.PaddingBottom);
                    scroll.SetPadding(scroll.PaddingLeft, scroll.PaddingTop, scroll.PaddingRight, baseBottomPad + bars.Bottom);
                }
            }
            return insets;
        }
    }
}
