using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SnipSlate.Helpers;
using SnipSlate.Models;
using SnipSlate.Native;
using SnipSlate.Services;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace SnipSlate.Views;

public sealed class CarouselCardViewModel : INotifyPropertyChanged
{
    private BitmapSource? _thumbnail;
    private string _durationText = string.Empty;
    private bool _isSelected;

    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required string TimeLabel { get; init; }
    public required MediaKind Kind { get; init; }
    public required DateTime LastWriteTimeUtc { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedCornersVisibility));
        }
    }

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ThumbnailVisibility));
            OnPropertyChanged(nameof(VideoFallbackVisibility));
        }
    }

    public string DurationText
    {
        get => _durationText;
        set
        {
            if (_durationText == value) return;
            _durationText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DurationBadgeVisibility));
        }
    }

    public Visibility ThumbnailVisibility => _thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VideoFallbackVisibility => Kind == MediaKind.Video && _thumbnail is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DurationBadgeVisibility => Kind == MediaKind.Video && !string.IsNullOrEmpty(_durationText) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SelectedCornersVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class CaptureDayGroupViewModel
{
    public required string Header { get; init; }
    public required List<CarouselCardViewModel> Items { get; init; }
}

public enum ActiveWindowView
{
    Editor,
    Library,
    Settings
}

public partial class EditorWindow : Window, IDisposable
{
    public static readonly DependencyProperty CarouselOrientationProperty =
        DependencyProperty.Register(
            nameof(CarouselOrientation),
            typeof(Orientation),
            typeof(EditorWindow),
            new PropertyMetadata(Orientation.Vertical));

    public static readonly DependencyProperty ThumbnailWidthProperty =
        DependencyProperty.Register(
            nameof(ThumbnailWidth),
            typeof(double),
            typeof(EditorWindow),
            new PropertyMetadata(148.0));

    public static readonly DependencyProperty ThumbnailHeightProperty =
        DependencyProperty.Register(
            nameof(ThumbnailHeight),
            typeof(double),
            typeof(EditorWindow),
            new PropertyMetadata(87.0));

    public static readonly DependencyProperty GroupMarginProperty =
        DependencyProperty.Register(
            nameof(GroupMargin),
            typeof(Thickness),
            typeof(EditorWindow),
            new PropertyMetadata(new Thickness(0, 0, 0, 18)));

    public static readonly DependencyProperty CardMarginProperty =
        DependencyProperty.Register(
            nameof(CardMargin),
            typeof(Thickness),
            typeof(EditorWindow),
            new PropertyMetadata(new Thickness(0, 0, 0, 14)));

    public Orientation CarouselOrientation
    {
        get => (Orientation)GetValue(CarouselOrientationProperty);
        set => SetValue(CarouselOrientationProperty, value);
    }

    public double ThumbnailWidth
    {
        get => (double)GetValue(ThumbnailWidthProperty);
        set => SetValue(ThumbnailWidthProperty, value);
    }

    public double ThumbnailHeight
    {
        get => (double)GetValue(ThumbnailHeightProperty);
        set => SetValue(ThumbnailHeightProperty, value);
    }

    public Thickness GroupMargin
    {
        get => (Thickness)GetValue(GroupMarginProperty);
        set => SetValue(GroupMarginProperty, value);
    }

    public Thickness CardMargin
    {
        get => (Thickness)GetValue(CardMarginProperty);
        set => SetValue(CardMarginProperty, value);
    }

    private readonly SettingsService _settings;
    private readonly CaptureStorageService _storage;
    private readonly AnnotationPersistenceService _annotations;
    private readonly ThumbnailCacheService _thumbnailCache = new();
    private readonly PendingDeleteManager _pendingDeletes;
    private readonly DispatcherTimer _pendingDeleteTimer;
    private readonly Action _triggerPhotoCapture;
    private readonly Action _triggerVideoCapture;
    private readonly Action _openSettingsAction;

    private HwndSource? _hwndSource;
    private bool _isNcMaxButtonPressed;
    private CancellationTokenSource? _thumbLoadCts;
    private bool _disposed;
    private ActiveWindowView _activeView = ActiveWindowView.Editor;

    private string? _currentFilePath;
    private MediaKind? _currentKind;
    private BitmapSource? _loadedBitmap;
    private byte[]? _loadedBitmapBgra32;
    private bool _hasCroppedChanges;
    private bool _isZoomFitted = true;

    public string? LastSaveError { get; private set; }
    internal string? CurrentFilePathForTesting => _currentFilePath;
    internal bool HasCroppedChangesForTesting { get => _hasCroppedChanges; set => _hasCroppedChanges = value; }
    internal bool IsSaveErrorVisibleForTesting => SaveErrorBanner.Visibility == Visibility.Visible;
    internal int AnnotationCountForTesting => GetAnnotationCount();
    internal int UndoCountForTesting => _history.UndoCount;
    internal int RedoCountForTesting => _history.RedoCount;
    internal bool IsEditingTextForTesting => _editingTextBox is not null;
    internal AnnotationToolType ActiveToolForTesting => _activeTool;
    internal bool IsCropModeForTesting => _isCropMode;
    internal double ZoomScaleForTesting => CanvasZoomTransform.ScaleX;
    internal bool IsZoomFittedForTesting => _isZoomFitted;
    internal bool ToolbarOnTopForTesting => _settings.Current.ToolbarOnTop;
    internal bool CarouselOnSideForTesting => _settings.Current.CarouselOnSide;
    internal BitmapSource? LoadedBitmapForTesting => _loadedBitmap;
    internal UIElement? SelectedElementForTesting => _selectedElement;
    internal Rect CropRectForTesting => _cropRect;
    internal object ToolsPanelInstanceForTesting => ToolsPanel;
    internal object ZoomBarInstanceForTesting => ZoomBar;
    internal void SetZoomForTesting(double scale, bool isFitted) => SetZoom(scale, isFitted);
    internal void EnterCropForTesting(Rect rect)
    {
        EnterCropMode();
        _cropRect = rect;
        RenderCropOverlay();
    }
    internal void SetLayoutForTesting(bool toolbarOnTop, bool carouselOnSide)
    {
        _settings.Current.ToolbarOnTop = toolbarOnTop;
        _settings.Current.CarouselOnSide = carouselOnSide;
        _settings.Save();
        ApplyLayoutFromSettings();
    }
    internal void ApplyResponsiveForTesting(double width, double height) => UpdateResponsiveLayout(width, height);
    internal bool WideControlsVisibleForTesting =>
        PhotoShortcutHint.Visibility == Visibility.Visible &&
        VideoShortcutHint.Visibility == Visibility.Visible &&
        ThicknessLabel.Visibility == Visibility.Visible &&
        TextSizeLabel.Visibility == Visibility.Visible &&
        BlurStrengthLabel.Visibility == Visibility.Visible &&
        ThicknessSampleHost.Visibility == Visibility.Visible &&
        ZoomDimsText.Visibility == Visibility.Visible &&
        MoveToolsBtn.Visibility == Visibility.Visible;
    internal bool WideControlsCollapsedForTesting =>
        PhotoShortcutHint.Visibility == Visibility.Collapsed &&
        VideoShortcutHint.Visibility == Visibility.Collapsed &&
        ThicknessLabel.Visibility == Visibility.Collapsed &&
        TextSizeLabel.Visibility == Visibility.Collapsed &&
        BlurStrengthLabel.Visibility == Visibility.Collapsed &&
        ThicknessSampleHost.Visibility == Visibility.Collapsed &&
        ZoomDimsText.Visibility == Visibility.Collapsed &&
        MoveToolsBtn.Visibility == Visibility.Collapsed;
    internal double ToolButtonHeightForTesting => ToolArrow.Height;
    internal double ToolButtonWidthForTesting => ToolArrow.Width;
    internal Thickness ToolSelectionCornersMarginForTesting =>
        ToolArrow.Template.FindName("SelectionCorners", ToolArrow) is FrameworkElement fe
            ? fe.Margin
            : new Thickness(double.NaN);
    internal double CapturesListHeightForTesting => CarouselScrollViewer.ActualHeight;
    internal ActiveWindowView ActiveViewForTesting => _activeView;
    internal LibraryView LibraryViewForTesting => LibraryViewHost;
    internal SettingsView SettingsViewForTesting => SettingsViewHost;
    internal PendingDeleteManager PendingDeletesForTesting => _pendingDeletes;
    internal bool IsUndoToastVisibleForTesting => ToastBanner.Visibility == Visibility.Visible && ToastUndoBtn.Visibility == Visibility.Visible;
    internal void OpenLibraryViewForTesting() => ShowLibraryView();
    internal void OpenSettingsViewForTesting() => ShowSettingsView();
    internal void BackToEditorForTesting() => SetActiveView(ActiveWindowView.Editor);
    internal void DeleteCaptureForTesting(string path) => DeleteCaptureFile(path);
    internal void UndoPendingDeleteForTesting() => ToastUndo_Click(this, new RoutedEventArgs());
    internal IReadOnlyList<UIElement> GetAnnotationsForTesting() => GetAnnotationList();

    internal TextBox CreateTextMarkForTesting(Point pos)
        => CreateInlineTextBox(pos, string.Empty, _activeColor, _fontSize, startEditing: true);

    internal void CommitTextEditForTesting(TextBox tb) => CommitTextEdit(tb);
    internal void SelectElementForTesting(UIElement? el) => SelectElement(el);
    internal void DeleteSelectedForTesting() => DeleteSelectedAnnotation();
    internal void ClearAnnotationsForTesting() => ClearAnnotations_Click(this, new RoutedEventArgs());
    internal void UndoForTesting() => Undo_Click(this, new RoutedEventArgs());
    internal void RedoForTesting() => Redo_Click(this, new RoutedEventArgs());
    internal RenderTargetBitmap? RenderAnnotatedBitmapForTesting() => RenderAnnotatedBitmap();

    internal void CropForTesting(Rect rect)
    {
        EnterCropMode();
        _cropRect = rect;
        ApplyCrop();
    }

    internal bool TryHandleToolKeyForTesting(Key key, ModifierKeys modifiers)
        => TryHandleToolShortcut(key, modifiers);

    // Annotation state
    private AnnotationToolType _activeTool = AnnotationToolType.Arrow;
    private Color _activeColor = Color.FromRgb(255, 59, 48);
    private double _strokeWidth = 3.0;
    private double _fontSize = 18.0;
    private bool _fillShapes;
    private HideStyle _hideStyle = HideStyle.Blur;
    private int _blurStrength = HideRenderer.DefaultBlurStrength;
    private long _lastHideDragRefreshEndTick;
    private long _lastHideDragRefreshDurationMs;
    private const long MinHideDragRefreshGapMs = 16;
    private bool _isInitializingControls = true;

    private bool _isDrawing;
    private Point _drawStart;
    private UIElement? _activeDraftElement;
    private Polyline? _activePolyline;
    private UIElement? _selectedElement;
    private ContentControl? _selectionCornersControl;
    private Point _dragElementStart;

    private ToggleButton[] _colorSwatches = Array.Empty<ToggleButton>();
    private ToggleButton[] _toolButtons = Array.Empty<ToggleButton>();

    private enum CropDragHandle
    {
        None,
        Move,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private sealed record MarkStyleSnapshot(
        string ColorHex,
        double StrokeWidth,
        double FontSize,
        bool IsFilled,
        HideStyle HideStyle,
        int BlurStrength,
        int BlurSeed);

    private readonly UndoHistory _history = new();

    private UIElement? _dragMoveElement;
    private double _dragMoveTotalDx;
    private double _dragMoveTotalDy;

    private bool _isSliderGestureActive;
    private UIElement? _sliderGestureElement;
    private MarkStyleSnapshot? _sliderGestureBefore;

    private TextBox? _editingTextBox;
    private string _textBeforeEdit = string.Empty;
    private bool _editingTextBoxIsNew;

    // Crop mode state
    private bool _isCropMode;
    private Rect _cropRect;
    private CropDragHandle _activeCropHandle = CropDragHandle.None;
    private Point _cropDragStart;
    private Rect _cropStartRect;

    // Video player & toast timers
    private readonly DispatcherTimer _videoTimer;
    private readonly DispatcherTimer _toastTimer;
    private bool _isVideoPlaying;
    private bool _isDraggingSeek;

    public EditorWindow(
        SettingsService settings,
        CaptureStorageService storage,
        Action triggerPhotoCapture,
        Action triggerVideoCapture,
        Action openSettingsAction,
        AnnotationPersistenceService? annotations = null,
        PendingDeleteManager? pendingDeletes = null,
        Action? suspendHotkeys = null,
        Func<HotkeyBinding, HotkeyBinding, (bool PhotoOk, bool VideoOk)>? applyHotkeys = null)
    {
        InitializeComponent();
        Win32Native.EnableDarkTitleBar(this);
        _settings = settings;
        _storage = storage;
        _annotations = annotations ?? new AnnotationPersistenceService();
        _pendingDeletes = pendingDeletes ?? PendingDeleteManager.CreateDefault(_annotations, _thumbnailCache, _settings);
        _triggerPhotoCapture = triggerPhotoCapture;
        _triggerVideoCapture = triggerVideoCapture;
        _openSettingsAction = openSettingsAction;

        _pendingDeleteTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _pendingDeleteTimer.Tick += (_, _) =>
        {
            var committed = _pendingDeletes.CommitExpired();
            if (committed.Count > 0 && !_pendingDeletes.HasPending)
            {
                _pendingDeleteTimer.Stop();
                if (ToastUndoBtn.Visibility == Visibility.Visible)
                {
                    ToastBanner.Visibility = Visibility.Collapsed;
                    ToastUndoBtn.Visibility = Visibility.Collapsed;
                }
            }
        };

        LibraryViewHost.Configure(_storage, _thumbnailCache, _pendingDeletes);
        LibraryViewHost.CaptureOpened += path =>
        {
            LoadFile(path);
            SetActiveView(ActiveWindowView.Editor);
        };
        LibraryViewHost.CaptureCopyRequested += CopyFileToClipboard;
        LibraryViewHost.CaptureDeleteRequested += DeleteCaptureFile;

        SettingsViewHost.Configure(
            _settings,
            suspendHotkeys ?? (() => { }),
            applyHotkeys ?? ((_, _) => (true, true)),
            RefreshHotkeyLabels,
            ApplyLayoutFromSettings,
            () =>
            {
                RefreshCarousel();
                if (_activeView == ActiveWindowView.Library)
                {
                    LibraryViewHost.RefreshItems();
                }
            });

        _colorSwatches = new[] { SwatchRed, SwatchOrange, SwatchYellow, SwatchGreen, SwatchBlue, SwatchWhite, SwatchBlack };
        _toolButtons = new[] { ToolSelect, ToolCrop, ToolArrow, ToolRectangle, ToolEllipse, ToolLine, ToolPen, ToolHighlighter, ToolText, ToolBlur };

        _videoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _videoTimer.Tick += VideoTimer_Tick;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (!_pendingDeletes.HasPending || ToastUndoBtn.Visibility != Visibility.Visible)
            {
                ToastBanner.Visibility = Visibility.Collapsed;
                ToastUndoBtn.Visibility = Visibility.Collapsed;
            }
        };

        ApplyPersistedPreferences();
        RefreshHotkeyLabels();
        ApplyLayoutFromSettings();
        UpdateOptionsRowUi();

        _history.Changed += UpdateHistoryButtons;
        UpdateHistoryButtons();

