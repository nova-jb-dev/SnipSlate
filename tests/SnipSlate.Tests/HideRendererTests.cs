using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnipSlate.Helpers;
using SnipSlate.Services;
using Xunit;
using Color = System.Drawing.Color;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Rectangle = System.Drawing.Rectangle;

namespace SnipSlate.Tests;

public sealed class HideRendererTests
{
    [Fact]
    public void ComputePixelBounds_RoundsOutwardsAndClipsToImage()
    {
        var inner = HideRenderer.ComputePixelBounds(10.3, 20.7, 50.2, 30.1, 200, 120);
        Assert.Equal(new PixelRegion(10, 20, 51, 31), inner);

        // Dragged partially past top-left edge
        var topLeft = HideRenderer.ComputePixelBounds(-15.2, -8.9, 40.5, 25.3, 200, 120);
        Assert.Equal(new PixelRegion(0, 0, 26, 17), topLeft);

        // Dragged partially past bottom-right edge
        var bottomRight = HideRenderer.ComputePixelBounds(180.6, 105.4, 50.0, 30.0, 200, 120);
        Assert.Equal(new PixelRegion(180, 105, 20, 15), bottomRight);

        // Completely outside image
        var outside = HideRenderer.ComputePixelBounds(-60, 10, 40, 20, 200, 120);
        Assert.True(outside.IsEmpty);
    }

    [Fact]
    public void Redact_FractionalCoordinates_NoisyImage_ExportedPngIsExactlyBlackIncludingEdges()
    {
        const int imgW = 200;
        const int imgH = 120;
        byte[] noisy = CreateNoisyBgra32(imgW, imgH, seed: 42);

        double left = 20.3;
        double top = 15.7;
        double width = 60.4;
        double height = 35.6;

        var expectedBounds = HideRenderer.ComputePixelBounds(left, top, width, height, imgW, imgH);
        Assert.Equal(20, expectedBounds.X);
        Assert.Equal(15, expectedBounds.Y);
        Assert.Equal(61, expectedBounds.Width);
        Assert.Equal(37, expectedBounds.Height);

        string tempPng = Path.Combine(Path.GetTempPath(), $"snipslate_redact_test_{Guid.NewGuid():N}.png");
        try
        {
            StaTestHost.Run(() =>
            {
                var baseWb = new WriteableBitmap(imgW, imgH, 96, 96, PixelFormats.Bgra32, null);
                baseWb.WritePixels(new Int32Rect(0, 0, imgW, imgH), noisy, imgW * 4, 0);
                baseWb.Freeze();

                byte[] redactPixels = HideRenderer.RenderRedactBgra32(expectedBounds.Width, expectedBounds.Height);
                var redactWb = new WriteableBitmap(expectedBounds.Width, expectedBounds.Height, 96, 96, PixelFormats.Bgra32, null);
                redactWb.WritePixels(new Int32Rect(0, 0, expectedBounds.Width, expectedBounds.Height), redactPixels, expectedBounds.Width * 4, 0);
                redactWb.Freeze();

                var surface = new Grid { Width = imgW, Height = imgH };
                surface.Children.Add(new System.Windows.Controls.Image { Source = baseWb, Stretch = Stretch.None });

                var canvas = new Canvas { Width = imgW, Height = imgH };
                var redactImg = new System.Windows.Controls.Image
                {
                    Source = redactWb,
                    Width = expectedBounds.Width,
                    Height = expectedBounds.Height,
                    Stretch = Stretch.Fill,
                    SnapsToDevicePixels = true
                };
                RenderOptions.SetBitmapScalingMode(redactImg, BitmapScalingMode.NearestNeighbor);
                RenderOptions.SetEdgeMode(redactImg, EdgeMode.Aliased);
                Canvas.SetLeft(redactImg, expectedBounds.X);
                Canvas.SetTop(redactImg, expectedBounds.Y);
                canvas.Children.Add(redactImg);
                surface.Children.Add(canvas);

                surface.Measure(new System.Windows.Size(imgW, imgH));
                surface.Arrange(new Rect(0, 0, imgW, imgH));
                surface.UpdateLayout();

                var rtb = new RenderTargetBitmap(imgW, imgH, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(surface);
                ImageHelpers.SaveBitmapSourceAsPng(rtb, tempPng);
            });

            using var stream = File.OpenRead(tempPng);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);

            Assert.Equal(imgW, frame.PixelWidth);
            Assert.Equal(imgH, frame.PixelHeight);

            var exported = new byte[imgW * imgH * 4];
            frame.CopyPixels(exported, imgW * 4, 0);

            int xStart = (int)Math.Floor(left);
            int yStart = (int)Math.Floor(top);
            int xEnd = (int)Math.Ceiling(left + width);
            int yEnd = (int)Math.Ceiling(top + height);

            for (int y = yStart; y < yEnd; y++)
            {
                for (int x = xStart; x < xEnd; x++)
                {
                    int idx = (y * imgW + x) * 4;
                    Assert.Equal(0, exported[idx]);     // B
                    Assert.Equal(0, exported[idx + 1]); // G
                    Assert.Equal(0, exported[idx + 2]); // R
                    Assert.Equal(255, exported[idx + 3]); // A
                }
            }

            // Confirm untouched pixel just outside the redacted boundary kept its noisy color
            int outsideIdx = ((yStart - 1) * imgW + (xStart - 1)) * 4;
            Assert.Equal(noisy[outsideIdx], exported[outsideIdx]);
            Assert.Equal(noisy[outsideIdx + 1], exported[outsideIdx + 1]);
            Assert.Equal(noisy[outsideIdx + 2], exported[outsideIdx + 2]);
        }
        finally
        {
            if (File.Exists(tempPng)) File.Delete(tempPng);
        }
    }

