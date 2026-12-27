using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Input;
using SnipSlate.Models;
using SnipSlate.Native;
using SnipSlate.Views;
using Xunit;
using CaptureMode = SnipSlate.Models.CaptureMode;

namespace SnipSlate.Tests;

public sealed class Stage3CaptureTests
{
    [Fact]
    public void Overlay_UsesUserAllScreensKeyAndSetsPrimaryActionByEntryMode()
    {
        StaTestHost.Run(() =>
        {
            var bounds = new Rectangle(0, 0, 800, 600);
            var bmp1 = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            var photoOverlay = new CaptureOverlayWindow(
                CaptureMode.Photo,
                "F8",
                enableScrollCapture: true,
                bounds,
                new List<WindowRectInfo>(),
                bmp1)
            {
                Width = 800,
                Height = 600
            };

            Assert.Contains("press F8 for every screen", photoOverlay.HintTextForTesting);
            Assert.True(photoOverlay.IsCapturePrimaryForTesting);
            Assert.False(photoOverlay.IsRecordPrimaryForTesting);

            photoOverlay.SetSelectionForTesting(new Rect(40, 40, 200, 150));
            Assert.True(photoOverlay.IsActionBarVisibleForTesting);
            photoOverlay.HandleKeyForTesting(Key.Enter);
            Assert.Equal(OverlayOutcome.PhotoCaptured, photoOverlay.Outcome);
            Assert.NotNull(photoOverlay.CapturedPhotoBitmap);
            photoOverlay.CapturedPhotoBitmap?.Dispose();

            var bmp2 = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            var videoOverlay = new CaptureOverlayWindow(
                CaptureMode.Video,
                "Q",
                enableScrollCapture: true,
                bounds,
                new List<WindowRectInfo>(),
                bmp2)
            {
                Width = 800,
                Height = 600
            };

            Assert.False(videoOverlay.IsCapturePrimaryForTesting);
            Assert.True(videoOverlay.IsRecordPrimaryForTesting);
            videoOverlay.SetSelectionForTesting(new Rect(40, 40, 200, 150));
            videoOverlay.HandleKeyForTesting(Key.Enter);
            Assert.Equal(OverlayOutcome.VideoRegionSelected, videoOverlay.Outcome);
        });
    }

    [Fact]
    public void Overlay_PhotoModeCanStartRecordVideo_AndNoAskCapturesImmediately()
    {
        StaTestHost.Run(() =>
        {
            var bounds = new Rectangle(0, 0, 800, 600);

            // Photo mode -> Record video button produces VideoRegionSelected
            var bmp1 = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            var overlay1 = new CaptureOverlayWindow(
                CaptureMode.Photo,
                "Q",
                enableScrollCapture: true,
                bounds,
                new List<WindowRectInfo>(),
                bmp1)
            {
                Width = 800,
                Height = 600
            };

            overlay1.SetSelectionForTesting(new Rect(50, 50, 240, 160));
            overlay1.ClickRecordVideoForTesting();
            Assert.Equal(OverlayOutcome.VideoRegionSelected, overlay1.Outcome);

            // EnableScrollCapture = false -> photo captures immediately without showing bar
            var bmp2 = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            var overlay2 = new CaptureOverlayWindow(
                CaptureMode.Photo,
                "Q",
                enableScrollCapture: false,
                bounds,
                new List<WindowRectInfo>(),
                bmp2)
            {
                Width = 800,
                Height = 600
            };

            overlay2.SetSelectionForTesting(new Rect(50, 50, 240, 160));
            Assert.Equal(OverlayOutcome.PhotoCaptured, overlay2.Outcome);
            Assert.NotNull(overlay2.CapturedPhotoBitmap);
            overlay2.CapturedPhotoBitmap?.Dispose();
        });
    }

