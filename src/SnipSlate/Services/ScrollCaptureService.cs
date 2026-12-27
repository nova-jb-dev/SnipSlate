using System.Drawing;
using System.Drawing.Imaging;
using SnipSlate.Native;

namespace SnipSlate.Services;

public sealed class ScrollCaptureService
{
    private const int MaxFrames = 45;
    private const int MaxTotalHeight = 28000;
    private const int InitialDelayMs = 180;
    private const int ScrollDelayMs = 380;

    private readonly Func<Rectangle, Bitmap> _captureRegion;
    private readonly Action<int, int, int> _scrollDown;
    private readonly Func<int, CancellationToken, Task> _delayAsync;

    public ScrollCaptureService()
        : this(
            Win32Native.CaptureScreenRegion,
            static (x, y, notches) => Win32Native.SendMouseWheelDown(x, y, notches),
            static (ms, ct) => Task.Delay(ms, ct))
    {
    }

    public ScrollCaptureService(
        Func<Rectangle, Bitmap> captureRegion,
        Action<int, int, int> scrollDown,
        Func<int, CancellationToken, Task>? delayAsync = null)
    {
        _captureRegion = captureRegion ?? throw new ArgumentNullException(nameof(captureRegion));
        _scrollDown = scrollDown ?? throw new ArgumentNullException(nameof(scrollDown));
        _delayAsync = delayAsync ?? (static (ms, ct) => Task.Delay(ms, ct));
    }

    /// <summary>
    /// Scrolls down inside the specified physical screen region, stitches overlapping frames,
    /// and returns the combined Bitmap.
    /// Triggering <paramref name="stopAndJoinToken"/> stops capturing and joins what has already
    /// been captured. Triggering <paramref name="discardToken"/> abandons all frames and returns null.
    /// </summary>
    public async Task<Bitmap?> CaptureScrollingRegionAsync(
        Rectangle region,
        CancellationToken stopAndJoinToken,
        CancellationToken discardToken,
        IProgress<int>? frameProgress = null)
    {
        var frames = new List<Bitmap>();
        var appendedSlices = new List<(Bitmap Frame, int SourceStartY, int SliceHeight)>();

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(stopAndJoinToken, discardToken);
        var waitToken = linkedCts.Token;

        try
        {
            if (discardToken.IsCancellationRequested)
            {
                return null;
            }

            try
            {
                await _delayAsync(InitialDelayMs, waitToken);
            }
            catch (OperationCanceledException)
            {
                if (discardToken.IsCancellationRequested)
                {
                    return null;
                }
            }

            if (discardToken.IsCancellationRequested)
            {
                return null;
            }

            var first = _captureRegion(region);
            frames.Add(first);
            appendedSlices.Add((first, 0, first.Height));
            frameProgress?.Report(1);

            int totalHeight = first.Height;
            int noChangeCount = 0;
            int centerX = region.Left + region.Width / 2;
            int centerY = region.Top + region.Height / 2;

            for (int step = 1; step < MaxFrames; step++)
            {
                if (discardToken.IsCancellationRequested)
                {
                    return null;
                }

                if (stopAndJoinToken.IsCancellationRequested || totalHeight >= MaxTotalHeight)
                {
                    break;
                }

                _scrollDown(centerX, centerY, 4);

                try
                {
                    await _delayAsync(ScrollDelayMs, waitToken);
                }
                catch (OperationCanceledException)
                {
                    if (discardToken.IsCancellationRequested)
                    {
                        return null;
                    }
                    // Stop was pressed during the delay: keep and join everything captured so far.
                    break;
                }

                if (discardToken.IsCancellationRequested)
                {
                    return null;
                }

                if (stopAndJoinToken.IsCancellationRequested)
                {
                    break;
                }

                var next = _captureRegion(region);
                frames.Add(next);

                var prev = frames[frames.Count - 2];
                if (AreFramesVirtuallyIdentical(prev, next))
                {
                    noChangeCount++;
                    if (noChangeCount >= 2)
                    {
                        break;
                    }
                    continue;
                }

                noChangeCount = 0;

                // Find vertical overlap so we only append newly scrolled content.
                int overlapNewContentStartY = FindNewContentStartY(prev, next);
                int newSliceHeight = next.Height - overlapNewContentStartY;

                if (newSliceHeight <= 4)
                {
                    noChangeCount++;
                    if (noChangeCount >= 2) break;
                    continue;
                }

                if (totalHeight + newSliceHeight > MaxTotalHeight)
                {
                    newSliceHeight = MaxTotalHeight - totalHeight;
                }

                appendedSlices.Add((next, overlapNewContentStartY, newSliceHeight));
                totalHeight += newSliceHeight;
                frameProgress?.Report(appendedSlices.Count);
            }

            if (discardToken.IsCancellationRequested || appendedSlices.Count == 0)
            {
                return null;
            }

            var stitched = new Bitmap(region.Width, Math.Max(1, totalHeight), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(stitched))
            {
                int destY = 0;
                foreach (var (frame, srcY, sliceH) in appendedSlices)
                {
                    if (sliceH <= 0) continue;
                    g.DrawImage(
                        frame,
                        new Rectangle(0, destY, region.Width, sliceH),
                        new Rectangle(0, srcY, region.Width, sliceH),
                        GraphicsUnit.Pixel);
                    destY += sliceH;
                }
            }

            return stitched;
        }
        finally
        {
            foreach (var f in frames)
            {
                f.Dispose();
            }
        }
    }

