using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Domain.Enums;

namespace PersonalVidIQ.Application.Interfaces;

public interface IVideoStore
{
    /// <summary>
    /// Inserts or updates video metadata and stamps LastRefreshedAtUtc. Videos are linked to a stored channel
    /// when one exists. When <paramref name="trackAs"/> is set, untracked videos become tracked with that source;
    /// already tracked videos keep their original source. Records a metadata version on first sight and whenever the
    /// title, description, tags or thumbnail changed; otherwise confirms the latest version.
    /// </summary>
    Task<IReadOnlyList<Video>> UpsertAsync(IReadOnlyCollection<VideoData> videos, TrackingSource? trackAs, CancellationToken cancellationToken);

    Task<Video?> FindAsync(string youTubeVideoId, CancellationToken cancellationToken);

    /// <summary>Returns false when the video isn't stored.</summary>
    Task<bool> SetTrackedAsync(string youTubeVideoId, bool tracked, CancellationToken cancellationToken);

    /// <summary>Untracks every video tracked through this channel (manual tracks are kept). Returns the count.</summary>
    Task<int> UntrackChannelVideosAsync(string youTubeChannelId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Video>> ListTrackedAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<Video>> ListByChannelAsync(string youTubeChannelId, CancellationToken cancellationToken);

    /// <summary>Stored metadata versions for a video, oldest first. Empty when the video isn't stored.</summary>
    Task<IReadOnlyList<VideoMetadataVersion>> GetVersionsAsync(string youTubeVideoId, CancellationToken cancellationToken);

    /// <summary>
    /// Records the hash of the image at <paramref name="url"/>, seen at <paramref name="seenAtUtc"/>, and confirms the latest
    /// version. Fills the latest version when it has no hash yet or its hash came from a different URL (a new resolution
    /// variant hashes differently), and adds a new version when a known hash for the same URL differs (updating the latest
    /// in place when it was captured at or after <paramref name="seenAtUtc"/>). Returns true when that is a thumbnail
    /// change; false for a baseline hash, the same hash, or a video that isn't stored.
    /// </summary>
    Task<bool> SetThumbnailHashAsync(string youTubeVideoId, string url, string hash, string? etag, DateTimeOffset seenAtUtc, CancellationToken cancellationToken);
}
