using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace HuiYi.App;

/// Live Light / Dark / Follow-System theme palette shared by App.xaml (via DynamicResource) and
/// code-built views (via static properties returning the active theme's frozen brushes).
public static class Theme
{
    private sealed record Palette(
        Brush Ground,
        Brush Surface,
        Brush SurfaceRaised,
        Brush SurfaceHover,
        Brush Ink,
        Brush Muted,
        Brush Faint,
        Brush Line,
        Brush LineStrong,
        Brush Primary,
        Brush PrimaryHover,
        Brush PrimarySoft,
        Brush OnAir,
        Brush OnAirSoft,
        Brush OnAirBorder,
        Brush Warn,
        Brush WarnSoft,
        Brush WarnBorder,
        Brush Danger,
        Brush DangerSoft,
        Brush DangerBorder,
        Brush FieldBg,
        Brush FieldFocusBg,
        Brush SegTrack,
        Brush TrackOff,
        Brush ScrollThumb,
        Brush PopupBg,
        Brush PopupBorder,
        Brush SearchHighlightBg,
        Brush SearchHighlightInk);

    private static readonly Palette LightPalette = new(
        Ground: Frozen(0xF5, 0xF6, 0xFA),
        Surface: Frozen(0xFF, 0xFF, 0xFF),
        SurfaceRaised: Frozen(0xF3, 0xF4, 0xF8),
        SurfaceHover: Frozen(0xF2, 0xF3, 0xF8),
        Ink: Frozen(0x1E, 0x22, 0x35),
        Muted: Frozen(0x64, 0x6B, 0x80),
        Faint: Frozen(0x9A, 0xA1, 0xB2),
        Line: Frozen(0xE3, 0xE6, 0xEE),
        LineStrong: Frozen(0xD5, 0xD9, 0xE4),
        Primary: Frozen(0x4F, 0x5B, 0xD5),
        PrimaryHover: Frozen(0x42, 0x4D, 0xC2),
        PrimarySoft: Frozen(0xEC, 0xEE, 0xFC),
        OnAir: Frozen(0x22, 0xB0, 0x7D),
        OnAirSoft: Frozen(0xE8, 0xF8, 0xF2),
        OnAirBorder: Frozen(0xB8, 0xE6, 0xD4),
        Warn: Frozen(0xD9, 0x82, 0x2B),
        WarnSoft: Frozen(0xFF, 0xF7, 0xE6),
        WarnBorder: Frozen(0xF3, 0xD6, 0x9F),
        Danger: Frozen(0xD9, 0x4B, 0x56),
        DangerSoft: Frozen(0xFD, 0xEC, 0xEE),
        DangerBorder: Frozen(0xF5, 0xC2, 0xC7),
        FieldBg: Frozen(0xFF, 0xFF, 0xFF),
        FieldFocusBg: Frozen(0xFF, 0xFF, 0xFF),
        SegTrack: Frozen(0xEE, 0xF0, 0xF6),
        TrackOff: Frozen(0xD5, 0xDB, 0xE7),
        ScrollThumb: Frozen(0xC2, 0xC8, 0xD6),
        PopupBg: Frozen(0xFF, 0xFF, 0xFF),
        PopupBorder: Frozen(0xE3, 0xE6, 0xEE),
        SearchHighlightBg: Frozen(0xFF, 0xE5, 0x8F),
        SearchHighlightInk: Frozen(0x1E, 0x22, 0x35));

