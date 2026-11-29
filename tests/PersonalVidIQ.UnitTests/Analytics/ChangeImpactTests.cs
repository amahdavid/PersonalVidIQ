using PersonalVidIQ.Application.Analytics;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class ChangeImpactTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static Observation Day(double days, long views) => new(T0.AddDays(days), views);

    [Fact]
    public void Before_and_after_velocities_come_from_each_side()
    {
        // 1,000/day before the change at day 3, then 4,000/day from day 3 on.
        var snapshots = new[] { Day(0, 1_000), Day(1, 2_000), Day(2, 3_000), Day(3, 5_000), Day(4, 9_000) };

        var (before, after) = ChangeImpact.Calculate(snapshots, T0.AddDays(3));

        Assert.Equal(1_000, before.Metric.Value);
        Assert.Equal(T0, before.FromUtc);
        Assert.Equal(T0.AddDays(2), before.ToUtc);
        Assert.Equal(4_000, after.Metric.Value);
        Assert.Equal(T0.AddDays(3), after.FromUtc); // a snapshot taken at the change counts as after
        Assert.Equal(T0.AddDays(4), after.ToUtc);
        Assert.Equal(Confidence.High, before.Metric.Confidence);
        Assert.Equal(Confidence.High, after.Metric.Confidence);
    }

    [Fact]
    public void One_snapshot_after_is_low_confidence_with_a_note()
    {
        var snapshots = new[] { Day(0, 1_000), Day(1, 2_000), Day(2, 3_000), Day(3, 5_000) };

        var (before, after) = ChangeImpact.Calculate(snapshots, T0.AddDays(2.5));

        Assert.Equal(1_000, before.Metric.Value);
        Assert.Equal(Confidence.Low, after.Metric.Confidence);
        Assert.NotEmpty(after.Metric.Notes);
        Assert.Contains(after.Metric.Notes, n => n.Contains("after the change", StringComparison.Ordinal));
    }

    [Fact]
    public void One_snapshot_before_is_low_confidence_with_a_note()
    {
        var snapshots = new[] { Day(0, 1_000), Day(1, 2_000), Day(2, 3_000) };

        var (before, after) = ChangeImpact.Calculate(snapshots, T0.AddDays(0.5));

        Assert.Equal(Confidence.Low, before.Metric.Confidence);
        Assert.Contains(before.Metric.Notes, n => n.Contains("before the change", StringComparison.Ordinal));
        Assert.Equal(1_000, after.Metric.Value);
    }

    [Fact]
    public void No_snapshots_on_a_side_is_unavailable()
    {
        var (before, after) = ChangeImpact.Calculate([Day(1, 2_000), Day(2, 3_000)], T0.AddDays(0.5));

        Assert.Null(before.Metric.Value);
        Assert.Equal(Confidence.Unavailable, before.Metric.Confidence);
        Assert.Equal(1_000, after.Metric.Value);
    }
}
