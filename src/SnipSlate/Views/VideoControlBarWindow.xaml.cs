using System.Drawing;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnipSlate.Native;
using SnipSlate.Services;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;

namespace SnipSlate.Views;

public partial class VideoControlBarWindow : Window
{
    private static readonly SolidColorBrush RecordingDotBrush = new(Color.FromRgb(0xFF, 0x6B, 0x5E));
    private static readonly SolidColorBrush PausedDotBrush = new(Color.FromRgb(0xA9, 0xB5, 0xC8));

    private readonly Rectangle _pixelRegion;
    private readonly VideoRecorderService _recorder;
    private readonly CaptureStorageService _storage;
    private readonly VideoRegionFrameWindow _frameWindow;
    private readonly DispatcherTimer _uiTimer;
    private readonly bool _autoStart;
    private bool _isBusy;

    public string? SavedVideoPath { get; private set; }

    public VideoControlBarWindow(
        Rectangle pixelRegion,
        string ffmpegPath,
        CaptureStorageService storage,
        int fps,
        int crf)
        : this(pixelRegion, ffmpegPath, storage, fps, crf, autoStart: true)
    {
    }

    internal VideoControlBarWindow(
        Rectangle pixelRegion,
        string ffmpegPath,
        CaptureStorageService storage,
        int fps,
        int crf,
        bool autoStart)
    {
        InitializeComponent();

        _pixelRegion = pixelRegion;
        _storage = storage;
        _autoStart = autoStart;
        _recorder = new VideoRecorderService(ffmpegPath, pixelRegion, fps, crf);
        _frameWindow = new VideoRegionFrameWindow(pixelRegion);

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _uiTimer.Tick += (_, _) => TimerText.Text = FormatElapsed(_recorder.RecordedDuration);

        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed.TotalHours >= 1)
        {
            return $"{(int)elapsed.TotalHours}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        }
        return $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:D2}";
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);

        _frameWindow.Show();

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double barW = DesiredSize.Width > 0 ? DesiredSize.Width : ActualWidth;
        double barH = DesiredSize.Height > 0 ? DesiredSize.Height : ActualHeight;

        double regLeft = _pixelRegion.Left / scaleX;
        double regRight = _pixelRegion.Right / scaleX;
        double regTop = _pixelRegion.Top / scaleY;
        double regBottom = _pixelRegion.Bottom / scaleY;

        double minX = SystemParameters.VirtualScreenLeft + 12;
        double maxX = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - barW - 12;
        double minY = SystemParameters.VirtualScreenTop + 12;
        double maxY = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - barH - 12;

        double centerX = (regLeft + regRight) / 2.0;
        Left = Math.Clamp(centerX - (barW / 2.0), minX, Math.Max(minX, maxX));

        double candidateTop = regBottom + 16;
        if (candidateTop > maxY)
        {
            candidateTop = regTop - barH - 16;
        }
        if (candidateTop < minY)
        {
            candidateTop = maxY;
        }
        Top = Math.Clamp(candidateTop, minY, Math.Max(minY, maxY));

        if (_autoStart)
        {
            Win32Native.DwmFlush();
            StartRecordingImmediately();
        }
        else
        {
            UpdateButtonsForState();
        }
    }

    private void StartRecordingImmediately()
    {
        try
        {
            _recorder.Start();
            TimerText.Text = "0:00";
            _uiTimer.Start();
            UpdateButtonsForState();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not start recording:\n{ex.Message}", "SnipSlate", MessageBoxButton.OK, MessageBoxImage.Error);
            TryFinishDialog(false);
        }
    }

    private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase)
        {
            DragMove();
        }
    }

    private void UpdateButtonsForState()
    {
        var state = _recorder.State;
        bool isRecording = state == RecordingState.Recording;
        bool isPaused = state == RecordingState.Paused;

        PauseResumeBtn.Content = isPaused ? "Resume" : "Pause";
        AutomationProperties.SetName(PauseResumeBtn, isPaused ? "Resume recording" : "Pause recording");
        PauseResumeBtn.IsEnabled = !_isBusy && (isRecording || isPaused);
        RestartBtn.IsEnabled = !_isBusy;
        DiscardBtn.IsEnabled = !_isBusy;
        StopAndSaveBtn.IsEnabled = !_isBusy && (isRecording || isPaused);

        RecDot.Fill = isRecording ? RecordingDotBrush : PausedDotBrush;
        _frameWindow.SetRecordingVisual(isRecording);
    }

    private void PauseResumeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        if (_recorder.State == RecordingState.Recording)
        {
            _recorder.Pause();
        }
        else if (_recorder.State == RecordingState.Paused)
        {
            _recorder.Resume();
        }
        UpdateButtonsForState();
    }

    private async void RestartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        UpdateButtonsForState();
        try
        {
            _uiTimer.Stop();
            await _recorder.RestartAsync();
            TimerText.Text = "0:00";
            _uiTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not restart recording:\n{ex.Message}", "SnipSlate", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateButtonsForState();
        }
    }

    private async void StopAndSaveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        UpdateButtonsForState();
        try
        {
            _uiTimer.Stop();
            var dest = _storage.GenerateCaptureFilePath(MediaKind.Video);
            SavedVideoPath = await _recorder.SaveToAsync(dest);
            TryFinishDialog(true);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to save video:\n{ex.Message}", "SnipSlate", MessageBoxButton.OK, MessageBoxImage.Error);
            _isBusy = false;
            UpdateButtonsForState();
        }
    }

    private async void DiscardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        _isBusy = true;
        UpdateButtonsForState();
        try
        {
            _uiTimer.Stop();
            await _recorder.DiscardAsync();
            SavedVideoPath = null;
            TryFinishDialog(false);
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void TryFinishDialog(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // Non-modal close fallback
        }
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _uiTimer.Stop();
        _frameWindow.Close();
        _recorder.Dispose();
    }
}
