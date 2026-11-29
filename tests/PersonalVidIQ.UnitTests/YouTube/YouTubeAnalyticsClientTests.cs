using System.Net;
using System.Web;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Infrastructure.YouTube;
using PersonalVidIQ.UnitTests.OAuth;

namespace PersonalVidIQ.UnitTests.YouTube;

public sealed class YouTubeAnalyticsClientTests
{
    private const string ChannelId = "UCmainmainmainmainmainma";

    private readonly FakeHttpHandler _http = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly YouTubeOptions _options = new() { MaxRetries = 2 };
    private readonly FakeOwnChannelAuth _auth = new();
    private readonly CapturingLogger<YouTubeAnalyticsClient> _logger = new();
    private InMemoryQuotaLedger? _ledger;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryQuotaLedger Ledger => _ledger ??= new InMemoryQuotaLedger(Options.Create(_options), _time);

    private YouTubeAnalyticsClient CreateClient(IOwnChannelAuth? auth = null) => new(
        new HttpClient(_http) { BaseAddress = new Uri(_options.AnalyticsBaseUrl) },
        Options.Create(_options),
        Ledger,
        auth ?? _auth,
        _time,
        _logger);

    private static AnalyticsQuery LifetimeQuery() => new(
        new DateOnly(2026, 11, 1),
        new DateOnly(2026, 11, 28),
        ["views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained"],
        ["video"],
        "video==vidaaaaaaaa,vidbbbbbbbb",
        "-views",
        10);

    [Fact]
    public async Task Builds_the_query_string_and_sends_a_bearer_token()
    {
        _http.RespondFixture("analytics-video-lifetime");

        await CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);

