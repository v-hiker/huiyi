using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// 悬浮字幕 (the Windows app's SubtitleWindow): the translation of what is being said, large, with
/// the original under it and the speaker above. Never takes focus; drag it anywhere. Clears after a
/// quiet spell.
public partial class SubtitleWindow : FloatingWindow
{
    private readonly DispatcherTimer quiet = new() { Interval = TimeSpan.FromSeconds(6) };
    private MeetingController.Subtitle? lastSubtitle;
    private bool placed;
    private bool syncingOpacity = true;

    private static readonly Avalonia.Media.IBrush BadgeBack = Palette.Solid(0x25, 0x29, 0x39);
    private static readonly Avalonia.Media.IBrush BadgeBorder = Palette.Solid(0x3A, 0x3F, 0x55);

    public SubtitleWindow() : this(null!) { }

    public SubtitleWindow(MacAppModel model) : base(model)
    {
        InitializeComponent();
        if (model == null) return;
        PanelIcon.Content = Glyphs.Icon(Glyphs.Panel, 13);
        StopIcon.Content = Glyphs.Icon(Glyphs.Stop, 11);
        OpacityBtn.Content = Glyphs.Icon(Glyphs.Opacity, 12);
        DragBy(Bar);
        QuickOpacitySlider.ValueChanged += (_, _) => QuickOpacityChanged();
        OpacityBtn.Click += (_, _) =>
        {
            ApplyOpacity();
            syncingFont = true;
            QuickFontSlider.Value = model.Settings.SubtitleFontSize;
            QuickFontValue.Text = $"{QuickFontSlider.Value:0}";
            syncingFont = false;
        };
        // At the current size from the start (see LivePanel): never pulled up to its minimum on first show.
        QuickFontSlider.Value = model.Settings.SubtitleFontSize;
        QuickFontValue.Text = $"{QuickFontSlider.Value:0}";
        QuickFontSlider.ValueChanged += (_, _) => QuickFontChanged();
        quiet.Tick += (_, _) =>
        {
            quiet.Stop();
            lastSubtitle = null;
            if (!model.IsPaused) Idle();
        };
        model.StateChanged += RenderMic;
        model.StateChanged += RenderPause;
        model.LineChanged += _ => RefreshSpeakerBadge();
        model.Store.Changed += () => Dispatcher.UIThread.Post(RefreshSpeakerBadge);
        RenderMic();
        RenderPause();
        Idle();
    }

    private void RenderMic()
    {
        var on = Model.Settings.ListenMic;
        MicBtn.Content = Glyphs.Icon(on ? Glyphs.Mic : Glyphs.MicOff, 13);
        MicBtn.Foreground = on ? Palette.NightMuted : Palette.MicOff;
        UiText.Set(MicBtn, ToolTip.TipProperty, () => on
            ? L.T("麦克风开着：点一下闭麦，只听电脑里的声音")
            : L.T("麦克风已关闭：点一下开启，同时收听你和会议室里的声音"));
    }

    private void Mic_Click(object? sender, RoutedEventArgs e) => Model.SetMic(!Model.Settings.ListenMic);

    private void Pause_Click(object? sender, RoutedEventArgs e) => Model.TogglePaused();

    private void RenderPause()
    {
        var paused = Model.IsPaused;
        PauseIcon.Content = Glyphs.Icon(paused ? Glyphs.Play : Glyphs.Pause, 11);
        UiText.Set(PauseLabel, TextBlock.TextProperty, () => paused ? L.T("继续") : L.T("暂停"));
        PauseBtn.Foreground = paused ? Palette.PauseText : Palette.NightMuted;
        UiText.Set(PauseBtn, ToolTip.TipProperty, () => paused ? L.T("继续收听本场会议") : L.T("暂停收听（不结束本场会议）"));
        if (!IsVisible) return;
        if (paused)
        {
            quiet.Stop();
            lastSubtitle = null;
            ShowPausedView();
        }
        else if (lastSubtitle is { } s) Show(s);
        else Idle();
    }

    private void ShowPausedView()
    {
        WhoBadge.Background = Palette.PauseFill;
        WhoBadge.BorderBrush = Palette.PauseDot;
        WhoDot.Fill = Palette.PauseDot;
        WhoText.Foreground = Palette.PauseText;
        UiText.Set(WhoText, TextBlock.TextProperty, () => L.T("已暂停"));
        UiText.Set(StatusText, TextBlock.TextProperty, () => L.T("会议已暂停，点「继续」恢复收听"));
        Bar.BorderBrush = Palette.PauseDot;
        TranslationText.Text = "";
        SourceText.Text = "";
        Fit();
    }

    private void RefreshSpeakerBadge()
    {
        if (!IsVisible || Model.IsPaused || lastSubtitle is not { } s) return;
        ApplySpeakerBadge(s);
    }

    private void ApplySpeakerBadge(MeetingController.Subtitle s)
    {
        var (_, number) = Model.SpeakerOf(s.LineId);
        var accent = number is { } n ? Palette.Speaker(n) : Palette.Primary;
        WhoBadge.Background = BadgeBack;
        WhoBadge.BorderBrush = accent;
        WhoDot.Fill = accent;
        WhoText.Foreground = Palette.NightText;
        UiText.Set(WhoText, TextBlock.TextProperty, () => Model.SpeakerOf(s.LineId).Who);
        UiText.Set(StatusText, TextBlock.TextProperty, () => s.Live ? L.T("正在说") : "");
        Bar.BorderBrush = accent;
    }

    private void Panel_Click(object? sender, RoutedEventArgs e) => App.Instance.SetDisplay(DisplayMode.Notes);

