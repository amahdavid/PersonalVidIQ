namespace PersonalVidIQ.Domain.Entities;

/// <summary>
/// A video's title, description, tags and thumbnail as PersonalVidIQ saw them at one moment. A new row is written only
/// when something changed (the first row is the baseline). Description and tags are stored as SHA-256 hashes, and the
/// thumbnail as its URL plus a hash of the image bytes (tracked videos only). Purged after SnapshotRetentionDays.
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

    public DateTimeOffset CapturedAtUtc { get; set; }
}
