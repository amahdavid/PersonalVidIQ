using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Google's installed-app sign-in: PKCE (S256), a random state, a one-shot loopback listener on 127.0.0.1 and the
/// system browser. The authorization code, verifier and tokens are never printed, logged or put in a message; the
/// refresh token goes only to <see cref="IRefreshTokenStore"/> (the Keychain).
/// </summary>
public sealed partial class SignInService(
    IConnectedChannelStore channels,
    IRefreshTokenStore refreshTokens,
    IOAuthTokenClient tokenClient,
    IOwnChannelDataClient ownChannelData,
    ILoopbackListener listener,
    IBrowserLauncher browser,
    ISignInConsole console,
    AccessTokenCache cache,
    IOptions<YouTubeOAuthOptions> options,
    TimeProvider timeProvider) : ISignInService
{
    private const string ConnectCommand = OwnChannelAuth.ConnectCommand;

    public async Task<OwnChannel> ConnectAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        if (!o.IsClientConfigured)
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                "The Google OAuth client isn't configured. Set it with: dotnet user-secrets set \"YouTubeOAuth:ClientId\" \"<id>\" " +
                "--project src/PersonalVidIQ.Host, and the same for \"YouTubeOAuth:ClientSecret\".",
                "client_not_configured");
        }

        var (verifier, challenge) = Pkce.Create();
        var state = Pkce.CreateState();
        var timeout = TimeSpan.FromSeconds(o.SignInTimeoutSeconds);

        // Cancelled when the flow ends however it ends, so the listener never outlives it.
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        LoopbackResult result;
        string redirectUri;
        try
        {
            (redirectUri, var pending) = await listener.StartAsync(listening.Token);
            var url = Pkce.BuildAuthUrl(o.ClientId!, redirectUri, challenge, state);

            if (browser.Open(url))
            {
                console.WriteLine($"Opened your browser to sign in with Google. Waiting up to {Describe(timeout)}...");
            }
            else
            {
                console.WriteLine("Open this link in your browser:");
                console.WriteLine(url);
                console.WriteLine($"Waiting up to {Describe(timeout)}...");
            }

            try
            {
                result = await pending.WaitAsync(timeout, timeProvider, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new YouTubeApiException(
                    YouTubeErrorKind.AuthRequired,
                    $"Sign-in wasn't finished within {Describe(timeout)}. Run `{ConnectCommand}` again.",
                    "sign_in_timeout");
            }
        }
        finally
        {
            await listening.CancelAsync();
        }

        if (!string.Equals(result.State, state, StringComparison.Ordinal))
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.InvalidInput,
                $"The sign-in response didn't match this sign-in (state mismatch), so it was ignored. Run `{ConnectCommand}` again.",
                "state_mismatch");
        }

        if (!string.IsNullOrEmpty(result.Error))
        {
            var error = ErrorCodePattern().IsMatch(result.Error) ? result.Error : "unknown error";
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                $"Google sign-in didn't complete ({error}). Run `{ConnectCommand}` again and allow access.",
                error);
        }

        if (string.IsNullOrEmpty(result.Code))
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                $"Google's sign-in redirect had no authorization code. Run `{ConnectCommand}` again.",
                "no_code");
        }

        TokenResponse tokens;
        try
        {
            tokens = await tokenClient.ExchangeCodeAsync(result.Code, verifier, redirectUri, cancellationToken);
        }
        catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.AuthRequired && ex.Reason == "invalid_grant")
        {
            // OAuthTokenClient's invalid_grant message is about a saved sign-in; for a fresh code the fix is to start over.
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                $"Google rejected the sign-in code (it expired or was already used). Run `{ConnectCommand}` again.",
                ex.Reason,
                ex);
        }

        if (string.IsNullOrEmpty(tokens.RefreshToken))
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                "Google didn't return a refresh token, so the sign-in can't be kept. Remove PersonalVidIQ's access at " +
                $"https://myaccount.google.com/permissions, then run `{ConnectCommand}` again.",
                "no_refresh_token");
        }

        var mine = await ownChannelData.GetMineAsync(tokens.AccessToken, cancellationToken);
        var existing = await channels.FindAsync(mine.Id, cancellationToken); // before the Keychain write, so a database failure leaves no orphan
        await refreshTokens.SaveAsync(mine.Id, tokens.RefreshToken, cancellationToken);

        var now = timeProvider.GetUtcNow();
        await channels.UpsertAsync(
            new ConnectedChannel
            {
                ChannelId = mine.Id,
                Handle = mine.CustomUrl ?? string.Empty,
                Title = mine.Title,
                IsDefault = existing?.IsDefault ?? false, // a re-connect keeps its default flag and connection time
                ConnectedAtUtc = existing?.ConnectedAtUtc ?? now,
                LastSignedInAtUtc = now,
            },
            cancellationToken);

        // The cached access token (if any) belongs to the old sign-in.
        cache.Remove(mine.Id);

        var row = await channels.FindAsync(mine.Id, cancellationToken)
            ?? throw new YouTubeApiException(YouTubeErrorKind.Other, $"Channel {mine.Id} was signed in but couldn't be saved. Run `{ConnectCommand}` again.");
        var own = ToOwn(row);
        console.WriteLine($"Connected {Describe(row)}{(own.IsDefault ? " (default)" : string.Empty)}");
        return own;
    }

    public async Task<IReadOnlyList<OwnChannel>> RenewDueAsync(CancellationToken cancellationToken)
    {
        var due = (await channels.ListAsync(cancellationToken))
            .Where(c => ToOwn(c).State is SignInState.Expired or SignInState.Expiring)
            .ToList();

        var renewed = new List<OwnChannel>(due.Count);
        foreach (var channel in due)
        {
            console.WriteLine($"Sign in and pick {Describe(channel)}");
            var connected = await ConnectAsync(cancellationToken);
            if (!string.Equals(connected.ChannelId, channel.ChannelId, StringComparison.Ordinal))
            {
                console.WriteLine($"That was {connected.Title} ({connected.Handle}), not {Describe(channel)}. Run `{OwnChannelAuth.RenewCommand}` again to renew it.");
            }

            renewed.Add(connected);
        }

        return renewed;
    }

    public async Task RemoveAsync(string channel, CancellationToken cancellationToken)
    {
        var row = await FindOrThrowAsync(channel, cancellationToken);

        // Best effort: the local sign-in is removed even when Google can't be reached.
        var revoked = false;
        try
        {
            var refreshToken = await refreshTokens.GetAsync(row.ChannelId, cancellationToken);
            if (!string.IsNullOrEmpty(refreshToken))
            {
                await tokenClient.RevokeAsync(refreshToken, cancellationToken);
                revoked = true;
            }
        }
        catch (YouTubeApiException)
        {
            // The message is already token-free; the user is told below how to revoke by hand.
        }

        if (!revoked)
        {
            console.WriteLine("Couldn't revoke the sign-in at Google. To be sure, remove PersonalVidIQ's access at https://myaccount.google.com/permissions.");
        }

        await refreshTokens.DeleteAsync(row.ChannelId, cancellationToken);
        await channels.RemoveAsync(row.ChannelId, cancellationToken);
        cache.Remove(row.ChannelId);
        console.WriteLine($"Removed {Describe(row)}");
    }

    public async Task SetDefaultAsync(string channel, CancellationToken cancellationToken)
    {
        var row = await FindOrThrowAsync(channel, cancellationToken);
        await channels.SetDefaultAsync(row.ChannelId, cancellationToken);
        console.WriteLine($"Default channel is now {Describe(row)}");
    }

    private async Task<ConnectedChannel> FindOrThrowAsync(string channel, CancellationToken cancellationToken)
    {
        var input = (channel ?? string.Empty).Trim();
        if (input.Length == 0)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "Name a channel: @handle or its UC… id.");
        }

        return await channels.FindAsync(input, cancellationToken)
            ?? throw new YouTubeApiException(
                YouTubeErrorKind.InvalidInput,
                $"'{input}' isn't a connected channel. Run `personalvidiq auth --list` to see connected channels.");
    }

    private OwnChannel ToOwn(ConnectedChannel c) => new(
        c.ChannelId,
        OwnChannelAuth.DisplayHandle(c),
        c.Title,
        c.IsDefault,
        SignInStateCalc.For(c.LastSignedInAtUtc, options.Value.RefreshTokenLifetimeDays, timeProvider.GetUtcNow()),
        SignInStateCalc.RunsOutAt(c.LastSignedInAtUtc, options.Value.RefreshTokenLifetimeDays));

    private static string Describe(ConnectedChannel c) =>
        string.IsNullOrWhiteSpace(c.Title) ? OwnChannelAuth.DisplayHandle(c) : $"{c.Title} ({OwnChannelAuth.DisplayHandle(c)})";

    private static string Describe(TimeSpan timeout) =>
        timeout.TotalSeconds % 60 != 0 ? $"{timeout.TotalSeconds:0} seconds"
        : timeout.TotalMinutes == 1 ? "1 minute" : $"{timeout.TotalMinutes:0} minutes";

    [GeneratedRegex("^[a-z_]{1,64}$")]
    private static partial Regex ErrorCodePattern();
}
