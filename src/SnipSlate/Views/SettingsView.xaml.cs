using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SnipSlate.Models;
using SnipSlate.Services;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using UserControl = System.Windows.Controls.UserControl;

namespace SnipSlate.Views;

public enum ShortcutListenSlot
{
    None,
    Photo,
    Video,
    AllScreens
}

public partial class SettingsView : UserControl
{
    private SettingsService? _settings;
    private Action? _suspendHotkeys;
    private Func<HotkeyBinding, HotkeyBinding, (bool PhotoOk, bool VideoOk)>? _applyHotkeys;
    private Action? _onHotkeysChanged;
    private Action? _onLayoutChanged;
    private Action? _onStorageChanged;
    private Func<string?, string?> _resolveFfmpeg = FfmpegLocatorService.ResolveFfmpegPath;

    private ShortcutListenSlot _listeningSlot = ShortcutListenSlot.None;
    private bool _isLoading;

    internal ShortcutListenSlot ListeningSlotForTesting => _listeningSlot;
    internal bool IsPhotoCtrlQNoteVisibleForTesting => PhotoCtrlQNote.Visibility == Visibility.Visible;
    internal string PhotoErrorTextForTesting => PhotoShortcutError.Text;
    internal string VideoErrorTextForTesting => VideoShortcutError.Text;
    internal string QualityCrfNoteForTesting => QualityCrfNote.Text;
    internal bool AnyQualitySelectedForTesting =>
        QualitySmallerBtn.IsChecked == true || QualityBalancedBtn.IsChecked == true || QualitySharperBtn.IsChecked == true;
    internal bool AnyFpsSelectedForTesting =>
        Fps15Btn.IsChecked == true || Fps30Btn.IsChecked == true || Fps60Btn.IsChecked == true;
    internal string CustomFpsNoteForTesting => CustomFpsNote.Text;
    internal bool IsGetFfmpegVisibleForTesting => GetFfmpegBtn.Visibility == Visibility.Visible;

    public SettingsView()
    {
        InitializeComponent();
    }

    public void Configure(
        SettingsService settings,
        Action suspendHotkeys,
        Func<HotkeyBinding, HotkeyBinding, (bool PhotoOk, bool VideoOk)> applyHotkeys,
        Action onHotkeysChanged,
        Action onLayoutChanged,
        Action onStorageChanged,
        Func<string?, string?>? resolveFfmpeg = null)
    {
        _settings = settings;
        _suspendHotkeys = suspendHotkeys;
        _applyHotkeys = applyHotkeys;
        _onHotkeysChanged = onHotkeysChanged;
        _onLayoutChanged = onLayoutChanged;
        _onStorageChanged = onStorageChanged;
        _resolveFfmpeg = resolveFfmpeg ?? FfmpegLocatorService.ResolveFfmpegPath;
        ReloadFromSettings();
    }

    public void ReloadFromSettings()
    {
        if (_settings is null) return;
        CancelListening();
        _isLoading = true;
        try
        {
            var s = _settings.Current;

            ClearShortcutErrors();
            RefreshShortcutDisplay();

            AskAfterSelectSwitch.IsChecked = s.EnableScrollCapture;
            SaveFolderNote.Text = FormatFolderDisplay(s.ScreenshotsDirectory);
            SaveFolderNote.ToolTip = s.ScreenshotsDirectory;
            CarouselLimitBox.Text = s.CarouselLimit.ToString();

            RefreshQualityUi();
            RefreshFpsUi();
            RefreshFfmpegStatus();

            ToolsLeftBtn.IsChecked = !s.ToolbarOnTop;
            ToolsTopBtn.IsChecked = s.ToolbarOnTop;

            CapturesRightBtn.IsChecked = s.CarouselOnSide;
            CapturesBottomBtn.IsChecked = !s.CarouselOnSide;

            ThemeSystemBtn.IsChecked = s.Theme == AppTheme.System;
            ThemeDarkBtn.IsChecked = s.Theme == AppTheme.Dark;
            ThemeLightBtn.IsChecked = s.Theme == AppTheme.Light;

            bool startupEnabled = StartupRegistrationService.IsPackagedExe()
                ? StartupRegistrationService.IsEnabledInWindowsStartup()
                : s.RunAtStartup;
            StartupSwitch.IsChecked = startupEnabled;
        }
        finally
        {
            _isLoading = false;
        }
    }

