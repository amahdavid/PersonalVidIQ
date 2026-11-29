using PersonalVidIQ.Application.Analytics;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class RetentionAnalyzerTests
{
    /// <summary>100 points at ratios 0.01 .. 1.00, watch ratio falling linearly from 1.0 to 0.01.</summary>
    private static List<RetentionPoint> Linear(int count = 100) =>
        Enumerable.Range(1, count).Select(i => new RetentionPoint(i / (double)count, 1.0 - (i - 1) / (double)count, 1.0)).ToList();

    [Fact]
    public void Long_form_hook_is_the_point_nearest_30_seconds()
    {
        var summary = RetentionAnalyzer.Summarize(Linear(), 600, isShort: false);

        Assert.Equal(30, summary.HookAtSeconds);
        Assert.Equal(1.0 - 4 / 100.0, summary.Hook!.Value, 6); // ratio 0.05 is the 5th point
    }

    [Fact]
    public void Long_form_under_5_minutes_hook_is_at_10_percent()
    {
        var summary = RetentionAnalyzer.Summarize(Linear(), 240, isShort: false);

        Assert.Equal(24, summary.HookAtSeconds, 6);
        Assert.Equal(1.0 - 9 / 100.0, summary.Hook!.Value, 6); // ratio 0.10
    }

    [Fact]
    public void Short_hook_is_at_25_percent()
    {
        var summary = RetentionAnalyzer.Summarize(Linear(), 60, isShort: true);

        Assert.Equal(15, summary.HookAtSeconds, 6);
        Assert.Equal(1.0 - 24 / 100.0, summary.Hook!.Value, 6); // ratio 0.25
    }

    [Fact]
    public void Biggest_drops_are_the_three_largest_falls_ignoring_rises_and_the_last_5_percent()
    {
        var points = Enumerable.Range(1, 100).Select(i => new RetentionPoint(i / 100.0, 0.9, null)).ToList();
        points[10] = points[10] with { WatchRatio = 0.6 };  // fall of 0.3 at ratio 0.11, then a rise back
        points[20] = points[20] with { WatchRatio = 0.8 };  // fall of 0.1 at 0.21
        points[30] = points[30] with { WatchRatio = 0.7 };  // fall of 0.2 at 0.31
        points[40] = points[40] with { WatchRatio = 0.85 }; // fall of 0.05 at 0.41
        points[97] = points[97] with { WatchRatio = 0.1 };  // end-screen fall at 0.98: ignored

        var summary = RetentionAnalyzer.Summarize(points, 1000, isShort: false);

        Assert.Equal([110.0, 310.0, 210.0], summary.BiggestDrops.Select(d => Math.Round(d.AtSeconds, 6)));
        Assert.Equal([0.3, 0.2, 0.1], summary.BiggestDrops.Select(d => Math.Round(d.Drop, 6)));
    }

    [Fact]
    public void Looping_is_true_when_any_ratio_is_above_1()
    {
        var points = Linear();
        points[3] = points[3] with { WatchRatio = 1.2 };

        Assert.True(RetentionAnalyzer.Summarize(points, 40, isShort: true).Looping);
        Assert.False(RetentionAnalyzer.Summarize(Linear(), 40, isShort: true).Looping);
    }

    [Fact]
    public void Hundred_points_compact_to_twenty_averaged_in_buckets_of_five()
    {
        var summary = RetentionAnalyzer.Summarize(Linear(), 600, isShort: false);

        Assert.Equal(20, summary.Compact20.Count);
        Assert.Equal(0.03, summary.Compact20[0].Ratio, 6);       // mean of 0.01..0.05
        Assert.Equal(1.0 - 0.02, summary.Compact20[0].WatchRatio, 6);
    }

    [Fact]
    public void Relative_retention_is_averaged_for_the_first_10_percent_and_overall()
    {
        var points = Enumerable.Range(1, 100).Select(i => new RetentionPoint(i / 100.0, 0.5, i <= 10 ? 0.8 : 0.4)).ToList();

        var summary = RetentionAnalyzer.Summarize(points, 600, isShort: false);

        Assert.Equal(0.8, summary.RelativeFirst10Pct!.Value, 6);
        Assert.Equal((10 * 0.8 + 90 * 0.4) / 100, summary.RelativeOverall!.Value, 6);
    }

    [Fact]
    public void No_points_gives_an_empty_summary()
    {
        var summary = RetentionAnalyzer.Summarize([], 600, isShort: false);

        Assert.Null(summary.Hook);
        Assert.Empty(summary.BiggestDrops);
        Assert.Empty(summary.Compact20);
        Assert.Null(summary.RelativeOverall);
    }
}
