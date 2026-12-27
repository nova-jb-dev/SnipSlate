using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnipSlate.Helpers;
using SnipSlate.Models;
using SnipSlate.Native;
using CaptureMode = SnipSlate.Models.CaptureMode;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace SnipSlate.Views;

public enum OverlayOutcome
{
    Cancelled,
    PhotoCaptured,
    ScrollCaptureRequested,
    VideoRegionSelected
}

public partial class CaptureOverlayWindow : Window
{
    private const int WM_CONTEXTMENU = 0x007B;

    private static readonly SolidColorBrush AimDimBrush = new(System.Windows.Media.Color.FromArgb(0x80, 0x0A, 0x0D, 0x14));
    private static readonly SolidColorBrush SelectedDimBrush = new(System.Windows.Media.Color.FromArgb(0xA8, 0x0A, 0x0D, 0x14));

    private HwndSource? _hwndSource;

    private readonly CaptureMode _mode;
    private readonly string _fullScreenKeyName;
    private readonly bool _enableScrollCapture;
    private readonly Rectangle _virtualPixelBounds;
    private readonly Bitmap _frozenDesktopBitmap;
    private readonly List<WindowRectInfo> _visibleWindows;

    private bool _isDragging;
    private bool _isRightClicking;
    private bool _hasSelection;
    private Point _dragStartDip;
    private Rect _selectionDip;

    public OverlayOutcome Outcome { get; private set; } = OverlayOutcome.Cancelled;
    public Rectangle SelectedPixelRegion { get; private set; }
    public Bitmap? CapturedPhotoBitmap { get; private set; }

    internal string HintTextForTesting => HintText.Text;
    internal bool IsCapturePrimaryForTesting => ReferenceEquals(CaptureBtn.Style, FindResource("OverlayPrimaryButtonStyle"));
    internal bool IsRecordPrimaryForTesting => ReferenceEquals(RecordVideoBtn.Style, FindResource("OverlayPrimaryButtonStyle"));
    internal bool IsActionBarVisibleForTesting => SelectionActionBar.Visibility == Visibility.Visible;

    public CaptureOverlayWindow(CaptureMode mode, string fullScreenKeyName, bool enableScrollCapture = true)
        : this(
            mode,
            fullScreenKeyName,
            enableScrollCapture,
            Win32Native.GetVirtualScreenBounds(),
            Win32Native.EnumerateVisibleWindows(),
            frozenDesktopBitmap: null)
    {
    }

