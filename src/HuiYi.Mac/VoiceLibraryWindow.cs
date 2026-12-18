using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The voices remembered across meetings (only their vectors, never audio): see, rename and remove them.
public sealed class VoiceLibraryWindow : Window
{
    private readonly MacAppModel model;
    private readonly TextBlock stats = new() { FontSize = 12, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel listPanel = new() { Margin = new Thickness(20, 14, 20, 18) };

    public VoiceLibraryWindow() : this(null!) { }

    public VoiceLibraryWindow(MacAppModel model)
    {
        this.model = model;
        UiText.Set(this, TitleProperty, () => L.T("声纹库管理"));
        Width = 520;
        Height = 520;
        MinWidth = 420;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Palette.Ground;
        Foreground = Palette.Ink;
        Icon = Icons.Window();
        var root = new DockPanel();
        var head = new DockPanel();
        var badge = Badges.Soft("◉", 36, 16);
        badge.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(UiText.Bind(new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold }, (TextBlock.TextProperty, () => L.T("跨会议全局声纹库"))));
        titles.Children.Add(stats);
        head.Children.Add(titles);
        root.Children.Add(Badges.Bar(head, top: true));
        var footer = new DockPanel();
        var close = UiText.Bind(new Button { Padding = new Thickness(20, 6) }, (ContentControl.ContentProperty, () => L.T("关闭")));
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(UiText.Bind(new TextBlock { FontSize = 11.5, Foreground = Palette.Grey2, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
            (TextBlock.TextProperty, () => L.T("仅存声纹特征向量，不保留录音；跨会议自动认出老面孔"))));
        root.Children.Add(Badges.Bar(footer, top: false));
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = listPanel });
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        if (model == null) return;
        model.Voices.Changed += OnChanged;
        Closed += (_, _) => model.Voices.Changed -= OnChanged;
        Rebuild();
    }

    private void OnChanged() => Dispatcher.UIThread.Post(Rebuild);

    private void Rebuild()
    {
        var profiles = model.Voices.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        stats.Text = L.F("已记住 {0} 位发言人 · 后续新开会议自动识别", profiles.Count);
        listPanel.Children.Clear();
        if (profiles.Count == 0)
        {
            listPanel.Children.Add(Badges.EmptyCard(L.T("还没有记住任何发言人声纹"),
                L.T("开完会后在会议右上角点「发言人」，给常客起好名字并点「记住声纹」，以后开会就能自动认出。")));
            return;
        }
        var i = 1;
        foreach (var p in profiles)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            var initial = p.Name.Trim().Length > 0 ? p.Name.Trim()[..1].ToUpperInvariant() : "?";
            grid.Children.Add(new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Palette.Speaker(i++), Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = initial, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock { Text = p.Name, FontSize = 14, FontWeight = FontWeight.SemiBold });
            info.Children.Add(new TextBlock { Text = $"{L.F("已学习 {0} 次发言", p.Samples)} · {p.UpdatedAt.ToLocalTime():MM-dd HH:mm}", FontSize = 11.5, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);
            var id = p.Id;
            var name = p.Name;
            var remove = new Button { Content = L.T("移除"), FontSize = 12, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center };
            remove.Classes.Add("ghost");
            remove.Click += async (_, _) =>
            {
                if (await Dialog.Confirm(this, L.T("移除声纹"), L.F("确定移除「{0}」的声纹记录吗？移除后下次开会将不再自动识别。", name), L.T("移除"), danger: true))
                    model.Voices.Remove(id);
            };
            var rename = new Button { Content = L.T("改名"), FontSize = 12, Padding = new Thickness(10, 4), VerticalAlignment = VerticalAlignment.Center };
            rename.Classes.Add("ghost");
            var profile = p;
            rename.Click += (_, _) => _ = VoiceRenameWindow.Ask(this, model.Voices, profile);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { rename, remove } };
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);
            listPanel.Children.Add(Badges.Card(grid));
        }
    }
}

/// Pieces the records' secondary windows share (追问, 待办中心, 声纹库): soft badges, white bars, cards.
public static class Badges
{
    public static IBrush Subtle => Palette.Line;

    public static Border Soft(string glyph, double size, double glyphSize, double radius = 10) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(radius), VerticalAlignment = VerticalAlignment.Center,
        Background = Palette.PrimarySoft,
        Child = new TextBlock { Text = glyph, FontSize = glyphSize, Foreground = Palette.Primary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    /// A bar across the top (or bottom) of a window.
    public static Border Bar(Control child, bool top)
    {
        var bar = new Border
        {
            Background = Palette.Surface, BorderBrush = Subtle, BorderThickness = top ? new Thickness(0, 0, 0, 1) : new Thickness(0, 1, 0, 0),
            Padding = top ? new Thickness(20, 15, 20, 14) : new Thickness(20, 11), Child = child,
        };
        DockPanel.SetDock(bar, top ? Dock.Top : Dock.Bottom);
        return bar;
    }

    public static Border Card(Control child, IBrush? background = null) => new()
    {
        Background = background ?? Palette.Surface, BorderBrush = Subtle, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(14, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), Child = child,
    };

    public static Border EmptyCard(string title, string text) => new()
    {
        Background = Palette.Surface, BorderBrush = Subtle, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
        Padding = new Thickness(22, 30), Margin = new Thickness(0, 8, 0, 0),
        Child = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14.5, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = text, FontSize = 12.5, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0), LineHeight = 19 },
            },
        },
    };

    public static Border Pill(string text, IBrush back, IBrush fore, IBrush? border) => new()
    {
        Background = back, BorderBrush = border ?? Brushes.Transparent, BorderThickness = new Thickness(border == null ? 0 : 1),
        CornerRadius = new CornerRadius(7), Padding = new Thickness(7, 2), Margin = new Thickness(0, 0, 6, 3),
        Child = new TextBlock { Text = text, FontSize = 11, Foreground = fore, FontWeight = FontWeight.Medium },
    };
}
