using PersonalVidIQ.Application.Analytics;

namespace PersonalVidIQ.Application.DTOs.Analysis;

/// <summary>
/// Metadata changes PersonalVidIQ has seen for one video, oldest first. <see cref="HistoryStartsUtc"/> is when the earliest
/// stored version was captured; changes before that, or between refreshes that reverted them, can't be seen.
/// </summary>
public sealed record ChangeHistoryReport(
    string VideoId,
    string Url,
    string? Title,
    bool IsTracked,
    DateTimeOffset? HistoryStartsUtc,
    IReadOnlyList<MetadataChangeEntry> Changes,
    int RetentionDays,
    DateTimeOffset AsOfUtc,
    IReadOnlyList<string> Notes);

/// <summary>
/// One detected change. <see cref="SeenAtUtc"/> is when PersonalVidIQ first saw it; the real edit happened between the
/// previous refresh and then. Views/day before and after are only given for title or thumbnail changes.
/// </summary>
public sealed record MetadataChangeEntry(
    DateTimeOffset SeenAtUtc,
    IReadOnlyList<string> Changed,
    TitleChange? Title,
    ThumbnailChange? Thumbnail,
    bool DescriptionChanged,
    bool TagsChanged,
    CalculatedMetric? ViewsPerDayBefore,
    CalculatedMetric? ViewsPerDayAfter);

public sealed record TitleChange(string Old, string New);

/// <summary>The thumbnail URLs on each side. <see cref="Detail"/> is "image changed" or "URL changed"; no image bytes are returned.</summary>
public sealed record ThumbnailChange(string? OldUrl, string? NewUrl, string Detail);