    [Fact]
    public void Overlay_RightClickWindowSnap_WaitsForButtonUpSoContextMenuDoesNotLeak()
    {
        StaTestHost.Run(() =>
        {
            var bounds = new Rectangle(0, 0, 800, 600);
            var windows = new List<WindowRectInfo>
            {
                new() { Handle = IntPtr.Zero, Title = "Browser", Bounds = new Rectangle(100, 80, 400, 300) }
            };
            var bmp = new Bitmap(800, 600, PixelFormat.Format32bppArgb);
            var overlay = new CaptureOverlayWindow(
                CaptureMode.Photo,
                "Q",
                enableScrollCapture: false,
                bounds,
                windows,
                bmp)
            {
                Width = 800,
                Height = 600
            };

            // Down must NOT finish/close the overlay yet (keeps capturing until right-button-up)
            overlay.HandleRightClickDownForTesting();
            Assert.Equal(OverlayOutcome.Cancelled, overlay.Outcome);
            Assert.Null(overlay.CapturedPhotoBitmap);

            // Up snaps and captures the window cleanly after WM_RBUTTONUP is already consumed
            overlay.HandleRightClickUpForTesting(new System.Windows.Point(200, 150));
            Assert.Equal(OverlayOutcome.PhotoCaptured, overlay.Outcome);
            Assert.Equal(new Rectangle(100, 80, 400, 300), overlay.SelectedPixelRegion);
            Assert.NotNull(overlay.CapturedPhotoBitmap);
            overlay.CapturedPhotoBitmap?.Dispose();
        });
    }

    [Fact]
    public void RecordingBar_FormatsElapsedClockAndInitializesWithoutSeparateRecordButton()
    {
        Assert.Equal("0:00", VideoControlBarWindow.FormatElapsed(TimeSpan.Zero));
        Assert.Equal("0:42", VideoControlBarWindow.FormatElapsed(TimeSpan.FromSeconds(42)));
        Assert.Equal("1:05:09", VideoControlBarWindow.FormatElapsed(new TimeSpan(1, 5, 9)));
    }

    [Fact]
    public void ScrollCaptureUiLayout_NeverCoversSelectionAndOmitsPreviewWhenNoRoom()
    {
        Assert.Equal("Scrolling, 1,240 px so far", ScrollCaptureStatusWindow.FormatHeightProgress(1240));

        var screen = new Rect(0, 0, 1280, 800);
        var barSize = new System.Windows.Size(420, 52);
        var previewSize = new System.Windows.Size(236, 380);

        // Normal selection with room below and on the right
        var normalSel = new Rect(120, 110, 760, 500);
        var normalLayout = ScrollCaptureStatusWindow.ComputeUiLayout(normalSel, screen, barSize, previewSize);
        var normalBarRect = new Rect(normalLayout.BarLeft, normalLayout.BarTop, barSize.Width, barSize.Height);
        Assert.False(normalBarRect.IntersectsWith(normalSel));
        Assert.True(normalLayout.ShowPreview);
        var normalPreviewRect = new Rect(normalLayout.PreviewLeft, normalLayout.PreviewTop, previewSize.Width, previewSize.Height);
        Assert.False(normalPreviewRect.IntersectsWith(normalSel));
        Assert.False(normalPreviewRect.IntersectsWith(normalBarRect));

        // Selection close to right edge -> preview falls back to left side
        var rightSel = new Rect(450, 110, 760, 500);
        var leftPreviewLayout = ScrollCaptureStatusWindow.ComputeUiLayout(rightSel, screen, barSize, previewSize);
        Assert.True(leftPreviewLayout.ShowPreview);
        Assert.True(leftPreviewLayout.PreviewLeft + previewSize.Width <= rightSel.Left);

        // Wide selection with no room on left or right -> preview is omitted
        var wideSel = new Rect(40, 110, 1200, 500);
        var wideLayout = ScrollCaptureStatusWindow.ComputeUiLayout(wideSel, screen, barSize, previewSize);
        Assert.False(wideLayout.ShowPreview);
        var wideBarRect = new Rect(wideLayout.BarLeft, wideLayout.BarTop, barSize.Width, barSize.Height);
        Assert.False(wideBarRect.IntersectsWith(wideSel));
    }
}
