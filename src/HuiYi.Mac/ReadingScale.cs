using Avalonia.Media;

namespace HuiYi.Mac;

/// Independent reading transforms (Records vs LivePanel) and overall desktop UI scale (80%–200%).
public static class ReadingScale
{
    public static ScaleTransform RecordsTransform { get; } = new(1, 1);
    public static ScaleTransform LivePanelTransform { get; } = new(1, 1);
    public static ScaleTransform UiTransform { get; } = new(1, 1);

    /// Legacy alias for RecordsTransform.
    public static ScaleTransform Transform => RecordsTransform;

    public static double Factor
    {
        get => RecordsTransform.ScaleX;
        set
        {
            value = AppSettings.ClampReadingScale(value);
            if (Math.Abs(value - RecordsTransform.ScaleX) < 0.0001) return;
            RecordsTransform.ScaleX = RecordsTransform.ScaleY = value;
        }
    }

    public static double LivePanelFactor
    {
        get => LivePanelTransform.ScaleX;
        set
        {
            value = AppSettings.ClampReadingScale(value);
            if (Math.Abs(value - LivePanelTransform.ScaleX) < 0.0001) return;
            LivePanelTransform.ScaleX = LivePanelTransform.ScaleY = value;
        }
    }

    public static double UiFactor
    {
        get => UiTransform.ScaleX;
        set
        {
            value = AppSettings.ClampUiScale(value);
            if (Math.Abs(value - UiTransform.ScaleX) < 0.0001) return;
            UiTransform.ScaleX = UiTransform.ScaleY = value;
        }
    }
}
