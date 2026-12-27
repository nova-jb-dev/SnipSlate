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
    /// luminance shift per cell, then apply three separable edge-clamped box blurs.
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

        var ys = BuildEdges(height, ny);
        var xs = BuildEdges(width, nx);

        int pixelCount = width * height;
        double stdDev = ComputeRgbStdDev(regionBgra32, pixelCount);
        double amp = Math.Min(12.0, stdDev * 0.35);

        var rBuf = new double[pixelCount];
        var gBuf = new double[pixelCount];
        var bBuf = new double[pixelCount];
        var rng = new Random(seed);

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

                double sumR = 0;
                double sumG = 0;
                double sumB = 0;
                int count = 0;

                for (int y = yStart; y < yEnd; y++)
                {
                    int rowOffset = y * width * 4;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        int idx = rowOffset + x * 4;
                        sumB += regionBgra32[idx];
                        sumG += regionBgra32[idx + 1];
                        sumR += regionBgra32[idx + 2];
                        count++;
                    }
                }

                double shift = (rng.NextDouble() * 2.0 - 1.0) * amp;
                double avgR = (count > 0 ? sumR / count : 0) + shift;
                double avgG = (count > 0 ? sumG / count : 0) + shift;
                double avgB = (count > 0 ? sumB / count : 0) + shift;

                for (int y = yStart; y < yEnd; y++)
                {
                    int rowBase = y * width;
                    for (int x = xStart; x < xEnd; x++)
                    {
                        int p = rowBase + x;
                        rBuf[p] = avgR;
                        gBuf[p] = avgG;
                        bBuf[p] = avgB;
                    }
                }
            }
        }

        int radius = Math.Max(1, cell / 4);
        var scratchR = new double[pixelCount];
        var scratchG = new double[pixelCount];
        var scratchB = new double[pixelCount];
        var prefix = new double[Math.Max(width, height) + 2 * radius + 1];

        for (int pass = 0; pass < 3; pass++)
        {
            BoxBlurChannel(rBuf, scratchR, width, height, radius, prefix);
            BoxBlurChannel(gBuf, scratchG, width, height, radius, prefix);
            BoxBlurChannel(bBuf, scratchB, width, height, radius, prefix);
        }

        var output = new byte[expectedLength];
        for (int p = 0; p < pixelCount; p++)
        {
            int idx = p * 4;
            output[idx] = ClampByte(bBuf[p]);
            output[idx + 1] = ClampByte(gBuf[p]);
            output[idx + 2] = ClampByte(rBuf[p]);
            output[idx + 3] = 255;
        }

        return output;
    }

    public static bool Intersects(PixelRegion a, PixelRegion b)
    {
        return !a.IsEmpty && !b.IsEmpty &&
               a.X < b.X + b.Width && a.X + a.Width > b.X &&
               a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;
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
    /// Extracts <paramref name="blurBounds"/> from <paramref name="imageBgra32"/>, masks all pixels
    /// covered by <paramref name="redactRegions"/> to #000000 before blurring, runs the blur,
    /// and ensures pixels covered by any Redact remain #000000.
    /// </summary>
    public static byte[] RenderBlurWithRedactsBgra32(
        ReadOnlySpan<byte> imageBgra32,
        int imageWidth,
        int imageHeight,
        PixelRegion blurBounds,
        IReadOnlyList<PixelRegion>? redactRegions,
        int strength,
        int seed)
    {
        if (blurBounds.IsEmpty) return Array.Empty<byte>();

        byte[] regionPixels = ExtractRegionBgra32(imageBgra32, imageWidth, imageHeight, blurBounds);
        ApplyRedactMasksToRegionBgra32(regionPixels, blurBounds, redactRegions);
        byte[] blurred = RenderBlurBgra32(regionPixels, blurBounds.Width, blurBounds.Height, strength, seed);
        ApplyRedactMasksToRegionBgra32(blurred, blurBounds, redactRegions);
        return blurred;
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

    private static double ComputeRgbStdDev(ReadOnlySpan<byte> bgra, int pixelCount)
    {
        if (pixelCount <= 0) return 0;

        double sum = 0;
        for (int p = 0; p < pixelCount; p++)
        {
            int idx = p * 4;
            sum += bgra[idx] + bgra[idx + 1] + bgra[idx + 2];
        }

        double totalChannels = pixelCount * 3.0;
        double mean = sum / totalChannels;

        double sqDiff = 0;
        for (int p = 0; p < pixelCount; p++)
        {
            int idx = p * 4;
            double db = bgra[idx] - mean;
            double dg = bgra[idx + 1] - mean;
            double dr = bgra[idx + 2] - mean;
            sqDiff += db * db + dg * dg + dr * dr;
        }

        return Math.Sqrt(sqDiff / totalChannels);
    }

    private static void BoxBlurChannel(
        double[] buffer,
        double[] temp,
        int width,
        int height,
        int radius,
        double[] prefix)
    {
        int k = 2 * radius + 1;
        double invK = 1.0 / k;

        // Vertical pass: buffer -> temp (with edge padding)
        int paddedH = height + 2 * radius;
        for (int x = 0; x < width; x++)
        {
            prefix[0] = 0;
            for (int py = 0; py < paddedH; py++)
            {
                int sy = Math.Clamp(py - radius, 0, height - 1);
                prefix[py + 1] = prefix[py] + buffer[sy * width + x];
            }

            for (int y = 0; y < height; y++)
            {
                temp[y * width + x] = (prefix[y + k] - prefix[y]) * invK;
            }
        }

        // Horizontal pass: temp -> buffer (with edge padding)
        int paddedW = width + 2 * radius;
        for (int y = 0; y < height; y++)
        {
            int rowBase = y * width;
            prefix[0] = 0;
            for (int px = 0; px < paddedW; px++)
            {
                int sx = Math.Clamp(px - radius, 0, width - 1);
                prefix[px + 1] = prefix[px] + temp[rowBase + sx];
            }

            for (int x = 0; x < width; x++)
            {
                buffer[rowBase + x] = (prefix[x + k] - prefix[x]) * invK;
            }
        }
    }

    private static byte ClampByte(double value)
    {
        if (value <= 0) return 0;
        if (value >= 255) return 255;
        return (byte)Math.Round(value);
    }
}
