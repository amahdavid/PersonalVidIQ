using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.UnitTests.YouTube;

/// <summary>Hands out "ya29.FAKE-TOKEN-1", "-2", … and counts invalidations, so tests can see a 401 refresh.</summary>
internal sealed class FakeOwnChannelAuth : IOwnChannelAuth
{
    private int _issued;

    public int Invalidations { get; private set; }

    public List<string> TokensIssued { get; } = [];

    public Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken)
    {
        var token = $"ya29.FAKE-TOKEN-{++_issued}";
        TokensIssued.Add(token);
        return Task.FromResult(token);
    }

    public void InvalidateAccessToken(string channelId) => Invalidations++;

    public Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
}
