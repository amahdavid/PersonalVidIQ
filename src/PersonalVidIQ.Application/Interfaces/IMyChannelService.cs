using PersonalVidIQ.Application.DTOs.Analytics;

namespace PersonalVidIQ.Application.Interfaces;

public interface IMyChannelService
{
    /// <summary>The newest uploads (1 to 50, clamped with a note) with lifetime Analytics numbers. About 3 Data units and 1 Analytics query.</summary>
    Task<MyVideosReport> GetMyVideosAsync(string? channel, int maxResults, bool includePrivate, CancellationToken cancellationToken);

    /// <summary>The channel over the last <paramref name="periodDays"/> (1 to 365, clamped with a note) against the previous period. 0-1 Data units (top video titles not yet stored) and 4 Analytics queries.</summary>
    Task<MyChannelReport> GetChannelAnalyticsAsync(string? channel, int periodDays, CancellationToken cancellationToken);

    /// <summary>One own video in depth: views over time, watch, retention, traffic, audience, packaging changes and imported CTR. About 1 Data unit and 5 Analytics queries.</summary>
    Task<MyVideoAnalysis> AnalyzeVideoAsync(string video, string? channel, CancellationToken cancellationToken);

    /// <summary>1 to 10 own videos (given, or the latest) side by side, ranked on each measure. 1-3 Data units, 1 Analytics query plus 3 per video.</summary>
    Task<MyVideoComparison> CompareVideosAsync(IReadOnlyList<string>? videos, int? latest, string? channel, CancellationToken cancellationToken);
}
