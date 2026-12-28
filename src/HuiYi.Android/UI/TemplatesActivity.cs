using System.Text.Json;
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
using AndroidX.Activity;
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
using PopupMenu = AndroidX.AppCompat.Widget.PopupMenu;

namespace HuiYi.App.UI;

/// Meeting notes template center: browse all 15 built-in templates by category, inspect
/// sections/toggles, set default template, and create/copy/edit/delete custom templates.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.TemplatesActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.TemplatesActivity")]
public sealed class TemplatesActivity : AppCompatActivity
{
    private const string StateIsEditing = "templates_is_editing";
    private const string StateIsNewDraft = "templates_is_new_draft";
    private const string StateDraftJson = "templates_draft_json";
    private const string StateInitialJson = "templates_initial_json";

    private static int ColorInk => AppColors.Ink();
    private static int ColorMuted => AppColors.Muted();
    private static int ColorFaint => AppColors.Faint();
    private static int ColorLine => AppColors.Line();
    private static int ColorGround => AppColors.Ground();
    private static int ColorSubCard => AppColors.SurfaceRaised();
    private static int ColorTabTrack => AppColors.TabTrack();
    private static int ColorPrimary => AppColors.Primary();
    private static int ColorPrimarySoft => AppColors.PrimarySoft();
    private static int ColorPrimaryStroke => AppColors.PrimaryBorder();
    private static int ColorOnAir => AppColors.OnAir();
    private static int ColorOnAirSoft => AppColors.OnAirSoft();
    private static int ColorWarn => AppColors.Warn();
    private static int ColorWarnSoft => AppColors.WarnSoft();
    private static int ColorDanger => AppColors.Danger();
    private static int ColorDangerStroke => AppColors.DangerBorder();

    private static readonly (string Style, string LabelKey)[] StyleChoices =
    [
        ("dot", "普通列表"),
        ("check", "已确定（对勾）"),
        ("todo", "待办（方框）"),
        ("warn", "风险 / 问题（提醒）"),
    ];

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    public static Intent CreateIntent(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Intent(context, typeof(TemplatesActivity));
    }

    // List mode views
    private View? listPane;
    private ImageButton? backBtn;
    private TextView? titleText;
    private MaterialButton? newBtn;
    private ScrollView? listScroll;
    private LinearLayout? listContainer;

    // Editor mode views
    private View? editorPane;
    private ImageButton? editorBackBtn;
    private TextView? editorTitleText;
    private MaterialButton? saveBtn;
    private ScrollView? editorScroll;
    private View? editorActionsBar;
    private MaterialButton? editorDefaultBtn;
    private MaterialButton? editorCopyBtn;
    private MaterialButton? editorDeleteBtn;
    private TextView? aboutHeader;
    private TextInputLayout? nameLayout;
    private TextInputEditText? nameInput;
    private TextInputLayout? descLayout;
    private TextInputEditText? descInput;
    private TextInputLayout? focusLayout;
    private TextInputEditText? focusInput;
    private TextView? fixedHeader;
    private TextView? fixedDesc;
    private TextView? summaryTitle;
    private TextView? summarySub;
    private MaterialSwitch? summarySwitch;
    private TextView? topicsTitle;
    private TextView? topicsSub;
    private MaterialSwitch? topicsSwitch;
    private TextView? termsTitle;
    private TextView? termsSub;
    private MaterialSwitch? termsSwitch;
    private TextView? topicSectionsHeader;
    private TextView? topicSectionsHelp;
    private LinearLayout? topicSectionsContainer;
    private MaterialButton? addTopicSectionBtn;
    private TextView? sectionsHeader;
    private LinearLayout? sectionsContainer;
    private MaterialButton? addSectionBtn;
    private TextView? timeRuleText;

    private EditorBackCallback? backCallback;
    private AndroidX.AppCompat.App.AlertDialog? activeDialog;
    private PopupMenu? activePopup;