    public void CancelListening()
    {
        if (_listeningSlot == ShortcutListenSlot.None) return;

        var prevSlot = _listeningSlot;
        _listeningSlot = ShortcutListenSlot.None;
        RefreshShortcutDisplay();

        if (prevSlot is ShortcutListenSlot.Photo or ShortcutListenSlot.Video && _settings is not null)
        {
            _applyHotkeys?.Invoke(_settings.Current.PhotoHotkey, _settings.Current.VideoHotkey);
        }
    }

    internal void StartListeningForTesting(ShortcutListenSlot slot) => StartListening(slot);

    internal bool HandleCapturedKeyForTesting(Key key, Key systemKey, ModifierKeys modifiers, bool isKeyUp = false)
        => ProcessCapturedKey(key, systemKey, modifiers, isKeyUp);

    private void StartListening(ShortcutListenSlot slot)
    {
        if (_listeningSlot == slot)
        {
            CancelListening();
            return;
        }

        if (_listeningSlot != ShortcutListenSlot.None)
        {
            CancelListening();
        }

        ClearShortcutErrors();
        _listeningSlot = slot;

        if (slot is ShortcutListenSlot.Photo or ShortcutListenSlot.Video)
        {
            _suspendHotkeys?.Invoke();
        }

        RefreshShortcutDisplay();

        var targetBtn = slot switch
        {
            ShortcutListenSlot.Photo => ChangePhotoShortcutBtn,
            ShortcutListenSlot.Video => ChangeVideoShortcutBtn,
            ShortcutListenSlot.AllScreens => ChangeAllScreensShortcutBtn,
            _ => null
        };
        targetBtn?.Focus();
    }

    private void RefreshShortcutDisplay()
    {
        if (_settings is null) return;
        var s = _settings.Current;

        var outlinedStyle = (Style)FindResource("OutlinedButtonStyle");
        var activeStyle = (Style)FindResource("ActiveSurfaceButtonStyle");

        PhotoKeycaps.ItemsSource = HotkeyKeyMapper.FormatKeycaps(s.PhotoHotkey);
        PhotoKeycaps.Visibility = _listeningSlot == ShortcutListenSlot.Photo ? Visibility.Collapsed : Visibility.Visible;
        ChangePhotoShortcutBtn.Content = _listeningSlot == ShortcutListenSlot.Photo ? "Press the new keys" : "Change";
        ChangePhotoShortcutBtn.Style = _listeningSlot == ShortcutListenSlot.Photo ? activeStyle : outlinedStyle;
        PhotoCtrlQNote.Visibility = HotkeyKeyMapper.IsDefaultCtrlQ(s.PhotoHotkey) ? Visibility.Visible : Visibility.Collapsed;

        VideoKeycaps.ItemsSource = HotkeyKeyMapper.FormatKeycaps(s.VideoHotkey);
        VideoKeycaps.Visibility = _listeningSlot == ShortcutListenSlot.Video ? Visibility.Collapsed : Visibility.Visible;
        ChangeVideoShortcutBtn.Content = _listeningSlot == ShortcutListenSlot.Video ? "Press the new keys" : "Change";
        ChangeVideoShortcutBtn.Style = _listeningSlot == ShortcutListenSlot.Video ? activeStyle : outlinedStyle;

        AllScreensKeycaps.ItemsSource = new[] { HotkeyKeyMapper.FormatSingleKeyLabel(s.FullScreenCaptureKey) };
        AllScreensKeycaps.Visibility = _listeningSlot == ShortcutListenSlot.AllScreens ? Visibility.Collapsed : Visibility.Visible;
        ChangeAllScreensShortcutBtn.Content = _listeningSlot == ShortcutListenSlot.AllScreens ? "Press the new key" : "Change";
        ChangeAllScreensShortcutBtn.Style = _listeningSlot == ShortcutListenSlot.AllScreens ? activeStyle : outlinedStyle;
    }

    private void ClearShortcutErrors()
    {
        PhotoShortcutError.Text = string.Empty;
        PhotoShortcutError.Visibility = Visibility.Collapsed;
        VideoShortcutError.Text = string.Empty;
        VideoShortcutError.Visibility = Visibility.Collapsed;
        AllScreensShortcutError.Text = string.Empty;
        AllScreensShortcutError.Visibility = Visibility.Collapsed;
    }

