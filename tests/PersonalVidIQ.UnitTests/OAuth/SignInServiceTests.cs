using System.Web;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class SignInServiceTests
{
    private const string MainId = "UCmainmainmainmainmainma";
    private const string OtherId = "UCotherotherotherotherot";
    private const string ThirdId = "UCthirdthirdthirdthirdth";
    private const string Code = "4/FAKE-AUTH-CODE";
    private const string AccessToken = "ya29.FAKE-ACCESS";
    private const string RefreshToken = "1//FAKE-NEW-REFRESH";
    private const string RedirectUri = "http://127.0.0.1:50123/";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeConnectedChannels _channels = new();
    private readonly FakeRefreshTokens _tokens = new();
    private readonly FakeTokenClient _client = new();
    private readonly FakeOwnData _ownData = new();
    private readonly FakeListener _listener = new();
    private readonly FakeConsole _console = new();
    private readonly FakeBrowser _browser;
    private readonly AccessTokenCache _cache = new();

    public SignInServiceTests()
    {
        _browser = new FakeBrowser(_listener);
        _console.OnLine = line =>
        {
            // The user opening the printed link by hand.
            if (line.StartsWith(Pkce.AuthEndpoint, StringComparison.Ordinal))
            {
                _listener.Complete(new LoopbackResult(Code, StateOf(line), null));
            }
        };
    }

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private SignInService Create(bool clientConfigured = true) => new(
        _channels,
        _tokens,
        _client,
        _ownData,
        _listener,
        _browser,
        _console,
        _cache,
        Options.Create(new YouTubeOAuthOptions
        {
            ClientId = clientConfigured ? "test-client-id.apps.googleusercontent.com" : null,
            ClientSecret = clientConfigured ? "TEST-CLIENT-SECRET" : null,
            RefreshTokenLifetimeDays = 7,
            SignInTimeoutSeconds = 300,
        }),
        _time);

    private static string? StateOf(string url) => HttpUtility.ParseQueryString(new Uri(url).Query)["state"];

    private static ChannelData Mine(string id, string handle, string title) =>
        new(id, title, string.Empty, handle, null, null, null, null, null, false, null, null, DateTimeOffset.UnixEpoch);

    private ConnectedChannel AddRow(string id, string handle, string title, bool isDefault, DateTimeOffset lastSignedIn)
    {
        var row = new ConnectedChannel
        {
            ChannelId = id,
            Handle = handle,
            Title = title,
            IsDefault = isDefault,
            ConnectedAtUtc = _time.GetUtcNow().AddDays(-30),
            LastSignedInAtUtc = lastSignedIn,
        };
        _channels.Rows.Add(row);
        _tokens.Items[id] = "1//FAKE-OLD-REFRESH-" + id;
        return row;
    }

    [Fact]
    public async Task Connect_rejects_state_mismatch()
    {
        _browser.Respond = _ => new LoopbackResult(Code, "not-the-state-we-sent", null);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ConnectAsync(Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("personalvidiq auth", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _client.Exchanges);
        Assert.Empty(_tokens.Saved);
        Assert.Empty(_channels.Rows);
    }

    [Fact]
    public async Task Connect_saves_token_under_channel_from_mine_and_upserts_record()
    {
        _browser.Respond = state => new LoopbackResult(Code, state, null);
        _ownData.Next.Enqueue(Mine(MainId, "@mainchannel", "Main Channel"));

        var channel = await Create().ConnectAsync(Ct);

        // PKCE: the verifier sent to the token endpoint matches the challenge in the auth URL.
        var authQuery = HttpUtility.ParseQueryString(new Uri(_browser.Opened.Single()).Query);
        Assert.Equal(RedirectUri, authQuery["redirect_uri"]);
        Assert.Equal("S256", authQuery["code_challenge_method"]);
        Assert.Equal(Pkce.ChallengeFor(_client.LastVerifier!), authQuery["code_challenge"]);
        Assert.Equal(Code, _client.LastCode);
        Assert.Equal(RedirectUri, _client.LastRedirectUri);
        Assert.Equal(AccessToken, _ownData.LastAccessToken);

        Assert.Equal(RefreshToken, _tokens.Items[MainId]);
        var row = Assert.Single(_channels.Rows);
        Assert.Equal(MainId, row.ChannelId);
        Assert.Equal("@mainchannel", row.Handle);
        Assert.Equal("Main Channel", row.Title);
        Assert.Equal(_time.GetUtcNow(), row.LastSignedInAtUtc);
        Assert.Equal(_time.GetUtcNow(), row.ConnectedAtUtc);
        Assert.True(row.IsDefault);

        Assert.Equal(MainId, channel.ChannelId);
        Assert.True(channel.IsDefault);
        Assert.Equal(SignInState.Ok, channel.State);
        Assert.Contains("Connected Main Channel (@mainchannel) (default)", _console.Lines);
        Assert.True(_listener.Cancelled, "the listener is stopped once the flow ends");
        AssertNoSecretPrinted();
    }

    [Fact]
    public async Task Connect_again_keeps_default_and_connected_time_and_drops_cached_access_token()
    {
        var connectedAt = _time.GetUtcNow().AddDays(-30);
        AddRow(OtherId, "@otherchannel", "Other", isDefault: true, _time.GetUtcNow().AddDays(-1));
        AddRow(MainId, "@oldhandle", "Old Title", isDefault: false, DateTimeOffset.MinValue);
        _cache.Set(MainId, "ya29.FAKE-STALE", _time.GetUtcNow().AddHours(1));
        _browser.Respond = state => new LoopbackResult(Code, state, null);
        _ownData.Next.Enqueue(Mine(MainId, "@mainchannel", "Main Channel"));

        var channel = await Create().ConnectAsync(Ct);

        var row = _channels.Rows.Single(r => r.ChannelId == MainId);
        Assert.False(row.IsDefault);
        Assert.Equal(connectedAt, row.ConnectedAtUtc);
        Assert.Equal("@mainchannel", row.Handle);
        Assert.Equal("Main Channel", row.Title);
        Assert.Equal(_time.GetUtcNow(), row.LastSignedInAtUtc);
        Assert.True(_channels.Rows.Single(r => r.ChannelId == OtherId).IsDefault);
        Assert.False(_cache.TryGet(MainId, _time.GetUtcNow(), out _));
        Assert.False(channel.IsDefault);
        Assert.Contains("Connected Main Channel (@mainchannel)", _console.Lines);
    }

    [Fact]
    public async Task Connect_prints_url_when_browser_fails()
    {
        _browser.Succeeds = false;
        _ownData.Next.Enqueue(Mine(MainId, "@mainchannel", "Main Channel"));

        await Create().ConnectAsync(Ct);

        var index = _console.Lines.IndexOf("Open this link in your browser:");
        Assert.True(index >= 0, string.Join('\n', _console.Lines));
        Assert.StartsWith(Pkce.AuthEndpoint + "?", _console.Lines[index + 1], StringComparison.Ordinal);
        Assert.Equal(RefreshToken, _tokens.Items[MainId]);
        AssertNoSecretPrinted();
    }

    [Fact]
    public async Task Connect_with_a_rejected_code_says_to_run_auth_again()
    {
        _browser.Respond = state => new LoopbackResult(Code, state, null);
        _client.ExchangeFailure = new YouTubeApiException(
            YouTubeErrorKind.AuthRequired, "Google rejected the saved sign-in. Run `personalvidiq auth --renew` in Terminal, then try again.", "invalid_grant");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ConnectAsync(Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("rejected the sign-in code", ex.Message, StringComparison.Ordinal);
        Assert.Contains("`personalvidiq auth`", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--renew", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_tokens.Saved);
    }

    [Fact]
    public async Task Connect_reports_an_error_from_google_without_exchanging()
    {
        _browser.Respond = state => new LoopbackResult(null, state, "access_denied");

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ConnectAsync(Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("access_denied", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _client.Exchanges);
    }

    [Fact]
    public async Task Connect_times_out_and_stops_the_listener()
    {
        _browser.Respond = null; // the user never finishes in the browser

        var connect = Create().ConnectAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(301));
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => connect);

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("5 minutes", ex.Message, StringComparison.Ordinal);
        Assert.True(_listener.Cancelled);
        Assert.Equal(0, _client.Exchanges);
    }

    [Fact]
    public async Task Connect_without_an_oauth_client_fails_before_listening()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create(clientConfigured: false).ConnectAsync(Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.Contains("YouTubeOAuth:ClientId", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _listener.Starts);
        Assert.Empty(_browser.Opened);
    }

    [Fact]
    public async Task Connect_without_a_refresh_token_from_google_fails_without_saving()
    {
        _browser.Respond = state => new LoopbackResult(Code, state, null);
        _client.ReturnRefreshToken = false;

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ConnectAsync(Ct));

        Assert.Equal(YouTubeErrorKind.AuthRequired, ex.Kind);
        Assert.DoesNotContain(AccessToken, ex.Message, StringComparison.Ordinal);
        Assert.Empty(_tokens.Saved);
        Assert.Empty(_channels.Rows);
    }

    [Fact]
    public async Task RenewDue_only_signs_in_expired_or_expiring()
    {
        AddRow(MainId, "@mainchannel", "Main", isDefault: true, _time.GetUtcNow().AddDays(-1));              // ok
        AddRow(OtherId, "@otherchannel", "Other", isDefault: false, _time.GetUtcNow().AddDays(-6.5));        // expiring
        AddRow(ThirdId, "@thirdchannel", "Third", isDefault: false, DateTimeOffset.MinValue);                // rejected by Google
        _browser.Respond = state => new LoopbackResult(Code, state, null);
        _ownData.Next.Enqueue(Mine(OtherId, "@otherchannel", "Other"));
        _ownData.Next.Enqueue(Mine(ThirdId, "@thirdchannel", "Third"));

        var renewed = await Create().RenewDueAsync(Ct);

        Assert.Equal([OtherId, ThirdId], renewed.Select(c => c.ChannelId));
        Assert.Equal(2, _client.Exchanges);
        Assert.Equal(2, _browser.Opened.Count);
        var prompts = _console.Lines.Where(l => l.StartsWith("Sign in and pick", StringComparison.Ordinal)).ToList();
        Assert.Equal(["Sign in and pick Other (@otherchannel)", "Sign in and pick Third (@thirdchannel)"], prompts);
        Assert.Equal(_time.GetUtcNow(), _channels.Rows.Single(r => r.ChannelId == ThirdId).LastSignedInAtUtc);
        Assert.Equal(_time.GetUtcNow().AddDays(-1), _channels.Rows.Single(r => r.ChannelId == MainId).LastSignedInAtUtc);
        Assert.Equal(RefreshToken, _tokens.Items[OtherId]);
        Assert.Equal("1//FAKE-OLD-REFRESH-" + MainId, _tokens.Items[MainId]);
    }

    [Fact]
    public async Task RenewDue_with_nothing_due_does_not_sign_in()
    {
        AddRow(MainId, "@mainchannel", "Main", isDefault: true, _time.GetUtcNow().AddDays(-1));

        var renewed = await Create().RenewDueAsync(Ct);

        Assert.Empty(renewed);
        Assert.Equal(0, _listener.Starts);
    }

    [Fact]
    public async Task Remove_revokes_best_effort_and_deletes_keychain_and_record()
    {
        AddRow(MainId, "@mainchannel", "Main", isDefault: true, _time.GetUtcNow().AddDays(-1));
        AddRow(OtherId, "@otherchannel", "Other", isDefault: false, _time.GetUtcNow().AddDays(-1));
        _cache.Set(MainId, "ya29.FAKE-CACHED", _time.GetUtcNow().AddHours(1));
        _client.RevokeFailure = new YouTubeApiException(YouTubeErrorKind.Transient, "Network error during Google's revoke.");

        await Create().RemoveAsync("@MainChannel", Ct);

        Assert.Equal(["1//FAKE-OLD-REFRESH-" + MainId], _client.Revoked);
        Assert.False(_tokens.Items.ContainsKey(MainId));
        Assert.True(_tokens.Items.ContainsKey(OtherId));
        Assert.Equal([OtherId], _channels.Rows.Select(r => r.ChannelId));
        Assert.False(_cache.TryGet(MainId, _time.GetUtcNow(), out _));
        Assert.DoesNotContain(_console.Lines, l => l.Contains("FAKE-OLD-REFRESH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remove_unknown_channel_is_invalid_input()
    {
        AddRow(MainId, "@mainchannel", "Main", isDefault: true, _time.GetUtcNow().AddDays(-1));

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().RemoveAsync("@nope", Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_client.Revoked);
        Assert.Single(_channels.Rows);
    }

    [Fact]
    public async Task SetDefault_by_handle_sets_that_channel()
    {
        AddRow(MainId, "@mainchannel", "Main", isDefault: true, _time.GetUtcNow().AddDays(-1));
        AddRow(OtherId, "@otherchannel", "Other", isDefault: false, _time.GetUtcNow().AddDays(-1));

        await Create().SetDefaultAsync("otherchannel", Ct);

        Assert.Equal([OtherId], _channels.DefaultsSet);
        await Assert.ThrowsAsync<YouTubeApiException>(() => Create().SetDefaultAsync("@nope", Ct));
    }

    private void AssertNoSecretPrinted()
    {
        foreach (var line in _console.Lines)
        {
            Assert.DoesNotContain(Code, line, StringComparison.Ordinal);
            Assert.DoesNotContain(AccessToken, line, StringComparison.Ordinal);
            Assert.DoesNotContain(RefreshToken, line, StringComparison.Ordinal);
            Assert.DoesNotContain(_client.LastVerifier ?? "\u0000", line, StringComparison.Ordinal);
        }
    }

    // ---- fakes ----

    private sealed class FakeListener : ILoopbackListener
    {
        private TaskCompletionSource<LoopbackResult> _result = new();

        public int Starts { get; private set; }

        public bool Cancelled { get; private set; }

        public Task<(string RedirectUri, Task<LoopbackResult> Result)> StartAsync(CancellationToken cancellationToken)
        {
            Starts++;
            Cancelled = false;
            var result = new TaskCompletionSource<LoopbackResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _result = result;
            cancellationToken.Register(() =>
            {
                Cancelled = true;
                result.TrySetCanceled(cancellationToken);
            });
            return Task.FromResult((RedirectUri, result.Task));
        }

        public void Complete(LoopbackResult result) => _result.TrySetResult(result);
    }

    private sealed class FakeBrowser(FakeListener listener) : IBrowserLauncher
    {
        public List<string> Opened { get; } = [];

        public bool Succeeds { get; set; } = true;

        /// <summary>What Google redirects back with, given the state in the auth URL. Null: nothing comes back.</summary>
        public Func<string?, LoopbackResult>? Respond { get; set; }

        public bool Open(string url)
        {
            Opened.Add(url);
            if (!Succeeds)
            {
                return false;
            }

            if (Respond is not null)
            {
                listener.Complete(Respond(StateOf(url)));
            }

            return true;
        }
    }

    private sealed class FakeConsole : ISignInConsole
    {
        public List<string> Lines { get; } = [];

        public Action<string>? OnLine { get; set; }

        public void WriteLine(string line)
        {
            Lines.Add(line);
            OnLine?.Invoke(line);
        }
    }

    private sealed class FakeOwnData : IOwnChannelDataClient
    {
        public Queue<ChannelData> Next { get; } = new();

        public string? LastAccessToken { get; private set; }

        public Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken)
        {
            LastAccessToken = accessToken;
            return Task.FromResult(Next.Dequeue());
        }

        public Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeTokenClient : IOAuthTokenClient
    {
        public int Exchanges { get; private set; }

        public string? LastCode { get; private set; }

        public string? LastVerifier { get; private set; }

        public string? LastRedirectUri { get; private set; }

        public YouTubeApiException? ExchangeFailure { get; set; }

        public bool ReturnRefreshToken { get; set; } = true;

        public YouTubeApiException? RevokeFailure { get; set; }

        public List<string> Revoked { get; } = [];

        public Task<TokenResponse> ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken)
        {
            Exchanges++;
            LastCode = code;
            LastVerifier = verifier;
            LastRedirectUri = redirectUri;
            if (ExchangeFailure is not null)
            {
                throw ExchangeFailure;
            }

            return Task.FromResult(new TokenResponse(AccessToken, DateTimeOffset.UtcNow.AddHours(1), ReturnRefreshToken ? RefreshToken : null));
        }

        public Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RevokeAsync(string token, CancellationToken cancellationToken)
        {
            Revoked.Add(token);
            return RevokeFailure is null ? Task.CompletedTask : throw RevokeFailure;
        }
    }

    private sealed class FakeRefreshTokens : IRefreshTokenStore
    {
        public Dictionary<string, string> Items { get; } = [];

        public List<string> Saved { get; } = [];

        public Task<string?> GetAsync(string channelId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.TryGetValue(channelId, out var t) ? t : null);

        public Task SaveAsync(string channelId, string refreshToken, CancellationToken cancellationToken)
        {
            Saved.Add(channelId);
            Items[channelId] = refreshToken;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string channelId, CancellationToken cancellationToken)
        {
            Items.Remove(channelId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Mirrors ConnectedChannelStore's rules: the first channel becomes the default; updates keep default and connection time.</summary>
    private sealed class FakeConnectedChannels : IConnectedChannelStore
    {
        public List<ConnectedChannel> Rows { get; } = [];

        public List<string> DefaultsSet { get; } = [];

        public Task<IReadOnlyList<ConnectedChannel>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ConnectedChannel>>(Rows.OrderBy(r => r.ConnectedAtUtc).Select(Copy).ToList());

        public Task<ConnectedChannel?> FindAsync(string channelIdOrHandle, CancellationToken cancellationToken)
        {
            var handle = channelIdOrHandle.Trim().TrimStart('@');
            var row = Rows.FirstOrDefault(r => r.ChannelId == channelIdOrHandle.Trim())
                ?? Rows.FirstOrDefault(r => string.Equals(r.Handle.TrimStart('@'), handle, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(row is null ? null : Copy(row));
        }

        public Task UpsertAsync(ConnectedChannel channel, CancellationToken cancellationToken)
        {
            var existing = Rows.FirstOrDefault(r => r.ChannelId == channel.ChannelId);
            if (existing is null)
            {
                var copy = Copy(channel);
                copy.IsDefault = !Rows.Any(r => r.IsDefault);
                Rows.Add(copy);
            }
            else
            {
                existing.Handle = channel.Handle;
                existing.Title = channel.Title;
                existing.LastSignedInAtUtc = channel.LastSignedInAtUtc;
            }

            return Task.CompletedTask;
        }

        public Task SetDefaultAsync(string channelId, CancellationToken cancellationToken)
        {
            DefaultsSet.Add(channelId);
            foreach (var r in Rows)
            {
                r.IsDefault = r.ChannelId == channelId;
            }

            return Task.CompletedTask;
        }

        public Task RemoveAsync(string channelId, CancellationToken cancellationToken)
        {
            Rows.RemoveAll(r => r.ChannelId == channelId);
            return Task.CompletedTask;
        }

        private static ConnectedChannel Copy(ConnectedChannel c) => new()
        {
            ChannelId = c.ChannelId,
            Handle = c.Handle,
            Title = c.Title,
            IsDefault = c.IsDefault,
            ConnectedAtUtc = c.ConnectedAtUtc,
            LastSignedInAtUtc = c.LastSignedInAtUtc,
        };
    }
}
