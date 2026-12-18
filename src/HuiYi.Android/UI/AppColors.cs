using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.OS;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;

namespace HuiYi.App.UI;

/// Central Day/Night theme helper for Android Activities, Fragments and programmatic views.
internal static class AppColors
{
    private static AppTheme currentTheme = AppTheme.System;

    public static void ApplyAppTheme(AppTheme theme)
    {
        currentTheme = theme;
        var mode = theme switch
        {
            AppTheme.Light => AppCompatDelegate.ModeNightNo,
            AppTheme.Dark => AppCompatDelegate.ModeNightYes,
            _ => AppCompatDelegate.ModeNightFollowSystem,
        };
        if (AppCompatDelegate.DefaultNightMode != mode)
            AppCompatDelegate.DefaultNightMode = mode;
    }

    public static bool IsNight(Context? ctx = null)
    {
        if (currentTheme == AppTheme.Dark) return true;
        if (currentTheme == AppTheme.Light) return false;
        var cfg = (ctx ?? Application.Context)?.Resources?.Configuration;
        return cfg != null && (cfg.UiMode & UiMode.NightMask) == UiMode.NightYes;
    }

    public static void ApplyStatusBar(Activity activity, bool forceDark = false)
    {
        var window = activity.Window;
        if (window == null) return;
        var dark = forceDark || IsNight(activity);
        var barColor = forceDark ? Night : Surface(activity);
        if (!OperatingSystem.IsAndroidVersionAtLeast(35) && Build.VERSION.SdkInt >= BuildVersionCodes.Lollipop)
        {
#pragma warning disable CA1422
            window.SetStatusBarColor(new Color(barColor));
#pragma warning restore CA1422
        }
        var controller = WindowCompat.GetInsetsController(window, window.DecorView);
        if (controller != null)
            controller.AppearanceLightStatusBars = !dark;
    }

    private static int Pick(Context? ctx, int light, int dark) => IsNight(ctx) ? dark : light;

    public static int Ground(Context? ctx = null) => Pick(ctx, Color.Rgb(0xF5, 0xF6, 0xFA), Color.Rgb(0x13, 0x16, 0x22));
    public static int Surface(Context? ctx = null) => Pick(ctx, Color.Rgb(0xFF, 0xFF, 0xFF), Color.Rgb(0x1B, 0x1E, 0x2B));
    public static int SurfaceRaised(Context? ctx = null) => Pick(ctx, Color.Rgb(0xF3, 0xF4, 0xF8), Color.Rgb(0x24, 0x29, 0x3B));
    public static int TabTrack(Context? ctx = null) => Pick(ctx, Color.Rgb(0xE8, 0xEB, 0xF2), Color.Rgb(0x23, 0x28, 0x3A));
    public static int Ink(Context? ctx = null) => Pick(ctx, Color.Rgb(0x1E, 0x22, 0x35), Color.Rgb(0xE8, 0xEA, 0xF2));
    public static int Muted(Context? ctx = null) => Pick(ctx, Color.Rgb(0x64, 0x6B, 0x80), Color.Rgb(0x9A, 0xA0, 0xB4));
    public static int Faint(Context? ctx = null) => Pick(ctx, Color.Rgb(0x9A, 0xA1, 0xB2), Color.Rgb(0x6E, 0x75, 0x8C));
    public static int Line(Context? ctx = null) => Pick(ctx, Color.Rgb(0xE3, 0xE6, 0xEE), Color.Rgb(0x2B, 0x30, 0x44));
    public static int LineStrong(Context? ctx = null) => Pick(ctx, Color.Rgb(0xD5, 0xD9, 0xE4), Color.Rgb(0x3A, 0x40, 0x58));
    public static int Primary(Context? ctx = null) => Pick(ctx, Color.Rgb(0x4F, 0x5B, 0xD5), Color.Rgb(0x7D, 0x88, 0xFF));
    public static int PrimarySoft(Context? ctx = null) => Pick(ctx, Color.Rgb(0xEC, 0xEE, 0xFC), Color.Rgb(0x26, 0x2C, 0x47));
    public static int PrimaryBorder(Context? ctx = null) => Pick(ctx, Color.Rgb(0xD5, 0xDA, 0xFA), Color.Rgb(0x3E, 0x48, 0x78));
    public static int OnAir(Context? ctx = null) => Pick(ctx, Color.Rgb(0x22, 0xB0, 0x7D), Color.Rgb(0x28, 0xC2, 0x8B));
    public static int OnAirSoft(Context? ctx = null) => Pick(ctx, Color.Rgb(0xED, 0xF9, 0xF3), Color.Rgb(0x16, 0x32, 0x2A));
    public static int OnAirInk(Context? ctx = null) => Pick(ctx, Color.Rgb(0x14, 0x86, 0x5F), Color.Rgb(0x5C, 0xE0, 0xAF));
    public static int Warn(Context? ctx = null) => Pick(ctx, Color.Rgb(0xD9, 0x82, 0x2B), Color.Rgb(0xF5, 0xA6, 0x23));
    public static int WarnSoft(Context? ctx = null) => Pick(ctx, Color.Rgb(0xFF, 0xF8, 0xEC), Color.Rgb(0x35, 0x28, 0x15));
    public static int WarnBorder(Context? ctx = null) => Pick(ctx, Color.Rgb(0xF2, 0xD8, 0xAE), Color.Rgb(0x6D, 0x4E, 0x1D));
    public static int WarnInk(Context? ctx = null) => Pick(ctx, Color.Rgb(0x9A, 0x5B, 0x13), Color.Rgb(0xF7, 0xC6, 0x76));
    public static int Danger(Context? ctx = null) => Pick(ctx, Color.Rgb(0xD5, 0x48, 0x4D), Color.Rgb(0xFF, 0x6B, 0x78));
    public static int DangerSoft(Context? ctx = null) => Pick(ctx, Color.Rgb(0xFD, 0xED, 0xEE), Color.Rgb(0x3B, 0x1E, 0x24));
    public static int DangerBorder(Context? ctx = null) => Pick(ctx, Color.Rgb(0xF3, 0xC6, 0xC8), Color.Rgb(0x7A, 0x32, 0x3E));

    // Pinned dark colors (live panel & overlays stay dark in both Day and Night).
    public static readonly int Night = Color.Rgb(0x1B, 0x1E, 0x2B);
    public static readonly int NightRaised = Color.Rgb(0x25, 0x29, 0x39);
    public static readonly int NightText = Color.Rgb(0xE8, 0xEA, 0xF2);
    public static readonly int NightMuted = Color.Rgb(0x8E, 0x94, 0xA8);
}
