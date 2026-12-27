using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnipSlate.Native;
using SnipSlate.Services;

namespace SnipSlate.Views;

public partial class ScrollCapturePreviewWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public ScrollCapturePreviewWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Native.SetWindowDisplayAffinity(hwnd, Win32Native.WDA_EXCLUDEFROMCAPTURE);

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
    }

    public void AppendSlice(ScrollPreviewSlice? slice)
    {
        if (slice is null || slice.Width <= 0 || slice.Height <= 0 || slice.Bgra32Pixels.Length < slice.Width * slice.Height * 4)
        {
            return;
        }

        var wb = new WriteableBitmap(slice.Width, slice.Height, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, slice.Width, slice.Height), slice.Bgra32Pixels, slice.Width * 4, 0);
        wb.Freeze();

        var img = new System.Windows.Controls.Image
        {
            Source = wb,
            Width = 190,
            Height = Math.Max(1.0, (190.0 * slice.Height) / slice.Width),
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

        SlicesPanel.Children.Add(img);
        PreviewScrollViewer.ScrollToEnd();
    }
}
