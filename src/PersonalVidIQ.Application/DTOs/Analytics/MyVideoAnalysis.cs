using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.DTOs.Analytics;

/// <summary>One day of a video's Analytics numbers (Pacific day).</summary>
public sealed record VideoDay(DateOnly Date, double? Views, double? WatchMinutes, double? AvdSeconds, double? AvgPercentViewed, double? SubscribersGained);

/// <summary>Views in the first <see cref="Days"/> days after publishing. <see cref="Partial"/> when the video is younger than that.</summary>
public sealed record WindowTotal(int Days, double Views, bool Partial);

public sealed record ViewsOverTime(IReadOnlyList<VideoDay> Daily, WindowTotal First48Hours, WindowTotal First7Days, WindowTotal First28Days, double LifetimeViews);

public sealed record WatchSummary(CalculatedMetric AvdSeconds, string? AvdFormatted, CalculatedMetric AvgPercentViewed, double WatchMinutes, int? DurationSeconds);

/// <summary>The retention curve summary, or the reason it isn't available (for example a video too new for YouTube to report).</summary>
public sealed record RetentionSection(RetentionSummary? Summary, string? UnavailableReason);

public sealed record SearchTerm(string Term, double? Views);

public sealed record TrafficSection(
    IReadOnlyList<TrafficSource> Sources,
    CalculatedMetric PackagingShare,
    CalculatedMetric SearchShare,
    CalculatedMetric OtherShare,
    IReadOnlyList<SearchTerm> TopSearchTerms);

public sealed record AudienceRow(string Status, double? Views, double? AvdSeconds, double? AvgPercentViewed);

/// <summary>Views and AVD over up to 7 Pacific days. <see cref="DaysWithData"/> can be fewer when YouTube has no rows for some days.</summary>
public sealed record PeriodNumbers(DateOnly Start, DateOnly End, int DaysWithData, double Views, CalculatedMetric AvdSeconds);

/// <summary>A title or thumbnail change PersonalVidIQ recorded, with real Analytics numbers for the week before and after.</summary>
public sealed record PackagingChange(
    DateTimeOffset ChangedAtUtc,
    IReadOnlyList<string> Changed,
    string? OldTitle,
    string? NewTitle,
    string? ThumbnailUrl,
    PeriodNumbers Before,
    PeriodNumbers After);

/// <summary>One of the user's own videos in depth. Analytics numbers are YouTube's; calculated numbers carry their formula.</summary>
public sealed record MyVideoAnalysis(
    string ChannelId,
    string ChannelHandle,
    string VideoId,
    string Title,
    string? PrivacyStatus,
    DateTimeOffset? PublishedAtUtc,
    int? DurationSeconds,
    VideoFormat Format,
    DateOnly Start,
    DateOnly End,
    ViewsOverTime Views,
    WatchSummary Watch,
    RetentionSection Retention,
    TrafficSection Traffic,
    IReadOnlyList<AudienceRow> Audience,
    IReadOnlyList<PackagingChange> PackagingChanges,
    StudioCtr? StudioCtr,
    DateTimeOffset RetrievedAtUtc,
    IReadOnlyList<string> Notes,
    string Source = MyChannelService.SourceLabel);
