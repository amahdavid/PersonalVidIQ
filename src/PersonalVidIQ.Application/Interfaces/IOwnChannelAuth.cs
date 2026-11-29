using PersonalVidIQ.Application.OAuth;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>A connected channel with its sign-in state. <see cref="RunsOutAtUtc"/> is null when sign-ins don't expire or Google rejected this one.</summary>
public sealed record OwnChannel(string ChannelId, string Handle, string Title, bool IsDefault, SignInState State, DateTimeOffset? RunsOutAtUtc);

/// <summary>Resolves which of the user's connected channels to use and hands out access tokens for it.</summary>
public interface IOwnChannelAuth
{
    /// <summary>
    /// The named channel (@handle or UC… id), or the default when null or blank. Throws AuthRequired when nothing is
    /// connected or the sign-in has run out, and InvalidInput when the channel isn't connected.
    /// </summary>
    Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken);

    /// <summary>
    /// An access token, cached in memory until 60 s before it expires. A refresh Google rejects (invalid_grant) marks
    /// the channel expired and throws AuthRequired naming <c>personalvidiq auth --renew</c>.
    /// </summary>
    Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken);

    /// <summary>Drops the cached access token so the next <see cref="GetAccessTokenAsync"/> refreshes it (used after a 401).</summary>
    void InvalidateAccessToken(string channelId);

    Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken);
}
