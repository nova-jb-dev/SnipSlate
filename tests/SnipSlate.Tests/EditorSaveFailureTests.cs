using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnipSlate.Helpers;
using SnipSlate.Models;
using SnipSlate.Services;
using SnipSlate.Views;
using Xunit;

namespace SnipSlate.Tests;

public sealed class EditorSaveFailureTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public EditorSaveFailureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_savefail_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void FailedSave_BlocksSwitchingCaptureAndClosingToTrayAndKeepsState()
    {
        string img1 = Path.Combine(_screenshotsDir, "img_one.png");
        string img2 = Path.Combine(_screenshotsDir, "img_two.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(img1, 100, 80, Colors.CornflowerBlue);
            SaveSolidPng(img2, 100, 80, Colors.ForestGreen);

            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            // Pre-populate img1 with one mark so clearing/saving tries to update img1 on disk
            persistence.EnsureOriginalBackupExists(img1);
            persistence.SaveAnnotations(
                img1,
                new List<AnnotationItemDto>
                {
                    new()
                    {
                        Tool = AnnotationToolType.Rectangle,
                        ColorHex = "#FFFF3B30",
                        StrokeWidth = 3,
                        Left = 10,
                        Top = 10,
                        Width = 30,
                        Height = 20
                    }
                },
                new FileInfo(img1).Length);

            var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence);
            editor.LoadFile(img1);
            Assert.Equal(img1, editor.CurrentFilePathForTesting);
            Assert.Equal(1, editor.AnnotationCountForTesting);

            editor.HasCroppedChangesForTesting = true;

            // Lock img1 so PersistCurrentImageState fails
            using (new FileStream(img1, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                // Switching capture must stop, keep img1 + marks, and show the save error
                editor.LoadFile(img2);
                Assert.Equal(img1, editor.CurrentFilePathForTesting);
                Assert.Equal(1, editor.AnnotationCountForTesting);
                Assert.True(editor.IsSaveErrorVisibleForTesting);
                Assert.NotNull(editor.LastSaveError);

                // Closing to tray must keep window open, keep error, and NOT reset _hasCroppedChanges
                var cancelArgs = new CancelEventArgs();
                editor.HandleClosingForTesting(cancelArgs);
                Assert.True(cancelArgs.Cancel);
                Assert.True(editor.HasCroppedChangesForTesting);
                Assert.True(editor.IsSaveErrorVisibleForTesting);
            }

            // Once unlocked, switching capture succeeds and clears the error
            editor.LoadFile(img2);
            Assert.Equal(img2, editor.CurrentFilePathForTesting);
            Assert.False(editor.IsSaveErrorVisibleForTesting);
            Assert.Null(editor.LastSaveError);

            editor.Hide();
        });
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
