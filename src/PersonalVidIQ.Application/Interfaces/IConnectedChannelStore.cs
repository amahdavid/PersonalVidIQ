using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Interfaces;

public interface IConnectedChannelStore
{
    /// <summary>All connected channels, oldest connection first.</summary>
    Task<IReadOnlyList<ConnectedChannel>> ListAsync(CancellationToken cancellationToken);

    /// <summary>By channel id, or by handle (case-insensitive, with or without "@"). Null when not connected.</summary>
    Task<ConnectedChannel?> FindAsync(string channelIdOrHandle, CancellationToken cancellationToken);

    /// <summary>
    /// Inserts a new channel (the first one becomes the default; IsDefault on the argument is ignored), or updates the
    /// handle, title and last sign-in of a known one, keeping its default flag and connection time.
    /// </summary>
    Task UpsertAsync(ConnectedChannel channel, CancellationToken cancellationToken);

    /// <summary>Makes this channel the only default. Throws InvalidInput when it isn't connected.</summary>
    Task SetDefaultAsync(string channelId, CancellationToken cancellationToken);

    /// <summary>Removes the channel. If it was the default, the oldest remaining channel becomes the default.</summary>
    Task RemoveAsync(string channelId, CancellationToken cancellationToken);
}
