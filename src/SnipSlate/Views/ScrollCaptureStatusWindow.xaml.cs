using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnipSlate.Native;

namespace SnipSlate.Views;

public partial class ScrollCaptureStatusWindow : Window
{
    private readonly CancellationTokenSource _stopCts;
    private readonly CancellationTokenSource _discardCts;

    public ScrollCaptureStatusWindow(CancellationTokenSource stopCts, CancellationTokenSource discardCts)
    {
        InitializeComponent();
        _stopCts = stopCts;
        _discardCts = discardCts;
        Loaded += OnLoaded;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _stopCts.Cancel();
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);
    }

    public void UpdateFrameCount(int count)
    {
        StatusText.Text = $"Scroll capturing... (Frame {count})";
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _stopCts.Cancel();
    }

    private void DiscardButton_Click(object sender, RoutedEventArgs e)
    {
        _discardCts.Cancel();
    }
}
