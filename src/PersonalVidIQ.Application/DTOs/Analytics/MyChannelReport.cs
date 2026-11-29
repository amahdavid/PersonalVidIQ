using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.Services;
namespace PersonalVidIQ.Application.DTOs.Analytics;

/// <summary>One day of channel numbers.</summary>
public sealed record ChannelDay(DateOnly Date, double? Views, double? WatchMinutes, double? AvdSeconds, double? SubscribersGained, double? SubscribersLost);

/// <summary>
/// Channel numbers over a whole period. Views, watch time and subscribers are YouTube's numbers summed over the days;
/// <see cref="AvdSeconds"/> (watch time x 60 / views) and <see cref="NetSubscribers"/> are calculated by PersonalVidIQ.
/// </summary>
public sealed record ChannelTotals(
    double Views, double WatchMinutes, double SubscribersGained, double SubscribersLost, CalculatedMetric AvdSeconds, CalculatedMetric NetSubscribers);

/// <summary>A measure compared with the previous period. <see cref="ChangePercent"/> is unavailable when the previous value is zero or unknown.</summary>
public sealed record MetricChange(string Metric, double? Current, double? Previous, CalculatedMetric ChangePercent);

/// <summary>A video's numbers over the period. <see cref="Title"/> is null when it couldn't be looked up.</summary>
public sealed record TopVideoRow(string VideoId, string? Title, double? Views, double? WatchMinutes, double? AvdSeconds);

/// <summary>Views by traffic source type. <see cref="SharePercent"/> is the share of the period's views (calculated).</summary>
public sealed record TrafficSourceRow(string SourceType, double? Views, double? WatchMinutes, CalculatedMetric SharePercent);

/// <summary>The channel over a period against the previous one of the same length. Dates are Pacific days.</summary>
public sealed record MyChannelReport(
    string ChannelId,
    string ChannelHandle,
    string ChannelTitle,
    int PeriodDays,
    DateOnly Start,
    DateOnly End,
    DateOnly PreviousStart,
    DateOnly PreviousEnd,
    IReadOnlyList<ChannelDay> Daily,
    ChannelTotals Totals,
    ChannelTotals PreviousTotals,
    IReadOnlyList<MetricChange> Changes,
    IReadOnlyList<TopVideoRow> TopVideos,
    IReadOnlyList<TrafficSourceRow> TrafficSources,
    DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<string> Notes,
    string Source = MyChannelService.SourceLabel);
