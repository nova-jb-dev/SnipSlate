using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SnipSlate.Helpers;
using SnipSlate.Models;
using SnipSlate.Services;
using Brushes = System.Windows.Media.Brushes;
using Clipboard = System.Windows.Clipboard;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;

namespace SnipSlate.Views;

public class CarouselCardViewModel
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required MediaKind Kind { get; init; }
    public BitmapSource? Thumbnail { get; init; }
    public bool IsSelected { get; init; }
    public Visibility ImageVisibility => Kind == MediaKind.Image ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VideoVisibility => Kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
}

public partial class EditorWindow : Window
{
    public static readonly DependencyProperty CarouselOrientationProperty =
        DependencyProperty.Register(
            nameof(CarouselOrientation),
            typeof(System.Windows.Controls.Orientation),
            typeof(EditorWindow),
            new PropertyMetadata(System.Windows.Controls.Orientation.Horizontal));

    public System.Windows.Controls.Orientation CarouselOrientation
    {
        get => (System.Windows.Controls.Orientation)GetValue(CarouselOrientationProperty);
        set => SetValue(CarouselOrientationProperty, value);
    }

    private readonly SettingsService _settings;
    private readonly CaptureStorageService _storage;
    private readonly AnnotationPersistenceService _annotations;
    private readonly Action _triggerPhotoCapture;
    private readonly Action _triggerVideoCapture;
    private readonly Action _openSettingsAction;

    private string? _currentFilePath;
    private MediaKind? _currentKind;
    private BitmapSource? _loadedBitmap;
    private byte[]? _loadedBitmapBgra32;
    private bool _hasCroppedChanges;
    public string? LastSaveError { get; private set; }
    internal string? CurrentFilePathForTesting => _currentFilePath;
    internal bool HasCroppedChangesForTesting { get => _hasCroppedChanges; set => _hasCroppedChanges = value; }
    internal bool IsSaveErrorVisibleForTesting => SaveErrorBanner.Visibility == Visibility.Visible;
    internal int AnnotationCountForTesting => GetAnnotationCount();
    internal int UndoCountForTesting => _history.UndoCount;
    internal int RedoCountForTesting => _history.RedoCount;
    internal bool IsEditingTextForTesting => _editingTextBox is not null;
    internal IReadOnlyList<UIElement> GetAnnotationsForTesting() => GetAnnotationList();

    internal System.Windows.Controls.TextBox CreateTextMarkForTesting(Point pos)
        => CreateInlineTextBox(pos, string.Empty, _activeColor, _fontSize, startEditing: true);

    internal void CommitTextEditForTesting(System.Windows.Controls.TextBox tb) => CommitTextEdit(tb);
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
    private Rectangle? _selectionOutlineRect;
    private Point _dragElementStart;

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

    private System.Windows.Controls.TextBox? _editingTextBox;
    private string _textBeforeEdit = string.Empty;
    private bool _editingTextBoxIsNew;

    // Crop mode state
    private bool _isCropMode;
    private Rect _cropRect;
    private CropDragHandle _activeCropHandle = CropDragHandle.None;
    private Point _cropDragStart;
    private Rect _cropStartRect;

    // Video player state
    private readonly DispatcherTimer _videoTimer;
    private bool _isVideoPlaying;
    private bool _isDraggingSeek;

