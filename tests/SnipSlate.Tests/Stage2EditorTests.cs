using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnipSlate.Helpers;
using SnipSlate.Models;
using SnipSlate.Services;
using SnipSlate.Views;
using Xunit;
using Point = System.Windows.Point;

namespace SnipSlate.Tests;

public sealed class Stage2EditorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public Stage2EditorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_s2_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void CaptureGrouping_FormatsTodayYesterdaySameYearAndPriorYearNewestFirst()
    {
        var localNow = new DateTime(2026, 12, 17, 15, 0, 0, DateTimeKind.Local);

        static MediaItem MakeItem(string name, DateTime localCreation) => new()
        {
            FilePath = $"C:\\caps\\{name}",
            FileName = name,
            Kind = MediaKind.Image,
            CreationTimeUtc = localCreation.ToUniversalTime(),
            LastWriteTime = localCreation,
            LastWriteTimeUtc = localCreation.ToUniversalTime()
        };

        var items = new[]
        {
            MakeItem("old_year.png", new DateTime(2025, 12, 15, 10, 0, 0, DateTimeKind.Local)),
            MakeItem("today_early.png", new DateTime(2026, 12, 17, 9, 55, 0, DateTimeKind.Local)),
            MakeItem("yesterday.png", new DateTime(2026, 12, 16, 16, 20, 0, DateTimeKind.Local)),
            MakeItem("today_late.png", new DateTime(2026, 12, 17, 10, 38, 0, DateTimeKind.Local)),
            MakeItem("same_year.png", new DateTime(2026, 12, 15, 15, 31, 0, DateTimeKind.Local))
        };

        var groups = CaptureGrouping.GroupNewestFirst(items, localNow);

        Assert.Equal(4, groups.Count);
        Assert.Equal("Today", groups[0].Header);
        Assert.Equal(new[] { "today_late.png", "today_early.png" }, groups[0].Items.Select(i => i.FileName));

        Assert.Equal("Yesterday", groups[1].Header);
        Assert.Equal(new[] { "yesterday.png" }, groups[1].Items.Select(i => i.FileName));

        Assert.Equal("Tuesday 15 December", groups[2].Header);
        Assert.Equal("Monday 15 December 2025", groups[3].Header);

        Assert.Equal("0:42", CaptureGrouping.FormatDuration(TimeSpan.FromSeconds(42)));
        Assert.Equal("1:05:09", CaptureGrouping.FormatDuration(new TimeSpan(1, 5, 9)));
        Assert.Equal(string.Empty, CaptureGrouping.FormatDuration(TimeSpan.Zero));
    }

    [Fact]
    public async Task ThumbnailCache_CachesByPathAndModifiedTime_AndReloadsWhenModified()
    {
        int loadCalls = 0;
        using var cache = new ThumbnailCacheService((path, kind, width) =>
        {
            Interlocked.Increment(ref loadCalls);
            return new ThumbnailResult(null, kind == MediaKind.Video ? TimeSpan.FromSeconds(42) : null);
        });

        var t1 = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddSeconds(5);
        string path = Path.Combine(_tempDir, "sample.mp4");

        var r1 = await cache.GetOrLoadAsync(path, MediaKind.Video, t1, 296);
        var r2 = await cache.GetOrLoadAsync(path, MediaKind.Video, t1, 296);
        Assert.Equal(1, loadCalls);
        Assert.Equal(TimeSpan.FromSeconds(42), r1.Duration);
        Assert.Equal(TimeSpan.FromSeconds(42), r2.Duration);

        // Modified time changed -> reloads and evicts stale entry
        _ = await cache.GetOrLoadAsync(path, MediaKind.Video, t2, 296);
        Assert.Equal(2, loadCalls);
        Assert.False(cache.TryGetCached(path, t1, 296, out _));
        Assert.True(cache.TryGetCached(path, t2, 296, out _));
    }

    [Fact]
    public void ToolKeys_SwitchToolsWithoutModifiers_AndRespectActiveVsReadOnlyTextMarks()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_keys.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(imgPath, 300, 200, Colors.White);
            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            using var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence)
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -2000,
                Top = -2000
            };

            try
            {
                editor.Show();
                editor.LoadFile(imgPath);
                PumpDispatcher();

                // Verify all 10 tool keys work without modifiers
                Assert.True(editor.TryHandleToolKeyForTesting(Key.V, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Select, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.C, ModifierKeys.None));
                Assert.True(editor.IsCropModeForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.None));
                Assert.False(editor.IsCropModeForTesting);
                Assert.Equal(AnnotationToolType.Arrow, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.B, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Rectangle, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.O, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Ellipse, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.L, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Line, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.P, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Pen, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.H, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Highlighter, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.T, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Text, editor.ActiveToolForTesting);

                Assert.True(editor.TryHandleToolKeyForTesting(Key.X, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Blur, editor.ActiveToolForTesting);

                // Modifiers must block tool keys
                Assert.False(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.Control));
                Assert.False(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.Alt));
                Assert.False(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.Shift));
                Assert.Equal(AnnotationToolType.Blur, editor.ActiveToolForTesting);

                // Active editable TextBox MUST block tool keys
                var tb = editor.CreateTextMarkForTesting(new Point(20, 20));
                PumpDispatcher();
                Assert.False(tb.IsReadOnly);
                Assert.False(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Blur, editor.ActiveToolForTesting);

                // Read-only committed TextBox MUST NOT block tool keys
                tb.Text = "Sample label";
                editor.CommitTextEditForTesting(tb);
                PumpDispatcher();
                Assert.True(tb.IsReadOnly);
                Assert.False(tb.Focusable);
                Assert.True(editor.TryHandleToolKeyForTesting(Key.A, ModifierKeys.None));
                Assert.Equal(AnnotationToolType.Arrow, editor.ActiveToolForTesting);
            }
            finally
            {
                editor.Hide();
            }
        });
    }

    [Fact]
    public void SelectionCorners_NeverAppearInExportedBitmap()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_corners.png");

        StaTestHost.Run(() =>
        {
            // Solid pure white image; we add a red box, select it (showing blue AccentBrush corners), and render
            SaveSolidPng(imgPath, 200, 140, Colors.White);
            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            persistence.EnsureOriginalBackupExists(imgPath);
            persistence.SaveAnnotations(
                imgPath,
                new List<AnnotationItemDto>
                {
                    new()
                    {
                        Tool = AnnotationToolType.Rectangle,
                        ColorHex = "#FFFF3B30",
                        StrokeWidth = 4,
                        Left = 40,
                        Top = 40,
                        Width = 80,
                        Height = 50
                    }
                },
                new FileInfo(imgPath).Length);

            using var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence);
            editor.LoadFile(imgPath);
            var mark = editor.GetAnnotationsForTesting().Single();
            editor.SelectElementForTesting(mark);

            var rtb = editor.RenderAnnotatedBitmapForTesting();
            Assert.NotNull(rtb);

            var bgra = new FormatConvertedBitmap(rtb!, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[200 * 140 * 4];
            bgra.CopyPixels(pixels, 200 * 4, 0);

            // Check the corner-bracket halo outside the red rectangle (top-left around (34, 34)) is pure white (no blue AccentBrush corners)
            int haloIdx = (34 * 200 + 34) * 4;
            Assert.Equal(255, pixels[haloIdx]);
            Assert.Equal(255, pixels[haloIdx + 1]);
            Assert.Equal(255, pixels[haloIdx + 2]);
        });
    }

    [Fact]
    public void LayoutSwitch_AllFourCombinations_PreservesImageSelectionZoomCropHistoryAndHalfTypedText()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_layout.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(imgPath, 400, 240, Colors.LightGray);
            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            using var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence)
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -2000,
                Top = -2000
            };

            try
            {
                editor.Show();
                editor.LoadFile(imgPath);
                PumpDispatcher();

                var originalBitmap = editor.LoadedBitmapForTesting;
                var originalToolsPanel = editor.ToolsPanelInstanceForTesting;
                var originalZoomBar = editor.ZoomBarInstanceForTesting;
                Assert.NotNull(originalBitmap);

                // Commit one text mark so undo history is non-empty, then select it and set manual zoom
                var committedTb = editor.CreateTextMarkForTesting(new Point(20, 20));
                PumpDispatcher();
                committedTb.Text = "Saved note";
                editor.CommitTextEditForTesting(committedTb);
                PumpDispatcher();

                editor.SelectElementForTesting(committedTb);
                editor.SetZoomForTesting(1.75, isFitted: false);

                // Start a second half-typed text mark (staying in active edit mode)
                var halfTyped = editor.CreateTextMarkForTesting(new Point(30, 90));
                PumpDispatcher();
                halfTyped.Text = "Half typed";

                var combos = new[]
                {
                    (Top: true, Side: true),
                    (Top: true, Side: false),
                    (Top: false, Side: false),
                    (Top: false, Side: true)
                };

                foreach (var (top, side) in combos)
                {
                    editor.SetLayoutForTesting(top, side);
                    PumpDispatcher();

                    Assert.Equal(top, editor.ToolbarOnTopForTesting);
                    Assert.Equal(side, editor.CarouselOnSideForTesting);
                    Assert.Same(originalBitmap, editor.LoadedBitmapForTesting);
                    Assert.Same(originalToolsPanel, editor.ToolsPanelInstanceForTesting);
                    Assert.Same(originalZoomBar, editor.ZoomBarInstanceForTesting);
                    Assert.Same(committedTb, editor.SelectedElementForTesting);
                    Assert.Equal(1.75, editor.ZoomScaleForTesting, precision: 3);
                    Assert.False(editor.IsZoomFittedForTesting);
                    Assert.Equal(1, editor.UndoCountForTesting);
                    Assert.True(editor.IsEditingTextForTesting);
                    Assert.False(halfTyped.IsReadOnly);
                    Assert.Equal("Half typed", halfTyped.Text);
                }

                // Commit half-typed text, enter crop with custom rect, and verify crop survives all 4 layouts
                editor.CommitTextEditForTesting(halfTyped);
                var expectedCrop = new Rect(25, 30, 180, 110);
                editor.EnterCropForTesting(expectedCrop);

                foreach (var (top, side) in combos)
                {
                    editor.SetLayoutForTesting(top, side);
                    PumpDispatcher();

                    Assert.True(editor.IsCropModeForTesting);
                    Assert.Equal(expectedCrop, editor.CropRectForTesting);
                    Assert.Same(originalBitmap, editor.LoadedBitmapForTesting);
                }
            }
            finally
            {
                editor.Hide();
            }
        });
    }

    [Fact]
    public void SmallWindows_Below1040WideAnd600High_HidesWideControlsAndShrinksToolButtonsAcrossAllLayouts()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_small.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(imgPath, 400, 240, Colors.White);
            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            using var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence)
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -2000,
                Top = -2000,
                Width = 1280,
                Height = 800
            };

            try
            {
                editor.Show();
                editor.LoadFile(imgPath);
                PumpDispatcher();

                Assert.Equal(860, editor.MinWidth);
                Assert.Equal(560, editor.MinHeight);

                // Wide window (1280 x 800)
                editor.ApplyResponsiveForTesting(1280, 800);
                Assert.True(editor.WideControlsVisibleForTesting);
                Assert.Equal(44, editor.ToolButtonHeightForTesting);
                Assert.Equal(56, editor.ToolButtonWidthForTesting);
                Assert.Equal(new Thickness(0), editor.ToolSelectionCornersMarginForTesting);

                // Minimum size (860 x 560) across all 4 layouts
                var combos = new[]
                {
                    (Top: false, Side: true),
                    (Top: true, Side: true),
                    (Top: false, Side: false),
                    (Top: true, Side: false)
                };

                foreach (var (top, side) in combos)
                {
                    editor.SetLayoutForTesting(top, side);
                    editor.Width = 860;
                    editor.Height = 560;
                    editor.ApplyResponsiveForTesting(860, 560);
                    PumpDispatcher();

                    Assert.True(editor.WideControlsCollapsedForTesting);
                    Assert.Equal(40, editor.ToolButtonHeightForTesting);
                    Assert.Equal(top ? 48 : 56, editor.ToolButtonWidthForTesting);
                    if (!side)
                    {
                        // Bottom captures list must use the full 148 px strip height, not half of it
                        Assert.True(
                            editor.CapturesListHeightForTesting >= 140,
                            $"Expected bottom captures scroll area >= 140 px, got {editor.CapturesListHeightForTesting:F1} px.");
                    }
                }
            }
            finally
            {
                editor.Hide();
            }
        });
    }

    [Fact]
    public void EditorWindow_DisposeTwiceAfterRefreshCarousel_DoesNotThrow()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_dispose.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(imgPath, 160, 120, Colors.White);
            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence);
            editor.RefreshCarousel();
            editor.Dispose();
            // Simulates App.ShutdownApp() followed by Window.Closing and App.OnExit() disposing twice
            editor.Dispose();
            editor.RefreshCarousel();

            var closingArgs = new System.ComponentModel.CancelEventArgs();
            editor.HandleClosingForTesting(closingArgs);
            Assert.False(closingArgs.Cancel);
        });
    }

    private static void PumpDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }),
            null);
        Dispatcher.PushFrame(frame);
    }

    private static void SaveSolidPng(string path, int w, int h, System.Windows.Media.Color color)
    {
        var pixels = new byte[w * h * 4];
        for (int p = 0; p < w * h; p++)
        {
            pixels[p * 4] = color.B;
            pixels[p * 4 + 1] = color.G;
            pixels[p * 4 + 2] = color.R;
            pixels[p * 4 + 3] = 255;
        }
        var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
        wb.Freeze();
        ImageHelpers.SaveBitmapSourceAsPng(wb, path);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup
        }
    }
}
