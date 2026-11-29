using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.Media;

namespace PersonalVidIQ.Infrastructure.OAuth;

/// <summary>
/// Refresh tokens as macOS Keychain generic passwords (service PersonalVidIQ.YouTubeOAuth, account = channel id),
/// through <c>/usr/bin/security</c>. Saving passes the token as an argument, so it is briefly visible to local
/// <c>ps</c> (accepted for a personal Mac). It never appears in a log line or exception message.
/// </summary>
public sealed partial class KeychainRefreshTokenStore(IProcessRunner processRunner, ILogger<KeychainRefreshTokenStore> logger) : IRefreshTokenStore
{
    public const string SecurityPath = "/usr/bin/security";
    public const string Service = "PersonalVidIQ.YouTubeOAuth";
    private const int ItemNotFoundExitCode = 44; // errSecItemNotFound
    private const int MaxDetailChars = 300;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<string?> GetAsync(string channelId, CancellationToken cancellationToken)
    {
        Validate(channelId);
        var result = await RunAsync("read", ["find-generic-password", "-s", Service, "-a", channelId, "-w"], [], cancellationToken);
        if (result.ExitCode == ItemNotFoundExitCode)
        {
            return null;
        }

        // On failure, anything on stdout may be (part of) the token, so it is scrubbed from what's reported.
        EnsureSuccess("read", channelId, result, [result.StdOut.Trim()]);
        var token = result.StdOut.TrimEnd('\r', '\n');
        return token.Length == 0 ? null : token;
    }

    public async Task SaveAsync(string channelId, string refreshToken, CancellationToken cancellationToken)
    {
        Validate(channelId);
        if (string.IsNullOrEmpty(refreshToken))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "There's no refresh token to save.");
        }

        var result = await RunAsync("save", ["add-generic-password", "-U", "-s", Service, "-a", channelId, "-w", refreshToken], [refreshToken], cancellationToken);
        EnsureSuccess("save", channelId, result, [refreshToken]);
    }

    public async Task DeleteAsync(string channelId, CancellationToken cancellationToken)
    {
        Validate(channelId);
        var result = await RunAsync("delete", ["delete-generic-password", "-s", Service, "-a", channelId], [], cancellationToken);
        if (result.ExitCode != ItemNotFoundExitCode)
        {
            EnsureSuccess("delete", channelId, result, [result.StdOut.Trim()]);
        }
    }

    private async Task<ProcessResult> RunAsync(string action, string[] arguments, string[] secrets, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(SecurityPath);
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        ProcessResult result;
        try
        {
            result = await processRunner.RunAsync(info, Timeout, cancellationToken);
        }
        catch (Win32Exception ex)
        {
            throw new YouTubeApiException(YouTubeErrorKind.Other, $"Couldn't run {SecurityPath} to {action} the sign-in: {Scrub(ex.Message, secrets)}");
        }

        if (result.TimedOut)
        {
            logger.LogWarning("Keychain {Action} timed out after {Seconds} s", action, Timeout.TotalSeconds);
            throw new YouTubeApiException(
                YouTubeErrorKind.Other,
                $"The macOS Keychain {action} timed out after {Timeout.TotalSeconds:0} s. If a Keychain prompt is open, answer it and try again.");
        }

        return result;
    }

    private void EnsureSuccess(string action, string channelId, ProcessResult result, string[] secrets)
    {
        if (result.ExitCode == 0)
        {
            return;
        }

        logger.LogWarning("Keychain {Action} for {ChannelId} failed with exit code {ExitCode}", action, channelId, result.ExitCode);
        var detail = Scrub(result.StdErr, secrets);
        throw new YouTubeApiException(
            YouTubeErrorKind.Other,
            $"The macOS Keychain couldn't {action} the sign-in for {channelId} (security exited with {result.ExitCode})" +
            (detail.Length == 0 ? "." : $": {detail}"));
    }

    /// <summary>Removes every secret from text that is about to be reported, then shortens it.</summary>
    private static string Scrub(string text, string[] secrets)
    {
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrEmpty(secret))
            {
                text = text.Replace(secret, "[redacted]", StringComparison.Ordinal);
            }
        }

        text = text.Trim();
        return text.Length <= MaxDetailChars ? text : text[..MaxDetailChars] + "…";
    }

    /// <summary>The channel id becomes a command-line argument, so it must not look like an option.</summary>
    private static void Validate(string channelId)
    {
        if (!ChannelIdPattern().IsMatch(channelId ?? string.Empty))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "That isn't a valid channel id for the Keychain.");
        }
    }

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex ChannelIdPattern();
}
