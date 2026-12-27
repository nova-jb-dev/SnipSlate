using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media.Imaging;
using SnipSlate.Native;

namespace SnipSlate.Services;

public sealed record ThumbnailResult(BitmapSource? Thumbnail, TimeSpan? Duration);

public readonly record struct ThumbnailCacheKey(string NormalizedPath, long LastWriteUtcTicks, int DecodeWidth);

/// <summary>
/// In-memory thumbnail and video-duration cache keyed by file path and modified time.
/// Loads thumbnails off the UI thread and never writes photo thumbnails to disk.
/// </summary>
public sealed class ThumbnailCacheService : IDisposable
{
    private readonly ConcurrentDictionary<ThumbnailCacheKey, ThumbnailResult> _cache = new();
    private readonly BlockingCollection<Action> _staQueue = new();
    private readonly Thread _staWorker;
    private readonly Func<string, MediaKind, int, ThumbnailResult> _loader;
    private volatile bool _disposed;

    public ThumbnailCacheService()
        : this(DefaultLoad)
    {
    }

    internal ThumbnailCacheService(Func<string, MediaKind, int, ThumbnailResult> loader)
    {
        _loader = loader ?? throw new ArgumentNullException(nameof(loader));
        _staWorker = new Thread(RunStaLoop)
        {
            IsBackground = true,
            Name = "SnipSlate-Thumbnail-STA"
        };
        if (OperatingSystem.IsWindows())
        {
            _staWorker.SetApartmentState(ApartmentState.STA);
        }
        _staWorker.Start();
    }

    public static ThumbnailCacheKey BuildKey(string filePath, DateTime lastWriteTimeUtc, int decodeWidth)
    {
        string normalized = Path.GetFullPath(filePath).ToLowerInvariant();
        return new ThumbnailCacheKey(normalized, lastWriteTimeUtc.Ticks, decodeWidth);
    }

    public bool TryGetCached(string filePath, DateTime lastWriteTimeUtc, int decodeWidth, out ThumbnailResult result)
    {
        var key = BuildKey(filePath, lastWriteTimeUtc, decodeWidth);
        return _cache.TryGetValue(key, out result!);
    }

    public Task<ThumbnailResult> GetOrLoadAsync(
        string filePath,
        MediaKind kind,
        DateTime lastWriteTimeUtc,
        int decodeWidth = 300,
        CancellationToken cancellationToken = default)
    {
        var key = BuildKey(filePath, lastWriteTimeUtc, decodeWidth);
        if (_cache.TryGetValue(key, out var cached))
        {
            return Task.FromResult(cached);
        }

        if (kind == MediaKind.Image)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return LoadAndStore(key, filePath, kind, decodeWidth);
            }, cancellationToken);
        }

        // Video thumbnails and shell property queries run on a dedicated background STA worker
        // so Windows Shell IShellItemImageFactory handlers work reliably off the UI thread.
        var tcs = new TaskCompletionSource<ThumbnailResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_disposed)
        {
            tcs.TrySetResult(new ThumbnailResult(null, null));
            return tcs.Task;
        }

        try
        {
            _staQueue.Add(() =>
            {
                if (cancellationToken.IsCancellationRequested || _disposed)
                {
                    tcs.TrySetCanceled();
                    return;
                }

                try
                {
                    tcs.TrySetResult(LoadAndStore(key, filePath, kind, decodeWidth));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
        }
        catch (InvalidOperationException)
        {
            tcs.TrySetResult(new ThumbnailResult(null, null));
        }

        return tcs.Task;
    }

    public void InvalidatePath(string filePath)
    {
        string normalized = Path.GetFullPath(filePath).ToLowerInvariant();
        foreach (var k in _cache.Keys)
        {
            if (string.Equals(k.NormalizedPath, normalized, StringComparison.Ordinal))
            {
                _cache.TryRemove(k, out _);
            }
        }
    }

    private ThumbnailResult LoadAndStore(ThumbnailCacheKey key, string filePath, MediaKind kind, int decodeWidth)
    {
        if (_cache.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var loaded = _loader(filePath, kind, decodeWidth);

        // Evict any older timestamp entries for the same file path
        foreach (var k in _cache.Keys)
        {
            if (string.Equals(k.NormalizedPath, key.NormalizedPath, StringComparison.Ordinal) &&
                k.DecodeWidth == key.DecodeWidth &&
                k.LastWriteUtcTicks != key.LastWriteUtcTicks)
            {
                _cache.TryRemove(k, out _);
            }
        }

        _cache[key] = loaded;
        return loaded;
    }

    private static ThumbnailResult DefaultLoad(string filePath, MediaKind kind, int decodeWidth)
    {
        if (!File.Exists(filePath)) return new ThumbnailResult(null, null);

        if (kind == MediaKind.Image)
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = Math.Max(64, decodeWidth);
                bmp.UriSource = new Uri(filePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return new ThumbnailResult(bmp, null);
            }
            catch
            {
                return new ThumbnailResult(null, null);
            }
        }

        int thumbW = Math.Max(120, decodeWidth);
        int thumbH = (int)Math.Round(thumbW * 9.0 / 16.0);
        var frame = Win32Native.TryGetShellThumbnail(filePath, thumbW, thumbH);
        var duration = Win32Native.TryGetShellMediaDuration(filePath);
        return new ThumbnailResult(frame, duration);
    }

    private void RunStaLoop()
    {
        foreach (var work in _staQueue.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch
            {
                // Individual tasks handle their own exceptions via TaskCompletionSource
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _staQueue.CompleteAdding();
    }
}
