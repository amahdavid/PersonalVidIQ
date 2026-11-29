using System.Net;
using System.Web;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.YouTube;
using PersonalVidIQ.UnitTests.OAuth;

namespace PersonalVidIQ.UnitTests.YouTube;

public sealed class OwnChannelDataClientTests
{
    private const string AccessToken = "ya29.FAKE-OWN-ACCESS";

    private readonly FakeHttpHandler _http = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly YouTubeOptions _options = new() { ApiKey = "TEST-KEY-MUST-NOT-BE-SENT", MaxRetries = 2 };
    private readonly FakeOwnChannelAuth _auth = new();
    private readonly CapturingLogger<OwnChannelDataClient> _logger = new();
    private InMemoryQuotaLedger? _ledger;

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryQuotaLedger Ledger => _ledger ??= new InMemoryQuotaLedger(Options.Create(_options), _time);

    private OwnChannelDataClient CreateClient() => new(
        new HttpClient(_http) { BaseAddress = new Uri(_options.BaseUrl) },
        Options.Create(_options),
        Ledger,
        _auth,
        _time,
        _logger);

    [Fact]
    public async Task GetMine_sends_bearer_token_without_api_key_and_records_quota()
    {
        _http.RespondFixture("channels-mine");

        var channel = await CreateClient().GetMineAsync(AccessToken, Ct);

        Assert.Equal("UCmainmainmainmainmainma", channel.Id);
        Assert.Equal("Sample Own Channel", channel.Title);
        Assert.Equal("@sampleownchannel", channel.CustomUrl);
        Assert.Equal("https://yt3.ggpht.com/own-high.jpg", channel.ThumbnailUrl);

        var uri = Assert.Single(_http.Requests);
        Assert.EndsWith("/channels", uri.AbsolutePath, StringComparison.Ordinal);
        var query = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("snippet", query["part"]);
        Assert.Equal("true", query["mine"]);
        Assert.Null(query["key"]);
        Assert.DoesNotContain(AccessToken, uri.ToString(), StringComparison.Ordinal);
        Assert.Equal("Bearer " + AccessToken, _http.Authorizations.Single());

        var usage = await Ledger.GetUsageAsync(Ct);
        Assert.Equal(1, usage.CallsByEndpoint["channels.list"]);
        Assert.Equal(1, usage.UnitsUsed);
        Assert.DoesNotContain(AccessToken, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMine_with_no_channel_is_not_found()
    {
        _http.RespondFixture("channels-empty");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetMineAsync(AccessToken, Ct));

        Assert.Equal(YouTubeErrorKind.NotFound, ex.Kind);
        Assert.Contains("no YouTube channel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMine_401_is_auth_required_without_the_token()
    {
        _http.Respond(HttpStatusCode.Unauthorized, """{ "error": { "code": 401, "message": "Request had invalid authentication credentials.", "errors": [ { "reason": "authError" } ] } }""");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetMineAsync(AccessToken, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.DoesNotContain(AccessToken, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(AccessToken, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetMine_with_a_malformed_token_fails_without_quoting_it_or_calling_youtube()
    {
        const string bad = "ya29.FAKE BAD\r\nX-Injected: 1";

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetMineAsync(bad, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.DoesNotContain("FAKE", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task GetMine_with_a_token_that_ends_in_a_newline_is_refused()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetMineAsync("ya29.FAKE\n", Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task GetMine_retries_transient_errors()
    {
        _http.Respond(HttpStatusCode.BadGateway, "oops").RespondFixture("channels-mine");

        var task = CreateClient().GetMineAsync(AccessToken, Ct);
        await AdvanceUntilDone(task);

        Assert.Equal("Sample Own Channel", (await task).Title);
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal(2, (await Ledger.GetUsageAsync(Ct)).UnitsUsed);
        Assert.DoesNotContain(AccessToken, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUploads_walks_the_uploads_playlist_with_a_bearer_token_and_no_key()
    {
        _http.RespondFixture("playlist-own-page1");

        var videos = await CreateClient().GetUploadsAsync("UCmainmainmainmainmainma", 25, Ct);

        Assert.Equal(["vidaaaaaaaa", "vidbbbbbbbb"], videos.Select(v => v.VideoId));
        var uri = Assert.Single(_http.Requests);
        Assert.EndsWith("/playlistItems", uri.AbsolutePath, StringComparison.Ordinal);
        var q = HttpUtility.ParseQueryString(uri.Query);
        Assert.Equal("UUmainmainmainmainmainma", q["playlistId"]);
        Assert.Equal("25", q["maxResults"]);
        Assert.Null(q["key"]);
        Assert.Equal("Bearer ya29.FAKE-TOKEN-1", _http.Authorizations.Single());
        Assert.Equal(1, (await Ledger.GetUsageAsync(Ct)).CallsByEndpoint["playlistItems.list"]);
    }

    [Fact]
    public async Task GetUploads_rejects_an_id_that_is_not_a_channel_id()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetUploadsAsync("@handle", 10, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task GetVideos_asks_for_status_and_returns_privacy()
    {
        _http.RespondFixture("videos-own-status");

        var batch = await CreateClient().GetVideosAsync("UCmainmainmainmainmainma", ["vidaaaaaaaa", "vidbbbbbbbb", "vidmissing00"], Ct);

        Assert.Equal(["private", "public"], batch.Videos.Select(v => v.PrivacyStatus));
        Assert.Equal(["vidmissing00"], batch.MissingIds);
        Assert.Equal(TimeSpan.FromSeconds(45), batch.Videos[0].Duration);
        var q = HttpUtility.ParseQueryString(Assert.Single(_http.Requests).Query);
        Assert.Equal("snippet,contentDetails,statistics,status", q["part"]);
        Assert.Null(q["key"]);
        Assert.Equal("Bearer ya29.FAKE-TOKEN-1", _http.Authorizations.Single());
    }

    [Fact]
    public async Task GetVideos_refreshes_the_token_once_after_a_401()
    {
        _http.Respond(HttpStatusCode.Unauthorized, "{}").RespondFixture("videos-own-status");

        var batch = await CreateClient().GetVideosAsync("UCmainmainmainmainmainma", ["vidaaaaaaaa"], Ct);

        Assert.Equal(2, batch.Videos.Count);
        Assert.Equal(1, _auth.Invalidations);
        Assert.Equal(["Bearer ya29.FAKE-TOKEN-1", "Bearer ya29.FAKE-TOKEN-2"], _http.Authorizations);
    }

    [Fact]
    public async Task GetVideos_second_401_is_auth_required()
    {
        _http.Respond(HttpStatusCode.Unauthorized, "{}").Respond(HttpStatusCode.Unauthorized, "{}");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => CreateClient().GetVideosAsync("UCmainmainmainmainmainma", ["vidaaaaaaaa"], Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, _http.Requests.Count);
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
}
