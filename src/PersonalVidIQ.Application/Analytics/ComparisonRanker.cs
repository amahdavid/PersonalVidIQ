using PersonalVidIQ.Application.DTOs.Analytics;

namespace PersonalVidIQ.Application.Analytics;

/// <summary>
/// Ranks compared videos on each measure, highest first. A missing value leaves the video out of that measure rather
/// than counting as zero. Partial first weeks and CTR from a different import date range are left out too, with a note.
/// </summary>
public static class ComparisonRanker
{
    public static IReadOnlyList<MeasureRanking> Rank(IReadOnlyList<ComparedVideo> rows)
    {
        var rankings = new List<MeasureRanking>
        {
            Measure("first_7_day_views", rows, r => r.Partial ? null : r.FirstWeekViews,
                rows.Any(r => r.Partial) ? "Videos whose first week isn't fully reported yet (younger than about 9 days; YouTube reports the latest days late) are left out." : null),
            Measure("lifetime_views", rows, r => r.LifetimeViews),
            Measure("avd_seconds", rows, r => r.AvdSeconds),
            Measure("avg_percent_viewed", rows, r => r.AvgPercentViewed),
            Measure("hook", rows, r => r.Hook),
            Measure("packaging_share_percent", rows, r => r.PackagingShare.Value),
            Measure("search_share_percent", rows, r => r.SearchShare.Value),
            Measure("subscribers_gained", rows, r => r.SubscribersGained),
        };

        var imports = rows.Where(r => r.StudioCtr?.CtrPercent is not null).ToList();
        if (imports.Count > 0)
        {
            var range = imports
                .GroupBy(r => (r.StudioCtr!.Start, r.StudioCtr.End))
                .OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key.End)
                .First().Key;
            rankings.Add(Measure("ctr_percent", rows,
                r => r.StudioCtr is { } c && c.Start == range.Start && c.End == range.End ? c.CtrPercent : null,
                $"CTR from Studio imports covering {range.Start:yyyy-MM-dd} to {range.End:yyyy-MM-dd} only; videos without an import for that range are left out."));
        }

        return rankings;
    }

    private static MeasureRanking Measure(string name, IReadOnlyList<ComparedVideo> rows, Func<ComparedVideo, double?> value, string? note = null)
    {
        var ordered = rows.Where(r => value(r) is not null).OrderByDescending(r => value(r)).Select(r => r.VideoId).ToList();
        var leftOut = rows.Where(r => value(r) is null).Select(r => r.VideoId).ToList();
        return new MeasureRanking(name, ordered, ordered.FirstOrDefault(), ordered.Count > 1 ? ordered[^1] : null, leftOut, note);
    }
}