    private static readonly Palette DarkPalette = new(
        Ground: Frozen(0x13, 0x16, 0x22),
        Surface: Frozen(0x1B, 0x1E, 0x2B),
        SurfaceRaised: Frozen(0x24, 0x29, 0x3B),
        SurfaceHover: Frozen(0x27, 0x2D, 0x40),
        Ink: Frozen(0xE8, 0xEA, 0xF2),
        Muted: Frozen(0x9A, 0xA0, 0xB4),
        Faint: Frozen(0x6E, 0x75, 0x8C),
        Line: Frozen(0x2B, 0x30, 0x44),
        LineStrong: Frozen(0x3A, 0x40, 0x58),
        Primary: Frozen(0x7D, 0x88, 0xFF),
        PrimaryHover: Frozen(0x6D, 0x79, 0xF2),
        PrimarySoft: Frozen(0x26, 0x2C, 0x47),
        OnAir: Frozen(0x28, 0xC2, 0x8B),
        OnAirSoft: Frozen(0x16, 0x32, 0x2A),
        OnAirBorder: Frozen(0x25, 0x66, 0x51),
        Warn: Frozen(0xF5, 0xA6, 0x23),
        WarnSoft: Frozen(0x35, 0x28, 0x15),
        WarnBorder: Frozen(0x6D, 0x4E, 0x1D),
        Danger: Frozen(0xFF, 0x6B, 0x78),
        DangerSoft: Frozen(0x3B, 0x1E, 0x24),
        DangerBorder: Frozen(0x7A, 0x32, 0x3E),
        FieldBg: Frozen(0x16, 0x19, 0x26),
        FieldFocusBg: Frozen(0x1E, 0x22, 0x33),
        SegTrack: Frozen(0x23, 0x28, 0x3A),
        TrackOff: Frozen(0x35, 0x3B, 0x52),
        ScrollThumb: Frozen(0x4A, 0x51, 0x6B),
        PopupBg: Frozen(0x1F, 0x23, 0x33),
        PopupBorder: Frozen(0x34, 0x3A, 0x52),
        SearchHighlightBg: Frozen(0xF2, 0xC9, 0x4C),
        SearchHighlightInk: Frozen(0x1E, 0x22, 0x35));

    private static AppTheme currentMode = AppTheme.System;
    private static bool appliedOnce;
    private static bool systemEventsHooked;
    private static bool loadedHandlerRegistered;

    public static bool IsDark { get; private set; }
    public static event Action? Changed;

    private static Palette Active => IsDark ? DarkPalette : LightPalette;

    public static Brush Ground => Active.Ground;
    public static Brush Surface => Active.Surface;
    public static Brush SurfaceRaised => Active.SurfaceRaised;
    public static Brush SurfaceHover => Active.SurfaceHover;
    public static Brush Ink => Active.Ink;
    public static Brush Muted => Active.Muted;
    public static Brush Grey => Active.Muted;
    public static Brush Faint => Active.Faint;
    public static Brush Grey2 => Active.Faint;
    public static Brush Line => Active.Line;
    public static Brush LineStrong => Active.LineStrong;
    public static Brush Primary => Active.Primary;
    public static Brush PrimaryHover => Active.PrimaryHover;
    public static Brush PrimarySoft => Active.PrimarySoft;
    public static Brush OnAir => Active.OnAir;
    public static Brush OnAirSoft => Active.OnAirSoft;
    public static Brush OnAirBorder => Active.OnAirBorder;
    public static Brush Warn => Active.Warn;
    public static Brush WarnSoft => Active.WarnSoft;
    public static Brush WarnBorder => Active.WarnBorder;
    public static Brush Danger => Active.Danger;
    public static Brush DangerSoft => Active.DangerSoft;
    public static Brush DangerBorder => Active.DangerBorder;
    public static Brush FieldBg => Active.FieldBg;
    public static Brush FieldFocusBg => Active.FieldFocusBg;
    public static Brush SegTrack => Active.SegTrack;
    public static Brush TrackOff => Active.TrackOff;
    public static Brush ScrollThumb => Active.ScrollThumb;
    public static Brush PopupBg => Active.PopupBg;
    public static Brush PopupBorder => Active.PopupBorder;
    public static Brush SearchHighlightBg => Active.SearchHighlightBg;
    public static Brush SearchHighlightInk => Active.SearchHighlightInk;

    // Pinned dark palette for floating overlays (live panel, floating subtitles, speak input).
    public static readonly Brush Night = Frozen(0x1B, 0x1E, 0x2B);
    public static readonly Brush NightText = Frozen(0xE8, 0xEA, 0xF2);
    public static readonly Brush NightMuted = Frozen(0x8E, 0x94, 0xA8);
    public static readonly Brush NightRaised = Frozen(0x25, 0x29, 0x39);

    /// 发言人 1, 2…: told apart at a glance, readable on the dark panel and on white.
    private static readonly Brush[] Speakers =
    [
        Frozen(0x5B, 0x8D, 0xEF), Frozen(0x2F, 0xB3, 0x8A), Frozen(0xB0, 0x7C, 0xE8),
        Frozen(0xE0, 0x9B, 0x3D), Frozen(0x3B, 0xB4, 0xC9), Frozen(0xE0, 0x6C, 0x9A),
    ];

