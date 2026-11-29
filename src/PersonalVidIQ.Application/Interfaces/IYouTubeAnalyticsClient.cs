using PersonalVidIQ.Application.DTOs.Analytics;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>
/// YouTube Analytics API v2 (<c>reports.query</c>, <c>ids=channel==MINE</c>) for a connected channel, using that
/// channel's access token. Calls are recorded in the quota ledger as <c>youtubeAnalytics.reports</c> with 0 units
/// (that API has its own quota, so it never counts toward the Data API's daily units).
/// </summary>
public interface IYouTubeAnalyticsClient
{
    /// <summary>
    /// A 401 drops the cached access token, gets a fresh one and retries once, then gives AuthRequired. 400 is
    /// InvalidInput ("YouTube Analytics doesn't support this query: …"), 403 is Other with Google's message, and
    /// network errors, 429 and 5xx are retried like the Data client.
    /// </summary>
    Task<AnalyticsTable> QueryAsync(string channelId, AnalyticsQuery query, CancellationToken cancellationToken);
}
