using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnipSlate.Native;

namespace SnipSlate.Views;

public readonly record struct ScrollCaptureUiLayout(
    double BarLeft,
    double BarTop,
    bool ShowPreview,
    double PreviewLeft,
    double PreviewTop);

public partial class ScrollCaptureStatusWindow : Window
{
    private readonly CancellationTokenSource _stopCts;
    private readonly CancellationTokenSource _discardCts;

    internal string StatusTextForTesting => StatusText.Text;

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

    public void UpdateHeightProgress(int totalHeightPx)
    {
        StatusText.Text = FormatHeightProgress(totalHeightPx);
    }

    internal static string FormatHeightProgress(int totalHeightPx)
    {
        return $"Scrolling, {Math.Max(0, totalHeightPx).ToString("N0", CultureInfo.InvariantCulture)} px so far";
    }

    /// <summary>
    /// Computes non-overlapping placements for the scroll status bar and optional live preview panel.
    /// Neither window is allowed to sit over <paramref name="selectionDip"/> (unless the selection fills the entire screen).
    /// If there is no room for the preview beside the selection, <see cref="ScrollCaptureUiLayout.ShowPreview"/> is false.
    /// </summary>
    internal static ScrollCaptureUiLayout ComputeUiLayout(
        Rect selectionDip,
        Rect screenBoundsDip,
        System.Windows.Size barSize,
        System.Windows.Size previewSize)
    {
        const double gap = 16.0;
        const double edge = 12.0;

        double minX = screenBoundsDip.Left + edge;
        double maxBarX = Math.Max(minX, screenBoundsDip.Right - barSize.Width - edge);
        double minY = screenBoundsDip.Top + edge;
        double maxBarY = Math.Max(minY, screenBoundsDip.Bottom - barSize.Height - edge);

        double centerX = selectionDip.Left + (selectionDip.Width / 2.0);
        double barLeft = Math.Clamp(centerX - (barSize.Width / 2.0), minX, maxBarX);
        double barTop;

        if (selectionDip.Bottom + gap + barSize.Height <= screenBoundsDip.Bottom - edge)
        {
            // Preferred: below the selection
            barTop = selectionDip.Bottom + gap;
        }
        else if (selectionDip.Top - gap - barSize.Height >= minY)
        {
            // Fallback 1: above the selection
            barTop = selectionDip.Top - gap - barSize.Height;
        }
        else if (selectionDip.Right + gap + barSize.Width <= screenBoundsDip.Right - edge)
        {
            // Fallback 2: to the right of the selection
            barLeft = selectionDip.Right + gap;
            barTop = Math.Clamp(selectionDip.Bottom - barSize.Height, minY, maxBarY);
        }
        else if (selectionDip.Left - gap - barSize.Width >= minX)
        {
            // Fallback 3: to the left of the selection
            barLeft = selectionDip.Left - gap - barSize.Width;
            barTop = Math.Clamp(selectionDip.Bottom - barSize.Height, minY, maxBarY);
        }
        else
        {
            // Full-screen selection: anchor at bottom center away from scroll target center
            barTop = maxBarY;
        }

        var barRect = new Rect(barLeft, barTop, barSize.Width, barSize.Height);

        // Try placing preview beside the selection (right preferred, then left); omit if no room
        bool showPreview = false;
        double previewLeft = 0;
        double previewTop = Math.Clamp(
            selectionDip.Top,
            minY,
            Math.Max(minY, screenBoundsDip.Bottom - previewSize.Height - edge));

        double rightCandidateX = selectionDip.Right + gap;
        if (rightCandidateX + previewSize.Width <= screenBoundsDip.Right - edge)
        {
            var cand = new Rect(rightCandidateX, previewTop, previewSize.Width, previewSize.Height);
            if (!cand.IntersectsWith(selectionDip) && !cand.IntersectsWith(barRect))
            {
                showPreview = true;
                previewLeft = rightCandidateX;
            }
        }

        if (!showPreview)
        {
            double leftCandidateX = selectionDip.Left - gap - previewSize.Width;
            if (leftCandidateX >= minX)
            {
                var cand = new Rect(leftCandidateX, previewTop, previewSize.Width, previewSize.Height);
                if (!cand.IntersectsWith(selectionDip) && !cand.IntersectsWith(barRect))
                {
                    showPreview = true;
                    previewLeft = leftCandidateX;
                }
            }
        }

        return new ScrollCaptureUiLayout(barLeft, barTop, showPreview, previewLeft, previewTop);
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
