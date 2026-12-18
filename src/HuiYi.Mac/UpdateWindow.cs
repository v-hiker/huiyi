using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;
using Updates = HuiYi.App.Updates;

namespace HuiYi.Mac;

/// 发现新版本: the version jump, what's new, and 下次提醒 / 立即更新 (the Windows UpdateWindow).
/// Nothing downloads until 立即更新; then the progress shows here and the app restarts into the new version.
public sealed class UpdateWindow : Window
{
    private static UpdateWindow? open;

    private readonly StackPanel notesHost = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button later = new() { Padding = new Thickness(20, 7) };
    private readonly Button now = new() { Classes = { "primary" }, Padding = new Thickness(20, 7), IsDefault = true };
    private readonly ProgressBar bar = new() { Height = 6, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 18, 0, 0), IsVisible = false };
    private readonly TextBlock status = new() { FontSize = 12, Foreground = Palette.Grey, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Updates updates;

    /// Shows the box for the available version (brings it forward if it's already open).
    public static void ShowFor(MacAppModel model, Updates updates)
    {
        if (updates.AvailableVersion == null) return;
        if (open != null)
        {
            open.Activate();
            return;
        }
        open = new UpdateWindow(model, updates, updates.AvailableVersion, null);
        open.Closed += (_, _) => open = null;
        open.Show();
        MacWindows.ActivateApp();
        open.Activate();
    }

    private UpdateWindow(MacAppModel model, Updates updates, string next, List<string>? presetNotes)
    {
        this.updates = updates;
        UiText.Set(this, TitleProperty, () => L.T("发现新版本"));
        Icon = Icons.Window();
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Topmost = true;
        Background = Palette.Surface;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var title = new DockPanel
        {
            Children =
            {
                new Image { Source = Icons.Mark(64, false), Width = 30, Height = 30, Margin = new Thickness(0, 0, 10, 0) },
                UiText.Bind(new TextBlock { FontSize = 17, FontWeight = FontWeight.SemiBold, Foreground = Palette.Ink, VerticalAlignment = VerticalAlignment.Center },
                    (TextBlock.TextProperty, () => L.T("发现新版本"))),
            },
        };
        // v0.1.4 ▷ v0.1.5
        var jump = new TextBlock { FontSize = 13, Margin = new Thickness(0, 16, 0, 0) };
        jump.Inlines!.Add(new Run($"v{updates.Version}") { Foreground = Palette.Grey });
        jump.Inlines.Add(new Run("  ▷  ") { Foreground = Palette.Grey });
        jump.Inlines.Add(new Run($"v{next}") { Foreground = Palette.Primary, FontWeight = FontWeight.Bold });

        notesHost.Children.Add(UiText.Bind(new TextBlock { Foreground = Palette.Grey, FontSize = 13 }, (TextBlock.TextProperty, () => L.T("正在读取更新内容…"))));
        if (model.IsListening) UiText.Set(status, TextBlock.TextProperty, () => L.T("正在记录会议：更新会先结束本场会议（记录会保存），再重启会译。"));

        UiText.Set(later, ContentControl.ContentProperty, () => L.T("下次提醒"));
        later.Click += (_, _) => Close();
        UiText.Set(now, ContentControl.ContentProperty, () => L.T("立即更新"));
        now.Click += async (_, _) => await UpdateNow();

        Content = new StackPanel
        {
            Margin = new Thickness(22, 18, 22, 20),
            Children =
            {
                title, jump,
                new ScrollViewer { Content = notesHost, MaxHeight = 220 },
                bar, status,
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10, Margin = new Thickness(0, 22, 0, 0), Children = { later, now } },
            },
        };
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape && later.IsEnabled) Close(); };
        if (presetNotes != null) ShowNotes(presetNotes);
        else Opened += async (_, _) => ShowNotes(await updates.Notes());
    }

    private void ShowNotes(List<string> lines)
    {
        notesHost.Children.Clear();
        var ink = Palette.Ink;
        if (lines.Count == 0)
        {
            notesHost.Children.Add(UiText.Bind(new TextBlock { FontSize = 13, Foreground = ink }, (TextBlock.TextProperty, () => L.T("改进了使用体验，修复了一些问题。"))));
            return;
        }
        foreach (var line in lines)
        {
            var dot = new TextBlock { Text = "•", Foreground = Palette.Primary, FontSize = 13, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            notesHost.Children.Add(new DockPanel
            {
                Margin = new Thickness(0, 0, 0, 6),
                Children = { dot, new TextBlock { Text = line, FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 20, Foreground = ink } },
            });
        }
    }

    private async Task UpdateNow()
    {
        later.IsEnabled = now.IsEnabled = false;
        UiText.Set(now, ContentControl.ContentProperty, () => L.T("下载中…"));
        bar.IsVisible = true;
        UiText.Set(status, TextBlock.TextProperty, () => L.T("正在下载新版本… 0%"));
        var ok = await updates.Download(p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            bar.Value = p;
            UiText.Set(status, TextBlock.TextProperty, () => L.F("正在下载新版本… {0}%", p));
        }));
        if (!ok)
        {
            bar.IsVisible = false;
            UiText.Set(status, TextBlock.TextProperty, () => L.T("下载失败，请检查网络后再试。"));
            UiText.Set(now, ContentControl.ContentProperty, () => L.T("重试"));
            later.IsEnabled = now.IsEnabled = true;
            return;
        }
        bar.Value = 100;
        UiText.Set(status, TextBlock.TextProperty, () => L.T("下载完成，正在安装，会译会自动重新打开…"));
        await Task.Delay(600);
        App.Instance.RestartToUpdate();
    }

    /// Developer snapshot: the box with sample notes.
    public static Window ForSnapshot(MacAppModel model, Updates updates, string next, List<string> notes) =>
        new UpdateWindow(model, updates, next, notes);
}
