using System.ComponentModel;

namespace HuiYi.App;

/// Reactive scale factors bound by XAML ScaleTransforms:
/// - RecordsFactor: transcript lines & notes inside the Records window (MainWindow).
/// - LivePanelFactor: transcript lines & notes inside the floating Live Panel (NotesWindow).
/// - UiFactor: overall desktop UI scale (80%–200%) for Records, Settings, Glossary, Templates, Todos.
public sealed class ReadingScale : INotifyPropertyChanged
{
    public static ReadingScale Instance { get; } = new();

    private double recordsFactor = 1.0;
    private double livePanelFactor = 1.0;
    private double uiFactor = 1.0;

    public double RecordsFactor
    {
        get => recordsFactor;
        set
        {
            value = AppSettings.ClampReadingScale(value);
            if (Math.Abs(value - recordsFactor) < 0.0001) return;
            recordsFactor = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RecordsFactor)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Factor)));
        }
    }

    /// Legacy alias for RecordsFactor.
    public double Factor
    {
        get => RecordsFactor;
        set => RecordsFactor = value;
    }

    public double LivePanelFactor
    {
        get => livePanelFactor;
        set
        {
            value = AppSettings.ClampReadingScale(value);
            if (Math.Abs(value - livePanelFactor) < 0.0001) return;
            livePanelFactor = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LivePanelFactor)));
        }
    }

    public double UiFactor
    {
        get => uiFactor;
        set
        {
            value = AppSettings.ClampUiScale(value);
            if (Math.Abs(value - uiFactor) < 0.0001) return;
            uiFactor = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UiFactor)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
