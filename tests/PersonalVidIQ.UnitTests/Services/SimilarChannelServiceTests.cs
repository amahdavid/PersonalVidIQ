using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Research;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class SimilarChannelServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);
    private static readonly string Target = Id('t');

    // Every target video carries the same four tags, so the target's top keywords are, in order:
    // "air fryer", "bread baking", "meal prep", "slow cooker" (titles add no terms).
    private static readonly string[] TargetTags = ["air fryer", "slow cooker", "bread baking", "meal prep"];

    private readonly FakeYouTube _youtube = new();
    private readonly FakeSearchCache _cache = new();
    private readonly FakeResearchStore _store = new();
    private readonly FakeTimeProvider _time = new(Now);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(char c) => "UC" + new string(c, 22);

    private SimilarChannelService Create()
    {
        var loader = new ChannelVideoLoader(_youtube, new FakeSnapshots(), Options.Create(new DataCollectionOptions()), _time);
        return new SimilarChannelService(_youtube, loader, _cache, _store, Options.Create(new ResearchOptions()));
    }

    private ChannelData AddChannel(string id, string title, long? subs = 1000, bool hidden = false)
    {
        var c = new ChannelData(id, title, "", "@" + title.ToLowerInvariant(), null, null, null, "UU" + id, subs, hidden, 5_000, 40, Now);
        _youtube.Channels[id] = c;
        return c;
    }

    private void AddTargetWithUploads(int videos = 4)
    {
        AddChannel(Target, "Target");
        _youtube.Playlists["UU" + Target] = [];
        for (var i = 0; i < videos; i++)
        {
            var id = $"tv{i}";
            _youtube.Videos[id] = new VideoData(id, Target, "Target", $"Episode {i}", "", Now.AddDays(-i), TimeSpan.FromMinutes(5), null, TargetTags, null, null, 100, 1, 1, Now);
            _youtube.Playlists["UU" + Target].Add(id);
        }
    }

    private void AddSearchableVideo(string videoId, string channelId, string channelTitle = "Other")
    {
        _youtube.Videos[videoId] = new VideoData(videoId, channelId, channelTitle, "Some title", "", Now, TimeSpan.FromMinutes(5), null, [], null, null, 10, 1, 1, Now);
        _youtube.SearchResults.Add(videoId);
    }

    private static SimilarChannelsQuery Query(int max = 10, int search = 0) => new(Target, max, search);

    private async Task<YouTubeApiException> InvalidAsync(SimilarChannelsQuery q)
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().FindAsync(q, Ct));
        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        return ex;
    }

    [Fact]
    public async Task No_keyword_search_by_default()
    {
        AddTargetWithUploads();
        _youtube.Featured[Target] = [Id('b')];
        AddChannel(Id('b'), "Bee");

        var report = await Create().FindAsync(Query(), Ct);

        Assert.Empty(_youtube.SearchRequests);
        Assert.Equal(["air fryer", "bread baking", "meal prep", "slow cooker"], report.TargetKeywords);
    }

    [Fact]
    public async Task One_keyword_search_uses_the_top_keyword()
    {
        AddTargetWithUploads();
        AddSearchableVideo("sv1", Id('s'));
        AddChannel(Id('s'), "Searcher");

        var report = await Create().FindAsync(Query(search: 1), Ct);

        Assert.Equal("air fryer", Assert.Single(_youtube.SearchRequests).Query);
        var found = Assert.Single(report.Channels);
        Assert.Equal(Id('s'), found.ChannelId);
        Assert.Equal(SimilarSignal.KeywordSearch, Assert.Single(found.Signals).Signal);
    }

    [Fact]
    public async Task Two_keyword_searches_use_the_top_two_keywords()
    {
        AddTargetWithUploads();
        AddSearchableVideo("sv1", Id('s'));
        AddChannel(Id('s'), "Searcher");

        var report = await Create().FindAsync(Query(search: 2), Ct);

        Assert.Equal(["air fryer", "bread baking"], _youtube.SearchRequests.Select(r => r.Query));
        // The same channel shows up in both searches: its count is 2.
        Assert.Equal(2, Assert.Single(Assert.Single(report.Channels).Signals).Count);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public async Task Search_keywords_outside_0_to_2_is_invalid_input(int n)
    {
        AddTargetWithUploads();

        await InvalidAsync(Query(search: n));

        Assert.Equal(0, _youtube.Calls);
    }

    [Fact]
    public async Task Results_list_signals_and_subscribers_from_one_channels_batch()
    {
        AddTargetWithUploads();
        _youtube.Featured[Target] = [Id('b'), Id('c')];
        AddChannel(Id('b'), "Bee", subs: 12_345);
        AddChannel(Id('c'), "Cee", subs: null, hidden: true);

        var report = await Create().FindAsync(Query(), Ct);

        var batch = Assert.Single(_youtube.ChannelBatches);
        Assert.Equal([Id('b'), Id('c')], batch.OrderBy(x => x, StringComparer.Ordinal));
        var bee = report.Channels.Single(c => c.ChannelId == Id('b'));
        Assert.Equal("Bee", bee.Title);
        Assert.Equal(12_345, bee.SubscriberCount);
        Assert.Equal(40, bee.VideoCount);
        Assert.Equal(5_000, bee.TotalViews);
        Assert.Equal(new[] { (SimilarSignal.Featured, 1) }, bee.Signals.Select(s => (s.Signal, s.Count)));
        Assert.Null(report.Channels.Single(c => c.ChannelId == Id('c')).SubscriberCount);
    }

    [Fact]
    public async Task Nothing_found_suggests_a_keyword_search()
    {
        AddTargetWithUploads();

        var report = await Create().FindAsync(Query(), Ct);

        Assert.Empty(report.Channels);
        Assert.Contains(report.Notes, n => n.Contains("searchKeywords: 1", StringComparison.Ordinal));
        Assert.Empty(_youtube.ChannelBatches);
    }

    [Fact]
    public async Task Cached_search_signal_counts_channels_sharing_a_result_set_with_the_target()
    {
        AddTargetWithUploads();
        AddChannel(Id('x'), "Ex");
        AddChannel(Id('y'), "Why");
        AddChannel(Id('z'), "Zed");
        _cache.Recent.Add(Result(Hit(Target), Hit(Id('x')), Hit(Id('x')), Hit(Id('y'))));
        _cache.Recent.Add(Result(Hit(Target), Hit(Id('x'))));
        _cache.Recent.Add(Result(Hit(Id('z')), Hit(Id('y')))); // no target hit: ignored

        var report = await Create().FindAsync(Query(), Ct);

        var x = report.Channels.Single(c => c.ChannelId == Id('x'));
        Assert.Equal((SimilarSignal.CachedSearch, 2), (x.Signals[0].Signal, x.Signals[0].Count)); // once per result set, not per hit
        Assert.Equal(1, report.Channels.Single(c => c.ChannelId == Id('y')).Signals[0].Count);
        Assert.DoesNotContain(report.Channels, c => c.ChannelId == Id('z'));
        Assert.DoesNotContain(report.Channels, c => c.ChannelId == Target);
    }

    [Fact]
    public async Task Shared_keywords_count_stored_videos_sharing_at_least_three_top_keywords()
    {
        AddTargetWithUploads();
        AddChannel(Id('k'), "Kay");
        AddChannel(Id('j'), "Jay");
        _store.Videos.Add(Stored("k1", Id('k'), ["air fryer", "slow cooker", "meal prep"]));
        _store.Videos.Add(Stored("k2", Id('k'), ["air fryer", "slow cooker", "bread baking", "extra"]));
        _store.Videos.Add(Stored("k3", Id('k'), ["air fryer", "slow cooker"])); // only 2 shared
        _store.Videos.Add(Stored("j1", Id('j'), ["air fryer", "slow cooker"]));
        _store.Videos.Add(Stored("t9", Target, TargetTags)); // the target's own stored videos don't count

        var report = await Create().FindAsync(Query(), Ct);

        var kay = Assert.Single(report.Channels);
        Assert.Equal(Id('k'), kay.ChannelId);
        Assert.Equal((SimilarSignal.SharedKeywords, 2), (kay.Signals[0].Signal, kay.Signals[0].Count));
    }

    [Fact]
    public async Task Max_results_is_clamped_with_a_note_and_only_the_top_candidates_are_looked_up()
    {
        AddTargetWithUploads();
        var ids = Enumerable.Range(0, 30).Select(i => "UC" + i.ToString("D22", System.Globalization.CultureInfo.InvariantCulture)).ToList();
        _youtube.Featured[Target] = ids;
        foreach (var id in ids)
        {
            AddChannel(id, "Ch" + id[^2..]);
        }

        var report = await Create().FindAsync(Query(max: 100), Ct);

        Assert.Equal(25, report.Channels.Count);
        Assert.Contains(report.Notes, n => n.Contains("25", StringComparison.Ordinal));
        Assert.Equal(25, _youtube.ChannelBatches.Last().Count);
    }

    [Fact]
    public async Task Candidates_youtube_does_not_return_are_dropped_with_a_note()
    {
        AddTargetWithUploads();
        _youtube.Featured[Target] = [Id('b'), Id('g')];
        AddChannel(Id('b'), "Bee");

        var report = await Create().FindAsync(Query(), Ct);

        Assert.Equal(Id('b'), Assert.Single(report.Channels).ChannelId);
        Assert.Contains(report.Notes, n => n.Contains(Id('g'), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reached_search_cap_is_a_note_not_a_failure()
    {
        AddTargetWithUploads();
        _youtube.Featured[Target] = [Id('b')];
        AddChannel(Id('b'), "Bee");
        _youtube.SearchFailure = new YouTubeApiException(YouTubeErrorKind.SearchCapReached, "cap");

        var report = await Create().FindAsync(Query(search: 1), Ct);

        Assert.Single(report.Channels);
        Assert.Contains(report.Notes, n => n.Contains("search cap", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_channel_with_no_uploads_still_reports_featured_channels_with_a_note()
    {
        AddChannel(Target, "Target");
        _youtube.Featured[Target] = [Id('b')];
        AddChannel(Id('b'), "Bee");

        var report = await Create().FindAsync(Query(search: 1), Ct);

        Assert.Empty(report.TargetKeywords);
        Assert.Empty(_youtube.SearchRequests);
        Assert.Equal(Id('b'), Assert.Single(report.Channels).ChannelId);
        Assert.Contains(report.Notes, n => n.Contains("keyword", StringComparison.OrdinalIgnoreCase));
    }

    private void CacheTopKeywordSearch()
    {
        // As left by an earlier keyword search for the top keyword (any spacing or case): holds a target video and channel s.
        AddChannel(Id('s'), "Searcher");
        AddSearchableVideo("sv1", Id('s'));
        _cache.Recent.Add(new SearchResult(new SearchRequest("  Air  Fryer "), [Hit(Target), Hit(Id('s'))], null, false, Now));
    }

    [Fact]
    public async Task Results_cached_by_this_tools_own_keyword_search_do_not_also_count_as_cached_search()
    {
        AddTargetWithUploads();
        CacheTopKeywordSearch();

        var report = await Create().FindAsync(Query(search: 1), Ct);

        var found = Assert.Single(report.Channels);
        Assert.Equal(SimilarSignal.KeywordSearch, Assert.Single(found.Signals).Signal);
    }

    [Fact]
    public async Task A_cached_search_for_the_top_keyword_counts_when_no_keyword_search_is_requested()
    {
        AddTargetWithUploads();
        CacheTopKeywordSearch();

        var report = await Create().FindAsync(Query(search: 0), Ct);

        var found = Assert.Single(report.Channels);
        Assert.Equal(SimilarSignal.CachedSearch, Assert.Single(found.Signals).Signal);
        Assert.Empty(_youtube.SearchRequests);
    }

    private void AddTargetWithOneOffTerms()
    {
        AddChannel(Target, "Target");
        _youtube.Playlists["UU" + Target] = [];
        string[][] tags = [["alpha one"], ["beta two"], ["gamma three"]];
        for (var i = 0; i < tags.Length; i++)
        {
            var id = $"tv{i}";
            _youtube.Videos[id] = new VideoData(id, Target, "Target", $"Episode {i}", "", Now.AddDays(-i), TimeSpan.FromMinutes(5), null, tags[i], null, null, 100, 1, 1, Now);
            _youtube.Playlists["UU" + Target].Add(id);
        }
    }

    [Fact]
    public async Task Terms_used_by_only_one_upload_are_not_keywords_and_skip_shared_keywords_and_search_with_notes()
    {
        AddTargetWithOneOffTerms();
        _store.Videos.Add(Stored("k1", Id('k'), ["alpha one", "beta two", "gamma three"]));

        var report = await Create().FindAsync(Query(search: 1), Ct);

        Assert.Empty(report.TargetKeywords);
        Assert.Empty(_youtube.SearchRequests);
        Assert.Empty(report.Channels);
        Assert.Contains(report.Notes, n => n.Contains("shared-keywords signal was skipped", StringComparison.Ordinal));
        Assert.Contains(report.Notes, n => n.Contains("no keyword search was run", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fewer_than_three_repeated_terms_skip_shared_keywords_but_still_search_the_top_term()
    {
        AddChannel(Target, "Target");
        _youtube.Playlists["UU" + Target] = [];
        for (var i = 0; i < 3; i++)
        {
            var id = $"tv{i}";
            _youtube.Videos[id] = new VideoData(id, Target, "Target", $"Episode {i}", "", Now, TimeSpan.FromMinutes(5), null, ["air fryer", $"unique {i}"], null, null, 100, 1, 1, Now);
            _youtube.Playlists["UU" + Target].Add(id);
        }

        _store.Videos.Add(Stored("k1", Id('k'), ["air fryer", "unique 0", "unique 1"]));

        var report = await Create().FindAsync(Query(search: 1), Ct);

        Assert.Equal(["air fryer"], report.TargetKeywords);
        Assert.Equal("air fryer", Assert.Single(_youtube.SearchRequests).Query);
        Assert.DoesNotContain(report.Channels, c => c.ChannelId == Id('k'));
        Assert.Contains(report.Notes, n => n.Contains("shared-keywords signal was skipped", StringComparison.Ordinal));
    }

    private static SearchHit Hit(string channelId) => new("v" + Guid.NewGuid().ToString("N")[..8], channelId, "c", "t", "", null, null);

    private static SearchResult Result(params SearchHit[] hits) =>
        new(new SearchRequest("q"), hits, null, false, Now);

    private static StoredVideoRecord Stored(string id, string channelId, string[] tags) =>
        new(id, channelId, "c", "Stored title", tags, Now, 300, null, []);

    private sealed class FakeSearchCache : ISearchCache
    {
        public List<SearchResult> Recent { get; } = [];

        public Task<SearchResult?> GetAsync(string key, CancellationToken cancellationToken) => Task.FromResult<SearchResult?>(null);

        public Task SetAsync(string key, SearchResult result, TimeSpan timeToLive, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<IReadOnlyList<SearchResult>> ListRecentAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SearchResult>>(Recent);
    }

    private sealed class FakeResearchStore : IResearchDataStore
    {
        public List<StoredVideoRecord> Videos { get; } = [];

        public Task<IReadOnlyList<StoredVideoRecord>> GetChannelVideosAsync(
            IReadOnlyCollection<string>? channelIds, DateTimeOffset snapshotsSinceUtc, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<StoredVideoRecord>> GetAllVideosAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredVideoRecord>>(Videos);
    }
}