        var uri = Assert.Single(_http.Requests);
        Assert.Equal("youtubeanalytics.googleapis.com", uri.Host);
        Assert.EndsWith("/v2/reports", uri.AbsolutePath, StringComparison.Ordinal);
        var q = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("channel==MINE", q["ids"]);
        Assert.Equal("2026-11-01", q["startDate"]);
        Assert.Equal("2026-11-28", q["endDate"]);
        Assert.Equal("views,estimatedMinutesWatched,averageViewDuration,averageViewPercentage,subscribersGained", q["metrics"]);
        Assert.Equal("video", q["dimensions"]);
        Assert.Equal("video==vidaaaaaaaa,vidbbbbbbbb", q["filters"]);
        Assert.Equal("-views", q["sort"]);
        Assert.Equal("10", q["maxResults"]);
        Assert.Null(q["key"]);
        Assert.Equal("Bearer ya29.FAKE-TOKEN-1", _http.Authorizations.Single());
        Assert.DoesNotContain("FAKE-TOKEN", uri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Leaves_out_optional_parameters_that_are_not_set()
    {
        _http.RespondFixture("analytics-empty");

        await CreateClient().QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 3), ["views", "likes"]), Ct);

        var q = HttpUtility.ParseQueryString(Assert.Single(_http.Requests).Query);
        Assert.Equal("views,likes", q["metrics"]);
        Assert.Null(q["dimensions"]);
        Assert.Null(q["filters"]);
        Assert.Null(q["sort"]);
        Assert.Null(q["maxResults"]);
    }

    [Fact]
    public async Task Parses_a_video_table()
    {
        _http.RespondFixture("analytics-video-lifetime");

        var table = await CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);

        Assert.Equal(["video", "views", "estimatedMinutesWatched", "averageViewDuration", "averageViewPercentage", "subscribersGained"], table.Columns);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("vidaaaaaaaa", table.Text(0, "video"));
        Assert.Equal(1200, table.Number(0, "views"));
        Assert.Equal(71.5, table.Number(0, "averageViewPercentage"));
        Assert.Equal(38.25, table.Number(1, "averageViewPercentage"));
        Assert.Equal("1200", table.Text(0, "views"));
        Assert.Null(table.Number(0, "video")); // not numeric
        Assert.Null(table.Number(0, "nope"));
        Assert.Null(table.Number(5, "views"));
        Assert.Null(table.Text(-1, "views"));
    }

    [Fact]
    public async Task Parses_retention_and_traffic_tables()
    {
        _http.RespondFixture("analytics-retention").RespondFixture("analytics-traffic");
        var client = CreateClient();

        var retention = await client.QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 28), ["audienceWatchRatio", "relativeRetentionPerformance"], ["elapsedVideoTimeRatio"]), Ct);
        var traffic = await client.QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 28), ["views", "averageViewDuration"], ["insightTrafficSourceType"]), Ct);

        Assert.Equal(3, retention.Rows.Count);
        Assert.Equal(0.02, retention.Number(1, "elapsedVideoTimeRatio"));
        Assert.Equal(0.91, retention.Number(1, "audienceWatchRatio"));
        Assert.Equal(0.55, retention.Number(2, "relativeRetentionPerformance"));
        Assert.Equal(["YT_SEARCH", "SUGGESTED_VIDEO", "BROWSE"], Enumerable.Range(0, traffic.Rows.Count).Select(i => traffic.Text(i, "insightTrafficSourceType")));
        Assert.Equal(51, traffic.Number(0, "averageViewDuration"));
    }

    [Fact]
    public async Task A_response_without_rows_is_an_empty_table()
    {
        _http.RespondFixture("analytics-empty");

        var table = await CreateClient().QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 1, 2), new DateOnly(2026, 1, 3), ["views"]), Ct);

        Assert.Equal(["views"], table.Columns);
        Assert.Empty(table.Rows);
        Assert.Null(table.Number(0, "views"));
    }

    [Fact]
    public async Task Analytics_call_records_zero_units()
    {
        _http.RespondFixture("analytics-video-lifetime");

        await CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);

        var usage = await Ledger.GetUsageAsync(Ct);
        Assert.Equal(1, usage.CallsByEndpoint["youtubeAnalytics.reports"]);
        Assert.Equal(0, usage.UnitsUsed);
    }

    [Fact]
    public async Task Analytics_calls_are_not_blocked_by_an_exhausted_data_quota()
    {
        _options.DailyQuotaUnits = 5;
        Ledger.Record("search.list", 100);
        _http.RespondFixture("analytics-video-lifetime");

        var table = await CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);

        Assert.Equal(2, table.Rows.Count);
    }

    [Fact]
    public async Task Unauthorized_refreshes_once_then_auth_required()
    {
        _http.Respond(HttpStatusCode.Unauthorized, "{}").Respond(HttpStatusCode.Unauthorized, "{}");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal(1, _auth.Invalidations);
        Assert.Equal(["Bearer ya29.FAKE-TOKEN-1", "Bearer ya29.FAKE-TOKEN-2"], _http.Authorizations);
        Assert.DoesNotContain("FAKE-TOKEN", ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("FAKE-TOKEN", _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unauthorized_then_success_after_the_refresh_returns_the_table()
    {
        _http.Respond(HttpStatusCode.Unauthorized, "{}").RespondFixture("analytics-video-lifetime");

        var table = await CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);

        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(1, _auth.Invalidations);
    }

    [Fact]
    public async Task Bad_query_maps_to_invalid_input()
    {
        _http.RespondFixture("analytics-error-400", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.StartsWith("YouTube Analytics doesn't support this query: ", ex.Message, StringComparison.Ordinal);
        Assert.Contains("The query is not supported", ex.Message, StringComparison.Ordinal);
        Assert.Single(_http.Requests); // never retried
    }

    [Fact]
    public async Task Forbidden_maps_to_other_with_googles_message()
    {
        _http.RespondFixture("analytics-error-403", HttpStatusCode.Forbidden);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct));

        Assert.Equal(YouTubeErrorKind.Other, ex.Kind);
        Assert.Contains("Forbidden", ex.Message, StringComparison.Ordinal);
    }

    private static string ForbiddenBody(string reason) =>
        $$$"""{"error":{"code":403,"message":"Rate or quota","errors":[{"message":"Rate or quota","domain":"usageLimits","reason":"{{{reason}}}"}]}}""";

    [Theory]
    [InlineData("rateLimitExceeded")]
    [InlineData("userRateLimitExceeded")]
    public async Task Forbidden_rate_limits_are_transient_and_retried(string reason)
    {
        _http.Respond(HttpStatusCode.Forbidden, ForbiddenBody(reason)).RespondFixture("analytics-video-lifetime");

        var task = CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);
        await AdvanceUntilDone(task);

        Assert.Equal(2, (await task).Rows.Count);
        Assert.Equal(2, _http.Requests.Count);
    }

    [Theory]
    [InlineData("quotaExceeded")]
    [InlineData("dailyLimitExceeded")]
    public async Task Forbidden_quota_is_quota_exceeded_and_not_retried(string reason)
    {
        _http.Respond(HttpStatusCode.Forbidden, ForbiddenBody(reason));

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct));

        Assert.Equal(YouTubeErrorKind.QuotaExceeded, ex.Kind);
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Server_errors_and_network_errors_are_retried_with_backoff()
    {
        _http.Respond(HttpStatusCode.ServiceUnavailable, "oops")
             .Throw(new HttpRequestException("connection reset"))
             .RespondFixture("analytics-video-lifetime");

        var task = CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);
        await AdvanceUntilDone(task);

        Assert.Equal(2, (await task).Rows.Count);
        Assert.Equal(3, _http.Requests.Count);
        Assert.Equal(3, (await Ledger.GetUsageAsync(Ct)).CallsByEndpoint["youtubeAnalytics.reports"]);
        Assert.Single(_auth.TokensIssued); // retries reuse the token
    }

    [Fact]
    public async Task Rate_limiting_gives_up_after_max_retries()
    {
        _http.Respond(HttpStatusCode.TooManyRequests, "{}").Respond(HttpStatusCode.TooManyRequests, "{}").Respond(HttpStatusCode.TooManyRequests, "{}");

        var task = CreateClient().QueryAsync(ChannelId, LifetimeQuery(), Ct);
        await AdvanceUntilDone(task);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => task);
        Assert.Equal(YouTubeErrorKind.Transient, ex.Kind);
        Assert.Equal(3, _http.Requests.Count); // 1 + MaxRetries(2)
    }

    [Fact]
    public async Task Rejects_an_empty_metric_list_and_a_backwards_range_without_calling_google()
    {
        var noMetrics = await Assert.ThrowsAsync<YouTubeApiException>(() =>
            CreateClient().QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2), []), Ct));
        var backwards = await Assert.ThrowsAsync<YouTubeApiException>(() =>
            CreateClient().QueryAsync(ChannelId, new AnalyticsQuery(new DateOnly(2026, 1, 3), new DateOnly(2026, 1, 2), ["views"]), Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, noMetrics.Kind);
        Assert.Equal(YouTubeErrorKind.InvalidInput, backwards.Kind);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Nothing_connected_is_auth_required_naming_personalvidiq_auth_without_keychain_or_network()
    {
        var tokens = new CountingRefreshTokens();
        var real = new OwnChannelAuth(
            new EmptyChannels(), tokens, new NoRefreshTokenClient(), new AccessTokenCache(),
            Options.Create(new YouTubeOAuthOptions()), _time, new CapturingLogger<OwnChannelAuth>());

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient(real).QueryAsync(ChannelId, LifetimeQuery(), Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, tokens.Reads);
        Assert.Empty(_http.Requests);
    }

    private async Task AdvanceUntilDone(Task task)
    {
        for (var i = 0; i < 100 && !task.IsCompleted; i++)
        {
            await Task.Delay(5, Ct);
            _time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(task.IsCompleted, "Request did not finish while advancing fake time.");
    }

    private sealed class EmptyChannels : IConnectedChannelStore
    {
        public Task<IReadOnlyList<ConnectedChannel>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ConnectedChannel>>([]);

        public Task<ConnectedChannel?> FindAsync(string channelIdOrHandle, CancellationToken cancellationToken) => Task.FromResult<ConnectedChannel?>(null);

        public Task UpsertAsync(ConnectedChannel channel, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetDefaultAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RemoveAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class CountingRefreshTokens : IRefreshTokenStore
    {
        public int Reads { get; private set; }

        public Task<string?> GetAsync(string channelId, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult<string?>(null);
        }

        public Task SaveAsync(string channelId, string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoRefreshTokenClient : IOAuthTokenClient
    {
        public Task<TokenResponse> ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RevokeAsync(string token, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
