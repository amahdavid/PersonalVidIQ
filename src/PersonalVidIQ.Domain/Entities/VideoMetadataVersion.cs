namespace PersonalVidIQ.Domain.Entities;

/// <summary>
/// A video's title, description, tags and thumbnail as PersonalVidIQ saw them at one moment. A new row is written only
/// when something changed (the first row is the baseline). Description and tags are stored as SHA-256 hashes, and the
/// thumbnail as its URL plus a hash of the image bytes (tracked videos only). Retention purges a version once it is
/// superseded and older than SnapshotRetentionDays, or when it is the latest and hasn't been confirmed for that long.
/// </summary>
public sealed class VideoMetadataVersion
{
    public long Id { get; set; }

    public long VideoId { get; set; }

    public Video? Video { get; set; }

    public required string Title { get; set; }

    public required string DescriptionHash { get; set; }

    public required string TagsHash { get; set; }

    public string? ThumbnailUrl { get; set; }

    /// <summary>SHA-256 hex of the thumbnail image. Null until a thumbnail check has run (tracked videos only).</summary>
    public string? ThumbnailHash { get; set; }

    public string? ThumbnailETag { get; set; }

    /// <summary>
    /// The exact URL <see cref="ThumbnailHash"/> was computed from. A resolution variant of the same thumbnail (hqdefault →
    /// maxresdefault) hashes differently, so a hash from another URL is a new baseline, not a change.
    /// </summary>
    public string? ThumbnailHashUrl { get; set; }

    /// <summary>When this version was captured (first seen).</summary>
    public DateTimeOffset CapturedAtUtc { get; set; }

    /// <summary>
    /// The last time a refresh or thumbnail check saw this metadata unchanged (set on creation). Retention keeps the latest
    /// version while it keeps being confirmed, so a stable video never loses its baseline.
    /// </summary>
    public DateTimeOffset LastConfirmedAtUtc { get; set; }
}
