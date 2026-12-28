using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speech;
using Path = Avalonia.Controls.Shapes.Path;

namespace HuiYi.Mac;

/// 导入音视频: a local recording or video (picked or dropped) or a video page's link, recognized with
/// the local model into a new meeting (the Windows MediaImportWindow).
public sealed class MediaImportWindow : Window
{
    private readonly MacAppModel model;
    private readonly TextBox link = new();
    private readonly CheckBox keepAudio = new() { IsChecked = true, FontSize = 12, Foreground = Palette.Grey, Margin = new Thickness(2, 12, 0, 0) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Palette.Grey, FontSize = 12, Margin = new Thickness(2, 14, 0, 0), IsVisible = false };
    private readonly ProgressBar progress = new() { Minimum = 0, Maximum = 1, Height = 5, Margin = new Thickness(0, 8, 0, 0), IsVisible = false };
    private readonly Button file = new() { Classes = { "primary" }, Padding = new Thickness(22, 8), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button download = new() { Padding = new Thickness(16, 7), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button cancel = new() { Padding = new Thickness(18, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
    private readonly Border drop = new() { Background = Palette.Surface, CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 24, 20, 22) };
    private readonly Rectangle outline = new()
    {
        Stroke = Palette.Line, StrokeThickness = 1.5, StrokeDashArray = [4, 3], RadiusX = 12, RadiusY = 12, IsHitTestVisible = false,
    };
    private CancellationTokenSource? cancellation;

    /// The new meeting, once imported.
    public string? ImportedId { get; private set; }

    public MediaImportWindow(MacAppModel model)
    {
        this.model = model;
        UiText.Set(this, TitleProperty, () => L.T("导入音视频"));
        Icon = Icons.Window();
        Width = 520;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        Background = Palette.Ground;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        panel.Children.Add(UiText.Bind(new TextBlock { FontSize = 20, FontWeight = FontWeight.SemiBold }, (TextBlock.TextProperty, () => L.T("导入音视频"))));
        panel.Children.Add(UiText.Bind(new TextBlock { Classes = { "helper" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 16) },
            (TextBlock.TextProperty, () => model.Settings.UseSonioxAsr ? SonioxFileUi.Route() : L.T("使用本地模型识别，完成后可生成会议纪要"))));

        // The drop target: a dashed card that lights up while a file is dragged over it.
        UiText.Set(file, ContentControl.ContentProperty, () => L.T("选择本地文件"));
        drop.Child = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Path { Data = Geometry.Parse(Glyphs.Import), Stroke = Palette.Primary, StrokeThickness = 1.6, Width = 28, Height = 28, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 12) },
                file,
                UiText.Bind(new TextBlock { FontSize = 12, Foreground = Palette.Grey2, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 10, 0, 0) },
                    (TextBlock.TextProperty, () => L.T("也可以把文件拖到这里 · 支持 WAV、MP3、M4A、MP4、FLAC 等"))),
            },
        };
        DragDrop.SetAllowDrop(drop, true);
        drop.AddHandler(DragDrop.DragEnterEvent, (_, e) => Hover(e));
        drop.AddHandler(DragDrop.DragOverEvent, (_, e) => Hover(e));
        drop.AddHandler(DragDrop.DragLeaveEvent, (_, _) => Light(false));
        drop.AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            Light(false);
            if (cancellation == null && Dropped(e) is { } path) await Run(path, false);
        });
        panel.Children.Add(new Grid { Children = { drop, outline } });

        // Or a link.
        var or = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(0, 18, 0, 10) };
        foreach (var col in new[] { 0, 2 })
        {
            var line = new Border { Height = 1, Background = Palette.Line, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(line, col);
            or.Children.Add(line);
        }
        var orText = UiText.Bind(new TextBlock { FontSize = 12, Foreground = Palette.Grey2, Margin = new Thickness(10, 0) }, (TextBlock.TextProperty, () => L.T("或粘贴视频链接")));
        Grid.SetColumn(orText, 1);
        or.Children.Add(orText);
        panel.Children.Add(or);

        UiText.Set(download, ContentControl.ContentProperty, () => L.T("识别链接"));
        DockPanel.SetDock(download, Dock.Right);
        UiText.Set(link, TextBox.PlaceholderTextProperty, () => L.T("B 站、YouTube 等视频页面的链接"));
        link.TextChanged += (_, _) => download.IsEnabled = cancellation == null && (link.Text ?? "").Trim().Length > 0;
        link.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && download.IsEnabled) await Run((link.Text ?? "").Trim(), true);
        };
        panel.Children.Add(new DockPanel { Children = { download, link } });

        UiText.Set(keepAudio, ContentControl.ContentProperty, () => L.T("保留本地音频，支持点击逐字稿回听"));
        panel.Children.Add(keepAudio);
        panel.Children.Add(status);
        panel.Children.Add(progress);
        UiText.Set(cancel, ContentControl.ContentProperty, () => L.T("关闭"));
        panel.Children.Add(cancel);
        Content = panel;

        file.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = L.T("导入音视频"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(L.T("音视频文件")) { Patterns = MacMediaDecoder.Kinds.Select(k => "*" + k).ToArray() }, FilePickerFileTypes.All],
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await Run(path, false);
        };
        download.Click += async (_, _) => await Run((link.Text ?? "").Trim(), true);
        cancel.Click += (_, _) =>
        {
            if (cancellation != null) cancellation.Cancel();
            else Close();
        };
        Closing += (_, e) =>
        {
            if (cancellation == null) return;
            e.Cancel = true;
            cancellation.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && cancellation == null) Close();
        };
    }

    private void Light(bool on)
    {
        drop.Background = on ? Palette.PrimarySoft : Palette.Surface;
        outline.Stroke = on ? Palette.Primary : Palette.Line;
    }

    private void Hover(DragEventArgs e)
    {
        var ok = cancellation == null && Dropped(e) != null;
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        Light(ok);
    }

    /// The one media file being dropped, or null.
    private static string? Dropped(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles() is { Length: 1 } files && files[0].TryGetLocalPath() is { } path && File.Exists(path)
        && MacMediaDecoder.Kinds.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) ? path : null;

    private void Say(string text)
    {
        status.Text = text;
        status.IsVisible = true;
    }

    /// What the status line says as each import step starts.
    private void ShowStage(ImportStage stage)
    {
        switch (stage)
        {
            case ImportStage.PreparingModels:
                Say(L.T("正在准备识别模型…"));
                break;
            case ImportStage.Downloading:
                Say(L.T("正在下载音轨，首次使用会下载 yt-dlp…"));
                break;
            case ImportStage.Recognizing:
                Say(L.T("正在识别音轨…"));
                progress.IsIndeterminate = false;
                break;
            case ImportStage.SavingAudio:
                Say(L.T("正在保存本地音频…"));
                progress.IsIndeterminate = true;
                break;
        }
    }

    private async Task Run(string input, bool remote)
    {
        if (cancellation != null) return;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var saveAudio = keepAudio.IsChecked == true;
        file.IsEnabled = download.IsEnabled = link.IsEnabled = keepAudio.IsEnabled = false;
        DragDrop.SetAllowDrop(drop, false);
        UiText.Set(cancel, ContentControl.ContentProperty, () => L.T("取消"));
        progress.IsIndeterminate = true;
        progress.IsVisible = true;
        progress.Value = 0;
        try
        {
            var reporter = new Progress<double>(value => progress.Value = value);
            var sonioxStages = new Progress<SonioxFileProgress>(stage =>
            {
                if (cancellation?.Token != token) return;
                progress.IsIndeterminate = true;
                Say(SonioxFileUi.Stage(stage));
            });
            ImportedId = await model.ImportMedia(input, remote, saveAudio, ShowStage, reporter, token,
                () => SonioxFileUi.Confirm(this), sonioxStages);
        }
        catch (OperationCanceledException) { Say(L.T("已取消导入")); }
        catch (ModelsNotReadyException) { Say(L.T("导入失败") + " · " + L.T("请先完成识别模型下载")); }
        catch (SonioxFileException known)
        {
            Log.Debug($"soniox import: failed ({known.Failure}, status={known.Status})");
            Say(L.T("导入失败") + " · " + SonioxFileUi.Failure(known));
        }
        catch (MediaImportException known)
        {
            Log.Debug($"import: failed {known.Failure}");
            Say(L.T("导入失败") + " · " + known.Localized);
        }
        catch (Exception e)
        {
            Log.Debug($"import: failed {e.GetType().Name}");
            Say(L.T("导入失败") + " · " + e.Message);
        }
        finally
        {
            cancellation.Dispose();
            cancellation = null;
            file.IsEnabled = link.IsEnabled = keepAudio.IsEnabled = true;
            download.IsEnabled = (link.Text ?? "").Trim().Length > 0;
            DragDrop.SetAllowDrop(drop, true);
            progress.IsIndeterminate = false;
            progress.IsVisible = false;
            UiText.Set(cancel, ContentControl.ContentProperty, () => L.T("关闭"));
        }
        if (ImportedId != null) Close();
    }
}
