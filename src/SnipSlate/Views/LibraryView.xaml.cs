using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SnipSlate.Services;
using UserControl = System.Windows.Controls.UserControl;

namespace SnipSlate.Views;

public enum LibraryKindFilter
{
    All,
    Photos,
    Videos
}

public sealed class LibraryCardViewModel : INotifyPropertyChanged
{
    private BitmapSource? _thumbnail;
    private string _durationText = string.Empty;

    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required MediaKind Kind { get; init; }
    public required string DayHeader { get; init; }
    public required string TimeLabel { get; init; }
    public string OpenLabel => $"Open {FileName}";
    public string CopyLabel => $"Copy {FileName}";
    public string DeleteLabel => $"Delete {FileName}";

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            OnPropertyChanged(nameof(Thumbnail));
            OnPropertyChanged(nameof(ThumbnailVisibility));
            OnPropertyChanged(nameof(VideoFallbackVisibility));
        }
    }

    public string DurationText
    {
        get => _durationText;
        set
        {
            if (_durationText == value) return;
            _durationText = value;
            OnPropertyChanged(nameof(DurationText));
            OnPropertyChanged(nameof(DurationBadgeVisibility));
        }
    }

    public Visibility ThumbnailVisibility => _thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VideoFallbackVisibility => _thumbnail is null && Kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DurationBadgeVisibility => Kind == MediaKind.Video && !string.IsNullOrEmpty(_durationText) ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class LibraryDayGroupViewModel
{
    public required string Header { get; init; }
    public required List<LibraryCardViewModel> Items { get; init; }
}

public partial class LibraryView : UserControl
{
    private CaptureStorageService? _storage;
    private ThumbnailCacheService? _thumbnailCache;
    private PendingDeleteManager? _pendingDeletes;
    private CancellationTokenSource? _thumbCts;
    private LibraryKindFilter _filter = LibraryKindFilter.All;
    private List<LibraryDayGroupViewModel> _currentGroups = new();

    public event Action<string>? CaptureOpened;
    public event Action<string>? CaptureCopyRequested;
    public event Action<string>? CaptureDeleteRequested;

    internal IReadOnlyList<LibraryDayGroupViewModel> CurrentGroupsForTesting => _currentGroups;
    internal bool IsEmptyStateVisibleForTesting => EmptyResultsPanel.Visibility == Visibility.Visible;

    public LibraryView()
    {
        InitializeComponent();
    }

    public void Configure(
        CaptureStorageService storage,
        ThumbnailCacheService thumbnailCache,
        PendingDeleteManager pendingDeletes)
    {
        _storage = storage;
        _thumbnailCache = thumbnailCache;
        _pendingDeletes = pendingDeletes;
    }

    public void RefreshItems(DateTime? nowOverride = null)
    {
        if (_storage is null || _thumbnailCache is null) return;

        CancelThumbnailLoads();
        _thumbCts = new CancellationTokenSource();
        var ct = _thumbCts.Token;

        var allItems = _storage.GetAllLibraryItems();
        if (_pendingDeletes is not null)
        {
            allItems = allItems.Where(i => !_pendingDeletes.IsPending(i.FilePath)).ToList();
        }

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;

        var grouped = FilterAndGroup(allItems, query, _filter, nowOverride ?? DateTime.Now);
        var groupVms = new List<LibraryDayGroupViewModel>(grouped.Count);
        var toLoad = new List<(LibraryCardViewModel Card, MediaItem Item)>();
        const int decodeWidth = 440;

        foreach (var group in grouped)
        {
            var cards = new List<LibraryCardViewModel>(group.Items.Count);
            foreach (var item in group.Items)
            {
                var card = new LibraryCardViewModel
                {
                    FilePath = item.FilePath,
                    FileName = item.FileName,
                    Kind = item.Kind,
                    DayHeader = group.Header,
                    TimeLabel = CaptureGrouping.FormatTime(item.CreationTimeUtc.ToLocalTime())
                };

                if (_thumbnailCache.TryGetCached(item.FilePath, item.LastWriteTimeUtc, decodeWidth, out var cached))
                {
                    card.Thumbnail = cached.Thumbnail;
                    if (cached.Duration.HasValue)
                    {
                        card.DurationText = CaptureGrouping.FormatDuration(cached.Duration.Value);
                    }
                }
                else
                {
                    toLoad.Add((card, item));
                }

                cards.Add(card);
            }

            groupVms.Add(new LibraryDayGroupViewModel { Header = group.Header, Items = cards });
        }

        _currentGroups = groupVms;
        GroupsItemsControl.ItemsSource = groupVms;
        EmptyResultsPanel.Visibility = groupVms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (toLoad.Count > 0)
        {
            _ = LoadThumbnailsAsync(toLoad, decodeWidth, ct);
        }
    }

