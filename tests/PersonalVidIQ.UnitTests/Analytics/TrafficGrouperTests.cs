using PersonalVidIQ.Application.Analytics;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class TrafficGrouperTests
{
    [Fact]
    public void Shares_split_packaging_search_and_other_and_sum_to_one()
    {
        var split = TrafficGrouper.Group(
        [
            new TrafficSource("RELATED_VIDEO", 400, 120),
            new TrafficSource("SUBSCRIBER", 200, 150),
            new TrafficSource("YT_SEARCH", 300, 200),
            new TrafficSource("EXT_URL", 100, 60),
        ]);

        Assert.Equal(0.6, split.PackagingShare, 6);
        Assert.Equal(0.3, split.SearchShare, 6);
        Assert.Equal(0.1, split.OtherShare, 6);
        Assert.Equal(1.0, split.PackagingShare + split.SearchShare + split.OtherShare, 6);
    }

    [Theory]
    [InlineData("SHORTS")]
    [InlineData("YT_CHANNEL")]
    [InlineData("YT_OTHER_PAGE")]
    [InlineData("NOTIFICATION")]
    public void Feed_and_channel_sources_count_as_packaging(string source)
    {
        var split = TrafficGrouper.Group([new TrafficSource(source, 10, null)]);

        Assert.Equal(1.0, split.PackagingShare, 6);
    }

    [Fact]
    public void Empty_input_gives_zero_shares()
    {
        var split = TrafficGrouper.Group([]);

        Assert.Equal(0, split.PackagingShare);
        Assert.Equal(0, split.SearchShare);
        Assert.Equal(0, split.OtherShare);
        Assert.Empty(split.Sources);
    }
}
