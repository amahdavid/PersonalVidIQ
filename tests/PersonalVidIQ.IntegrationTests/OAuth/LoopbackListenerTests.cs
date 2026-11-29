using System.Net;
using PersonalVidIQ.Infrastructure.OAuth;

namespace PersonalVidIQ.IntegrationTests.OAuth;

/// <summary>Binds a real port on 127.0.0.1 and sends the redirect Google would.</summary>
public sealed class LoopbackListenerTests
{
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Returns_code_and_state_from_the_redirect_and_binds_to_127_0_0_1()
    {
        var (redirectUri, result) = await new LoopbackListener().StartAsync(Ct);

        var uri = new Uri(redirectUri);
        Assert.Equal("http", uri.Scheme);
        Assert.Equal("127.0.0.1", uri.Host);
        Assert.Equal("/", uri.AbsolutePath);
        Assert.InRange(uri.Port, 1024, 65535);

        using var http = new HttpClient();
        using var response = await http.GetAsync($"{redirectUri}?state=the%2Fstate&code=4%2FFAKE-CODE&scope=x", Ct);
        var page = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("You can close this tab", page, StringComparison.Ordinal);
        Assert.DoesNotContain("FAKE-CODE", page, StringComparison.Ordinal);

        var received = await result.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal("4/FAKE-CODE", received.Code);
        Assert.Equal("the/state", received.State);
        Assert.Null(received.Error);
        Assert.DoesNotContain("FAKE-CODE", received.ToString(), StringComparison.Ordinal);

        // It stopped after the first redirect.
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(redirectUri, Ct));
    }

    [Fact]
    public async Task Returns_the_error_google_sent()
    {
        var (redirectUri, result) = await new LoopbackListener().StartAsync(Ct);

        using var http = new HttpClient();
        using var response = await http.GetAsync($"{redirectUri}?error=access_denied&state=abc", Ct);

        var received = await result.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal("access_denied", received.Error);
        Assert.Equal("abc", received.State);
        Assert.Null(received.Code);
    }

    [Fact]
    public async Task Ignores_requests_without_oauth_parameters()
    {
        var (redirectUri, result) = await new LoopbackListener().StartAsync(Ct);

        using var http = new HttpClient();
        using var favicon = await http.GetAsync(redirectUri + "favicon.ico", Ct);
        Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);
        Assert.False(result.IsCompleted);

        using var response = await http.GetAsync($"{redirectUri}?code=c&state=s", Ct);
        Assert.Equal("c", (await result.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Code);
    }

    [Fact]
    public async Task Cancelling_stops_the_listener()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var (redirectUri, result) = await new LoopbackListener().StartAsync(cts.Token);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        using var http = new HttpClient();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(redirectUri, Ct));
    }
}
