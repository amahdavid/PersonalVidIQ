using System.Diagnostics;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.Media;
using PersonalVidIQ.Infrastructure.OAuth;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class KeychainRefreshTokenStoreTests
{
    private const string ChannelId = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string Token = "1//FAKE-KEYCHAIN-REFRESH-TOKEN";

    private readonly FakeProcessRunner _process = new();
    private readonly CapturingLogger<KeychainRefreshTokenStore> _logger = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private KeychainRefreshTokenStore Create() => new(_process, _logger);

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessStartInfo> Calls { get; } = [];

        public List<TimeSpan> Timeouts { get; } = [];

        public Func<ProcessStartInfo, ProcessResult> Respond { get; set; } = _ => new ProcessResult(0, string.Empty, string.Empty, false);

        public Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(info);
            Timeouts.Add(timeout);
            return Task.FromResult(Respond(info));
        }
    }

    [Fact]
    public async Task Keychain_save_uses_security_add_generic_password()
    {
        await Create().SaveAsync(ChannelId, Token, Ct);

        var call = Assert.Single(_process.Calls);
        Assert.Equal("/usr/bin/security", call.FileName);
        Assert.Equal(["add-generic-password", "-U", "-s", "PersonalVidIQ.YouTubeOAuth", "-a", ChannelId, "-w", Token], call.ArgumentList);
        Assert.Empty(call.Arguments);
        Assert.Equal(TimeSpan.FromSeconds(15), _process.Timeouts[0]);
    }

    [Fact]
    public async Task Get_uses_find_generic_password_and_trims_the_newline()
    {
        _process.Respond = _ => new ProcessResult(0, Token + "\n", string.Empty, false);

        var token = await Create().GetAsync(ChannelId, Ct);

        Assert.Equal(Token, token);
        var call = Assert.Single(_process.Calls);
        Assert.Equal("/usr/bin/security", call.FileName);
        Assert.Equal(["find-generic-password", "-s", "PersonalVidIQ.YouTubeOAuth", "-a", ChannelId, "-w"], call.ArgumentList);
    }

    [Fact]
    public async Task Get_returns_null_when_the_item_is_not_found()
    {
        _process.Respond = _ => new ProcessResult(44, string.Empty, "security: SecKeychainSearchCopyNext: The specified item could not be found in the keychain.\n", false);

        Assert.Null(await Create().GetAsync(ChannelId, Ct));
    }

    [Fact]
    public async Task Delete_uses_delete_generic_password_and_ignores_not_found()
    {
        _process.Respond = _ => new ProcessResult(44, string.Empty, "not found", false);

        await Create().DeleteAsync(ChannelId, Ct);

        var call = Assert.Single(_process.Calls);
        Assert.Equal(["delete-generic-password", "-s", "PersonalVidIQ.YouTubeOAuth", "-a", ChannelId], call.ArgumentList);
    }

    [Fact]
    public async Task Failing_save_throws_without_the_token_even_if_security_echoes_it()
    {
        _process.Respond = info => new ProcessResult(1, $"echo {Token}\n", $"security: failed to add {Token}: User interaction is not allowed.\n", false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().SaveAsync(ChannelId, Token, Ct));

        Assert.DoesNotContain(Token, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, _logger.All, StringComparison.Ordinal);
        Assert.Contains("Keychain", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failing_get_throws_without_the_token()
    {
        _process.Respond = _ => new ProcessResult(36, Token + "\n", "security: keychain is locked\n", false);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAsync(ChannelId, Ct));

        Assert.DoesNotContain(Token, ex.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Token, _logger.All, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timed_out_security_call_throws()
    {
        _process.Respond = _ => new ProcessResult(-1, string.Empty, string.Empty, TimedOut: true);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAsync(ChannelId, Ct));

        Assert.Contains("timed out", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-w")]
    [InlineData("UC bad id")]
    public async Task Rejects_unsafe_channel_ids_without_running_security(string channelId)
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetAsync(channelId, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Empty(_process.Calls);
    }
}
