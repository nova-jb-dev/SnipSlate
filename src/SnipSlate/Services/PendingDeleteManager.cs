using System.IO;
using SnipSlate.Native;

namespace SnipSlate.Services;

public sealed record PendingDeleteEntry(string FilePath, DateTimeOffset CommitAtUtc, bool WasActiveInEditor);

/// <summary>
/// Manages non-blocking 6-second undoable deletes across both Editor and Library views.
/// Nothing is touched on disk until the undo window expires or FlushAll is called on tray-close/exit.
/// </summary>
public sealed class PendingDeleteManager
{
    public static readonly TimeSpan DefaultUndoWindow = TimeSpan.FromSeconds(6);

    private readonly List<PendingDeleteEntry> _pending = new();
    private readonly HashSet<string> _pendingPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _commitDelete;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _undoWindow;

    public PendingDeleteManager(
        Action<string> commitDelete,
        TimeSpan? undoWindow = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _commitDelete = commitDelete ?? throw new ArgumentNullException(nameof(commitDelete));
        _undoWindow = undoWindow ?? DefaultUndoWindow;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public static PendingDeleteManager CreateDefault(
        AnnotationPersistenceService annotations,
        ThumbnailCacheService thumbnailCache,
        SettingsService settings)
    {
        return new PendingDeleteManager(path =>
        {
            Win32Native.SendFileToRecycleBin(path);
            thumbnailCache.InvalidatePath(path);
            annotations.DeleteSidecarFiles(path);
            settings.RemoveRecentFile(path);
        });
    }

    public int PendingCount => _pending.Count;
    public bool HasPending => _pending.Count > 0;

    public bool IsPending(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        return _pendingPaths.Contains(Normalize(filePath));
    }

    public PendingDeleteEntry QueueDelete(string filePath, bool wasActiveInEditor)
    {
        string normalized = Normalize(filePath);
        _pending.RemoveAll(e => string.Equals(Normalize(e.FilePath), normalized, StringComparison.OrdinalIgnoreCase));
        var entry = new PendingDeleteEntry(filePath, _utcNow().Add(_undoWindow), wasActiveInEditor);
        _pending.Add(entry);
        _pendingPaths.Add(normalized);
        return entry;
    }

    public PendingDeleteEntry? TryUndoLast()
    {
        if (_pending.Count == 0) return null;
        var last = _pending[^1];
        _pending.RemoveAt(_pending.Count - 1);
        _pendingPaths.Remove(Normalize(last.FilePath));
        return last;
    }

    public List<PendingDeleteEntry> CommitExpired()
    {
        var now = _utcNow();
        var committed = new List<PendingDeleteEntry>();

        for (int i = 0; i < _pending.Count;)
        {
            if (_pending[i].CommitAtUtc <= now)
            {
                var entry = _pending[i];
                _pending.RemoveAt(i);
                _pendingPaths.Remove(Normalize(entry.FilePath));
                committed.Add(entry);
                SafeCommit(entry.FilePath);
            }
            else
            {
                i++;
            }
        }

        return committed;
    }

    public List<PendingDeleteEntry> FlushAll()
    {
        if (_pending.Count == 0) return new List<PendingDeleteEntry>();

        var all = new List<PendingDeleteEntry>(_pending);
        _pending.Clear();
        _pendingPaths.Clear();

        foreach (var entry in all)
        {
            SafeCommit(entry.FilePath);
        }

        return all;
    }

    private void SafeCommit(string filePath)
    {
        try
        {
            _commitDelete(filePath);
        }
        catch
        {
            // Never crash shutdown or timer tick if a file was already removed externally
        }
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}