    [Fact]
    public void Blur_OutputIsAlwaysFullyOpaque()
    {
        const int w = 96;
        const int h = 48;
        byte[] input = CreateNoisyBgra32(w, h, seed: 7);
        // Set semi-transparent and zero alpha values in input
        for (int p = 0; p < w * h; p++)
        {
            input[p * 4 + 3] = (byte)(p % 256);
        }

        byte[] output = HideRenderer.RenderBlurBgra32(input, w, h, strength: 5, seed: 1234);

        Assert.Equal(input.Length, output.Length);
        for (int p = 0; p < w * h; p++)
        {
            Assert.Equal(255, output[p * 4 + 3]);
        }
    }

    [Fact]
    public void Blur_SameSeedGivesIdenticalResult_DifferentSeedChangesOutput()
    {
        const int w = 120;
        const int h = 60;
        byte[] input = CreateNoisyBgra32(w, h, seed: 99);

        byte[] first = HideRenderer.RenderBlurBgra32(input, w, h, strength: 5, seed: 2026);
        byte[] second = HideRenderer.RenderBlurBgra32(input, w, h, strength: 5, seed: 2026);
        byte[] differentSeed = HideRenderer.RenderBlurBgra32(input, w, h, strength: 5, seed: 9999);

        Assert.Equal(first, second);
        Assert.NotEqual(first, differentSeed);
    }

