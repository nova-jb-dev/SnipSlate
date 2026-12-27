using System.IO;
using SnipSlate.Models;
using SnipSlate.Services;
using Xunit;

namespace SnipSlate.Tests;

public sealed class SettingsMigrationTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public SettingsMigrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_settings_test_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void Load_V111Settings_MigratesLayoutOnceToVersion2AndPreservesExistingSettings()
    {
        // v1.1.1 settings.json (no LayoutVersion, no ToolbarOnTop, no Theme; CarouselOnSide was false)
        string v111Json = $$"""
        {
          "ScreenshotsDirectory": "{{_screenshotsDir.Replace("\\", "\\\\")}}",
          "PhotoHotkey": { "Ctrl": true, "Shift": false, "Alt": true, "Key": "P" },
          "VideoHotkey": { "Ctrl": true, "Shift": true, "Alt": false, "Key": "R" },
          "FullScreenCaptureKey": "F",
          "EnableScrollCapture": false,
          "SelectedColorHex": "#FF0A84FF",
          "StrokeWidth": 6,
          "FontSize": 24,
          "LastTool": "Rectangle",
          "FillShapes": true,
          "CarouselLimit": 35,
          "RecentFiles": [],
          "LastOpenedFile": null,
          "CarouselOnSide": false,
          "RunAtStartup": false,
          "StartupConfigured": true,
          "VideoFps": 60,
          "VideoCrf": 18,
          "CustomFfmpegPath": ""
        }
        """;
        File.WriteAllText(_settingsPath, v111Json);

        var service = new SettingsService(_settingsPath);
        var s = service.Current;

        // Migrated layout defaults
        Assert.Equal(2, s.LayoutVersion);
        Assert.True(s.CarouselOnSide);
        Assert.False(s.ToolbarOnTop);
        Assert.Equal(AppTheme.Dark, s.Theme);

        // Existing v1.1.1 settings preserved untouched
        Assert.Equal(_screenshotsDir, s.ScreenshotsDirectory);
        Assert.Equal("P", s.PhotoHotkey.Key);
        Assert.True(s.PhotoHotkey.Alt);
        Assert.Equal("R", s.VideoHotkey.Key);
        Assert.Equal("F", s.FullScreenCaptureKey);
        Assert.False(s.EnableScrollCapture);
        Assert.Equal("#FF0A84FF", s.SelectedColorHex);
        Assert.Equal(6, s.StrokeWidth);
        Assert.Equal(24, s.FontSize);
        Assert.Equal(AnnotationToolType.Rectangle, s.LastTool);
        Assert.True(s.FillShapes);
        Assert.Equal(35, s.CarouselLimit);
        Assert.Equal(60, s.VideoFps);
        Assert.Equal(18, s.VideoCrf);

        // Migration persisted to disk
        string savedJson = File.ReadAllText(_settingsPath);
        Assert.Contains("\"LayoutVersion\": 2", savedJson);
    }

    [Fact]
    public void Load_MigratedSettings_NeverOverwritesUserLayoutChoice()
    {
        var first = new SettingsService(_settingsPath);
        Assert.Equal(2, first.Current.LayoutVersion);
        Assert.True(first.Current.CarouselOnSide);
        Assert.False(first.Current.ToolbarOnTop);

        // User chooses bottom captures + top tools
        first.Current.CarouselOnSide = false;
        first.Current.ToolbarOnTop = true;
        first.Current.Theme = AppTheme.Light;
        first.Save();

        // Reload in a fresh SettingsService instance
        var reloaded = new SettingsService(_settingsPath);
        Assert.Equal(2, reloaded.Current.LayoutVersion);
        Assert.False(reloaded.Current.CarouselOnSide);
        Assert.True(reloaded.Current.ToolbarOnTop);
        Assert.Equal(AppTheme.Light, reloaded.Current.Theme);
    }

    [Theory]
    [InlineData(AppTheme.Dark, true, true)]
    [InlineData(AppTheme.Dark, false, true)]
    [InlineData(AppTheme.Light, true, false)]
    [InlineData(AppTheme.Light, false, false)]
    [InlineData(AppTheme.System, true, false)]
    [InlineData(AppTheme.System, false, true)]
    [InlineData(AppTheme.System, null, true)]
    public void ThemeService_ResolveIsDark_MatchesExpectedMode(AppTheme setting, bool? systemUsesLight, bool expectedDark)
    {
        Assert.Equal(expectedDark, ThemeService.ResolveIsDark(setting, systemUsesLight));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup failure
        }
    }
}
