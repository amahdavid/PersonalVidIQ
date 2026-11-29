using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Infrastructure.YouTube;

/// <summary>
/// The request loop shared by every YouTube client (API-key Data client, bearer Data client, Analytics client):
/// local quota guard, one ledger entry per attempt, logging, and retries with exponential backoff for network errors,
/// 5xx and 429. Callers supply how to build the request and how to map an error status.
/// </summary>
internal static partial class YouTubeHttp
{
    public static async Task<T> SendAsync<T>(
        HttpClient http,
        YouTubeOptions options,
        IQuotaLedger quotaLedger,
        TimeProvider timeProvider,
        ILogger logger,
        string endpoint,
        bool signedIn,
        Func<HttpRequestMessage> buildRequest,
        Func<HttpStatusCode, string, YouTubeApiException> mapError,
        Func<Stream, CancellationToken, ValueTask<T?>> read,
        CancellationToken cancellationToken)
        where T : class
    {
        var cost = options.CostOf(endpoint);
        var via = signedIn ? " (signed in)" : string.Empty;

        // A 0-unit call (Analytics) can't go over the Data API quota, so it skips the guard.
        if (cost > 0)
        {
            var usage = await quotaLedger.GetUsageAsync(cancellationToken);
            if (usage.UnitsUsed + cost > usage.DailyUnitLimit)
            {
                throw new YouTubeApiException(
                    YouTubeErrorKind.QuotaExceeded,
                    $"This call ({endpoint}, {cost} units) would go over the daily quota ({usage.UnitsUsed}/{usage.DailyUnitLimit} used). " +
                    $"It resets at {usage.QuotaDayResetsAtUtc:yyyy-MM-dd HH:mm} UTC.");
            }
        }

        for (var attempt = 0; ; attempt++)
        {
            var stopwatch = Stopwatch.StartNew();
            await quotaLedger.RecordAsync(endpoint, cost, cancellationToken);
            YouTubeApiException failure;

            try
            {
                using var request = buildRequest();
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                logger.LogInformation(
                    "YouTube {Endpoint}{Via} -> {Status} in {ElapsedMs} ms ({Cost} units, attempt {Attempt})",
                    endpoint, via, (int)response.StatusCode, stopwatch.ElapsedMilliseconds, cost, attempt + 1);

                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                    return await read(stream, cancellationToken)
                        ?? throw new YouTubeApiException(YouTubeErrorKind.Other, $"YouTube {endpoint} returned an empty body.");
                }

                failure = mapError(response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            }
            catch (HttpRequestException ex)
            {
                // A signed-in request carries a bearer token, so its message is kept generic.
                failure = new YouTubeApiException(
                    YouTubeErrorKind.Transient,
                    signedIn ? $"Network error calling YouTube {endpoint}. Check the connection and try again." : $"Network error calling YouTube {endpoint}: {ex.Message}",
                    inner: ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                failure = new YouTubeApiException(YouTubeErrorKind.Transient, $"YouTube {endpoint} timed out.", inner: ex);
            }
            catch (JsonException ex)
            {
                throw new YouTubeApiException(
                    YouTubeErrorKind.Other,
                    signedIn ? $"YouTube {endpoint} returned JSON PersonalVidIQ couldn't read (at {ex.Path})." : $"YouTube {endpoint} returned JSON PersonalVidIQ couldn't read: {ex.Message}",
                    inner: ex);
            }

            if (failure.Kind != YouTubeErrorKind.Transient || attempt >= options.MaxRetries)
            {
                logger.LogWarning("YouTube {Endpoint}{Via} failed: {Kind} {Reason}", endpoint, via, failure.Kind, failure.Reason);
                throw failure;
            }

            // Exponential backoff: 0.5 s, 1 s, 2 s, …
            await Task.Delay(TimeSpan.FromMilliseconds(500 * Math.Pow(2, attempt)), timeProvider, cancellationToken);
        }
    }

    /// <summary>
    /// Gets an access token for the channel and runs <paramref name="call"/>. A 401 (reason "unauthorized") drops the
    /// cached token, gets a fresh one and runs the call once more; a second 401 is AuthRequired.
    /// </summary>
    public static async Task<T> WithTokenAsync<T>(
        IOwnChannelAuth auth,
        string channelId,
        Func<string, Task<T>> call,
        CancellationToken cancellationToken)
    {
        try
        {
            return await call(await auth.GetAccessTokenAsync(channelId, cancellationToken));
        }
        catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.AuthRequired && ex.Reason == UnauthorizedReason)
        {
            auth.InvalidateAccessToken(channelId);
            return await call(await auth.GetAccessTokenAsync(channelId, cancellationToken));
        }
    }

    public const string UnauthorizedReason = "unauthorized";

    public static YouTubeApiException Unauthorized(string endpoint) => new(
        YouTubeErrorKind.AuthRequired,
        $"YouTube {endpoint} rejected the sign-in (401). Run `personalvidiq auth --renew` in Terminal, then try again.",
        UnauthorizedReason);

    public static YouTubeApiException NoUsableToken() => new(
        YouTubeErrorKind.AuthRequired,
        "No usable access token for this channel. Run `personalvidiq auth --renew` in Terminal, then try again.");

    /// <summary>True for a plausible OAuth access token (RFC 6750 b64token). Checked before building the header so the header parser never throws a FormatException that would quote the token.</summary>
    public static bool IsValidBearerToken(string? token) => !string.IsNullOrEmpty(token) && BearerTokenPattern().IsMatch(token);

    // \z, not $: "$" also matches before a trailing newline.
    [GeneratedRegex("^[A-Za-z0-9\\-._~+/]+=*\\z")]
    private static partial Regex BearerTokenPattern();

    public static string BuildQuery(string path, IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        var builder = new StringBuilder(path).Append('?');
        foreach (var (key, value) in parameters)
        {
            if (value is not null)
            {
                builder.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value)).Append('&');
            }
        }

        return builder.ToString().TrimEnd('&');
    }
}
