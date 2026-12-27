using System.IO;
using System.Windows;
using SnipSlate.Models;
using SnipSlate.Services;
using MessageBox = System.Windows.MessageBox;

namespace SnipSlate.Views;

public partial class SettingsWindow : Window
{
    private static readonly string[] AvailableKeys =
    {
        "A","B","C","D","E","F","G","H","I","J","K","L","M","N","O","P","Q","R","S","T","U","V","W","X","Y","Z",
        "F1","F2","F3","F4","F5","F6","F7","F8","F9","F10","F11","F12","PrintScreen","Snapshot","Space"
    };

    private readonly SettingsService _settingsService;
    private readonly AppTheme _initialTheme;
    private bool _loading;

    public SettingsWindow(SettingsService settingsService)
    {
        InitializeComponent();
        SnipSlate.Native.Win32Native.EnableDarkTitleBar(this);
        _settingsService = settingsService;
        _initialTheme = _settingsService.Current.Theme;

        ThemeCombo.ItemsSource = Enum.GetValues<AppTheme>();
        PhotoKeyCombo.ItemsSource = AvailableKeys;
        VideoKeyCombo.ItemsSource = AvailableKeys;
        FullScreenKeyCombo.ItemsSource = AvailableKeys;

        LoadFromSettings();
        Closed += (_, _) =>
        {
            if (DialogResult != true)
            {
                ThemeService.ApplyTheme(_initialTheme);
            }
        };
    }

    private void LoadFromSettings()
    {
        _loading = true;
        var s = _settingsService.Current;
        ThemeCombo.SelectedItem = s.Theme;
        PhotoCtrlCheck.IsChecked = s.PhotoHotkey.Ctrl;
        PhotoShiftCheck.IsChecked = s.PhotoHotkey.Shift;
        PhotoAltCheck.IsChecked = s.PhotoHotkey.Alt;
        PhotoKeyCombo.SelectedItem = AvailableKeys.FirstOrDefault(k => k.Equals(s.PhotoHotkey.Key, StringComparison.OrdinalIgnoreCase)) ?? "Q";

        VideoCtrlCheck.IsChecked = s.VideoHotkey.Ctrl;
        VideoShiftCheck.IsChecked = s.VideoHotkey.Shift;
        VideoAltCheck.IsChecked = s.VideoHotkey.Alt;
        VideoKeyCombo.SelectedItem = AvailableKeys.FirstOrDefault(k => k.Equals(s.VideoHotkey.Key, StringComparison.OrdinalIgnoreCase)) ?? "Q";

        FullScreenKeyCombo.SelectedItem = AvailableKeys.FirstOrDefault(k => k.Equals(s.FullScreenCaptureKey, StringComparison.OrdinalIgnoreCase)) ?? "Q";
        EnableScrollCaptureCheck.IsChecked = s.EnableScrollCapture;
        RunAtStartupCheck.IsChecked = StartupRegistrationService.IsPackagedExe()
            ? StartupRegistrationService.IsEnabledInWindowsStartup()
            : s.RunAtStartup;

        ScreenshotsDirBox.Text = s.ScreenshotsDirectory;
        CarouselLimitBox.Text = s.CarouselLimit.ToString();
        FpsBox.Text = s.VideoFps.ToString();
        CrfBox.Text = s.VideoCrf.ToString();
        FfmpegPathBox.Text = s.CustomFfmpegPath;

        var resolved = FfmpegLocatorService.ResolveFfmpegPath(s.CustomFfmpegPath);
        FfmpegStatusText.Text = resolved is not null
            ? $"Detected FFmpeg: {resolved}"
            : "FFmpeg not detected yet (click Auto-Get or Browse for video recording).";
        _loading = false;
    }

    private void ThemeCombo_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading) return;
        if (ThemeCombo.SelectedItem is AppTheme theme)
        {
            ThemeService.ApplyTheme(theme);
        }
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            SelectedPath = Directory.Exists(ScreenshotsDirBox.Text)
                ? ScreenshotsDirBox.Text
                : AppSettings.GetDefaultScreenshotsDirectory(),
            Description = "Select SnipSlate screenshots folder"
        };

        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            ScreenshotsDirBox.Text = dlg.SelectedPath;
        }
    }

    private void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ffmpeg.exe|ffmpeg.exe|Executable (*.exe)|*.exe",
            Title = "Locate ffmpeg.exe"
        };
        if (dlg.ShowDialog() == true)
        {
            FfmpegPathBox.Text = dlg.FileName;
            FfmpegStatusText.Text = $"Selected: {dlg.FileName}";
        }
    }

    private async void DownloadFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        DownloadFfmpegBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => FfmpegStatusText.Text = msg);
            var path = await FfmpegLocatorService.DownloadFfmpegAsync(progress);
            FfmpegPathBox.Text = path;
            FfmpegStatusText.Text = $"Ready: {path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"FFmpeg download failed:\n{ex.Message}", "SnipSlate", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            DownloadFfmpegBtn.IsEnabled = true;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var s = _settingsService.Current;

        s.PhotoHotkey = new HotkeyBinding
        {
            Ctrl = PhotoCtrlCheck.IsChecked == true,
            Shift = PhotoShiftCheck.IsChecked == true,
            Alt = PhotoAltCheck.IsChecked == true,
            Key = PhotoKeyCombo.SelectedItem?.ToString() ?? "Q"
        };

        s.VideoHotkey = new HotkeyBinding
        {
            Ctrl = VideoCtrlCheck.IsChecked == true,
            Shift = VideoShiftCheck.IsChecked == true,
            Alt = VideoAltCheck.IsChecked == true,
            Key = VideoKeyCombo.SelectedItem?.ToString() ?? "Q"
        };

        s.FullScreenCaptureKey = FullScreenKeyCombo.SelectedItem?.ToString() ?? "Q";
        s.EnableScrollCapture = EnableScrollCaptureCheck.IsChecked == true;

        bool wantStartup = RunAtStartupCheck.IsChecked == true;
        s.RunAtStartup = wantStartup;
        s.StartupConfigured = true;
        StartupRegistrationService.SetStartupEnabled(wantStartup);

        if (!string.IsNullOrWhiteSpace(ScreenshotsDirBox.Text))
        {
            s.ScreenshotsDirectory = ScreenshotsDirBox.Text.Trim();
            Directory.CreateDirectory(s.ScreenshotsDirectory);
        }

        if (int.TryParse(CarouselLimitBox.Text, out int limit))
        {
            s.CarouselLimit = Math.Clamp(limit, 5, 100);
        }

        if (int.TryParse(FpsBox.Text, out int fps))
        {
            s.VideoFps = Math.Clamp(fps, 10, 60);
        }

        if (int.TryParse(CrfBox.Text, out int crf))
        {
            s.VideoCrf = Math.Clamp(crf, 16, 32);
        }

        if (ThemeCombo.SelectedItem is AppTheme selectedTheme)
        {
            s.Theme = selectedTheme;
            ThemeService.ApplyTheme(selectedTheme);
        }

        s.CustomFfmpegPath = FfmpegPathBox.Text.Trim();

        _settingsService.Save();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        ThemeService.ApplyTheme(_initialTheme);
        DialogResult = false;
        Close();
    }
}