    internal CaptureOverlayWindow(
        CaptureMode mode,
        string fullScreenKeyName,
        bool enableScrollCapture,
        Rectangle virtualPixelBounds,
        List<WindowRectInfo> visibleWindows,
        Bitmap? frozenDesktopBitmap)
    {
        InitializeComponent();

        _mode = mode;
        _fullScreenKeyName = string.IsNullOrWhiteSpace(fullScreenKeyName) ? "Q" : fullScreenKeyName.ToUpperInvariant();
        _enableScrollCapture = enableScrollCapture;
        _virtualPixelBounds = virtualPixelBounds;
        _visibleWindows = visibleWindows;
        _frozenDesktopBitmap = frozenDesktopBitmap ?? Win32Native.CaptureScreenRegion(_virtualPixelBounds);

        FrozenScreenImage.Source = ImageHelpers.ToBitmapSource(_frozenDesktopBitmap);
        HintText.Text = $"Drag over what you want. Right-click a window to pick all of it, or press {_fullScreenKeyName} for every screen.";

        ConfigurePrimaryActionForMode();

        SourceInitialized += (_, _) =>
        {
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _hwndSource?.AddHook(WndProc);
        };
        Loaded += OnLoaded;
        KeyDown += OnKeyDown;
        ContextMenuOpening += (_, e) => e.Handled = true;
        Closed += (_, _) =>
        {
            if (_hwndSource is not null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
            _frozenDesktopBitmap.Dispose();
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CONTEXTMENU)
        {
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ConfigurePrimaryActionForMode()
    {
        var primaryStyle = (Style)FindResource("OverlayPrimaryButtonStyle");
        var ghostStyle = (Style)FindResource("OverlayGhostButtonStyle");

        if (_mode == CaptureMode.Video)
        {
            CaptureBtn.Style = ghostStyle;
            CaptureEnterBadge.Visibility = Visibility.Collapsed;

            RecordVideoBtn.Style = primaryStyle;
            RecordEnterBadge.Visibility = Visibility.Visible;
        }
        else
        {
            CaptureBtn.Style = primaryStyle;
            CaptureEnterBadge.Visibility = Visibility.Visible;

            RecordVideoBtn.Style = ghostStyle;
            RecordEnterBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var source = PresentationSource.FromVisual(this);
        double dpiScaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double dpiScaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        Left = _virtualPixelBounds.Left / dpiScaleX;
        Top = _virtualPixelBounds.Top / dpiScaleY;
        Width = _virtualPixelBounds.Width / dpiScaleX;
        Height = _virtualPixelBounds.Height / dpiScaleY;

        UpdateMaskAndVisuals(Rect.Empty);

        // Center hint banner on primary screen horizontal center
        double primaryCenterDip = (SystemParameters.PrimaryScreenWidth / 2.0) - Left;
        HintBanner.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(HintBanner, Math.Max(20, primaryCenterDip - HintBanner.DesiredSize.Width / 2.0));

        Activate();
        Focus();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        HandleKeyForTesting(e.Key);
    }

    internal void HandleKeyForTesting(Key key)
    {
        if (key == Key.Escape)
        {
            Outcome = OverlayOutcome.Cancelled;
            TryFinishDialog(false);
            return;
        }

        if (key == Key.Enter && _hasSelection)
        {
            ConfirmDefaultAction();
            return;
        }

        if (Enum.TryParse<Key>(_fullScreenKeyName, true, out var fullKey) && key == fullKey)
        {
            SelectFullVirtualScreen();
        }
    }

    internal void SetSelectionForTesting(Rect dipRect)
    {
        _hasSelection = true;
        _selectionDip = dipRect;
        SelectedPixelRegion = DipRectToPixelRect(dipRect);
        UpdateMaskAndVisuals(dipRect);
        if (_mode == CaptureMode.Photo && !_enableScrollCapture)
        {
            CaptureSelectedPhoto();
            return;
        }
        ShowSelectionActionBar();
    }

    internal void ClickRecordVideoForTesting() => RecordVideoBtn_Click(this, new RoutedEventArgs());
    internal void ClickCaptureForTesting() => CaptureBtn_Click(this, new RoutedEventArgs());
    internal void ClickScrollForTesting() => ScrollCaptureBtn_Click(this, new RoutedEventArgs());

    private void SelectFullVirtualScreen()
    {
        _hasSelection = true;
        double cw = OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width;
        double ch = OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height;
        _selectionDip = new Rect(0, 0, cw, ch);
        SelectedPixelRegion = _virtualPixelBounds;

        if (_mode == CaptureMode.Photo && !_enableScrollCapture)
        {
            CapturedPhotoBitmap = (Bitmap)_frozenDesktopBitmap.Clone();
            Outcome = OverlayOutcome.PhotoCaptured;
            TryFinishDialog(true);
            return;
        }

        UpdateMaskAndVisuals(_selectionDip);
        ShowSelectionActionBar();
    }

    private void OverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _hasSelection = false;
        SelectionActionBar.Visibility = Visibility.Collapsed;
        HoverWindowRect.Visibility = Visibility.Collapsed;

        _isDragging = true;
        _dragStartDip = e.GetPosition(OverlayCanvas);
        _selectionDip = new Rect(_dragStartDip, new System.Windows.Size(0, 0));
        OverlayCanvas.CaptureMouse();
        UpdateMaskAndVisuals(_selectionDip);
    }

    private void OverlayCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        var current = e.GetPosition(OverlayCanvas);

        if (_isDragging)
        {
            double x = Math.Min(_dragStartDip.X, current.X);
            double y = Math.Min(_dragStartDip.Y, current.Y);
            double w = Math.Abs(current.X - _dragStartDip.X);
            double h = Math.Abs(current.Y - _dragStartDip.Y);
            _selectionDip = new Rect(x, y, w, h);
            UpdateMaskAndVisuals(_selectionDip);
            return;
        }

        if (!_hasSelection)
        {
            UpdateWindowHoverPreview(current);
        }
    }

    private void OverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        OverlayCanvas.ReleaseMouseCapture();

        if (_selectionDip.Width < 12 || _selectionDip.Height < 12)
        {
            _selectionDip = Rect.Empty;
            _hasSelection = false;
            UpdateMaskAndVisuals(Rect.Empty);
            return;
        }

        _hasSelection = true;
        SelectedPixelRegion = DipRectToPixelRect(_selectionDip);
        if (_mode == CaptureMode.Photo && !_enableScrollCapture)
        {
            CaptureSelectedPhoto();
            return;
        }
        ShowSelectionActionBar();
    }

    private void OverlayCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Consume WM_RBUTTONDOWN and capture the mouse without closing yet so the matching
        // WM_RBUTTONUP never leaks to the underlying window and pops up its context menu.
        e.Handled = true;
        if (_isDragging) return;
        _isRightClicking = true;
        OverlayCanvas.CaptureMouse();
    }