    internal static List<CaptureDayGroup> FilterAndGroup(
        IReadOnlyList<MediaItem> items,
        string query,
        LibraryKindFilter filter,
        DateTime localNow)
    {
        var groupedAll = CaptureGrouping.GroupNewestFirst(items, localNow);
        string q = query?.Trim() ?? string.Empty;
        var result = new List<CaptureDayGroup>();

        foreach (var group in groupedAll)
        {
            var matched = new List<MediaItem>();
            foreach (var item in group.Items)
            {
                if (filter == LibraryKindFilter.Photos && item.Kind != MediaKind.Image) continue;
                if (filter == LibraryKindFilter.Videos && item.Kind != MediaKind.Video) continue;

                if (!string.IsNullOrEmpty(q))
                {
                    string time = CaptureGrouping.FormatTime(item.CreationTimeUtc.ToLocalTime());
                    string haystack = $"{item.FileName} {group.Header} {time}";
                    if (haystack.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                }

                matched.Add(item);
            }

            if (matched.Count > 0)
            {
                result.Add(new CaptureDayGroup
                {
                    LocalDate = group.LocalDate,
                    Header = group.Header,
                    Items = matched
                });
            }
        }

        return result;
    }

    public void SetSearchAndFilterForTesting(string query, LibraryKindFilter filter, DateTime? nowOverride = null)
    {
        _filter = filter;
        UpdateFilterToggleVisuals();
        SearchBox.Text = query;
        RefreshItems(nowOverride);
    }

    public void CancelThumbnailLoads()
    {
        var cts = _thumbCts;
        _thumbCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }
    }

    private async Task LoadThumbnailsAsync(
        List<(LibraryCardViewModel Card, MediaItem Item)> items,
        int decodeWidth,
        CancellationToken ct)
    {
        if (_thumbnailCache is null) return;
        foreach (var (card, item) in items)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var result = await _thumbnailCache.GetOrLoadAsync(item.FilePath, item.Kind, item.LastWriteTimeUtc, decodeWidth, ct);
                if (ct.IsCancellationRequested) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    card.Thumbnail = result.Thumbnail;
                    if (result.Duration.HasValue)
                    {
                        card.DurationText = CaptureGrouping.FormatDuration(result.Duration.Value);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Keep fallback visual
            }
        }
    }

    private void UpdateFilterToggleVisuals()
    {
        FilterAllBtn.IsChecked = _filter == LibraryKindFilter.All;
        FilterPhotosBtn.IsChecked = _filter == LibraryKindFilter.Photos;
        FilterVideosBtn.IsChecked = _filter == LibraryKindFilter.Videos;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        RefreshItems();
    }

    private void FilterAll_Click(object sender, RoutedEventArgs e)
    {
        _filter = LibraryKindFilter.All;
        UpdateFilterToggleVisuals();
        RefreshItems();
    }

    private void FilterPhotos_Click(object sender, RoutedEventArgs e)
    {
        _filter = LibraryKindFilter.Photos;
        UpdateFilterToggleVisuals();
        RefreshItems();
    }

    private void FilterVideos_Click(object sender, RoutedEventArgs e)
    {
        _filter = LibraryKindFilter.Videos;
        UpdateFilterToggleVisuals();
        RefreshItems();
    }

    private void ShowEverything_Click(object sender, RoutedEventArgs e)
    {
        _filter = LibraryKindFilter.All;
        UpdateFilterToggleVisuals();
        SearchBox.Text = string.Empty;
        RefreshItems();
    }

    private void CardOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path && !string.IsNullOrWhiteSpace(path))
        {
            CaptureOpened?.Invoke(path);
        }
    }

    private void CardCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path && !string.IsNullOrWhiteSpace(path))
        {
            CaptureCopyRequested?.Invoke(path);
        }
    }

    private void CardDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path && !string.IsNullOrWhiteSpace(path))
        {
            CaptureDeleteRequested?.Invoke(path);
        }
    }
}
