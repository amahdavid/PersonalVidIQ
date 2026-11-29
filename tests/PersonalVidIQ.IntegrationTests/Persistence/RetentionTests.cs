using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Domain.Enums;
using PersonalVidIQ.Infrastructure.Persistence;

namespace PersonalVidIQ.IntegrationTests.Persistence;

public sealed class RetentionTests(DatabaseFixture db) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(TestData.Now);

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await db.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static IOptions<MediaOptions> MediaOptionsFor() => Options.Create(new MediaOptions { PreferredCaptionLanguages = ["en"] });

    [Fact]
    public async Task Purge_enforces_30_day_rules()
    {
        var options = Options.Create(new DataCollectionOptions());
        var channels = new ChannelStore(db.Factory, _time);
        var videos = new VideoStore(db.Factory, _time);
        var snapshots = new SnapshotStore(db.Factory, options);
        var start = TestData.Now;

        // Tracked channel + tracked video, refreshed on day 0 and day 35.
        await channels.UpsertAsync(TestData.Channel(at: start), Ct);
        await channels.SetTrackedAsync("UCaaaaaaaaaaaaaaaaaaaaaa", true, Ct);
        await videos.UpsertAsync([TestData.Video("trackedvid1", at: start)], TrackingSource.Manual, Ct);
        await snapshots.AddVideoSnapshotsAsync([TestData.Video("trackedvid1", at: start)], Ct);
        await snapshots.AddChannelSnapshotsAsync([TestData.Channel(at: start)], Ct);

        // Untracked video and an untracked channel with no videos, never refreshed again.
        await videos.UpsertAsync([TestData.Video("untracked01", channelId: "UCaaaaaaaaaaaaaaaaaaaaaa", at: start)], null, Ct);
        await channels.UpsertAsync(TestData.Channel("UCbbbbbbbbbbbbbbbbbbbbbb", at: start), Ct);

        // Search cache that has expired, and quota rows from 10 days ago.
        var cache = new PostgresSearchCache(db.Factory, _time);
        await cache.SetAsync("old", new SearchResult(new SearchRequest("q"), [], null, false, start), TimeSpan.FromHours(24), Ct);
        var ledger = new PostgresQuotaLedger(db.Factory, Options.Create(new YouTubeOptions()), _time);
        await ledger.RecordAsync("videos.list", 1, Ct);

        // 35 days later the tracked items are refreshed (new snapshot), the rest are not.
        _time.Advance(TimeSpan.FromDays(35));
        var later = _time.GetUtcNow();
        await channels.UpsertAsync(TestData.Channel(at: later), Ct);
        await videos.UpsertAsync([TestData.Video("trackedvid1", at: later)], null, Ct);
        await snapshots.AddVideoSnapshotsAsync([TestData.Video("trackedvid1", at: later)], Ct);

        var result = await new RetentionService(db.Factory, options, MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.VideoSnapshotsDeleted);
        Assert.Equal(1, result.ChannelSnapshotsDeleted);
        Assert.Equal(1, result.StaleVideosDeleted);
        Assert.Equal(1, result.StaleChannelsDeleted);
        Assert.Equal(1, result.SearchCacheEntriesDeleted);
        Assert.Equal(1, result.QuotaRowsDeleted);

        await using var ctx = await db.Factory.CreateDbContextAsync(Ct);
        Assert.Equal(["trackedvid1"], await ctx.Videos.Select(v => v.YouTubeVideoId).ToListAsync(Ct));
        Assert.Equal(["UCaaaaaaaaaaaaaaaaaaaaaa"], await ctx.Channels.Select(c => c.YouTubeChannelId).ToListAsync(Ct));
        Assert.Equal(later, (await ctx.VideoSnapshots.SingleAsync(Ct)).CapturedAtUtc);

        // Running again deletes nothing.
        Assert.Equal(0, (await new RetentionService(db.Factory, options, MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct)).Total);
    }

    [Fact]
    public async Task Shorter_retention_window_is_respected()
    {
        var options = Options.Create(new DataCollectionOptions { SnapshotRetentionDays = 7 });
        await new VideoStore(db.Factory, _time).UpsertAsync([TestData.Video("aaaaaaaaaaa")], TrackingSource.Manual, Ct);
        var snapshots = new SnapshotStore(db.Factory, options);
        await snapshots.AddVideoSnapshotsAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-8))], Ct);
        await snapshots.AddVideoSnapshotsAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-6))], Ct);

        var result = await new RetentionService(db.Factory, options, MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.VideoSnapshotsDeleted);
    }

    [Fact]
    public async Task Transcripts_older_than_the_cache_window_are_purged()
    {
        await using (var ctx = await db.Factory.CreateDbContextAsync(Ct))
        {
            ctx.Transcripts.Add(NewTranscript("oldvideo001", TestData.Now.AddDays(-8)));
            ctx.Transcripts.Add(NewTranscript("newvideo001", TestData.Now.AddDays(-1)));
            await ctx.SaveChangesAsync(Ct);
        }

        var result = await new RetentionService(db.Factory, Options.Create(new DataCollectionOptions()), MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.TranscriptsDeleted);
        Assert.Equal(1, result.Total);
        await using var check = await db.Factory.CreateDbContextAsync(Ct);
        Assert.Equal(["newvideo001"], await check.Transcripts.Select(t => t.VideoId).ToListAsync(Ct));
    }

    [Fact]
    public async Task Transcripts_are_never_kept_past_the_snapshot_retention_days()
    {
        await using (var ctx = await db.Factory.CreateDbContextAsync(Ct))
        {
            ctx.Transcripts.Add(NewTranscript("oldvideo001", TestData.Now.AddDays(-4)));
            await ctx.SaveChangesAsync(Ct);
        }

        var result = await new RetentionService(db.Factory, Options.Create(new DataCollectionOptions { SnapshotRetentionDays = 3 }), MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.TranscriptsDeleted);
    }

    [Fact]
    public async Task Metadata_versions_older_than_the_retention_days_are_purged()
    {
        var options = Options.Create(new DataCollectionOptions { SnapshotRetentionDays = 7 });
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-10))], TrackingSource.Manual, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-8)) with { Title = "Renamed" }], null, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-2)) with { Title = "Renamed" }], null, Ct); // confirms v2
        Assert.Equal(2, (await videos.GetVersionsAsync("aaaaaaaaaaa", Ct)).Count);

        var result = await new RetentionService(db.Factory, options, MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.MetadataVersionsDeleted);
        Assert.Equal(1, result.Total);
        Assert.Equal("Renamed", Assert.Single(await videos.GetVersionsAsync("aaaaaaaaaaa", Ct)).Title);
    }

    [Fact]
    public async Task Purging_a_stale_untracked_video_removes_its_versions()
    {
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("untracked01")], null, Ct);
        _time.Advance(TimeSpan.FromDays(31));
        await using (var ctx = await db.Factory.CreateDbContextAsync(Ct))
        {
            // Make the version young enough to survive its own purge, so only the cascade can remove it.
            await ctx.VideoMetadataVersions.ExecuteUpdateAsync(
                s => s.SetProperty(v => v.CapturedAtUtc, _time.GetUtcNow()).SetProperty(v => v.LastConfirmedAtUtc, _time.GetUtcNow()), Ct);
        }

        var result = await new RetentionService(db.Factory, Options.Create(new DataCollectionOptions()), MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance).PurgeAsync(Ct);

        Assert.Equal(1, result.StaleVideosDeleted);
        await using var check = await db.Factory.CreateDbContextAsync(Ct);
        Assert.Equal(0, await check.VideoMetadataVersions.CountAsync(Ct));
    }

    private RetentionService Retention() =>
        new(db.Factory, Options.Create(new DataCollectionOptions()), MediaOptionsFor(), _time, NullLogger<RetentionService>.Instance);

    [Fact]
    public async Task Old_but_recently_confirmed_latest_version_survives_and_later_changes_compare_against_it()
    {
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-40))], TrackingSource.Manual, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-1))], null, Ct); // unchanged: confirms it

        var result = await Retention().PurgeAsync(Ct);

        Assert.Equal(0, result.MetadataVersionsDeleted);
        var baseline = Assert.Single(await videos.GetVersionsAsync("aaaaaaaaaaa", Ct));
        Assert.Equal(TestData.Now.AddDays(-40), baseline.CapturedAtUtc);

        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now) with { Title = "Renamed" }], null, Ct);
        var versions = await videos.GetVersionsAsync("aaaaaaaaaaa", Ct);
        Assert.Equal(2, versions.Count);
        Assert.Equal(PersonalVidIQ.Application.Analytics.MetadataChange.Title,
            PersonalVidIQ.Application.Analytics.MetadataChangeDetector.Compare(versions[0], versions[1]));
    }

    [Fact]
    public async Task Superseded_version_older_than_the_cutoff_is_purged_but_the_latest_is_kept()
    {
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-50))], TrackingSource.Manual, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-35)) with { Title = "Renamed" }], null, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-1)) with { Title = "Renamed" }], null, Ct);

        var result = await Retention().PurgeAsync(Ct);

        Assert.Equal(1, result.MetadataVersionsDeleted);
        Assert.Equal("Renamed", Assert.Single(await videos.GetVersionsAsync("aaaaaaaaaaa", Ct)).Title);
    }

    [Fact]
    public async Task Superseded_version_is_kept_when_its_replacement_is_recent_so_the_change_stays_visible()
    {
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-40))], TrackingSource.Manual, Ct);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-6))], null, Ct); // confirms v1
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-5)) with { Title = "Renamed" }], null, Ct);

        var result = await Retention().PurgeAsync(Ct);

        Assert.Equal(0, result.MetadataVersionsDeleted);
        var versions = await videos.GetVersionsAsync("aaaaaaaaaaa", Ct);
        Assert.Equal(2, versions.Count);
        Assert.Equal(PersonalVidIQ.Application.Analytics.MetadataChange.Title,
            PersonalVidIQ.Application.Analytics.MetadataChangeDetector.Compare(versions[0], versions[1]));
    }

    [Fact]
    public async Task Latest_version_not_confirmed_for_40_days_is_purged()
    {
        var videos = new VideoStore(db.Factory, _time);
        await videos.UpsertAsync([TestData.Video("aaaaaaaaaaa", at: TestData.Now.AddDays(-40))], TrackingSource.Manual, Ct);

        var result = await Retention().PurgeAsync(Ct);

        Assert.Equal(1, result.MetadataVersionsDeleted);
        Assert.Empty(await videos.GetVersionsAsync("aaaaaaaaaaa", Ct));
    }

    private static Transcript NewTranscript(string videoId, DateTimeOffset fetched) => new()
    {
        VideoId = videoId,
        Language = "en",
        Kind = "manual",
        SegmentsJson = "[]",
        FetchedAtUtc = fetched,
    };
}
