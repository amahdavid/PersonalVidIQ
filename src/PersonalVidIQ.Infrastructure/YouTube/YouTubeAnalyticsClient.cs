using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Infrastructure.YouTube;

/// <summary>
/// YouTube Analytics API v2 <c>reports.query</c> for a connected channel (<c>ids=channel==MINE</c>). Shares the
/// request loop, retries and error body parsing with the Data clients. Each attempt is recorded in the ledger as
/// <c>youtubeAnalytics.reports</c> with 0 units. The access token only travels in the header.
/// </summary>
public sealed class YouTubeAnalyticsClient(
    HttpClient http,
    IOptions<YouTubeOptions> options,
    IQuotaLedger quotaLedger,
    IOwnChannelAuth auth,
    TimeProvider timeProvider,
    ILogger<YouTubeAnalyticsClient> logger) : IYouTubeAnalyticsClient
{
    internal const string Endpoint = "youtubeAnalytics.reports";

    public Task<AnalyticsTable> QueryAsync(string channelId, AnalyticsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Metrics.Count == 0)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "An Analytics query needs at least one metric.");
        }

        if (query.End < query.Start)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "The Analytics query's end date is before its start date.");
        }

        var url = BuildUrl(query);
        return YouTubeHttp.WithTokenAsync(auth, channelId, token => SendAsync(url, token, cancellationToken), cancellationToken);
    }

    internal static string BuildUrl(AnalyticsQuery q)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["ids"] = "channel==MINE",
            ["startDate"] = q.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["endDate"] = q.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["metrics"] = string.Join(',', q.Metrics),
            ["dimensions"] = q.Dimensions is { Count: > 0 } ? string.Join(',', q.Dimensions) : null,
            ["filters"] = string.IsNullOrWhiteSpace(q.Filters) ? null : q.Filters,
            ["sort"] = string.IsNullOrWhiteSpace(q.Sort) ? null : q.Sort,
            ["maxResults"] = q.MaxResults?.ToString(CultureInfo.InvariantCulture),
        };
        return YouTubeHttp.BuildQuery("reports", parameters);
    }

    private Task<AnalyticsTable> SendAsync(string relativeUrl, string accessToken, CancellationToken cancellationToken)
    {
        if (!YouTubeHttp.IsValidBearerToken(accessToken))
        {
            throw YouTubeHttp.NoUsableToken();
        }

        return YouTubeHttp.SendAsync(
            http, options.Value, quotaLedger, timeProvider, logger, Endpoint, signedIn: true,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                return request;
            },
            MapError,
            async (stream, ct) => Parse(await JsonDocument.ParseAsync(stream, cancellationToken: ct)),
            cancellationToken);
    }

    internal static AnalyticsTable Parse(JsonDocument document)
    {
        using (document)
        {
            var root = document.RootElement;
            var columns = new List<string>();
            if (root.TryGetProperty("columnHeaders", out var headers) && headers.ValueKind == JsonValueKind.Array)
            {
                foreach (var header in headers.EnumerateArray())
                {
                    columns.Add(header.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : string.Empty);
                }
            }

            // Google omits "rows" when nothing matched.
            var rows = new List<IReadOnlyList<JsonElement>>();
            if (root.TryGetProperty("rows", out var rowsElement) && rowsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in rowsElement.EnumerateArray())
                {
                    rows.Add(row.EnumerateArray().Select(cell => cell.Clone()).ToList());
                }
            }

            return new AnalyticsTable(columns, rows);
        }
    }

    private static YouTubeApiException MapError(HttpStatusCode status, string body)
    {
        var code = (int)status;
        var error = YouTubeDataClient.ParseError(body);
        var message = error?.Message ?? status.ToString();
        var reason = error?.Errors?.FirstOrDefault()?.Reason;

        // A 403 can mean "slow down" or "out of quota" as well as "not allowed"; the reason tells them apart.
        if (code == 403 && reason is "quotaExceeded" or "dailyLimitExceeded")
        {
            return new YouTubeApiException(YouTubeErrorKind.QuotaExceeded, "YouTube Analytics says its quota is used up. It resets at midnight Pacific Time.", reason);
        }

        var transient = code is 429 or >= 500 || (code == 403 && reason is "rateLimitExceeded" or "userRateLimitExceeded");

        return code switch
        {
            401 => YouTubeHttp.Unauthorized(Endpoint),
            _ when transient => new YouTubeApiException(YouTubeErrorKind.Transient, $"YouTube Analytics is temporarily unavailable ({code}).", reason),
            400 => new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"YouTube Analytics doesn't support this query: {message}", reason),
            403 => new YouTubeApiException(YouTubeErrorKind.Other, $"YouTube Analytics refused the request (403): {message}", reason),
            404 => new YouTubeApiException(YouTubeErrorKind.NotFound, $"YouTube Analytics: not found ({reason ?? "404"}).", reason),
            _ => new YouTubeApiException(YouTubeErrorKind.Other, $"YouTube Analytics failed ({code}): {message}", reason),
        };
    }
}
