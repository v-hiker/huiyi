using Avalonia.Media;
using Avalonia.Media.Immutable;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The product name shown to users (the same rule as on Windows).
public static class Brand
{
    public static string Name => L.Language.StartsWith("zh") ? L.T("会译") : "HuiYi";
    public static string Tagline => L.T("会议实时字幕与纪要");
}

/// 会译's live Day/Night palette (matching Windows Theme.cs) for code-built views.
/// Semantic brushes are mutable SolidColorBrushes so ApplyTheme(dark) repaints every open control immediately.
public static class Palette
{
    public static bool IsDark { get; private set; }
    public static event Action? ThemeChanged;

    public static readonly SolidColorBrush Ground = Mutable(0xF5, 0xF6, 0xFA);
    public static readonly SolidColorBrush Surface = Mutable(0xFF, 0xFF, 0xFF);
    public static readonly SolidColorBrush SurfaceRaised = Mutable(0xF3, 0xF4, 0xF8);
    public static readonly SolidColorBrush SurfaceHover = Mutable(0xF2, 0xF3, 0xF8);
    public static readonly SolidColorBrush Ink = Mutable(0x1E, 0x22, 0x35);
    public static readonly SolidColorBrush Grey = Mutable(0x64, 0x6B, 0x80);
    public static readonly SolidColorBrush Grey2 = Mutable(0x9A, 0xA1, 0xB2);
    public static readonly SolidColorBrush Line = Mutable(0xE3, 0xE6, 0xEE);
    public static readonly SolidColorBrush LineStrong = Mutable(0xD5, 0xD9, 0xE4);
    public static readonly SolidColorBrush Primary = Mutable(0x4F, 0x5B, 0xD5);
    public static readonly SolidColorBrush PrimarySoft = Mutable(0xEC, 0xEE, 0xFC);
    public static readonly SolidColorBrush OnAir = Mutable(0x22, 0xB0, 0x7D);
    public static readonly SolidColorBrush OnAirSoft = Mutable(0xE8, 0xF8, 0xF2);
    public static readonly SolidColorBrush OnAirBorder = Mutable(0xB8, 0xE6, 0xD4);
    public static readonly SolidColorBrush Warn = Mutable(0xD9, 0x82, 0x2B);
    public static readonly SolidColorBrush WarnSoft = Mutable(0xFF, 0xF7, 0xE6);
    public static readonly SolidColorBrush WarnBorder = Mutable(0xF3, 0xD6, 0x9F);
    public static readonly SolidColorBrush Danger = Mutable(0xD9, 0x4B, 0x56);
    public static readonly SolidColorBrush DangerSoft = Mutable(0xFD, 0xEC, 0xEE);
    public static readonly SolidColorBrush DangerBorder = Mutable(0xF5, 0xC2, 0xC7);
    public static readonly SolidColorBrush FieldBg = Mutable(0xFF, 0xFF, 0xFF);
    public static readonly SolidColorBrush SegTrack = Mutable(0xEE, 0xF0, 0xF6);
    public static readonly SolidColorBrush SearchHighlightBg = Mutable(0xFF, 0xE5, 0x8F);
    public static readonly SolidColorBrush SearchHighlightInk = Mutable(0x1E, 0x22, 0x35);

    // Pinned dark overlay brushes (live panel, subtitles, toast).
    public static readonly IBrush Night = Solid(0x1B, 0x1E, 0x2B);
    public static readonly IBrush NightText = Solid(0xE8, 0xEA, 0xF2);
    public static readonly IBrush NightMuted = Solid(0x8E, 0x94, 0xA8);
    public static readonly IBrush NightFaint = Solid(0x6E, 0x74, 0x88);
    public static readonly IBrush NightRaised = Solid(0x25, 0x29, 0x39);
    public static readonly IBrush NightPill = Solid(0x2C, 0x31, 0x48);
    public static readonly IBrush LiveDot = Solid(0xFF, 0x5C, 0x6C);
    public static readonly IBrush MicOff = Solid(0xFF, 0x6B, 0x78);
    public static readonly IBrush PauseFill = Solid(0x3A, 0x2F, 0x22);
    public static readonly IBrush PauseText = Solid(0xF3, 0xC9, 0x95);
    public static readonly IBrush PauseDot = Solid(0xE6, 0xA2, 0x3C);
    public static readonly IBrush White = Brushes.White;

    /// 发言人 1, 2…: told apart at a glance, readable on the dark panel and on light/dark cards.
    private static readonly IBrush[] Speakers =
    [
        Solid(0x5B, 0x8D, 0xEF), Solid(0x2F, 0xB3, 0x8A), Solid(0xB0, 0x7C, 0xE8),
        Solid(0xE0, 0x9B, 0x3D), Solid(0x3B, 0xB4, 0xC9), Solid(0xE0, 0x6C, 0x9A),
    ];

