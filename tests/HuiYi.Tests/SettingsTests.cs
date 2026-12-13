using System.Text.Json;
using HuiYi;

namespace HuiYi.Tests;

public class SettingsTests
{
    public static TheoryData<string> Presets()
    {
        var data = new TheoryData<string>();
        foreach (var p in ProviderPreset.All) data.Add(p.Id);
        return data;
    }

    // Issue #7: a DeepSeek service made settings.json unwritable, so after a restart the services were gone.
    [Theory]
    [MemberData(nameof(Presets))]
    public void ServicesOfEveryPlatformSurviveARestart(string preset)
    {
        var info = ProviderPreset.Find(preset);
        var settings = new AppSettings
        {
            Providers = [new AiProvider { Preset = preset, Name = info.Name, BaseUrl = info.BaseUrl, Model = "m" }],
        };
        settings.ActiveProviderId = settings.Providers[0].Id;

        var json = JsonSerializer.Serialize(settings, Json.Options);
        var back = JsonSerializer.Deserialize<AppSettings>(json, Json.Options)!;

        var p = Assert.Single(back.Providers);
        Assert.Equal(settings.ActiveProviderId, back.ActiveProviderId);
        Assert.Equal(preset, p.Preset);
        Assert.Equal(info.BaseUrl, p.BaseUrl);
        Assert.DoesNotContain("\"info\"", json);
    }

    [Fact]
    public void OverlayOpacityDefaultsToOpaqueAndClampsSafely()
    {
        var defaults = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.Equal(1.0, defaults.OverlayOpacity);
        Assert.Equal(0.35, AppSettings.ClampOpacity(0.0));
        Assert.Equal(0.35, AppSettings.ClampOpacity(-0.5));
        Assert.Equal(0.75, AppSettings.ClampOpacity(0.75));
        Assert.Equal(1.0, AppSettings.ClampOpacity(1.5));
        Assert.Equal(1.0, AppSettings.ClampOpacity(double.NaN));
    }

    [Fact]
    public void UpdateSettingsDefaultToNonIntrusiveTrayOnlyAndRoundTrip()
    {
        var defaults = JsonSerializer.Deserialize<AppSettings>("{}")!;
        Assert.Equal(UpdateCheckMode.TrayOnly, defaults.UpdateMode);
        Assert.Null(defaults.SkippedUpdateVersion);

        var settings = new AppSettings
        {
            UpdateMode = UpdateCheckMode.PopupWhenIdle,
            SkippedUpdateVersion = "0.6.25",
        };
        var json = JsonSerializer.Serialize(settings, Json.Options);
        var back = JsonSerializer.Deserialize<AppSettings>(json, Json.Options)!;

        Assert.Equal(UpdateCheckMode.PopupWhenIdle, back.UpdateMode);
        Assert.Equal("0.6.25", back.SkippedUpdateVersion);
    }

    [Fact]
    public void ShouldAutoPromptUpdateRespectsModeFullscreenAndSkippedVersion()
    {
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.TrayOnly, "0.6.26", null, null, userBusyOrFullscreen: false));
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.Manual, "0.6.26", null, null, userBusyOrFullscreen: false));
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.PopupWhenIdle, "0.6.26", null, null, userBusyOrFullscreen: true));
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.PopupWhenIdle, "0.6.26", null, "0.6.26", userBusyOrFullscreen: false));
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.PopupWhenIdle, "0.6.26", "0.6.26", null, userBusyOrFullscreen: false));
        Assert.False(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.PopupWhenIdle, null, null, null, userBusyOrFullscreen: false));
        Assert.True(AppSettings.ShouldAutoPromptUpdate(UpdateCheckMode.PopupWhenIdle, "0.6.26", "0.6.25", "0.6.24", userBusyOrFullscreen: false));
    }
}
