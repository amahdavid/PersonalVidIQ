using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Collection;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Infrastructure.Persistence;
using PersonalVidIQ.Infrastructure.YouTube;
using PersonalVidIQ.UnitTests.Services;

namespace PersonalVidIQ.IntegrationTests.Persistence;

/// <summary>The collector against real PostgreSQL stores and a fake YouTube.</summary>
public sealed class CollectionServiceTests(DatabaseFixture db) : IAsyncLifetime
{
    private const string ChannelId = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string Playlist = "UUaaaaaaaaaaaaaaaaaaaaaa";

    private readonly FakeYouTube _youTube = new();
    private readonly FakeThumbnailFetcher _thumbnails = new();
    private readonly FakeTimeProvider _time = new(TestData.Now);
    private readonly DataCollectionOptions _collection = new() { InitialUploadsToTrack = 50 };
    private readonly YouTubeOptions _youTubeOptions = new();
    private InMemoryQuotaLedger? _ledger;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private IOptions<DataCollectionOptions> Options => Microsoft.Extensions.Options.Options.Create(_collection);

    private InMemoryQuotaLedger Ledger => _ledger ??= new InMemoryQuotaLedger(Microsoft.Extensions.Options.Options.Create(_youTubeOptions), _time);

    private SnapshotStore Snapshots => new(db.Factory, Options);

    private TrackingService Tracking => new(_youTube, new ChannelStore(db.Factory, _time), new VideoStore(db.Factory, _time), Snapshots,
        new ChannelVideoLoader(_youTube, Snapshots, Options, _time), Options);

    private CollectionService Collector => new(
        _youTube,
        new CollectionStateStore(db.Factory),
        new CollectionRunLog(db.Factory, _time),
        new ChannelStore(db.Factory, _time),
        new VideoStore(db.Factory, _time),
        Snapshots,
        new RetentionService(db.Factory, Options, Microsoft.Extensions.Options.Options.Create(new PersonalVidIQ.Application.Options.MediaOptions { PreferredCaptionLanguages = ["en"] }), _time, NullLogger<RetentionService>.Instance),
        Ledger,
        _thumbnails,
        _ownAuth,
        _ownData,
        Options,
        _time,
        NullLogger<CollectionService>.Instance);

    private const string OwnChannel = "UCownownownownownownownow";
    private readonly FakeOwnAuth _ownAuth = new();
    private readonly FakeOwnData _ownData = new();

    public async ValueTask InitializeAsync()
    {
        await db.ResetAsync();
        _youTube.Channels[ChannelId] = TestData.Channel(ChannelId) with { CustomUrl = "@footballfacts" };
        // One upload 10 h old (new tier) and one 5 days old (recent tier).
        AddVideo("newupload01", TimeSpan.FromHours(10));
        AddVideo("olderupload", TimeSpan.FromDays(5));
        _youTube.Playlists[Playlist] = ["newupload01", "olderupload"];
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private void AddVideo(string id, TimeSpan age, long views = 1_000) =>
        _youTube.Videos[id] = TestData.Video(id) with { PublishedAtUtc = _time.GetUtcNow() - age, ViewCount = views };

    private void Advance(TimeSpan by)
    {
        _time.Advance(by);
        // Fresh reads are stamped with the current time.
        foreach (var id in _youTube.Videos.Keys.ToList())
        {
            _youTube.Videos[id] = _youTube.Videos[id] with { RetrievedAtUtc = _time.GetUtcNow(), ViewCount = _youTube.Videos[id].ViewCount + 500 };
        }

        _youTube.Channels[ChannelId] = _youTube.Channels[ChannelId] with { RetrievedAtUtc = _time.GetUtcNow() };
    }

    [Fact]
    public async Task Nothing_is_due_right_after_tracking()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal("Succeeded", report.Status);
        Assert.Equal(0, report.SnapshotsSaved);
        Assert.Equal(2, report.VideosNotDue);
        Assert.Contains(report.Notes, n => n.Contains("Nothing is due", StringComparison.Ordinal));
        Assert.NotNull(report.NextDueUtc);
    }