    [Fact]
    public void Blur_ChangingPixelsOutsideMarkedAreaChangesNothingInside()
    {
        const int imgW = 180;
        const int imgH = 100;
        var region = new PixelRegion(40, 25, 90, 40);

        byte[] imgA = CreateNoisyBgra32(imgW, imgH, seed: 10);
        byte[] imgB = (byte[])imgA.Clone();

        // Replace EVERY pixel outside `region` in imgB with extreme contrasting values
        for (int y = 0; y < imgH; y++)
        {
            for (int x = 0; x < imgW; x++)
            {
                bool inside = x >= region.X && x < region.X + region.Width &&
                              y >= region.Y && y < region.Y + region.Height;
                if (inside) continue;

                int idx = (y * imgW + x) * 4;
                imgB[idx] = 255;
                imgB[idx + 1] = 0;
                imgB[idx + 2] = 255;
                imgB[idx + 3] = 255;
            }
        }

        byte[] cropA = HideRenderer.ExtractRegionBgra32(imgA, imgW, imgH, region);
        byte[] cropB = HideRenderer.ExtractRegionBgra32(imgB, imgW, imgH, region);

        byte[] blurA = HideRenderer.RenderBlurBgra32(cropA, region.Width, region.Height, strength: 5, seed: 555);
        byte[] blurB = HideRenderer.RenderBlurBgra32(cropB, region.Width, region.Height, strength: 5, seed: 555);

        Assert.Equal(blurA, blurB);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BlurOverlappingRedact_InBothOrders_ChangingPixelsUnderRedactChangesNothingInOutput(bool redactFirst)
    {
        const int imgW = 200;
        const int imgH = 120;
        var redactBounds = new PixelRegion(50, 30, 60, 40);
        var blurBounds = new PixelRegion(30, 20, 110, 60);

        byte[] imgA = CreateNoisyBgra32(imgW, imgH, seed: 101);
        byte[] imgB = (byte[])imgA.Clone();

        // Completely replace original pixels under the Redact region in imgB
        for (int y = redactBounds.Y; y < redactBounds.Y + redactBounds.Height; y++)
        {
            for (int x = redactBounds.X; x < redactBounds.X + redactBounds.Width; x++)
            {
                int idx = (y * imgW + x) * 4;
                imgB[idx] = 250;
                imgB[idx + 1] = 250;
                imgB[idx + 2] = 250;
                imgB[idx + 3] = 255;
            }
        }

        byte[] outA = CompositeBlurAndRedact(imgA, imgW, imgH, blurBounds, redactBounds, redactFirst);
        byte[] outB = CompositeBlurAndRedact(imgB, imgW, imgH, blurBounds, redactBounds, redactFirst);

        Assert.Equal(outA, outB);

        // Every pixel inside the Redact area must remain pure opaque #000000 in both orders
        for (int y = redactBounds.Y; y < redactBounds.Y + redactBounds.Height; y++)
        {
            for (int x = redactBounds.X; x < redactBounds.X + redactBounds.Width; x++)
            {
                int idx = (y * imgW + x) * 4;
                Assert.Equal(0, outA[idx]);
                Assert.Equal(0, outA[idx + 1]);
                Assert.Equal(0, outA[idx + 2]);
                Assert.Equal(255, outA[idx + 3]);
            }
        }
    }

    private static byte[] CompositeBlurAndRedact(
        byte[] sourceImage,
        int imgW,
        int imgH,
        PixelRegion blurBounds,
        PixelRegion redactBounds,
        bool redactFirst)
    {
        var canvas = (byte[])sourceImage.Clone();
        var redacts = new[] { redactBounds };
        byte[] redactPixels = HideRenderer.RenderRedactBgra32(redactBounds.Width, redactBounds.Height);
        byte[] blurPixels = HideRenderer.RenderBlurWithRedactsBgra32(
            sourceImage, imgW, imgH, blurBounds, redacts, strength: 5, seed: 777);

        if (redactFirst)
        {
            HideRenderer.BlitRegionBgra32(canvas, imgW, imgH, redactBounds, redactPixels);
            HideRenderer.BlitRegionBgra32(canvas, imgW, imgH, blurBounds, blurPixels);
        }
        else
        {
            HideRenderer.BlitRegionBgra32(canvas, imgW, imgH, blurBounds, blurPixels);
            HideRenderer.BlitRegionBgra32(canvas, imgW, imgH, redactBounds, redactPixels);
        }

        return canvas;
    }

    [Fact]
    public void BlurPreview_LargeRegion_IsOpaqueRespectsRedactsAndDownsamples()
    {
        const int w = 1500;
        const int h = 800;
        var redactBounds = new PixelRegion(200, 150, 300, 120);
        var blurBounds = new PixelRegion(0, 0, w, h);

        byte[] imgA = CreateNoisyBgra32(w, h, seed: 303);
        byte[] imgB = (byte[])imgA.Clone();
        for (int y = redactBounds.Y; y < redactBounds.Y + redactBounds.Height; y++)
        {
            for (int x = redactBounds.X; x < redactBounds.X + redactBounds.Width; x++)
            {
                int idx = (y * w + x) * 4;
                imgB[idx] = 240;
                imgB[idx + 1] = 240;
                imgB[idx + 2] = 240;
                imgB[idx + 3] = 255;
            }
        }

        var redacts = new[] { redactBounds };
        var (previewA, outW, outH) = HideRenderer.RenderBlurPreviewWithRedactsBgra32(
            imgA, w, h, blurBounds, redacts, strength: 5, seed: 777);
        var (previewB, outW2, outH2) = HideRenderer.RenderBlurPreviewWithRedactsBgra32(
            imgB, w, h, blurBounds, redacts, strength: 5, seed: 777);

        Assert.Equal(outW, outW2);
        Assert.Equal(outH, outH2);
        Assert.True(outW < w && outH < h);
        Assert.Equal(previewA, previewB);

        for (int p = 0; p < outW * outH; p++)
        {
            Assert.Equal(255, previewA[p * 4 + 3]);
        }
    }

    [Theory]
    [InlineData(1.0f)]
    [InlineData(2.0f)]
    public void Blur_HigherStrengthLeavesLessDetail_OnRenderedTextAt100And200Percent(float scale)
    {
        int width = (int)(260 * scale);
        int height = (int)(56 * scale);
        byte[] textPixels = RenderSyntheticTextBgra32("Sample-4817!", width, height, 16f * scale);

        double originalDetail = MeasureGradientEnergy(textPixels, width, height);
        double detailLow = MeasureAverageGradientEnergy(textPixels, width, height, strength: 1);
        double detailMid = MeasureAverageGradientEnergy(textPixels, width, height, strength: 5);
        double detailHigh = MeasureAverageGradientEnergy(textPixels, width, height, strength: 10);

        Assert.True(originalDetail > detailLow, $"Expected original ({originalDetail:F3}) > strength 1 ({detailLow:F3}) at {scale * 100}%");
        Assert.True(detailLow > detailMid, $"Expected strength 1 ({detailLow:F3}) > strength 5 ({detailMid:F3}) at {scale * 100}%");
        Assert.True(detailMid > detailHigh, $"Expected strength 5 ({detailMid:F3}) > strength 10 ({detailHigh:F3}) at {scale * 100}%");
    }

    private static double MeasureAverageGradientEnergy(byte[] input, int width, int height, int strength)
    {
        double total = 0;
        int[] seeds = { 11, 29, 73, 137, 251 };
        foreach (int seed in seeds)
        {
            byte[] blurred = HideRenderer.RenderBlurBgra32(input, width, height, strength, seed);
            total += MeasureGradientEnergy(blurred, width, height);
        }
        return total / seeds.Length;
    }

    private static double MeasureGradientEnergy(byte[] bgra, int width, int height)
    {
        double sum = 0;
        long count = 0;
        for (int y = 0; y < height - 1; y++)
        {
            for (int x = 0; x < width - 1; x++)
            {
                int i = (y * width + x) * 4;
                int right = i + 4;
                int down = ((y + 1) * width + x) * 4;

                double lum = 0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2];
                double lumR = 0.114 * bgra[right] + 0.587 * bgra[right + 1] + 0.299 * bgra[right + 2];
                double lumD = 0.114 * bgra[down] + 0.587 * bgra[down + 1] + 0.299 * bgra[down + 2];

                sum += Math.Abs(lum - lumR) + Math.Abs(lum - lumD);
                count++;
            }
        }
        return count > 0 ? sum / count : 0;
    }

    private static byte[] RenderSyntheticTextBgra32(string text, int width, int height, float fontSizePx)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(System.Drawing.FontFamily.GenericSansSerif, fontSizePx, System.Drawing.FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.FromArgb(24, 32, 47));
            g.DrawString(text, font, brush, new PointF(8f, height * 0.22f));
        }

        var rect = new Rectangle(0, 0, width, height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(
                    data.Scan0 + y * data.Stride,
                    bytes,
                    y * width * 4,
                    width * 4);
            }
            return bytes;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static byte[] CreateNoisyBgra32(int width, int height, int seed)
    {
        var rng = new Random(seed);
        var buf = new byte[width * height * 4];
        for (int p = 0; p < width * height; p++)
        {
            int idx = p * 4;
            // Ensure every noisy pixel is non-black so accidental bleed is immediately caught
            buf[idx] = (byte)rng.Next(40, 255);
            buf[idx + 1] = (byte)rng.Next(40, 255);
            buf[idx + 2] = (byte)rng.Next(40, 255);
            buf[idx + 3] = 255;
        }
        return buf;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