    public static IBrush Speaker(int number) => Speakers[(Math.Max(1, number) - 1) % Speakers.Length];

    public static void ApplyTheme(bool dark)
    {
        var changed = dark != IsDark;
        IsDark = dark;
        if (dark)
        {
            Ground.Color = Rgb(0x13, 0x16, 0x22);
            Surface.Color = Rgb(0x1B, 0x1E, 0x2B);
            SurfaceRaised.Color = Rgb(0x24, 0x29, 0x3B);
            SurfaceHover.Color = Rgb(0x27, 0x2D, 0x40);
            Ink.Color = Rgb(0xE8, 0xEA, 0xF2);
            Grey.Color = Rgb(0x9A, 0xA0, 0xB4);
            Grey2.Color = Rgb(0x6E, 0x75, 0x8C);
            Line.Color = Rgb(0x2B, 0x30, 0x44);
            LineStrong.Color = Rgb(0x3A, 0x40, 0x58);
            Primary.Color = Rgb(0x7D, 0x88, 0xFF);
            PrimarySoft.Color = Rgb(0x26, 0x2C, 0x47);
            OnAir.Color = Rgb(0x28, 0xC2, 0x8B);
            OnAirSoft.Color = Rgb(0x16, 0x32, 0x2A);
            OnAirBorder.Color = Rgb(0x25, 0x66, 0x51);
            Warn.Color = Rgb(0xF5, 0xA6, 0x23);
            WarnSoft.Color = Rgb(0x35, 0x28, 0x15);
            WarnBorder.Color = Rgb(0x6D, 0x4E, 0x1D);
            Danger.Color = Rgb(0xFF, 0x6B, 0x78);
            DangerSoft.Color = Rgb(0x3B, 0x1E, 0x24);
            DangerBorder.Color = Rgb(0x7A, 0x32, 0x3E);
            FieldBg.Color = Rgb(0x16, 0x19, 0x26);
            SegTrack.Color = Rgb(0x23, 0x28, 0x3A);
            SearchHighlightBg.Color = Rgb(0xF2, 0xC9, 0x4C);
            SearchHighlightInk.Color = Rgb(0x1E, 0x22, 0x35);
        }
        else
        {
            Ground.Color = Rgb(0xF5, 0xF6, 0xFA);
            Surface.Color = Rgb(0xFF, 0xFF, 0xFF);
            SurfaceRaised.Color = Rgb(0xF3, 0xF4, 0xF8);
            SurfaceHover.Color = Rgb(0xF2, 0xF3, 0xF8);
            Ink.Color = Rgb(0x1E, 0x22, 0x35);
            Grey.Color = Rgb(0x64, 0x6B, 0x80);
            Grey2.Color = Rgb(0x9A, 0xA1, 0xB2);
            Line.Color = Rgb(0xE3, 0xE6, 0xEE);
            LineStrong.Color = Rgb(0xD5, 0xD9, 0xE4);
            Primary.Color = Rgb(0x4F, 0x5B, 0xD5);
            PrimarySoft.Color = Rgb(0xEC, 0xEE, 0xFC);
            OnAir.Color = Rgb(0x22, 0xB0, 0x7D);
            OnAirSoft.Color = Rgb(0xE8, 0xF8, 0xF2);
            OnAirBorder.Color = Rgb(0xB8, 0xE6, 0xD4);
            Warn.Color = Rgb(0xD9, 0x82, 0x2B);
            WarnSoft.Color = Rgb(0xFF, 0xF7, 0xE6);
            WarnBorder.Color = Rgb(0xF3, 0xD6, 0x9F);
            Danger.Color = Rgb(0xD9, 0x4B, 0x56);
            DangerSoft.Color = Rgb(0xFD, 0xEC, 0xEE);
            DangerBorder.Color = Rgb(0xF5, 0xC2, 0xC7);
            FieldBg.Color = Rgb(0xFF, 0xFF, 0xFF);
            SegTrack.Color = Rgb(0xEE, 0xF0, 0xF6);
            SearchHighlightBg.Color = Rgb(0xFF, 0xE5, 0x8F);
            SearchHighlightInk.Color = Rgb(0x1E, 0x22, 0x35);
        }
        if (changed) ThemeChanged?.Invoke();
    }

    public static IBrush Solid(byte r, byte g, byte b, byte a = 0xFF) => new ImmutableSolidColorBrush(Color.FromArgb(a, r, g, b));
    private static SolidColorBrush Mutable(byte r, byte g, byte b) => new(Rgb(r, g, b));
    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
}
