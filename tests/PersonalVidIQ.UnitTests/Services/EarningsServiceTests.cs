using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class EarningsServiceTests
{
    private const string VideoId = "aaaaaaaaaaa";
    private const string ChannelId = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 0, 0, 0, TimeSpan.Zero);

    private readonly FakeYouTube _youtube = new();
    private readonly FakeSnapshots _snapshots = new();
    private readonly FakeVideoStore _videos = new();
    private readonly FakeTimeProvider _time = new(Now);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private EarningsService Create()
    {
        var loader = new ChannelVideoLoader(_youtube, _snapshots, Options.Create(new DataCollectionOptions()), _time);
        return new EarningsService(_youtube, loader, _videos, _snapshots, Options.Create(new EarningsOptions()), Options.Create(new DataCollectionOptions()), _time);
    }

    private static VideoData Video(string id, int seconds, long? views, double ageDays = 10) => new(
        id, ChannelId, "Chan", "Title " + id, "", Now.AddDays(-ageDays), TimeSpan.FromSeconds(seconds), null, [], null, null,
        views, null, null, Now);

    private static ChannelData Channel() => new(ChannelId, "Chan", "", "@chan", null, null, null, "UUplaylist", 100, false, 1_000_000, 50, Now);

    private async Task<YouTubeApiException> InvalidAsync(EarningsQuery q)
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().EstimateAsync(q, Ct));
        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        return ex;
    }

    [Fact]
    public async Task Exactly_one_of_video_views_channel_is_required()
    {
        await InvalidAsync(new EarningsQuery(null, null, null, null, null, null));
        await InvalidAsync(new EarningsQuery(VideoId, 1000, null, null, null, null));
        await InvalidAsync(new EarningsQuery(null, 1000, ChannelId, null, null, null));
    }

    [Theory]
    [InlineData(1.0, null)]
    [InlineData(null, 5.0)]
    [InlineData(-1.0, 5.0)]
    [InlineData(5.0, 1.0)]
    public async Task Given_rpm_must_be_a_valid_pair(double? low, double? high) =>
        await InvalidAsync(new EarningsQuery(null, 1000, null, low, high, null));

    [Fact]
    public async Task Views_default_to_long_form_with_a_note()
    {
        var report = await Create().EstimateAsync(new EarningsQuery(null, 1_000_000, null, null, null, null), Ct);

        Assert.Equal(1000, report.LifetimeLow!.Value);
        Assert.Equal(5000, report.LifetimeHigh!.Value);
        Assert.Equal("config", report.Rpm!.Origin);
        Assert.Contains(report.Notes, n => n.Contains("long-form", StringComparison.OrdinalIgnoreCase) && n.Contains("format", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("USD", report.Currency);
    }

    [Fact]
    public async Task Views_with_shorts_format_use_the_shorts_rpm()
    {
        var report = await Create().EstimateAsync(new EarningsQuery(null, 1_000_000, null, null, null, VideoFormat.Short), Ct);

        Assert.Equal(20, report.LifetimeLow!.Value);
        Assert.Equal(100, report.LifetimeHigh!.Value);
    }

    [Fact]
    public async Task Given_rpm_overrides_config()
    {
        var report = await Create().EstimateAsync(new EarningsQuery(null, 1_000_000, null, 2, 3, null), Ct);

        Assert.Equal("given", report.Rpm!.Origin);
        Assert.Equal(2000, report.LifetimeLow!.Value);
        Assert.Equal(3000, report.LifetimeHigh!.Value);
    }

    [Fact]
    public async Task A_short_video_uses_the_shorts_rpm_and_a_monthly_figure()
    {
        _youtube.Videos[VideoId] = Video(VideoId, 45, 1_000_000, ageDays: 10);

        var report = await Create().EstimateAsync(new EarningsQuery(VideoId, null, null, null, null, null), Ct);

        Assert.Equal(VideoFormat.Short, report.Format);
        Assert.Equal(20, report.LifetimeLow!.Value);
        Assert.Equal(100, report.LifetimeHigh!.Value);
        // 100,000 views/day x 30 = 3,000,000 views
        Assert.Equal(60, report.MonthlyLow!.Value);
        Assert.Equal(300, report.MonthlyHigh!.Value);
        Assert.Equal(1_000_000, report.Views);
    }

    [Fact]
    public async Task A_long_video_uses_the_long_form_rpm()
    {
        _youtube.Videos[VideoId] = Video(VideoId, 900, 100_000);

        var report = await Create().EstimateAsync(new EarningsQuery(VideoId, null, null, null, null, null), Ct);

        Assert.Equal(VideoFormat.LongForm, report.Format);
        Assert.Equal(100, report.LifetimeLow!.Value);
        Assert.Equal(500, report.LifetimeHigh!.Value);
    }

    [Fact]
    public async Task Unknown_video_is_not_found()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() =>
            Create().EstimateAsync(new EarningsQuery(VideoId, null, null, null, null, null), Ct));
        Assert.Equal(YouTubeErrorKind.NotFound, ex.Kind);
    }

    [Fact]
    public async Task Hidden_views_make_the_video_estimate_unavailable()
    {
        _youtube.Videos[VideoId] = Video(VideoId, 900, null);

        var report = await Create().EstimateAsync(new EarningsQuery(VideoId, null, null, null, null, null), Ct);

        Assert.Null(report.LifetimeLow!.Value);
        Assert.Null(report.MonthlyLow!.Value);
    }

    private void ChannelWithSnapshots(params (double Day, long Views)[] points)
    {
        _youtube.Channels[ChannelId] = Channel();
        foreach (var (day, views) in points)
        {
            _snapshots.ChannelHistory.Add(new ChannelSnapshot { ViewCount = views, CapturedAtUtc = Now.AddDays(day) });
        }
    }

    [Fact]
    public async Task Channel_with_fewer_than_two_snapshots_a_day_apart_is_unavailable_with_a_reason()
    {
        ChannelWithSnapshots((-0.5, 1_000), (0, 2_000));

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct);

        Assert.Null(report.MonthlyLow!.Value);
        Assert.Null(report.MonthlyHigh!.Value);
        Assert.Contains(report.MonthlyLow.Notes, n => n.Contains("24", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Channel_with_no_snapshots_is_unavailable()
    {
        ChannelWithSnapshots();

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct);

        Assert.Null(report.MonthlyLow!.Value);
    }

    private void StoredVideos(int shorts, long shortViews, int longs, long longViews)
    {
        var list = new List<Video>();
        void Add(string prefix, int i, int seconds, long views)
        {
            var id = $"{prefix}{i:D10}";
            list.Add(new Video { YouTubeVideoId = id, Title = id, DurationSeconds = seconds });
            _snapshots.VideoHistory[id] = [new Observation(Now.AddDays(-2), 1), new Observation(Now.AddDays(-1), views)];
        }

        for (var i = 0; i < shorts; i++) { Add("s", i, 30, shortViews); }
        for (var i = 0; i < longs; i++) { Add("l", i, 600, longViews); }
        _videos.ByChannel[ChannelId] = list;
    }

    [Fact]
    public async Task Channel_mix_is_view_weighted_from_stored_videos()
    {
        // 30-day-ish growth: 1,000,000 views over 10 days = 100,000/day -> 3,000,000/month
        ChannelWithSnapshots((-10, 1_000_000), (0, 2_000_000));
        StoredVideos(40, 100, 10, 3_600); // shorts 4,000 vs long 36,000 -> 10%

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct);

        Assert.Equal(0.1, report.ShortsViewShare!.Value, 6);
        Assert.Equal(0.902, report.Rpm!.Low, 6);
        Assert.Equal(4.51, report.Rpm.High, 6);
        Assert.Equal(2706, report.MonthlyLow!.Value);   // 3,000 x 0.902
        Assert.Equal(13530, report.MonthlyHigh!.Value); // 3,000 x 4.51
        Assert.Equal(100_000, report.ViewsRate!.Value);
        Assert.Empty(_youtube.CommentCalls);
        Assert.Equal(1, _youtube.Calls); // only the channel lookup; no live fetch
    }

    [Fact]
    public async Task Channel_with_few_stored_videos_uses_a_live_latest_50_fetch()
    {
        ChannelWithSnapshots((-10, 1_000_000), (0, 2_000_000));
        StoredVideos(1, 100, 1, 100); // only 2 stored
        _youtube.Channels[ChannelId] = Channel();
        _youtube.Playlists["UUplaylist"] = ["bbbbbbbbbb1", "bbbbbbbbbb2"];
        _youtube.Videos["bbbbbbbbbb1"] = Video("bbbbbbbbbb1", 30, 900);
        _youtube.Videos["bbbbbbbbbb2"] = Video("bbbbbbbbbb2", 600, 100);

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct);

        Assert.Equal(0.9, report.ShortsViewShare!.Value, 6);
        Assert.Contains(report.Notes, n => n.Contains("latest 50 uploads", StringComparison.Ordinal) && n.Contains("current views", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Channel_with_given_rpm_skips_the_mix_and_says_so()
    {
        ChannelWithSnapshots((-10, 1_000_000), (0, 2_000_000));

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, 1, 2, null), Ct);

        Assert.Null(report.ShortsViewShare);
        Assert.Equal("given", report.Rpm!.Origin);
        Assert.Equal(3000, report.MonthlyLow!.Value);
        Assert.Equal(6000, report.MonthlyHigh!.Value);
        Assert.Contains(report.Notes, n => n.Contains("not blended", StringComparison.OrdinalIgnoreCase));
    }

    private static void AssertFourThemes(EarningsReport report)
    {
        string[] themes = ["not all views are monetised", "partner programme", "audience country and niche", "not youtube revenue data"];
        foreach (var theme in themes)
        {
            Assert.Contains(report.Notes, n => n.Contains(theme, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task Every_report_carries_the_four_required_caveats()
    {
        _youtube.Videos[VideoId] = Video(VideoId, 900, 100_000);
        AssertFourThemes(await Create().EstimateAsync(new EarningsQuery(VideoId, null, null, null, null, null), Ct));
        AssertFourThemes(await Create().EstimateAsync(new EarningsQuery(null, 1000, null, null, null, null), Ct));

        ChannelWithSnapshots((-0.5, 1_000), (0, 2_000)); // unavailable channel
        AssertFourThemes(await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct));

        _snapshots.ChannelHistory.Clear();
        ChannelWithSnapshots((-10, 1_000_000), (0, 2_000_000));
        StoredVideos(5, 100, 5, 900);
        AssertFourThemes(await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct));
    }

    [Fact]
    public async Task Unknown_format_videos_left_out_of_the_share_are_stated()
    {
        ChannelWithSnapshots((-10, 1_000_000), (0, 2_000_000));
        StoredVideos(5, 100, 5, 900);
        _videos.ByChannel[ChannelId].Add(new Video { YouTubeVideoId = "u0000000000", Title = "live", DurationSeconds = 0 });
        _snapshots.VideoHistory["u0000000000"] = [new Observation(Now.AddDays(-1), 5000)];

        var report = await Create().EstimateAsync(new EarningsQuery(null, null, ChannelId, null, null, null), Ct);

        Assert.Equal(0.1, report.ShortsViewShare!.Value, 6);
        Assert.Contains(report.Notes, n => n.Contains("1 live/premiere video(s) without a known format were left out", StringComparison.Ordinal));
    }
}
