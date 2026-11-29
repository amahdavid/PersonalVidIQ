using System.Net;
using System.Web;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.OAuth;
using PersonalVidIQ.UnitTests.YouTube;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class OAuthTokenClientTests
{
    private const string ClientId = "fake-client-id.apps.googleusercontent.com";
    private const string ClientSecret = "FAKE-CLIENT-SECRET";
    private const string RefreshToken = "1//FAKE-REFRESH-TOKEN-SECRET-VALUE";

    private readonly FakeHttpHandler _http = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly CapturingLogger<OAuthTokenClient> _logger = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private OAuthTokenClient Create(string? clientId = ClientId, string? clientSecret = ClientSecret) => new(
        new HttpClient(_http),
        Options.Create(new YouTubeOAuthOptions { ClientId = clientId, ClientSecret = clientSecret }),
        _time,
        _logger);

    private static Dictionary<string, string?> Form(string? body)
    {
        var parsed = HttpUtility.ParseQueryString(body ?? string.Empty);
        return parsed.AllKeys.ToDictionary(k => k!, k => parsed[k]);
    }

    [Fact]
    public async Task Exchange_posts_form_and_maps_response()
    {
        _http.RespondFixture("oauth-token");

        var token = await Create().ExchangeCodeAsync("4/FAKE-CODE", "VERIFIER-123", "http://127.0.0.1:50000/", Ct);

        Assert.Equal("ya29.FAKE-ACCESS-TOKEN", token.AccessToken);
        Assert.Equal("1//FAKE-REFRESH-TOKEN", token.RefreshToken);
        Assert.Equal(_time.GetUtcNow().AddSeconds(3599), token.ExpiresAtUtc);

        Assert.Equal(new Uri("https://oauth2.googleapis.com/token"), Assert.Single(_http.Requests));
        Assert.Equal(HttpMethod.Post, _http.Methods[0]);
        var form = Form(_http.Bodies[0]);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("4/FAKE-CODE", form["code"]);
        Assert.Equal("VERIFIER-123", form["code_verifier"]);
        Assert.Equal("http://127.0.0.1:50000/", form["redirect_uri"]);
        Assert.Equal(ClientId, form["client_id"]);
        Assert.Equal(ClientSecret, form["client_secret"]);
    }

    [Fact]
    public async Task Refresh_posts_refresh_grant()
    {
        _http.Respond(HttpStatusCode.OK, """{"access_token":"ya29.NEW","expires_in":3600,"token_type":"Bearer"}""");

        var token = await Create().RefreshAsync(RefreshToken, Ct);

        Assert.Equal("ya29.NEW", token.AccessToken);
        Assert.Null(token.RefreshToken);
        var form = Form(_http.Bodies[0]);
        Assert.Equal("refresh_token", form["grant_type"]);
        Assert.Equal(RefreshToken, form["refresh_token"]);
        Assert.Equal(ClientId, form["client_id"]);
        Assert.Equal(ClientSecret, form["client_secret"]);
    }

    [Fact]
    public async Task Refresh_invalid_grant_throws_auth_required()
    {
        _http.RespondFixture("oauth-invalid-grant", HttpStatusCode.BadRequest);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().RefreshAsync(RefreshToken, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Equal("invalid_grant", ex.Reason);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Bad Request"}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"invalid_client","error_description":"The OAuth client was not found."}""")]
    [InlineData(HttpStatusCode.InternalServerError, "<html>oops</html>")]
    public async Task Token_never_in_exception_message(HttpStatusCode status, string body)
    {
        _http.Respond(status, body);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().RefreshAsync(RefreshToken, Ct));

        Assert.DoesNotContain(RefreshToken, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(ClientSecret, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(RefreshToken, _logger.All, StringComparison.Ordinal);
        Assert.DoesNotContain(ClientSecret, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Successful_calls_never_log_tokens_or_secret()
    {
        _http.RespondFixture("oauth-token");

        await Create().ExchangeCodeAsync("4/FAKE-CODE", "VERIFIER-123", "http://127.0.0.1:50000/", Ct);

        Assert.DoesNotContain("FAKE-ACCESS-TOKEN", _logger.All, StringComparison.Ordinal);
        Assert.DoesNotContain("FAKE-REFRESH-TOKEN", _logger.All, StringComparison.Ordinal);
        Assert.DoesNotContain(ClientSecret, _logger.All, StringComparison.Ordinal);
        Assert.DoesNotContain("VERIFIER-123", _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Network_failure_is_transient_without_the_token()
    {
        _http.Throw(new HttpRequestException("connection refused"));

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().RefreshAsync(RefreshToken, Ct));

        Assert.Equal(YouTubeErrorKind.Transient, ex.Kind);
        Assert.DoesNotContain(RefreshToken, ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, ClientSecret)]
    [InlineData(ClientId, null)]
    [InlineData("", "")]
    public async Task Missing_client_config_throws_auth_required_without_calling_google(string? clientId, string? clientSecret)
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create(clientId, clientSecret).RefreshAsync(RefreshToken, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("isn't configured", ex.Message, StringComparison.Ordinal);
        Assert.Contains("YouTubeOAuth:ClientId", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Revoke_posts_the_token_in_the_body_not_the_url()
    {
        _http.Respond(HttpStatusCode.OK, "{}");

        await Create().RevokeAsync(RefreshToken, Ct);

        var uri = Assert.Single(_http.Requests);
        Assert.Equal("https://oauth2.googleapis.com/revoke", uri.GetLeftPart(UriPartial.Path));
        Assert.DoesNotContain(RefreshToken, uri.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Post, _http.Methods[0]);
        Assert.Equal(RefreshToken, Form(_http.Bodies[0])["token"]);
    }

    [Fact]
    public async Task Revoke_failure_throws_without_the_token()
    {
        _http.Respond(HttpStatusCode.BadRequest, """{"error":"invalid_token","error_description":"Token expired or revoked"}""");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().RevokeAsync(RefreshToken, Ct));

        Assert.DoesNotContain(RefreshToken, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(RefreshToken, _logger.All, StringComparison.Ordinal);
    }
}