    private void OverlayCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_isRightClicking) return;
        _isRightClicking = false;
        if (OverlayCanvas.IsMouseCaptured)
        {
            OverlayCanvas.ReleaseMouseCapture();
        }

        var pt = e.GetPosition(OverlayCanvas);
        // Defer snapping/closing by one dispatcher turn so WM_RBUTTONUP and any resulting
        // WM_CONTEXTMENU are fully absorbed by this overlay before it closes.
        Dispatcher.BeginInvoke(() => SnapWindowAtDipPoint(pt), DispatcherPriority.Input);
    }

    private void OverlayCanvas_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
    }

    internal void HandleRightClickDownForTesting()
    {
        if (!_isDragging)
        {
            _isRightClicking = true;
        }
    }

    internal void HandleRightClickUpForTesting(Point dipPt)
    {
        if (!_isRightClicking) return;
        _isRightClicking = false;
        SnapWindowAtDipPoint(dipPt);
    }

    private void SnapWindowAtDipPoint(Point dipPt)
    {
        var window = FindWindowUnderDipPoint(dipPt);
        if (window is null) return;

        var clamped = Rectangle.Intersect(_virtualPixelBounds, window.Bounds);
        if (clamped.Width < 12 || clamped.Height < 12) return;

        HoverWindowRect.Visibility = Visibility.Collapsed;
        _hasSelection = true;
        SelectedPixelRegion = clamped;
        if (_mode == CaptureMode.Photo && !_enableScrollCapture)
        {
            CaptureSelectedPhoto();
            return;
        }

        _selectionDip = PixelRectToDipRect(clamped);
        UpdateMaskAndVisuals(_selectionDip);
        ShowSelectionActionBar();
    }

    private void UpdateWindowHoverPreview(Point dipPt)
    {
        var win = FindWindowUnderDipPoint(dipPt);
        if (win is null)
        {
            HoverWindowRect.Visibility = Visibility.Collapsed;
            return;
        }

        var clamped = Rectangle.Intersect(_virtualPixelBounds, win.Bounds);
        if (clamped.Width < 12 || clamped.Height < 12)
        {
            HoverWindowRect.Visibility = Visibility.Collapsed;
            return;
        }

        var dipRect = PixelRectToDipRect(clamped);
        Canvas.SetLeft(HoverWindowRect, dipRect.Left);
        Canvas.SetTop(HoverWindowRect, dipRect.Top);
        HoverWindowRect.Width = dipRect.Width;
        HoverWindowRect.Height = dipRect.Height;
        HoverWindowRect.Visibility = Visibility.Visible;
    }

    private WindowRectInfo? FindWindowUnderDipPoint(Point dipPt)
    {
        var px = DipPointToPixelPoint(dipPt);
        return _visibleWindows.FirstOrDefault(w => w.Bounds.Contains(px.X, px.Y));
    }

    private void UpdateMaskAndVisuals(Rect sel)
    {
        double cw = OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width;
        double ch = OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height;
        var full = new RectangleGeometry(new Rect(0, 0, cw, ch));

        if (sel.IsEmpty || sel.Width < 1 || sel.Height < 1)
        {
            DimMaskPath.Fill = AimDimBrush;
            DimMaskPath.Data = full;
            SelectionContrastRect.Visibility = Visibility.Collapsed;
            SelectionBorderRect.Visibility = Visibility.Collapsed;
            TopLeftCorner.Visibility = Visibility.Collapsed;
            BottomRightCorner.Visibility = Visibility.Collapsed;
            DimensionBadge.Visibility = Visibility.Collapsed;
            HintBanner.Visibility = Visibility.Visible;
            return;
        }

        HintBanner.Visibility = Visibility.Collapsed;
        DimMaskPath.Fill = SelectedDimBrush;

        var hole = new RectangleGeometry(sel);
        DimMaskPath.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, hole);

        // Outer 1 px dark contrast hairline + inner 1 px accent line (visible over both black and white)
        Canvas.SetLeft(SelectionContrastRect, sel.Left - 1);
        Canvas.SetTop(SelectionContrastRect, sel.Top - 1);
        SelectionContrastRect.Width = sel.Width + 2;
        SelectionContrastRect.Height = sel.Height + 2;
        SelectionContrastRect.Visibility = Visibility.Visible;

        Canvas.SetLeft(SelectionBorderRect, sel.Left);
        Canvas.SetTop(SelectionBorderRect, sel.Top);
        SelectionBorderRect.Width = sel.Width;
        SelectionBorderRect.Height = sel.Height;
        SelectionBorderRect.Visibility = Visibility.Visible;

        // 5 thick, 26 long accent corners sitting 5 px outside top-left and bottom-right
        Canvas.SetLeft(TopLeftCorner, sel.Left - 5);
        Canvas.SetTop(TopLeftCorner, sel.Top - 5);
        TopLeftCorner.Visibility = Visibility.Visible;

        Canvas.SetLeft(BottomRightCorner, sel.Right + 5 - BottomRightCorner.Width);
        Canvas.SetTop(BottomRightCorner, sel.Bottom + 5 - BottomRightCorner.Height);
        BottomRightCorner.Visibility = Visibility.Visible;

        var pxRect = DipRectToPixelRect(sel);
        DimensionText.Text = $"{pxRect.Width} × {pxRect.Height}";
        DimensionBadge.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        double badgeX = Math.Clamp(sel.Left, 8, Math.Max(8, cw - DimensionBadge.DesiredSize.Width - 8));
        double badgeY = sel.Top > DimensionBadge.DesiredSize.Height + 12
            ? sel.Top - DimensionBadge.DesiredSize.Height - 10
            : sel.Top + 12;

        Canvas.SetLeft(DimensionBadge, badgeX);
        Canvas.SetTop(DimensionBadge, badgeY);
        DimensionBadge.Visibility = Visibility.Visible;
    }

    private void ShowSelectionActionBar()
    {
        SelectionActionBar.Visibility = Visibility.Visible;
        SelectionActionBar.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));

        double cw = OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width;
        double ch = OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height;
        double barW = SelectionActionBar.DesiredSize.Width;
        double barH = SelectionActionBar.DesiredSize.Height;

        double centerX = _selectionDip.Left + (_selectionDip.Width / 2.0);
        double barX = Math.Clamp(centerX - (barW / 2.0), 12, Math.Max(12, cw - barW - 12));
        double barY = _selectionDip.Bottom + 16;
        if (barY + barH > ch - 12)
        {
            barY = Math.Max(12, ch - barH - 28);
        }

        Canvas.SetLeft(SelectionActionBar, barX);
        Canvas.SetTop(SelectionActionBar, barY);
    }

    private void ConfirmDefaultAction()
    {
        if (_mode == CaptureMode.Video)
        {
            RequestVideoRecording();
        }
        else
        {
            CaptureSelectedPhoto();
        }
    }

    private void CaptureSelectedPhoto()
    {
        if (!_hasSelection || SelectedPixelRegion.Width < 4 || SelectedPixelRegion.Height < 4) return;

        int relX = SelectedPixelRegion.Left - _virtualPixelBounds.Left;
        int relY = SelectedPixelRegion.Top - _virtualPixelBounds.Top;
        var cropRect = new Rectangle(
            Math.Max(0, relX),
            Math.Max(0, relY),
            Math.Min(SelectedPixelRegion.Width, _frozenDesktopBitmap.Width - Math.Max(0, relX)),
            Math.Min(SelectedPixelRegion.Height, _frozenDesktopBitmap.Height - Math.Max(0, relY)));

        CapturedPhotoBitmap = _frozenDesktopBitmap.Clone(cropRect, _frozenDesktopBitmap.PixelFormat);
        Outcome = OverlayOutcome.PhotoCaptured;
        TryFinishDialog(true);
    }

    private void RequestVideoRecording()
    {
        if (!_hasSelection || SelectedPixelRegion.Width < 16 || SelectedPixelRegion.Height < 16) return;
        Outcome = OverlayOutcome.VideoRegionSelected;
        TryFinishDialog(true);
    }

    private void CaptureBtn_Click(object sender, RoutedEventArgs e) => CaptureSelectedPhoto();

    private void ScrollCaptureBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_hasSelection || SelectedPixelRegion.Width < 20 || SelectedPixelRegion.Height < 20) return;
        Outcome = OverlayOutcome.ScrollCaptureRequested;
        TryFinishDialog(true);
    }

    private void RecordVideoBtn_Click(object sender, RoutedEventArgs e) => RequestVideoRecording();

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        Outcome = OverlayOutcome.Cancelled;
        TryFinishDialog(false);
    }

    private void TryFinishDialog(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            // Window was not shown modally (e.g. unit test); close directly
        }
        Close();
    }

    private System.Drawing.Point DipPointToPixelPoint(Point dip)
    {
        double cw = Math.Max(1, OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width);
        double ch = Math.Max(1, OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height);
        int px = _virtualPixelBounds.Left + (int)Math.Round((dip.X / cw) * _virtualPixelBounds.Width);
        int py = _virtualPixelBounds.Top + (int)Math.Round((dip.Y / ch) * _virtualPixelBounds.Height);
        return new System.Drawing.Point(px, py);
    }

    private Rectangle DipRectToPixelRect(Rect dip)
    {
        double cw = Math.Max(1, OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width);
        double ch = Math.Max(1, OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height);
        int x = _virtualPixelBounds.Left + (int)Math.Round((dip.Left / cw) * _virtualPixelBounds.Width);
        int y = _virtualPixelBounds.Top + (int)Math.Round((dip.Top / ch) * _virtualPixelBounds.Height);
        int w = Math.Max(1, (int)Math.Round((dip.Width / cw) * _virtualPixelBounds.Width));
        int h = Math.Max(1, (int)Math.Round((dip.Height / ch) * _virtualPixelBounds.Height));
        return Rectangle.Intersect(_virtualPixelBounds, new Rectangle(x, y, w, h));
    }

    private Rect PixelRectToDipRect(Rectangle px)
    {
        double cw = Math.Max(1, OverlayCanvas.ActualWidth > 0 ? OverlayCanvas.ActualWidth : Width);
        double ch = Math.Max(1, OverlayCanvas.ActualHeight > 0 ? OverlayCanvas.ActualHeight : Height);
        double x = ((px.Left - _virtualPixelBounds.Left) / (double)_virtualPixelBounds.Width) * cw;
        double y = ((px.Top - _virtualPixelBounds.Top) / (double)_virtualPixelBounds.Height) * ch;
        double w = (px.Width / (double)_virtualPixelBounds.Width) * cw;
        double h = (px.Height / (double)_virtualPixelBounds.Height) * ch;
        return new Rect(x, y, w, h);
    }
}
