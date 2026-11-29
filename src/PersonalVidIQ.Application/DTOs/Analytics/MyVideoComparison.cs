using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.DTOs.Analytics;

/// <summary>
/// One video's packaging and retention measures. <see cref="Partial"/> means the video is younger than 7 days, so
/// <see cref="FirstWeekViews"/> covers fewer days. Null means YouTube returned nothing for that measure.
/// </summary>
public sealed record ComparedVideo(
    string VideoId,
    string Title,
    DateTimeOffset? PublishedAtUtc,
    VideoFormat Format,
    bool Partial,
    double? FirstWeekViews,
    double? LifetimeViews,
    double? AvdSeconds,
    double? AvgPercentViewed,
    double? Hook,
    CalculatedMetric PackagingShare,
    CalculatedMetric SearchShare,
    double? SubscribersGained,
    StudioCtr? StudioCtr);

/// <summary>Videos in order on one measure (highest first). <see cref="LeftOut"/> lists videos with no comparable value.</summary>
public sealed record MeasureRanking(string Measure, IReadOnlyList<string> OrderedVideoIds, string? Best, string? Worst, IReadOnlyList<string> LeftOut, string? Note);

public sealed record MyVideoComparison(
    string ChannelId,
    string ChannelHandle,
    IReadOnlyList<ComparedVideo> Videos,
    IReadOnlyList<MeasureRanking> Rankings,
    DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<string> Notes,
    string Source = MyChannelService.SourceLabel);
