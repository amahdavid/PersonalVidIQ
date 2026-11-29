using System.Collections.Concurrent;

namespace PersonalVidIQ.Application.OAuth;

/// <summary>
/// In-memory access tokens per channel, for the life of the process (registered as a singleton). Never persisted or logged.
/// </summary>
public sealed class AccessTokenCache
{
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset ExpiresAtUtc)> _tokens = new(StringComparer.Ordinal);

    /// <summary>Serialises refreshes so concurrent callers don't each spend a refresh.</summary>
    internal SemaphoreSlim RefreshGate { get; } = new(1, 1);

    public bool TryGet(string channelId, DateTimeOffset validUntil, out string token)
    {
        if (_tokens.TryGetValue(channelId, out var entry) && entry.ExpiresAtUtc > validUntil)
        {
            token = entry.Token;
            return true;
        }

        token = string.Empty;
        return false;
    }

    public void Set(string channelId, string token, DateTimeOffset expiresAtUtc) => _tokens[channelId] = (token, expiresAtUtc);

    public void Remove(string channelId) => _tokens.TryRemove(channelId, out _);
}