    private void Idle()
    {
        if (Model.IsPaused)
        {
            ShowPausedView();
            return;
        }
        WhoBadge.Background = BadgeBack;
        WhoBadge.BorderBrush = BadgeBorder;
        WhoDot.Fill = Palette.OnAir;
        WhoText.Foreground = Palette.NightText;
        UiText.Set(WhoText, TextBlock.TextProperty, () => L.T("收听中"));
        UiText.Set(StatusText, TextBlock.TextProperty, () => L.T("有人说话时字幕会出现在这里"));
        Bar.BorderBrush = Palette.Primary;
        TranslationText.Text = "";
        SourceText.Text = "";
        Fit();
    }

    /// Two lines for each stream, at the chosen size; the translation's only while translating.
    private void Fit()
    {
        var size = Model.Settings.SubtitleFontSize;
        TranslationText.FontSize = size;
        TranslationText.LineHeight = Math.Round(size * 1.4);
        TranslationBox.Height = TranslationText.LineHeight * 2;
        TranslationBox.IsVisible = Model.Settings.TranslationOn;
        // The original grows with the translation (15 at the default 26), so a big translation never sits over a tiny line.
        var source = Math.Max(15, Math.Round(size * 15 / 26));
        SourceText.FontSize = source;
        SourceText.LineHeight = Math.Round(source * 1.4);
        // With no translation the original is all there is: give it a third line.
        SourceBox.Height = SourceText.LineHeight * (Model.Settings.TranslationOn ? 2 : 3);
    }

    public override void ApplyCapturable()
    {
        base.ApplyCapturable();
        Shared.IsVisible = Model.Settings.HideFromCaptures;
    }

    public new void ApplyOpacity()
    {
        base.ApplyOpacity();
        var pct = Math.Round(AppSettings.ClampOpacity(Model.Settings.OverlayOpacity) * 100);
        syncingOpacity = true;
        QuickOpacitySlider.Value = pct;
        QuickOpacityValue.Text = $"{pct:0}%";
        syncingOpacity = false;
    }

    private bool syncingFont = true;

    /// The subtitle size from the opacity flyout: the same setting as 设置 › 字幕, applied at once.
    private void QuickFontChanged()
    {
        QuickFontValue.Text = $"{QuickFontSlider.Value:0}";
        if (syncingFont) return;
        Model.Settings.SubtitleFontSize = QuickFontSlider.Value;
        Model.SaveSettings();
        Fit();
        Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);
    }

    /// A larger size makes the bar taller: move it up when its bottom would leave the work area.
    public void KeepOnScreen()
    {
        if (!IsVisible) return;
        var area = WorkArea;
        var bottom = Position.Y + (int)Math.Ceiling(Bounds.Height * Scale);
        if (bottom > area.Bottom) Position = new PixelPoint(Position.X, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(Bounds.Height * Scale)));
    }

    private void QuickOpacityChanged()
    {
        QuickOpacityValue.Text = $"{QuickOpacitySlider.Value:0}%";
        if (syncingOpacity) return;
        Model.Settings.OverlayOpacity = AppSettings.ClampOpacity(QuickOpacitySlider.Value / 100.0);
        Model.SaveSettings();
        App.Instance.ApplyOverlayOpacity();
    }

    private double defaultWidth = 900;

    public void ShowLive()
    {
        var area = WorkArea;
        var scale = Scale;
        if (!placed)
        {
            defaultWidth = Math.Min(1000, area.Width / scale * 0.66);
            Width = defaultWidth;
            Position = new PixelPoint(area.X + (int)((area.Width - Width * scale) / 2), area.Bottom - (int)(200 * scale));
            placed = true;
        }
        else if (double.IsNaN(Width) || Width < MinWidth || Bounds.Width < 10 || Bounds.Height < 10)
        {
            // On macOS, a reused SizeToContent + non-activating NSPanel can collapse to 0x0 after Hide().
            defaultWidth = Math.Min(1000, area.Width / scale * 0.66);
            Width = defaultWidth;
            SizeToContent = SizeToContent.Height;
            InvalidateMeasure();
        }
        ApplyOpacity();
        Fit();
        ShowNoFocusWindow();
        if (Bounds.Width < 10 || Bounds.Height < 10)
        {
            Width = defaultWidth;
            SizeToContent = SizeToContent.Height;
            InvalidateMeasure();
            UpdateLayout();
        }
        RenderPause();
        Dispatcher.UIThread.Post(KeepOnScreen, DispatcherPriority.Loaded);
    }

    public void Show(MeetingController.Subtitle s)
    {
        if (!IsVisible) return;
        if (Model.IsPaused)
        {
            ShowPausedView();
            return;
        }
        if (s.Source.Length == 0 && s.Translation.Length == 0)
        {
            lastSubtitle = null;
            Idle();
            return;
        }
        lastSubtitle = s;
        ApplySpeakerBadge(s);
        Fit();
        // The boxes show the end of each stream; what is far out of sight needn't be laid out.
        TranslationText.Text = Model.Settings.TranslationOn ? Tail(s.Translation, 400) : "";
        SourceText.Text = Tail(s.Source, 400);
        // The original sits right under the translation while it fits, and shows its end once it doesn't.
        SourceText.Measure(new Size(SourceBox.Bounds.Width > 0 ? SourceBox.Bounds.Width : Width - 40, double.PositiveInfinity));
        SourceText.VerticalAlignment = SourceText.DesiredSize.Height > SourceBox.Height + 1 ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        quiet.Stop();
        if (!s.Live) quiet.Start();
    }

    private static string Tail(string s, int max) => s.Length <= max ? s : s[^max..];

    private void Stop_Click(object? sender, RoutedEventArgs e) =>
        App.Instance.RequestEndMeeting(Model.ListeningRun, sender as Control);
}
