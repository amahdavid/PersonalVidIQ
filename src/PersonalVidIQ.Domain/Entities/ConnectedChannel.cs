namespace PersonalVidIQ.Domain.Entities;

/// <summary>
/// One of the user's own channels connected through Google sign-in. Holds no tokens and no statistics: the refresh
/// token lives only in the macOS Keychain (service PersonalVidIQ.YouTubeOAuth, account = channel id).
/// Kept until removed with <c>personalvidiq auth --remove</c>.
/// </summary>
public sealed class ConnectedChannel
{
    public required string ChannelId { get; set; }

    /// <summary>The channel's handle as YouTube reports it (usually with a leading "@").</summary>
    public string Handle { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>Exactly one connected channel is the default; own-channel tools use it when no channel is named.</summary>
    public bool IsDefault { get; set; }

    public DateTimeOffset ConnectedAtUtc { get; set; }

    /// <summary>When the user last signed in. <see cref="DateTimeOffset.MinValue"/> marks a sign-in Google rejected.</summary>
    public DateTimeOffset LastSignedInAtUtc { get; set; }
}
