namespace SnipSlate.Services;

public readonly record struct PixelRegion(int X, int Y, int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

/// <summary>
/// Pure pixel renderer for Hide marks (Blur and Redact). Contains no UI dependencies.
/// </summary>
public static class HideRenderer
{
    public const int DefaultBlurStrength = 5;
    public const int MinBlurStrength = 1;
    public const int MaxBlurStrength = 10;

    /// <summary>
    /// Rounds a floating-point region outwards to whole pixels (left/top down, right/bottom up)
    /// and clips it to the image dimensions.
    /// </summary>
    public static PixelRegion ComputePixelBounds(
        double left,
        double top,
        double width,
        double height,
        int imageWidth,
        int imageHeight)
    {
        if (imageWidth <= 0 || imageHeight <= 0 ||
            !double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width <= 0 || height <= 0)
        {
            return new PixelRegion(0, 0, 0, 0);
        }

        int x0 = (int)Math.Floor(left);
        int y0 = (int)Math.Floor(top);
        int x1 = (int)Math.Ceiling(left + width);
        int y1 = (int)Math.Ceiling(top + height);

        int clampedX0 = Math.Clamp(x0, 0, imageWidth);
        int clampedY0 = Math.Clamp(y0, 0, imageHeight);
        int clampedX1 = Math.Clamp(x1, 0, imageWidth);
        int clampedY1 = Math.Clamp(y1, 0, imageHeight);

        int clampedW = Math.Max(0, clampedX1 - clampedX0);
        int clampedH = Math.Max(0, clampedY1 - clampedY0);

        return new PixelRegion(clampedX0, clampedY0, clampedW, clampedH);
    }

    public static bool Intersects(PixelRegion a, PixelRegion b)
    {
        return !a.IsEmpty && !b.IsEmpty &&
               a.X < b.X + b.Width && a.X + a.Width > b.X &&
               a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
    }

    /// <summary>
    /// Produces a solid opaque #000000 BGRA32 buffer. No source image pixels are read.
    /// </summary>
    public static byte[] RenderRedactBgra32(int width, int height)
    {
        if (width <= 0 || height <= 0) return Array.Empty<byte>();

        var output = new byte[width * height * 4];
        for (int i = 3; i < output.Length; i += 4)
        {
            output[i] = 255;
        }
        return output;
    }

    /// <summary>
    /// Blurs a BGRA32 pixel buffer holding ONLY the pixels inside the marked area.
    /// Port of blur_reference.py: average in cells of (18 + 6 * strength) px, add a seeded random
    /// shift per cell, then apply three separable edge-clamped box blurs.
    /// Exploits separability of the piecewise-constant cell grid (H^3 o V^3) to avoid full-size
    /// double buffers while producing the exact same blurred image.
    /// Output is always fully opaque (alpha = 255).
    /// </summary>
    public static byte[] RenderBlurBgra32(
        ReadOnlySpan<byte> regionBgra32,
        int width,
        int height,
        int strength,
        int seed)
    {
        if (width <= 0 || height <= 0) return Array.Empty<byte>();

        int expectedLength = width * height * 4;
        if (regionBgra32.Length < expectedLength)
        {
            throw new ArgumentException($"Expected at least {expectedLength} bytes for {width}x{height} BGRA32 buffer.", nameof(regionBgra32));
        }

        strength = Math.Clamp(strength, MinBlurStrength, MaxBlurStrength);
        int cell = 18 + 6 * strength; // strength 1..10 -> 24..78 px
        int ny = Math.Max(1, (int)Math.Round(height / (double)cell, MidpointRounding.ToEven));
        int nx = Math.Max(1, (int)Math.Round(width / (double)cell, MidpointRounding.ToEven));

        int[] ys = BuildEdges(height, ny);
        int[] xs = BuildEdges(width, nx);

        var cellR = new float[ny * nx];
        var cellG = new float[ny * nx];
        var cellB = new float[ny * nx];

        long totalSum = 0;
        long totalSumSq = 0;
        long totalChannels = (long)width * height * 3;
        int stride = width * 4;

        for (int i = 0; i < ny; i++)
        {
            int yStart = ys[i];
            int yEnd = ys[i + 1];
            if (yEnd <= yStart) continue;

            for (int j = 0; j < nx; j++)
            {
                int xStart = xs[j];
                int xEnd = xs[j + 1];
                if (xEnd <= xStart) continue;

                long sumR = 0;
                long sumG = 0;
                long sumB = 0;
                int count = 0;

                for (int y = yStart; y < yEnd; y++)
                {
                    int rowOffset = y * stride;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        int idx = rowOffset + x * 4;
                        int b = regionBgra32[idx];
                        int g = regionBgra32[idx + 1];
                        int r = regionBgra32[idx + 2];
                        sumB += b;
                        sumG += g;
                        sumR += r;
                        totalSumSq += b * b + g * g + r * r;
                        count++;
                    }
                }

                totalSum += sumR + sumG + sumB;
                int cellIdx = i * nx + j;
                if (count > 0)
                {
                    float inv = 1.0f / count;
                    cellR[cellIdx] = sumR * inv;
                    cellG[cellIdx] = sumG * inv;
                    cellB[cellIdx] = sumB * inv;
                }
            }
        }

        double amp = ComputeAmpFromMoments(totalSum, totalSumSq, totalChannels);
        ApplySeededShift(cellR, cellG, cellB, amp, seed);

        return RenderFromShiftedCells(cellR, cellG, cellB, ys, xs, ny, nx, width, height, Math.Max(1, cell / 4), outputWidth: width, outputHeight: height);
    }

    /// <summary>
    /// Masks pixels within <paramref name="regionBgra32"/> (covering <paramref name="regionBounds"/>)
    /// that overlap any region in <paramref name="redactRegions"/> to opaque #000000.
    /// </summary>
    public static void ApplyRedactMasksToRegionBgra32(
        Span<byte> regionBgra32,
        PixelRegion regionBounds,
        IReadOnlyList<PixelRegion>? redactRegions)
    {
        if (regionBounds.IsEmpty || redactRegions is null || redactRegions.Count == 0) return;

        int stride = regionBounds.Width * 4;
        foreach (var redact in redactRegions)
        {
            if (!Intersects(regionBounds, redact)) continue;

            int x0 = Math.Max(regionBounds.X, redact.X) - regionBounds.X;
            int y0 = Math.Max(regionBounds.Y, redact.Y) - regionBounds.Y;
            int x1 = Math.Min(regionBounds.X + regionBounds.Width, redact.X + redact.Width) - regionBounds.X;
            int y1 = Math.Min(regionBounds.Y + regionBounds.Height, redact.Y + redact.Height) - regionBounds.Y;

            for (int y = y0; y < y1; y++)
            {
                int rowOffset = y * stride;
                for (int x = x0; x < x1; x++)
                {
                    int idx = rowOffset + x * 4;
                    regionBgra32[idx] = 0;
                    regionBgra32[idx + 1] = 0;
                    regionBgra32[idx + 2] = 0;
                    regionBgra32[idx + 3] = 255;
                }
            }
        }
    }

    /// <summary>
    /// Renders an exact blur for <paramref name="blurBounds"/> directly from <paramref name="imageBgra32"/>
    /// without allocating an intermediate cropped image copy, treating every pixel covered by any
    /// Redact mark as #000000 both before and after blurring.
    /// </summary>
    public static byte[] RenderBlurWithRedactsBgra32(
        byte[] imageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion blurBounds,
        IReadOnlyList<PixelRegion>? redactRegions,
        int strength,
        int seed)
    {
        var (pixels, _, _) = RenderBlurWithRedactsCore(
            imageBgra32, imageWidth, imageHeight, blurBounds, redactRegions, strength, seed, maxPreviewPixels: 0);
        return pixels;
    }

    /// <summary>
    /// Renders a fast, coarser preview blur suitable for live dragging of very large regions.
    /// Never reveals unblurred or redacted pixels; caller replaces with exact full-res blur on release.
    /// </summary>
    public static (byte[] Pixels, int OutputWidth, int OutputHeight) RenderBlurPreviewWithRedactsBgra32(
        byte[] imageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion blurBounds,
        IReadOnlyList<PixelRegion>? redactRegions,
        int strength,
        int seed,
        int maxPreviewPixels = 200_000)
    {
        return RenderBlurWithRedactsCore(
            imageBgra32, imageWidth, imageHeight, blurBounds, redactRegions, strength, seed, Math.Max(1, maxPreviewPixels));
    }

    private static (byte[] Pixels, int OutputWidth, int OutputHeight) RenderBlurWithRedactsCore(
        byte[] imageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion blurBounds,
        IReadOnlyList<PixelRegion>? redactRegions,
        int strength,
        int seed,
        int maxPreviewPixels)
    {
        if (blurBounds.IsEmpty) return (Array.Empty<byte>(), 0, 0);

        int width = blurBounds.Width;
        int height = blurBounds.Height;
        strength = Math.Clamp(strength, MinBlurStrength, MaxBlurStrength);
        int cell = 18 + 6 * strength;
        int ny = Math.Max(1, (int)Math.Round(height / (double)cell, MidpointRounding.ToEven));
        int nx = Math.Max(1, (int)Math.Round(width / (double)cell, MidpointRounding.ToEven));

        int[] ys = BuildEdges(height, ny);
        int[] xs = BuildEdges(width, nx);

        // Filter to only Redact marks that actually overlap blurBounds, in local coordinates
        var localRedacts = FilterLocalRedacts(blurBounds, redactRegions);
        bool hasRedacts = localRedacts.Length > 0;

        // For drag previews of very large regions, subsample input pixels when averaging cells and output a smaller buffer
        int sampleStep = 1;
        int outW = width;
        int outH = height;
        if (maxPreviewPixels > 0 && (long)width * height > maxPreviewPixels)
        {
            double ratio = Math.Sqrt(((long)width * height) / (double)maxPreviewPixels);
            sampleStep = Math.Max(2, (int)Math.Ceiling(ratio));
            outW = Math.Max(1, (width + sampleStep - 1) / sampleStep);
            outH = Math.Max(1, (height + sampleStep - 1) / sampleStep);
        }

        var cellR = new float[ny * nx];
        var cellG = new float[ny * nx];
        var cellB = new float[ny * nx];

        int imgStride = imageWidth * 4;
        int originX = blurBounds.X;
        int originY = blurBounds.Y;

        long totalSum = 0;
        long totalSumSq = 0;
        long totalSamples = 0;

        var rowSums = new long[ny];
        var rowSumSqs = new long[ny];
        var rowSamples = new long[ny];

        void ProcessCellRow(int i)
        {
            int yStart = ys[i];
            int yEnd = ys[i + 1];
            if (yEnd <= yStart) return;

            long rSum = 0;
            long rSumSq = 0;
            long rCount = 0;

            for (int j = 0; j < nx; j++)
            {
                int xStart = xs[j];
                int xEnd = xs[j + 1];
                if (xEnd <= xStart) continue;

                long sumR = 0;
                long sumG = 0;
                long sumB = 0;
                int count = 0;

                for (int y = yStart; y < yEnd; y += sampleStep)
                {
                    int rowOffset = (originY + y) * imgStride;
                    for (int x = xStart; x < xEnd; x += sampleStep)
                    {
                        count++;
                        if (hasRedacts && IsCoveredByAny(x, y, localRedacts))
                        {
                            // Redacted pixel treated as (0, 0, 0)
                            continue;
                        }

                        int idx = rowOffset + (originX + x) * 4;
                        int b = imageBgra32[idx];
                        int g = imageBgra32[idx + 1];
                        int r = imageBgra32[idx + 2];
                        sumB += b;
                        sumG += g;
                        sumR += r;
                        rSumSq += b * b + g * g + r * r;
                    }
                }

                rSum += sumR + sumG + sumB;
                rCount += count;

                int cellIdx = i * nx + j;
                if (count > 0)
                {
                    float inv = 1.0f / count;
                    cellR[cellIdx] = sumR * inv;
                    cellG[cellIdx] = sumG * inv;
                    cellB[cellIdx] = sumB * inv;
                }
            }

            rowSums[i] = rSum;
            rowSumSqs[i] = rSumSq;
            rowSamples[i] = rCount;
        }

        if ((long)width * height >= 250_000 && ny >= 4 && sampleStep == 1)
        {
            Parallel.For(0, ny, ProcessCellRow);
        }
        else
        {
            for (int i = 0; i < ny; i++) ProcessCellRow(i);
        }

        for (int i = 0; i < ny; i++)
        {
            totalSum += rowSums[i];
            totalSumSq += rowSumSqs[i];
            totalSamples += rowSamples[i];
        }

        double amp = ComputeAmpFromMoments(totalSum, totalSumSq, totalSamples * 3);
        ApplySeededShift(cellR, cellG, cellB, amp, seed);

        int[] outYs = outH == height ? ys : BuildEdges(outH, ny);
        int[] outXs = outW == width ? xs : BuildEdges(outW, nx);
        int radius = outW == width && outH == height
            ? Math.Max(1, cell / 4)
            : Math.Max(1, (int)Math.Round(cell / (4.0 * sampleStep)));

        byte[] blurred = RenderFromShiftedCells(cellR, cellG, cellB, outYs, outXs, ny, nx, outW, outH, radius, outW, outH);

        if (hasRedacts)
        {
            if (outW == width && outH == height)
            {
                ApplyRedactMasksToRegionBgra32(blurred, blurBounds, redactRegions);
            }
            else
            {
                var scaledRedacts = new PixelRegion[localRedacts.Length];
                double sx = outW / (double)width;
                double sy = outH / (double)height;
                for (int r = 0; r < localRedacts.Length; r++)
                {
                    var lr = localRedacts[r];
                    scaledRedacts[r] = ComputePixelBounds(
                        lr.X * sx, lr.Y * sy, lr.Width * sx, lr.Height * sy, outW, outH);
                }
                ApplyRedactMasksToRegionBgra32(blurred, new PixelRegion(0, 0, outW, outH), scaledRedacts);
            }
        }

        return (blurred, outW, outH);
    }

    /// <summary>
    /// Extracts a cropped BGRA32 region from a full BGRA32 image buffer.
    /// </summary>
    public static byte[] ExtractRegionBgra32(
        ReadOnlySpan<byte> imageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion region)
    {
        if (region.IsEmpty) return Array.Empty<byte>();
        var result = new byte[region.Width * region.Height * 4];
        int srcStride = imageWidth * 4;
        int dstStride = region.Width * 4;

        for (int row = 0; row < region.Height; row++)
        {
            int srcOffset = (region.Y + row) * srcStride + region.X * 4;
            int dstOffset = row * dstStride;
            imageBgra32.Slice(srcOffset, dstStride).CopyTo(result.AsSpan(dstOffset, dstStride));
        }

        return result;
    }

    /// <summary>
    /// Copies a rendered BGRA32 region buffer directly onto a full BGRA32 image buffer at whole pixels.
    /// </summary>
    public static void BlitRegionBgra32(
        Span<byte> destImageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion region,
        ReadOnlySpan<byte> regionBgra32)
    {
        if (region.IsEmpty) return;
        int dstStride = imageWidth * 4;
        int srcStride = region.Width * 4;

        for (int row = 0; row < region.Height; row++)
        {
            int srcOffset = row * srcStride;
            int dstOffset = (region.Y + row) * dstStride + region.X * 4;
            regionBgra32.Slice(srcOffset, srcStride).CopyTo(destImageBgra32.Slice(dstOffset, srcStride));
        }
    }

    private static byte[] RenderFromShiftedCells(
        float[] cellR,
        float[] cellG,
        float[] cellB,
        int[] ys,
        int[] xs,
        int ny,
        int nx,
        int width,
        int height,
        int radius,
        int outputWidth,
        int outputHeight)
    {
        // Step 1: Apply 3 passes of 1D vertical box blur to each of the `nx` cell columns -> height x nx (float)
        var uR = new float[height * nx];
        var uG = new float[height * nx];
        var uB = new float[height * nx];

        var colSrcR = new float[height];
        var colSrcG = new float[height];
        var colSrcB = new float[height];
        var colTmp = new float[height];
        var vPrefix = new double[height + 2 * radius + 1];

        for (int j = 0; j < nx; j++)
        {
            for (int i = 0; i < ny; i++)
            {
                int yStart = ys[i];
                int yEnd = ys[i + 1];
                int cellIdx = i * nx + j;
                float vr = cellR[cellIdx];
                float vg = cellG[cellIdx];
                float vb = cellB[cellIdx];
                for (int y = yStart; y < yEnd; y++)
                {
                    colSrcR[y] = vr;
                    colSrcG[y] = vg;
                    colSrcB[y] = vb;
                }
            }

            BoxBlur1DThreePasses(colSrcR, colTmp, height, radius, vPrefix);
            BoxBlur1DThreePasses(colSrcG, colTmp, height, radius, vPrefix);
            BoxBlur1DThreePasses(colSrcB, colTmp, height, radius, vPrefix);

            for (int y = 0; y < height; y++)
            {
                int uj = y * nx + j;
                uR[uj] = colSrcR[y];
                uG[uj] = colSrcG[y];
                uB[uj] = colSrcB[y];
            }
        }

        // Step 2: Precompute exact sparse 1D horizontal 3-pass box blur weights for each output X
        BuildSparseHorizontalWeights(width, xs, nx, radius, out int[] wOffsets, out int[] wCols, out float[] wVals);

        // Step 3: Evaluate every output row using the tiny sparse horizontal taps
        var output = new byte[outputWidth * outputHeight * 4];
        int outStride = outputWidth * 4;

        void RenderRow(int y)
        {
            int uRow = y * nx;
            int outRow = y * outStride;
            for (int x = 0; x < outputWidth; x++)
            {
                int start = wOffsets[x];
                int end = wOffsets[x + 1];
                float r = 0;
                float g = 0;
                float b = 0;
                for (int t = start; t < end; t++)
                {
                    float w = wVals[t];
                    int uj = uRow + wCols[t];
                    r += w * uR[uj];
                    g += w * uG[uj];
                    b += w * uB[uj];
                }

                int idx = outRow + x * 4;
                output[idx] = ClampByte(b);
                output[idx + 1] = ClampByte(g);
                output[idx + 2] = ClampByte(r);
                output[idx + 3] = 255;
            }
        }

        if ((long)outputWidth * outputHeight >= 250_000)
        {
            Parallel.For(0, outputHeight, RenderRow);
        }
        else
        {
            for (int y = 0; y < outputHeight; y++) RenderRow(y);
        }

        return output;
    }

    private static void BuildSparseHorizontalWeights(
        int width,
        int[] xs,
        int nx,
        int radius,
        out int[] offsets,
        out int[] cols,
        out float[] vals)
    {
        // Each indicator J_j is 1 on [xs[j], xs[j+1]) and 0 elsewhere.
        // After 3 passes of box blur of radius r, its non-zero support lies inside [xs[j] - 3r, xs[j+1] + 3r).
        int reach = 3 * radius;
        var counts = new int[width];
        var perColumnStart = new int[nx];
        var perColumnValues = new float[nx][];

        int maxWinLen = 0;
        for (int j = 0; j < nx; j++)
        {
            int winStart = Math.Max(0, xs[j] - reach - 1);
            int winEnd = Math.Min(width, xs[j + 1] + reach + 1);
            int winLen = winEnd - winStart;
            if (winLen > maxWinLen) maxWinLen = winLen;
        }

        var buf = new float[Math.Max(1, maxWinLen)];
        var tmp = new float[Math.Max(1, maxWinLen)];
        var prefix = new double[Math.Max(1, maxWinLen) + 2 * radius + 1];

        for (int j = 0; j < nx; j++)
        {
            int winStart = Math.Max(0, xs[j] - reach - 1);
            int winEnd = Math.Min(width, xs[j + 1] + reach + 1);
            int winLen = winEnd - winStart;
            perColumnStart[j] = winStart;
            if (winLen <= 0)
            {
                perColumnValues[j] = Array.Empty<float>();
                continue;
            }

            Array.Clear(buf, 0, winLen);
            int fillStart = xs[j] - winStart;
            int fillEnd = xs[j + 1] - winStart;
            for (int k = fillStart; k < fillEnd; k++) buf[k] = 1.0f;

            BoxBlur1DThreePasses(buf, tmp, winLen, radius, prefix);

            var slice = new float[winLen];
            Array.Copy(buf, slice, winLen);
            perColumnValues[j] = slice;

            for (int k = 0; k < winLen; k++)
            {
                if (slice[k] > 1e-6f)
                {
                    counts[winStart + k]++;
                }
            }
        }

        offsets = new int[width + 1];
        for (int x = 0; x < width; x++)
        {
            offsets[x + 1] = offsets[x] + counts[x];
        }

        int totalEntries = offsets[width];
        cols = new int[totalEntries];
        vals = new float[totalEntries];
        var writePos = new int[width];
        Array.Copy(offsets, writePos, width);

        for (int j = 0; j < nx; j++)
        {
            int winStart = perColumnStart[j];
            float[] slice = perColumnValues[j];
            for (int k = 0; k < slice.Length; k++)
            {
                float w = slice[k];
                if (w > 1e-6f)
                {
                    int x = winStart + k;
                    int pos = writePos[x]++;
                    cols[pos] = j;
                    vals[pos] = w;
                }
            }
        }
    }

    private static void BoxBlur1DThreePasses(float[] data, float[] temp, int length, int radius, double[] prefix)
    {
        if (length <= 1 || radius <= 0) return;

        int k = 2 * radius + 1;
        double invK = 1.0 / k;
        int paddedLen = length + 2 * radius;

        for (int pass = 0; pass < 3; pass++)
        {
            prefix[0] = 0;
            for (int p = 0; p < paddedLen; p++)
            {
                int s = p - radius;
                if (s < 0) s = 0;
                else if (s >= length) s = length - 1;
                prefix[p + 1] = prefix[p] + data[s];
            }

            for (int i = 0; i < length; i++)
            {
                temp[i] = (float)((prefix[i + k] - prefix[i]) * invK);
            }

            Array.Copy(temp, data, length);
        }
    }

    private static PixelRegion[] FilterLocalRedacts(PixelRegion blurBounds, IReadOnlyList<PixelRegion>? redactRegions)
    {
        if (redactRegions is null || redactRegions.Count == 0) return Array.Empty<PixelRegion>();

        var list = new List<PixelRegion>();
        foreach (var redact in redactRegions)
        {
            if (!Intersects(blurBounds, redact)) continue;
            int x0 = Math.Max(blurBounds.X, redact.X) - blurBounds.X;
            int y0 = Math.Max(blurBounds.Y, redact.Y) - blurBounds.Y;
            int x1 = Math.Min(blurBounds.X + blurBounds.Width, redact.X + redact.Width) - blurBounds.X;
            int y1 = Math.Min(blurBounds.Y + blurBounds.Height, redact.Y + redact.Height) - blurBounds.Y;
            if (x1 > x0 && y1 > y0)
            {
                list.Add(new PixelRegion(x0, y0, x1 - x0, y1 - y0));
            }
        }
        return list.ToArray();
    }

    private static bool IsCoveredByAny(int localX, int localY, PixelRegion[] localRedacts)
    {
        for (int i = 0; i < localRedacts.Length; i++)
        {
            var r = localRedacts[i];
            if (localX >= r.X && localX < r.X + r.Width &&
                localY >= r.Y && localY < r.Y + r.Height)
            {
                return true;
            }
        }
        return false;
    }

    private static double ComputeAmpFromMoments(long sum, long sumSq, long count)
    {
        if (count <= 0) return 0;
        double mean = sum / (double)count;
        double variance = Math.Max(0.0, (sumSq / (double)count) - mean * mean);
        return Math.Min(12.0, Math.Sqrt(variance) * 0.35);
    }

    private static void ApplySeededShift(float[] cellR, float[] cellG, float[] cellB, double amp, int seed)
    {
        var rng = new Random(seed);
        for (int i = 0; i < cellR.Length; i++)
        {
            float shift = (float)((rng.NextDouble() * 2.0 - 1.0) * amp);
            cellR[i] += shift;
            cellG[i] += shift;
            cellB[i] += shift;
        }
    }

    private static int[] BuildEdges(int length, int count)
    {
        var edges = new int[count + 1];
        for (int i = 0; i < count; i++)
        {
            edges[i] = (int)(i * (double)length / count);
        }
        edges[count] = length;
        return edges;
    }

    private static byte ClampByte(float value)
    {
        if (value <= 0f) return 0;
        if (value >= 255f) return 255;
        return (byte)MathF.Round(value);
    }
}
