using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HuiYi.Localization;

namespace HuiYi.App;

/// Dedicated global voiceprint library management window (accessible from Settings and SpeakersWindow).
/// Stores only normalized embedding vectors — never raw audio.
public sealed class VoiceLibraryWindow : Window
{
    private static Brush BgGround => Theme.Ground;
    private static Brush BorderSubtle => Theme.Line;

    private readonly AppModel model;
    private readonly TextBlock statsText;
    private readonly StackPanel listPanel = new() { Margin = new Thickness(20, 14, 20, 18) };

    public VoiceLibraryWindow(AppModel model)
    {
        this.model = model;

        Title = L.T("声纹库管理");
        Width = 520;
        Height = 520;
        MinWidth = 420;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = BgGround;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var root = new DockPanel();

        // 1. Elevated White Header
        var headerBar = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 15, 20, 14),
        };
        var headDock = new DockPanel();
        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Theme.PrimarySoft,
            Child = new TextBlock
            {
                Text = "\uE720",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16,
                Foreground = Theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        DockPanel.SetDock(badge, Dock.Left);
        headDock.Children.Add(badge);

        var titleCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleCol.Children.Add(new TextBlock
        {
            Text = L.T("跨会议全局声纹库"),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
        });
        statsText = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        };
        titleCol.Children.Add(statsText);
        headDock.Children.Add(titleCol);
        headerBar.Child = headDock;
        DockPanel.SetDock(headerBar, Dock.Top);
        root.Children.Add(headerBar);

        // 2. Bottom Footer
        var footerBar = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(20, 11, 20, 11),
        };
        var footerDock = new DockPanel();
        var closeBtn = new Button
        {
            Content = L.T("关闭"),
            Style = (Style)Application.Current.FindResource("Btn"),
            Padding = new Thickness(20, 6, 20, 6),
            Cursor = Cursors.Hand,
        };
        closeBtn.Click += (_, _) => Close();
        DockPanel.SetDock(closeBtn, Dock.Right);
        footerDock.Children.Add(closeBtn);
        footerDock.Children.Add(new TextBlock
        {
            Text = L.T("仅存声纹特征向量，不保留录音；跨会议自动认出老面孔"),
            FontSize = 11.5,
            Foreground = Theme.Grey2,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        footerBar.Child = footerDock;
        DockPanel.SetDock(footerBar, Dock.Bottom);
        root.Children.Add(footerBar);

        // 3. Profile List
        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = listPanel,
        });

        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        model.Voices.Changed += OnVoicesChanged;
        Closed += (_, _) => model.Voices.Changed -= OnVoicesChanged;

        Rebuild();
    }

    private void OnVoicesChanged() => Dispatcher.BeginInvoke(Rebuild);

    private void Rebuild()
    {
        var profiles = model.Voices.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        statsText.Text = L.F("已记住 {0} 位发言人 · 后续新开会议自动识别", profiles.Count);
        listPanel.Children.Clear();

        if (profiles.Count == 0)
        {
            listPanel.Children.Add(new Border
            {
                Background = Theme.Surface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(22, 30, 22, 30),
                Margin = new Thickness(0, 8, 0, 0),
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = L.T("还没有记住任何发言人声纹"),
                            FontSize = 14.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Theme.Ink,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = L.T("开完会后在会议右上角点「发言人」，给常客起好名字并点「记住声纹」，以后开会就能自动认出。"),
                            FontSize = 12.5,
                            Foreground = Theme.Grey,
                            TextWrapping = TextWrapping.Wrap,
                            TextAlignment = TextAlignment.Center,
                            Margin = new Thickness(0, 8, 0, 0),
                            LineHeight = 19,
                        },
                    },
                },
            });
            return;
        }

        var idx = 1;
        foreach (var p in profiles)
        {
            var color = Theme.Speaker(idx++);
            var card = new Border
            {
                Background = Theme.Surface,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var initial = p.Name.Trim().Length > 0 ? p.Name.Trim()[..1].ToUpperInvariant() : "?";
            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = color,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = initial,
                    Foreground = Brushes.White,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Ink,
            });
            info.Children.Add(new TextBlock
            {
                Text = $"{L.F("已学习 {0} 次发言", p.Samples)} · {p.UpdatedAt.ToLocalTime():MM-dd HH:mm}",
                FontSize = 11.5,
                Foreground = Theme.Grey,
                Margin = new Thickness(0, 2, 0, 0),
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var id = p.Id;
            var name = p.Name;
            var del = new Button
            {
                Content = L.T("移除"),
                Style = (Style)Application.Current.FindResource("GhostBtn"),
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
            };
            del.Click += (_, _) =>
            {
                if (Dialog.Confirm(this, L.T("移除声纹"), L.F("确定移除「{0}」的声纹记录吗？移除后下次开会将不再自动识别。", name), L.T("移除"), danger: true))
                    model.Voices.Remove(id);
            };
            var rename = UiText.Bind(new Button
            {
                Style = (Style)Application.Current.FindResource("GhostBtn"),
                Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center,
            }, ("Content", () => L.T("改名")));
            rename.Click += (_, _) => new VoiceRenameWindow(model.Voices, p, this).ShowDialog();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { rename, del } };
            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            card.Child = grid;
            listPanel.Children.Add(card);
        }
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
