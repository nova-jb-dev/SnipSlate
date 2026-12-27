using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using PixelFormat = System.Drawing.Imaging.PixelFormat;
using Rectangle = System.Drawing.Rectangle;

namespace SnipSlate.Helpers;

public static class ImageHelpers
{
    public static BitmapSource ToBitmapSource(Bitmap bitmap)
    {
        var data = bitmap.LockBits(
            new Rectangle(0, 0, bitmap.Width, bitmap.Height),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);

        try
        {
            var source = BitmapSource.Create(
                data.Width,
                data.Height,
                96,
                96,
                PixelFormats.Pbgra32,
                null,
                data.Scan0,
                data.Stride * data.Height,
                data.Stride);
            source.Freeze();
            return source;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public static BitmapSource NormalizeTo96Dpi(BitmapSource source)
    {
        if (Math.Abs(source.DpiX - 96.0) < 0.01 && Math.Abs(source.DpiY - 96.0) < 0.01)
        {
            return source;
        }

        int w = source.PixelWidth;
        int h = source.PixelHeight;
        int stride = (w * source.Format.BitsPerPixel + 7) / 8;
        var pixels = new byte[h * stride];
        source.CopyPixels(pixels, stride, 0);

        var normalized = BitmapSource.Create(
            w,
            h,
            96.0,
            96.0,
            source.Format,
            source.Palette,
            pixels,
            stride);
        normalized.Freeze();
        return normalized;
    }

    public static BitmapSource LoadBitmapImageUnlocked(string filePath)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(filePath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return NormalizeTo96Dpi(bmp);
    }

    public static void WriteFileAtomically(string destPath, Action<string> writeToTempFile)
    {
        string dir = Path.GetDirectoryName(destPath) ?? ".";
        Directory.CreateDirectory(dir);
        DateTime? existingCreationUtc = File.Exists(destPath) ? File.GetCreationTimeUtc(destPath) : null;

        string tempPath = Path.Combine(dir, $".{Path.GetFileName(destPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            writeToTempFile(tempPath);

            if (File.Exists(destPath))
            {
                try
                {
                    File.Replace(tempPath, destPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (FileNotFoundException)
                {
                    File.Move(tempPath, destPath, overwrite: true);
                }
            }
            else
            {
                File.Move(tempPath, destPath);
            }

            if (existingCreationUtc.HasValue)
            {
                try { File.SetCreationTimeUtc(destPath, existingCreationUtc.Value); } catch { }
            }
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    public static void SaveBitmapSourceAsPng(BitmapSource source, string path)
    {
        WriteFileAtomically(path, tempPath =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            encoder.Save(fs);
            fs.Flush(flushToDisk: false);
        });
    }

    /// <summary>
    /// Creates a crisp black-and-white tiled checkerboard brush for selection borders.
    /// </summary>
    public static DrawingBrush CreateCheckerboardBorderBrush(int cellSize = 5)
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, cellSize * 2, cellSize * 2))));
        group.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(0, 0, cellSize, cellSize))));
        group.Children.Add(new GeometryDrawing(Brushes.Black, null, new RectangleGeometry(new Rect(cellSize, cellSize, cellSize, cellSize))));

        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, cellSize * 2, cellSize * 2),
            ViewportUnits = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return brush;
    }

    public static Color ParseHexColor(string hex, Color fallback)
    {
        try
        {
            return (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        }
        catch
        {
            return fallback;
        }
    }
}