    private static bool AreFramesVirtuallyIdentical(Bitmap a, Bitmap b)
    {
        if (a.Width != b.Width || a.Height != b.Height) return false;

        var rect = new Rectangle(0, 0, a.Width, a.Height);
        var da = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            long diffSum = 0;
            long samples = 0;
            int stepX = Math.Max(1, a.Width / 80);
            int stepY = Math.Max(1, a.Height / 80);

            unsafe
            {
                byte* pa = (byte*)da.Scan0;
                byte* pb = (byte*)db.Scan0;

                for (int y = 0; y < a.Height; y += stepY)
                {
                    byte* rowA = pa + y * da.Stride;
                    byte* rowB = pb + y * db.Stride;
                    for (int x = 0; x < a.Width; x += stepX)
                    {
                        int off = x * 4;
                        diffSum += Math.Abs(rowA[off] - rowB[off])
                                 + Math.Abs(rowA[off + 1] - rowB[off + 1])
                                 + Math.Abs(rowA[off + 2] - rowB[off + 2]);
                        samples += 3;
                    }
                }
            }

            double avgDiff = samples > 0 ? (double)diffSum / samples : 0;
            return avgDiff < 1.5;
        }
        finally
        {
            a.UnlockBits(da);
            b.UnlockBits(db);
        }
    }

    /// <summary>
    /// Searches the new frame for a horizontal band taken from the lower-middle of the previous frame
    /// (avoiding sticky headers/footers) and returns the Y coordinate in `next` where new content begins.
    /// </summary>
    private static int FindNewContentStartY(Bitmap prev, Bitmap next)
    {
        int height = prev.Height;
        int width = prev.Width;

        // Avoid top 12% and bottom 12% so sticky navbars/footers don't distort matching
        int safeTop = height > 220 ? (int)(height * 0.12) : 0;
        int safeBottom = height > 220 ? (int)(height * 0.88) : height;
        int safeHeight = Math.Max(30, safeBottom - safeTop);

        int bandHeight = Math.Clamp(safeHeight / 4, 24, 90);
        int templateTopY = safeBottom - bandHeight;
        int templateBottomY = templateTopY + bandHeight;

        var rect = new Rectangle(0, 0, width, height);
        var da = prev.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = next.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

        try
        {
            int xStart = width > 80 ? (int)(width * 0.08) : 0;
            int xEnd = width > 80 ? (int)(width * 0.92) : width;
            int xStep = Math.Max(1, (xEnd - xStart) / 96);
            int yStep = 2;

            int bestCandidateY = -1;
            double bestError = double.MaxValue;

            unsafe
            {
                byte* pa = (byte*)da.Scan0;
                byte* pb = (byte*)db.Scan0;

                // Candidate Y in `next` where `templateTopY` now appears (must be <= templateTopY because content scrolled up)
                int maxSearchY = templateTopY - 4;
                for (int candY = safeTop; candY <= maxSearchY; candY++)
                {
                    long err = 0;
                    long count = 0;

                    for (int dy = 0; dy < bandHeight; dy += yStep)
                    {
                        byte* rowPrev = pa + (templateTopY + dy) * da.Stride;
                        byte* rowNext = pb + (candY + dy) * db.Stride;

                        for (int x = xStart; x < xEnd; x += xStep)
                        {
                            int off = x * 4;
                            err += Math.Abs(rowPrev[off] - rowNext[off])
                                 + Math.Abs(rowPrev[off + 1] - rowNext[off + 1])
                                 + Math.Abs(rowPrev[off + 2] - rowNext[off + 2]);
                            count += 3;
                        }

                        // Early exit if already worse than current best
                        if (count > 0 && (double)err / count > bestError * 1.15)
                        {
                            break;
                        }
                    }

                    if (count == 0) continue;
                    double meanErr = (double)err / count;
                    if (meanErr < bestError)
                    {
                        bestError = meanErr;
                        bestCandidateY = candY;
                    }
                }
            }

            if (bestCandidateY >= 0 && bestError < 14.0)
            {
                // Content in `next` up to (bestCandidateY + bandHeight) corresponds to up to `templateBottomY` in `prev`.
                // Note: `prev` also already rendered rows [templateBottomY .. height], so skip that many rows in `next` as well!
                int alreadyCapturedBelowBand = height - templateBottomY;
                int startY = bestCandidateY + bandHeight + alreadyCapturedBelowBand;
                return Math.Clamp(startY, 0, height);
            }

            // Fallback if no clean overlap found (e.g. massive scroll jump): keep bottom 55%
            return (int)(height * 0.45);
        }
        finally
        {
            prev.UnlockBits(da);
            next.UnlockBits(db);
        }
    }
}
