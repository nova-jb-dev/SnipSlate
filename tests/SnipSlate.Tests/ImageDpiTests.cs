using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnipSlate.Helpers;
using SnipSlate.Services;
using SnipSlate.Views;
using Xunit;
using Color = System.Windows.Media.Color;

namespace SnipSlate.Tests;

public sealed class ImageDpiTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public ImageDpiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_dpi_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void PngMarked144Dpi_ExportsAtFullPixelSizeWithNothingShiftedOrEmpty_IncludingAfterCrop()
    {
        const int w = 300;
        const int h = 200;
        string srcPath = Path.Combine(_screenshotsDir, "img_144dpi.png");
        string exportedPath = Path.Combine(_tempDir, "exported_full.png");
        string croppedExportPath = Path.Combine(_tempDir, "exported_cropped.png");

        StaTestHost.Run(() =>
        {
            // Build a 144 DPI PNG with distinct colors in each quadrant:
            // TL=Red, TR=Green, BL=Blue, BR=Yellow
            var pixels = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    Color c = (x < w / 2, y < h / 2) switch
                    {
                        (true, true) => Color.FromRgb(220, 40, 40),
                        (false, true) => Color.FromRgb(40, 200, 60),
                        (true, false) => Color.FromRgb(40, 90, 230),
                        (false, false) => Color.FromRgb(235, 200, 30)
                    };
                    int idx = (y * w + x) * 4;
                    pixels[idx] = c.B;
                    pixels[idx + 1] = c.G;
                    pixels[idx + 2] = c.R;
                    pixels[idx + 3] = 255;
                }
            }

            var dpi144Source = BitmapSource.Create(w, h, 144.0, 144.0, PixelFormats.Bgra32, null, pixels, w * 4);
            dpi144Source.Freeze();
            ImageHelpers.SaveBitmapSourceAsPng(dpi144Source, srcPath);

            // Confirm the PNG on disk genuinely carries 144 DPI metadata
            using (var verifyStream = File.OpenRead(srcPath))
            {
                var dec = new PngBitmapDecoder(verifyStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.InRange(dec.Frames[0].DpiX, 143.0, 145.0);
                Assert.InRange(dec.Frames[0].DpiY, 143.0, 145.0);
            }

            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence);
            editor.LoadFile(srcPath);

            // 1. Export full 144 DPI image
            var fullRtb = editor.RenderAnnotatedBitmapForTesting();
            Assert.NotNull(fullRtb);
            ImageHelpers.SaveBitmapSourceAsPng(fullRtb!, exportedPath);

            var (fullW, fullH, fullBytes) = ReadPngBgra32(exportedPath);
            Assert.Equal(w, fullW);
            Assert.Equal(h, fullH);

            // Verify all 4 outer corners and interior quadrant pixels match exactly (nothing scaled to 2/3, shifted, or empty)
            AssertPixelColor(fullBytes, fullW, 0, 0, 220, 40, 40);
            AssertPixelColor(fullBytes, fullW, w - 1, 0, 40, 200, 60);
            AssertPixelColor(fullBytes, fullW, 0, h - 1, 40, 90, 230);
            AssertPixelColor(fullBytes, fullW, w - 1, h - 1, 235, 200, 30);
            AssertPixelColor(fullBytes, fullW, w / 2 - 1, h / 2 - 1, 220, 40, 40);
            AssertPixelColor(fullBytes, fullW, w / 2, h / 2, 235, 200, 30);

            // 2. Crop across the center boundary and verify exported crop matches exact pixel coordinates
            editor.CropForTesting(new Rect(100, 50, 120, 100));
            var cropRtb = editor.RenderAnnotatedBitmapForTesting();
            Assert.NotNull(cropRtb);
            ImageHelpers.SaveBitmapSourceAsPng(cropRtb!, croppedExportPath);

            var (cropW, cropH, cropBytes) = ReadPngBgra32(croppedExportPath);
            Assert.Equal(120, cropW);
            Assert.Equal(100, cropH);

            // Original (100, 50) -> cropped (0, 0): top-left quadrant (Red)
            AssertPixelColor(cropBytes, cropW, 0, 0, 220, 40, 40);
            // Original (219, 50) -> cropped (119, 0): top-right quadrant (Green)
            AssertPixelColor(cropBytes, cropW, 119, 0, 40, 200, 60);
            // Original (100, 149) -> cropped (0, 99): bottom-left quadrant (Blue)
            AssertPixelColor(cropBytes, cropW, 0, 99, 40, 90, 230);
            // Original (219, 149) -> cropped (119, 99): bottom-right quadrant (Yellow)
            AssertPixelColor(cropBytes, cropW, 119, 99, 235, 200, 30);
        });
    }

    private static (int Width, int Height, byte[] Bgra) ReadPngBgra32(string path)
    {
        using var fs = File.OpenRead(path);
        var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
        var bytes = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        frame.CopyPixels(bytes, frame.PixelWidth * 4, 0);
        return (frame.PixelWidth, frame.PixelHeight, bytes);
    }

    private static void AssertPixelColor(byte[] bgra, int stridePixels, int x, int y, byte r, byte g, byte b)
    {
        int idx = (y * stridePixels + x) * 4;
        Assert.Equal(b, bgra[idx]);
        Assert.Equal(g, bgra[idx + 1]);
        Assert.Equal(r, bgra[idx + 2]);
        Assert.Equal(255, bgra[idx + 3]);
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