    public static Brush Speaker(int number) => Speakers[(Math.Max(1, number) - 1) % Speakers.Length];

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 0;
        }
        catch
        {
            return false;
        }
    }

    public static void Apply(AppTheme mode)
    {
        EnsureHooks();
        currentMode = mode;
        var dark = mode switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => IsSystemDark(),
        };
        var changed = !appliedOnce || dark != IsDark;
        IsDark = dark;
        appliedOnce = true;

        var p = Active;
        if (Application.Current is { } app)
        {
            var r = app.Resources;
            r["Ground"] = p.Ground;
            r["Surface"] = p.Surface;
            r["SurfaceRaised"] = p.SurfaceRaised;
            r["SurfaceHover"] = p.SurfaceHover;
            r["Ink"] = p.Ink;
            r["Muted"] = p.Muted;
            r["Faint"] = p.Faint;
            r["Line"] = p.Line;
            r["LineStrong"] = p.LineStrong;
            r["Primary"] = p.Primary;
            r["PrimaryHover"] = p.PrimaryHover;
            r["PrimarySoft"] = p.PrimarySoft;
            r["OnAir"] = p.OnAir;
            r["OnAirSoft"] = p.OnAirSoft;
            r["OnAirBorder"] = p.OnAirBorder;
            r["Warn"] = p.Warn;
            r["WarnSoft"] = p.WarnSoft;
            r["WarnBorder"] = p.WarnBorder;
            r["Danger"] = p.Danger;
            r["DangerSoft"] = p.DangerSoft;
            r["DangerBorder"] = p.DangerBorder;
            r["FieldBg"] = p.FieldBg;
            r["FieldFocusBg"] = p.FieldFocusBg;
            r["SegTrack"] = p.SegTrack;
            r["TrackOff"] = p.TrackOff;
            r["ScrollThumb"] = p.ScrollThumb;
            r["PopupBg"] = p.PopupBg;
            r["PopupBorder"] = p.PopupBorder;
            r["SearchHighlightBg"] = p.SearchHighlightBg;
            r["SearchHighlightInk"] = p.SearchHighlightInk;

            foreach (Window w in app.Windows)
                ApplyTitleBarIfStandard(w);
        }

        if (changed) Changed?.Invoke();
    }

    public static void Shutdown()
    {
        if (!systemEventsHooked) return;
        systemEventsHooked = false;
        try { SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
    }

    /// Clamps a window's bounds safely inside the desktop work area (especially helpful after UI zoom).
    public static void ClampWindowToWorkArea(Window w)
    {
        if (w.WindowState == WindowState.Maximized) return;
        var area = SystemParameters.WorkArea;
        if (area.Width <= 0 || area.Height <= 0) return;
        if (w.Width > area.Width) w.Width = area.Width;
        if (w.Height > area.Height) w.Height = area.Height;
        if (w.Left + w.Width > area.Right) w.Left = Math.Max(area.Left, area.Right - w.Width);
        if (w.Top + w.Height > area.Bottom) w.Top = Math.Max(area.Top, area.Bottom - w.Height);
        if (w.Left < area.Left) w.Left = area.Left;
        if (w.Top < area.Top) w.Top = area.Top;
    }

    private static void EnsureHooks()
    {
        if (!systemEventsHooked)
        {
            systemEventsHooked = true;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        }
        if (!loadedHandlerRegistered)
        {
            loadedHandlerRegistered = true;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) =>
                {
                    if (sender is Window w) ApplyTitleBarIfStandard(w);
                }));
        }
    }

    private static void ApplyTitleBarIfStandard(Window w)
    {
        if (w.WindowStyle == WindowStyle.None) return;
        if (Equals(w.Tag, "custom-theme")) return;
        Native.SetDarkTitleBar(w, IsDark);
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
            return;
        if (currentMode != AppTheme.System) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (currentMode == AppTheme.System) Apply(AppTheme.System);
        });
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var x = new SolidColorBrush(Color.FromRgb(r, g, b));
        x.Freeze();
        return x;
    }
}
