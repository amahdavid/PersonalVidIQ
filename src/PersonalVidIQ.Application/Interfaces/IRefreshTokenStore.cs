namespace PersonalVidIQ.Application.Interfaces;

/// <summary>Where refresh tokens live (the macOS Keychain), keyed by channel id.</summary>
public interface IRefreshTokenStore
{
    /// <summary>The saved refresh token, or null when there is none.</summary>
    Task<string?> GetAsync(string channelId, CancellationToken cancellationToken);

    Task SaveAsync(string channelId, string refreshToken, CancellationToken cancellationToken);

    /// <summary>Removes the token; a missing item is not an error.</summary>
    Task DeleteAsync(string channelId, CancellationToken cancellationToken);
}
