using System.Windows;
using Microsoft.Win32;
using SnipSlate.Models;
using SnipSlate.Native;
using Application = System.Windows.Application;

namespace SnipSlate.Services;

public static class ThemeService
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private static readonly Uri DarkThemeUri = new("Styles/Theme.Dark.xaml", UriKind.Relative);
    private static readonly Uri LightThemeUri = new("Styles/Theme.Light.xaml", UriKind.Relative);

    private static bool _initialized;
    private static AppTheme _currentSetting = AppTheme.Dark;
    private static bool _isDark = true;

    public static AppTheme CurrentSetting => _currentSetting;
    public static bool IsDark => _isDark;

    public static event Action<bool>? ThemeChanged;

    public static void Initialize(AppTheme initialTheme)
    {
        if (!_initialized)
        {
            _initialized = true;
            try
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            }
            catch
            {
                // Ignore if system events are unavailable
            }
        }

        ApplyTheme(initialTheme);
    }

    public static void Shutdown()
    {
        if (!_initialized) return;
        _initialized = false;
        try
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
        catch
        {
            // Ignore
        }
    }

    public static bool ResolveIsDark(AppTheme theme, bool? systemUsesLightTheme)
    {
        return theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            AppTheme.System => !(systemUsesLightTheme ?? false),
            _ => true
        };
    }

    public static bool? ReadSystemUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            var raw = key?.GetValue(AppsUseLightThemeValue);
            if (raw is int intVal) return intVal != 0;
            if (raw is long longVal) return longVal != 0;
        }
        catch
        {
            // Default when registry cannot be read
        }

        return null;
    }

    public static void ApplyTheme(AppTheme theme)
    {
        _currentSetting = theme;
        bool targetDark = ResolveIsDark(theme, ReadSystemUsesLightTheme());
        ApplyResolvedTheme(targetDark);
    }

    private static void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_currentSetting != AppTheme.System) return;
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        bool targetDark = ResolveIsDark(AppTheme.System, ReadSystemUsesLightTheme());
        if (targetDark == _isDark) return;

        var app = Application.Current;
        if (app is null) return;

        app.Dispatcher.InvokeAsync(() => ApplyResolvedTheme(targetDark));
    }

    private static void ApplyResolvedTheme(bool isDark)
    {
        _isDark = isDark;

        var app = Application.Current;
        if (app is not null)
        {
            var merged = app.Resources.MergedDictionaries;
            var targetUri = isDark ? DarkThemeUri : LightThemeUri;
            var newDict = new ResourceDictionary { Source = targetUri };

            int existingIndex = -1;
            for (int i = 0; i < merged.Count; i++)
            {
                var src = merged[i].Source?.OriginalString;
                if (src is not null &&
                    (src.EndsWith("Theme.Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                     src.EndsWith("Theme.Light.xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    existingIndex = i;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                merged[existingIndex] = newDict;
            }
            else
            {
                merged.Insert(0, newDict);
            }

            foreach (Window win in app.Windows)
            {
                Win32Native.EnableDarkTitleBar(win, isDark);
            }
        }

        ThemeChanged?.Invoke(isDark);
    }
}
