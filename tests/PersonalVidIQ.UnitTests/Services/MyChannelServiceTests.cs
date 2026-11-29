using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class MyChannelServiceTests
{
    private const string ChannelId = "UCmainmainmainmainmainma";

    // 2026-11-29 12:00 UTC is 04:00 Pacific on the 29th, so "yesterday (Pacific)" is the 28th.
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAuth _auth = new();
    private readonly FakeOwnData _data = new();
    private readonly FakeAnalytics _analytics = new();
    private readonly FakeVideoStore _videos = new();
    private readonly FakeStudio _studio = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private MyChannelService Create() => new(_auth, _data, _analytics, _videos, _studio, Options.Create(new DataCollectionOptions()), _time);

    private static VideoData Video(string id, string privacy, DateTimeOffset published, int durationSeconds = 600) => new(
        id, ChannelId, "Main", $"Title {id}", "", published, TimeSpan.FromSeconds(durationSeconds), null, [], null, null, 100, 10, 1, DateTimeOffset.UtcNow, privacy);

    private void Seed(params VideoData[] videos)
    {
        foreach (var v in videos)
        {
            _data.Videos[v.Id] = v;
        }

        _data.Uploads.AddRange(videos.Select(v => new PlaylistVideo(v.Id, v.Title, v.PublishedAtUtc)));
    }

    private static readonly string[] LifetimeColumns =
        ["video", "views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained", "likes", "comments", "shares"];

    // ---------- get_my_videos ----------

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(25, 25)]
    [InlineData(100, 50)]
    public async Task Max_results_is_clamped_to_1_to_50_with_a_note(int requested, int expected)
    {
        Seed(Video("aaaaaaaaaaa", "public", new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        var report = await Create().GetMyVideosAsync(null, requested, true, Ct);

        Assert.Equal(expected, _data.UploadsRequestedMax);
        Assert.Equal(expected != requested, report.Notes.Any(n => n.Contains("1 to 50", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Excluding_private_drops_private_and_unlisted_and_says_so()
    {
        Seed(
            Video("pubpubpubpu", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)),
            Video("privprivpri", "private", new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)),
            Video("unlunlunlun", "unlisted", new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        var report = await Create().GetMyVideosAsync(null, 25, includePrivate: false, Ct);

        Assert.Equal(["pubpubpubpu"], report.Videos.Select(v => v.VideoId));
        Assert.Contains(report.Notes, n => n.Contains("private and unlisted", StringComparison.Ordinal));
        Assert.Equal("video==pubpubpubpu", Assert.Single(_analytics.Queries).Filters); // not queried either
    }

    [Fact]
    public async Task Including_private_keeps_every_video_with_its_privacy_status()
    {
        Seed(
            Video("pubpubpubpu", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)),
            Video("privprivpri", "private", new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        var report = await Create().GetMyVideosAsync(null, 25, includePrivate: true, Ct);

        Assert.Equal(["public", "private"], report.Videos.Select(v => v.PrivacyStatus));
    }

    [Fact]
    public async Task One_analytics_query_covers_all_videos_from_the_earliest_publish_date_to_yesterday_pacific()
    {
        // 03:00 UTC on 2026-11-05 is still 2026-11-04 in Pacific time.
        Seed(
            Video("aaaaaaaaaaa", "public", new DateTimeOffset(2026, 11, 20, 18, 0, 0, TimeSpan.Zero)),
            Video("bbbbbbbbbbb", "public", new DateTimeOffset(2026, 11, 5, 3, 0, 0, TimeSpan.Zero)),
            Video("ccccccccccc", "public", new DateTimeOffset(2026, 11, 12, 18, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        await Create().GetMyVideosAsync(null, 25, true, Ct);

        var (channelId, query) = Assert.Single(_analytics.Calls);
        Assert.Equal(ChannelId, channelId);
        Assert.Equal(["video"], query.Dimensions);
        Assert.Equal("video==aaaaaaaaaaa,bbbbbbbbbbb,ccccccccccc", query.Filters);
        Assert.Equal(new DateOnly(2026, 11, 4), query.Start);
        Assert.Equal(new DateOnly(2026, 11, 28), query.End);
        Assert.Equal(
            ["views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained", "likes", "comments", "shares"],
            query.Metrics);
    }

    [Fact]
    public async Task A_video_published_today_still_gives_a_valid_window()
    {
        Seed(Video("aaaaaaaaaaa", "public", _time.GetUtcNow()));
        _analytics.Enqueue(LifetimeColumns);

        var report = await Create().GetMyVideosAsync(null, 25, true, Ct);

        Assert.Equal(new DateOnly(2026, 11, 28), report.Start);
        Assert.Equal(new DateOnly(2026, 11, 28), report.End);
        Assert.Null(Assert.Single(report.Videos).Views); // nothing reported yet
    }

    [Fact]
    public async Task Metadata_is_upserted_through_the_video_store_without_tracking_it()
    {
        Seed(
            Video("pubpubpubpu", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)),
            Video("privprivpri", "private", new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        await Create().GetMyVideosAsync(null, 25, includePrivate: false, Ct);

        var (stored, trackAs) = Assert.Single(_videos.Upserts);
        Assert.Null(trackAs);
        Assert.Equal(["pubpubpubpu", "privprivpri"], stored.Select(v => v.Id)); // history is kept even for videos the report hides
    }

    [Fact]
    public async Task Rows_carry_the_analytics_numbers_format_and_duration()
    {
        Seed(
            Video("shortshorts", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), durationSeconds: 45),
            Video("longlonglon", "unlisted", new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero), durationSeconds: 900));
        _analytics.Enqueue(LifetimeColumns,
            ["longlonglon", 5000, 2500.5, 180, 41.5, 12, 300, 40, 9],
            ["shortshorts", 90000, 1500, 28, 93, 40, 4000, 100, 50]);

        var report = await Create().GetMyVideosAsync(null, 25, true, Ct);

        var s = report.Videos[0];
        Assert.Equal("shortshorts", s.VideoId);
        Assert.Equal(VideoFormat.Short, s.Format);
        Assert.Equal(45, s.DurationSeconds);
        Assert.Equal(90000, s.Views);
        Assert.Equal(1500, s.WatchMinutes);
        Assert.Equal(28, s.AvdSeconds);
        Assert.Equal(93, s.AvgPercentViewed);
        Assert.Equal(40, s.SubscribersGained);
        Assert.Equal(4000, s.Likes);
        Assert.Equal(100, s.Comments);
        Assert.Equal(50, s.Shares);
        var l = report.Videos[1];
        Assert.Equal(VideoFormat.LongForm, l.Format);
        Assert.Equal("unlisted", l.PrivacyStatus);
        Assert.Equal(5000, l.Views);
        Assert.Equal("YouTube Analytics (your channel)", report.Source);
        Assert.Equal(ChannelId, report.ChannelId);
    }

    [Fact]
    public async Task Studio_ctr_is_null_when_nothing_was_imported_and_filled_when_it_was()
    {
        Seed(
            Video("aaaaaaaaaaa", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)),
            Video("bbbbbbbbbbb", "public", new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);
        _studio.Latest["bbbbbbbbbbb"] = new StudioCtr(12000, 4.5, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 28));

        var report = await Create().GetMyVideosAsync(null, 25, true, Ct);

        Assert.Null(report.Videos[0].StudioCtr);
        Assert.Equal(new StudioCtr(12000, 4.5, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 28)), report.Videos[1].StudioCtr);
        Assert.Equal(ChannelId, _studio.LastChannelId);
        Assert.Equal(["aaaaaaaaaaa", "bbbbbbbbbbb"], _studio.LastVideoIds!.Order());
    }

    [Fact]
    public async Task The_channel_option_is_passed_to_the_resolver()
    {
        Seed(Video("aaaaaaaaaaa", "public", new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns);

        await Create().GetMyVideosAsync("@other", 25, true, Ct);

        Assert.Equal("@other", _auth.LastRequested);
    }

    // ---------- get_my_channel_analytics ----------

    private static readonly string[] DailyColumns = ["day", "views", "estimatedMinutesWatched", "averageViewDuration", "subscribersGained", "subscribersLost"];
    private static readonly string[] TotalsColumns = ["views", "estimatedMinutesWatched", "subscribersGained", "subscribersLost"];

    private void SeedChannelQueries(int previousViews = 500)
    {
        _analytics.Enqueue(DailyColumns,
            ["2026-11-01", 100, 50, 30, 2, 1],
            ["2026-11-02", 300, 150, 30, 4, 0]);
        _analytics.Enqueue(TotalsColumns, [previousViews, previousViews / 4, 1, 1]);
        _analytics.Enqueue(["video", "views", "estimatedMinutesWatched", "averageViewDuration"],
            ["topvideo001", 250, 120, 29],
            ["topvideo002", 150, 80, 31]);
        _analytics.Enqueue(["insightTrafficSourceType", "views", "estimatedMinutesWatched"],
            ["YT_SEARCH", 300, 160],
            ["BROWSE", 100, 40]);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(28, 28)]
    [InlineData(400, 365)]
    public async Task Period_days_is_clamped_to_1_to_365_with_a_note(int requested, int expected)
    {
        SeedChannelQueries();

        var report = await Create().GetChannelAnalyticsAsync(null, requested, Ct);

        Assert.Equal(expected, report.PeriodDays);
        Assert.Equal(new DateOnly(2026, 11, 28), report.End);
        Assert.Equal(report.End.AddDays(-(expected - 1)), report.Start);
        Assert.Equal(report.Start.AddDays(-1), report.PreviousEnd);
        Assert.Equal(report.PreviousEnd.AddDays(-(expected - 1)), report.PreviousStart);
        Assert.Equal(expected != requested, report.Notes.Any(n => n.Contains("1 to 365", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Channel_report_runs_four_queries_with_the_expected_shapes()
    {
        SeedChannelQueries();

        await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.Equal(4, _analytics.Calls.Count);
        Assert.All(_analytics.Calls, c => Assert.Equal(ChannelId, c.ChannelId));

        var daily = _analytics.Calls[0].Query;
        Assert.Equal(["day"], daily.Dimensions);
        Assert.Equal(new DateOnly(2026, 11, 1), daily.Start);
        Assert.Equal(new DateOnly(2026, 11, 28), daily.End);
        Assert.Equal("day", daily.Sort);
        Assert.Equal(["views", "estimatedMinutesWatched", "averageViewDuration", "subscribersGained", "subscribersLost"], daily.Metrics);

        var previous = _analytics.Calls[1].Query;
        Assert.Null(previous.Dimensions);
        Assert.Equal(["views", "estimatedMinutesWatched", "subscribersGained", "subscribersLost"], previous.Metrics);
        Assert.Equal(new DateOnly(2026, 10, 4), previous.Start);
        Assert.Equal(new DateOnly(2026, 10, 31), previous.End);

        var top = _analytics.Calls[2].Query;
        Assert.Equal(["video"], top.Dimensions);
        Assert.Equal("-views", top.Sort);
        Assert.Equal(10, top.MaxResults);
        Assert.Equal(new DateOnly(2026, 11, 1), top.Start);

        var traffic = _analytics.Calls[3].Query;
        Assert.Equal(["insightTrafficSourceType"], traffic.Dimensions);
        Assert.Equal("-views", traffic.Sort);
    }

    [Fact]
    public async Task Channel_report_has_daily_rows_totals_changes_top_videos_and_traffic()
    {
        SeedChannelQueries(previousViews: 200);

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.Equal(2, report.Daily.Count);
        Assert.Equal(new ChannelDay(new DateOnly(2026, 11, 1), 100, 50, 30, 2, 1), report.Daily[0]);

        Assert.Equal(400, report.Totals.Views);
        Assert.Equal(200, report.Totals.WatchMinutes);
        Assert.Equal(30, report.Totals.AvdSeconds.Value); // 200 min * 60 / 400 views
        Assert.Equal(Confidence.High, report.Totals.AvdSeconds.Confidence);
        Assert.Equal("estimatedMinutesWatched x 60 / views", report.Totals.AvdSeconds.Formula);
        Assert.Equal("2026-11-01 to 2026-11-28 (Pacific days)", report.Totals.AvdSeconds.Window);
        Assert.Equal(400, report.Totals.AvdSeconds.SampleSize);
        Assert.Equal(6, report.Totals.SubscribersGained);
        Assert.Equal(1, report.Totals.SubscribersLost);
        Assert.Equal(5, report.Totals.NetSubscribers.Value);
        Assert.Equal(Confidence.High, report.Totals.NetSubscribers.Confidence);

        Assert.Equal(200, report.PreviousTotals.Views);
        Assert.Equal(15, report.PreviousTotals.AvdSeconds.Value); // 50 min * 60 / 200 views

        var views = Assert.Single(report.Changes, c => c.Metric == "views");
        Assert.Equal(400, views.Current);
        Assert.Equal(200, views.Previous);
        Assert.Equal(100, views.ChangePercent.Value); // (400 - 200) / 200
        Assert.Equal(Confidence.High, views.ChangePercent.Confidence);
        Assert.Equal("(current - previous) / previous x 100", views.ChangePercent.Formula);
        var avd = Assert.Single(report.Changes, c => c.Metric == "averageViewDuration");
        Assert.Equal(100, avd.ChangePercent.Value); // 15 to 30 seconds

        Assert.Equal(["topvideo001", "topvideo002"], report.TopVideos.Select(v => v.VideoId));
        Assert.Equal(250, report.TopVideos[0].Views);

        Assert.Equal(["YT_SEARCH", "BROWSE"], report.TrafficSources.Select(t => t.SourceType));
        Assert.Equal(75, report.TrafficSources[0].SharePercent.Value);
        Assert.Equal("source views / period views x 100", report.TrafficSources[0].SharePercent.Formula); // 300 of 400 views
        Assert.Equal("YouTube Analytics (your channel)", report.Source);
    }

    [Fact]
    public async Task Top_video_titles_come_from_the_store_with_no_data_call()
    {
        SeedChannelQueries();
        _videos.Titles["topvideo001"] = "Stored one";
        _videos.Titles["topvideo002"] = "Stored two";

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.Equal(["Stored one", "Stored two"], report.TopVideos.Select(v => v.Title));
        Assert.Equal(0, _data.GetVideosCalls);
        Assert.Empty(_videos.Upserts);
    }

    [Fact]
    public async Task Missing_top_video_titles_are_fetched_in_one_call_and_upserted_without_tracking()
    {
        SeedChannelQueries();
        _videos.Titles["topvideo001"] = "Stored one";
        _data.Videos["topvideo002"] = Video("topvideo002", "private", new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero));

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.Equal(["Stored one", "Title topvideo002"], report.TopVideos.Select(v => v.Title));
        Assert.Equal(1, _data.GetVideosCalls);
        Assert.Equal(["topvideo002"], _data.LastVideoIds);
        var (stored, trackAs) = Assert.Single(_videos.Upserts);
        Assert.Null(trackAs);
        Assert.Equal(["topvideo002"], stored.Select(v => v.Id));
    }

    [Fact]
    public async Task A_top_video_that_cannot_be_looked_up_has_a_null_title()
    {
        SeedChannelQueries();

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.All(report.TopVideos, v => Assert.Null(v.Title));
        Assert.Equal(1, _data.GetVideosCalls);
    }

    [Fact]
    public async Task Share_is_unavailable_when_the_period_has_no_views()
    {
        _analytics.Enqueue(DailyColumns);
        _analytics.Enqueue(TotalsColumns);
        _analytics.Enqueue(["video", "views", "estimatedMinutesWatched", "averageViewDuration"]);
        _analytics.Enqueue(["insightTrafficSourceType", "views", "estimatedMinutesWatched"], ["YT_SEARCH", 5, 2]);

        var report = await Create().GetChannelAnalyticsAsync(null, 7, Ct);

        Assert.Equal(Confidence.Unavailable, Assert.Single(report.TrafficSources).SharePercent.Confidence);
    }

    [Fact]
    public async Task A_note_says_when_daily_rows_are_fewer_than_the_period()
    {
        SeedChannelQueries();

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        Assert.Contains(report.Notes, n => n.Contains("Only 2 of 28 days", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Change_percent_is_null_when_the_previous_period_was_zero()
    {
        SeedChannelQueries(previousViews: 0);

        var report = await Create().GetChannelAnalyticsAsync(null, 28, Ct);

        var views = Assert.Single(report.Changes, c => c.Metric == "views");
        Assert.Equal(0, views.Previous);
        Assert.Null(views.ChangePercent.Value);
        Assert.Equal(Confidence.Unavailable, views.ChangePercent.Confidence);
        Assert.Contains("zero", Assert.Single(views.ChangePercent.Notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_empty_period_gives_zero_totals_without_dividing_by_zero()
    {
        _analytics.Enqueue(DailyColumns);
        _analytics.Enqueue(TotalsColumns);
        _analytics.Enqueue(["video", "views", "estimatedMinutesWatched", "averageViewDuration"]);
        _analytics.Enqueue(["insightTrafficSourceType", "views", "estimatedMinutesWatched"]);

        var report = await Create().GetChannelAnalyticsAsync(null, 7, Ct);

        Assert.Empty(report.Daily);
        Assert.Equal(0, report.Totals.Views);
        Assert.Null(report.Totals.AvdSeconds.Value);
        Assert.Equal(Confidence.Unavailable, report.Totals.AvdSeconds.Confidence);
        Assert.Null(report.PreviousTotals.AvdSeconds.Value);
        Assert.All(report.Changes, c => Assert.Null(c.ChangePercent.Value));
        Assert.Contains(report.Notes, n => n.Contains("Only 0 of 7 days", StringComparison.Ordinal));
    }

    // ---------- fakes ----------

    // ---------- analyze_my_video ----------

    private const string VideoId = "vvvvvvvvvvv";
    private static readonly string[] VideoDailyColumns = ["day", "views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained"];

    /// <summary>Queues the five analysis responses in order: daily, retention, traffic, search terms, subscribed status.</summary>
    private void EnqueueAnalysis(params object[][] dailyRows)
    {
        _analytics.Enqueue(VideoDailyColumns, dailyRows);
        _analytics.Enqueue(["elapsedVideoTimeRatio", "audienceWatchRatio", "relativeRetentionPerformance"],
            Enumerable.Range(1, 100).Select(i => new object[] { i / 100.0, 1.0 - (i - 1) / 100.0, 0.5 }).ToArray());
        _analytics.Enqueue(["insightTrafficSourceType", "views", "averageViewDuration"],
            ["RELATED_VIDEO", 60, 100], ["YT_SEARCH", 30, 120], ["EXT_URL", 10, 50]);
        _analytics.Enqueue(["insightTrafficSourceDetail", "views"], ["reaction video", 20], ["trailer breakdown", 10]);
        _analytics.Enqueue(["subscribedStatus", "views", "averageViewDuration", "averageViewPercentage"],
            ["SUBSCRIBED", 40, 200, 50], ["UNSUBSCRIBED", 60, 90, 25]);
    }

    private static object[] Day(string date, double views, double minutes) => [date, views, minutes, views > 0 ? minutes * 60 / views : 0, 40, 1];

    [Fact]
    public async Task Analysis_runs_the_daily_retention_traffic_search_and_audience_queries_for_the_video()
    {
        Seed(Video(VideoId, "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)));
        EnqueueAnalysis(Day("2026-11-01", 100, 50));

        var report = await Create().AnalyzeVideoAsync(VideoId, null, Ct);

        var q = _analytics.Queries.ToList();
        Assert.Equal(5, q.Count);
        Assert.Equal(["day"], q[0].Dimensions);
        Assert.Equal($"video=={VideoId}", q[0].Filters);
        Assert.Equal(new DateOnly(2026, 11, 1), q[0].Start);
        Assert.Equal(new DateOnly(2026, 11, 28), q[0].End);
        Assert.Equal(["elapsedVideoTimeRatio"], q[1].Dimensions);
        Assert.Equal(["audienceWatchRatio", "relativeRetentionPerformance"], q[1].Metrics);
        Assert.Equal(["insightTrafficSourceType"], q[2].Dimensions);
        Assert.Equal(["insightTrafficSourceDetail"], q[3].Dimensions);
        Assert.Equal($"video=={VideoId};insightTrafficSourceType==YT_SEARCH", q[3].Filters);
        Assert.Equal("-views", q[3].Sort);
        Assert.Equal(25, q[3].MaxResults);
        Assert.Equal(["subscribedStatus"], q[4].Dimensions);

        Assert.NotNull(report.Retention.Summary);
        Assert.Equal(60, report.Traffic.PackagingShare.Value);
        Assert.Equal(["reaction video", "trailer breakdown"], report.Traffic.TopSearchTerms.Select(t => t.Term));
        Assert.Equal(["SUBSCRIBED", "UNSUBSCRIBED"], report.Audience.Select(a => a.Status));
        Assert.Single(_videos.Upserts); // metadata recorded without tracking
    }

    [Fact]
    public async Task Window_totals_are_marked_partial_when_the_video_is_younger()
    {
        Seed(Video(VideoId, "public", new DateTimeOffset(2026, 11, 25, 18, 0, 0, TimeSpan.Zero)));
        EnqueueAnalysis(Day("2026-11-25", 10, 5), Day("2026-11-26", 20, 10), Day("2026-11-27", 30, 15), Day("2026-11-28", 40, 20));

        var report = await Create().AnalyzeVideoAsync(VideoId, null, Ct);

        Assert.Equal(30, report.Views.First48Hours.Views);
        Assert.False(report.Views.First48Hours.Partial);
        Assert.Equal(100, report.Views.First7Days.Views);
        Assert.True(report.Views.First7Days.Partial);
        Assert.True(report.Views.First28Days.Partial);
        Assert.Equal(100, report.Views.LifetimeViews);
        Assert.Equal(30, report.Watch.AvdSeconds.Value!.Value, 6); // 50 minutes x 60 / 100 views
    }

    [Fact]
    public async Task Title_change_gets_views_and_avd_for_the_week_before_and_after_from_the_same_daily_query()
    {
        Seed(Video(VideoId, "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)));
        _videos.Versions[VideoId] =
        [
            Version("Old title", new DateTimeOffset(2026, 11, 10, 20, 0, 0, TimeSpan.Zero)),
            Version("New title", new DateTimeOffset(2026, 11, 15, 20, 0, 0, TimeSpan.Zero)),
        ];
        var days = Enumerable.Range(8, 14).Select(d => Day($"2026-11-{d:00}", d < 15 ? 10 : 20, d < 15 ? 5 : 20)).ToArray();
        EnqueueAnalysis(days);

        var report = await Create().AnalyzeVideoAsync(VideoId, null, Ct);

        var change = Assert.Single(report.PackagingChanges);
        Assert.Equal("Old title", change.OldTitle);
        Assert.Equal("New title", change.NewTitle);
        Assert.Contains("title", change.Changed);
        Assert.Equal(new DateOnly(2026, 11, 8), change.Before.Start);
        Assert.Equal(new DateOnly(2026, 11, 14), change.Before.End);
        Assert.Equal(70, change.Before.Views);
        Assert.Equal(30, change.Before.AvdSeconds.Value!.Value, 6);
        Assert.Equal(new DateOnly(2026, 11, 15), change.After.Start);
        Assert.Equal(140, change.After.Views);
        Assert.Equal(60, change.After.AvdSeconds.Value!.Value, 6);
        Assert.Single(_analytics.Queries, q => q.Dimensions is ["day"]);
    }

    [Fact]
    public async Task Retention_that_youtube_rejects_is_unavailable_and_the_rest_still_returns()
    {
        Seed(Video(VideoId, "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(VideoDailyColumns, Day("2026-11-01", 100, 50));
        _analytics.EnqueueError(new YouTubeApiException(YouTubeErrorKind.InvalidInput, "YouTube Analytics doesn't support this query: no data"));
        _analytics.Enqueue(["insightTrafficSourceType", "views", "averageViewDuration"]);
        _analytics.Enqueue(["insightTrafficSourceDetail", "views"]);
        _analytics.Enqueue(["subscribedStatus", "views", "averageViewDuration", "averageViewPercentage"]);

        var report = await Create().AnalyzeVideoAsync(VideoId, null, Ct);

        Assert.Null(report.Retention.Summary);
        Assert.NotNull(report.Retention.UnavailableReason);
    }

    [Fact]
    public async Task A_video_from_another_connected_channel_names_that_channel()
    {
        const string other = "UCotherotherotherotherot";
        _auth.Connected.Add(new OwnChannel(other, "@other", "Other", false, SignInState.Ok, null));
        _data.Videos[VideoId] = Video(VideoId, "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)) with { ChannelId = other };

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().AnalyzeVideoAsync(VideoId, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("@other", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_analytics.Calls);
    }

    [Fact]
    public async Task A_video_on_no_connected_channel_is_invalid_input()
    {
        _data.Videos[VideoId] = Video(VideoId, "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)) with { ChannelId = "UCstrangerstrangerstrang" };

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().AnalyzeVideoAsync(VideoId, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_analytics.Calls);
    }

    private static PersonalVidIQ.Domain.Entities.VideoMetadataVersion Version(string title, DateTimeOffset at) => new()
    {
        Title = title, DescriptionHash = "d", TagsHash = "t", CapturedAtUtc = at, LastConfirmedAtUtc = at,
    };

    // ---------- compare_my_videos ----------

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, null)]
    [InlineData(false, 0)]
    [InlineData(false, 11)]
    public async Task Compare_needs_exactly_one_of_videos_or_latest_1_to_10(bool withVideos, int? latest)
    {
        IReadOnlyList<string>? ids = withVideos ? [VideoId] : null;

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().CompareVideosAsync(ids, latest, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_analytics.Calls);
    }

    [Fact]
    public async Task Compare_queries_each_videos_first_7_days_from_its_pacific_publish_date_and_marks_young_ones_partial()
    {
        Seed(
            Video("oldoldoldol", "public", new DateTimeOffset(2026, 11, 1, 18, 0, 0, TimeSpan.Zero)),
            Video("newnewnewne", "public", new DateTimeOffset(2026, 11, 25, 18, 0, 0, TimeSpan.Zero)));
        _analytics.Enqueue(LifetimeColumns, ["oldoldoldol", 900, 450, 30, 40, 3, 1, 1, 1], ["newnewnewne", 100, 50, 30, 40, 1, 1, 1, 1]);
        foreach (var _ in new[] { 1, 2 })
        {
            _analytics.Enqueue(["views"], [77]);
            _analytics.Enqueue(["elapsedVideoTimeRatio", "audienceWatchRatio", "relativeRetentionPerformance"],
                Enumerable.Range(1, 100).Select(i => new object[] { i / 100.0, 1.0 - (i - 1) / 100.0, 0.5 }).ToArray());
            _analytics.Enqueue(["insightTrafficSourceType", "views", "averageViewDuration"], ["RELATED_VIDEO", 70, 30], ["YT_SEARCH", 30, 30]);
        }

        var report = await Create().CompareVideosAsync(["oldoldoldol", "newnewnewne"], null, null, Ct);

        var firstWeek = _analytics.Queries.Where(q => q.Dimensions is null).ToList();
        Assert.Equal((new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 7)), (firstWeek[0].Start, firstWeek[0].End));
        Assert.Equal((new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 28)), (firstWeek[1].Start, firstWeek[1].End));
        Assert.False(report.Videos[0].Partial);
        Assert.True(report.Videos[1].Partial);
        Assert.Equal(900, report.Videos[0].LifetimeViews);
        Assert.Equal(70, report.Videos[0].PackagingShare.Value);
        Assert.Contains(report.Rankings, r => r.Measure == "hook");
    }

    [Fact]
    public async Task A_first_week_that_ends_within_youtubes_reporting_lag_counts_as_partial()
    {
        // Published 11-21 (Pacific): the first week ends 11-27, but YouTube's last ~2 days (11-27, 11-28) aren't complete yet.
        Seed(Video(VideoId, "public", new DateTimeOffset(2026, 11, 21, 18, 0, 0, TimeSpan.Zero)));
        EnqueueAnalysis(Day("2026-11-21", 10, 5));

        var report = await Create().AnalyzeVideoAsync(VideoId, null, Ct);

        Assert.True(report.Views.First7Days.Partial);
        Assert.False(report.Views.First48Hours.Partial);
    }

    private sealed class FakeAuth : IOwnChannelAuth
    {
        public string? LastRequested { get; private set; }

        public Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken)
        {
            LastRequested = channel;
            return Task.FromResult(new OwnChannel(ChannelId, "@main", "Main", true, SignInState.Ok, null));
        }

        public Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void InvalidateAccessToken(string channelId) => throw new NotSupportedException();
        public List<OwnChannel> Connected { get; } = [new OwnChannel(ChannelId, "@main", "Main", true, SignInState.Ok, null)];

        public Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<OwnChannel>>(Connected);
    }

    private sealed class FakeOwnData : IOwnChannelDataClient
    {
        public List<PlaylistVideo> Uploads { get; } = [];
        public Dictionary<string, VideoData> Videos { get; } = new();
        public int? UploadsRequestedMax { get; private set; }

        public Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken)
        {
            UploadsRequestedMax = max;
            return Task.FromResult<IReadOnlyList<PlaylistVideo>>(Uploads.Take(max).ToList());
        }

        public int GetVideosCalls { get; private set; }
        public IReadOnlyCollection<string>? LastVideoIds { get; private set; }

        public Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
        {
            GetVideosCalls++;
            LastVideoIds = ids;
            return Task.FromResult(new VideoBatch(ids.Where(Videos.ContainsKey).Select(id => Videos[id]).ToList(), ids.Where(id => !Videos.ContainsKey(id)).ToList()));
        }
    }

    private sealed class FakeAnalytics : IYouTubeAnalyticsClient
    {
        private readonly Queue<object> _responses = new();

        public void EnqueueError(Exception error) => _responses.Enqueue(error);

        public List<(string ChannelId, AnalyticsQuery Query)> Calls { get; } = [];

        public IEnumerable<AnalyticsQuery> Queries => Calls.Select(c => c.Query);

        public void Enqueue(IReadOnlyList<string> columns, params object[][] rows) =>
            _responses.Enqueue(new AnalyticsTable(
                columns,
                rows.Select(r => (IReadOnlyList<JsonElement>)r.Select(cell => JsonSerializer.SerializeToElement(cell)).ToList()).ToList()));

        public Task<AnalyticsTable> QueryAsync(string channelId, AnalyticsQuery query, CancellationToken cancellationToken)
        {
            Calls.Add((channelId, query));
            return _responses.Dequeue() switch
            {
                Exception error => Task.FromException<AnalyticsTable>(error),
                var table => Task.FromResult((AnalyticsTable)table),
            };
        }
    }

    private sealed class FakeStudio : IStudioImportStore
    {
        public Dictionary<string, StudioCtr> Latest { get; } = new();
        public string? LastChannelId { get; private set; }
        public IReadOnlyCollection<string>? LastVideoIds { get; private set; }

        public Task<IReadOnlyDictionary<string, StudioCtr>> LatestForAsync(string channelId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
        {
            LastChannelId = channelId;
            LastVideoIds = videoIds;
            return Task.FromResult<IReadOnlyDictionary<string, StudioCtr>>(Latest.Where(p => videoIds.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
        }

        public Task<int> UpsertAsync(IReadOnlyCollection<PersonalVidIQ.Domain.Entities.StudioImport> rows, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> ClearAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
