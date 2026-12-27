using System.Globalization;

namespace SnipSlate.Services;

public sealed class CaptureDayGroup
{
    public required DateTime LocalDate { get; init; }
    public required string Header { get; init; }
    public required List<MediaItem> Items { get; init; }
}

public static class CaptureGrouping
{
    public static string FormatDayHeader(DateTime localDate, DateTime localToday)
    {
        var d = localDate.Date;
        var today = localToday.Date;

        if (d == today) return "Today";
        if (d == today.AddDays(-1)) return "Yesterday";
        if (d.Year == today.Year)
        {
            return d.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
        }

        return d.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture);
    }

    public static string FormatTime(DateTime localTime)
        => localTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return string.Empty;
        int totalSeconds = (int)Math.Round(duration.TotalSeconds);
        if (totalSeconds < 0) totalSeconds = 0;

        int hours = totalSeconds / 3600;
        int minutes = (totalSeconds % 3600) / 60;
        int seconds = totalSeconds % 60;

        return hours > 0
            ? $"{hours}:{minutes:D2}:{seconds:D2}"
            : $"{minutes}:{seconds:D2}";
    }

    public static List<CaptureDayGroup> GroupNewestFirst(IEnumerable<MediaItem> items, DateTime localNow)
    {
        var sorted = items
            .OrderByDescending(i => i.CreationTimeUtc)
            .ThenByDescending(i => i.FileName, StringComparer.OrdinalIgnoreCase);

        var groups = new List<CaptureDayGroup>();
        var today = localNow.Date;

        foreach (var item in sorted)
        {
            var localDate = item.CreationTimeUtc.ToLocalTime().Date;
            if (groups.Count == 0 || groups[^1].LocalDate != localDate)
            {
                groups.Add(new CaptureDayGroup
                {
                    LocalDate = localDate,
                    Header = FormatDayHeader(localDate, today),
                    Items = new List<MediaItem>()
                });
            }
            groups[^1].Items.Add(item);
        }

        return groups;
    }
}