    public EditorWindow(
        SettingsService settings,
        CaptureStorageService storage,
        Action triggerPhotoCapture,
        Action triggerVideoCapture,
        Action openSettingsAction,
        AnnotationPersistenceService? annotations = null)
    {
        InitializeComponent();
        SnipSlate.Native.Win32Native.EnableDarkTitleBar(this);
        _settings = settings;
        _storage = storage;
        _annotations = annotations ?? new AnnotationPersistenceService();
        _triggerPhotoCapture = triggerPhotoCapture;
        _triggerVideoCapture = triggerVideoCapture;
        _openSettingsAction = openSettingsAction;

        _videoTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _videoTimer.Tick += VideoTimer_Tick;

        ApplyPersistedPreferences();
        RefreshHotkeyLabels();
        ApplyCarouselDockLayout();

        _history.Changed += UpdateHistoryButtons;
        UpdateHistoryButtons();

        StrokeSlider.AddHandler(
            System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));
        FontSizeSlider.AddHandler(
            System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));
        BlurStrengthSlider.AddHandler(
            System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => CommitSliderStyleGesture()));

        KeyDown += EditorWindow_KeyDown;
        Closing += EditorWindow_Closing;
        Loaded += (_, _) =>
        {
            RefreshCarousel();
            var last = _settings.Current.LastOpenedFile;
            if (!string.IsNullOrWhiteSpace(last) && File.Exists(last))
            {
                LoadFile(last);
            }
        };
    }

    private void ApplyPersistedPreferences()
    {
        _isInitializingControls = true;
        var s = _settings.Current;

        _activeColor = ImageHelpers.ParseHexColor(s.SelectedColorHex, Color.FromRgb(255, 59, 48));
        ActiveColorPreview.Background = new SolidColorBrush(_activeColor);

        _strokeWidth = Math.Clamp(s.StrokeWidth, 1, 18);
        StrokeSlider.Value = _strokeWidth;
        StrokeValueText.Text = ((int)_strokeWidth).ToString();

        _fontSize = Math.Clamp(s.FontSize, 10, 48);
        FontSizeSlider.Value = _fontSize;
        FontSizeValueText.Text = ((int)_fontSize).ToString();

        _fillShapes = s.FillShapes;
        FillShapeToggle.IsChecked = _fillShapes;

        _hideStyle = s.HideStyle;
        _blurStrength = Math.Clamp(s.BlurStrength, HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
        BlurStrengthSlider.Value = _blurStrength;
        BlurStrengthValueText.Text = _blurStrength.ToString();

        SetActiveTool(s.LastTool);
        UpdateHideControlsUi();
        _isInitializingControls = false;
    }

    public void RefreshHotkeyLabels()
    {
        var s = _settings.Current;
        NewPhotoBtnText.Text = $"Photo Capture ({s.PhotoHotkey})";
        NewVideoBtnText.Text = $"Video Capture ({s.VideoHotkey})";
        EmptyStateHintText.Text = $"Press {s.PhotoHotkey} for Photo Capture or {s.VideoHotkey} for Video Capture";
    }

    public void LoadFile(string filePath)
    {
        if (!File.Exists(filePath)) return;
        if (string.Equals(filePath, _currentFilePath, StringComparison.OrdinalIgnoreCase) && _loadedBitmap is not null)
        {
            return;
        }

        var item = CaptureStorageService.CreateMediaItem(filePath);
        if (item is null) return;

        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        if (_isCropMode) ExitCropMode(restoreActiveTool: false);
        _hasCroppedChanges = false;
        StopVideoPlayback();
        _currentFilePath = item.FilePath;
        _currentKind = item.Kind;
        _settings.RecordRecentFile(item.FilePath);

        EmptyStatePanel.Visibility = Visibility.Collapsed;

        if (item.Kind == MediaKind.Image)
        {
            VideoPlayerPanel.Visibility = Visibility.Collapsed;
            ImageScrollViewer.Visibility = Visibility.Visible;
            AnnotationToolbar.IsEnabled = true;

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
            Dispatcher.InvokeAsync(() =>
            {
                ImageScrollViewer.UpdateLayout();
                ZoomToFit();
            }, DispatcherPriority.Loaded);
            StatusText.Text = $"{item.FileName}  •  {_loadedBitmap.PixelWidth} × {_loadedBitmap.PixelHeight} px";
        }
        else
        {
            ImageScrollViewer.Visibility = Visibility.Collapsed;
            VideoPlayerPanel.Visibility = Visibility.Visible;
            AnnotationToolbar.IsEnabled = false;

            VideoPlayerElement.Source = new Uri(item.FilePath, UriKind.Absolute);
            VideoPlayerElement.Play();
            _isVideoPlaying = true;
            VideoPlayPauseBtn.Content = "Pause";
            _videoTimer.Start();
            StatusText.Text = $"{item.FileName}  •  MP4 Video";
        }

        Title = $"SnipSlate — {item.FileName}";
        RefreshCarousel();
    }

    public void RefreshCarousel()
    {
        var recent = _storage.GetRecentItems();
        var cards = recent.Select(item =>
        {
            bool isSelected = string.Equals(item.FilePath, _currentFilePath, StringComparison.OrdinalIgnoreCase);
            return new CarouselCardViewModel
            {
                FilePath = item.FilePath,
                FileName = item.FileName,
                Kind = item.Kind,
                Thumbnail = item.Kind == MediaKind.Image ? LibraryWindow.CreateThumbnail(item.FilePath) : null,
                IsSelected = isSelected
            };
        }).ToList();

        CarouselItemsControl.ItemsSource = cards;
    }

    private void ApplyCarouselDockLayout()
    {
        bool side = _settings.Current.CarouselOnSide;
        if (side)
        {
            BottomCarouselRow.Height = new GridLength(0);
            SideCarouselCol.Width = new GridLength(210);
            Grid.SetRow(CarouselContainer, 0);
            Grid.SetColumn(CarouselContainer, 1);
            CarouselContainer.BorderThickness = new Thickness(1, 0, 0, 0);
            CarouselOrientation = System.Windows.Controls.Orientation.Vertical;
            CarouselScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            CarouselScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ToggleCarouselDockBtn.Content = "Dock Bottom";
        }
        else
        {
            SideCarouselCol.Width = new GridLength(0);
            BottomCarouselRow.Height = new GridLength(156);
            Grid.SetRow(CarouselContainer, 1);
            Grid.SetColumn(CarouselContainer, 0);
            CarouselContainer.BorderThickness = new Thickness(0, 1, 0, 0);
            CarouselOrientation = System.Windows.Controls.Orientation.Horizontal;
            CarouselScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            CarouselScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            ToggleCarouselDockBtn.Content = "Dock Side";
        }
    }

    private void ToggleCarouselDock_Click(object sender, RoutedEventArgs e)
    {
        _settings.Current.CarouselOnSide = !_settings.Current.CarouselOnSide;
        _settings.Save();
        ApplyCarouselDockLayout();
    }

    private void EditorWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;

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

        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            CopyCurrentImageToClipboard();
            e.Handled = true;
        }
        else if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SaveCurrentImage();
            e.Handled = true;
        }
        else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            Undo_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            Redo_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && _selectedElement is not null)
        {
            DeleteSelectedAnnotation();
            e.Handled = true;
        }
    }

    private void EditorWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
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
        Hide();
    }

    internal void HandleClosingForTesting(System.ComponentModel.CancelEventArgs e) => EditorWindow_Closing(this, e);

    // --- Tool Selection & Preferences ---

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

        UpdateHideControlsUi();
    }

    private void UpdateHideControlsUi()
    {
        if (HideOptionsPanel is null) return;

        bool selectedIsHide = _selectedElement is FrameworkElement fe &&
                              fe.Tag is AnnotationItemDto selectedDto &&
                              selectedDto.Tool == AnnotationToolType.Blur;

        bool showHide = _activeTool == AnnotationToolType.Blur || selectedIsHide;
        HideOptionsPanel.Visibility = showHide ? Visibility.Visible : Visibility.Collapsed;
        if (!showHide) return;

        HideStyle displayStyle = selectedIsHide
            ? ((AnnotationItemDto)((FrameworkElement)_selectedElement!).Tag).HideStyle
            : _hideStyle;
        int displayStrength = selectedIsHide
            ? Math.Clamp(((AnnotationItemDto)((FrameworkElement)_selectedElement!).Tag).BlurStrength,
                HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength)
            : _blurStrength;

        bool prevInit = _isInitializingControls;
        _isInitializingControls = true;
        HideModeBlurBtn.IsChecked = displayStyle == HideStyle.Blur;
        HideModeRedactBtn.IsChecked = displayStyle == HideStyle.Redact;
        BlurStrengthPanel.Visibility = displayStyle == HideStyle.Blur ? Visibility.Visible : Visibility.Collapsed;
        BlurStrengthSlider.Value = displayStrength;
        BlurStrengthValueText.Text = displayStrength.ToString();
        HideHintText.Text = displayStyle == HideStyle.Blur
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

        UpdateHideControlsUi();
    }

    private void BlurStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializingControls || BlurStrengthValueText is null) return;
        int strength = Math.Clamp((int)Math.Round(e.NewValue), HideRenderer.MinBlurStrength, HideRenderer.MaxBlurStrength);
        _blurStrength = strength;
        BlurStrengthValueText.Text = strength.ToString();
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
            if (_isCropMode) ExitCropMode();
            SetActiveTool(tool);
        }
    }

    private void FillShapeToggle_Click(object sender, RoutedEventArgs e)
    {
        _fillShapes = FillShapeToggle.IsChecked == true;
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
        ActiveColorPreview.Background = new SolidColorBrush(_activeColor);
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
            // Render exact full-resolution blur now that the slider drag has finished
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
        if (_isInitializingControls || StrokeValueText is null) return;
        _strokeWidth = Math.Round(e.NewValue);
        StrokeValueText.Text = ((int)_strokeWidth).ToString();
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

        if (_selectedElement is System.Windows.Controls.TextBox tb && tb.Tag is AnnotationItemDto dto)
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
    }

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

    private System.Windows.Controls.TextBox CreateInlineTextBox(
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

        var tb = new System.Windows.Controls.TextBox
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

    private void CommitTextEdit(System.Windows.Controls.TextBox tb)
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
    }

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
            if (child == _selectionOutlineRect) continue;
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
                // Preserve exact logical rect (dto.Left/Top/Width/Height) rather than clipped visual bounds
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

                if (fe is System.Windows.Controls.TextBox tb)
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

            // Ensure Blurs loaded before Redacts respect every Redact mark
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
            // Commit any focused text box first
            if (_editingTextBox is not null && AnnotationCanvas.Children.Contains(_editingTextBox))
            {
                CommitTextEdit(_editingTextBox);
            }
            else if (Keyboard.FocusedElement is System.Windows.Controls.TextBox focusedTb &&
                AnnotationCanvas.Children.Contains(focusedTb))
            {
                CommitTextEdit(focusedTb);
            }

            var items = SerializeCanvasAnnotations();
            if (items.Count > 0)
            {
                // Ensure every Blur reflects all active Redact marks right before rendering/saving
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
        StatusText.Text = message;
    }

    private void ClearSaveError()
    {
        LastSaveError = null;
        SaveErrorBanner.Visibility = Visibility.Collapsed;
        SaveErrorText.Text = string.Empty;
    }

    private void EnsureVisibleForSaveError()
    {
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
    }

    private void DismissSaveError_Click(object sender, RoutedEventArgs e) => ClearSaveError();

    private void SelectElement(UIElement? el)
    {
        _selectedElement = el;
        DeleteSelectedBtn.IsEnabled = el is not null;
        UpdateSelectionOutline();
        UpdateHideControlsUi();
    }

    private void UpdateSelectionOutline()
    {
        if (_selectionOutlineRect is not null)
        {
            AnnotationCanvas.Children.Remove(_selectionOutlineRect);
            _selectionOutlineRect = null;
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
        rect.Inflate(4, 4);

        _selectionOutlineRect = new Rectangle
        {
            Width = Math.Max(4, rect.Width),
            Height = Math.Max(4, rect.Height),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        _selectionOutlineRect.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Canvas.SetLeft(_selectionOutlineRect, rect.Left);
        Canvas.SetTop(_selectionOutlineRect, rect.Top);
        AnnotationCanvas.Children.Add(_selectionOutlineRect);
    }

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
            case System.Windows.Controls.TextBox tb:
                tb.Foreground = brush;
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
            if (hit is UIElement el && el != _selectionOutlineRect && AnnotationCanvas.Children.Contains(el))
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

    private static bool IsHideElement(UIElement el)
        => el is FrameworkElement fe && fe.Tag is AnnotationItemDto dto && dto.Tool == AnnotationToolType.Blur;

    private int GetAnnotationCount()
    {
        int count = AnnotationCanvas.Children.Count;
        if (_selectionOutlineRect is not null && AnnotationCanvas.Children.Contains(_selectionOutlineRect))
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
            if (child == _selectionOutlineRect) continue;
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
            if (child == _selectionOutlineRect) continue;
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
            UpdateHideControlsUi();
            return;
        }

        var color = ImageHelpers.ParseHexColor(snap.ColorHex, _activeColor);
        ApplyColorToElement(el, snap.ColorHex, color);
        ApplyFillToElement(el, snap.IsFilled);
        ApplyStrokeWidthToElement(el, snap.StrokeWidth);

        if (el is System.Windows.Controls.TextBox tb && tb.Tag is AnnotationItemDto dto)
        {
            tb.FontSize = snap.FontSize;
            dto.FontSize = snap.FontSize;
        }

        UpdateSelectionOutline();
    }

    private void ApplyTextFromHistory(UIElement el, string text)
    {
        if (el is System.Windows.Controls.TextBox tb)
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
        _selectionOutlineRect = null;
        SelectElement(null);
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
    }

    // --- Interactive Crop ---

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

        ToolSelect.IsChecked = false;
        ToolArrow.IsChecked = false;
        ToolRectangle.IsChecked = false;
        ToolEllipse.IsChecked = false;
        ToolLine.IsChecked = false;
        ToolPen.IsChecked = false;
        ToolHighlighter.IsChecked = false;
        ToolText.IsChecked = false;
        ToolBlur.IsChecked = false;
        ToolCrop.IsChecked = true;

        _cropRect = new Rect(0, 0, _loadedBitmap.PixelWidth, _loadedBitmap.PixelHeight);
        CropOverlayCanvas.Width = _loadedBitmap.PixelWidth;
        CropOverlayCanvas.Height = _loadedBitmap.PixelHeight;
        CropOverlayCanvas.Visibility = Visibility.Visible;
        CropActionBar.Visibility = Visibility.Visible;
        RenderCropOverlay();
    }

    private void ExitCropMode(bool restoreActiveTool = true)
    {
        _isCropMode = false;
        _activeCropHandle = CropDragHandle.None;
        if (CropOverlayCanvas.IsMouseCaptured) CropOverlayCanvas.ReleaseMouseCapture();
        CropOverlayCanvas.Visibility = Visibility.Collapsed;
        CropOverlayCanvas.Children.Clear();
        CropActionBar.Visibility = Visibility.Collapsed;
        ToolCrop.IsChecked = false;

        if (restoreActiveTool)
        {
            SetActiveTool(_activeTool);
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
            Fill = new SolidColorBrush(Color.FromArgb(150, 2, 6, 23)),
            IsHitTestVisible = false
        });

        double zoom = Math.Max(0.1, CanvasZoomTransform.ScaleX);
        double borderThickness = Math.Clamp(2.0 / zoom, 1.0, 8.0);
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
        CropDimensionsText.Text = $"Crop: {w} × {h} px";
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

        // First shift all annotations (including Redacts), then refresh Hide visuals so Blurs see shifted Redacts
        if (shiftX != 0 || shiftY != 0)
        {
            foreach (UIElement child in AnnotationCanvas.Children)
            {
                if (child == _selectionOutlineRect) continue;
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
        if (!string.IsNullOrWhiteSpace(_currentFilePath))
        {
            StatusText.Text = $"{System.IO.Path.GetFileName(_currentFilePath)}  •  {_loadedBitmap.PixelWidth} × {_loadedBitmap.PixelHeight} px";
        }
        Dispatcher.InvokeAsync(ZoomToFit, DispatcherPriority.Loaded);
    }

    // --- Export / Clipboard / Explorer ---

    private RenderTargetBitmap? RenderAnnotatedBitmap()
    {
        if (_loadedBitmap is null) return null;

        int w = _loadedBitmap.PixelWidth;
        int h = _loadedBitmap.PixelHeight;
        if (w <= 0 || h <= 0) return null;

        bool hadSelectionOutline = _selectionOutlineRect is not null && AnnotationCanvas.Children.Contains(_selectionOutlineRect);
        if (hadSelectionOutline)
        {
            _selectionOutlineRect!.Visibility = Visibility.Collapsed;
        }

        bool hadCropOverlay = CropOverlayCanvas.Visibility == Visibility.Visible;
        if (hadCropOverlay)
        {
            CropOverlayCanvas.Visibility = Visibility.Collapsed;
        }

        try
        {
            // Render at exact 1:1 image resolution regardless of viewer zoom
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
            if (hadSelectionOutline)
            {
                _selectionOutlineRect!.Visibility = Visibility.Visible;
            }
            if (hadCropOverlay)
            {
                CropOverlayCanvas.Visibility = Visibility.Visible;
            }
        }
    }

    private void CopyCurrentImageToClipboard()
    {
        if (_currentKind != MediaKind.Image) return;
        var rtb = RenderAnnotatedBitmap();
        if (rtb is null) return;

        Clipboard.SetImage(rtb);
        StatusText.Text = $"Copied annotated image to clipboard ({_currentFilePath})";
    }

    private void SaveCurrentImage()
    {
        if (_currentKind != MediaKind.Image || string.IsNullOrWhiteSpace(_currentFilePath)) return;
        if (PersistCurrentImageState())
        {
            RefreshCarousel();
            StatusText.Text = $"Saved changes to {System.IO.Path.GetFileName(_currentFilePath)}";
        }
    }

    private void CopyImage_Click(object sender, RoutedEventArgs e) => CopyCurrentImageToClipboard();

    private void SaveImage_Click(object sender, RoutedEventArgs e) => SaveCurrentImage();

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        if (_currentKind != MediaKind.Image) return;
        var rtb = RenderAnnotatedBitmap();
        if (rtb is null) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            InitialDirectory = _storage.ScreenshotsDirectory,
            FileName = System.IO.Path.GetFileNameWithoutExtension(_currentFilePath ?? "capture") + "_edited.png",
            Filter = "PNG Image (*.png)|*.png"
        };

        if (dlg.ShowDialog() == true)
        {
            ImageHelpers.SaveBitmapSourceAsPng(rtb, dlg.FileName);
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
        if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath)) return;

        var confirm = MessageBox.Show(
            $"Delete {System.IO.Path.GetFileName(targetPath)}?",
            "SnipSlate",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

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

        try { File.Delete(targetPath); } catch { }
        _annotations.DeleteSidecarFiles(targetPath);
        _settings.RemoveRecentFile(targetPath);

        if (isActive)
        {
            var next = _storage.GetRecentItems(1).FirstOrDefault();
            if (next is not null)
            {
                LoadFile(next.FilePath);
            }
            else
            {
                ImageScrollViewer.Visibility = Visibility.Collapsed;
                VideoPlayerPanel.Visibility = Visibility.Collapsed;
                EmptyStatePanel.Visibility = Visibility.Visible;
                Title = "SnipSlate — Capture & Editor";
                RefreshCarousel();
            }
        }
        else
        {
            RefreshCarousel();
        }
    }

    // --- Zoom ---

    private void SetZoom(double scale)
    {
        scale = Math.Clamp(scale, 0.1, 6.0);
        CanvasZoomTransform.ScaleX = scale;
        CanvasZoomTransform.ScaleY = scale;
        ZoomLabel.Text = $"{(int)Math.Round(scale * 100)}%";
        if (_isCropMode)
        {
            RenderCropOverlay();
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

        SetZoom(newScale);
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
        SetZoom(fit);
    }

    private void ZoomFit_Click(object sender, RoutedEventArgs e) => ZoomToFit();
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => SetZoom(1.0);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(CanvasZoomTransform.ScaleX + 0.15);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(CanvasZoomTransform.ScaleX - 0.15);

    // --- Video Playback ---

    private void StopVideoPlayback()
    {
        _videoTimer.Stop();
        _isVideoPlaying = false;
        VideoPlayerElement.Stop();
        VideoPlayerElement.Source = null;
        VideoPlayPauseBtn.Content = "Play";
        VideoSeekSlider.Value = 0;
        VideoTimeText.Text = "00:00 / 00:00";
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

    private void VideoStop_Click(object sender, RoutedEventArgs e)
    {
        VideoPlayerElement.Stop();
        _isVideoPlaying = false;
        VideoPlayPauseBtn.Content = "Play";
        VideoSeekSlider.Value = 0;
    }

    private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (VideoPlayerElement.NaturalDuration.HasTimeSpan)
        {
            VideoSeekSlider.Maximum = VideoPlayerElement.NaturalDuration.TimeSpan.TotalSeconds;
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
        VideoTimeText.Text = $"{pos:mm\\:ss} / {dur:mm\\:ss}";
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
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        if (string.Equals(path, _currentFilePath, StringComparison.OrdinalIgnoreCase) && _currentKind == MediaKind.Image)
        {
            CopyCurrentImageToClipboard();
            return;
        }

        var item = CaptureStorageService.CreateMediaItem(path);
        if (item?.Kind == MediaKind.Image)
        {
            var bmp = ImageHelpers.LoadBitmapImageUnlocked(path);
            Clipboard.SetImage(bmp);
            StatusText.Text = $"Copied {item.FileName} to clipboard";
        }
        else
        {
            var list = new System.Collections.Specialized.StringCollection { path };
            Clipboard.SetFileDropList(list);
            StatusText.Text = $"Copied file {System.IO.Path.GetFileName(path)} to clipboard";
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
            StatusText.Text = $"Saved copy to {dlg.FileName}";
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

    private void OpenScreenshotsFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        _storage.OpenScreenshotsFolderInExplorer();
    }

    private void OpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (!PersistCurrentImageState())
        {
            EnsureVisibleForSaveError();
            return;
        }
        var lib = new LibraryWindow(_storage) { Owner = this };
        if (lib.ShowDialog() == true && !string.IsNullOrWhiteSpace(lib.SelectedFilePath))
        {
            LoadFile(lib.SelectedFilePath);
        }
        else
        {
            RefreshCarousel();
        }
    }

    private void NewPhotoBtn_Click(object sender, RoutedEventArgs e) => _triggerPhotoCapture();

    private void NewVideoBtn_Click(object sender, RoutedEventArgs e) => _triggerVideoCapture();

    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => _openSettingsAction();
}
