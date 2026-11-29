namespace PersonalVidIQ.Domain.Entities;

/// <summary>
/// One video's numbers from a YouTube Studio export the user imported (the user's own file, not API data). Unique per
/// channel, video and date range; a newer import of the same range replaces the row.
/// </summary>
public sealed class StudioImport
{
    public long Id { get; set; }

    public required string ChannelId { get; set; }

    public required string VideoId { get; set; }

    public double? Impressions { get; set; }

    public double? CtrPercent { get; set; }

    public long? Views { get; set; }

    public double? WatchHours { get; set; }

    public long? Subscribers { get; set; }

    public DateOnly RangeStart { get; set; }

    public DateOnly RangeEnd { get; set; }

    public DateTimeOffset ImportedAtUtc { get; set; }

    public required string SourceFileName { get; set; }
}
