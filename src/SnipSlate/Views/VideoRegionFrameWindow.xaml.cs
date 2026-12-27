using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SnipSlate.Native;
using Color = System.Windows.Media.Color;

namespace SnipSlate.Views;

public partial class VideoRegionFrameWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private static readonly SolidColorBrush RecordingBrush = new(Color.FromRgb(0xFF, 0x6B, 0x5E));
    private static readonly SolidColorBrush PausedBrush = new(Color.FromRgb(0xA9, 0xB5, 0xC8));

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private readonly Rectangle _pixelRegion;

    public VideoRegionFrameWindow(Rectangle pixelRegion)
    {
        InitializeComponent();
        _pixelRegion = pixelRegion;
        SetRecordingVisual(isRecording: true);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);

        var source = PresentationSource.FromVisual(this);
        double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        // Place 5 px outer frame (corners + 1 px inner hairline) completely outside the recorded pixels
        Left = (_pixelRegion.Left / scaleX) - 5;
        Top = (_pixelRegion.Top / scaleY) - 5;
        Width = (_pixelRegion.Width / scaleX) + 10;
        Height = (_pixelRegion.Height / scaleY) + 10;
    }

    public void SetRecordingVisual(bool isRecording)
    {
        var brush = isRecording ? RecordingBrush : PausedBrush;
        FrameBorder.BorderBrush = brush;
        TopLeftCorner.BorderBrush = brush;
        BottomRightCorner.BorderBrush = brush;
    }
}
