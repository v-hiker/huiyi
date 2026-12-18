using System.Windows;

namespace HuiYi.App;

/// 文字大小 in the panel's opacity popup: the size of the transcript lines and notes, shared with the
/// records window (see ReadingScale).
public partial class NotesWindow
{
    private bool syncingTextSize;

    private void OpacityPopup_Opened(object? sender, EventArgs e)
    {
        var pct = Math.Round(model.Settings.EffectiveLivePanelReadingScale() * 100);
        syncingTextSize = true;
        QuickTextSizeSlider.Value = pct;
        QuickTextSizeValue.Text = $"{pct:0}%";
        syncingTextSize = false;
    }

    private void QuickTextSize_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (QuickTextSizeValue != null) QuickTextSizeValue.Text = $"{QuickTextSizeSlider.Value:0}%";
        // The slider reports a change while the window is still being built: only a hand on it counts.
        if (syncingTextSize || !IsLoaded) return;
        model.SetLivePanelReadingScale(QuickTextSizeSlider.Value / 100.0);
    }
}