    private void ShowShortcutError(ShortcutListenSlot slot, string message)
    {
        var target = slot switch
        {
            ShortcutListenSlot.Photo => PhotoShortcutError,
            ShortcutListenSlot.Video => VideoShortcutError,
            ShortcutListenSlot.AllScreens => AllScreensShortcutError,
            _ => null
        };
        if (target is null) return;
        target.Text = message;
        target.Visibility = Visibility.Visible;
    }

    private void ChangePhotoShortcut_Click(object sender, RoutedEventArgs e) => StartListening(ShortcutListenSlot.Photo);
    private void ChangeVideoShortcut_Click(object sender, RoutedEventArgs e) => StartListening(ShortcutListenSlot.Video);
    private void ChangeAllScreensShortcut_Click(object sender, RoutedEventArgs e) => StartListening(ShortcutListenSlot.AllScreens);

    private void ShortcutButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_listeningSlot != ShortcutListenSlot.None)
        {
            CancelListening();
        }
    }

    private void ShortcutButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_listeningSlot == ShortcutListenSlot.None) return;
        if (e.Key == Key.Tab)
        {
            CancelListening();
            return;
        }

        if (ProcessCapturedKey(e.Key, e.SystemKey, Keyboard.Modifiers, isKeyUp: false))
        {
            e.Handled = true;
        }
    }

    private void ShortcutButton_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_listeningSlot == ShortcutListenSlot.None) return;

        // WPF only delivers Print Screen (Key.Snapshot / Key.PrintScreen) on KeyUp
        Key resolved = e.Key == Key.System ? e.SystemKey : e.Key;
        if (resolved is Key.Snapshot or Key.PrintScreen)
        {
            if (ProcessCapturedKey(e.Key, e.SystemKey, Keyboard.Modifiers, isKeyUp: true))
            {
                e.Handled = true;
            }
        }
    }

    private bool ProcessCapturedKey(Key key, Key systemKey, ModifierKeys modifiers, bool isKeyUp)
    {
        if (_listeningSlot == ShortcutListenSlot.None || _settings is null) return false;

        Key resolved = key == Key.System ? systemKey : key;
        if (resolved == Key.Escape)
        {
            CancelListening();
            return true;
        }

        if (HotkeyKeyMapper.IsModifierKey(resolved))
        {
            return true;
        }

        var slot = _listeningSlot;
        ClearShortcutErrors();

        if (slot == ShortcutListenSlot.AllScreens)
        {
            if (!HotkeyKeyMapper.TryMapOverlaySingleKey(key, systemKey, out string singleKey))
            {
                ShowShortcutError(slot, "Choose a single key such as Q or F9.");
                return true;
            }

            _settings.Current.FullScreenCaptureKey = singleKey;
            _settings.Save();
            _listeningSlot = ShortcutListenSlot.None;
            RefreshShortcutDisplay();
            _onHotkeysChanged?.Invoke();
            return true;
        }

        if (!HotkeyKeyMapper.TryBuildGlobalBinding(key, systemKey, modifiers, out var candidate, out var validationError) || candidate is null)
        {
            if (!string.IsNullOrWhiteSpace(validationError))
            {
                ShowShortcutError(slot, validationError);
            }
            return true;
        }

        var s = _settings.Current;
        var other = slot == ShortcutListenSlot.Photo ? s.VideoHotkey : s.PhotoHotkey;
        if (HotkeyKeyMapper.AreSameBinding(candidate, other))
        {
            string otherName = slot == ShortcutListenSlot.Photo ? "Record a video" : "Take a photo";
            ShowShortcutError(slot, $"Already used for {otherName}.");
            // Keep old shortcuts active and stop listening
            _listeningSlot = ShortcutListenSlot.None;
            RefreshShortcutDisplay();
            _applyHotkeys?.Invoke(s.PhotoHotkey, s.VideoHotkey);
            return true;
        }

        var oldPhoto = s.PhotoHotkey;
        var oldVideo = s.VideoHotkey;
        var newPhoto = slot == ShortcutListenSlot.Photo ? candidate : oldPhoto;
        var newVideo = slot == ShortcutListenSlot.Video ? candidate : oldVideo;

        bool accepted = true;
        if (_applyHotkeys is not null)
        {
            var (photoOk, videoOk) = _applyHotkeys(newPhoto, newVideo);
            accepted = slot == ShortcutListenSlot.Photo ? photoOk : videoOk;
            if (!accepted)
            {
                // Windows refused the new binding: restore the old ones and report inline (no pop-up)
                _applyHotkeys(oldPhoto, oldVideo);
            }
        }

        _listeningSlot = ShortcutListenSlot.None;

        if (!accepted)
        {
            ShowShortcutError(slot, "Windows refused that shortcut. Another program may be using it.");
            RefreshShortcutDisplay();
            return true;
        }

        if (slot == ShortcutListenSlot.Photo) s.PhotoHotkey = candidate;
        else s.VideoHotkey = candidate;

        _settings.Save();
        RefreshShortcutDisplay();
        _onHotkeysChanged?.Invoke();
        return true;
    }

    private void AskAfterSelectSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _settings is null) return;
        _settings.Current.EnableScrollCapture = AskAfterSelectSwitch.IsChecked == true;
        _settings.Save();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Choose where SnipSlate saves captures",
            SelectedPath = _settings.Current.ScreenshotsDirectory,
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _settings.Current.ScreenshotsDirectory = dialog.SelectedPath;
            _settings.Save();
            SaveFolderNote.Text = FormatFolderDisplay(dialog.SelectedPath);
            SaveFolderNote.ToolTip = dialog.SelectedPath;
            _onStorageChanged?.Invoke();
        }
    }

    private void CarouselLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading || _settings is null) return;
        if (int.TryParse(CarouselLimitBox.Text.Trim(), out int val) && val >= 5 && val <= 100)
        {
            if (_settings.Current.CarouselLimit != val)
            {
                _settings.Current.CarouselLimit = val;
                _settings.Save();
                _onStorageChanged?.Invoke();
            }
        }
    }

    private void CarouselLimitBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _settings is null) return;
        int parsed = int.TryParse(CarouselLimitBox.Text.Trim(), out int val)
            ? Math.Clamp(val, 5, 100)
            : _settings.Current.CarouselLimit;
        _settings.Current.CarouselLimit = parsed;
        _settings.Save();
        _isLoading = true;
        CarouselLimitBox.Text = parsed.ToString();
        _isLoading = false;
        _onStorageChanged?.Invoke();
    }

    private void RefreshQualityUi()
    {
        if (_settings is null) return;
        int crf = _settings.Current.VideoCrf;
        QualityCrfNote.Text = $"CRF {crf}";
        QualitySmallerBtn.IsChecked = crf == 28;
        QualityBalancedBtn.IsChecked = crf == 23;
        QualitySharperBtn.IsChecked = crf == 18;
    }

    private void SetQualityCrf(int crf)
    {
        if (_settings is null) return;
        _settings.Current.VideoCrf = crf;
        _settings.Save();
        RefreshQualityUi();
    }

    private void QualitySmaller_Click(object sender, RoutedEventArgs e) => SetQualityCrf(28);
    private void QualityBalanced_Click(object sender, RoutedEventArgs e) => SetQualityCrf(23);
    private void QualitySharper_Click(object sender, RoutedEventArgs e) => SetQualityCrf(18);

    private void RefreshFpsUi()
    {
        if (_settings is null) return;
        int fps = _settings.Current.VideoFps;
        Fps15Btn.IsChecked = fps == 15;
        Fps30Btn.IsChecked = fps == 30;
        Fps60Btn.IsChecked = fps == 60;

        bool isPreset = fps is 15 or 30 or 60;
        CustomFpsNote.Text = isPreset ? string.Empty : $"Currently {fps} frames a second";
        CustomFpsNote.Visibility = isPreset ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetVideoFps(int fps)
    {
        if (_settings is null) return;
        _settings.Current.VideoFps = fps;
        _settings.Save();
        RefreshFpsUi();
    }

    private void Fps15_Click(object sender, RoutedEventArgs e) => SetVideoFps(15);
    private void Fps30_Click(object sender, RoutedEventArgs e) => SetVideoFps(30);
    private void Fps60_Click(object sender, RoutedEventArgs e) => SetVideoFps(60);

    private void RefreshFfmpegStatus()
    {
        if (_settings is null) return;
        var resolved = _resolveFfmpeg(_settings.Current.CustomFfmpegPath);
        if (resolved is not null)
        {
            FfmpegStatusNote.Text = "Found and ready. SnipSlate uses it to save MP4 files.";
            FfmpegStatusNote.ToolTip = resolved;
            GetFfmpegBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            FfmpegStatusNote.Text = "Not found. SnipSlate needs it to save MP4 files.";
            FfmpegStatusNote.ToolTip = null;
            GetFfmpegBtn.Visibility = Visibility.Visible;
        }
    }

    private async void GetFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        GetFfmpegBtn.IsEnabled = false;
        ChooseFfmpegBtn.IsEnabled = false;
        try
        {
            var progress = new Progress<string>(msg => FfmpegStatusNote.Text = msg);
            var downloaded = await FfmpegLocatorService.DownloadFfmpegAsync(progress);
            if (_settings is not null)
            {
                _settings.Current.CustomFfmpegPath = downloaded;
                _settings.Save();
            }
            RefreshFfmpegStatus();
        }
        catch (Exception ex)
        {
            FfmpegStatusNote.Text = $"Could not download FFmpeg: {ex.Message}";
        }
        finally
        {
            GetFfmpegBtn.IsEnabled = true;
            ChooseFfmpegBtn.IsEnabled = true;
        }
    }

    private void ChooseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        if (_settings is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Choose ffmpeg.exe",
            Filter = "FFmpeg executable (ffmpeg.exe)|ffmpeg.exe|Executables (*.exe)|*.exe|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
        {
            _settings.Current.CustomFfmpegPath = dlg.FileName;
            _settings.Save();
            RefreshFfmpegStatus();
        }
    }

    private void ToolsLeft_Click(object sender, RoutedEventArgs e) => SetToolbarOnTop(false);
    private void ToolsTop_Click(object sender, RoutedEventArgs e) => SetToolbarOnTop(true);

    private void SetToolbarOnTop(bool onTop)
    {
        if (_settings is null) return;
        _settings.Current.ToolbarOnTop = onTop;
        _settings.Save();
        ToolsLeftBtn.IsChecked = !onTop;
        ToolsTopBtn.IsChecked = onTop;
        _onLayoutChanged?.Invoke();
    }

    private void CapturesRight_Click(object sender, RoutedEventArgs e) => SetCarouselOnSide(true);
    private void CapturesBottom_Click(object sender, RoutedEventArgs e) => SetCarouselOnSide(false);

    private void SetCarouselOnSide(bool onSide)
    {
        if (_settings is null) return;
        _settings.Current.CarouselOnSide = onSide;
        _settings.Save();
        CapturesRightBtn.IsChecked = onSide;
        CapturesBottomBtn.IsChecked = !onSide;
        _onLayoutChanged?.Invoke();
    }

    private void ThemeSystem_Click(object sender, RoutedEventArgs e) => SetTheme(AppTheme.System);
    private void ThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme(AppTheme.Dark);
    private void ThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme(AppTheme.Light);

    private void SetTheme(AppTheme mode)
    {
        if (_settings is null) return;
        _settings.Current.Theme = mode;
        _settings.Save();
        ThemeSystemBtn.IsChecked = mode == AppTheme.System;
        ThemeDarkBtn.IsChecked = mode == AppTheme.Dark;
        ThemeLightBtn.IsChecked = mode == AppTheme.Light;
        ThemeService.ApplyTheme(mode);
    }

    private void StartupSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _settings is null) return;
        bool enabled = StartupSwitch.IsChecked == true;
        _settings.Current.RunAtStartup = enabled;
        _settings.Current.StartupConfigured = true;
        _settings.Save();
        if (StartupRegistrationService.IsPackagedExe())
        {
            StartupRegistrationService.SetStartupEnabled(enabled);
        }
    }

    internal static string FormatFolderDisplay(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return string.Empty;
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
            {
                string prefix = profile.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return fullPath.Substring(prefix.Length);
                }
            }
        }
        catch { }
        return fullPath;
    }
}
