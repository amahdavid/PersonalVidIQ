using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.DTOs.Analysis;

/// <summary>
/// A rough ad-revenue range from views × an RPM assumption. <see cref="Mode"/> is "video", "views" or "channel".
/// Lifetime metrics apply to a video or a raw view count; monthly metrics to a video (views/day × 30) or a channel
/// (growth/day × 30). Everything is an estimate, never YouTube revenue data.
/// </summary>
public sealed record EarningsReport(
    string Mode,
    string Currency,
    string? VideoId,
    string? ChannelId,
    string? Title,
    VideoFormat? Format,
    long? Views,
    CalculatedMetric? ViewsRate,
    RpmRange? Rpm,
    double? ShortsViewShare,
    string? ShortsShareBasis,
    CalculatedMetric? LifetimeLow,
    CalculatedMetric? LifetimeHigh,
    CalculatedMetric? MonthlyLow,
    CalculatedMetric? MonthlyHigh,
    IReadOnlyList<string> Notes);
