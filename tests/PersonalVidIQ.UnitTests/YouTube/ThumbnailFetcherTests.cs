using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using PersonalVidIQ.Infrastructure.YouTube;

namespace PersonalVidIQ.UnitTests.YouTube;

public sealed class ThumbnailFetcherTests
{
    private readonly ScriptedHandler _http = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ThumbnailFetcher Create() => new(new HttpClient(_http), NullLogger<ThumbnailFetcher>.Instance);

    [Fact]
    public async Task Ok_returns_sha256_of_the_bytes_and_the_etag()
    {
        _http.Next = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("hello"u8.ToArray()),
            Headers = { ETag = new EntityTagHeaderValue("\"v1\"") },
        };

        var result = await Create().FetchAsync("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", null, Ct);

        Assert.False(result.NotModified);
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", result.Hash);
        Assert.Equal("\"v1\"", result.ETag);
    }

    [Fact]
    public async Task Sends_the_etag_and_maps_304_to_not_modified()
    {
        _http.Next = _ => new HttpResponseMessage(HttpStatusCode.NotModified);

        var result = await Create().FetchAsync("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", "\"v1\"", Ct);

        Assert.True(result.NotModified);
        Assert.Null(result.Hash);
        Assert.Equal("\"v1\"", Assert.Single(_http.Requests).Headers.IfNoneMatch.Single().ToString());
    }

    [Theory]
    [InlineData("https://example.com/a.jpg")]
    [InlineData("https://i.ytimg.com.evil.example/a.jpg")]
    [InlineData("ftp://i.ytimg.com/a.jpg")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a url")]
    public async Task Other_hosts_and_schemes_are_never_fetched(string url)
    {
        var result = await Create().FetchAsync(url, null, Ct);

        Assert.True(result.NotModified);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData("https://yt3.ggpht.com/abc=s88")]
    [InlineData("https://yt3.googleusercontent.com/abc")]
    [InlineData("http://i.ytimg.com/vi/aaaaaaaaaaa/default.jpg")]
    public async Task YouTube_thumbnail_hosts_are_allowed(string url)
    {
        _http.Next = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };

        var result = await Create().FetchAsync(url, null, Ct);

        Assert.False(result.NotModified);
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task Errors_and_failures_return_not_modified_without_throwing()
    {
        _http.Next = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.True((await Create().FetchAsync("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", null, Ct)).NotModified);

        _http.Next = _ => throw new HttpRequestException("boom");
        Assert.True((await Create().FetchAsync("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", null, Ct)).NotModified);

        _http.Next = _ => throw new TaskCanceledException("timeout");
        Assert.True((await Create().FetchAsync("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", null, Ct)).NotModified);
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Next { get; set; } = _ => throw new InvalidOperationException("Unexpected request");

        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(Next(request));
        }
    }
}
