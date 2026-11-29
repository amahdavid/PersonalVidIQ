namespace PersonalVidIQ.Domain.Entities;

/// <summary>
/// A cached caption transcript for one video in one language. Segments are stored as parsed JSON so the formatter can
/// re-run with any time range. Kept for MediaOptions.TranscriptCacheDays (default 7), then purged by retention.
/// </summary>
public sealed class Transcript
{
    public required string VideoId { get; set; }

    public required string Language { get; set; }

    /// <summary>"manual" or "auto_generated".</summary>
    public required string Kind { get; set; }

    public string Title { get; set; } = string.Empty;

    public double DurationSeconds { get; set; }

    /// <summary>Other usable caption languages the video has (never machine translations).</summary>
    public string[] OtherLanguages { get; set; } = [];

    /// <summary>Unused: the language note is built per request at read time. Kept so no migration is needed.</summary>
    public string? Note { get; set; }

    public required string SegmentsJson { get; set; }

    public DateTimeOffset FetchedAtUtc { get; set; }
}
