using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnipSlate.Helpers;
using SnipSlate.Services;
using SnipSlate.Views;
using Xunit;

namespace SnipSlate.Tests;

public sealed class Stage4ViewsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public Stage4ViewsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_s4_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void PendingDeleteManager_TouchesNothingUntilExpiry_UndoCancels_FlushCommitsImmediately()
    {
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var deletedPaths = new List<string>();
        var mgr = new PendingDeleteManager(
            path => deletedPaths.Add(path),
            undoWindow: TimeSpan.FromSeconds(6),
            utcNow: () => now);

        string p1 = Path.Combine(_screenshotsDir, "a.png");
        string p2 = Path.Combine(_screenshotsDir, "b.png");

        mgr.QueueDelete(p1, wasActiveInEditor: true);
        Assert.True(mgr.IsPending(p1));
        Assert.Empty(deletedPaths);

        // At 5.5s nothing has been touched on disk
        now = now.AddSeconds(5.5);
        Assert.Empty(mgr.CommitExpired());
        Assert.Empty(deletedPaths);

        // Undo cancels p1 completely
        var undone = mgr.TryUndoLast();
        Assert.NotNull(undone);
        Assert.Equal(p1, undone!.FilePath);
        Assert.False(mgr.IsPending(p1));

        now = now.AddSeconds(10);
        Assert.Empty(mgr.CommitExpired());
        Assert.Empty(deletedPaths);

        // Queue p1 and p2; expire p1 at +6s, then flush p2 immediately (simulating tray-close/exit)
        mgr.QueueDelete(p1, wasActiveInEditor: false);
        now = now.AddSeconds(3);
        mgr.QueueDelete(p2, wasActiveInEditor: false);

        now = now.AddSeconds(3.5);
        var expired = mgr.CommitExpired();
        Assert.Single(expired);
        Assert.Equal(p1, expired[0].FilePath);
        Assert.Equal(new[] { p1 }, deletedPaths);
        Assert.True(mgr.IsPending(p2));

        var flushed = mgr.FlushAll();
        Assert.Single(flushed);
        Assert.Equal(p2, flushed[0].FilePath);
        Assert.Equal(new[] { p1, p2 }, deletedPaths);
        Assert.False(mgr.HasPending);
    }

    [Fact]
    public void LibraryView_SearchMatchesFilenameDayAndTime_AndFiltersPhotosAndVideos()
    {
        var localNow = new DateTime(2026, 12, 17, 15, 0, 0, DateTimeKind.Local);

        static MediaItem MakeItem(string name, MediaKind kind, DateTime localCreation) => new()
        {
            FilePath = $"C:\\caps\\{name}",
            FileName = name,
            Kind = kind,
            CreationTimeUtc = localCreation.ToUniversalTime(),
            LastWriteTime = localCreation,
            LastWriteTimeUtc = localCreation.ToUniversalTime()
        };

        var items = new[]
        {
            MakeItem("img_today.png", MediaKind.Image, new DateTime(2026, 12, 17, 10, 38, 0, DateTimeKind.Local)),
            MakeItem("vid_yesterday.mp4", MediaKind.Video, new DateTime(2026, 12, 16, 16, 20, 0, DateTimeKind.Local)),
            MakeItem("img_tuesday.png", MediaKind.Image, new DateTime(2026, 12, 15, 15, 31, 0, DateTimeKind.Local))
        };

        // Match by day ("Tuesday")
        var tuesday = LibraryView.FilterAndGroup(items, "Tuesday", LibraryKindFilter.All, localNow);
        Assert.Single(tuesday);
        Assert.Equal("img_tuesday.png", tuesday[0].Items.Single().FileName);

        // Match by time ("10:38")
        var byTime = LibraryView.FilterAndGroup(items, "10:38", LibraryKindFilter.All, localNow);
        Assert.Single(byTime);
        Assert.Equal("img_today.png", byTime[0].Items.Single().FileName);

        // Filter Videos only
        var videos = LibraryView.FilterAndGroup(items, "", LibraryKindFilter.Videos, localNow);
        Assert.Single(videos);
        Assert.Equal("vid_yesterday.mp4", videos[0].Items.Single().FileName);

        // Filter Photos only
        var photos = LibraryView.FilterAndGroup(items, "", LibraryKindFilter.Photos, localNow);
        Assert.Equal(2, photos.Sum(g => g.Items.Count));

        // No match
        var none = LibraryView.FilterAndGroup(items, "does-not-exist", LibraryKindFilter.All, localNow);
        Assert.Empty(none);
    }

    [Fact]
    public void EditorWindow_InWindowLibraryAndDeferredDelete_UndoRestoresAndTrayCloseFlushes()
    {
        string img1 = Path.Combine(_screenshotsDir, "img_one.png");
        string img2 = Path.Combine(_screenshotsDir, "img_two.png");

        StaTestHost.Run(() =>
        {
            SaveSolidPng(img1, 160, 120, Colors.White);
            SaveSolidPng(img2, 160, 120, Colors.LightGray);

            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            var committed = new List<string>();
            var pendingDeletes = new PendingDeleteManager(path =>
            {
                committed.Add(path);
                if (File.Exists(path)) File.Delete(path);
                persistence.DeleteSidecarFiles(path);
            });

            using var editor = new EditorWindow(
                settings,
                storage,
                () => { },
                () => { },
                () => { },
                persistence,
                pendingDeletes);

            editor.LoadFile(img1);
            editor.OpenLibraryViewForTesting();
            Assert.Equal(ActiveWindowView.Library, editor.ActiveViewForTesting);
            Assert.Equal(2, editor.LibraryViewForTesting.CurrentGroupsForTesting.Sum(g => g.Items.Count));

            // Delete img2: disappears from UI immediately, toast offers Undo, file stays on disk
            editor.DeleteCaptureForTesting(img2);
            Assert.True(File.Exists(img2));
            Assert.True(editor.IsUndoToastVisibleForTesting);
            Assert.Equal(1, editor.LibraryViewForTesting.CurrentGroupsForTesting.Sum(g => g.Items.Count));

            // Undo restores img2 without ever deleting it from disk
            editor.UndoPendingDeleteForTesting();
            Assert.True(File.Exists(img2));
            Assert.Empty(committed);
            Assert.Equal(2, editor.LibraryViewForTesting.CurrentGroupsForTesting.Sum(g => g.Items.Count));

            // Delete img2 again, then close to tray -> pending delete MUST flush immediately
            editor.DeleteCaptureForTesting(img2);
            Assert.True(File.Exists(img2));
            var closingArgs = new CancelEventArgs();
            editor.HandleClosingForTesting(closingArgs);
            Assert.True(closingArgs.Cancel); // hid to tray
            Assert.Contains(img2, committed);
            Assert.False(File.Exists(img2));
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
        catch { }
    }
}
