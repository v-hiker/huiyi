using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// Names the meeting's speakers, searchable for large meetings, and remembers their voices.
public sealed class SpeakersWindow : Window
{
    public string SessionId { get; }
    private readonly MacAppModel model;
    private readonly TextBox search;
    private readonly StackPanel list = new();
    private readonly TextBlock count = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly Button libraryBtn = new() { Padding = new Thickness(14, 6) };
    private readonly TextBlock empty;
    private readonly Dictionary<int, SpeakerRow> rows = [];
    private bool closed;

    private sealed class SpeakerRow(int voice, Grid view, Border badge, TextBlock number, TextBlock label, TextBox name, Button remember)
    {
        public readonly int Voice = voice;
        public int Number;
        public readonly Grid View = view;
        public readonly Border Badge = badge;
        public readonly TextBlock NumberText = number;
        public readonly TextBlock Label = label;
        public readonly TextBox Name = name;
        public readonly Button Remember = remember;
        public string Saved = name.Text ?? "";
    }

    public SpeakersWindow() : this(null!, "") { }

    public SpeakersWindow(MacAppModel model, string sessionId)
    {
        this.model = model;
        SessionId = sessionId;
        Width = 600;
        SizeToContent = SizeToContent.Height;
        MinWidth = 460;
        MinHeight = 240;
        MaxHeight = 680;
        Background = Palette.Surface;
        Foreground = Palette.Ink;
        Icon = Icons.Window();
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UiText.Set(this, TitleProperty, () => L.T("管理发言人"));
        var root = new DockPanel { Margin = new Thickness(22, 20, 22, 16) };
        var heading = new StackPanel();
        DockPanel.SetDock(heading, Dock.Top);
        heading.Children.Add(count);
        heading.Children.Add(UiText.Bind(new TextBlock { FontSize = 12, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 16) },
            (TextBlock.TextProperty, () => L.T("回车或离开输入框保存，留空恢复默认名称。"))));
        search = UiText.Bind(new TextBox { Margin = new Thickness(0, 0, 0, 14) }, (TextBox.PlaceholderTextProperty, () => L.T("搜索发言人或姓名")));
        search.TextChanged += (_, _) => Filter();
        heading.Children.Add(search);
        root.Children.Add(heading);
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        DockPanel.SetDock(footer, Dock.Bottom);
        libraryBtn.Click += async (_, _) =>
        {
            await new VoiceLibraryWindow(model).ShowDialog(this);
            Refresh();
        };
        footer.Children.Add(libraryBtn);
        var close = UiText.Bind(new Button { Padding = new Thickness(22, 6) }, (ContentControl.ContentProperty, () => L.T("关闭")));
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        root.Children.Add(footer);
        empty = UiText.Bind(new TextBlock { Foreground = Palette.Grey, Margin = new Thickness(0, 20, 0, 0), IsVisible = false },
            (TextBlock.TextProperty, () => L.T("没有匹配的发言人")));
        list.Children.Add(empty);
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        if (model == null) return;
        Refresh();
        model.Store.Changed += StoreChanged;
        model.Voices.Changed += StoreChanged;
        L.Changed += Refresh;
        Closing += (_, _) => { foreach (var row in rows.Values.ToList()) Save(row); };
        Closed += (_, _) =>
        {
            closed = true;
            model.Store.Changed -= StoreChanged;
            model.Voices.Changed -= StoreChanged;
            L.Changed -= Refresh;
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private void StoreChanged() => Dispatcher.UIThread.Post(() => { if (!closed) Refresh(); });

    private void Refresh()
    {
        if (closed) return;
        var session = model.Store.Snapshot(SessionId) ?? new Session();
        var voices = SpeakerLabels.VoiceNumbers(session);
        var names = SpeakerLabels.Names(session);
        foreach (var voice in rows.Keys.Where(v => !voices.ContainsKey(v)).ToList())
        {
            list.Children.Remove(rows[voice].View);
            rows.Remove(voice);
        }
        var index = 1;
        foreach (var (voice, number) in voices.OrderBy(v => v.Value))
        {
            if (!rows.TryGetValue(voice, out var row)) rows.Add(voice, row = CreateRow(voice, names.GetValueOrDefault(number, "")));
            var current = names.GetValueOrDefault(number, "");
            if (!row.Name.IsKeyboardFocusWithin && (row.Name.Text ?? "").Trim() == row.Saved) row.Name.Text = row.Saved = current;
            row.Number = number;
            row.NumberText.Text = number.ToString();
            row.Badge.Background = Palette.Speaker(number);
            UiText.Set(row.Label, TextBlock.TextProperty, () => L.F("发言人 {0}", number));
            ToolTip.SetTip(row.Name, session.VoiceNames?.ContainsKey(voice.ToString()) != true
                && session.VoiceGuesses?.GetValueOrDefault(voice.ToString()) is { } guess ? guess.Evidence : null);
            UpdateRemember(row);
            if (list.Children.IndexOf(row.View) != index)
            {
                list.Children.Remove(row.View);
                list.Children.Insert(index, row.View);
            }
            index++;
        }
        UiText.Set(count, TextBlock.TextProperty, () => L.F("发言人 · {0} 人", voices.Count));
        var library = model.Voices.Count;
        UiText.Set(libraryBtn, ContentControl.ContentProperty, () => L.F("声纹库（{0}）", library));
        Filter();
    }

    private SpeakerRow CreateRow(int voice, string current)
    {
        var view = new Grid { ColumnDefinitions = new ColumnDefinitions("40,96,*,Auto"), Margin = new Thickness(0, 0, 0, 10) };
        var number = new TextBlock { Foreground = Brushes.White, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var badge = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), HorizontalAlignment = HorizontalAlignment.Left, Child = number };
        view.Children.Add(badge);
        var label = new TextBlock { FontSize = 12, Foreground = Palette.Grey, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        view.Children.Add(label);
        var name = UiText.Bind(new TextBox { Text = current, VerticalAlignment = VerticalAlignment.Center }, (TextBox.PlaceholderTextProperty, () => L.T("起个名字")));
        Grid.SetColumn(name, 2);
        view.Children.Add(name);
        var remember = new Button { FontSize = 12, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(remember, 3);
        view.Children.Add(remember);
        var row = new SpeakerRow(voice, view, badge, number, label, name, remember);
        name.TextChanged += (_, _) => UpdateRemember(row);
        name.LostFocus += (_, _) => { Save(row); Filter(); };
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Save(row);
            e.Handled = true;
        };
        remember.Click += (_, _) =>
        {
            Save(row);
            var trimmed = (row.Name.Text ?? "").Trim();
            if (trimmed.Length == 0 || !model.EnrollVoice(SessionId, row.Voice, trimmed)) return;
            model.Say(L.F("已记住「{0}」的声纹", trimmed));
            Refresh();
        };
        return row;
    }

    private void UpdateRemember(SpeakerRow row)
    {
        var can = model.CanEnrollVoice(SessionId, row.Voice);
        var trimmed = (row.Name.Text ?? "").Trim();
        var enrolled = trimmed.Length > 0 && model.Voices.HasName(trimmed);
        row.Remember.Content = enrolled ? L.T("✓ 已记声纹") : L.T("记住声纹");
        row.Remember.IsEnabled = can && trimmed.Length > 0;
        row.Remember.Foreground = !can ? Palette.Grey2 : enrolled ? Palette.OnAir : Palette.Primary;
        ToolTip.SetTip(row.Remember, can ? L.T("仅存声纹特征向量，不保留录音；跨会议自动认出老面孔") : L.T("历史会议未保存声纹特征，新版录制的会议可一键记住声纹"));
    }

    private void Save(SpeakerRow row)
    {
        var session = model.Store.Snapshot(SessionId);
        if (session == null || !SpeakerLabels.VoiceNumbers(session).ContainsKey(row.Voice)) return;
        var value = (row.Name.Text ?? "").Trim();
        if (value == row.Saved) return;
        row.Saved = value;
        model.RenameVoice(SessionId, row.Voice, value);
    }

    private void Filter()
    {
        var query = (search.Text ?? "").Trim();
        foreach (var row in rows.Values)
            row.View.IsVisible = row.Name.IsKeyboardFocusWithin || query.Length == 0 || (row.Name.Text ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)
                || L.F("发言人 {0}", row.Number).Contains(query, StringComparison.OrdinalIgnoreCase);
        empty.IsVisible = rows.Count > 0 && rows.Values.All(r => !r.View.IsVisible);
    }
}