    [Fact]
    public async Task After_three_hours_new_videos_and_uploads_are_refreshed_and_new_uploads_tracked()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromHours(3));
        AddVideo("brandnew001", TimeSpan.FromMinutes(30));
        _youTube.Playlists[Playlist].Insert(0, "brandnew001");
        var callsBefore = _youTube.Calls;

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal("Succeeded", report.Status);
        Assert.Equal(0, report.ChannelsSnapshotted);         // daily, not due
        Assert.Equal(1, report.UploadChecks);                // every 3 h
        Assert.Equal("brandnew001", Assert.Single(report.NewUploadsTracked).VideoId);
        Assert.Equal(1, report.VideosRefreshedByTier["new"]); // newupload01
        Assert.Equal(1, report.VideosNotDue);                // olderupload (daily)
        Assert.Equal(2, report.SnapshotsSaved);               // brandnew001 + newupload01
        Assert.Equal(3, _youTube.Calls - callsBefore);        // playlist + videos.list(new) + videos.list(due)

        var history = await Snapshots.GetVideoSnapshotsAsync("newupload01", null, Ct);
        Assert.Equal(2, history.Count);

        await using var ctx = await db.Factory.CreateDbContextAsync(Ct);
        var run = await ctx.CollectionRuns.SingleAsync(Ct);
        Assert.Equal("Succeeded", run.Status);
        Assert.Equal(1, run.NewVideosTracked);
    }

    [Fact]
    public async Task Deleted_videos_are_untracked_and_reported()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromDays(1));
        _youTube.Videos.Remove("olderupload");
        _youTube.Playlists[Playlist].Remove("olderupload");

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal(["olderupload"], report.NoLongerAvailable);
        Assert.Equal(1, report.ChannelsSnapshotted);
        Assert.False((await new VideoStore(db.Factory, _time).FindAsync("olderupload", Ct))!.IsTracked);
    }

    [Fact]
    public async Task Dry_run_plans_without_fetching_or_saving()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromDays(2));
        var callsBefore = _youTube.Calls;

        var report = await Collector.CollectAsync(new CollectRequest("test", DryRun: true), Ct);

        Assert.Equal("Planned", report.Status);
        Assert.Equal(callsBefore, _youTube.Calls);
        Assert.Equal(0, report.SnapshotsSaved);
        Assert.Equal(1 + 1 + 1 + 1, report.EstimatedUnits); // channels.list, playlist, new-uploads videos.list, due videos.list
    }

    [Fact]
    public async Task Force_refreshes_everything_but_respects_snapshot_spacing()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromMinutes(20));

        var report = await Collector.CollectAsync(new CollectRequest("test", Force: true), Ct);

        Assert.Equal(1, report.ChannelsSnapshotted);
        Assert.Equal(2, report.VideosRefreshedByTier.Values.Sum());
        Assert.Equal(3, report.SnapshotsSaved);
    }

    [Fact]
    public async Task Quota_reserve_skips_video_work()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromDays(2));
        _youTubeOptions.DailyQuotaUnits = 1_000; // everything left is the 1,000-unit reserve
        var callsBefore = _youTube.Calls;

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal(2, report.VideosSkippedForQuota);
        Assert.Equal(callsBefore, _youTube.Calls);
        Assert.Contains(report.Notes, n => n.Contains("Quota budget", StringComparison.Ordinal));
    }

    private static string Thumb(string id) => $"https://i.ytimg.com/vi/{id}/hqdefault.jpg";

    [Fact]
    public async Task Refreshed_tracked_videos_get_their_thumbnail_hashed_and_a_new_hash_is_a_new_version()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromHours(3));
        AddVideo("brandnew001", TimeSpan.FromMinutes(30));
        _youTube.Playlists[Playlist].Insert(0, "brandnew001");
        _thumbnails.Result = url => new ThumbnailFetch(false, "h1-" + url, "\"e1\"");

        await Collector.CollectAsync(new CollectRequest("test"), Ct);

        // newupload01 was due (new tier) and brandnew001 was just picked up; olderupload wasn't due.
        Assert.Equal([Thumb("brandnew001"), Thumb("newupload01")], _thumbnails.Calls.Select(c => c.Url).Order());
        var versions = await new VideoStore(db.Factory, _time).GetVersionsAsync("newupload01", Ct);
        Assert.Equal("h1-" + Thumb("newupload01"), Assert.Single(versions).ThumbnailHash);

        Advance(TimeSpan.FromHours(3));
        _thumbnails.Calls.Clear();
        _thumbnails.Result = url => new ThumbnailFetch(false, "h2-" + url, "\"e2\"");

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Contains((Thumb("newupload01"), (string?)"\"e1\""), _thumbnails.Calls);
        versions = await new VideoStore(db.Factory, _time).GetVersionsAsync("newupload01", Ct);
        Assert.Equal(2, versions.Count);
        Assert.Equal("h2-" + Thumb("newupload01"), versions[1].ThumbnailHash);
        Assert.Contains(report.Notes, n => n.Contains("2 thumbnail changes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Not_modified_thumbnail_adds_no_version()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromHours(3));
        _thumbnails.Result = _ => new ThumbnailFetch(false, "h1", "\"e1\"");
        await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Advance(TimeSpan.FromHours(3));
        _thumbnails.Result = _ => new ThumbnailFetch(true, null, null);
        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        var version = Assert.Single(await new VideoStore(db.Factory, _time).GetVersionsAsync("newupload01", Ct));
        Assert.Equal("h1", version.ThumbnailHash);
        Assert.Contains(report.Notes, n => n.Contains("0 thumbnail changes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Untracked_videos_and_dry_runs_never_fetch_thumbnails()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        await new VideoStore(db.Factory, _time).UpsertAsync([TestData.Video("untracked01")], null, Ct);
        Advance(TimeSpan.FromDays(2));

        await Collector.CollectAsync(new CollectRequest("test", DryRun: true), Ct);
        Assert.Empty(_thumbnails.Calls);

        await Collector.CollectAsync(new CollectRequest("test", Force: true), Ct);
        Assert.NotEmpty(_thumbnails.Calls);
        Assert.DoesNotContain(_thumbnails.Calls, c => c.Url == Thumb("untracked01"));
    }

    [Fact]
    public async Task A_failing_thumbnail_check_never_fails_the_refresh()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromHours(3));
        _thumbnails.Result = _ => throw new InvalidOperationException("boom");

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal("Succeeded", report.Status);
        Assert.Equal(1, report.VideosRefreshedByTier["new"]);
    }

    [Fact]
    public async Task Switching_to_a_higher_resolution_thumbnail_is_not_a_change()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        Advance(TimeSpan.FromHours(3));
        _thumbnails.Result = url => new ThumbnailFetch(false, "bytes-of-" + url, null); // each resolution hashes differently
        await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Advance(TimeSpan.FromHours(3));
        _youTube.Videos["newupload01"] = _youTube.Videos["newupload01"] with { ThumbnailUrl = "https://i.ytimg.com/vi/newupload01/maxresdefault.jpg" };
        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        var version = Assert.Single(await new VideoStore(db.Factory, _time).GetVersionsAsync("newupload01", Ct));
        Assert.Equal("https://i.ytimg.com/vi/newupload01/maxresdefault.jpg", version.ThumbnailUrl);
        Assert.Equal("bytes-of-https://i.ytimg.com/vi/newupload01/maxresdefault.jpg", version.ThumbnailHash);
        Assert.Contains(report.Notes, n => n.Contains("0 thumbnail changes", StringComparison.Ordinal));
    }

    // ---------- connected (own) channels ----------

    [Fact]
    public async Task A_connected_channels_latest_uploads_are_saved_with_versions_and_thumbnail_checks()
    {
        _ownAuth.Channels.Add(new OwnChannel(OwnChannel, "@mine", "Mine", true, SignInState.Ok, null));
        _ownData.Videos["ownvideo001"] = TestData.Video("ownvideo001") with { ChannelId = OwnChannel, ThumbnailUrl = "https://i.ytimg.com/vi/ownvideo001/hqdefault.jpg", PrivacyStatus = "private" };

        await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal(1, _ownData.UploadCalls);
        var store = new VideoStore(db.Factory, _time);
        var stored = await store.FindAsync("ownvideo001", Ct);
        Assert.NotNull(stored);
        Assert.False(stored.IsTracked);
        Assert.Single(await store.GetVersionsAsync("ownvideo001", Ct));
        Assert.Contains(_thumbnails.Calls, c => c.Url.Contains("ownvideo001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_expired_connected_channel_is_skipped_with_a_note_and_the_refresh_still_succeeds()
    {
        _ownAuth.Channels.Add(new OwnChannel(OwnChannel, "@mine", "Mine", true, SignInState.Expired, null));

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Equal(0, _ownData.UploadCalls);
        Assert.Contains(report.Notes, n => n.Contains("personalvidiq auth --renew", StringComparison.Ordinal));
        Assert.NotEqual("Failed", report.Status);
    }

    [Fact]
    public async Task A_tracked_video_on_a_connected_channel_that_went_private_is_not_untracked()
    {
        await Tracking.TrackChannelAsync("@footballfacts", Ct);
        _ownAuth.Channels.Add(new OwnChannel(ChannelId, "@footballfacts", "Football", true, SignInState.Ok, null));
        Advance(TimeSpan.FromDays(1));
        _ownData.Videos["olderupload"] = _youTube.Videos["olderupload"] with { PrivacyStatus = "private" };
        _youTube.Videos.Remove("olderupload"); // the public API no longer returns it...
        _youTube.Playlists[Playlist].Remove("olderupload"); // ...nor lists it in the public uploads playlist

        var report = await Collector.CollectAsync(new CollectRequest("test"), Ct);

        Assert.Empty(report.NoLongerAvailable);
        Assert.True((await new VideoStore(db.Factory, _time).FindAsync("olderupload", Ct))!.IsTracked);
    }

    [Fact]
    public async Task A_dry_run_makes_no_own_channel_calls()
    {
        _ownAuth.Channels.Add(new OwnChannel(OwnChannel, "@mine", "Mine", true, SignInState.Ok, null));

        await Collector.CollectAsync(new CollectRequest("test", DryRun: true), Ct);

        Assert.Equal(0, _ownData.UploadCalls);
        Assert.Equal(0, _ownAuth.ListCalls);
    }

    private sealed class FakeOwnAuth : IOwnChannelAuth
    {
        public List<OwnChannel> Channels { get; } = [];
        public int ListCalls { get; private set; }

        public Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<OwnChannel>>(Channels);
        }

        public Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void InvalidateAccessToken(string channelId) => throw new NotSupportedException();
    }

    private sealed class FakeOwnData : IOwnChannelDataClient
    {
        public Dictionary<string, VideoData> Videos { get; } = new();
        public int UploadCalls { get; private set; }

        public Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken)
        {
            UploadCalls++;
            return Task.FromResult<IReadOnlyList<PlaylistVideo>>(Videos.Values.Where(v => v.ChannelId == channelId).Select(v => new PlaylistVideo(v.Id, v.Title, v.PublishedAtUtc)).ToList());
        }

        public Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken) =>
            Task.FromResult(new VideoBatch(ids.Where(Videos.ContainsKey).Select(id => Videos[id]).ToList(), ids.Where(id => !Videos.ContainsKey(id)).ToList()));
    }
}
