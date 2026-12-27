using System.Drawing;
using System.Drawing.Imaging;
using SnipSlate.Services;
using Xunit;

namespace SnipSlate.Tests;

public sealed class ScrollCaptureTests
{
    [Fact]
    public async Task StopEarlyDuringScrollDelay_ReturnsJoinedImage()
    {
        const int viewportW = 240;
        const int viewportH = 240;
        const int scrollStepPx = 90;

        using var tallPage = CreateStripedPage(viewportW, 900);
        int scrollOffsetY = 0;
        int delayCalls = 0;

        using var stopCts = new CancellationTokenSource();
        using var discardCts = new CancellationTokenSource();

        var service = new ScrollCaptureService(
            captureRegion: _ => CropFromPage(tallPage, scrollOffsetY, viewportW, viewportH),
            scrollDown: (_, _, _) => scrollOffsetY = Math.Min(tallPage.Height - viewportH, scrollOffsetY + scrollStepPx),
            delayAsync: async (_, token) =>
            {
                delayCalls++;
                // Initial delay is call 1; scroll delays are calls 2, 3, 4...
                // Cancel Stop RIGHT IN THE MIDDLE of the 3rd scroll wait (after 3 frames captured).
                if (delayCalls == 4)
                {
                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var reg = token.Register(() => tcs.TrySetCanceled(token));
                    stopCts.Cancel();
                    await tcs.Task;
                }
                else
                {
                    await Task.Yield();
                }
            });

        var reports = new List<ScrollCaptureProgress>();
        var syncProgress = new SynchronousProgress<ScrollCaptureProgress>(p => reports.Add(p));

        using var stitched = await service.CaptureScrollingRegionAsync(
            new Rectangle(0, 0, viewportW, viewportH),
            stopCts.Token,
            discardCts.Token,
            syncProgress);

        Assert.NotNull(stitched);
        Assert.Equal(viewportW, stitched!.Width);
        Assert.True(
            stitched.Height > viewportH,
            $"Expected joined image taller than one frame ({viewportH} px), got {stitched.Height} px.");

        // Progress must report increasing pixel height plus a small preview copy of each new slice
        Assert.True(reports.Count >= 2);
        Assert.Equal(viewportH, reports[0].TotalHeightPx);
        Assert.Equal(stitched.Height, reports[^1].TotalHeightPx);
        Assert.All(reports, r =>
        {
            Assert.NotNull(r.NewSlice);
            Assert.True(r.NewSlice!.Width > 0 && r.NewSlice.Width <= 190);
            Assert.True(r.NewSlice.Height > 0);
            Assert.Equal(r.NewSlice.Width * r.NewSlice.Height * 4, r.NewSlice.Bgra32Pixels.Length);
        });
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [Fact]
    public async Task DiscardDuringScrollDelay_ReturnsNull()
    {
        const int viewportW = 240;
        const int viewportH = 240;
        const int scrollStepPx = 90;

        using var tallPage = CreateStripedPage(viewportW, 900);
        int scrollOffsetY = 0;
        int delayCalls = 0;

        using var stopCts = new CancellationTokenSource();
        using var discardCts = new CancellationTokenSource();

        var service = new ScrollCaptureService(
            captureRegion: _ => CropFromPage(tallPage, scrollOffsetY, viewportW, viewportH),
            scrollDown: (_, _, _) => scrollOffsetY = Math.Min(tallPage.Height - viewportH, scrollOffsetY + scrollStepPx),
            delayAsync: async (_, token) =>
            {
                delayCalls++;
                if (delayCalls == 3)
                {
                    var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var reg = token.Register(() => tcs.TrySetCanceled(token));
                    discardCts.Cancel();
                    await tcs.Task;
                }
                else
                {
                    await Task.Yield();
                }
            });

        using var stitched = await service.CaptureScrollingRegionAsync(
            new Rectangle(0, 0, viewportW, viewportH),
            stopCts.Token,
            discardCts.Token);

        Assert.Null(stitched);
    }

    private static Bitmap CreateStripedPage(int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);

        // Distinct non-repeating colored horizontal stripes every 18 px so overlap matching is unambiguous
        for (int y = 0; y < height; y += 18)
        {
            int bandIndex = y / 18;
            var color = Color.FromArgb(
                255,
                (bandIndex * 47 + 30) % 220 + 20,
                (bandIndex * 83 + 60) % 220 + 20,
                (bandIndex * 131 + 90) % 220 + 20);
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, 10, y, width - 20, 12);

            // Asymmetric accent block whose X position varies by band index
            int markerX = 20 + ((bandIndex * 37) % (width - 60));
            using var marker = new SolidBrush(Color.FromArgb(255, 20, 20, 20));
            g.FillRectangle(marker, markerX, y + 2, 24, 8);
        }

        return bmp;
    }

    private static Bitmap CropFromPage(Bitmap page, int offsetY, int width, int height)
    {
        return page.Clone(new Rectangle(0, offsetY, width, height), PixelFormat.Format32bppArgb);
    }
}
