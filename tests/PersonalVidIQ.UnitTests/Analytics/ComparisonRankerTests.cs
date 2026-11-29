using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class ComparisonRankerTests
{
    private static readonly DateOnly R1Start = new(2026, 10, 31), R1End = new(2026, 11, 28);

    private static ComparedVideo Row(string id, double? first7 = null, double? avd = null, bool partial = false, StudioCtr? ctr = null) =>
        new(id, $"T {id}", null, VideoFormat.LongForm, partial, first7, 100, avd, 50, 0.7,
            CalculatedMetric.Unavailable("packaging_share_percent", "percent", "f", "none"),
            CalculatedMetric.Unavailable("search_share_percent", "percent", "f", "none"),
            5, ctr);

    [Fact]
    public void Higher_values_rank_first_and_nulls_are_left_out_not_treated_as_zero()
    {
        var rankings = ComparisonRanker.Rank([Row("a", avd: 100), Row("b", avd: null), Row("c", avd: 300)]);

        var avd = rankings.Single(r => r.Measure == "avd_seconds");
        Assert.Equal(["c", "a"], avd.OrderedVideoIds);
        Assert.Equal("c", avd.Best);
        Assert.Equal("a", avd.Worst);
        Assert.Equal(["b"], avd.LeftOut);
    }

    [Fact]
    public void Partial_first_week_views_are_left_out_of_that_ranking()
    {
        var rankings = ComparisonRanker.Rank([Row("a", first7: 500), Row("b", first7: 40, partial: true), Row("c", first7: 900)]);

        var first7 = rankings.Single(r => r.Measure == "first_7_day_views");
        Assert.Equal(["c", "a"], first7.OrderedVideoIds);
        Assert.Equal(["b"], first7.LeftOut);
        Assert.NotNull(first7.Note);
    }

    [Fact]
    public void Ctr_is_ranked_only_among_imports_with_the_most_common_date_range()
    {
        var rankings = ComparisonRanker.Rank(
        [
            Row("a", ctr: new StudioCtr(1000, 4.0, R1Start, R1End)),
            Row("b", ctr: new StudioCtr(1000, 6.0, R1Start, R1End)),
            Row("c", ctr: new StudioCtr(1000, 9.0, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 28))),
            Row("d"),
        ]);

        var ctr = rankings.Single(r => r.Measure == "ctr_percent");
        Assert.Equal(["b", "a"], ctr.OrderedVideoIds);
        Assert.Equal(["c", "d"], ctr.LeftOut);
        Assert.Contains("2026-10-31", ctr.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_any_studio_import_there_is_no_ctr_measure()
    {
        var rankings = ComparisonRanker.Rank([Row("a"), Row("b")]);

        Assert.DoesNotContain(rankings, r => r.Measure == "ctr_percent");
    }
}
