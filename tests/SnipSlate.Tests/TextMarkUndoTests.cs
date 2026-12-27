using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnipSlate.Helpers;
using SnipSlate.Services;
using SnipSlate.Views;
using Xunit;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace SnipSlate.Tests;

public sealed class TextMarkUndoTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _screenshotsDir;
    private readonly string _settingsPath;

    public TextMarkUndoTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"snipslate_textundo_{Guid.NewGuid():N}");
        _screenshotsDir = Path.Combine(_tempDir, "screenshots");
        Directory.CreateDirectory(_screenshotsDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void TextMarks_AddUndoRedoDeleteUndoClearUndo_NeverReentersEditModeOrCorruptsHistory()
    {
        string imgPath = Path.Combine(_screenshotsDir, "img_text.png");

        StaTestHost.Run(() =>
        {
            SaveBlankPng(imgPath, 300, 200);

            var settings = new SettingsService(_settingsPath);
            settings.Current.ScreenshotsDirectory = _screenshotsDir;
            settings.Save();
            var storage = new CaptureStorageService(settings);
            var persistence = new AnnotationPersistenceService(_tempDir);

            var editor = new EditorWindow(settings, storage, () => { }, () => { }, () => { }, persistence)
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

                // 1. Add first real TextBox mark
                TextBox tb1 = editor.CreateTextMarkForTesting(new Point(20, 20));
                PumpDispatcher();
                Assert.True(editor.IsEditingTextForTesting);
                Assert.False(tb1.IsReadOnly);

                tb1.Text = "First note";
                editor.CommitTextEditForTesting(tb1);
                PumpDispatcher();

                Assert.Equal(1, editor.AnnotationCountForTesting);
                Assert.Equal(1, editor.UndoCountForTesting);
                Assert.Equal(0, editor.RedoCountForTesting);
                Assert.True(tb1.IsReadOnly);
                Assert.False(editor.IsEditingTextForTesting);

                // 2. Undo add
                editor.UndoForTesting();
                PumpDispatcher();
                Assert.Equal(0, editor.AnnotationCountForTesting);
                Assert.Equal(0, editor.UndoCountForTesting);
                Assert.Equal(1, editor.RedoCountForTesting);
                Assert.False(editor.IsEditingTextForTesting);

                // 3. Redo add (re-inserts tb1 -> Loaded fires again; must NOT re-enter edit mode)
                editor.RedoForTesting();
                PumpDispatcher();
                Assert.Equal(1, editor.AnnotationCountForTesting);
                Assert.Equal(1, editor.UndoCountForTesting);
                Assert.Equal(0, editor.RedoCountForTesting);
                Assert.True(tb1.IsReadOnly);
                Assert.False(editor.IsEditingTextForTesting);

                // 4. Delete tb1
                editor.SelectElementForTesting(tb1);
                editor.DeleteSelectedForTesting();
                PumpDispatcher();
                Assert.Equal(0, editor.AnnotationCountForTesting);
                Assert.Equal(2, editor.UndoCountForTesting);
                Assert.Equal(0, editor.RedoCountForTesting);

                // 5. Undo delete (re-inserts tb1 -> must NOT re-enter edit mode or clear redo)
                editor.UndoForTesting();
                PumpDispatcher();
                Assert.Equal(1, editor.AnnotationCountForTesting);
                Assert.Equal(1, editor.UndoCountForTesting);
                Assert.Equal(1, editor.RedoCountForTesting);
                Assert.True(tb1.IsReadOnly);
                Assert.False(editor.IsEditingTextForTesting);

                // 6. Add second text mark
                TextBox tb2 = editor.CreateTextMarkForTesting(new Point(40, 80));
                PumpDispatcher();
                Assert.True(editor.IsEditingTextForTesting);
                tb2.Text = "Second note";
                editor.CommitTextEditForTesting(tb2);
                PumpDispatcher();

                Assert.Equal(2, editor.AnnotationCountForTesting);
                Assert.Equal(2, editor.UndoCountForTesting);
                Assert.Equal(0, editor.RedoCountForTesting);
                Assert.True(tb1.IsReadOnly);
                Assert.True(tb2.IsReadOnly);
                Assert.False(editor.IsEditingTextForTesting);

                // 7. Clear both text marks
                editor.ClearAnnotationsForTesting();
                PumpDispatcher();
                Assert.Equal(0, editor.AnnotationCountForTesting);
                Assert.Equal(3, editor.UndoCountForTesting);
                Assert.Equal(0, editor.RedoCountForTesting);

                // 8. Undo Clear (re-inserts BOTH tb1 and tb2 -> Loaded fires on both; neither may enter edit mode)
                editor.UndoForTesting();
                PumpDispatcher();
                Assert.Equal(2, editor.AnnotationCountForTesting);
                Assert.Equal(2, editor.UndoCountForTesting);
                Assert.Equal(1, editor.RedoCountForTesting);
                Assert.False(editor.IsEditingTextForTesting);

                var restored = editor.GetAnnotationsForTesting().Cast<TextBox>().ToList();
                Assert.Equal(new[] { "First note", "Second note" }, restored.Select(t => t.Text));
                Assert.All(restored, t => Assert.True(t.IsReadOnly));
            }
            finally
            {
                editor.Hide();
            }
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

    private static void SaveBlankPng(string path, int w, int h)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = 255;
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
