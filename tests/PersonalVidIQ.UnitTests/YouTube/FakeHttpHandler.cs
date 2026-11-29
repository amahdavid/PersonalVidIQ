using System.Net;
using System.Text;

namespace PersonalVidIQ.UnitTests.YouTube;

/// <summary>Returns queued responses in order and records every request URL, method and body.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    public List<Uri> Requests { get; } = [];

    public List<HttpMethod> Methods { get; } = [];

    /// <summary>The request body as text, or null when there was none (one entry per request).</summary>
    public List<string?> Bodies { get; } = [];

    /// <summary>The Authorization header of each request, or null when there was none.</summary>
    public List<string?> Authorizations { get; } = [];

    public FakeHttpHandler Respond(HttpStatusCode status, string body)
    {
        _responses.Enqueue(_ => new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        return this;
    }

    public FakeHttpHandler RespondFixture(string name, HttpStatusCode status = HttpStatusCode.OK) =>
        Respond(status, Fixture.Read(name));

    public FakeHttpHandler Throw(Exception exception)
    {
        _responses.Enqueue(_ => throw exception);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        Methods.Add(request.Method);
        Authorizations.Add(request.Headers.Authorization?.ToString());
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        if (_responses.Count == 0)
        {
            throw new InvalidOperationException($"Unexpected request: {request.RequestUri}");
        }

        return _responses.Dequeue()(request);
    }
}

internal static class Fixture
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "youtube", name + ".json"));
}
