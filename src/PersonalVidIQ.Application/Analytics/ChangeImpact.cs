namespace PersonalVidIQ.Application.Analytics;

/// <summary>
/// Views/day before and after a metadata change, from stored snapshots. Before uses snapshots captured before the change;
/// after uses those at or after it. Each side is <see cref="ViewVelocity"/> over its whole span (no window).
/// A side with only one snapshot is measured from the nearest snapshot on the other side, with low confidence and a note.
/// </summary>
public static class ChangeImpact
{
    public static (VelocityResult Before, VelocityResult After) Calculate(IReadOnlyList<Observation> snapshots, DateTimeOffset changedAtUtc)
    {
        var points = snapshots.Where(o => o.Views is not null).OrderBy(o => o.AtUtc).ToList();
        var before = points.Where(o => o.AtUtc < changedAtUtc).ToList();
        var after = points.Where(o => o.AtUtc >= changedAtUtc).ToList();

        var beforeResult = Side(before, after.Count > 0 ? after[0] : null, "views_per_day_before_change", "before the change", bridgeAfter: true);
        var afterResult = Side(after, before.Count > 0 ? before[^1] : null, "views_per_day_after_change", "after the change", bridgeAfter: false);
        return (beforeResult, afterResult);
    }

    private static VelocityResult Side(List<Observation> side, Observation? neighbour, string name, string label, bool bridgeAfter)
    {
        if (side.Count >= 2 || side.Count == 0 || neighbour is null)
        {
            var result = ViewVelocity.Calculate(side, null, name);
            return side.Count >= 2
                ? result
                : WithNote(result, $"Only {side.Count} snapshot(s) {label}; refresh the video more often to measure this side.");
        }

        // One snapshot on this side: bridge to the nearest snapshot across the change.
        var bridged = ViewVelocity.Calculate(bridgeAfter ? [side[0], neighbour.Value] : [neighbour.Value, side[0]], null, name);
        if (bridged.Metric.Value is null)
        {
            return bridged;
        }

        var lowered = bridged with
        {
            Metric = bridged.Metric with { Confidence = Confidence.Low },
        };
        return WithNote(lowered, $"Only 1 snapshot {label}, so this rate is measured from the nearest snapshot on the other side of the change and partly covers the other period.");
    }

    private static VelocityResult WithNote(VelocityResult result, string note) =>
        result with { Metric = result.Metric with { Notes = [.. result.Metric.Notes, note] } };
}
