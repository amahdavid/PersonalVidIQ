using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.YouTube.Models;

namespace PersonalVidIQ.Infrastructure.YouTube;

/// <summary>
/// YouTube Data API v3 calls made with a channel's sign-in: an <c>Authorization: Bearer</c> header and no <c>key=</c>.
/// Same quota costs, ledger, retries, channel/video/playlist mapping and batching as <see cref="YouTubeDataClient"/>
/// (the shared parts live there and in <see cref="YouTubeHttp"/>). The access token only ever travels in the header:
/// it is never logged, put in a URL or in an exception message.
/// </summary>
public sealed class OwnChannelDataClient(
    HttpClient http,
    IOptions<YouTubeOptions> options,
    IQuotaLedger quotaLedger,
    IOwnChannelAuth auth,
    TimeProvider timeProvider,
    ILogger<OwnChannelDataClient> logger) : IOwnChannelDataClient
{
    public async Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken)
    {
        var response = await GetAsync(
            "channels.list",
            new Dictionary<string, string?> { ["part"] = "snippet", ["mine"] = "true" },
            accessToken,
            YouTubeJsonContext.Default.ListResponseChannelItem,
            cancellationToken);

        var item = response.Items?.FirstOrDefault()
            ?? throw new YouTubeApiException(
                YouTubeErrorKind.NotFound,
                "This Google account has no YouTube channel. Run `personalvidiq auth` again and pick the account (or brand account) that owns the channel.");
        return YouTubeDataClient.MapChannel(item, timeProvider.GetUtcNow());
    }

    public Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken)
    {
        // A channel's uploads playlist id is its channel id with the "UC" prefix swapped for "UU", so no channels.list call is needed.
        var id = channelId?.Trim() ?? string.Empty;
        if (!id.StartsWith("UC", StringComparison.Ordinal) || id.Length < 3)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "A channel id starts with UC.");
        }

        var playlistId = "UU" + id[2..];
        return YouTubeHttp.WithTokenAsync(
            auth,
            id,
            token => YouTubeDataClient.CollectPlaylistVideosAsync(
                playlistId,
                max,
                parameters => GetAsync("playlistItems.list", parameters, token, YouTubeJsonContext.Default.ListResponsePlaylistItem, cancellationToken)),
            cancellationToken);
    }

    public Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken) =>
        YouTubeHttp.WithTokenAsync(
            auth,
            channelId,
            token => YouTubeDataClient.CollectVideosAsync(
                ids,
                "snippet,contentDetails,statistics,status",
                parameters => GetAsync("videos.list", parameters, token, YouTubeJsonContext.Default.ListResponseVideoItem, cancellationToken),
                timeProvider),
            cancellationToken);

    private Task<T> GetAsync<T>(
        string endpoint,
        IReadOnlyDictionary<string, string?> parameters,
        string accessToken,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
        where T : class
    {
        if (!YouTubeHttp.IsValidBearerToken(accessToken))
        {
            throw YouTubeHttp.NoUsableToken();
        }

        var relativeUrl = YouTubeHttp.BuildQuery(endpoint.Split('.')[0], parameters);
        return YouTubeHttp.SendAsync(
            http, options.Value, quotaLedger, timeProvider, logger, endpoint, signedIn: true,
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                return request;
            },
            (status, body) => status == HttpStatusCode.Unauthorized
                ? YouTubeHttp.Unauthorized(endpoint)
                : YouTubeDataClient.MapError(endpoint, status, body),
            async (stream, ct) => await JsonSerializer.DeserializeAsync(stream, typeInfo, ct),
            cancellationToken);
    }
}
