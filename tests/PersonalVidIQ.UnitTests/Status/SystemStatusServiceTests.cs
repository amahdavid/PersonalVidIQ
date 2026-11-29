using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Collection;
using PersonalVidIQ.Application.DTOs;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Infrastructure.Persistence;
using PersonalVidIQ.Infrastructure.Status;
using PersonalVidIQ.Infrastructure.YouTube;

namespace PersonalVidIQ.UnitTests.Status;

public sealed class SystemStatusServiceTests
{
    private sealed class FakeProbe(DatabaseStatus status) : IDatabaseProbe
    {
        public Task<DatabaseStatus> ProbeAsync(CancellationToken cancellationToken) => Task.FromResult(status);
    }

    private sealed class FakeStorage : IStorageProbe
    {
        public Task<StorageStatus> GetStorageAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new StorageStatus([], 1, 2, 3, 4, 5, null));
    }

    private sealed class EmptyCollectionState : ICollectionStateStore
    {
        public Task<IReadOnlyList<TrackedChannelState>> GetTrackedChannelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedChannelState>>([]);
        public Task<IReadOnlyList<TrackedVideoState>> GetTrackedVideosAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TrackedVideoState>>([]);
        public Task<IReadOnlySet<string>> GetStoredVideoIdsAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
    }

    private sealed class EmptyRunLog : ICollectionRunLog
    {
        public Task<long> StartAsync(string trigger, bool forced, CancellationToken cancellationToken) => Task.FromResult(1L);
        public Task CompleteAsync(long runId, CollectionRun result, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<CollectionRun?> GetLastAsync(CancellationToken cancellationToken) => Task.FromResult<CollectionRun?>(null);
    }

    private sealed class FakeMedia(MediaToolStatus status) : IMediaToolRunner
    {
        public Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<MediaToolStatus> GetStatusAsync(CancellationToken cancellationToken) => Task.FromResult(status);
    }

    private static readonly MediaToolStatus MediaOk = new(true, "2026.11.01", true, "7.1");

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeOwnAuth(IReadOnlyList<OwnChannel> channels) : IOwnChannelAuth
    {
        public Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void InvalidateAccessToken(string channelId) => throw new NotSupportedException();
        public Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken) => Task.FromResult(channels);
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);

    private static SystemStatusService Create(
        string? apiKey,
        DatabaseStatus db,
        MediaToolStatus? media = null,
        IReadOnlyList<OwnChannel>? own = null,
        YouTubeOAuthOptions? oauth = null,
        Action<InMemoryQuotaLedger>? seedQuota = null)
    {
        var youTube = Options.Create(new YouTubeOptions { ApiKey = apiKey });
        var time = new FixedTime(Now);
        var ledger = new InMemoryQuotaLedger(youTube, time);
        seedQuota?.Invoke(ledger);
        return new(
            youTube,
            Options.Create(new DataCollectionOptions()),
            new FakeProbe(db),
            new FakeStorage(),
            ledger,
            new EmptyCollectionState(),
            new EmptyRunLog(),
            new FakeMedia(media ?? MediaOk),
            new FakeOwnAuth(own ?? []),
            Options.Create(oauth ?? new YouTubeOAuthOptions { ClientId = "id", ClientSecret = "secret" }),
            time);
    }

    [Fact]
    public async Task No_problems_when_key_set_and_database_reachable()
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null)).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.True(status.YouTubeApiKeyConfigured);
        Assert.Empty(status.Problems);
        Assert.Equal(new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero), status.CheckedAtUtc);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_api_key_is_reported(string? apiKey)
    {
        var status = await Create(apiKey, new DatabaseStatus(true, "17.11", null)).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.False(status.YouTubeApiKeyConfigured);
        Assert.Contains(status.Problems, p => p.Contains("YouTube API key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unreachable_database_is_reported_with_fix()
    {
        var status = await Create("key", new DatabaseStatus(false, null, "connection refused")).GetStatusAsync(TestContext.Current.CancellationToken);

        var problem = Assert.Single(status.Problems);
        Assert.Contains("connection refused", problem, StringComparison.Ordinal);
        Assert.Contains("brew services start postgresql@17", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_reflect_policy_defaults()
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null)).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(30, status.Settings.SnapshotRetentionDays);
        Assert.Equal(180, status.Settings.ShortsMaxDurationSeconds);
        Assert.Equal(50, status.Settings.DailySearchCallCap);
        Assert.Equal(24, status.Settings.SearchCacheHours);
    }

    [Fact]
    public async Task Status_lists_missing_media_tools_as_problem()
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null), new MediaToolStatus(false, null, true, "7.1"))
            .GetStatusAsync(TestContext.Current.CancellationToken);

        var problem = Assert.Single(status.Problems);
        Assert.Contains("yt-dlp", problem, StringComparison.Ordinal);
        Assert.Contains("Install with: brew install yt-dlp ffmpeg", problem, StringComparison.Ordinal);
        Assert.False(status.Media!.YtDlpFound);
    }

    private static OwnChannel Own(string title, SignInState state, DateTimeOffset? runsOut = null, bool isDefault = false) =>
        new("UC" + title.PadRight(22, 'x')[..22], "@" + title.ToLowerInvariant(), title, isDefault, state, runsOut);

    [Fact]
    public async Task Own_channels_are_listed_and_healthy_sign_ins_add_no_problems()
    {
        var channels = new[] { Own("Main", SignInState.Ok, Now.AddDays(5), isDefault: true) };

        var status = await Create("key", new DatabaseStatus(true, "17.11", null), own: channels).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(channels, status.OwnChannels);
        Assert.Empty(status.Problems);
    }

    [Fact]
    public async Task Own_channels_are_null_when_the_database_is_unreachable()
    {
        var status = await Create("key", new DatabaseStatus(false, null, "refused"), own: [Own("Main", SignInState.Ok)])
            .GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Null(status.OwnChannels);
    }

    [Fact]
    public async Task Expired_and_expiring_sign_ins_are_problems()
    {
        var channels = new[]
        {
            Own("Main", SignInState.Expired),
            Own("Other", SignInState.Expiring, new DateTimeOffset(2026, 11, 9, 8, 30, 0, TimeSpan.Zero)),
            Own("Fine", SignInState.Ok, Now.AddDays(3)),
        };

        var status = await Create("key", new DatabaseStatus(true, "17.11", null), own: channels).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Main: sign-in ran out — run personalvidiq auth --renew", "Other: sign-in runs out 2026-11-09 08:30 UTC"],
            status.Problems);
    }

    [Theory]
    [InlineData(null, "secret")]
    [InlineData("id", null)]
    [InlineData("", "")]
    public async Task Connected_channels_without_a_configured_client_are_a_problem(string? id, string? secret)
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null), own: [Own("Main", SignInState.Ok)], oauth: new YouTubeOAuthOptions { ClientId = id, ClientSecret = secret })
            .GetStatusAsync(TestContext.Current.CancellationToken);

        var problem = Assert.Single(status.Problems);
        Assert.Equal("Google sign-in client not configured (YouTubeOAuth:ClientId/ClientSecret)", problem);
    }

    [Fact]
    public async Task A_missing_client_with_nothing_connected_is_not_a_problem()
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null), oauth: new YouTubeOAuthOptions()).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Empty(status.Problems);
        Assert.Empty(status.OwnChannels!);
    }

    [Fact]
    public async Task Analytics_queries_today_come_from_the_ledger_and_not_the_data_units()
    {
        var status = await Create("key", new DatabaseStatus(true, "17.11", null), seedQuota: l =>
        {
            l.Record("youtubeAnalytics.reports", 0);
            l.Record("youtubeAnalytics.reports", 0);
            l.Record("channels.list", 1);
        }).GetStatusAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, status.AnalyticsQueriesToday);
        Assert.Equal(1, status.Quota.UnitsUsed);
    }
}
