namespace PersonalVidIQ.Application.Analytics;

/// <summary>One point of YouTube's retention curve: position in the video (0-1), share still watching, and YouTube's comparison with similar videos.</summary>
public sealed record RetentionPoint(double Ratio, double WatchRatio, double? Relative);

/// <summary>A fall in the retention curve between two neighbouring points, at a time in the video.</summary>
public sealed record RetentionDrop(double AtSeconds, double Drop);

/// <summary>
/// What the retention curve says about a video's opening and where viewers leave. <see cref="Hook"/> is the share
/// still watching at <see cref="HookAtSeconds"/>; <see cref="Looping"/> means some ratios exceed 1 (Shorts rewatches).
/// </summary>
public sealed record RetentionSummary(
    double? Hook,
    double HookAtSeconds,
    IReadOnlyList<RetentionDrop> BiggestDrops,
    double? RelativeFirst10Pct,
    double? RelativeOverall,
    IReadOnlyList<RetentionPoint> Compact20,
    bool Looping);

/// <summary>Pure calculations over a retention curve (100 points from YouTube Analytics).</summary>
public static class RetentionAnalyzer
{
    private const double EndScreenRatio = 0.95;
    private const int CompactPoints = 20;

    public static RetentionSummary Summarize(IReadOnlyList<RetentionPoint> points, double durationSeconds, bool isShort)
    {
        var sorted = points.OrderBy(p => p.Ratio).ToList();
        var hookAt = isShort ? durationSeconds * 0.25 : durationSeconds < 300 ? durationSeconds * 0.10 : 30;

        double? hook = sorted.Count == 0
            ? null
            : sorted.MinBy(p => Math.Abs(p.Ratio * durationSeconds - hookAt))!.WatchRatio;

        var drops = new List<RetentionDrop>();
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].Ratio > EndScreenRatio)
            {
                continue;
            }

            var drop = sorted[i - 1].WatchRatio - sorted[i].WatchRatio;
            if (drop > 0)
            {
                drops.Add(new RetentionDrop(sorted[i].Ratio * durationSeconds, drop));
            }
        }

        return new RetentionSummary(
            hook,
            hookAt,
            drops.OrderByDescending(d => d.Drop).Take(3).ToList(),
            Mean(sorted.Where(p => p.Ratio <= 0.10).Select(p => p.Relative)),
            Mean(sorted.Select(p => p.Relative)),
            Compact(sorted),
            sorted.Any(p => p.WatchRatio > 1.0));
    }

    private static List<RetentionPoint> Compact(List<RetentionPoint> sorted)
    {
        if (sorted.Count <= CompactPoints)
        {
            return sorted;
        }

        var size = (int)Math.Ceiling(sorted.Count / (double)CompactPoints);
        return sorted.Chunk(size)
            .Select(c => new RetentionPoint(c.Average(p => p.Ratio), c.Average(p => p.WatchRatio), Mean(c.Select(p => p.Relative))))
            .ToList();
    }

    private static double? Mean(IEnumerable<double?> values)
    {
        var present = values.OfType<double>().ToList();
        return present.Count == 0 ? null : present.Average();
    }
}
