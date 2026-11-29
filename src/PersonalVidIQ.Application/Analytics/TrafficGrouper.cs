namespace PersonalVidIQ.Application.Analytics;

/// <summary>Views (and average view duration) from one YouTube traffic source type.</summary>
public sealed record TrafficSource(string Source, long Views, double? AvdSeconds);

/// <summary>Traffic split into packaging-driven, search and other, as fractions of all views (0 when there are none).</summary>
public sealed record TrafficSplit(IReadOnlyList<TrafficSource> Sources, double PackagingShare, double SearchShare, double OtherShare);

/// <summary>
/// Groups YouTube's <c>insightTrafficSourceType</c> values. Packaging-driven sources are those where a viewer chooses
/// from a title and thumbnail shown to them (Suggested, Browse features — <c>SUBSCRIBER</c> in the API — the Shorts
/// feed, channel and other YouTube pages, notifications). Search is <c>YT_SEARCH</c>. This is a proxy, not CTR.
/// </summary>
public static class TrafficGrouper
{
    public static readonly IReadOnlySet<string> PackagingSources = new HashSet<string>(StringComparer.Ordinal)
    {
        "RELATED_VIDEO", "SUBSCRIBER", "SHORTS", "YT_CHANNEL", "YT_OTHER_PAGE", "NOTIFICATION",
    };

    public const string SearchSource = "YT_SEARCH";

    public static TrafficSplit Group(IReadOnlyList<TrafficSource> rows)
    {
        double total = rows.Sum(r => r.Views);
        if (total <= 0)
        {
            return new TrafficSplit(rows, 0, 0, 0);
        }

        double packaging = rows.Where(r => PackagingSources.Contains(r.Source)).Sum(r => r.Views);
        double search = rows.Where(r => r.Source == SearchSource).Sum(r => r.Views);
        return new TrafficSplit(rows, packaging / total, search / total, (total - packaging - search) / total);
    }
}
