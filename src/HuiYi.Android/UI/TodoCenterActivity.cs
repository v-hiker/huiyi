using System.Text;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using HuiYi.App.Core;
using HuiYi.Localization;
using ColorStateList = Android.Content.Res.ColorStateList;
using FileProvider = AndroidX.Core.Content.FileProvider;
using Orientation = Android.Widget.Orientation;
using Path = System.IO.Path;

namespace HuiYi.App.UI;

/// Cross-meeting action item center on Android: toggle completion, jump to source meeting, and export .ics calendar.
[Activity(
    Name = "io.github.lingyichen.huiyi.UI.TodoCenterActivity",
    Exported = false,
    Theme = "@style/Theme.HuiYi",
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize)]
[Register("io.github.lingyichen.huiyi.UI.TodoCenterActivity")]
public sealed class TodoCenterActivity : AppCompatActivity
{
    private int ColorInk => AppColors.Ink(this);
    private int ColorMuted => AppColors.Muted(this);
    private int ColorFaint => AppColors.Faint(this);
    private int ColorLine => AppColors.Line(this);
    private int ColorGround => AppColors.Ground(this);
    private int ColorPrimary => AppColors.Primary(this);
    private int ColorPrimarySoft => AppColors.PrimarySoft(this);
    private int ColorWarnBg => AppColors.WarnSoft(this);
    private int ColorWarnInk => AppColors.WarnInk(this);

    private AndroidAppModel Model => HuiYiApplication.CurrentModel;

    private TextView? statsText;
    private MaterialButton? exportBtn;
    private readonly TextView[] filterTabs = new TextView[3];
    private LinearLayout? listContainer;

    private int filterMode; // 0 = pending, 1 = all, 2 = done
    private List<TodoEntry> currentFiltered = [];

