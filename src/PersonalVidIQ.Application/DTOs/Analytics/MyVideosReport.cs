using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.DTOs.Analytics;

/// <summary>
/// CTR and impressions from the user's own YouTube Studio export, never from the API. <see cref="Start"/> and
/// <see cref="End"/> are the export's date range, so a number is never read as covering a different window.
/// </summary>
public sealed record StudioCtr(double? Impressions, double? CtrPercent, DateOnly Start, DateOnly End);

/// <summary>
/// One of the user's own videos with lifetime Analytics numbers. Numbers are null when YouTube returned nothing for the
/// video (for example one published today). <see cref="StudioCtr"/> is null unless a Studio export covers the video.
/// </summary>
public sealed record MyVideoRow(
    string VideoId,
    string Title,
    string? PrivacyStatus,
    DateTimeOffset? PublishedAtUtc,
    int? DurationSeconds,
    VideoFormat Format,
    double? Views,
    double? WatchMinutes,
    double? AvdSeconds,
    double? AvgPercentViewed,
    double? SubscribersGained,
    double? Likes,
    double? Comments,
    double? Shares,
    StudioCtr? StudioCtr);

/// <summary>The user's recent uploads with lifetime numbers. <see cref="Start"/> to <see cref="End"/> is the Analytics window (Pacific days).</summary>
public sealed record MyVideosReport(
    string ChannelId,
    string ChannelHandle,
    string ChannelTitle,
    DateOnly Start,
    DateOnly End,
    IReadOnlyList<MyVideoRow> Videos,
    DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<string> Notes,
    string Source = MyChannelService.SourceLabel);
