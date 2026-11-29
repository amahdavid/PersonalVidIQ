using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Picks the connected channel to use and hands out its access token. The database is checked before the Keychain,
/// so nothing connected (or an expired sign-in) never triggers a Keychain read. No token ever reaches a message.
/// </summary>
public sealed class OwnChannelAuth(
    IConnectedChannelStore channels,
    IRefreshTokenStore refreshTokens,
    IOAuthTokenClient tokenClient,
    AccessTokenCache cache,
    IOptions<YouTubeOAuthOptions> options,
    TimeProvider timeProvider,
    ILogger<OwnChannelAuth> logger) : IOwnChannelAuth
{
    internal const string ConnectCommand = "personalvidiq auth";
    internal const string RenewCommand = "personalvidiq auth --renew";
    private static readonly TimeSpan ExpiryMargin = TimeSpan.FromSeconds(60);

    private int LifetimeDays => options.Value.RefreshTokenLifetimeDays;

    public async Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken)
    {
        var all = await channels.ListAsync(cancellationToken);
        if (all.Count == 0)
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                $"No channel of yours is connected yet. Run `{ConnectCommand}` in Terminal to sign in with Google, then try again.");
        }

        ConnectedChannel? row;
        if (string.IsNullOrWhiteSpace(channel))
        {
            row = all.FirstOrDefault(c => c.IsDefault) ?? all[0];
        }
        else
        {
            row = await channels.FindAsync(channel.Trim(), cancellationToken)
                ?? throw new YouTubeApiException(
                    YouTubeErrorKind.InvalidInput,
                    $"'{channel.Trim()}' isn't a connected channel. Connected: {string.Join(", ", all.Select(DisplayHandle))}. " +
                    $"To connect another channel, run `{ConnectCommand}` in Terminal.");
        }

        var own = ToOwn(row);
        if (own.State == SignInState.Expired)
        {
            throw Expired(row);
        }

        return own;
    }

    public async Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken)
    {
        if (cache.TryGet(channelId, timeProvider.GetUtcNow() + ExpiryMargin, out var cached))
        {
            return cached;
        }

        await cache.RefreshGate.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGet(channelId, timeProvider.GetUtcNow() + ExpiryMargin, out cached))
            {
                return cached;
            }

            var row = await channels.FindAsync(channelId, cancellationToken)
                ?? throw new YouTubeApiException(
                    YouTubeErrorKind.AuthRequired,
                    $"Channel {channelId} isn't connected. Run `{ConnectCommand}` in Terminal to sign in, then try again.");

            // Already expired: say so without touching the Keychain (no prompt) or Google.
            if (ToOwn(row).State == SignInState.Expired)
            {
                throw Expired(row);
            }

            var refreshToken = await refreshTokens.GetAsync(row.ChannelId, cancellationToken);
            if (string.IsNullOrEmpty(refreshToken))
            {
                await TryMarkExpiredAsync(row, cancellationToken);
                throw new YouTubeApiException(
                    YouTubeErrorKind.AuthRequired,
                    $"There's no saved sign-in for {Describe(row)} in the Keychain. Run `{RenewCommand}` in Terminal, then try again.");
            }

            TokenResponse response;
            try
            {
                response = await tokenClient.RefreshAsync(refreshToken, cancellationToken);
            }
            catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.AuthRequired && ex.Reason == "invalid_grant")
            {
                cache.Remove(row.ChannelId);
                await TryMarkExpiredAsync(row, cancellationToken);
                throw new YouTubeApiException(
                    YouTubeErrorKind.AuthRequired,
                    $"Google rejected the sign-in for {Describe(row)} (it was revoked or has run out). Run `{RenewCommand}` in Terminal, then try again.",
                    ex.Reason,
                    ex);
            }

            if (!string.IsNullOrEmpty(response.RefreshToken) && !string.Equals(response.RefreshToken, refreshToken, StringComparison.Ordinal))
            {
                await refreshTokens.SaveAsync(row.ChannelId, response.RefreshToken, cancellationToken);
            }

            cache.Set(row.ChannelId, response.AccessToken, response.ExpiresAtUtc);
            return response.AccessToken;
        }
        finally
        {
            cache.RefreshGate.Release();
        }
    }

    public void InvalidateAccessToken(string channelId) => cache.Remove(channelId);

    public async Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken) =>
        (await channels.ListAsync(cancellationToken)).Select(ToOwn).ToList();

    private OwnChannel ToOwn(ConnectedChannel c) => new(
        c.ChannelId,
        DisplayHandle(c),
        c.Title,
        c.IsDefault,
        SignInStateCalc.For(c.LastSignedInAtUtc, LifetimeDays, timeProvider.GetUtcNow()),
        SignInStateCalc.RunsOutAt(c.LastSignedInAtUtc, LifetimeDays));

    /// <summary>
    /// Stamps the channel expired so status shows it. A database failure here is logged and swallowed: the caller is
    /// about to throw the AuthRequired that tells the user what to do, and that must not be replaced by a DB error.
    /// </summary>
    private async Task TryMarkExpiredAsync(ConnectedChannel row, CancellationToken cancellationToken)
    {
        try
        {
            row.LastSignedInAtUtc = DateTimeOffset.MinValue;
            await channels.UpsertAsync(row, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't mark the sign-in for channel {ChannelId} as expired", row.ChannelId);
        }
    }

    private static YouTubeApiException Expired(ConnectedChannel row) => new(
        YouTubeErrorKind.AuthRequired,
        $"Sign-in for {Describe(row)} has run out. Run `{RenewCommand}` in Terminal, then try again.");

    internal static string DisplayHandle(ConnectedChannel c) =>
        string.IsNullOrWhiteSpace(c.Handle) ? c.ChannelId : c.Handle.StartsWith('@') ? c.Handle : "@" + c.Handle;

    private static string Describe(ConnectedChannel c) =>
        string.IsNullOrWhiteSpace(c.Title) ? DisplayHandle(c) : $"{c.Title} ({DisplayHandle(c)})";
}
