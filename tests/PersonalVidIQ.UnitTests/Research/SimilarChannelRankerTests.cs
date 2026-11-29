using PersonalVidIQ.Application.Research;

namespace PersonalVidIQ.UnitTests.Research;

public sealed class SimilarChannelRankerTests
{
    private const string Target = "UCtarget";

    private static IEnumerable<(string, SimilarSignal)> Hits(string channel, SimilarSignal signal, int count) =>
        Enumerable.Repeat((channel, signal), count);

    [Fact]
    public void Two_signals_outrank_one_signal_found_many_times()
    {
        var hits = Hits("UCmany", SimilarSignal.CachedSearch, 5)
            .Concat(Hits("UCtwo", SimilarSignal.Featured, 1))
            .Concat(Hits("UCtwo", SimilarSignal.SharedKeywords, 1));

        var ranked = SimilarChannelRanker.Rank(hits, Target, 10);

        Assert.Equal(["UCtwo", "UCmany"], ranked.Select(c => c.ChannelId));
        Assert.Equal(5, ranked[1].Counts[SimilarSignal.CachedSearch]);
        Assert.Equal(2, ranked[0].Counts.Count);
    }

    [Fact]
    public void Ties_go_to_the_highest_single_count_then_channel_id()
    {
        var hits = Hits("UCb", SimilarSignal.Featured, 1)
            .Concat(Hits("UCa", SimilarSignal.Featured, 1))
            .Concat(Hits("UCc", SimilarSignal.CachedSearch, 3));

        var ranked = SimilarChannelRanker.Rank(hits, Target, 10);

        Assert.Equal(["UCc", "UCa", "UCb"], ranked.Select(c => c.ChannelId));
    }

    [Fact]
    public void The_target_channel_is_excluded()
    {
        var hits = Hits(Target, SimilarSignal.CachedSearch, 4).Concat(Hits("UCx", SimilarSignal.Featured, 1));

        var ranked = SimilarChannelRanker.Rank(hits, Target, 10);

        Assert.Equal("UCx", Assert.Single(ranked).ChannelId);
    }

    [Fact]
    public void Max_is_respected_and_blank_ids_are_ignored()
    {
        var hits = Enumerable.Range(0, 8).SelectMany(i => Hits($"UC{i}", SimilarSignal.Featured, 1)).Concat(Hits("", SimilarSignal.Featured, 3));

        Assert.Equal(3, SimilarChannelRanker.Rank(hits, Target, 3).Count);
        Assert.Equal(8, SimilarChannelRanker.Rank(hits, Target, 100).Count);
    }

    [Fact]
    public void Top_keywords_ignore_terms_used_by_fewer_than_the_minimum_number_of_videos()
    {
        var extractor = new TermExtractor();
        var titles = new[] { "Air fryer chicken", "Air fryer salmon", "Bread baking" };

        var top = SimilarChannelRanker.TopKeywords(titles.Select(t => extractor.Extract(t)), 10, minVideos: 2);

        Assert.Equal(["air fryer"], top);
    }

    [Fact]
    public void Top_keywords_rank_by_video_count_and_drop_words_that_only_appear_inside_a_phrase()
    {
        var extractor = new TermExtractor();
        var titles = new[]
        {
            "Air fryer chicken", "Air fryer salmon", "Air fryer potatoes", "Slow cooker stew", "Slow cooker chili", "Bread baking",
        };

        var top = SimilarChannelRanker.TopKeywords(titles.Select(t => extractor.Extract(t)), 3);

        Assert.Equal(["air fryer", "slow cooker"], top.Take(2));
        Assert.DoesNotContain("air", top);
        Assert.DoesNotContain("fryer", top);
        Assert.Equal(3, top.Count);
    }
}