    public static Intent CreateIntent(Context context) => new(context, typeof(TodoCenterActivity));

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        BuildUi();
        RenderList();
    }

    protected override void OnStart()
    {
        base.OnStart();
        Model.Store.Changed += OnStoreChanged;
        RenderList();
    }

    protected override void OnStop()
    {
        Model.Store.Changed -= OnStoreChanged;
        base.OnStop();
    }

    private void OnStoreChanged() => Model.Ui(() =>
    {
        if (!IsFinishing && !IsDestroyed) RenderList();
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

        // Top Bar
        var topBar = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        topBar.SetGravity(GravityFlags.CenterVertical);
        topBar.SetBackgroundColor(new Color(AppColors.Surface(this)));
        topBar.SetPadding(Dp(8), Dp(10), Dp(14), Dp(10));

        var backBtn = new ImageButton(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(40), Dp(40)),
            ContentDescription = L.T("返回"),
        };
        backBtn.SetBackgroundColor(Color.Transparent);
        backBtn.SetImageResource(Resource.Drawable.ic_arrow_back);
        backBtn.Click += (_, _) => Finish();
        topBar.AddView(backBtn);

        var titleCol = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        titleCol.SetPadding(Dp(6), 0, Dp(8), 0);
        var title = new TextView(this) { Text = L.T("全局待办中心"), TextSize = 17f };
        title.SetTypeface(null, TypefaceStyle.Bold);
        title.SetTextColor(new Color(ColorInk));
        statsText = new TextView(this) { TextSize = 12f };
        statsText.SetTextColor(new Color(ColorMuted));
        titleCol.AddView(title);
        titleCol.AddView(statsText);
        topBar.AddView(titleCol);

        exportBtn = new MaterialButton(this)
        {
            Text = L.T("导出 .ics"),
            TextSize = 12f,
            CornerRadius = Dp(16),
            InsetTop = 0,
            InsetBottom = 0,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(34)),
        };
        exportBtn.SetMinWidth(0);
        exportBtn.SetMinimumWidth(0);
        exportBtn.SetPadding(Dp(12), 0, Dp(12), 0);
        exportBtn.BackgroundTintList = ColorStateList.ValueOf(new Color(ColorPrimarySoft));
        exportBtn.SetTextColor(new Color(ColorPrimary));
        exportBtn.Click += (_, _) => ShareIcs(currentFiltered);
        topBar.AddView(exportBtn);

        root.AddView(topBar);

        // Filter Bar
        var filterRow = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        filterRow.SetBackgroundColor(new Color(AppColors.Surface(this)));
        filterRow.SetPadding(Dp(16), Dp(4), Dp(16), Dp(10));
        string[] labels = [L.T("待完成"), L.T("全部"), L.T("已完成")];
        for (var i = 0; i < 3; i++)
        {
            var idx = i;
            var tab = new TextView(this)
            {
                Text = labels[i],
                TextSize = 13f,
                Gravity = GravityFlags.Center,
                Clickable = true,
                Focusable = true,
                LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
                {
                    RightMargin = Dp(8),
                },
            };
            tab.SetPadding(Dp(14), Dp(6), Dp(14), Dp(6));
            tab.Click += (_, _) => { filterMode = idx; RenderList(); };
            filterTabs[i] = tab;
            filterRow.AddView(tab);
        }
        root.AddView(filterRow);
        root.AddView(MakeDivider());

        var scroll = new ScrollView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f),
        };
        scroll.SetClipToPadding(false);
        listContainer = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent),
        };
        listContainer.SetPadding(Dp(14), Dp(12), Dp(14), Dp(28));
        scroll.AddView(listContainer);
        root.AddView(scroll);

        ViewCompat.SetOnApplyWindowInsetsListener(root, new InsetListener(topBar, Dp(10), scroll, Dp(12)));
        SetContentView(root);
    }

    private void RenderList()
    {
        if (listContainer == null) return;
        var dp = Resources!.DisplayMetrics!.Density;
        var all = TodoCenter.Collect(Model.Store);
        var pending = all.Count(t => !t.Done);
        var done = all.Count(t => t.Done);
        if (statsText != null)
            statsText.Text = L.F("待完成 {0} · 已完成 {1}", pending, done);

        for (var i = 0; i < 3; i++)
        {
            var active = filterMode == i;
            filterTabs[i].SetTextColor(new Color(active ? ColorPrimary : ColorMuted));
            filterTabs[i].SetTypeface(null, active ? TypefaceStyle.Bold : TypefaceStyle.Normal);
            filterTabs[i].Background = LiveNotesViewBuilder.MakeRounded(active ? ColorPrimarySoft : ColorGround, 14 * dp);
        }

        var filtered = all.Where(t => filterMode switch
        {
            0 => !t.Done,
            2 => t.Done,
            _ => true,
        }).ToList();

        currentFiltered = filtered;
        if (exportBtn != null) exportBtn.Enabled = filtered.Count > 0;

        listContainer.RemoveAllViews();
        if (filtered.Count == 0)
        {
            var empty = new TextView(this)
            {
                Text = all.Count == 0
                    ? L.T("生成会议纪要后，AI 提炼的待办事项会自动汇总到这里。")
                    : L.T("当前筛选条件下没有待办"),
                TextSize = 13.5f,
                Gravity = GravityFlags.Center,
            };
            empty.SetTextColor(new Color(ColorMuted));
            empty.SetPadding(Dp(20), Dp(48), Dp(20), Dp(20));
            listContainer.AddView(empty);
            return;
        }

        foreach (var item in filtered)
            listContainer.AddView(BuildTodoCard(item, dp));
    }

    private View BuildTodoCard(TodoEntry item, float dp)
    {
        var card = new MaterialCardView(this)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                BottomMargin = Dp(10),
            },
            Radius = 13 * dp,
            CardElevation = 0,
            StrokeWidth = Math.Max(1, Dp(1)),
            StrokeColor = ColorLine,
        };
        card.SetCardBackgroundColor(item.Done ? AppColors.SurfaceRaised(this) : AppColors.Surface(this));

        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetPadding(Dp(12), Dp(12), Dp(12), Dp(12));

        var check = new CheckBox(this) { Checked = item.Done };
        check.Click += (_, _) => Model.Store.ToggleTodoDone(item.SessionId, item.Text, item.Owner, item.Due);
        row.AddView(check);

        var content = new LinearLayout(this)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f),
        };
        content.SetPadding(Dp(4), Dp(2), 0, 0);

        var text = new TextView(this) { Text = item.Text, TextSize = 14f };
        text.SetTextColor(new Color(item.Done ? ColorFaint : ColorInk));
        text.SetLineSpacing(0f, 1.3f);
        if (item.Done) text.PaintFlags |= PaintFlags.StrikeThruText;
        content.AddView(text);

        var meta = new LinearLayout(this)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            {
                TopMargin = Dp(6),
            },
        };
        meta.SetGravity(GravityFlags.CenterVertical);

        if (!string.IsNullOrWhiteSpace(item.Owner))
            meta.AddView(MakeChip(item.Owner, ColorPrimarySoft, ColorPrimary, dp));
        if (!string.IsNullOrWhiteSpace(item.Due))
        {
            var urgent = !item.Done && item.DueDate.HasValue && item.DueDate.Value.Date <= DateTime.Today.AddDays(1);
            meta.AddView(MakeChip($"◷ {item.Due}", urgent ? ColorWarnBg : ColorGround, urgent ? ColorWarnInk : ColorMuted, dp));
        }

        var source = new TextView(this)
        {
            Text = $"{item.SessionTitle} ↗",
            TextSize = 12f,
            Clickable = true,
            Focusable = true,
        };
        source.SetSingleLine(true);
        source.Ellipsize = TextUtils.TruncateAt.End;
        source.SetTextColor(new Color(ColorPrimary));
        source.Click += (_, _) => StartActivity(SessionDetailActivity.CreateIntent(this, item.SessionId));
        meta.AddView(source);

        content.AddView(meta);
        row.AddView(content);
        card.AddView(row);
        return card;
    }

    private TextView MakeChip(string text, int bg, int fg, float dp)
    {
        var tv = new TextView(this)
        {
            Text = text,
            TextSize = 11.5f,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
            {
                RightMargin = Dp(6),
            },
        };
        tv.SetTextColor(new Color(fg));
        tv.SetPadding(Dp(7), Dp(2), Dp(7), Dp(2));
        tv.Background = LiveNotesViewBuilder.MakeRounded(bg, 7 * dp);
        return tv;
    }

    private void ShareIcs(IReadOnlyList<TodoEntry> entries)
    {
        if (entries.Count == 0) return;
        try
        {
            var dir = Path.Combine(CacheDir!.AbsolutePath, "exports");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"HuiYi-Todos-{DateTime.Now:yyyyMMdd-HHmm}.ics");
            File.WriteAllText(path, TodoCenter.ExportIcs(entries, L.T("会译会议待办")), new UTF8Encoding(false));
            var uri = FileProvider.GetUriForFile(this, $"{PackageName}.fileprovider", new Java.IO.File(path));
            var intent = new Intent(Intent.ActionSend);
            intent.SetType("text/calendar");
            intent.PutExtra(Intent.ExtraStream, uri);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            StartActivity(Intent.CreateChooser(intent, L.T("导出日历 (.ics)")));
        }
        catch
        {
            Toast.MakeText(this, L.T("导出失败"), ToastLength.Short)?.Show();
        }
    }

    private View MakeDivider()
    {
        var v = new View(this) { LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Math.Max(1, Dp(1))) };
        v.SetBackgroundColor(new Color(ColorLine));
        return v;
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
