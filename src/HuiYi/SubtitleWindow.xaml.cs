using HuiYi.Localization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace HuiYi.App;

/// 悬浮字幕: the translation of what is being said, large, with the original under it and the
/// speaker above. Never takes focus; drag it anywhere. Clears after a quiet spell.
public partial class SubtitleWindow : Window
{
    private readonly AppModel model;
    private readonly DispatcherTimer quiet = new() { Interval = TimeSpan.FromSeconds(6) };
    private MeetingController.Subtitle? lastSubtitle;
    private bool placed;
    private bool syncingOpacity = true;

    public SubtitleWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        ApplyOpacity();
        SourceInitialized += (_, _) =>
        {
            Native.MakeNonActivating(this);
            ApplyCapturable();
            ApplyOpacity();
        };
        Bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        quiet.Tick += (_, _) =>
        {
            quiet.Stop();
            lastSubtitle = null;
            if (!model.IsPaused) Idle();
        };
        model.StateChanged += RenderMic;
        model.StateChanged += RenderPause;
        model.LineChanged += _ => RefreshSpeakerBadge();
        model.Store.Changed += () => Dispatcher.BeginInvoke(RefreshSpeakerBadge);
        RenderMic();
        RenderPause();
        Idle();
    }

    /// The microphone button, as on the panel: a crossed-out mic in red while it is closed.
    private void RenderMic()
    {
        var on = model.Settings.ListenMic;
        MicIcon.Text = on ? "" : "";
        MicBtn.Foreground = on ? Theme.NightMuted : MicOffBrush;
        UiText.Set(MicBtn, "ToolTip", () => on
            ? L.T("麦克风开着：点一下闭麦，只听电脑里的声音")
            : L.T("麦克风已关闭：点一下开启，同时收听你和会议室里的声音"));
    }

    private static readonly System.Windows.Media.Brush MicOffBrush = MakeFrozen(0xFF, 0x6B, 0x78);
    private static readonly System.Windows.Media.Brush LiveDotBrush = MakeFrozen(0x22, 0xB0, 0x7D);
    private static readonly System.Windows.Media.Brush BadgeDefaultBg = MakeFrozen(0x25, 0x29, 0x39);
    private static readonly System.Windows.Media.Brush BadgeDefaultBorder = MakeFrozen(0x3A, 0x3F, 0x55);
    private static readonly System.Windows.Media.Brush BadgeDefaultText = MakeFrozen(0xE8, 0xEA, 0xF2);
    private static readonly System.Windows.Media.Brush PauseAmberBrush = MakeFrozen(0xE6, 0xA2, 0x3C);
    private static readonly System.Windows.Media.Brush PauseBgBrush = MakeFrozen(0x3A, 0x2F, 0x22);
    private static readonly System.Windows.Media.Brush PauseTextBrush = MakeFrozen(0xF3, 0xC9, 0x95);

    private static System.Windows.Media.Brush MakeFrozen(byte r, byte g, byte b)
    {
        var x = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        x.Freeze();
        return x;
    }

    private void Mic_Click(object sender, RoutedEventArgs e) => model.SetMic(!model.Settings.ListenMic);

    private void Pause_Click(object sender, RoutedEventArgs e) => model.TogglePaused();

    private void RenderPause()
    {
        var paused = model.IsPaused;
        PauseIcon.Text = paused ? "\uE768" : "\uE769";
        UiText.Set(PauseLabel, "Text", () => paused ? L.T("继续") : L.T("暂停"));
        PauseBtn.Foreground = paused ? PauseTextBrush : Theme.NightMuted;
        UiText.Set(PauseBtn, "ToolTip", () => paused ? L.T("继续收听本场会议") : L.T("暂停收听（不结束本场会议）"));
        if (!IsVisible) return;
        if (paused)
        {
            quiet.Stop();
            lastSubtitle = null;
            ShowPausedView();
        }
        else if (lastSubtitle is { } s)
        {
            Show(s);
        }
        else
        {
            Idle();
        }
    }

    private void ShowPausedView()
    {
        WhoBadge.Background = PauseBgBrush;
        WhoBadge.BorderBrush = PauseAmberBrush;
        WhoDot.Fill = PauseAmberBrush;
        WhoText.Foreground = PauseTextBrush;
        UiText.Set(WhoText, "Text", () => L.T("已暂停"));
        UiText.Set(StatusText, "Text", () => L.T("会议已暂停，点「继续」恢复收听"));
        Bar.BorderBrush = PauseAmberBrush;
        TranslationText.Text = "";
        SourceText.Text = "";
        Fit();
    }

    private void RefreshSpeakerBadge()
    {
        if (!IsVisible || model.IsPaused || lastSubtitle is not { } s) return;
        ApplySpeakerBadge(s);
    }

    private void ApplySpeakerBadge(MeetingController.Subtitle s)
    {
        var (_, number) = model.SpeakerOf(s.LineId);
        var accent = number is { } n ? Theme.Speaker(n) : Theme.Primary;
        WhoBadge.Background = BadgeDefaultBg;
        WhoBadge.BorderBrush = accent;
        WhoDot.Fill = accent;
        WhoText.Foreground = BadgeDefaultText;
        UiText.Set(WhoText, "Text", () => model.SpeakerOf(s.LineId).Who);
        UiText.Set(StatusText, "Text", () => s.Live ? L.T("正在说") : "");
        Bar.BorderBrush = accent;
    }

    private void Panel_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).SetDisplay(DisplayMode.Notes);

    private void Idle()
    {
        if (model.IsPaused)
        {
            ShowPausedView();
            return;
        }
        WhoBadge.Background = BadgeDefaultBg;
        WhoBadge.BorderBrush = BadgeDefaultBorder;
        WhoDot.Fill = LiveDotBrush;
        WhoText.Foreground = BadgeDefaultText;
        UiText.Set(WhoText, "Text", () => L.T("收听中"));
        UiText.Set(StatusText, "Text", () => L.T("有人说话时字幕会出现在这里"));
        Bar.BorderBrush = Theme.Primary;
        TranslationText.Text = "";
        SourceText.Text = "";
        Fit();
    }

    /// Two lines for each stream, at the chosen size; the translation's only while translating.
    private void Fit()
    {
        var size = model.Settings.SubtitleFontSize;
        TranslationText.FontSize = size;
        TranslationText.LineHeight = Math.Round(size * 1.4);
        TranslationBox.Height = TranslationText.LineHeight * 2;
        TranslationBox.Visibility = model.Settings.TranslationOn ? Visibility.Visible : Visibility.Collapsed;
        // The original grows with the translation (15 at the default 26), so a big translation never sits over a tiny line.
        var source = Math.Max(15, Math.Round(size * 15 / 26));
        SourceText.FontSize = source;
        SourceText.LineHeight = Math.Round(source * 1.4);
        // With no translation the original is all there is: give it a third line.
        SourceBox.Height = SourceText.LineHeight * (model.Settings.TranslationOn ? 2 : 3);
    }

    public void ApplyCapturable()
    {
        Native.SetCapturable(this, !model.Settings.HideFromCaptures);
        Shared.Visibility = model.Settings.HideFromCaptures ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ApplyOpacity()
    {
        var value = AppSettings.ClampOpacity(model.Settings.OverlayOpacity);
        Opacity = value;
        var pct = Math.Round(value * 100);
        syncingOpacity = true;
        if (QuickOpacitySlider != null) QuickOpacitySlider.Value = pct;
        if (QuickOpacityValue != null) QuickOpacityValue.Text = $"{pct:0}%";
        syncingOpacity = false;
    }

    private void OpacityBtn_Click(object sender, RoutedEventArgs e)
    {
        ApplyOpacity();
        OpacityPopup.IsOpen = !OpacityPopup.IsOpen;
    }

    private void QuickOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QuickOpacityValue != null) QuickOpacityValue.Text = $"{QuickOpacitySlider.Value:0}%";
        if (syncingOpacity) return;
        model.Settings.OverlayOpacity = AppSettings.ClampOpacity(QuickOpacitySlider.Value / 100.0);
        model.SaveSettings();
        ((App)Application.Current).ApplyOverlayOpacity();
    }

    public void ShowNoFocus()
    {
        if (!placed)
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(1000, area.Width * 0.66);
            Left = area.Left + (area.Width - Width) / 2;
            Top = area.Bottom - 200;
            placed = true;
        }
        ApplyOpacity();
        Fit();
        Show();
        RenderPause();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(KeepOnScreen));
    }

    public void Show(MeetingController.Subtitle s)
    {
        if (!IsVisible) return;
        if (model.IsPaused)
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
        TranslationText.Text = model.Settings.TranslationOn ? Tail(s.Translation, 400) : "";
        SourceText.Text = Tail(s.Source, 400);
        // The original sits right under the translation while it fits, and shows its end once it doesn't.
        SourceText.VerticalAlignment = VerticalAlignment.Top;
        SourceBox.UpdateLayout();
        if (SourceText.ActualHeight > SourceBox.Height + 1) SourceText.VerticalAlignment = VerticalAlignment.Bottom;
        quiet.Stop();
        if (!s.Live) quiet.Start();
    }

    private static string Tail(string s, int max) => s.Length <= max ? s : s[^max..];

    private void Stop_Click(object sender, RoutedEventArgs e) =>
        ((App)Application.Current).RequestEndMeeting(model.ListeningRun, sender as FrameworkElement);
}
