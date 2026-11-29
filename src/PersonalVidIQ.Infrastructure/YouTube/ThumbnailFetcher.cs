using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Infrastructure.YouTube;

/// <summary>
/// Hashes thumbnail images so a changed image under the same URL can be detected. Only http/https URLs on YouTube's
/// thumbnail hosts (i.ytimg.com, *.ggpht.com, yt3.googleusercontent.com) are fetched; redirects are not followed.
/// Every failure returns NotModified and is logged (to stderr), so a check can never fail a refresh.
/// </summary>
public sealed class ThumbnailFetcher(HttpClient http, ILogger<ThumbnailFetcher> logger) : IThumbnailFetcher
{
    public const int TimeoutSeconds = 10;

    /// <summary>Thumbnails are tens of KB; anything bigger than this isn't one.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;

    private static readonly ThumbnailFetch Skipped = new(true, null, null);

    public async Task<ThumbnailFetch> FetchAsync(string url, string? etag, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAllowed(uri))
        {
            logger.LogWarning("Thumbnail check skipped: {Url} is not on a YouTube thumbnail host", url);
            return Skipped;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag))
            {
                request.Headers.IfNoneMatch.Add(tag);
            }

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new ThumbnailFetch(true, null, etag);
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Thumbnail check for {Url} returned HTTP {Status}", url, (int)response.StatusCode);
                return Skipped;
            }

            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                logger.LogWarning("Thumbnail check for {Url} skipped: {Bytes} bytes is too large", url, response.Content.Headers.ContentLength);
                return Skipped;
            }

            var bytes = await ReadCappedAsync(response.Content, cancellationToken);
            if (bytes is null)
            {
                logger.LogWarning("Thumbnail check for {Url} skipped: more than {Max} bytes", url, MaxBytes);
                return Skipped;
            }

            return new ThumbnailFetch(false, MetadataChangeDetector.Hex(bytes), response.Headers.ETag?.ToString());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            logger.LogWarning("Thumbnail check for {Url} failed: {Error}", url, ex.Message);
            return Skipped;
        }
    }

    internal static bool IsAllowed(Uri uri)
    {
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        return host is "i.ytimg.com" or "yt3.googleusercontent.com" || host.EndsWith(".ggpht.com", StringComparison.Ordinal);
    }

    private static async Task<byte[]?> ReadCappedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