    private bool isStarted;
    private bool isEditing;
    private bool isNewDraft;
    private bool suppressEditorEvents;
    private NoteTemplate? editingTemplate;
    private string initialDraftJson = "";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_templates);

        BindViews();
        SetupInsets();
        ConfigureStatusBar();

        backCallback = new EditorBackCallback(this);
        OnBackPressedDispatcher.AddCallback(this, backCallback);

        RestoreDraftState(savedInstanceState);
        WireEvents();

        if (isEditing && editingTemplate != null)
            LoadEditorFields();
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

    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(StateIsEditing, isEditing);
        outState.PutBoolean(StateIsNewDraft, isNewDraft);
        if (isEditing && editingTemplate != null)
        {
            outState.PutString(StateDraftJson, JsonSerializer.Serialize(editingTemplate, Json.Options));
            outState.PutString(StateInitialJson, initialDraftJson);
        }
    }

    protected override void OnDestroy()
    {
        SubscribeEvents(false);
        activePopup?.Dismiss();
        activePopup = null;
        activeDialog?.Dismiss();
        activeDialog = null;
        base.OnDestroy();
    }

    private void BindViews()
    {
        listPane = FindViewById<View>(Resource.Id.templatesListPane);
        backBtn = FindViewById<ImageButton>(Resource.Id.templatesBackBtn);
        titleText = FindViewById<TextView>(Resource.Id.templatesTitleText);
        newBtn = FindViewById<MaterialButton>(Resource.Id.templatesNewBtn);
        listScroll = FindViewById<ScrollView>(Resource.Id.templatesListScroll);
        listContainer = FindViewById<LinearLayout>(Resource.Id.templatesListContainer);

        editorPane = FindViewById<View>(Resource.Id.templatesEditorPane);
        editorBackBtn = FindViewById<ImageButton>(Resource.Id.templatesEditorBackBtn);
        editorTitleText = FindViewById<TextView>(Resource.Id.templatesEditorTitleText);
        saveBtn = FindViewById<MaterialButton>(Resource.Id.templatesSaveBtn);
        editorScroll = FindViewById<ScrollView>(Resource.Id.templatesEditorScroll);
        editorActionsBar = FindViewById<View>(Resource.Id.templatesEditorActionsBar);
        editorDefaultBtn = FindViewById<MaterialButton>(Resource.Id.templatesEditorDefaultBtn);
        editorCopyBtn = FindViewById<MaterialButton>(Resource.Id.templatesEditorCopyBtn);
        editorDeleteBtn = FindViewById<MaterialButton>(Resource.Id.templatesEditorDeleteBtn);
        aboutHeader = FindViewById<TextView>(Resource.Id.templatesAboutHeader);
        nameLayout = FindViewById<TextInputLayout>(Resource.Id.templatesNameLayout);
        nameInput = FindViewById<TextInputEditText>(Resource.Id.templatesNameInput);
        descLayout = FindViewById<TextInputLayout>(Resource.Id.templatesDescLayout);
        descInput = FindViewById<TextInputEditText>(Resource.Id.templatesDescInput);
        focusLayout = FindViewById<TextInputLayout>(Resource.Id.templatesFocusLayout);
        focusInput = FindViewById<TextInputEditText>(Resource.Id.templatesFocusInput);
        fixedHeader = FindViewById<TextView>(Resource.Id.templatesFixedHeader);
        fixedDesc = FindViewById<TextView>(Resource.Id.templatesFixedDesc);
        summaryTitle = FindViewById<TextView>(Resource.Id.templatesSummaryTitle);
        summarySub = FindViewById<TextView>(Resource.Id.templatesSummarySub);
        summarySwitch = FindViewById<MaterialSwitch>(Resource.Id.templatesSummarySwitch);
        topicsTitle = FindViewById<TextView>(Resource.Id.templatesTopicsTitle);
        topicsSub = FindViewById<TextView>(Resource.Id.templatesTopicsSub);
        topicsSwitch = FindViewById<MaterialSwitch>(Resource.Id.templatesTopicsSwitch);
        termsTitle = FindViewById<TextView>(Resource.Id.templatesTermsTitle);
        termsSub = FindViewById<TextView>(Resource.Id.templatesTermsSub);
        termsSwitch = FindViewById<MaterialSwitch>(Resource.Id.templatesTermsSwitch);
        topicSectionsHeader = FindViewById<TextView>(Resource.Id.templatesTopicSectionsHeader);
        topicSectionsHelp = FindViewById<TextView>(Resource.Id.templatesTopicSectionsHelp);
        topicSectionsContainer = FindViewById<LinearLayout>(Resource.Id.templatesTopicSectionsContainer);
        addTopicSectionBtn = FindViewById<MaterialButton>(Resource.Id.templatesAddTopicSectionBtn);
        sectionsHeader = FindViewById<TextView>(Resource.Id.templatesSectionsHeader);
        sectionsContainer = FindViewById<LinearLayout>(Resource.Id.templatesSectionsContainer);
        addSectionBtn = FindViewById<MaterialButton>(Resource.Id.templatesAddSectionBtn);
        timeRuleText = FindViewById<TextView>(Resource.Id.templatesTimeRuleText);
    }

    private void SetupInsets()
    {
        var root = FindViewById<View>(Resource.Id.templatesRoot);
        var listTopBar = FindViewById<View>(Resource.Id.templatesListTopBar);
        var editorTopBar = FindViewById<View>(Resource.Id.templatesEditorTopBar);
        if (root == null) return;

        ViewCompat.SetOnApplyWindowInsetsListener(root, new TemplatesInsetsListener(
            listTopBar, listScroll, editorTopBar, editorScroll));
        ViewCompat.RequestApplyInsets(root);
    }

    private void ConfigureStatusBar() => AppColors.ApplyStatusBar(this);

    private void RestoreDraftState(Bundle? savedInstanceState)
    {
        if (savedInstanceState == null || !savedInstanceState.GetBoolean(StateIsEditing, false))
            return;

        var json = savedInstanceState.GetString(StateDraftJson);
        if (string.IsNullOrWhiteSpace(json)) return;

        try
        {
            var restored = JsonSerializer.Deserialize<NoteTemplate>(json, Json.Options);
            if (restored == null) return;
            restored.BuiltIn = false;
            restored.Sections ??= [];
            editingTemplate = restored;
            isEditing = true;
            isNewDraft = savedInstanceState.GetBoolean(StateIsNewDraft, false);
            initialDraftJson = savedInstanceState.GetString(StateInitialJson) ?? "";
        }
        catch
        {
            isEditing = false;
            editingTemplate = null;
        }
    }

    private void WireEvents()
    {
        if (backBtn != null) backBtn.Click += (_, _) => Finish();
        if (newBtn != null) newBtn.Click += (_, _) => StartNewTemplate();

        if (editorBackBtn != null) editorBackBtn.Click += (_, _) => RequestExitEditor();
        if (saveBtn != null) saveBtn.Click += (_, _) => SaveCurrentTemplate();
        if (editorDefaultBtn != null) editorDefaultBtn.Click += (_, _) => SetEditingTemplateAsDefault();
        if (editorCopyBtn != null) editorCopyBtn.Click += (_, _) => CopyEditingTemplate();
        if (editorDeleteBtn != null) editorDeleteBtn.Click += (_, _) =>
        {
            if (editingTemplate != null && !isNewDraft)
                ConfirmDeleteTemplate(editingTemplate);
        };
        if (addTopicSectionBtn != null)
            addTopicSectionBtn.Click += (_, _) => ShowSectionEditorDialog(editIndex: null, defaultPlacement: NoteSectionPlacement.Topic);
        if (addSectionBtn != null)
            addSectionBtn.Click += (_, _) => ShowSectionEditorDialog(editIndex: null, defaultPlacement: NoteSectionPlacement.Meeting);

        if (nameInput != null)
        {
            nameInput.TextChanged += (_, _) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.Name = nameInput.Text ?? "";
                if (nameLayout != null && !string.IsNullOrWhiteSpace(editingTemplate.Name))
                    nameLayout.Error = null;
            };
        }
        if (descInput != null)
        {
            descInput.TextChanged += (_, _) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.Description = descInput.Text ?? "";
            };
        }
        if (focusInput != null)
        {
            focusInput.TextChanged += (_, _) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.Focus = focusInput.Text ?? "";
            };
        }

        if (summarySwitch != null)
        {
            summarySwitch.CheckedChange += (_, args) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.Summary = args.IsChecked;
            };
        }
        if (topicsSwitch != null)
        {
            topicsSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.SetTimeline(args.IsChecked);
                RenderEditorSections();
            };
        }
        if (termsSwitch != null)
        {
            termsSwitch.CheckedChange += (_, args) =>
            {
                if (suppressEditorEvents || editingTemplate == null) return;
                editingTemplate.Terms = args.IsChecked;
            };
        }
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
        RenderTemplateList();
        SyncEditorModeChrome();
        if (isEditing && editingTemplate != null)
            RenderEditorSections();
    }

    private void RenderLocalizedCopy()
    {
        if (backBtn != null) backBtn.ContentDescription = L.T("返回");
        if (titleText != null) titleText.Text = L.T("模板中心");
        if (newBtn != null) newBtn.Text = L.T("＋ 新建模板");

        if (editorBackBtn != null) editorBackBtn.ContentDescription = L.T("返回");
        if (editorTitleText != null)
            editorTitleText.Text = isNewDraft ? L.T("新建模板") : L.T("编辑模板");
        if (saveBtn != null) saveBtn.Text = L.T("保存");

        if (editorCopyBtn != null) editorCopyBtn.Text = L.T("复制一份");
        if (editorDeleteBtn != null) editorDeleteBtn.Text = L.T("删除");

        if (aboutHeader != null) aboutHeader.Text = L.T("说明");
        if (nameLayout != null)
        {
            nameLayout.Hint = L.T("模板名称");
            nameLayout.HelperText = L.T("给模板起个名字");
            if (nameLayout.Error != null) nameLayout.Error = L.T("请输入模板名称");
        }
        if (descLayout != null)
        {
            descLayout.Hint = L.T("适用场景");
            descLayout.HelperText = L.T("一句话说明这个模板适合什么会议");
        }
        if (focusLayout != null)
        {
            focusLayout.Hint = L.T("关注重点");
            focusLayout.PlaceholderText = L.T("例如：每条风险都要写清影响和负责人");
            focusLayout.HelperText = L.T("告诉 AI 这类会议最该抓住什么");
        }

        if (fixedHeader != null) fixedHeader.Text = L.T("纪要结构");
        if (fixedDesc != null)
        {
            fixedDesc.Visibility = ViewStates.Gone;
        }
        if (summaryTitle != null) summaryTitle.Text = L.T("概要");
        if (summarySub != null) summarySub.Text = L.T("概括整场会议");
        if (topicsTitle != null) topicsTitle.Text = L.T("议题时间线");
        if (topicsSub != null) topicsSub.Text = L.T("每个议题有一句概述和最多 4 条带时间的要点");
        if (termsTitle != null) termsTitle.Text = L.T("人名与术语");
        if (termsSub != null) termsSub.Text = L.T("纠正识别错的人名，解释陌生术语");

        if (topicSectionsHeader != null) topicSectionsHeader.Text = L.T("每个议题下");
        if (addTopicSectionBtn != null) addTopicSectionBtn.Text = L.T("＋ 添加议题栏目");
        if (sectionsHeader != null) sectionsHeader.Text = L.T("整场会议末尾");
        if (addSectionBtn != null) addSectionBtn.Text = L.T("＋ 添加整场栏目");
        if (timeRuleText != null)
            timeRuleText.Text = L.T("纪要里所有时间都写真实时间：议题和要点标会上的钟点（如 14:05），截止日期、里程碑、下次会议换算成具体日期（如 11月6日（周三））。");
    }

    // MARK: List Mode

    private void RenderTemplateList()
    {
        if (listContainer == null) return;
        listContainer.RemoveAllViews();

        var dp = Resources!.DisplayMetrics!.Density;
        var availWidthPx = Math.Max((int)(240 * dp), Resources.DisplayMetrics.WidthPixels - (int)(64 * dp));
        var activeDefault = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates);
        var activeDefaultName = activeDefault.BuiltIn ? L.T(activeDefault.Name) : activeDefault.Name;

        var subtitle = new TextView(this)
        {
            Text = L.T("选一个模板，AI 就按它的结构写纪要。"),
            TextSize = 13f,
        };
        subtitle.SetTextColor(new Color(ColorMuted));
        subtitle.SetLineSpacing(0f, 1.35f);
        listContainer.AddView(subtitle);

        var defaultBanner = new TextView(this)
        {
            Text = L.F("当前默认：{0}", activeDefaultName),
            TextSize = 12.5f,
        };
        defaultBanner.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        defaultBanner.SetTextColor(new Color(ColorPrimary));
        var bannerBg = LiveNotesViewBuilder.MakeRounded(ColorPrimarySoft, 10 * dp);
        bannerBg.SetStroke((int)Math.Max(1, dp), new Color(ColorPrimaryStroke));
        defaultBanner.Background = bannerBg;
        defaultBanner.SetPadding((int)(12 * dp), (int)(8 * dp), (int)(12 * dp), (int)(8 * dp));
        defaultBanner.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
            BottomMargin = (int)(6 * dp),
        };
        listContainer.AddView(defaultBanner);

        // User custom templates under 「我的模板」
        listContainer.AddView(CreateCategoryHeader(L.T("我的模板"), Model.MyTemplates.Count, dp));
        if (Model.MyTemplates.Count == 0)
        {
            listContainer.AddView(CreateEmptyCustomCard(dp));
        }
        else
        {
            foreach (var custom in Model.MyTemplates)
                listContainer.AddView(CreateTemplateCard(custom, activeDefault.Id, dp, availWidthPx));
        }

        // All 15 built-in templates grouped by category
        foreach (var group in NoteTemplates.BuiltIn.GroupBy(t => t.Category))
        {
            listContainer.AddView(CreateCategoryHeader(L.T(group.Key), group.Count(), dp));
            foreach (var builtIn in group)
                listContainer.AddView(CreateTemplateCard(builtIn, activeDefault.Id, dp, availWidthPx));
        }
    }

    private View CreateCategoryHeader(string title, int count, float dp)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(14 * dp),
            BottomMargin = (int)(8 * dp),
        };

        var titleView = new TextView(this)
        {
            Text = title,
            TextSize = 13f,
        };
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        titleView.SetTextColor(new Color(ColorMuted));
        row.AddView(titleView);

        var countView = new TextView(this)
        {
            Text = count.ToString(),
            TextSize = 11.5f,
        };
        countView.SetTextColor(new Color(ColorFaint));
        countView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(6 * dp),
        };
        row.AddView(countView);

        return row;
    }

    private View CreateEmptyCustomCard(float dp)
    {
        var card = new MaterialCardView(this)
        {
            Radius = 14f * dp,
            CardElevation = 0f,
            StrokeWidth = (int)Math.Max(1, dp),
            StrokeColor = ColorLine,
        };
        card.SetCardBackgroundColor(AppColors.Surface(this));
        card.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            BottomMargin = (int)(4 * dp),
        };

        var tv = new TextView(this)
        {
            Text = L.T("还没有自定义模板，可点右上角「＋ 新建模板」，或点内置模板「复制并自定义」。"),
            TextSize = 13f,
        };
        tv.SetTextColor(new Color(ColorMuted));
        tv.SetLineSpacing(0f, 1.38f);
        tv.SetPadding((int)(16 * dp), (int)(14 * dp), (int)(16 * dp), (int)(14 * dp));
        card.AddView(tv);
        return card;
    }

    private View CreateTemplateCard(NoteTemplate template, string activeDefaultId, float dp, int availWidthPx)
    {
        var isDefault = template.Id == activeDefaultId;
        var card = new MaterialCardView(this)
        {
            Radius = 14f * dp,
            CardElevation = 0f,
            StrokeWidth = (int)Math.Max(1, (isDefault ? 1.5f : 1f) * dp),
            StrokeColor = isDefault ? ColorPrimary : ColorLine,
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
        body.SetPadding(
            (int)(16 * dp),
            (int)(14 * dp),
            (int)((template.BuiltIn ? 16 : 8) * dp),
            (int)(14 * dp));

        var headRow = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        headRow.SetGravity(GravityFlags.CenterVertical);

        var nameView = new TextView(this)
        {
            Text = template.BuiltIn ? L.T(template.Name) : template.Name,
            TextSize = 15.5f,
        };
        nameView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        nameView.SetTextColor(new Color(ColorInk));
        nameView.SetMaxLines(2);
        nameView.Ellipsize = TextUtils.TruncateAt.End;
        nameView.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        headRow.AddView(nameView);

        if (isDefault)
        {
            var badge = MakeBadge(L.T("✓ 当前默认"), ColorPrimary, ColorPrimarySoft, dp);
            badge.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WrapContent,
                ViewGroup.LayoutParams.WrapContent)
            {
                LeftMargin = (int)(8 * dp),
            };
            headRow.AddView(badge);
        }

        if (!template.BuiltIn)
        {
            var moreBtn = new ImageButton(this)
            {
                ContentDescription = L.T("更多操作"),
            };
            moreBtn.SetImageResource(Resource.Drawable.ic_more_vert);
            moreBtn.SetScaleType(ImageView.ScaleType.CenterInside);
            moreBtn.SetBackgroundResource(ResolveSelectableBorderless());
            moreBtn.LayoutParameters = new LinearLayout.LayoutParams((int)(38 * dp), (int)(38 * dp))
            {
                LeftMargin = (int)(4 * dp),
            };
            moreBtn.Click += (_, _) => ShowCustomTemplateMenu(moreBtn, template);
            headRow.AddView(moreBtn);
        }

        body.AddView(headRow);

        var descRaw = template.Description.Trim();
        var descText = descRaw.Length > 0
            ? (template.BuiltIn ? L.T(descRaw) : descRaw)
            : L.F("{0} 个部分", template.Sections.Count);

        var descView = new TextView(this)
        {
            Text = descText,
            TextSize = 13f,
        };
        descView.SetTextColor(new Color(ColorMuted));
        descView.SetLineSpacing(0f, 1.32f);
        descView.SetMaxLines(2);
        descView.Ellipsize = TextUtils.TruncateAt.End;
        descView.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * dp),
            RightMargin = (int)((template.BuiltIn ? 0 : 8) * dp),
        };
        body.AddView(descView);

        var chips = new List<View>
        {
            MakeBadge(L.F("{0} 个部分", template.Sections.Count), ColorMuted, ColorGround, dp),
        };
        if (template.Topics) chips.Add(MakeBadge(L.T("议题时间线"), ColorPrimary, ColorPrimarySoft, dp));
        if (template.Terms) chips.Add(MakeBadge(L.T("人名与术语"), ColorPrimary, ColorPrimarySoft, dp));

        var flow = LiveNotesViewBuilder.CreateFlowRows(this, chips, availWidthPx, (int)(6 * dp), (int)(6 * dp));
        flow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
            RightMargin = (int)((template.BuiltIn ? 0 : 8) * dp),
        };
        body.AddView(flow);

        card.AddView(body);
        card.Click += (_, _) =>
        {
            if (template.BuiltIn) ShowBuiltInDetailDialog(template);
            else OpenEditor(template.EditableCopy(), isNewDraft: false);
        };

        return card;
    }

    private void ShowCustomTemplateMenu(View anchor, NoteTemplate template)
    {
        activePopup?.Dismiss();
        var activeDefaultId = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates).Id;
        var menu = new PopupMenu(this, anchor);
        menu.Menu.Add(0, 1, 0, L.T("编辑"));
        if (template.Id != activeDefaultId)
            menu.Menu.Add(0, 2, 1, L.T("设为默认"));
        menu.Menu.Add(0, 3, 2, L.T("复制一份"));
        menu.Menu.Add(0, 4, 3, L.T("删除"));

        menu.MenuItemClick += (_, args) =>
        {
            var latest = Model.MyTemplates.FirstOrDefault(t => t.Id == template.Id);
            if (latest == null) return;

            switch (args.Item?.ItemId)
            {
                case 1:
                    OpenEditor(latest.EditableCopy(), isNewDraft: false);
                    break;
                case 2:
                    SetDefaultTemplate(latest.Id);
                    break;
                case 3:
                    OpenEditor(latest.CopyAsMine(BuildUniqueCopyName(latest)), isNewDraft: true);
                    break;
                case 4:
                    ConfirmDeleteTemplate(latest);
                    break;
            }
        };

        activePopup = menu;
        menu.Show();
    }

    // MARK: Built-In Detail Dialog

    private void ShowBuiltInDetailDialog(NoteTemplate template)
    {
        var dp = Resources!.DisplayMetrics!.Density;
        var activeDefaultId = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates).Id;
        var isDefault = template.Id == activeDefaultId;
        var availWidthPx = Math.Max((int)(220 * dp), Resources.DisplayMetrics.WidthPixels - (int)(120 * dp));

        var scroll = new ScrollView(this);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding((int)(20 * dp), (int)(8 * dp), (int)(20 * dp), (int)(8 * dp));

        var badgeRow = new List<View>
        {
            MakeBadge(L.F("内置 · {0}", L.T(template.Category)), ColorPrimary, ColorPrimarySoft, dp),
        };
        if (isDefault)
            badgeRow.Add(MakeBadge(L.T("✓ 当前默认"), ColorOnAir, ColorOnAirSoft, dp));
        root.AddView(LiveNotesViewBuilder.CreateFlowRows(this, badgeRow, availWidthPx, (int)(6 * dp), (int)(6 * dp)));

        var descText = new TextView(this)
        {
            Text = L.T(template.Description),
            TextSize = 14f,
        };
        descText.SetTextColor(new Color(ColorInk));
        descText.SetLineSpacing(0f, 1.38f);
        descText.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(10 * dp),
        };
        root.AddView(descText);

        root.AddView(MakeDialogSectionLabel(L.T("关注重点"), dp, topDp: 14));
        var focusText = new TextView(this)
        {
            Text = template.Focus.Length > 0 ? L.T(template.Focus) : "—",
            TextSize = 13.5f,
        };
        focusText.SetTextColor(new Color(ColorMuted));
        focusText.SetLineSpacing(0f, 1.38f);
        focusText.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(4 * dp),
        };
        root.AddView(focusText);

        root.AddView(MakeDialogSectionLabel(L.T("纪要结构"), dp, topDp: 14));
        root.AddView(MakeTogglePreviewRow(L.T("概要"), template.Summary, dp));
        root.AddView(MakeTogglePreviewRow(L.T("议题时间线"), template.Topics, dp));
        root.AddView(MakeTogglePreviewRow(L.T("人名与术语"), template.Terms, dp));

        root.AddView(MakeDialogSectionLabel(L.F("纪要包含 · {0} 个部分", template.Sections.Count), dp, topDp: 16));
        foreach (var section in template.Sections)
        {
            var card = new LinearLayout(this) { Orientation = Orientation.Vertical };
            var bg = LiveNotesViewBuilder.MakeRounded(ColorSubCard, 10 * dp);
            bg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
            card.Background = bg;
            card.SetPadding((int)(12 * dp), (int)(10 * dp), (int)(12 * dp), (int)(10 * dp));
            card.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(8 * dp),
            };

            var secTitle = new TextView(this)
            {
                Text = L.T(section.Title),
                TextSize = 14f,
            };
            secTitle.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
            secTitle.SetTextColor(new Color(ColorInk));
            card.AddView(secTitle);

            var secBadges = BuildSectionBadges(section, dp);
            var badgesFlow = LiveNotesViewBuilder.CreateFlowRows(this, secBadges, availWidthPx, (int)(6 * dp), (int)(4 * dp));
            badgesFlow.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(6 * dp),
            };
            card.AddView(badgesFlow);

            if (!string.IsNullOrWhiteSpace(section.Instruction))
            {
                var inst = new TextView(this)
                {
                    Text = L.T(section.Instruction),
                    TextSize = 12.5f,
                };
                inst.SetTextColor(new Color(ColorMuted));
                inst.SetLineSpacing(0f, 1.35f);
                inst.LayoutParameters = new LinearLayout.LayoutParams(
                    ViewGroup.LayoutParams.MatchParent,
                    ViewGroup.LayoutParams.WrapContent)
                {
                    TopMargin = (int)(6 * dp),
                };
                card.AddView(inst);
            }

            root.AddView(card);
        }

        scroll.AddView(root);

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T(template.Name))!
            .SetView(scroll)!
            .SetPositiveButton(L.T("复制并自定义"), (_, _) =>
            {
                var copy = template.CopyAsMine(BuildUniqueCopyName(template));
                OpenEditor(copy, isNewDraft: true);
            })!
            .SetNeutralButton(isDefault ? L.T("✓ 当前默认") : L.T("设为默认"), (_, _) =>
            {
                if (!isDefault) SetDefaultTemplate(template.Id);
            })!
            .SetNegativeButton(L.T("关闭"), (_, _) => { })!
            .Show()!;

        activeDialog = dialog;
        var neutralBtn = dialog.GetButton((int)DialogButtonType.Neutral);
        if (neutralBtn != null && isDefault)
            neutralBtn.Enabled = false;
    }

    private View MakeTogglePreviewRow(string label, bool enabled, float dp)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * dp),
        };

        var tv = new TextView(this)
        {
            Text = label,
            TextSize = 13.5f,
        };
        tv.SetTextColor(new Color(ColorInk));
        tv.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        row.AddView(tv);

        var pill = MakeBadge(
            enabled ? L.T("已开启") : L.T("未开启"),
            enabled ? ColorOnAir : ColorMuted,
            enabled ? ColorOnAirSoft : ColorTabTrack,
            dp);
        row.AddView(pill);
        return row;
    }

    // MARK: Editor Mode

    private void StartNewTemplate()
    {
        var blank = new NoteTemplate
        {
            Id = "my-" + Guid.NewGuid().ToString("N")[..8],
            Name = "",
            Category = "我的模板",
            Description = "",
            Focus = "",
            Configurable = true,
            Summary = true,
            Topics = true,
            Terms = true,
            BuiltIn = false,
            Sections =
            [
                new()
                {
                    Key = "conclusions",
                    Title = L.T("决策与结论"),
                    Style = "check",
                    Placement = NoteSectionPlacement.Meeting,
                    Instruction = L.T("会上明确定下来的事项，每条一句"),
                },
                new()
                {
                    Key = "todos",
                    Title = L.T("待办事项"),
                    Style = "todo",
                    Owner = true,
                    Due = true,
                    Placement = NoteSectionPlacement.Meeting,
                    Instruction = L.T("有人认领的具体行动，写清负责人和截止日期"),
                },
            ],
        };
        OpenEditor(blank, isNewDraft: true);
    }

    private void OpenEditor(NoteTemplate template, bool isNewDraft)
    {
        template.BuiltIn = false;
        template.Category = "我的模板";
        template.Sections ??= [];

        editingTemplate = template;
        this.isNewDraft = isNewDraft;
        isEditing = true;
        initialDraftJson = JsonSerializer.Serialize(editingTemplate, Json.Options);

        LoadEditorFields();
        RefreshAll();
        editorScroll?.Post(() => editorScroll?.ScrollTo(0, 0));
    }

    private void LoadEditorFields()
    {
        if (editingTemplate == null) return;
        suppressEditorEvents = true;
        try
        {
            if (nameLayout != null) nameLayout.Error = null;
            if (nameInput != null) nameInput.Text = editingTemplate.Name;
            if (descInput != null) descInput.Text = editingTemplate.Description;
            if (focusInput != null) focusInput.Text = editingTemplate.Focus;
            if (summarySwitch != null) summarySwitch.Checked = editingTemplate.Summary;
            if (topicsSwitch != null) topicsSwitch.Checked = editingTemplate.Topics;
            if (termsSwitch != null) termsSwitch.Checked = editingTemplate.Terms;
        }
        finally
        {
            suppressEditorEvents = false;
        }
    }

    private void SyncEditorModeChrome()
    {
        if (listPane != null) listPane.Visibility = isEditing ? ViewStates.Gone : ViewStates.Visible;
        if (editorPane != null) editorPane.Visibility = isEditing ? ViewStates.Visible : ViewStates.Gone;
        if (backCallback != null) backCallback.Enabled = isEditing;

        if (!isEditing || editingTemplate == null) return;

        var showExistingActions = !isNewDraft;
        if (editorActionsBar != null)
            editorActionsBar.Visibility = showExistingActions ? ViewStates.Visible : ViewStates.Gone;

        if (editorDefaultBtn != null && showExistingActions)
        {
            var activeDefaultId = NoteTemplates.Find(Model.Settings.DefaultTemplateId, Model.MyTemplates).Id;
            var isDefault = editingTemplate.Id == activeDefaultId;
            editorDefaultBtn.Text = isDefault ? L.T("✓ 当前默认") : L.T("设为默认");
            editorDefaultBtn.Enabled = !isDefault;
            editorDefaultBtn.SetTextColor(new Color(isDefault ? ColorOnAir : ColorPrimary));
            editorDefaultBtn.StrokeColor = ColorStateList.ValueOf(new Color(isDefault ? ColorOnAirSoft : ColorLine));
        }

        if (editorDeleteBtn != null && showExistingActions)
        {
            editorDeleteBtn.StrokeColor = ColorStateList.ValueOf(new Color(ColorDangerStroke));
            editorDeleteBtn.SetTextColor(new Color(ColorDanger));
        }
    }

    private void RenderEditorSections()
    {
        if (sectionsContainer == null || topicSectionsContainer == null || editingTemplate == null) return;
        topicSectionsContainer.RemoveAllViews();
        sectionsContainer.RemoveAllViews();

        var dp = Resources!.DisplayMetrics!.Density;
        var availWidthPx = Math.Max((int)(200 * dp), Resources.DisplayMetrics.WidthPixels - (int)(88 * dp));

        var topicGroup = editingTemplate.Sections
            .Where(s => editingTemplate.PlacementOf(s) == NoteSectionPlacement.Topic)
            .ToList();
        var meetingGroup = editingTemplate.Sections
            .Where(s => editingTemplate.PlacementOf(s) == NoteSectionPlacement.Meeting)
            .ToList();

        if (topicSectionsHelp != null)
        {
            var helpKey = !editingTemplate.Topics
                ? "时间线关闭时，议题栏目按下列顺序汇总在会议末尾，排在整场栏目之前。重新开启后恢复到每个议题下。"
                : null;
            topicSectionsHelp.Visibility = helpKey != null ? ViewStates.Visible : ViewStates.Gone;
            if (helpKey != null) topicSectionsHelp.Text = L.T(helpKey);
        }

        for (var i = 0; i < topicGroup.Count; i++)
        {
            topicSectionsContainer.AddView(
                CreateEditorSectionCard(topicGroup, i, NoteSectionPlacement.Topic, dp, availWidthPx));
        }

        if (meetingGroup.Count == 0)
        {
            var empty = new TextView(this)
            {
                Text = L.T("未添加整场栏目。"),
                TextSize = 12.5f,
            };
            empty.SetTextColor(new Color(ColorMuted));
            empty.SetPadding(0, (int)(2 * dp), 0, (int)(4 * dp));
            sectionsContainer.AddView(empty);
        }
        else
        {
            for (var i = 0; i < meetingGroup.Count; i++)
            {
                sectionsContainer.AddView(
                    CreateEditorSectionCard(meetingGroup, i, NoteSectionPlacement.Meeting, dp, availWidthPx));
            }
        }
    }

    private View CreateEditorSectionCard(
        List<TemplateSection> group,
        int index,
        NoteSectionPlacement placement,
        float dp,
        int availWidthPx)
    {
        var section = group[index];
        var count = group.Count;
        var card = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            Clickable = true,
            Focusable = true,
        };
        var bg = LiveNotesViewBuilder.MakeRounded(ColorSubCard, 10 * dp);
        bg.SetStroke((int)Math.Max(1, dp), new Color(ColorLine));
        card.Background = bg;
        card.SetPadding((int)(12 * dp), (int)(12 * dp), (int)(12 * dp), (int)(8 * dp));
        card.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = index == 0 ? 0 : (int)(10 * dp),
        };

        var titleView = new TextView(this)
        {
            Text = $"{index + 1}. {section.Title}",
            TextSize = 14.5f,
        };
        titleView.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        titleView.SetTextColor(new Color(ColorInk));
        card.AddView(titleView);

        var badges = BuildSectionBadges(section, dp);
        var badgesFlow = LiveNotesViewBuilder.CreateFlowRows(this, badges, availWidthPx, (int)(6 * dp), (int)(4 * dp));
        badgesFlow.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * dp),
        };
        card.AddView(badgesFlow);

        if (!string.IsNullOrWhiteSpace(section.Instruction))
        {
            var instView = new TextView(this)
            {
                Text = section.Instruction,
                TextSize = 12.5f,
            };
            instView.SetTextColor(new Color(ColorMuted));
            instView.SetLineSpacing(0f, 1.32f);
            instView.LayoutParameters = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MatchParent,
                ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = (int)(6 * dp),
            };
            card.AddView(instView);
        }

        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        actions.SetGravity(GravityFlags.CenterVertical);
        actions.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(8 * dp),
        };

        var upBtn = MakeCompactActionButton("↑", ColorMuted, enabled: index > 0, dp);
        upBtn.ContentDescription = L.T("上移");
        upBtn.Click += (_, _) => MoveSectionInGroup(group, index, index - 1);
        actions.AddView(upBtn);

        var downBtn = MakeCompactActionButton("↓", ColorMuted, enabled: index < count - 1, dp);
        downBtn.ContentDescription = L.T("下移");
        downBtn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(4 * dp),
        };
        downBtn.Click += (_, _) => MoveSectionInGroup(group, index, index + 1);
        actions.AddView(downBtn);

        var spacer = new View(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(0, 0, 1f),
        };
        actions.AddView(spacer);

        var editBtn = MakeCompactActionButton(L.T("编辑"), ColorPrimary, enabled: true, dp);
        editBtn.Click += (_, _) => OpenSectionByReference(section);
        actions.AddView(editBtn);

        var delBtn = MakeCompactActionButton(L.T("删除"), ColorDanger, enabled: true, dp);
        delBtn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = (int)(4 * dp),
        };
        delBtn.Click += (_, _) => RemoveSection(section);
        actions.AddView(delBtn);

        card.AddView(actions);

        var destination = placement == NoteSectionPlacement.Topic
            ? NoteSectionPlacement.Meeting
            : NoteSectionPlacement.Topic;
        var moveBtn = MakeCompactActionButton(
            destination == NoteSectionPlacement.Topic ? L.T("移到每个议题下") : L.T("移到整场会议末尾"),
            ColorPrimary,
            enabled: true,
            dp);
        moveBtn.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WrapContent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(6 * dp),
        };
        moveBtn.Click += (_, _) => SwitchSectionPlacement(section, destination);
        card.AddView(moveBtn);

        card.Click += (_, _) => OpenSectionByReference(section);

        return card;
    }

    private void MoveSectionInGroup(List<TemplateSection> group, int fromGroupIdx, int toGroupIdx)
    {
        if (editingTemplate == null || toGroupIdx < 0 || toGroupIdx >= group.Count) return;
        var fromIdx = editingTemplate.Sections.IndexOf(group[fromGroupIdx]);
        var toIdx = editingTemplate.Sections.IndexOf(group[toGroupIdx]);
        if (fromIdx < 0 || toIdx < 0) return;

        (editingTemplate.Sections[fromIdx], editingTemplate.Sections[toIdx]) =
            (editingTemplate.Sections[toIdx], editingTemplate.Sections[fromIdx]);
        RenderEditorSections();
    }

    private void SwitchSectionPlacement(TemplateSection section, NoteSectionPlacement destination)
    {
        if (editingTemplate == null) return;
        section.Placement = destination;
        editingTemplate.Sections.Remove(section);
        editingTemplate.Sections.Add(section);
        RenderEditorSections();
    }

    private void OpenSectionByReference(TemplateSection section)
    {
        if (editingTemplate == null) return;
        var idx = editingTemplate.Sections.IndexOf(section);
        if (idx >= 0) ShowSectionEditorDialog(idx, editingTemplate.PlacementOf(section));
    }

    private void RemoveSection(TemplateSection section)
    {
        if (editingTemplate == null) return;
        if (editingTemplate.Sections.Remove(section))
            RenderEditorSections();
    }

    private void ShowSectionEditorDialog(int? editIndex, NoteSectionPlacement defaultPlacement = NoteSectionPlacement.Meeting)
    {
        if (editingTemplate == null) return;
        var existing = editIndex is int idx && idx >= 0 && idx < editingTemplate.Sections.Count
            ? editingTemplate.Sections[idx]
            : null;

        var dp = Resources!.DisplayMetrics!.Density;
        var scroll = new ScrollView(this);
        var body = new LinearLayout(this) { Orientation = Orientation.Vertical };
        body.SetPadding((int)(20 * dp), (int)(10 * dp), (int)(20 * dp), (int)(6 * dp));

        var titleLayout = new TextInputLayout(this)
        {
            Hint = L.T("这一部分的标题"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        titleLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);

        var titleEdit = new TextInputEditText(titleLayout.Context!)
        {
            Text = existing?.Title ?? "",
            InputType = InputTypes.ClassText,
        };
        titleEdit.SetFilters([new InputFilterLengthFilter(60)]);
        titleEdit.SetSingleLine(true);
        titleLayout.AddView(titleEdit);
        body.AddView(titleLayout);

        var instLayout = new TextInputLayout(this)
        {
            Hint = L.T("AI 在这里写什么（一句话）"),
            BoxBackgroundMode = TextInputLayout.BoxBackgroundOutline,
        };
        instLayout.SetBoxCornerRadii(10 * dp, 10 * dp, 10 * dp, 10 * dp);
        instLayout.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(12 * dp),
        };

        var instEdit = new TextInputEditText(instLayout.Context!)
        {
            Text = existing?.Instruction ?? "",
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine,
            Gravity = GravityFlags.Top | GravityFlags.Start,
        };
        instEdit.SetMinLines(2);
        instEdit.SetMaxLines(4);
        instLayout.AddView(instEdit);
        body.AddView(instLayout);

        body.AddView(MakeDialogSectionLabel(L.T("列表样式"), dp, topDp: 14));

        var currentStyle = NormalizeStyle(existing?.Style);
        var radioGroup = new RadioGroup(this) { Orientation = Orientation.Vertical };
        radioGroup.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(4 * dp),
        };

        var styleButtons = new List<(string Style, RadioButton Button)>();
        foreach (var (style, labelKey) in StyleChoices)
        {
            var rb = new RadioButton(this)
            {
                Id = View.GenerateViewId(),
                Text = L.T(labelKey),
                TextSize = 14f,
            };
            rb.SetTextColor(new Color(ColorInk));
            rb.SetPadding((int)(4 * dp), (int)(6 * dp), (int)(4 * dp), (int)(6 * dp));
            radioGroup.AddView(rb);
            styleButtons.Add((style, rb));
        }
        var activeStyleRb = styleButtons.FirstOrDefault(x => x.Style == currentStyle).Button ?? styleButtons[0].Button;
        radioGroup.Check(activeStyleRb.Id);
        body.AddView(radioGroup);

        var ownerSwitch = AddDialogSwitchRow(body, L.T("带负责人"), existing?.Owner ?? false, dp, topDp: 12);
        var dueSwitch = AddDialogSwitchRow(body, L.T("带截止日期"), existing?.Due ?? false, dp, topDp: 8);

        scroll.AddView(body);

        titleEdit.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(titleEdit.Text))
                titleLayout.Error = null;
        };

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(existing == null ? L.T("添加部分") : L.T("编辑部分"))!
            .SetView(scroll)!
            .SetPositiveButton(L.T("确定"), (_, _) => { })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show()!;

        activeDialog = dialog;
        var confirmBtn = dialog.GetButton((int)DialogButtonType.Positive);
        if (confirmBtn != null)
        {
            confirmBtn.Click += (_, _) =>
            {
                var nextTitle = titleEdit.Text?.Trim() ?? "";
                if (nextTitle.Length == 0)
                {
                    titleLayout.Error = L.T("请输入部分标题");
                    titleEdit.RequestFocus();
                    return;
                }

                var nextInstruction = instEdit.Text?.Trim() ?? "";
                var checkedId = radioGroup.CheckedRadioButtonId;
                var pickedStyle = styleButtons.FirstOrDefault(x => x.Button.Id == checkedId).Style ?? "dot";

                if (existing != null)
                {
                    existing.Title = nextTitle;
                    existing.Instruction = nextInstruction;
                    existing.Style = pickedStyle;
                    existing.Owner = ownerSwitch.Checked;
                    existing.Due = dueSwitch.Checked;
                    if (string.IsNullOrWhiteSpace(existing.Key))
                        existing.Key = NextSectionKey(editingTemplate.Sections);
                }
                else
                {
                    editingTemplate.Sections.Add(new TemplateSection
                    {
                        Key = NextSectionKey(editingTemplate.Sections),
                        Placement = defaultPlacement,
                        Title = nextTitle,
                        Instruction = nextInstruction,
                        Style = pickedStyle,
                        Owner = ownerSwitch.Checked,
                        Due = dueSwitch.Checked,
                    });
                }

                RenderEditorSections();
                dialog.Dismiss();
            };
        }
    }

    private MaterialSwitch AddDialogSwitchRow(LinearLayout parent, string label, bool checkedState, float dp, int topDp)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(topDp * dp),
        };

        var tv = new TextView(this)
        {
            Text = label,
            TextSize = 14f,
        };
        tv.SetTextColor(new Color(ColorInk));
        tv.LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f);
        row.AddView(tv);

        var sw = new MaterialSwitch(this) { Checked = checkedState };
        row.AddView(sw);
        parent.AddView(row);
        return sw;
    }

    private void SaveCurrentTemplate()
    {
        if (editingTemplate == null) return;

        var trimmedName = (nameInput?.Text ?? editingTemplate.Name).Trim();
        if (trimmedName.Length == 0)
        {
            if (nameLayout != null) nameLayout.Error = L.T("请输入模板名称");
            nameInput?.RequestFocus();
            editorScroll?.SmoothScrollTo(0, 0);
            return;
        }

        editingTemplate.Name = trimmedName;
        editingTemplate.Description = (descInput?.Text ?? editingTemplate.Description).Trim();
        editingTemplate.Focus = (focusInput?.Text ?? editingTemplate.Focus).Trim();
        editingTemplate.Category = "我的模板";
        editingTemplate.BuiltIn = false;

        foreach (var section in editingTemplate.Sections)
        {
            section.Title = section.Title.Trim();
            section.Instruction = section.Instruction.Trim();
            section.Style = NormalizeStyle(section.Style);
            if (string.IsNullOrWhiteSpace(section.Key))
                section.Key = NextSectionKey(editingTemplate.Sections);
        }

        if (editingTemplate.Sections.Any(s => string.IsNullOrWhiteSpace(s.Title)))
        {
            ShowToast(L.T("请填写栏目名称。"));
            return;
        }
        if (!(editingTemplate.Summary || editingTemplate.Topics || editingTemplate.Terms || editingTemplate.Sections.Count > 0))
        {
            ShowToast(L.T("请至少开启一项或添加一个栏目。"));
            return;
        }

        if (string.IsNullOrWhiteSpace(editingTemplate.Id))
            editingTemplate.Id = "my-" + Guid.NewGuid().ToString("N")[..8];

        var toSave = editingTemplate.Clone();
        var next = Model.MyTemplates.ToList();
        var existingIdx = next.FindIndex(t => t.Id == toSave.Id);
        if (isNewDraft || existingIdx < 0)
        {
            while (Model.Templates.Any(t => t.Id == toSave.Id))
                toSave.Id = "my-" + Guid.NewGuid().ToString("N")[..8];
            next.Add(toSave);
        }
        else
        {
            next[existingIdx] = toSave;
        }

        if (!Model.TrySaveTemplates(next))
        {
            ShowToast(L.T("保存失败，请检查数据目录的写入权限后重试。"));
            return;
        }

        HideKeyboard();
        ResetEditorState();
        ShowToast(L.T("✓ 已保存，之后整理纪要就按它来"));
    }

    private void SetEditingTemplateAsDefault()
    {
        if (editingTemplate == null || isNewDraft) return;
        SetDefaultTemplate(editingTemplate.Id);
    }

    private void CopyEditingTemplate()
    {
        if (editingTemplate == null) return;
        var copy = editingTemplate.CopyAsMine(BuildUniqueCopyName(editingTemplate));
        OpenEditor(copy, isNewDraft: true);
        ShowToast(L.T("已复制，可以修改了"));
    }

    private void SetDefaultTemplate(string templateId)
    {
        Model.Settings.DefaultTemplateId = templateId;
        Model.SaveSettings();
        ShowToast(L.T("已设为默认模板"));
    }

    private void ConfirmDeleteTemplate(NoteTemplate template)
    {
        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.F("删除模板「{0}」？", template.Name))!
            .SetMessage(L.T("正在用这个模板的会议会改用默认模板，已经写好的纪要不受影响。"))!
            .SetPositiveButton(L.T("删除"), (_, _) =>
            {
                var next = Model.MyTemplates.Where(t => t.Id != template.Id).ToList();
                if (!Model.TrySaveTemplates(next))
                {
                    ShowToast(L.T("保存失败，请检查数据目录的写入权限后重试。"));
                    return;
                }
                if (isEditing && editingTemplate?.Id == template.Id)
                {
                    HideKeyboard();
                    ResetEditorState();
                }
                ShowToast(L.T("已删除模板"));
            })!
            .SetNegativeButton(L.T("取消"), (_, _) => { })!
            .Show();

        activeDialog = dialog;
        dialog?.GetButton((int)DialogButtonType.Positive)?.SetTextColor(new Color(ColorDanger));
    }

    private void RequestExitEditor()
    {
        if (!isEditing)
        {
            Finish();
            return;
        }

        if (editingTemplate == null || JsonSerializer.Serialize(editingTemplate, Json.Options) == initialDraftJson)
        {
            HideKeyboard();
            CloseEditor();
            return;
        }

        activeDialog?.Dismiss();
        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(L.T("放弃修改？"))!
            .SetMessage(L.T("有未保存的修改，确定要放弃吗？"))!
            .SetPositiveButton(L.T("放弃"), (_, _) =>
            {
                HideKeyboard();
                CloseEditor();
            })!
            .SetNegativeButton(L.T("继续编辑"), (_, _) => { })!
            .Show();

        activeDialog = dialog;
        dialog?.GetButton((int)DialogButtonType.Positive)?.SetTextColor(new Color(ColorDanger));
    }

    private void CloseEditor()
    {
        ResetEditorState();
        RefreshAll();
    }

    private void ResetEditorState()
    {
        isEditing = false;
        isNewDraft = false;
        editingTemplate = null;
        initialDraftJson = "";
    }

    // MARK: Helpers

    private List<View> BuildSectionBadges(TemplateSection section, float dp)
    {
        var style = NormalizeStyle(section.Style);
        var (label, fg, bg) = style switch
        {
            "check" => (L.T("已确定"), ColorOnAir, ColorOnAirSoft),
            "todo" => (L.T("待办"), ColorPrimary, ColorPrimarySoft),
            "warn" => (L.T("需关注"), ColorWarn, ColorWarnSoft),
            _ => (L.T("普通列表"), ColorMuted, ColorTabTrack),
        };

        var list = new List<View> { MakeBadge(label, fg, bg, dp) };
        if (section.Owner) list.Add(MakeBadge(L.T("负责人"), ColorPrimary, ColorPrimarySoft, dp));
        if (section.Due) list.Add(MakeBadge(L.T("截止日期"), ColorWarn, ColorWarnSoft, dp));
        return list;
    }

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

    private TextView MakeDialogSectionLabel(string text, float dp, int topDp)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = 12.5f,
        };
        tv.SetTypeface(Typeface.DefaultBold, TypefaceStyle.Bold);
        tv.SetTextColor(new Color(ColorPrimary));
        tv.LayoutParameters = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.WrapContent)
        {
            TopMargin = (int)(topDp * dp),
        };
        return tv;
    }

    private MaterialButton MakeCompactActionButton(string text, int fgColor, bool enabled, float dp)
    {
        var btn = new MaterialButton(this)
        {
            Text = text,
            TextSize = 12f,
            Enabled = enabled,
            InsetTop = 0,
            InsetBottom = 0,
            StrokeWidth = (int)Math.Max(1, dp),
            Elevation = 0f,
            StateListAnimator = null,
        };
        btn.SetMinWidth((int)(36 * dp));
        btn.SetMinimumWidth((int)(36 * dp));
        btn.SetMinHeight((int)(32 * dp));
        btn.SetMinimumHeight((int)(32 * dp));
        btn.SetPadding((int)(10 * dp), (int)(4 * dp), (int)(10 * dp), (int)(4 * dp));
        btn.CornerRadius = (int)(8 * dp);
        btn.StrokeColor = ColorStateList.ValueOf(new Color(ColorLine));
        btn.BackgroundTintList = ColorStateList.ValueOf(new Color(AppColors.Surface(this)));
        btn.SetTextColor(new Color(fgColor));
        btn.Alpha = enabled ? 1f : 0.35f;
        return btn;
    }

    private int ResolveSelectableBorderless()
    {
        var value = new Android.Util.TypedValue();
        Theme!.ResolveAttribute(Android.Resource.Attribute.SelectableItemBackgroundBorderless, value, true);
        return value.ResourceId;
    }

    private string BuildUniqueCopyName(NoteTemplate source)
    {
        var baseName = source.BuiltIn ? L.T(source.Name) : source.Name;
        var suffix = source.BuiltIn ? L.T("（我的）") : L.T(" 副本");
        var candidate = baseName + suffix;
        if (!Model.MyTemplates.Any(t => string.Equals(t.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            return candidate;

        var n = 2;
        while (Model.MyTemplates.Any(t => string.Equals(t.Name, $"{candidate} {n}", StringComparison.OrdinalIgnoreCase)))
            n++;
        return $"{candidate} {n}";
    }

    private static string NormalizeStyle(string? style) =>
        style is "check" or "todo" or "warn" or "dot" ? style : "dot";

    private static string NextSectionKey(IEnumerable<TemplateSection> sections)
    {
        var used = sections
            .Select(s => s.Key)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToHashSet(StringComparer.Ordinal);
        var n = 1;
        while (used.Contains($"sec_{n}")) n++;
        return $"sec_{n}";
    }

    private void HideKeyboard()
    {
        var view = CurrentFocus ?? editorPane ?? listPane;
        if (view?.WindowToken == null) return;
        var imm = GetSystemService(InputMethodService) as InputMethodManager;
        imm?.HideSoftInputFromWindow(view.WindowToken, HideSoftInputFlags.None);
    }

    private void ShowToast(string message)
    {
        if (IsDestroyed || IsFinishing || string.IsNullOrWhiteSpace(message)) return;
        Toast.MakeText(this, message, ToastLength.Short)?.Show();
    }

    // MARK: Inner Types

    private sealed class EditorBackCallback(TemplatesActivity owner) : OnBackPressedCallback(false)
    {
        public override void HandleOnBackPressed() => owner.RequestExitEditor();
    }

    private sealed class TemplatesInsetsListener(
        View? listTopBar,
        View? listScroll,
        View? editorTopBar,
        View? editorScroll)
        : Java.Lang.Object, IOnApplyWindowInsetsListener
    {
        private readonly int listTopLeft = listTopBar?.PaddingLeft ?? 0;
        private readonly int listTopTop = listTopBar?.PaddingTop ?? 0;
        private readonly int listTopRight = listTopBar?.PaddingRight ?? 0;
        private readonly int listTopBottom = listTopBar?.PaddingBottom ?? 0;

        private readonly int listScrollLeft = listScroll?.PaddingLeft ?? 0;
        private readonly int listScrollTop = listScroll?.PaddingTop ?? 0;
        private readonly int listScrollRight = listScroll?.PaddingRight ?? 0;
        private readonly int listScrollBottom = listScroll?.PaddingBottom ?? 0;

        private readonly int edTopLeft = editorTopBar?.PaddingLeft ?? 0;
        private readonly int edTopTop = editorTopBar?.PaddingTop ?? 0;
        private readonly int edTopRight = editorTopBar?.PaddingRight ?? 0;
        private readonly int edTopBottom = editorTopBar?.PaddingBottom ?? 0;

        private readonly int edScrollLeft = editorScroll?.PaddingLeft ?? 0;
        private readonly int edScrollTop = editorScroll?.PaddingTop ?? 0;
        private readonly int edScrollRight = editorScroll?.PaddingRight ?? 0;
        private readonly int edScrollBottom = editorScroll?.PaddingBottom ?? 0;

        public WindowInsetsCompat? OnApplyWindowInsets(View? v, WindowInsetsCompat? insets)
        {
            if (insets == null) return insets;
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars());
            var ime = insets.GetInsets(WindowInsetsCompat.Type.Ime());
            if (bars == null) return insets;

            listTopBar?.SetPadding(listTopLeft + bars.Left, listTopTop + bars.Top, listTopRight + bars.Right, listTopBottom);
            listScroll?.SetPadding(listScrollLeft + bars.Left, listScrollTop, listScrollRight + bars.Right, listScrollBottom + bars.Bottom);

            editorTopBar?.SetPadding(edTopLeft + bars.Left, edTopTop + bars.Top, edTopRight + bars.Right, edTopBottom);
            var editorBottom = Math.Max(bars.Bottom, ime?.Bottom ?? 0);
            editorScroll?.SetPadding(edScrollLeft + bars.Left, edScrollTop, edScrollRight + bars.Right, edScrollBottom + editorBottom);

            return insets;
        }
    }
}
