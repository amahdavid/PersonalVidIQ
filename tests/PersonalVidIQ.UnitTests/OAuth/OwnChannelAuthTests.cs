using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class OwnChannelAuthTests
{
    private const string MainId = "UCmainmainmainmainmainma";
    private const string OtherId = "UCotherotherotherotherot";
    private const string RefreshToken = "1//FAKE-OWN-CHANNEL-REFRESH";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeConnectedChannels _channels = new();
    private readonly FakeRefreshTokens _tokens = new();
    private readonly FakeTokenClient _client;
    private readonly AccessTokenCache _cache = new();
    private readonly CapturingLogger<OwnChannelAuth> _logger = new();

    public OwnChannelAuthTests() => _client = new FakeTokenClient(_time);

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private OwnChannelAuth Create(int lifetimeDays = 7) => new(
        _channels, _tokens, _client, _cache, Options.Create(new YouTubeOAuthOptions { RefreshTokenLifetimeDays = lifetimeDays }), _time, _logger);

    private ConnectedChannel Add(string id, string handle, string title, bool isDefault, double signedInDaysAgo = 1)
    {
        var c = new ConnectedChannel
        {
            ChannelId = id,
            Handle = handle,
            Title = title,
            IsDefault = isDefault,
            ConnectedAtUtc = _time.GetUtcNow().AddDays(-30),
            LastSignedInAtUtc = _time.GetUtcNow().AddDays(-signedInDaysAgo),
        };
        _channels.Rows.Add(c);
        _tokens.Items[id] = RefreshToken;
        return c;
    }

    [Fact]
    public async Task Resolve_with_nothing_connected_throws_auth_required_naming_personalvidiq_auth()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ResolveAsync(null, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--renew", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tokens.Reads);
        Assert.Equal(0, _client.Refreshes);
    }

    [Fact]
    public async Task Resolve_without_a_channel_uses_the_default()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: false);
        Add(OtherId, "@otherchannel", "Other", isDefault: true);

        var channel = await Create().ResolveAsync(null, Ct);

        Assert.Equal(OtherId, channel.ChannelId);
        Assert.True(channel.IsDefault);
        Assert.Equal(SignInState.Ok, channel.State);
        Assert.Equal(_time.GetUtcNow().AddDays(6), channel.RunsOutAtUtc);
    }

    [Fact]
    public async Task Resolve_by_handle_or_id()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        Add(OtherId, "@otherchannel", "Other", isDefault: false);

        Assert.Equal(OtherId, (await Create().ResolveAsync("@OtherChannel", Ct)).ChannelId);
        Assert.Equal(OtherId, (await Create().ResolveAsync(OtherId, Ct)).ChannelId);
    }

    [Fact]
    public async Task Resolve_unknown_channel_is_invalid_input_listing_connected_handles()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        Add(OtherId, "@otherchannel", "Other", isDefault: false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ResolveAsync("@stranger", Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("@mainchannel", ex.Message, StringComparison.Ordinal);
        Assert.Contains("@otherchannel", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_expired_channel_throws_auth_required_naming_renew()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 8);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ResolveAsync(null, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Main", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetAccessToken_caches_until_near_expiry()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        var auth = Create();

        Assert.Equal("access-1", await auth.GetAccessTokenAsync(MainId, Ct));
        Assert.Equal("access-1", await auth.GetAccessTokenAsync(MainId, Ct));
        Assert.Equal(1, _client.Refreshes);
        Assert.Equal(RefreshToken, _client.LastRefreshToken);

        _time.Advance(TimeSpan.FromSeconds(3600 - 61));
        Assert.Equal("access-1", await Create().GetAccessTokenAsync(MainId, Ct)); // cache outlives one service instance
        Assert.Equal(1, _client.Refreshes);

        _time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal("access-2", await auth.GetAccessTokenAsync(MainId, Ct));
        Assert.Equal(2, _client.Refreshes);
    }

    [Fact]
    public async Task GetAccessToken_invalid_grant_marks_expired()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 2);
        _client.Fail = new YouTubeApiException(YouTubeErrorKind.AuthRequired, "Google rejected it.", "invalid_grant");
        var auth = Create();

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => auth.GetAccessTokenAsync(MainId, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(RefreshToken, ex.ToString(), StringComparison.Ordinal);
        Assert.Equal(DateTimeOffset.MinValue, _channels.Rows.Single().LastSignedInAtUtc);

        var listed = Assert.Single(await auth.ListAsync(Ct));
        Assert.Equal(SignInState.Expired, listed.State);
        var resolveEx = await Assert.ThrowsAsync<YouTubeApiException>(() => auth.ResolveAsync(null, Ct));
        Assert.Equal(YouTubeErrorKind.AuthRequired, resolveEx.Kind);
    }

    [Fact]
    public async Task GetAccessToken_for_an_expired_channel_throws_without_touching_keychain_or_google()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 8);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAccessTokenAsync(MainId, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _tokens.Reads);
        Assert.Equal(0, _client.Refreshes);
    }

    [Fact]
    public async Task GetAccessToken_invalid_grant_still_throws_auth_required_when_stamping_expired_fails()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 2);
        _client.Fail = new YouTubeApiException(YouTubeErrorKind.AuthRequired, "Google rejected it.", "invalid_grant");
        _channels.UpsertFailure = new InvalidOperationException("database is down");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAccessTokenAsync(MainId, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Contains("database is down", _logger.All, StringComparison.Ordinal);
        Assert.DoesNotContain(RefreshToken, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidateAccessToken_forces_a_refresh()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        var auth = Create();
        Assert.Equal("access-1", await auth.GetAccessTokenAsync(MainId, Ct));

        auth.InvalidateAccessToken(MainId);

        Assert.Equal("access-2", await auth.GetAccessTokenAsync(MainId, Ct));
    }

    [Fact]
    public async Task GetAccessToken_other_auth_failures_do_not_mark_expired()
    {
        var row = Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 2);
        var signedIn = row.LastSignedInAtUtc;
        _client.Fail = new YouTubeApiException(YouTubeErrorKind.AuthRequired, "The Google OAuth client isn't configured.");

        await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAccessTokenAsync(MainId, Ct));

        Assert.Equal(signedIn, _channels.Rows.Single().LastSignedInAtUtc);
    }

    [Fact]
    public async Task GetAccessToken_without_a_keychain_item_throws_auth_required()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        _tokens.Items.Clear();

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAccessTokenAsync(MainId, Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("personalvidiq auth --renew", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _client.Refreshes);
    }

    [Fact]
    public async Task GetAccessToken_saves_a_rotated_refresh_token()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true);
        _client.RotateTo = "1//ROTATED";

        await Create().GetAccessTokenAsync(MainId, Ct);

        Assert.Equal("1//ROTATED", _tokens.Items[MainId]);
    }

    [Fact]
    public async Task List_reports_state_and_run_out_time()
    {
        Add(MainId, "@mainchannel", "Main", isDefault: true, signedInDaysAgo: 6.5);
        Add(OtherId, "@otherchannel", "Other", isDefault: false, signedInDaysAgo: 1);

        var list = await Create().ListAsync(Ct);

        Assert.Equal(SignInState.Expiring, list.Single(c => c.ChannelId == MainId).State);
        Assert.Equal(SignInState.Ok, list.Single(c => c.ChannelId == OtherId).State);
        Assert.Equal(0, _tokens.Reads);
    }

    private sealed class FakeConnectedChannels : IConnectedChannelStore
    {
        public List<ConnectedChannel> Rows { get; } = [];

        public Exception? UpsertFailure { get; set; }

        public Task<IReadOnlyList<ConnectedChannel>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConnectedChannel>>(Rows.OrderBy(r => r.ConnectedAtUtc).ToList());

        public Task<ConnectedChannel?> FindAsync(string channelIdOrHandle, CancellationToken cancellationToken)
        {
            var handle = channelIdOrHandle.Trim().TrimStart('@');
            return Task.FromResult(Rows.FirstOrDefault(r =>
                r.ChannelId == channelIdOrHandle.Trim() || string.Equals(r.Handle.TrimStart('@'), handle, StringComparison.OrdinalIgnoreCase)));
        }

        public Task UpsertAsync(ConnectedChannel channel, CancellationToken cancellationToken)
        {
            if (UpsertFailure is not null)
            {
                throw UpsertFailure;
            }

            var existing = Rows.FirstOrDefault(r => r.ChannelId == channel.ChannelId);
            if (existing is null)
            {
                channel.IsDefault = Rows.Count == 0;
                Rows.Add(channel);
            }
            else
            {
                existing.Handle = channel.Handle;
                existing.Title = channel.Title;
                existing.LastSignedInAtUtc = channel.LastSignedInAtUtc;
            }

            return Task.CompletedTask;
        }

        public Task SetDefaultAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RemoveAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeRefreshTokens : IRefreshTokenStore
    {
        public Dictionary<string, string> Items { get; } = [];

        public int Reads { get; private set; }

        public Task<string?> GetAsync(string channelId, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Items.GetValueOrDefault(channelId));
        }

        public Task SaveAsync(string channelId, string refreshToken, CancellationToken cancellationToken)
        {
            Items[channelId] = refreshToken;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string channelId, CancellationToken cancellationToken)
        {
            Items.Remove(channelId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTokenClient(FakeTimeProvider time) : IOAuthTokenClient
    {
        public int Refreshes { get; private set; }

        public string? LastRefreshToken { get; private set; }

        public YouTubeApiException? Fail { get; set; }

        public string? RotateTo { get; set; }

        public Task<TokenResponse> ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            Refreshes++;
            LastRefreshToken = refreshToken;
            return Task.FromResult(new TokenResponse($"access-{Refreshes}", time.GetUtcNow().AddSeconds(3600), RotateTo));
        }

        public Task RevokeAsync(string token, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