        StrokeSlider.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));
        FontSizeSlider.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));
        BlurStrengthSlider.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));

        SourceInitialized += EditorWindow_SourceInitialized;
        StateChanged += (_, _) => UpdateMaximizedChromeState();
        DpiChanged += (_, _) => UpdateMaximizedChromeState();
        SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
        PreviewKeyDown += EditorWindow_PreviewKeyDown;
        Closing += EditorWindow_Closing;
        Closed += (_, _) =>
        {
            if (_hwndSource is not null)
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource = null;
            }
        };
        Loaded += (_, _) =>
        {
            UpdateMaximizedChromeState();
            UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            RefreshCarousel();
            var last = _settings.Current.LastOpenedFile;
            if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
            {
                LoadFile(last);
            }
        };
    }

    // --- WindowChrome, Maximise Margin, and Windows 11 Snap Menu (HTMAXBUTTON) ---

    private void EditorWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }
        UpdateMaximizedChromeState();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Win32Native.WM_NCHITTEST:
            {
                // Signed 16-bit extraction handles negative coordinates on monitors to the left of primary
                int screenX = (short)(lParam.ToInt64() & 0xFFFF);
                int screenY = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                if (IsScreenPointOverMaximizeButton(screenX, screenY))
                {
                    if (!Equals(MaximizeBtn.Tag, "NcHover"))
                    {
                        MaximizeBtn.Tag = "NcHover";
                    }
                    handled = true;
                    return (IntPtr)Win32Native.HTMAXBUTTON;
                }

                if (MaximizeBtn.Tag is not null)
                {
                    MaximizeBtn.Tag = null;
                }
                break;
            }

            case Win32Native.WM_NCMOUSELEAVE:
                _isNcMaxButtonPressed = false;
                if (MaximizeBtn.Tag is not null) MaximizeBtn.Tag = null;
                break;

            case Win32Native.WM_NCLBUTTONDOWN:
                if (wParam.ToInt32() == Win32Native.HTMAXBUTTON)
                {
                    _isNcMaxButtonPressed = true;
                    handled = true;
                    return IntPtr.Zero;
                }
                break;

            case Win32Native.WM_NCLBUTTONUP:
                if (wParam.ToInt32() == Win32Native.HTMAXBUTTON && _isNcMaxButtonPressed)
                {
                    _isNcMaxButtonPressed = false;
                    MaximizeBtn.Tag = null;
                    ToggleMaximize();
                    handled = true;
                    return IntPtr.Zero;
                }
                _isNcMaxButtonPressed = false;
                break;
        }

        return IntPtr.Zero;
    }

    private bool IsScreenPointOverMaximizeButton(int screenX, int screenY)
    {
        if (!IsVisible || !MaximizeBtn.IsVisible || MaximizeBtn.ActualWidth <= 0 || MaximizeBtn.ActualHeight <= 0)
        {
            return false;
        }

        try
        {
            var topLeft = MaximizeBtn.PointToScreen(new Point(0, 0));
            var bottomRight = MaximizeBtn.PointToScreen(new Point(MaximizeBtn.ActualWidth, MaximizeBtn.ActualHeight));
            return screenX >= topLeft.X && screenX < bottomRight.X &&
                   screenY >= topLeft.Y && screenY < bottomRight.Y;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateMaximizedChromeState()
    {
        if (WindowState == WindowState.Maximized)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            ChromeRootGrid.Margin = Win32Native.GetMaximizedBorderThicknessDip(dpi.DpiScaleX, dpi.DpiScaleY);
            MaximizeGlyph.Data = Geometry.Parse("M 0.5 2.5 H 7.5 V 9.5 H 0.5 Z M 2.5 2.5 V 0.5 H 9.5 V 7.5 H 7.5");
            MaximizeBtn.ToolTip = "Restore";
            System.Windows.Automation.AutomationProperties.SetName(MaximizeBtn, "Restore");
        }
        else
        {
            ChromeRootGrid.Margin = new Thickness(0);
            MaximizeGlyph.Data = Geometry.Parse("M 0.5 0.5 H 9.5 V 9.5 H 0.5 Z");
            MaximizeBtn.ToolTip = "Maximise";
            System.Windows.Automation.AutomationProperties.SetName(MaximizeBtn, "Maximise");
        }
    }

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    // --- Preferences & Hotkeys ---

    private void ApplyPersistedPreferences()
    {
        _isInitializingControls = true;
        var s = _settings.Current;

        _activeColor = ImageHelpers.ParseHexColor(s.SelectedColorHex, Color.FromRgb(255, 59, 48));
        _strokeWidth = Math.Clamp(s.StrokeWidth, 1, 18);
        _fontSize = Math.Clamp(s.FontSize, 10, 48);
        _fillShapes = s.FillShapes;
        _hideStyle = s.HideStyle;
        _blurStrength = Math.Clamp(s.BlurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);

        SyncOptionControlsToValues(
            ColorToHex(_activeColor),
            _strokeWidth,
            _fontSize,
            _fillShapes,
            _hideStyle,
            _blurStrength);

        SetActiveTool(s.LastTool);
        _isInitializingControls = false;
    }

    public void RefreshHotkeyLabels()
    {
        var s = _settings.Current;
        PhotoShortcutHint.Text = s.PhotoHotkey.ToString();
        VideoShortcutHint.Text = s.VideoHotkey.ToString();
        EmptyStateHintText.Text = $"Press {s.PhotoHotkey} for a photo or {s.VideoHotkey} for a video.";
    }

    // --- Loading Captures ---

    public void LoadFile(string filePath)
    {
        if (!File.Exists(filePath) || _pendingDeletes.IsPending(filePath)) return;
        if (string.Equals(filePath, _currentFilePath, StringComparison.OrdinalIgnoreCase) && _loadedBitmap is not null)
        {
            SetActiveView(ActiveWindowView.Editor);
            return;
        }

        var item = CaptureStorageService.CreateMediaItem(filePath);
        if (item is null) return;

        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        SetActiveView(ActiveWindowView.Editor);
        if (_isCropMode) ExitCropMode(restoreActiveTool: false);
        _hasCroppedChanges = false;
        StopVideoPlayback();
        _currentFilePath = item.FilePath;
        _currentKind = item.Kind;
        _settings.RecordRecentFile(item.FilePath);

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        TitleFileNameText.Text = item.FileName;
        Title = $"SnipSlate — {item.FileName}";

        if (item.Kind == MediaKind.Image)
        {
            VideoPlayerPanel.Visibility = Visibility.Collapsed;
            ImageScrollViewer.Visibility = Visibility.Visible;
            SetToolsEnabled(true);

            var cleanBasePath = _annotations.ResolveCleanBaseImagePath(item.FilePath);
            _loadedBitmap = ImageHelpers.LoadBitmapImageUnlocked(cleanBasePath);
            CacheLoadedBitmapPixels();
            ClearSaveError();
            BaseImage.Source = _loadedBitmap;
            BaseImage.Width = _loadedBitmap.PixelWidth;
            BaseImage.Height = _loadedBitmap.PixelHeight;
            AnnotationSurface.Width = _loadedBitmap.PixelWidth;
            AnnotationSurface.Height = _loadedBitmap.PixelHeight;
            AnnotationCanvas.Width = _loadedBitmap.PixelWidth;
            AnnotationCanvas.Height = _loadedBitmap.PixelHeight;

            BaseImage.InvalidateMeasure();
            AnnotationSurface.InvalidateMeasure();
            AnnotationSurface.InvalidateArrange();
            (AnnotationSurface.Parent as UIElement)?.InvalidateMeasure();

            ClearAnnotationCanvas();
            LoadPersistedAnnotationsForCurrentFile();
            _isZoomFitted = true;
            ZoomDimsText.Text = $"{_loadedBitmap.PixelWidth} × {_loadedBitmap.PixelHeight}";
            Dispatcher.InvokeAsync(() =>
            {
                ImageScrollViewer.UpdateLayout();
                if (_isZoomFitted) ZoomToFit();
            }, DispatcherPriority.Loaded);
        }
        else
        {
            _loadedBitmap = null;
            _loadedBitmapBgra32 = null;
            BaseImage.Source = null;
            ClearAnnotationCanvas();
            ClearSaveError();

            ImageScrollViewer.Visibility = Visibility.Collapsed;
            VideoPlayerPanel.Visibility = Visibility.Visible;
            SetToolsEnabled(false);

            VideoPlayerElement.Source = new Uri(item.FilePath, UriKind.Absolute);
            VideoPlayerElement.Play();
            _isVideoPlaying = true;
            VideoPlayPauseBtn.Content = "Pause";
            _videoTimer.Start();
        }

        UpdateOptionsRowUi();
        UpdateHistoryButtons();
        RefreshCarousel();
    }

    private void SetToolsEnabled(bool enabled)
    {
        foreach (var btn in _toolButtons)
        {
            btn.IsEnabled = enabled;
        }
    }

    // --- Captures Panel (Day Grouping + Async In-Memory Cached Thumbnails) ---

    public void RefreshCarousel()
    {
        if (_disposed) return;
        _thumbLoadCts?.Cancel();
        _thumbLoadCts?.Dispose();
        _thumbLoadCts = new CancellationTokenSource();
        var ct = _thumbLoadCts.Token;

        var recent = _storage.GetRecentItems()
            .Where(i => !_pendingDeletes.IsPending(i.FilePath))
            .ToList();
        var grouped = CaptureGrouping.GroupNewestFirst(recent, DateTime.Now);
        int decodeWidth = _settings.Current.CarouselOnSide ? 296 : 236;

        var groupVms = new List<CaptureDayGroupViewModel>(grouped.Count);
        var toLoad = new List<(CarouselCardViewModel Card, MediaItem Item)>();

        foreach (var group in grouped)
        {
            var cardVms = new List<CarouselCardViewModel>(group.Items.Count);
            foreach (var item in group.Items)
            {
                bool isSelected = string.Equals(item.FilePath, _currentFilePath, StringComparison.OrdinalIgnoreCase);
                var card = new CarouselCardViewModel
                {
                    FilePath = item.FilePath,
                    FileName = item.FileName,
                    TimeLabel = CaptureGrouping.FormatTime(item.CreationTimeUtc.ToLocalTime()),
                    Kind = item.Kind,
                    LastWriteTimeUtc = item.LastWriteTimeUtc,
                    IsSelected = isSelected
                };

                if (_thumbnailCache.TryGetCached(item.FilePath, item.LastWriteTimeUtc, decodeWidth, out var cached))
                {
                    card.Thumbnail = cached.Thumbnail;
                    card.DurationText = cached.Duration.HasValue
                        ? CaptureGrouping.FormatDuration(cached.Duration.Value)
                        : string.Empty;
                }
                else
                {
                    toLoad.Add((card, item));
                }

                cardVms.Add(card);
            }

            groupVms.Add(new CaptureDayGroupViewModel
            {
                Header = group.Header,
                Items = cardVms
            });
        }

        CarouselItemsControl.ItemsSource = groupVms;

        foreach (var (card, item) in toLoad)
        {
            _ = LoadCardThumbnailAsync(card, item, decodeWidth, ct);
        }
    }

    private async Task LoadCardThumbnailAsync(CarouselCardViewModel card, MediaItem item, int decodeWidth, CancellationToken ct)
    {
        try
        {
            var result = await _thumbnailCache.GetOrLoadAsync(
                item.FilePath, item.Kind, item.LastWriteTimeUtc, decodeWidth, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                card.Thumbnail = result.Thumbnail;
                card.DurationText = result.Duration.HasValue
                    ? CaptureGrouping.FormatDuration(result.Duration.Value)
                    : string.Empty;
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh
        }
        catch
        {
            // Keep fallback visual on unreadable media
        }
    }

    // --- Layout Docking (Captures Right/Bottom & Tools Left/Top) ---

    public void ApplyLayoutFromSettings()
    {
        ApplyCarouselDockLayout();
        ApplyToolsDockLayout();
    }

    private void ApplyCarouselDockLayout()
    {
        bool side = _settings.Current.CarouselOnSide;
        if (side)
        {
            BottomCapturesRow.Height = new GridLength(0);
            SideCapturesCol.Width = new GridLength(196);
            Grid.SetRow(CapturesContainer, 0);
            Grid.SetColumn(CapturesContainer, 1);
            Grid.SetColumnSpan(CapturesContainer, 1);
            CapturesContainer.BorderThickness = new Thickness(1, 0, 0, 0);

            CapturesHeaderRow.Height = GridLength.Auto;
            CapturesListRow.Height = new GridLength(1, GridUnitType.Star);
            CapturesHeaderCol.Width = new GridLength(1, GridUnitType.Star);
            CapturesListCol.Width = new GridLength(0);
            Grid.SetRow(CapturesHeaderPanel, 0);
            Grid.SetColumn(CapturesHeaderPanel, 0);
            CapturesHeaderPanel.Margin = new Thickness(16, 0, 6, 0);
            Grid.SetRow(CapturesHeadingText, 0);
            Grid.SetColumn(CapturesHeadingText, 0);
            CapturesHeadingText.Margin = new Thickness(0);
            Grid.SetRow(CapturesHeaderActions, 0);
            Grid.SetColumn(CapturesHeaderActions, 1);
            CapturesHeaderActions.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
            CapturesHeaderActions.Margin = new Thickness(0);

            Grid.SetRow(CarouselScrollViewer, 1);
            Grid.SetColumn(CarouselScrollViewer, 0);
            CarouselItemsControl.Margin = new Thickness(10, 0, 10, 10);

            CarouselOrientation = Orientation.Vertical;
            ThumbnailWidth = 148;
            ThumbnailHeight = 87;
            GroupMargin = new Thickness(0, 0, 0, 14);
            CardMargin = new Thickness(0, 0, 0, 8);
            CarouselScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            CarouselScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            MoveCapturesIconPath.Data = (Geometry)FindResource("IconCapturesToBottom");
            ToggleCarouselDockBtn.ToolTip = "Move captures to the bottom";
            System.Windows.Automation.AutomationProperties.SetName(ToggleCarouselDockBtn, "Move captures to the bottom");
        }
        else
        {
            SideCapturesCol.Width = new GridLength(0);
            BottomCapturesRow.Height = new GridLength(148);
            Grid.SetRow(CapturesContainer, 1);
            Grid.SetColumn(CapturesContainer, 0);
            Grid.SetColumnSpan(CapturesContainer, 2);
            CapturesContainer.BorderThickness = new Thickness(0, 1, 0, 0);

            CapturesHeaderRow.Height = new GridLength(1, GridUnitType.Star);
            CapturesListRow.Height = new GridLength(0);
            CapturesHeaderCol.Width = new GridLength(124);
            CapturesListCol.Width = new GridLength(1, GridUnitType.Star);
            Grid.SetRow(CapturesHeaderPanel, 0);
            Grid.SetColumn(CapturesHeaderPanel, 0);
            CapturesHeaderPanel.Margin = new Thickness(8, 12, 2, 0);
            Grid.SetRow(CapturesHeadingText, 0);
            Grid.SetColumn(CapturesHeadingText, 0);
            CapturesHeadingText.Margin = new Thickness(8, 0, 0, 6);
            Grid.SetRow(CapturesHeaderActions, 1);
            Grid.SetColumn(CapturesHeaderActions, 0);
            CapturesHeaderActions.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            CapturesHeaderActions.Margin = new Thickness(0);

            Grid.SetRow(CarouselScrollViewer, 0);
            Grid.SetColumn(CarouselScrollViewer, 1);
            CarouselItemsControl.Margin = new Thickness(4, 6, 10, 2);

            CarouselOrientation = Orientation.Horizontal;
            ThumbnailWidth = 118;
            ThumbnailHeight = 69;
            GroupMargin = new Thickness(0, 0, 12, 0);
            CardMargin = new Thickness(0, 0, 2, 0);
            CarouselScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            CarouselScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

            MoveCapturesIconPath.Data = (Geometry)FindResource("IconCapturesToSide");
            ToggleCarouselDockBtn.ToolTip = "Move captures to the side";
            System.Windows.Automation.AutomationProperties.SetName(ToggleCarouselDockBtn, "Move captures to the side");
        }

        if (_isZoomFitted && _loadedBitmap is not null && _currentKind == MediaKind.Image)
        {
            Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
        }
    }

    private void ApplyToolsDockLayout()
    {
        bool top = _settings.Current.ToolbarOnTop;
        if (top)
        {
            LeftToolsCol.Width = new GridLength(0);
            TopToolsRow.Height = GridLength.Auto;
            Grid.SetRow(ToolsRailBorder, 0);
            Grid.SetColumn(ToolsRailBorder, 0);
            Grid.SetColumnSpan(ToolsRailBorder, 2);
            ToolsRailBorder.BorderThickness = new Thickness(0, 0, 0, 1);
            ToolsRailBorder.Padding = new Thickness(10, 4, 10, 4);

            ToolsPanel.Orientation = Orientation.Horizontal;
            ToolsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            ToolsPanel.VerticalAlignment = VerticalAlignment.Center;
            ToolsScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            ToolsScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;

            UpdateToolButtonMargins(top: true);

            // Re-parent the same ZoomBar into the right side of the top tool row
            MoveZoomBarTo(TopToolsZoomSlot, isFloating: false);
            TopToolsZoomSlot.Visibility = Visibility.Visible;
            FloatingZoomHost.Visibility = Visibility.Collapsed;
            ImageScrollViewer.Margin = new Thickness(0);

            MoveToolsIconPath.Data = (Geometry)FindResource("IconToolsToSide");
            MoveToolsBtn.ToolTip = "Move tools to the side";
            System.Windows.Automation.AutomationProperties.SetName(MoveToolsBtn, "Move tools to the side");
        }
        else
        {
            TopToolsRow.Height = new GridLength(0);
            LeftToolsCol.Width = new GridLength(72);
            Grid.SetRow(ToolsRailBorder, 1);
            Grid.SetColumn(ToolsRailBorder, 0);
            Grid.SetColumnSpan(ToolsRailBorder, 1);
            ToolsRailBorder.BorderThickness = new Thickness(0, 0, 1, 0);
            ToolsRailBorder.Padding = new Thickness(8, 10, 8, 10);

            ToolsPanel.Orientation = Orientation.Vertical;
            ToolsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            ToolsPanel.VerticalAlignment = VerticalAlignment.Top;
            ToolsScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ToolsScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;

            UpdateToolButtonMargins(top: false);

            // Re-parent the same ZoomBar into the floating bottom-left host, leaving 52 px free at bottom
            MoveZoomBarTo(FloatingZoomHost, isFloating: true);
            TopToolsZoomSlot.Visibility = Visibility.Collapsed;
            FloatingZoomHost.Visibility = Visibility.Visible;
            ImageScrollViewer.Margin = new Thickness(0, 0, 0, 52);

            MoveToolsIconPath.Data = (Geometry)FindResource("IconToolsToTop");
            MoveToolsBtn.ToolTip = "Move tools to the top";
            System.Windows.Automation.AutomationProperties.SetName(MoveToolsBtn, "Move tools to the top");
        }

        UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);

        if (_isZoomFitted && _loadedBitmap is not null && _currentKind == MediaKind.Image)
        {
            Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
        }
    }

    private void UpdateResponsiveLayout(double width, double height)
    {
        if (PhotoShortcutHint is null || _toolButtons.Length == 0) return;

        bool isNarrow = width < 1040.0;
        bool isShort = height < 600.0;
        bool top = _settings.Current.ToolbarOnTop;

        Visibility wideVis = isNarrow ? Visibility.Collapsed : Visibility.Visible;
        PhotoShortcutHint.Visibility = wideVis;
        VideoShortcutHint.Visibility = wideVis;
        ThicknessLabel.Visibility = wideVis;
        TextSizeLabel.Visibility = wideVis;
        BlurStrengthLabel.Visibility = wideVis;
        ThicknessSampleHost.Visibility = wideVis;
        HideHintText.Visibility = wideVis;
        ZoomDimsText.Visibility = wideVis;
        MoveToolsBtn.Visibility = wideVis;

        double sliderWidth = isNarrow ? 72 : 120;
        StrokeSlider.Width = sliderWidth;
        FontSizeSlider.Width = sliderWidth;
        BlurStrengthSlider.Width = sliderWidth;

        OptionsRowBorder.Padding = isNarrow ? new Thickness(10, 0, 6, 0) : new Thickness(16, 0, 10, 0);
        Thickness groupGap = isNarrow ? new Thickness(0, 0, 8, 0) : new Thickness(0, 0, 14, 0);
        ColorOptionsGroup.Margin = groupGap;
        ThicknessOptionsGroup.Margin = groupGap;
        TextSizeOptionsGroup.Margin = groupGap;
        FillOptionsGroup.Margin = groupGap;
        HideOptionsPanel.Margin = groupGap;

        double swatchSize = isNarrow ? 24 : 28;
        Thickness swatchPad = isNarrow ? new Thickness(4) : new Thickness(5);
        for (int i = 0; i < _colorSwatches.Length; i++)
        {
            var sw = _colorSwatches[i];
            sw.Width = swatchSize;
            sw.Height = swatchSize;
            sw.Padding = swatchPad;
            sw.Margin = i == _colorSwatches.Length - 1
                ? new Thickness(0, 0, isNarrow ? 4 : 6, 0)
                : new Thickness(0, 0, isNarrow ? 2 : 4, 0);
        }

        CustomColorBtn.Padding = isNarrow ? new Thickness(6, 0, 6, 0) : new Thickness(8, 0, 8, 0);
        FillOutlineBtn.Padding = isNarrow ? new Thickness(8, 0, 8, 0) : new Thickness(11, 0, 11, 0);
        FillFilledBtn.Padding = isNarrow ? new Thickness(8, 0, 8, 0) : new Thickness(11, 0, 11, 0);
        DeleteSelectedBtn.Padding = isNarrow ? new Thickness(7, 0, 7, 0) : new Thickness(11, 0, 11, 0);
        ClearBtn.Padding = isNarrow ? new Thickness(7, 0, 7, 0) : new Thickness(11, 0, 11, 0);

        double toolH = isShort ? 40 : 44;
        double toolW = (top && isNarrow) ? 48 : 56;
        foreach (var btn in _toolButtons)
        {
            btn.Height = toolH;
            btn.Width = toolW;
        }

        if (top)
        {
            ToolsRailBorder.Padding = isNarrow ? new Thickness(6, 4, 6, 4) : new Thickness(10, 4, 10, 4);
        }
        else
        {
            ToolsRailBorder.Padding = isShort ? new Thickness(8, 6, 8, 6) : new Thickness(8, 10, 8, 10);
        }

        UpdateToolButtonMargins(top, isNarrow, isShort);
    }

    private void UpdateToolButtonMargins(bool top, bool isNarrow = false, bool isShort = false)
    {
        for (int i = 0; i < _toolButtons.Length; i++)
        {
            var btn = _toolButtons[i];
            bool extraAfter = btn == ToolCrop || btn == ToolText;
            bool isLast = i == _toolButtons.Length - 1;
            if (top)
            {
                double gap = isNarrow ? (extraAfter ? 6 : 1) : (extraAfter ? 14 : 4);
                btn.Margin = isLast ? new Thickness(0) : new Thickness(0, 0, gap, 0);
            }
            else
            {
                double gap = isShort ? (extraAfter ? 9 : 3) : (extraAfter ? 15 : 5);
                btn.Margin = isLast ? new Thickness(0) : new Thickness(0, 0, 0, gap);
            }
        }
    }

    private void MoveZoomBarTo(Panel targetHost, bool isFloating)
    {
        if (ZoomBar.Parent is Panel currentParent && !ReferenceEquals(currentParent, targetHost))
        {
            currentParent.Children.Remove(ZoomBar);
            targetHost.Children.Add(ZoomBar);
        }

        if (isFloating)
        {
            ZoomBar.SetResourceReference(Border.BackgroundProperty, "BarBrush");
            ZoomBar.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            ZoomBar.BorderThickness = new Thickness(1);
            ZoomBar.CornerRadius = new CornerRadius(8);
            ZoomBar.Padding = new Thickness(3);
        }
        else
        {
            ZoomBar.Background = Brushes.Transparent;
            ZoomBar.BorderBrush = Brushes.Transparent;
            ZoomBar.BorderThickness = new Thickness(0);
            ZoomBar.CornerRadius = new CornerRadius(0);
            ZoomBar.Padding = new Thickness(0);
        }
    }

    private void ToggleCarouselDockBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsActivelyTypingInTextBox())
        {
            ToggleCarouselDock_Click(sender, e);
            e.Handled = true;
        }
    }

    private void MoveToolsBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsActivelyTypingInTextBox())
        {
            ToggleToolsDock_Click(sender, e);
            e.Handled = true;
        }
    }

    private void ToggleCarouselDock_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.CarouselOnSide = !_settings.Current.CarouselOnSide;
        _settings.Save();
        ApplyCarouselDockLayout();
    }

    private void ToggleToolsDock_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.ToolbarOnTop = !_settings.Current.ToolbarOnTop;
        _settings.Save();
        ApplyToolsDockLayout();
    }

    // --- Keyboard Shortcuts & Tool Keys ---

    private bool IsActivelyTypingInTextBox()
    {
        if (Keyboard.FocusedElement is TextBox focusedTb && !focusedTb.IsReadOnly)
        {
            return true;
        }
        return _editingTextBox is not null && !_editingTextBox.IsReadOnly;
    }

    private void EditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_activeView != ActiveWindowView.Editor) return;
        if (IsActivelyTypingInTextBox()) return;

        if (_isCropMode)
        {
            if (e.Key == Key.Enter)
            {
                ApplyCrop();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                ExitCropMode();
                e.Handled = true;
                return;
            }
        }

        var mods = Keyboard.Modifiers;

        if (e.Key == Key.C && mods == ModifierKeys.Control)
        {
            CopyPrimaryMedia();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S && mods == ModifierKeys.Control)
        {
            SaveCurrentImage();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Z && mods == ModifierKeys.Control)
        {
            Undo_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Y && mods == ModifierKeys.Control)
        {
            Redo_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && mods == ModifierKeys.None && _selectedElement is not null)
        {
            DeleteSelectedAnnotation();
            e.Handled = true;
            return;
        }

        if (TryHandleToolShortcut(e.Key, mods))
        {
            e.Handled = true;
        }
    }

    private bool TryHandleToolShortcut(Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.None) return false;
        if (_currentKind != MediaKind.Image || _loadedBitmap is null) return false;
        if (IsActivelyTypingInTextBox()) return false;

        switch (key)
        {
            case Key.V:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Select);
                return true;
            case Key.C:
                if (!_isCropMode) EnterCropMode();
                return true;
            case Key.A:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Arrow);
                return true;
            case Key.B:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Rectangle);
                return true;
            case Key.O:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Ellipse);
                return true;
            case Key.L:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Line);
                return true;
            case Key.P:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Pen);
                return true;
            case Key.H:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Highlighter);
                return true;
            case Key.T:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Text);
                return true;
            case Key.X:
                if (_isCropMode) ExitCropMode(restoreActiveTool: false);
                SetActiveTool(AnnotationToolType.Blur);
                return true;
            default:
                return false;
        }
    }

    private void EditorWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        // Hide to tray instead of exiting so global hotkeys stay alive
        e.Cancel = true;
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        if (_isCropMode) ExitCropMode(restoreActiveTool: false);
        _hasCroppedChanges = false;
        StopVideoPlayback();
        SettingsViewHost.CancelListening();
        FlushPendingDeletes();
        Hide();
    }

    internal void HandleClosingForTesting(CancelEventArgs e) => EditorWindow_Closing(this, e);

    // --- Tool Selection & Context-Sensitive Options Row ---

    private void SetActiveTool(AnnotationToolType tool)
    {
        _activeTool = tool;
        ToolSelect.IsChecked = tool == AnnotationToolType.Select;
        ToolArrow.IsChecked = tool == AnnotationToolType.Arrow;
        ToolRectangle.IsChecked = tool == AnnotationToolType.Rectangle;
        ToolEllipse.IsChecked = tool == AnnotationToolType.Ellipse;
        ToolLine.IsChecked = tool == AnnotationToolType.Line;
        ToolPen.IsChecked = tool == AnnotationToolType.Pen;
        ToolHighlighter.IsChecked = tool == AnnotationToolType.Highlighter;
        ToolText.IsChecked = tool == AnnotationToolType.Text;
        ToolBlur.IsChecked = tool == AnnotationToolType.Blur;
        ToolCrop.IsChecked = false;

        if (tool != AnnotationToolType.Select && _selectedElement is not null)
        {
            SelectElement(null);
        }

        AnnotationCanvas.Cursor = tool == AnnotationToolType.Select
            ? System.Windows.Input.Cursors.Arrow
            : tool == AnnotationToolType.Text
                ? System.Windows.Input.Cursors.IBeam
                : System.Windows.Input.Cursors.Cross;

        if (!_isInitializingControls)
        {
            _settings.Current.LastTool = tool;
            _settings.Save();
        }

        UpdateOptionsRowUi();
    }

    private void UpdateOptionsRowUi()
    {
        if (OptionsLeftPanel is null) return;

        bool isVideo = _currentKind == MediaKind.Video;
        bool isPhoto = _currentKind == MediaKind.Image && _loadedBitmap is not null;

        CopyPrimaryBtnText.Text = isVideo ? "Copy video" : "Copy image";
        CopyPrimaryBtn.IsEnabled = isPhoto || isVideo;
        SaveCopyBtn.IsEnabled = isPhoto || isVideo;
        ZoomBar.Visibility = isPhoto ? Visibility.Visible : Visibility.Collapsed;
        OptionsRightActions.Visibility = isPhoto ? Visibility.Visible : Visibility.Collapsed;

        // Default collapse all option groups
        ColorOptionsGroup.Visibility = Visibility.Collapsed;
        ThicknessOptionsGroup.Visibility = Visibility.Collapsed;
        TextSizeOptionsGroup.Visibility = Visibility.Collapsed;
        FillOptionsGroup.Visibility = Visibility.Collapsed;
        HideOptionsPanel.Visibility = Visibility.Collapsed;
        CropOptionsGroup.Visibility = Visibility.Collapsed;
        OptionsHintText.Visibility = Visibility.Collapsed;
        DeleteSelectedBtn.Visibility = Visibility.Collapsed;

        if (isVideo)
        {
            OptionsHintText.Text = "Videos can be played, copied and saved here.";
            OptionsHintText.Visibility = Visibility.Visible;
            return;
        }

        if (!isPhoto)
        {
            return;
        }

        if (_isCropMode)
        {
            CropOptionsGroup.Visibility = Visibility.Visible;
            return;
        }

        AnnotationItemDto? selectedDto = _selectedElement is FrameworkElement sfe
            ? sfe.Tag as AnnotationItemDto
            : null;

        if (_activeTool == AnnotationToolType.Select && selectedDto is null)
        {
            OptionsHintText.Text = "Click a mark to move, change or delete it.";
            OptionsHintText.Visibility = Visibility.Visible;
            return;
        }

        AnnotationToolType effectiveTool = selectedDto?.Tool ?? _activeTool;

        string displayColorHex = selectedDto is not null ? selectedDto.ColorHex : ColorToHex(_activeColor);
        double displayStroke = selectedDto is not null ? Math.Clamp(selectedDto.StrokeWidth, 1, 18) : _strokeWidth;
        double displayFontSize = selectedDto is not null ? Math.Clamp(selectedDto.FontSize, 10, 48) : _fontSize;
        bool displayFilled = selectedDto is not null ? selectedDto.IsFilled : _fillShapes;
        HideStyle displayHideStyle = selectedDto is not null ? selectedDto.HideStyle : _hideStyle;
        int displayBlurStrength = selectedDto is not null
            ? Math.Clamp(selectedDto.BlurStrength <= 0 ? HideRenderer.DefaultBlurStrength : selectedDto.BlurStrength,
                HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength)
            : _blurStrength;

        SyncOptionControlsToValues(
            displayColorHex,
            displayStroke,
            displayFontSize,
            displayFilled,
            displayHideStyle,
            displayBlurStrength);

        switch (effectiveTool)
        {
            case AnnotationToolType.Arrow:
            case AnnotationToolType.Line:
            case AnnotationToolType.Pen:
            case AnnotationToolType.Highlighter:
                ColorOptionsGroup.Visibility = Visibility.Visible;
                ThicknessOptionsGroup.Visibility = Visibility.Visible;
                break;

            case AnnotationToolType.Rectangle:
            case AnnotationToolType.Ellipse:
                ColorOptionsGroup.Visibility = Visibility.Visible;
                ThicknessOptionsGroup.Visibility = Visibility.Visible;
                FillOptionsGroup.Visibility = Visibility.Visible;
                break;

            case AnnotationToolType.Text:
                ColorOptionsGroup.Visibility = Visibility.Visible;
                TextSizeOptionsGroup.Visibility = Visibility.Visible;
                break;

            case AnnotationToolType.Blur:
                HideOptionsPanel.Visibility = Visibility.Visible;
                break;
        }

        if (selectedDto is not null)
        {
            DeleteSelectedBtn.Visibility = Visibility.Visible;
        }
    }

    private void SyncOptionControlsToValues(
        string colorHex,
        double strokeWidth,
        double fontSize,
        bool isFilled,
        HideStyle hideStyle,
        int blurStrength)
    {
        bool prevInit = _isInitializingControls;
        _isInitializingControls = true;

        var parsedColor = ImageHelpers.ParseHexColor(colorHex, _activeColor);
        string normalizedHex = ColorToHex(parsedColor);
        foreach (var sw in _colorSwatches)
        {
            sw.IsChecked = sw.Tag is string tag &&
                           string.Equals(tag, normalizedHex, StringComparison.OrdinalIgnoreCase);
        }

        StrokeSlider.Value = Math.Clamp(strokeWidth, 1, 18);
        ThicknessSampleBar.Height = Math.Clamp(strokeWidth, 1, 18);
        ThicknessSampleBar.Background = new SolidColorBrush(parsedColor);

        FontSizeSlider.Value = Math.Clamp(fontSize, 10, 48);
        FontSizeValueText.Text = ((int)Math.Round(fontSize)).ToString();

        FillOutlineBtn.IsChecked = !isFilled;
        FillFilledBtn.IsChecked = isFilled;

        HideModeBlurBtn.IsChecked = hideStyle == HideStyle.Blur;
        HideModeRedactBtn.IsChecked = hideStyle == HideStyle.Redact;
        BlurStrengthPanel.Visibility = hideStyle == HideStyle.Blur ? Visibility.Visible : Visibility.Collapsed;
        BlurStrengthSlider.Value = Math.Clamp(blurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
        HideHintText.Text = hideStyle == HideStyle.Blur
            ? "For passwords and numbers, use Redact."
            : "Nothing underneath is left in the image you share.";

        _isInitializingControls = prevInit;
    }

    private void HideModeBlur_Click(object sender, RoutedEventArgs e) => SetHideStyle(HideStyle.Blur);

    private void HideModeRedact_Click(object sender, RoutedEventArgs e) => SetHideStyle(HideStyle.Redact);

    private void SetHideStyle(HideStyle style)
    {
        _hideStyle = style;
        _settings.Current.HideStyle = style;
        _settings.Save();

        if (_selectedElement is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto dto &&
            dto.Tool == AnnotationToolType.Blur)
        {
            var before = CaptureStyleSnapshot(hideImg);
            bool wasRedact = dto.HideStyle == HideStyle.Redact;
            var oldBounds = GetHidePixelBounds(dto);
            dto.HideStyle = style;
            if (style == HideStyle.Blur && dto.BlurSeed == 0)
            {
                dto.BlurSeed = GenerateBlurSeed();
            }
            RefreshHideElement(hideImg, dto);
            if (wasRedact || style == HideStyle.Redact)
            {
                RefreshBlursOverlapping(oldBounds);
            }
            UpdateSelectionOutline();

            var after = CaptureStyleSnapshot(hideImg);
            if (before is not null && after is not null && after != before)
            {
                _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                    hideImg, before, after, ApplyStyleSnapshot, involvesHideMark: true));
                PersistCurrentImageState();
            }
        }

        UpdateOptionsRowUi();
    }

    private void BlurStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingControls) return;
        int strength = Math.Clamp((int)Math.Round(e.NewValue), HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
        _blurStrength = strength;
        _settings.Current.BlurStrength = strength;
        _settings.Save();

        if (_selectedElement is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto dto &&
            dto.Tool == AnnotationToolType.Blur)
        {
            var before = !_isSliderGestureActive ? CaptureStyleSnapshot(hideImg) : null;
            dto.BlurStrength = strength;
            if (dto.HideStyle == HideStyle.Blur)
            {
                if (_isSliderGestureActive)
                {
                    long now = Environment.TickCount64;
                    long requiredGap = Math.Max(MinHideDragRefreshGapMs, _lastHideDragRefreshDurationMs);
                    if (now - _lastHideDragRefreshEndTick >= requiredGap)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        RefreshHideElement(hideImg, dto, useDragPreview: true);
                        sw.Stop();
                        _lastHideDragRefreshDurationMs = sw.ElapsedMilliseconds;
                        _lastHideDragRefreshEndTick = Environment.TickCount64;
                    }
                }
                else
                {
                    RefreshHideElement(hideImg, dto, useDragPreview: false);
                }
            }

            if (before is not null)
            {
                var after = CaptureStyleSnapshot(hideImg);
                if (after is not null && after != before)
                {
                    _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                        hideImg, before, after, ApplyStyleSnapshot, involvesHideMark: true));
                    PersistCurrentImageState();
                }
            }
        }
    }

    private void ToolButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tag &&
            Enum.TryParse<AnnotationToolType>(tag, out var tool))
        {
            if (_isCropMode) ExitCropMode(restoreActiveTool: false);
            SetActiveTool(tool);
        }
    }

    private void FillOutline_Click(object sender, RoutedEventArgs e) => SetFillMode(false);
    private void FillFilled_Click(object sender, RoutedEventArgs e) => SetFillMode(true);

    private void SetFillMode(bool filled)
    {
        _fillShapes = filled;
        _settings.Current.FillShapes = _fillShapes;
        _settings.Save();

        if (_selectedElement is Rectangle or Ellipse)
        {
            var before = CaptureStyleSnapshot(_selectedElement);
            ApplyFillToElement(_selectedElement, _fillShapes);
            var after = CaptureStyleSnapshot(_selectedElement);
            if (before is not null && after is not null && after != before)
            {
                _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                    _selectedElement, before, after, ApplyStyleSnapshot, IsHideElement(_selectedElement)));
            }
        }

        UpdateOptionsRowUi();
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string hex)
        {
            SetActiveColor(hex);
        }
    }

    private void CustomColorBtn_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(_activeColor.A, _activeColor.R, _activeColor.G, _activeColor.B)
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            var c = dlg.Color;
            SetActiveColor($"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}");
        }
    }

    private void SetActiveColor(string hex)
    {
        _activeColor = ImageHelpers.ParseHexColor(hex, _activeColor);
        _settings.Current.SelectedColorHex = hex;
        _settings.Save();

        if (_selectedElement is not null)
        {
            var before = CaptureStyleSnapshot(_selectedElement);
            ApplyColorToElement(_selectedElement, hex, _activeColor);
            var after = CaptureStyleSnapshot(_selectedElement);
            if (before is not null && after is not null && after != before)
            {
                _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                    _selectedElement, before, after, ApplyStyleSnapshot, IsHideElement(_selectedElement)));
            }
        }

        UpdateOptionsRowUi();
    }

    private void StyleSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isSliderGestureActive = true;
        _sliderGestureElement = _selectedElement;
        _sliderGestureBefore = _selectedElement is not null ? CaptureStyleSnapshot(_selectedElement) : null;
    }

    private void StyleSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        CommitSliderStyleGesture();
    }

    private void StyleSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            CommitSliderStyleGesture();
        }
    }

    private void CommitSliderStyleGesture()
    {
        if (!_isSliderGestureActive) return;
        _isSliderGestureActive = false;

        var target = _sliderGestureElement;
        var before = _sliderGestureBefore;
        _sliderGestureElement = null;
        _sliderGestureBefore = null;

        if (target is null || before is null) return;
        if (target is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto hideDto &&
            hideDto.Tool == AnnotationToolType.Blur &&
            hideDto.HideStyle == HideStyle.Blur)
        {
            RefreshHideElement(hideImg, hideDto, useDragPreview: false);
        }
        var after = CaptureStyleSnapshot(target);
        if (after is not null && after != before)
        {
            bool involvesHide = IsHideElement(target);
            _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                target, before, after, ApplyStyleSnapshot, involvesHide));
            if (involvesHide)
            {
                PersistCurrentImageState();
            }
        }
    }

    private void StrokeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingControls) return;
        _strokeWidth = Math.Round(e.NewValue);
        ThicknessSampleBar.Height = Math.Clamp(_strokeWidth, 1, 18);
        _settings.Current.StrokeWidth = _strokeWidth;
        _settings.Save();

        if (_selectedElement is not null)
        {
            var before = !_isSliderGestureActive ? CaptureStyleSnapshot(_selectedElement) : null;
            ApplyStrokeWidthToElement(_selectedElement, _strokeWidth);
            if (before is not null)
            {
                var after = CaptureStyleSnapshot(_selectedElement);
                if (after is not null && after != before)
                {
                    _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                        _selectedElement, before, after, ApplyStyleSnapshot, IsHideElement(_selectedElement)));
                }
            }
        }
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingControls || FontSizeValueText is null) return;
        _fontSize = Math.Round(e.NewValue);
        FontSizeValueText.Text = ((int)_fontSize).ToString();
        _settings.Current.FontSize = _fontSize;
        _settings.Save();

        if (_selectedElement is TextBox tb && tb.Tag is AnnotationItemDto dto)
        {
            var before = !_isSliderGestureActive ? CaptureStyleSnapshot(tb) : null;
            tb.FontSize = _fontSize;
            dto.FontSize = _fontSize;
            UpdateSelectionOutline();
            if (before is not null)
            {
                var after = CaptureStyleSnapshot(tb);
                if (after is not null && after != before)
                {
                    _history.Push(new ChangeStyleAction<UIElement, MarkStyleSnapshot>(
                        tb, before, after, ApplyStyleSnapshot));
                }
            }
        }
    }

    // --- Canvas Drawing & Annotations ---

    private void AnnotationCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(AnnotationCanvas);
        var hit = FindTopAnnotationAt(pos);
        SelectElement(hit);
    }

    private void AnnotationCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_loadedBitmap is null) return;
        var pos = e.GetPosition(AnnotationCanvas);

        if (_activeTool == AnnotationToolType.Select)
        {
            var hit = FindTopAnnotationAt(pos);
            SelectElement(hit);
            if (_selectedElement is not null)
            {
                _dragElementStart = pos;
                _dragMoveElement = _selectedElement;
                _dragMoveTotalDx = 0;
                _dragMoveTotalDy = 0;
                AnnotationCanvas.CaptureMouse();
            }
            return;
        }

        SelectElement(null);

        if (_activeTool == AnnotationToolType.Text)
        {
            CreateInlineTextBox(pos, initialText: string.Empty, _activeColor, _fontSize, startEditing: true);
            e.Handled = true;
            return;
        }

        _isDrawing = true;
        _drawStart = pos;
        AnnotationCanvas.CaptureMouse();

        var brush = new SolidColorBrush(_activeColor);
        switch (_activeTool)
        {
            case AnnotationToolType.Pen:
            case AnnotationToolType.Highlighter:
                _activePolyline = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = _activeTool == AnnotationToolType.Highlighter ? _strokeWidth * 4.5 : _strokeWidth,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Opacity = _activeTool == AnnotationToolType.Highlighter ? 0.42 : 1.0
                };
                _activePolyline.Points.Add(pos);
                _activeDraftElement = _activePolyline;
                break;

            case AnnotationToolType.Rectangle:
                _activeDraftElement = new Rectangle
                {
                    Stroke = brush,
                    StrokeThickness = _strokeWidth,
                    Fill = _fillShapes ? brush : Brushes.Transparent
                };
                Canvas.SetLeft(_activeDraftElement, pos.X);
                Canvas.SetTop(_activeDraftElement, pos.Y);
                break;

            case AnnotationToolType.Ellipse:
                _activeDraftElement = new Ellipse
                {
                    Stroke = brush,
                    StrokeThickness = _strokeWidth,
                    Fill = _fillShapes ? brush : Brushes.Transparent
                };
                Canvas.SetLeft(_activeDraftElement, pos.X);
                Canvas.SetTop(_activeDraftElement, pos.Y);
                break;

            case AnnotationToolType.Line:
                _activeDraftElement = new Line
                {
                    Stroke = brush,
                    StrokeThickness = _strokeWidth,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    X1 = pos.X,
                    Y1 = pos.Y,
                    X2 = pos.X,
                    Y2 = pos.Y
                };
                break;

            case AnnotationToolType.Arrow:
                _activeDraftElement = new System.Windows.Shapes.Path
                {
                    Stroke = brush,
                    Fill = brush,
                    StrokeThickness = _strokeWidth,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Data = BuildArrowGeometry(pos, pos, _strokeWidth)
                };
                break;

            case AnnotationToolType.Blur:
                _activeDraftElement = _hideStyle == HideStyle.Redact
                    ? new Rectangle
                    {
                        Stroke = Brushes.Black,
                        StrokeThickness = 0,
                        Fill = Brushes.Black
                    }
                    : new Rectangle
                    {
                        Stroke = new SolidColorBrush(Color.FromArgb(180, 148, 163, 184)),
                        StrokeThickness = 1.5,
                        StrokeDashArray = new DoubleCollection { 4, 3 },
                        Fill = new SolidColorBrush(Color.FromArgb(140, 15, 23, 42))
                    };
                Canvas.SetLeft(_activeDraftElement, pos.X);
                Canvas.SetTop(_activeDraftElement, pos.Y);
                break;
        }

        if (_activeDraftElement is not null)
        {
            AnnotationCanvas.Children.Add(_activeDraftElement);
        }
    }

    private void AnnotationCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(AnnotationCanvas);

        if (_activeTool == AnnotationToolType.Select && _selectedElement is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            double dx = pos.X - _dragElementStart.X;
            double dy = pos.Y - _dragElementStart.Y;
            _dragElementStart = pos;
            MoveAnnotationElement(_selectedElement, dx, dy);
            if (_dragMoveElement == _selectedElement)
            {
                _dragMoveTotalDx += dx;
                _dragMoveTotalDy += dy;
            }
            if (_selectedElement is System.Windows.Controls.Image hideImg &&
                hideImg.Tag is AnnotationItemDto hideDto &&
                hideDto.Tool == AnnotationToolType.Blur)
            {
                var prevBounds = hideDto.HideStyle == HideStyle.Redact
                    ? HideRenderer.ComputePixelBounds(
                        hideDto.Left - dx, hideDto.Top - dy, hideDto.Width, hideDto.Height,
                        _loadedBitmap?.PixelWidth ?? 0, _loadedBitmap?.PixelHeight ?? 0)
                    : default;
                long now = Environment.TickCount64;
                long requiredGap = Math.Max(MinHideDragRefreshGapMs, _lastHideDragRefreshDurationMs);

                if (hideDto.HideStyle == HideStyle.Redact)
                {
                    RefreshHideElement(hideImg, hideDto);
                    if (now - _lastHideDragRefreshEndTick >= requiredGap)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        RefreshBlursOverlapping(useDragPreview: true, prevBounds, GetHidePixelBounds(hideDto));
                        sw.Stop();
                        _lastHideDragRefreshDurationMs = sw.ElapsedMilliseconds;
                        _lastHideDragRefreshEndTick = Environment.TickCount64;
                    }
                }
                else if (now - _lastHideDragRefreshEndTick >= requiredGap)
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    RefreshHideElement(hideImg, hideDto, useDragPreview: true);
                    sw.Stop();
                    _lastHideDragRefreshDurationMs = sw.ElapsedMilliseconds;
                    _lastHideDragRefreshEndTick = Environment.TickCount64;
                }
            }
            UpdateSelectionOutline();
            return;
        }

        if (!_isDrawing || _activeDraftElement is null) return;

        switch (_activeTool)
        {
            case AnnotationToolType.Pen:
            case AnnotationToolType.Highlighter:
                _activePolyline?.Points.Add(pos);
                break;

            case AnnotationToolType.Rectangle:
            case AnnotationToolType.Ellipse:
            case AnnotationToolType.Blur:
                if (_activeDraftElement is Shape shape)
                {
                    double x = Math.Min(_drawStart.X, pos.X);
                    double y = Math.Min(_drawStart.Y, pos.Y);
                    Canvas.SetLeft(shape, x);
                    Canvas.SetTop(shape, y);
                    shape.Width = Math.Abs(pos.X - _drawStart.X);
                    shape.Height = Math.Abs(pos.Y - _drawStart.Y);
                }
                break;

            case AnnotationToolType.Line:
                if (_activeDraftElement is Line line)
                {
                    line.X2 = pos.X;
                    line.Y2 = pos.Y;
                }
                break;

            case AnnotationToolType.Arrow:
                if (_activeDraftElement is System.Windows.Shapes.Path arrowPath)
                {
                    arrowPath.Data = BuildArrowGeometry(_drawStart, pos, _strokeWidth);
                }
                break;
        }
    }

    private void AnnotationCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_activeTool == AnnotationToolType.Select)
        {
            if (AnnotationCanvas.IsMouseCaptured) AnnotationCanvas.ReleaseMouseCapture();
            if (_selectedElement is System.Windows.Controls.Image hideImg &&
                hideImg.Tag is AnnotationItemDto hideDto &&
                hideDto.Tool == AnnotationToolType.Blur)
            {
                RefreshHideElement(hideImg, hideDto);
                if (hideDto.HideStyle == HideStyle.Redact)
                {
                    RefreshAllBlurElements();
                }
                UpdateSelectionOutline();
            }

            if (_dragMoveElement is not null &&
                (Math.Abs(_dragMoveTotalDx) > 0.001 || Math.Abs(_dragMoveTotalDy) > 0.001))
            {
                var movedEl = _dragMoveElement;
                double dx = _dragMoveTotalDx;
                double dy = _dragMoveTotalDy;
                bool involvesHide = IsHideElement(movedEl);
                _history.Push(new MoveMarkAction<UIElement>(
                    movedEl, dx, dy, ApplyMoveDeltaFromHistory, involvesHide));
                if (involvesHide)
                {
                    PersistCurrentImageState();
                }
            }

            _dragMoveElement = null;
            _dragMoveTotalDx = 0;
            _dragMoveTotalDy = 0;
            return;
        }

        if (!_isDrawing) return;
        _isDrawing = false;
        if (AnnotationCanvas.IsMouseCaptured) AnnotationCanvas.ReleaseMouseCapture();

        if (_activeDraftElement is not null)
        {
            if (_activeTool == AnnotationToolType.Blur && _activeDraftElement is Rectangle draftRect)
            {
                AnnotationCanvas.Children.Remove(draftRect);

                if (double.IsFinite(draftRect.Width) && double.IsFinite(draftRect.Height) &&
                    draftRect.Width >= 4 && draftRect.Height >= 4)
                {
                    var hideDto = new AnnotationItemDto
                    {
                        Tool = AnnotationToolType.Blur,
                        HideStyle = _hideStyle,
                        BlurStrength = _blurStrength,
                        BlurSeed = GenerateBlurSeed(),
                        Left = FiniteOrZero(Canvas.GetLeft(draftRect)),
                        Top = FiniteOrZero(Canvas.GetTop(draftRect)),
                        Width = draftRect.Width,
                        Height = draftRect.Height
                    };
                    var hideElement = CreateHideElement(hideDto);
                    if (hideElement is not null)
                    {
                        InsertAnnotationAt(hideElement, GetAnnotationCount());
                        if (hideDto.HideStyle == HideStyle.Redact)
                        {
                            RefreshBlursOverlapping(GetHidePixelBounds(hideDto));
                        }
                        PushAddUndo(hideElement);
                        PersistCurrentImageState();
                    }
                }
            }
            else if (_activeTool is AnnotationToolType.Rectangle or AnnotationToolType.Ellipse &&
                     _activeDraftElement is Shape draftShape &&
                     (!double.IsFinite(draftShape.Width) || !double.IsFinite(draftShape.Height) ||
                      draftShape.Width < 2 || draftShape.Height < 2))
            {
                AnnotationCanvas.Children.Remove(draftShape);
            }
            else if (_activeDraftElement is FrameworkElement fe)
            {
                fe.Tag = CaptureElementMetadata(fe, _activeTool, _drawStart, e.GetPosition(AnnotationCanvas));
                PushAddUndo(_activeDraftElement);
            }
        }

        _activeDraftElement = null;
        _activePolyline = null;
        UpdateHistoryButtons();
    }

    // --- Hide (Blur & Redact) Rendering ---

    private static int GenerateBlurSeed() => RandomNumberGenerator.GetInt32(1, int.MaxValue);

    private void CacheLoadedBitmapPixels()
    {
        if (_loadedBitmap is null)
        {
            _loadedBitmapBgra32 = null;
            return;
        }

        int w = _loadedBitmap.PixelWidth;
        int h = _loadedBitmap.PixelHeight;
        if (w <= 0 || h <= 0)
        {
            _loadedBitmapBgra32 = null;
            return;
        }

        BitmapSource bgraSource = _loadedBitmap.Format == PixelFormats.Bgra32
            ? _loadedBitmap
            : new FormatConvertedBitmap(_loadedBitmap, PixelFormats.Bgra32, null, 0);

        int stride = w * 4;
        var pixels = new byte[h * stride];
        bgraSource.CopyPixels(pixels, stride, 0);
        _loadedBitmapBgra32 = pixels;
    }

    private System.Windows.Controls.Image? CreateHideElement(AnnotationItemDto dto)
    {
        if (_loadedBitmap is null) return null;

        var bounds = HideRenderer.ComputePixelBounds(
            dto.Left, dto.Top, dto.Width, dto.Height,
            _loadedBitmap.PixelWidth, _loadedBitmap.PixelHeight);
        if (bounds.IsEmpty) return null;

        var img = new System.Windows.Controls.Image
        {
            Stretch = Stretch.Fill,
            SnapsToDevicePixels = true,
            Tag = dto
        };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(img, EdgeMode.Aliased);
        RefreshHideElement(img, dto);
        return img;
    }

    private PixelRegion GetHidePixelBounds(AnnotationItemDto dto)
    {
        if (_loadedBitmap is null) return new PixelRegion(0, 0, 0, 0);
        return HideRenderer.ComputePixelBounds(
            dto.Left, dto.Top, dto.Width, dto.Height,
            _loadedBitmap.PixelWidth, _loadedBitmap.PixelHeight);
    }

    private List<PixelRegion> CollectRedactRegions()
    {
        var regions = new List<PixelRegion>();
        if (_loadedBitmap is null) return regions;

        int imgW = _loadedBitmap.PixelWidth;
        int imgH = _loadedBitmap.PixelHeight;
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child is FrameworkElement fe &&
                fe.Tag is AnnotationItemDto dto &&
                dto.Tool == AnnotationToolType.Blur &&
                dto.HideStyle == HideStyle.Redact)
            {
                var bounds = HideRenderer.ComputePixelBounds(dto.Left, dto.Top, dto.Width, dto.Height, imgW, imgH);
                if (!bounds.IsEmpty) regions.Add(bounds);
            }
        }
        return regions;
    }

    private void RefreshAllBlurElements()
    {
        if (_loadedBitmap is null) return;
        var redacts = CollectRedactRegions();
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child is System.Windows.Controls.Image hideImg &&
                hideImg.Tag is AnnotationItemDto dto &&
                dto.Tool == AnnotationToolType.Blur &&
                dto.HideStyle == HideStyle.Blur)
            {
                RefreshHideElement(hideImg, dto, redacts);
            }
        }
    }

    private void RefreshBlursOverlapping(params PixelRegion[] changedRegions)
        => RefreshBlursOverlapping(useDragPreview: false, changedRegions);

    private void RefreshBlursOverlapping(bool useDragPreview, params PixelRegion[] changedRegions)
    {
        if (_loadedBitmap is null) return;
        var redacts = CollectRedactRegions();
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child is System.Windows.Controls.Image hideImg &&
                hideImg.Tag is AnnotationItemDto dto &&
                dto.Tool == AnnotationToolType.Blur &&
                dto.HideStyle == HideStyle.Blur)
            {
                var blurBounds = GetHidePixelBounds(dto);
                if (changedRegions.Any(r => HideRenderer.Intersects(blurBounds, r)))
                {
                    RefreshHideElement(hideImg, dto, redacts, useDragPreview);
                }
            }
        }
    }

    private void RefreshHideElement(
        System.Windows.Controls.Image img,
        AnnotationItemDto dto,
        IReadOnlyList<PixelRegion>? cachedRedacts = null,
        bool useDragPreview = false)
    {
        if (_loadedBitmap is null) return;
        if (_loadedBitmapBgra32 is null) CacheLoadedBitmapPixels();

        int imgW = _loadedBitmap.PixelWidth;
        int imgH = _loadedBitmap.PixelHeight;
        var bounds = HideRenderer.ComputePixelBounds(dto.Left, dto.Top, dto.Width, dto.Height, imgW, imgH);

        Canvas.SetLeft(img, bounds.X);
        Canvas.SetTop(img, bounds.Y);
        img.Width = bounds.Width;
        img.Height = bounds.Height;

        if (bounds.IsEmpty)
        {
            img.Source = null;
            return;
        }

        byte[] rendered;
        int outW = bounds.Width;
        int outH = bounds.Height;
        if (dto.HideStyle == HideStyle.Redact)
        {
            rendered = HideRenderer.RenderRedactBgra32(bounds.Width, bounds.Height);
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        }
        else
        {
            int strength = dto.BlurStrength <= 0
                ? HideRenderer.DefaultBlurStrength
                : Math.Clamp(dto.BlurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
            dto.BlurStrength = strength;

            var redacts = cachedRedacts ?? CollectRedactRegions();
            if (_loadedBitmapBgra32 is null)
            {
                rendered = HideRenderer.RenderRedactBgra32(bounds.Width, bounds.Height);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            }
            else if (useDragPreview)
            {
                (rendered, outW, outH) = HideRenderer.RenderBlurPreviewWithRedactsBgra32(
                    _loadedBitmapBgra32, imgW, imgH, bounds, redacts, strength, dto.BlurSeed);
                RenderOptions.SetBitmapScalingMode(
                    img,
                    outW == bounds.Width && outH == bounds.Height
                        ? BitmapScalingMode.NearestNeighbor
                        : BitmapScalingMode.Linear);
            }
            else
            {
                rendered = HideRenderer.RenderBlurWithRedactsBgra32(
                    _loadedBitmapBgra32, imgW, imgH, bounds, redacts, strength, dto.BlurSeed);
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            }
        }

        var wb = new WriteableBitmap(outW, outH, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, outW, outH), rendered, outW * 4, 0);
        wb.Freeze();
        img.Source = wb;
    }

    // --- Inline Text Marks ---

    private TextBox CreateInlineTextBox(
        Point pos,
        string initialText,
        Color color,
        double fontSize,
        bool startEditing)
    {
        var dto = new AnnotationItemDto
        {
            Tool = AnnotationToolType.Text,
            ColorHex = ColorToHex(color),
            FontSize = fontSize,
            Left = pos.X,
            Top = pos.Y,
            Text = initialText
        };

        var tb = new TextBox
        {
            Text = initialText,
            Foreground = new SolidColorBrush(color),
            CaretBrush = new SolidColorBrush(color),
            Background = startEditing ? new SolidColorBrush(Color.FromArgb(95, 15, 23, 42)) : Brushes.Transparent,
            BorderThickness = new Thickness(startEditing ? 1.5 : 0),
            FontSize = Math.Clamp(double.IsNaN(fontSize) ? 18 : fontSize, 8, 96),
            FontWeight = FontWeights.SemiBold,
            AcceptsReturn = true,
            MinWidth = 80,
            MinHeight = 28,
            Padding = new Thickness(5, 2, 5, 2),
            IsReadOnly = !startEditing,
            Focusable = startEditing,
            Cursor = startEditing ? System.Windows.Input.Cursors.IBeam : System.Windows.Input.Cursors.SizeAll,
            Tag = dto
        };
        tb.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "AccentBrush");

        void EnterEditMode(bool isNew)
        {
            _editingTextBox = tb;
            _textBeforeEdit = tb.Text;
            _editingTextBoxIsNew = isNew;
            tb.IsReadOnly = false;
            tb.Focusable = true;
            tb.Cursor = System.Windows.Input.Cursors.IBeam;
            tb.Background = new SolidColorBrush(Color.FromArgb(95, 15, 23, 42));
            tb.BorderThickness = new Thickness(1.5);
            tb.Dispatcher.InvokeAsync(() =>
            {
                tb.Focus();
                Keyboard.Focus(tb);
            }, DispatcherPriority.Input);
        }

        tb.PreviewMouseLeftButtonDown += (s, args) =>
        {
            if (_activeTool == AnnotationToolType.Text)
            {
                if (tb.IsReadOnly)
                {
                    EnterEditMode(isNew: false);
                    args.Handled = true;
                }
                return;
            }

            if (_activeTool != AnnotationToolType.Select) return;

            if (args.ClickCount == 2)
            {
                EnterEditMode(isNew: false);
                tb.SelectAll();
                args.Handled = true;
                return;
            }

            if (tb.IsReadOnly)
            {
                SelectElement(tb);
                _dragElementStart = args.GetPosition(AnnotationCanvas);
                _dragMoveElement = tb;
                _dragMoveTotalDx = 0;
                _dragMoveTotalDy = 0;
                AnnotationCanvas.CaptureMouse();
                args.Handled = true;
            }
        };

        tb.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape || (args.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) != 0))
            {
                Keyboard.ClearFocus();
                Focus();
                args.Handled = true;
            }
        };

        tb.TextChanged += (_, _) => dto.Text = tb.Text;

        tb.LostFocus += (_, _) =>
        {
            if (!tb.IsLoaded) return;
            CommitTextEdit(tb);
        };

        Canvas.SetLeft(tb, pos.X);
        Canvas.SetTop(tb, pos.Y);

        if (startEditing)
        {
            RoutedEventHandler? onFirstLoaded = null;
            onFirstLoaded = (_, _) =>
            {
                tb.Loaded -= onFirstLoaded;
                EnterEditMode(isNew: true);
            };
            tb.Loaded += onFirstLoaded;
            InsertAnnotationAt(tb, GetAnnotationCount());
        }

        return tb;
    }

    private void CommitTextEdit(TextBox tb)
    {
        bool wasTracked = ReferenceEquals(_editingTextBox, tb);
        bool wasNew = wasTracked && _editingTextBoxIsNew;
        string beforeText = wasTracked ? _textBeforeEdit : tb.Text;
        if (wasTracked)
        {
            _editingTextBox = null;
            _editingTextBoxIsNew = false;
        }

        tb.IsReadOnly = true;
        tb.Focusable = false;
        tb.Cursor = System.Windows.Input.Cursors.SizeAll;
        tb.Background = Brushes.Transparent;

        if (string.IsNullOrWhiteSpace(tb.Text))
        {
            int idx = GetAnnotationIndex(tb);
            if (!wasNew && wasTracked && idx >= 0 && tb.Tag is AnnotationItemDto dto)
            {
                tb.Text = beforeText;
                dto.Text = beforeText;
                tb.BorderThickness = new Thickness(0);
                RemoveAnnotationElement(tb);
                _history.Push(new DeleteMarkAction<UIElement>(tb, idx, InsertAnnotationAt, RemoveAnnotationElement));
            }
            else
            {
                RemoveAnnotationElement(tb);
            }
            UpdateHistoryButtons();
            return;
        }

        tb.BorderThickness = new Thickness(0);
        if (tb.Tag is AnnotationItemDto tbDto)
        {
            tbDto.Text = tb.Text;
        }

        if (wasTracked)
        {
            if (wasNew)
            {
                PushAddUndo(tb);
            }
            else if (!string.Equals(beforeText, tb.Text, StringComparison.Ordinal))
            {
                _history.Push(new EditTextAction<UIElement>(tb, beforeText, tb.Text, ApplyTextFromHistory));
            }
        }

        UpdateSelectionOutline();
        UpdateHistoryButtons();
    }

    // --- Serialization & Persistence ---

    private static string ColorToHex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static double FiniteOrZero(double value, double fallback = 0) => double.IsFinite(value) ? value : fallback;

    private AnnotationItemDto CaptureElementMetadata(FrameworkElement fe, AnnotationToolType tool, Point start, Point end)
    {
        var dto = new AnnotationItemDto
        {
            Tool = tool,
            ColorHex = ColorToHex(_activeColor),
            StrokeWidth = _strokeWidth,
            FontSize = _fontSize
        };

        switch (tool)
        {
            case AnnotationToolType.Arrow:
                dto.X1 = start.X;
                dto.Y1 = start.Y;
                dto.X2 = end.X;
                dto.Y2 = end.Y;
                break;

            case AnnotationToolType.Line when fe is Line l:
                dto.X1 = l.X1;
                dto.Y1 = l.Y1;
                dto.X2 = l.X2;
                dto.Y2 = l.Y2;
                break;

            case AnnotationToolType.Rectangle or AnnotationToolType.Ellipse when fe is Shape s:
                dto.Left = FiniteOrZero(Canvas.GetLeft(s));
                dto.Top = FiniteOrZero(Canvas.GetTop(s));
                dto.Width = FiniteOrZero(s.Width);
                dto.Height = FiniteOrZero(s.Height);
                dto.IsFilled = _fillShapes;
                break;

            case AnnotationToolType.Pen or AnnotationToolType.Highlighter when fe is Polyline p:
                dto.Points = p.Points.Select(pt => new AnnotationPointDto { X = pt.X, Y = pt.Y }).ToList();
                break;
        }

        return dto;
    }

    private List<AnnotationItemDto> SerializeCanvasAnnotations()
    {
        var list = new List<AnnotationItemDto>();

        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child == _selectionCornersControl) continue;
            if (child is not FrameworkElement fe || fe.Tag is not AnnotationItemDto dto) continue;

            if (fe is Line l)
            {
                dto.X1 = l.X1;
                dto.Y1 = l.Y1;
                dto.X2 = l.X2;
                dto.Y2 = l.Y2;
            }
            else if (fe is Polyline p)
            {
                dto.Points = p.Points.Select(pt => new AnnotationPointDto { X = pt.X, Y = pt.Y }).ToList();
            }
            else if (fe is System.Windows.Shapes.Path path)
            {
                if (path.RenderTransform is TranslateTransform tt)
                {
                    dto.TranslateX = tt.X;
                    dto.TranslateY = tt.Y;
                }
            }
            else if (dto.Tool == AnnotationToolType.Blur)
            {
                dto.Left = FiniteOrZero(dto.Left);
                dto.Top = FiniteOrZero(dto.Top);
                dto.Width = FiniteOrZero(dto.Width);
                dto.Height = FiniteOrZero(dto.Height);
                dto.BlurStrength = dto.BlurStrength <= 0
                    ? HideRenderer.DefaultBlurStrength
                    : Math.Clamp(dto.BlurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
            }
            else
            {
                dto.Left = FiniteOrZero(Canvas.GetLeft(fe));
                dto.Top = FiniteOrZero(Canvas.GetTop(fe));

                if (fe is TextBox tb)
                {
                    if (string.IsNullOrWhiteSpace(tb.Text)) continue;
                    dto.Text = tb.Text;
                }
                else
                {
                    dto.Width = FiniteOrZero(fe.Width);
                    dto.Height = FiniteOrZero(fe.Height);
                }
            }

            list.Add(dto);
        }

        return list;
    }

    private void LoadPersistedAnnotationsForCurrentFile()
    {
        if (string.IsNullOrWhiteSpace(_currentFilePath)) return;
        try
        {
            var doc = _annotations.LoadAnnotations(_currentFilePath);
            if (doc is null || doc.Items.Count == 0) return;

            foreach (var dto in doc.Items)
            {
                var el = RebuildElementFromDto(dto);
                if (el is not null && !AnnotationCanvas.Children.Contains(el))
                {
                    AnnotationCanvas.Children.Add(el);
                }
            }

            RefreshAllBlurElements();
        }
        catch (Exception ex)
        {
            CrashLogger.Log("LoadPersistedAnnotations", ex);
        }
    }

    private UIElement? RebuildElementFromDto(AnnotationItemDto dto)
    {
        var color = ImageHelpers.ParseHexColor(dto.ColorHex, Color.FromRgb(255, 59, 48));
        var brush = new SolidColorBrush(color);
        double safeW = double.IsNaN(dto.Width) || dto.Width <= 0 ? 1 : dto.Width;
        double safeH = double.IsNaN(dto.Height) || dto.Height <= 0 ? 1 : dto.Height;
        double safeStroke = double.IsNaN(dto.StrokeWidth) || dto.StrokeWidth <= 0 ? 3 : dto.StrokeWidth;

        switch (dto.Tool)
        {
            case AnnotationToolType.Text:
                return CreateInlineTextBox(new Point(dto.Left, dto.Top), dto.Text, color, dto.FontSize, startEditing: false);

            case AnnotationToolType.Blur:
            {
                dto.Width = safeW;
                dto.Height = safeH;
                dto.BlurStrength = dto.BlurStrength <= 0
                    ? HideRenderer.DefaultBlurStrength
                    : Math.Clamp(dto.BlurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
                return CreateHideElement(dto);
            }

            case AnnotationToolType.Rectangle:
            {
                var r = new Rectangle
                {
                    Stroke = brush,
                    StrokeThickness = safeStroke,
                    Fill = dto.IsFilled ? brush : Brushes.Transparent,
                    Width = safeW,
                    Height = safeH,
                    Tag = dto
                };
                Canvas.SetLeft(r, dto.Left);
                Canvas.SetTop(r, dto.Top);
                return r;
            }

            case AnnotationToolType.Ellipse:
            {
                var el = new Ellipse
                {
                    Stroke = brush,
                    StrokeThickness = safeStroke,
                    Fill = dto.IsFilled ? brush : Brushes.Transparent,
                    Width = safeW,
                    Height = safeH,
                    Tag = dto
                };
                Canvas.SetLeft(el, dto.Left);
                Canvas.SetTop(el, dto.Top);
                return el;
            }

            case AnnotationToolType.Line:
                return new Line
                {
                    Stroke = brush,
                    StrokeThickness = safeStroke,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    X1 = dto.X1,
                    Y1 = dto.Y1,
                    X2 = dto.X2,
                    Y2 = dto.Y2,
                    Tag = dto
                };

            case AnnotationToolType.Arrow:
            {
                var p = new System.Windows.Shapes.Path
                {
                    Stroke = brush,
                    Fill = brush,
                    StrokeThickness = safeStroke,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Data = BuildArrowGeometry(new Point(dto.X1, dto.Y1), new Point(dto.X2, dto.Y2), safeStroke),
                    Tag = dto
                };
                if (dto.TranslateX != 0 || dto.TranslateY != 0)
                {
                    p.RenderTransform = new TranslateTransform(dto.TranslateX, dto.TranslateY);
                }
                return p;
            }

            case AnnotationToolType.Pen:
            case AnnotationToolType.Highlighter:
            {
                var poly = new Polyline
                {
                    Stroke = brush,
                    StrokeThickness = dto.Tool == AnnotationToolType.Highlighter ? safeStroke * 4.5 : safeStroke,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Opacity = dto.Tool == AnnotationToolType.Highlighter ? 0.42 : 1.0,
                    Tag = dto
                };
                foreach (var pt in dto.Points)
                {
                    poly.Points.Add(new Point(pt.X, pt.Y));
                }
                return poly;
            }

            default:
                return null;
        }
    }

    public bool PersistCurrentImageState()
    {
        if (_currentKind != MediaKind.Image || string.IsNullOrWhiteSpace(_currentFilePath) || _loadedBitmap is null)
        {
            return true;
        }

        try
        {
            if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
            {
                CommitTextEdit(_editingTextBox);
            }
            else if (Keyboard.FocusedElement is TextBox focusedTb &&
                AnnotationCanvas.Children.Contains(focusedTb))
            {
                CommitTextEdit(focusedTb);
            }

            var items = SerializeCanvasAnnotations();
            if (items.Count > 0)
            {
                RefreshAllBlurElements();

                if (_hasCroppedChanges)
                {
                    _annotations.SaveOriginalBackup(_currentFilePath, _loadedBitmap);
                }
                else
                {
                    _annotations.EnsureOriginalBackupExists(_currentFilePath);
                }

                var rtb = RenderAnnotatedBitmap();
                if (rtb is not null)
                {
                    ImageHelpers.SaveBitmapSourceAsPng(rtb, _currentFilePath);
                }
                long fileSize = File.Exists(_currentFilePath) ? new FileInfo(_currentFilePath).Length : 0;
                _annotations.SaveAnnotations(_currentFilePath, items, fileSize);
            }
            else if (_hasCroppedChanges)
            {
                ImageHelpers.SaveBitmapSourceAsPng(_loadedBitmap, _currentFilePath);
                _annotations.DeleteSidecarFiles(_currentFilePath);
            }
            else if (_annotations.LoadAnnotations(_currentFilePath) is not null)
            {
                _annotations.ClearAnnotationsAndRestoreOriginal(_currentFilePath);
            }

            _hasCroppedChanges = false;
            ClearSaveError();
            return true;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("PersistCurrentImageState", ex);
            ShowSaveError($"Could not save {System.IO.Path.GetFileName(_currentFilePath)}: {ex.Message}");
            return false;
        }
    }

    private void ShowSaveError(string message)
    {
        LastSaveError = message;
        SaveErrorText.Text = message;
        SaveErrorBanner.Visibility = Visibility.Visible;
    }

    private void ClearSaveError()
    {
        LastSaveError = null;
        SaveErrorBanner.Visibility = Visibility.Collapsed;
        SaveErrorText.Text = string.Empty;
    }

    private void EnsureVisibleForSaveError()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void DismissSaveError_Click(object sender, RoutedEventArgs e) => ClearSaveError();

    private void ShowToast(string message, bool showUndo = false, int durationMs = 2200)
    {
        ToastText.Text = message;
        ToastUndoBtn.Visibility = showUndo ? Visibility.Visible : Visibility.Collapsed;
        ToastBanner.IsHitTestVisible = showUndo;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        _toastTimer.Start();
    }

    private void FlushPendingDeletes()
    {
        _pendingDeleteTimer.Stop();
        _pendingDeletes.FlushAll();
        if (ToastUndoBtn.Visibility == Visibility.Visible)
        {
            ToastBanner.Visibility = Visibility.Collapsed;
            ToastUndoBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void ToastUndo_Click(object sender, RoutedEventArgs e)
    {
        var restored = _pendingDeletes.TryUndoLast();
        if (restored is null) return;

        if (!_pendingDeletes.HasPending)
        {
            _pendingDeleteTimer.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
            ToastUndoBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            ShowToast("Deleted", showUndo: true, durationMs: (int)PendingDeleteManager.DefaultUndoWindow.TotalMilliseconds);
        }

        RefreshCarousel();
        if (_activeView == ActiveWindowView.Library)
        {
            LibraryViewHost.RefreshItems();
        }
        else if (restored.WasActiveInEditor && File.Exists(restored.FilePath))
        {
            LoadFile(restored.FilePath);
        }
    }

    public void SetActiveView(ActiveWindowView view)
    {
        if (_activeView == ActiveWindowView.Settings && view != ActiveWindowView.Settings)
        {
            SettingsViewHost.CancelListening();
        }

        _activeView = view;

        bool isEditor = view == ActiveWindowView.Editor;
        bool isLibrary = view == ActiveWindowView.Library;
        bool isSettings = view == ActiveWindowView.Settings;

        BodyGrid.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        LibraryViewHost.Visibility = isLibrary ? Visibility.Visible : Visibility.Collapsed;
        SettingsViewHost.Visibility = isSettings ? Visibility.Visible : Visibility.Collapsed;

        BackToEditorBtn.Visibility = isEditor ? Visibility.Collapsed : Visibility.Visible;
        NewPhotoBtn.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        NewVideoBtn.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        TitleFileNameText.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;

        OpenFileExplorerBtn.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        SaveCopyBtn.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        CopyPrimaryBtn.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        LibraryOpenFolderBtn.Visibility = isLibrary ? Visibility.Visible : Visibility.Collapsed;
        SettingsBtn.Visibility = isSettings ? Visibility.Collapsed : Visibility.Visible;

        if (isLibrary)
        {
            LibraryViewHost.RefreshItems();
            Title = "SnipSlate — Library";
        }
        else if (isSettings)
        {
            SettingsViewHost.ReloadFromSettings();
            Title = "SnipSlate — Settings";
        }
        else
        {
            LibraryViewHost.CancelThumbnailLoads();
            RefreshCarousel();
            Title = string.IsNullOrWhiteSpace(_currentFilePath)
                ? "SnipSlate"
                : $"SnipSlate — {System.IO.Path.GetFileName(_currentFilePath)}";
        }
    }

    public bool ShowLibraryView()
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return false;
        }
        SetActiveView(ActiveWindowView.Library);
        return true;
    }

    public bool ShowSettingsView()
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return false;
        }
        SetActiveView(ActiveWindowView.Settings);
        return true;
    }

    private void BackToEditor_Click(object sender, RoutedEventArgs e)
    {
        SetActiveView(ActiveWindowView.Editor);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        _storage.OpenScreenshotsFolderInExplorer();
    }

    // --- Selection Corners (Reusable CornerBracketOverlay) ---

    private void SelectElement(UIElement? el)
    {
        _selectedElement = el;
        UpdateSelectionOutline();
        UpdateOptionsRowUi();
    }

    private void UpdateSelectionOutline()
    {
        if (_selectionCornersControl is not null)
        {
            AnnotationCanvas.Children.Remove(_selectionCornersControl);
            _selectionCornersControl = null;
        }

        if (_selectedElement is null || !AnnotationCanvas.Children.Contains(_selectedElement))
        {
            return;
        }

        var bounds = VisualTreeHelper.GetDescendantBounds(_selectedElement);
        if (bounds.IsEmpty) return;

        var topLeft = _selectedElement.TransformToVisual(AnnotationCanvas).Transform(bounds.TopLeft);
        var bottomRight = _selectedElement.TransformToVisual(AnnotationCanvas).Transform(bounds.BottomRight);
        var rect = new Rect(topLeft, bottomRight);
        rect.Inflate(6, 6);

        _selectionCornersControl = new ContentControl
        {
            Template = (ControlTemplate)FindResource("CornerBracketOverlay"),
            Width = Math.Max(22, rect.Width),
            Height = Math.Max(22, rect.Height),
            IsHitTestVisible = false,
            Focusable = false
        };
        Canvas.SetLeft(_selectionCornersControl, rect.Left);
        Canvas.SetTop(_selectionCornersControl, rect.Top);
        AnnotationCanvas.Children.Add(_selectionCornersControl);
    }

    // --- Mark Styling & Deletion ---

    private void ApplyColorToElement(UIElement el, string hex, Color color)
    {
        if (el is FrameworkElement fe && fe.Tag is AnnotationItemDto dto)
        {
            if (dto.Tool == AnnotationToolType.Blur) return;
            dto.ColorHex = hex;
        }

        var brush = new SolidColorBrush(color);
        switch (el)
        {
            case System.Windows.Shapes.Path path:
                path.Stroke = brush;
                path.Fill = brush;
                break;
            case Shape shape:
                shape.Stroke = brush;
                if (shape is Rectangle or Ellipse &&
                    shape.Tag is AnnotationItemDto shapeDto &&
                    shapeDto.IsFilled)
                {
                    shape.Fill = brush;
                }
                break;
            case TextBox tb:
                tb.Foreground = brush;
                tb.CaretBrush = brush;
                break;
        }
    }

    private void ApplyFillToElement(UIElement el, bool isFilled)
    {
        if (el is not (Rectangle or Ellipse) ||
            el is not Shape shape ||
            shape.Tag is not AnnotationItemDto dto ||
            dto.Tool == AnnotationToolType.Blur)
        {
            return;
        }

        dto.IsFilled = isFilled;
        var color = ImageHelpers.ParseHexColor(dto.ColorHex, _activeColor);
        shape.Fill = isFilled ? new SolidColorBrush(color) : Brushes.Transparent;
        UpdateSelectionOutline();
    }

    private void ApplyStrokeWidthToElement(UIElement el, double width)
    {
        if (el is FrameworkElement fe && fe.Tag is AnnotationItemDto dto)
        {
            if (dto.Tool == AnnotationToolType.Blur) return;
            dto.StrokeWidth = width;
            if (dto.Tool == AnnotationToolType.Arrow && el is System.Windows.Shapes.Path arrowPath)
            {
                arrowPath.StrokeThickness = width;
                arrowPath.Data = BuildArrowGeometry(new Point(dto.X1, dto.Y1), new Point(dto.X2, dto.Y2), width);
                UpdateSelectionOutline();
                return;
            }
            if (dto.Tool == AnnotationToolType.Highlighter && el is Polyline hPoly)
            {
                hPoly.StrokeThickness = width * 4.5;
                return;
            }
        }

        if (el is Shape shape)
        {
            shape.StrokeThickness = width;
            UpdateSelectionOutline();
        }
    }

    private void DeleteSelectedAnnotation()
    {
        if (_selectedElement is null) return;
        var target = _selectedElement;
        int idx = GetAnnotationIndex(target);
        if (idx < 0) return;

        bool involvesHide = IsHideElement(target);
        RemoveAnnotationElement(target);
        _history.Push(new DeleteMarkAction<UIElement>(
            target, idx, InsertAnnotationAt, RemoveAnnotationElement, involvesHide));

        if (involvesHide)
        {
            PersistCurrentImageState();
        }
        UpdateHistoryButtons();
    }

    private void DeleteSelectedAnnotation_Click(object sender, RoutedEventArgs e) => DeleteSelectedAnnotation();

    private static Geometry BuildArrowGeometry(Point start, Point end, double strokeWidth)
    {
        var group = new GeometryGroup();
        group.Children.Add(new LineGeometry(start, end));

        Vector dir = end - start;
        if (dir.Length > 2)
        {
            dir.Normalize();
            Vector perp = new(-dir.Y, dir.X);
            double headLen = Math.Max(12, strokeWidth * 4.0);
            double headWidth = Math.Max(7, strokeWidth * 2.2);

            Point tip = end;
            Point left = end - dir * headLen + perp * headWidth;
            Point right = end - dir * headLen - perp * headWidth;

            var fig = new PathFigure { StartPoint = tip, IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment(left, true));
            fig.Segments.Add(new LineSegment(right, true));
            var head = new PathGeometry();
            head.Figures.Add(fig);
            group.Children.Add(head);
        }

        return group;
    }

    private UIElement? FindTopAnnotationAt(Point pt)
    {
        var hit = VisualTreeHelper.HitTest(AnnotationCanvas, pt)?.VisualHit;
        while (hit is not null && hit != AnnotationCanvas)
        {
            if (hit is UIElement el && el != _selectionCornersControl && AnnotationCanvas.Children.Contains(el))
            {
                return el;
            }
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }

    private void MoveAnnotationElement(UIElement el, double dx, double dy)
    {
        if (el is Line line)
        {
            line.X1 += dx;
            line.Y1 += dy;
            line.X2 += dx;
            line.Y2 += dy;
            if (line.Tag is AnnotationItemDto lineDto)
            {
                lineDto.X1 = line.X1;
                lineDto.Y1 = line.Y1;
                lineDto.X2 = line.X2;
                lineDto.Y2 = line.Y2;
            }
            return;
        }

        if (el is Polyline poly)
        {
            for (int i = 0; i < poly.Points.Count; i++)
            {
                poly.Points[i] = new Point(poly.Points[i].X + dx, poly.Points[i].Y + dy);
            }
            return;
        }

        if (el is System.Windows.Shapes.Path path)
        {
            if (path.RenderTransform is TranslateTransform tt)
            {
                tt.X += dx;
                tt.Y += dy;
            }
            else
            {
                path.RenderTransform = new TranslateTransform(dx, dy);
            }
            if (path.Tag is AnnotationItemDto pathDto && path.RenderTransform is TranslateTransform t)
            {
                pathDto.TranslateX = t.X;
                pathDto.TranslateY = t.Y;
            }
            return;
        }

        if (el is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto hideDto &&
            hideDto.Tool == AnnotationToolType.Blur)
        {
            hideDto.Left += dx;
            hideDto.Top += dy;
            if (_loadedBitmap is not null)
            {
                var bounds = HideRenderer.ComputePixelBounds(
                    hideDto.Left, hideDto.Top, hideDto.Width, hideDto.Height,
                    _loadedBitmap.PixelWidth, _loadedBitmap.PixelHeight);
                Canvas.SetLeft(hideImg, bounds.X);
                Canvas.SetTop(hideImg, bounds.Y);
                hideImg.Width = bounds.Width;
                hideImg.Height = bounds.Height;
            }
            return;
        }

        double left = Canvas.GetLeft(el);
        double top = Canvas.GetTop(el);
        double newLeft = (double.IsNaN(left) ? 0 : left) + dx;
        double newTop = (double.IsNaN(top) ? 0 : top) + dy;
        Canvas.SetLeft(el, newLeft);
        Canvas.SetTop(el, newTop);

        if (el is FrameworkElement fe && fe.Tag is AnnotationItemDto feDto)
        {
            feDto.Left = newLeft;
            feDto.Top = newTop;
        }
    }

    // --- Undo / Redo History ---

    private static bool IsHideElement(UIElement el)
        => el is FrameworkElement fe && fe.Tag is AnnotationItemDto dto && dto.Tool == AnnotationToolType.Blur;

    private int GetAnnotationCount()
    {
        int count = AnnotationCanvas.Children.Count;
        if (_selectionCornersControl is not null && AnnotationCanvas.Children.Contains(_selectionCornersControl))
        {
            count--;
        }
        return Math.Max(0, count);
    }

    private int GetAnnotationIndex(UIElement el)
    {
        int idx = 0;
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child == _selectionCornersControl) continue;
            if (ReferenceEquals(child, el)) return idx;
            idx++;
        }
        return -1;
    }

    private List<UIElement> GetAnnotationList()
    {
        var list = new List<UIElement>();
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child == _selectionCornersControl) continue;
            list.Add(child);
        }
        return list;
    }

    private void InsertAnnotationAt(UIElement el, int index)
    {
        if (AnnotationCanvas.Children.Contains(el)) return;
        int maxIdx = GetAnnotationCount();
        int clamped = Math.Clamp(index, 0, maxIdx);
        AnnotationCanvas.Children.Insert(clamped, el);
        if (el is FrameworkElement fe &&
            fe.Tag is AnnotationItemDto dto &&
            dto.Tool == AnnotationToolType.Blur)
        {
            if (dto.HideStyle == HideStyle.Redact)
            {
                RefreshBlursOverlapping(GetHidePixelBounds(dto));
            }
            else if (el is System.Windows.Controls.Image blurImg)
            {
                RefreshHideElement(blurImg, dto);
            }
        }
        UpdateSelectionOutline();
        UpdateHistoryButtons();
    }

    private void RemoveAnnotationElement(UIElement el)
    {
        bool wasRedact = el is FrameworkElement fe &&
                         fe.Tag is AnnotationItemDto dto &&
                         dto.Tool == AnnotationToolType.Blur &&
                         dto.HideStyle == HideStyle.Redact;
        PixelRegion removedBounds = wasRedact && el is FrameworkElement rfe && rfe.Tag is AnnotationItemDto rdto
            ? GetHidePixelBounds(rdto)
            : default;

        AnnotationCanvas.Children.Remove(el);
        if (ReferenceEquals(_selectedElement, el))
        {
            SelectElement(null);
        }
        if (wasRedact)
        {
            RefreshBlursOverlapping(removedBounds);
        }
        UpdateHistoryButtons();
    }

    private MarkStyleSnapshot? CaptureStyleSnapshot(UIElement el)
    {
        if (el is not FrameworkElement fe || fe.Tag is not AnnotationItemDto dto) return null;
        return new MarkStyleSnapshot(
            dto.ColorHex,
            dto.StrokeWidth,
            dto.FontSize,
            dto.IsFilled,
            dto.HideStyle,
            dto.BlurStrength,
            dto.BlurSeed);
    }

    private void ApplyStyleSnapshot(UIElement el, MarkStyleSnapshot snap)
    {
        if (el is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto hideDto &&
            hideDto.Tool == AnnotationToolType.Blur)
        {
            bool wasRedact = hideDto.HideStyle == HideStyle.Redact;
            hideDto.HideStyle = snap.HideStyle;
            hideDto.BlurStrength = snap.BlurStrength;
            hideDto.BlurSeed = snap.BlurSeed;
            RefreshHideElement(hideImg, hideDto);
            if (wasRedact || hideDto.HideStyle == HideStyle.Redact)
            {
                RefreshBlursOverlapping(GetHidePixelBounds(hideDto));
            }
            UpdateSelectionOutline();
            UpdateOptionsRowUi();
            return;
        }

        var color = ImageHelpers.ParseHexColor(snap.ColorHex, _activeColor);
        ApplyColorToElement(el, snap.ColorHex, color);
        ApplyFillToElement(el, snap.IsFilled);
        ApplyStrokeWidthToElement(el, snap.StrokeWidth);

        if (el is TextBox tb && tb.Tag is AnnotationItemDto dto)
        {
            tb.FontSize = snap.FontSize;
            dto.FontSize = snap.FontSize;
        }

        UpdateSelectionOutline();
        UpdateOptionsRowUi();
    }

    private void ApplyTextFromHistory(UIElement el, string text)
    {
        if (el is TextBox tb)
        {
            tb.Text = text;
            if (tb.Tag is AnnotationItemDto dto) dto.Text = text;
            UpdateSelectionOutline();
        }
    }

    private void ApplyMoveDeltaFromHistory(UIElement el, double dx, double dy)
    {
        PixelRegion oldBounds = el is FrameworkElement fe &&
                                fe.Tag is AnnotationItemDto d &&
                                d.Tool == AnnotationToolType.Blur
            ? GetHidePixelBounds(d)
            : default;

        MoveAnnotationElement(el, dx, dy);
        if (el is System.Windows.Controls.Image hideImg &&
            hideImg.Tag is AnnotationItemDto hideDto &&
            hideDto.Tool == AnnotationToolType.Blur)
        {
            RefreshHideElement(hideImg, hideDto);
            if (hideDto.HideStyle == HideStyle.Redact)
            {
                RefreshBlursOverlapping(oldBounds, GetHidePixelBounds(hideDto));
            }
        }
        UpdateSelectionOutline();
    }

    private void ApplyCropBitmapFromHistory(BitmapSource bitmap, int shiftX, int shiftY)
    {
        if (_isCropMode) ExitCropMode(restoreActiveTool: false);
        ApplyBaseBitmap(bitmap, shiftX, shiftY);
        _hasCroppedChanges = true;
    }

    private void PushAddUndo(UIElement el)
    {
        int idx = GetAnnotationIndex(el);
        if (idx < 0) idx = GetAnnotationCount();
        _history.Push(new AddMarkAction<UIElement>(
            el, idx, InsertAnnotationAt, RemoveAnnotationElement, IsHideElement(el)));
    }

    private void UpdateHistoryButtons()
    {
        if (UndoBtn is not null) UndoBtn.IsEnabled = _history.CanUndo;
        if (RedoBtn is not null) RedoBtn.IsEnabled = _history.CanRedo;
        if (ClearBtn is not null) ClearBtn.IsEnabled = GetAnnotationCount() > 0;
    }

    private void ClearAnnotationCanvas()
    {
        _editingTextBox = null;
        _editingTextBoxIsNew = false;
        _dragMoveElement = null;
        _isSliderGestureActive = false;
        _sliderGestureElement = null;
        _sliderGestureBefore = null;
        AnnotationCanvas.Children.Clear();
        _history.Clear();
        _selectionCornersControl = null;
        SelectElement(null);
        UpdateHistoryButtons();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
        {
            CommitTextEdit(_editingTextBox);
        }
        var action = _history.Undo();
        if (action is not null && action.InvolvesHideMark)
        {
            PersistCurrentImageState();
        }
        UpdateHistoryButtons();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
        {
            CommitTextEdit(_editingTextBox);
        }
        var action = _history.Redo();
        if (action is not null && action.InvolvesHideMark)
        {
            PersistCurrentImageState();
        }
        UpdateHistoryButtons();
    }

    private void ClearAnnotations_Click(object sender, RoutedEventArgs e)
    {
        if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
        {
            CommitTextEdit(_editingTextBox);
        }

        var snapshot = GetAnnotationList();
        if (snapshot.Count == 0) return;

        bool hadHide = snapshot.Any(IsHideElement);
        foreach (var el in snapshot)
        {
            AnnotationCanvas.Children.Remove(el);
        }
        SelectElement(null);

        _history.Push(new ClearMarksAction<UIElement>(
            snapshot, InsertAnnotationAt, RemoveAnnotationElement, hadHide));

        if (hadHide)
        {
            PersistCurrentImageState();
        }
        UpdateHistoryButtons();
    }

    // --- Interactive Crop (options integrated into options row; keeps 8 handles, Enter, Esc) ---

    private void ToolCrop_Click(object sender, RoutedEventArgs e)
    {
        if (_isCropMode)
        {
            ExitCropMode();
        }
        else
        {
            EnterCropMode();
        }
    }

    private void EnterCropMode()
    {
        if (_loadedBitmap is null || _currentKind != MediaKind.Image)
        {
            ToolCrop.IsChecked = false;
            return;
        }

        _isCropMode = true;
        if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
        {
            CommitTextEdit(_editingTextBox);
        }
        SelectElement(null);

        foreach (var btn in _toolButtons)
        {
            btn.IsChecked = btn == ToolCrop;
        }

        _cropRect = new Rect(0, 0, _loadedBitmap.PixelWidth, _loadedBitmap.PixelHeight);
        CropOverlayCanvas.Width = _loadedBitmap.PixelWidth;
        CropOverlayCanvas.Height = _loadedBitmap.PixelHeight;
        CropOverlayCanvas.Visibility = Visibility.Visible;
        UpdateOptionsRowUi();
        RenderCropOverlay();
    }

    private void ExitCropMode(bool restoreActiveTool = true)
    {
        _isCropMode = false;
        _activeCropHandle = CropDragHandle.None;
        if (CropOverlayCanvas.IsMouseCaptured) CropOverlayCanvas.ReleaseMouseCapture();
        CropOverlayCanvas.Visibility = Visibility.Collapsed;
        CropOverlayCanvas.Children.Clear();
        ToolCrop.IsChecked = false;

        if (restoreActiveTool)
        {
            SetActiveTool(_activeTool);
        }
        else
        {
            UpdateOptionsRowUi();
        }
    }

    private void RenderCropOverlay()
    {
        if (_loadedBitmap is null || !_isCropMode) return;
        CropOverlayCanvas.Children.Clear();

        double imgW = _loadedBitmap.PixelWidth;
        double imgH = _loadedBitmap.PixelHeight;

        var fullRect = new RectangleGeometry(new Rect(0, 0, imgW, imgH));
        var innerRect = new RectangleGeometry(_cropRect);
        var maskGeo = new CombinedGeometry(GeometryCombineMode.Exclude, fullRect, innerRect);
        CropOverlayCanvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = maskGeo,
            Fill = new SolidColorBrush(Color.FromArgb(158, 10, 13, 20)),
            IsHitTestVisible = false
        });

        double zoom = Math.Max(0.1, CanvasZoomTransform.ScaleX);
        double borderThickness = Math.Clamp(1.5 / zoom, 1.0, 6.0);
        var borderRect = new Rectangle
        {
            Width = _cropRect.Width,
            Height = _cropRect.Height,
            StrokeThickness = borderThickness,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        borderRect.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Canvas.SetLeft(borderRect, _cropRect.Left);
        Canvas.SetTop(borderRect, _cropRect.Top);
        CropOverlayCanvas.Children.Add(borderRect);

        double handleSize = Math.Clamp(12.0 / zoom, 8.0, 44.0);
        double half = handleSize / 2.0;
        double stroke = Math.Clamp(1.5 / zoom, 1.0, 6.0);

        AddCropHandle(CropDragHandle.TopLeft, _cropRect.Left - half, _cropRect.Top - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNWSE);
        AddCropHandle(CropDragHandle.Top, _cropRect.Left + _cropRect.Width / 2.0 - half, _cropRect.Top - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNS);
        AddCropHandle(CropDragHandle.TopRight, _cropRect.Right - half, _cropRect.Top - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNESW);
        AddCropHandle(CropDragHandle.Right, _cropRect.Right - half, _cropRect.Top + _cropRect.Height / 2.0 - half, handleSize, stroke, System.Windows.Input.Cursors.SizeWE);
        AddCropHandle(CropDragHandle.BottomRight, _cropRect.Right - half, _cropRect.Bottom - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNWSE);
        AddCropHandle(CropDragHandle.Bottom, _cropRect.Left + _cropRect.Width / 2.0 - half, _cropRect.Bottom - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNS);
        AddCropHandle(CropDragHandle.BottomLeft, _cropRect.Left - half, _cropRect.Bottom - half, handleSize, stroke, System.Windows.Input.Cursors.SizeNESW);
        AddCropHandle(CropDragHandle.Left, _cropRect.Left - half, _cropRect.Top + _cropRect.Height / 2.0 - half, handleSize, stroke, System.Windows.Input.Cursors.SizeWE);

        int w = Math.Max(1, (int)Math.Round(_cropRect.Width));
        int h = Math.Max(1, (int)Math.Round(_cropRect.Height));
        CropDimensionsText.Text = $"{w} × {h}";
    }

    private void AddCropHandle(CropDragHandle handle, double left, double top, double size, double stroke, System.Windows.Input.Cursor cursor)
    {
        var rect = new Rectangle
        {
            Width = size,
            Height = size,
            StrokeThickness = stroke,
            Cursor = cursor,
            Tag = handle
        };
        rect.SetResourceReference(Shape.FillProperty, "OnAccentBrush");
        rect.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        CropOverlayCanvas.Children.Add(rect);
    }

    private void CropOverlayCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_loadedBitmap is null) return;
        var pos = e.GetPosition(CropOverlayCanvas);

        if (e.ClickCount == 2 && _cropRect.Contains(pos))
        {
            ApplyCrop();
            e.Handled = true;
            return;
        }

        if (e.OriginalSource is FrameworkElement fe && fe.Tag is CropDragHandle handle)
        {
            _activeCropHandle = handle;
        }
        else if (_cropRect.Contains(pos))
        {
            _activeCropHandle = CropDragHandle.Move;
        }
        else
        {
            _activeCropHandle = CropDragHandle.None;
            return;
        }

        _cropDragStart = pos;
        _cropStartRect = _cropRect;
        CropOverlayCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void CropOverlayCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_loadedBitmap is null) return;
        var pos = e.GetPosition(CropOverlayCanvas);

        if (_activeCropHandle == CropDragHandle.None)
        {
            CropOverlayCanvas.Cursor = _cropRect.Contains(pos)
                ? System.Windows.Input.Cursors.SizeAll
                : System.Windows.Input.Cursors.Arrow;
            return;
        }

        double imgW = _loadedBitmap.PixelWidth;
        double imgH = _loadedBitmap.PixelHeight;
        double dx = pos.X - _cropDragStart.X;
        double dy = pos.Y - _cropDragStart.Y;
        const double minSize = 10.0;

        if (_activeCropHandle == CropDragHandle.Move)
        {
            double newLeft = Math.Clamp(_cropStartRect.Left + dx, 0, Math.Max(0, imgW - _cropStartRect.Width));
            double newTop = Math.Clamp(_cropStartRect.Top + dy, 0, Math.Max(0, imgH - _cropStartRect.Height));
            _cropRect = new Rect(newLeft, newTop, _cropStartRect.Width, _cropStartRect.Height);
            RenderCropOverlay();
            return;
        }

        double left = _cropStartRect.Left;
        double top = _cropStartRect.Top;
        double right = _cropStartRect.Right;
        double bottom = _cropStartRect.Bottom;

        if (_activeCropHandle is CropDragHandle.TopLeft or CropDragHandle.Left or CropDragHandle.BottomLeft)
        {
            left = Math.Clamp(_cropStartRect.Left + dx, 0, right - minSize);
        }
        if (_activeCropHandle is CropDragHandle.TopLeft or CropDragHandle.Top or CropDragHandle.TopRight)
        {
            top = Math.Clamp(_cropStartRect.Top + dy, 0, bottom - minSize);
        }
        if (_activeCropHandle is CropDragHandle.TopRight or CropDragHandle.Right or CropDragHandle.BottomRight)
        {
            right = Math.Clamp(_cropStartRect.Right + dx, left + minSize, imgW);
        }
        if (_activeCropHandle is CropDragHandle.BottomLeft or CropDragHandle.Bottom or CropDragHandle.BottomRight)
        {
            bottom = Math.Clamp(_cropStartRect.Bottom + dy, top + minSize, imgH);
        }

        _cropRect = new Rect(left, top, Math.Max(minSize, right - left), Math.Max(minSize, bottom - top));
        RenderCropOverlay();
    }

    private void CropOverlayCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _activeCropHandle = CropDragHandle.None;
        if (CropOverlayCanvas.IsMouseCaptured) CropOverlayCanvas.ReleaseMouseCapture();
    }

    private void ApplyCrop_Click(object sender, RoutedEventArgs e) => ApplyCrop();
    private void CancelCrop_Click(object sender, RoutedEventArgs e) => ExitCropMode();

    private void ApplyCrop()
    {
        if (_loadedBitmap is null || !_isCropMode) return;

        int x = Math.Clamp((int)Math.Round(_cropRect.X), 0, _loadedBitmap.PixelWidth - 1);
        int y = Math.Clamp((int)Math.Round(_cropRect.Y), 0, _loadedBitmap.PixelHeight - 1);
        int w = Math.Clamp((int)Math.Round(_cropRect.Width), 1, _loadedBitmap.PixelWidth - x);
        int h = Math.Clamp((int)Math.Round(_cropRect.Height), 1, _loadedBitmap.PixelHeight - y);

        if (x == 0 && y == 0 && w == _loadedBitmap.PixelWidth && h == _loadedBitmap.PixelHeight)
        {
            ExitCropMode();
            return;
        }

        var oldBitmap = _loadedBitmap;
        var cropped = new CroppedBitmap(oldBitmap, new Int32Rect(x, y, w, h));
        var wb = new WriteableBitmap(cropped);
        wb.Freeze();
        var materialized = ImageHelpers.NormalizeTo96Dpi(wb);

        bool hadHide = GetAnnotationList().Any(IsHideElement);
        _history.Push(new CropImageAction<BitmapSource>(
            oldBitmap, materialized, x, y, ApplyCropBitmapFromHistory, hadHide));

        _hasCroppedChanges = true;
        ExitCropMode();
        ApplyBaseBitmap(materialized, -x, -y);
        if (hadHide)
        {
            PersistCurrentImageState();
        }
    }

    private void ApplyBaseBitmap(BitmapSource bitmap, int shiftX, int shiftY)
    {
        _loadedBitmap = ImageHelpers.NormalizeTo96Dpi(bitmap);
        CacheLoadedBitmapPixels();
        BaseImage.Source = _loadedBitmap;
        BaseImage.Width = _loadedBitmap.PixelWidth;
        BaseImage.Height = _loadedBitmap.PixelHeight;
        AnnotationSurface.Width = _loadedBitmap.PixelWidth;
        AnnotationSurface.Height = _loadedBitmap.PixelHeight;
        AnnotationCanvas.Width = _loadedBitmap.PixelWidth;
        AnnotationCanvas.Height = _loadedBitmap.PixelHeight;

        BaseImage.InvalidateMeasure();
        AnnotationSurface.InvalidateMeasure();
        AnnotationSurface.InvalidateArrange();
        (AnnotationSurface.Parent as UIElement)?.InvalidateMeasure();

        if (shiftX != 0 || shiftY != 0)
        {
            foreach (UIElement child in AnnotationCanvas.Children)
            {
                if (child == _selectionCornersControl) continue;
                MoveAnnotationElement(child, shiftX, shiftY);
            }
        }

        var redacts = CollectRedactRegions();
        foreach (UIElement child in AnnotationCanvas.Children)
        {
            if (child is System.Windows.Controls.Image hideImg &&
                hideImg.Tag is AnnotationItemDto hideDto &&
                hideDto.Tool == AnnotationToolType.Blur)
            {
                RefreshHideElement(hideImg, hideDto, redacts);
            }
        }

        UpdateSelectionOutline();
        ZoomDimsText.Text = $"{_loadedBitmap.PixelWidth} × {_loadedBitmap.PixelHeight}";
        if (_isZoomFitted)
        {
            Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
        }
    }

    // --- Export / Clipboard / Explorer ---

    private RenderTargetBitmap? RenderAnnotatedBitmap()
    {
        if (_loadedBitmap is null) return null;

        int w = _loadedBitmap.PixelWidth;
        int h = _loadedBitmap.PixelHeight;
        if (w <= 0 || h <= 0) return null;

        bool hadSelectionCorners = _selectionCornersControl is not null &&
                                   AnnotationCanvas.Children.Contains(_selectionCornersControl);
        if (hadSelectionCorners)
        {
            _selectionCornersControl!.Visibility = Visibility.Collapsed;
        }

        bool hadCropOverlay = CropOverlayCanvas.Visibility == Visibility.Visible;
        if (hadCropOverlay)
        {
            CropOverlayCanvas.Visibility = Visibility.Collapsed;
        }

        try
        {
            var originalTransform = AnnotationSurface.LayoutTransform;
            AnnotationSurface.LayoutTransform = Transform.Identity;
            AnnotationSurface.Measure(new Size(w, h));
            AnnotationSurface.Arrange(new Rect(0, 0, w, h));
            AnnotationSurface.UpdateLayout();

            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(AnnotationSurface);

            AnnotationSurface.LayoutTransform = originalTransform;
            AnnotationSurface.InvalidateMeasure();
            AnnotationSurface.InvalidateArrange();
            (AnnotationSurface.Parent as UIElement)?.InvalidateMeasure();
            ImageScrollViewer.InvalidateScrollInfo();
            AnnotationSurface.UpdateLayout();
            return rtb;
        }
        finally
        {
            if (hadSelectionCorners)
            {
                _selectionCornersControl!.Visibility = Visibility.Visible;
            }
            if (hadCropOverlay)
            {
                CropOverlayCanvas.Visibility = Visibility.Visible;
            }
        }
    }

    private void CopyPrimaryMedia()
    {
        if (_currentKind == MediaKind.Video)
        {
            if (string.IsNullOrWhiteSpace(_currentFilePath) || !File.Exists(_currentFilePath)) return;
            var list = new System.Collections.Specialized.StringCollection { _currentFilePath };
            Clipboard.SetFileDropList(list);
            ShowToast("Video copied");
            return;
        }

        if (_currentKind != MediaKind.Image) return;
        var rtb = RenderAnnotatedBitmap();
        if (rtb is null) return;

        Clipboard.SetImage(rtb);
        ShowToast(GetAnnotationCount() > 0 ? "Copied with your marks" : "Copied image");
    }

    private void SaveCurrentImage()
    {
        if (_currentKind != MediaKind.Image || string.IsNullOrWhiteSpace(_currentFilePath)) return;
        if (PersistCurrentImageState())
        {
            RefreshCarousel();
            ShowToast("Saved");
        }
    }

    private void CopyPrimary_Click(object sender, RoutedEventArgs e) => CopyPrimaryMedia();
    private void SaveImage_Click(object sender, RoutedEventArgs e) => SaveCurrentImage();

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_currentKind == MediaKind.Video && !string.IsNullOrWhiteSpace(_currentFilePath) && File.Exists(_currentFilePath))
        {
            var vidDlg = new Microsoft.Win32.SaveFileDialog
            {
                InitialDirectory = _storage.ScreenshotsDirectory,
                FileName = System.IO.Path.GetFileName(_currentFilePath),
                Filter = "MP4 Video (*.mp4)|*.mp4|All Files (*.*)|*.*"
            };
            if (vidDlg.ShowDialog() == true)
            {
                File.Copy(_currentFilePath, vidDlg.FileName, overwrite: true);
                ShowToast("Copy saved");
            }
            return;
        }

        if (_currentKind != MediaKind.Image) return;
        var rtb = RenderAnnotatedBitmap();
        if (rtb is null) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            InitialDirectory = _storage.ScreenshotsDirectory,
            FileName = System.IO.Path.GetFileNameWithoutExtension(_currentFilePath ?? "capture") + "_copy.png",
            Filter = "PNG Image (*.png)|*.png"
        };

        if (dlg.ShowDialog() == true)
        {
            ImageHelpers.SaveBitmapSourceAsPng(rtb, dlg.FileName);
            ShowToast("Copy saved");
            LoadFile(dlg.FileName);
        }
    }

    private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        if (!string.IsNullOrWhiteSpace(_currentFilePath))
        {
            _storage.OpenFileSelectedInExplorer(_currentFilePath);
        }
        else
        {
            _storage.OpenScreenshotsFolderInExplorer();
        }
    }

    private void DeleteCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentFilePath))
        {
            DeleteCaptureFile(_currentFilePath);
        }
    }

    private void DeleteCaptureFile(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath) || _pendingDeletes.IsPending(targetPath))
        {
            return;
        }

        bool isActive = string.Equals(targetPath, _currentFilePath, StringComparison.OrdinalIgnoreCase);
        if (isActive)
        {
            if (_isCropMode) ExitCropMode(restoreActiveTool: false);
            _hasCroppedChanges = false;
            StopVideoPlayback();
            _currentFilePath = null;
            _currentKind = null;
            _loadedBitmap = null;
            _loadedBitmapBgra32 = null;
            BaseImage.Source = null;
            ClearAnnotationCanvas();
        }

        // Touch nothing on disk until the 6-second undo window expires (or window closes to tray / app exits)
        _pendingDeletes.QueueDelete(targetPath, wasActiveInEditor: isActive);
        _pendingDeleteTimer.Start();
        ShowToast("Deleted", showUndo: true, durationMs: (int)PendingDeleteManager.DefaultUndoWindow.TotalMilliseconds);

        if (isActive)
        {
            var next = _storage.GetRecentItems()
                .FirstOrDefault(i => !_pendingDeletes.IsPending(i.FilePath));
            if (next is not null)
            {
                if (_activeView == ActiveWindowView.Editor)
                {
                    LoadFile(next.FilePath);
                }
                else
                {
                    var prevView = _activeView;
                    LoadFile(next.FilePath);
                    SetActiveView(prevView);
                }
            }
            else
            {
                ImageScrollViewer.Visibility = Visibility.Collapsed;
                VideoPlayerPanel.Visibility = Visibility.Collapsed;
                EmptyStatePanel.Visibility = Visibility.Visible;
                TitleFileNameText.Text = string.Empty;
                if (_activeView == ActiveWindowView.Editor)
                {
                    Title = "SnipSlate";
                }
                UpdateOptionsRowUi();
                RefreshCarousel();
            }
        }
        else
        {
            RefreshCarousel();
        }

        if (_activeView == ActiveWindowView.Library)
        {
            LibraryViewHost.RefreshItems();
        }
    }

    // --- Zoom ---

    private void SetZoom(double scale, bool isFitted)
    {
        _isZoomFitted = isFitted;
        scale = Math.Clamp(scale, 0.1, 6.0);
        CanvasZoomTransform.ScaleX = scale;
        CanvasZoomTransform.ScaleY = scale;
        ZoomPercentBtn.Content = $"{(int)Math.Round(scale * 100)}%";
        if (_isCropMode)
        {
            RenderCropOverlay();
        }
    }

    private void ImageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isZoomFitted && _loadedBitmap is not null && _currentKind == MediaKind.Image)
        {
            ZoomToFit();
        }
    }

    private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || _loadedBitmap is null)
        {
            return;
        }

        double oldScale = CanvasZoomTransform.ScaleX;
        double newScale = e.Delta > 0 ? oldScale * 1.15 : oldScale / 1.15;
        var mouseInViewport = e.GetPosition(ImageScrollViewer);

        SetZoom(newScale, isFitted: false);
        double actualNewScale = CanvasZoomTransform.ScaleX;
        double factor = actualNewScale / oldScale;

        ImageScrollViewer.UpdateLayout();
        ImageScrollViewer.ScrollToHorizontalOffset((ImageScrollViewer.HorizontalOffset + mouseInViewport.X) * factor - mouseInViewport.X);
        ImageScrollViewer.ScrollToVerticalOffset((ImageScrollViewer.VerticalOffset + mouseInViewport.Y) * factor - mouseInViewport.Y);

        e.Handled = true;
    }

    private void ZoomToFit()
    {
        if (_loadedBitmap is null) return;
        double availW = Math.Max(100, ImageScrollViewer.ViewportWidth - 48);
        double availH = Math.Max(100, ImageScrollViewer.ViewportHeight - 48);
        double fit = Math.Min(1.0, Math.Min(availW / _loadedBitmap.PixelWidth, availH / _loadedBitmap.PixelHeight));
        SetZoom(fit, isFitted: true);
    }

    private void ZoomFit_Click(object sender, RoutedEventArgs e) => ZoomToFit();
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1.0, isFitted: false);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(CanvasZoomTransform.ScaleX * 1.2, isFitted: false);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(CanvasZoomTransform.ScaleX / 1.2, isFitted: false);

    // --- Video Playback ---

    private void StopVideoPlayback()
    {
        _videoTimer.Stop();
        _isVideoPlaying = false;
        VideoPlayerElement.Stop();
        VideoPlayerElement.Source = null;
        VideoPlayPauseBtn.Content = "Play";
        VideoSeekSlider.Value = 0;
        VideoTimeText.Text = "0:00 / 0:00";
    }

    private void VideoPlayPause_Click(object sender, RoutedEventArgs e)
    {
        if (VideoPlayerElement.Source is null) return;
        if (_isVideoPlaying)
        {
            VideoPlayerElement.Pause();
            _isVideoPlaying = false;
            VideoPlayPauseBtn.Content = "Play";
        }
        else
        {
            VideoPlayerElement.Play();
            _isVideoPlaying = true;
            VideoPlayPauseBtn.Content = "Pause";
        }
    }

    private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (VideoPlayerElement.NaturalDuration.HasTimeSpan)
        {
            var dur = VideoPlayerElement.NaturalDuration.TimeSpan;
            VideoSeekSlider.Maximum = dur.TotalSeconds;
            VideoTimeText.Text = $"0:00 / {FormatClock(dur)}";
        }
    }

    private void VideoPlayer_MediaEnded(object sender, RoutedEventArgs e)
    {
        _isVideoPlaying = false;
        VideoPlayPauseBtn.Content = "Play";
        VideoPlayerElement.Position = TimeSpan.Zero;
    }

    private void VideoTimer_Tick(object? sender, EventArgs e)
    {
        if (_isDraggingSeek || !VideoPlayerElement.NaturalDuration.HasTimeSpan) return;
        var pos = VideoPlayerElement.Position;
        var dur = VideoPlayerElement.NaturalDuration.TimeSpan;
        VideoSeekSlider.Value = pos.TotalSeconds;
        VideoTimeText.Text = $"{FormatClock(pos)} / {FormatClock(dur)}";
    }

    private static string FormatClock(TimeSpan ts)
    {
        int totalSec = Math.Max(0, (int)Math.Floor(ts.TotalSeconds));
        int hrs = totalSec / 3600;
        int mins = (totalSec % 3600) / 60;
        int secs = totalSec % 60;
        return hrs > 0 ? $"{hrs}:{mins:D2}:{secs:D2}" : $"{mins}:{secs:D2}";
    }

    private void VideoSeek_DragStart(object sender, MouseButtonEventArgs e) => _isDraggingSeek = true;

    private void VideoSeek_DragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingSeek = false;
        VideoPlayerElement.Position = TimeSpan.FromSeconds(VideoSeekSlider.Value);
    }

    // --- Navigation / Carousel / Buttons ---

    private void CarouselItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            LoadFile(path);
        }
    }

    private static string? GetCarouselPathFromMenuItem(object sender)
    {
        if (sender is System.Windows.Controls.MenuItem mi &&
            mi.Parent is System.Windows.Controls.ContextMenu cm &&
            cm.PlacementTarget is FrameworkElement fe &&
            fe.Tag is string path)
        {
            return path;
        }
        return null;
    }

    private void CarouselCopy_Click(object sender, RoutedEventArgs e)
    {
        var path = GetCarouselPathFromMenuItem(sender);
        if (!string.IsNullOrWhiteSpace(path))
        {
            CopyFileToClipboard(path);
        }
    }

    private void CopyFileToClipboard(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        if (string.Equals(path, _currentFilePath, StringComparison.OrdinalIgnoreCase))
        {
            CopyPrimaryMedia();
            return;
        }

        var item = CaptureStorageService.CreateMediaItem(path);
        if (item?.Kind == MediaKind.Image)
        {
            var bmp = ImageHelpers.LoadBitmapImageUnlocked(path);
            Clipboard.SetImage(bmp);
            ShowToast("Copied");
        }
        else
        {
            var list = new System.Collections.Specialized.StringCollection { path };
            Clipboard.SetFileDropList(list);
            ShowToast("Copied");
        }
    }

    private void CarouselSaveAs_Click(object sender, RoutedEventArgs e)
    {
        var path = GetCarouselPathFromMenuItem(sender);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        if (string.Equals(path, _currentFilePath, StringComparison.OrdinalIgnoreCase) && _currentKind == MediaKind.Image)
        {
            SaveAs_Click(sender, e);
            return;
        }

        var ext = System.IO.Path.GetExtension(path);
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            InitialDirectory = _storage.ScreenshotsDirectory,
            FileName = System.IO.Path.GetFileName(path),
            Filter = ext.Equals(".mp4", StringComparison.OrdinalIgnoreCase)
                ? "MP4 Video (*.mp4)|*.mp4|All Files (*.*)|*.*"
                : "PNG Image (*.png)|*.png|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog() == true)
        {
            File.Copy(path, dlg.FileName, overwrite: true);
            ShowToast("Copy saved");
        }
    }

    private void CarouselOpenInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        var path = GetCarouselPathFromMenuItem(sender);
        if (!string.IsNullOrWhiteSpace(path))
        {
            _storage.OpenFileSelectedInExplorer(path);
        }
    }

    private void CarouselDelete_Click(object sender, RoutedEventArgs e)
    {
        var path = GetCarouselPathFromMenuItem(sender);
        if (!string.IsNullOrWhiteSpace(path))
        {
            DeleteCaptureFile(path);
        }
    }

    private void OpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        ShowLibraryView();
    }

    private void NewPhotoBtn_Click(object sender, RoutedEventArgs e) => _triggerPhotoCapture();
    private void NewVideoBtn_Click(object sender, RoutedEventArgs e) => _triggerVideoCapture();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => ShowSettingsView();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _videoTimer.Stop();
        _toastTimer.Stop();
        _pendingDeleteTimer.Stop();
        StopVideoPlayback();
        SettingsViewHost.CancelListening();
        FlushPendingDeletes();
        LibraryViewHost.CancelThumbnailLoads();
        var cts = _thumbLoadCts;
        _thumbLoadCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
        _thumbnailCache.Dispose();
    }
}
