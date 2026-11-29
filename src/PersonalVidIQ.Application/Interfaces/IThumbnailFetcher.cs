namespace PersonalVidIQ.Application.Interfaces;

/// <summary>
/// Result of a thumbnail check. <see cref="Hash"/> is the SHA-256 hex of the image bytes. NotModified also covers every
/// failure (bad host, timeout, HTTP error): a failed check never looks like a change.
/// </summary>
public sealed record ThumbnailFetch(bool NotModified, string? Hash, string? ETag);

/// <summary>Downloads a YouTube thumbnail image to hash it. Only YouTube's thumbnail hosts are fetched. Never throws on failure.</summary>
public interface IThumbnailFetcher
{
    /// <param name="etag">The ETag from the last fetch, sent as If-None-Match so an unchanged image costs a 304.</param>
    Task<ThumbnailFetch> FetchAsync(string url, string? etag, CancellationToken cancellationToken);
}
