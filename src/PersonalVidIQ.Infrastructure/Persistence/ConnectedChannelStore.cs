using System.Data;
using Microsoft.EntityFrameworkCore;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Infrastructure.Persistence;

/// <summary>The user's connected channels (no tokens, no statistics). A partial unique index allows only one default.</summary>
public sealed class ConnectedChannelStore(IDbContextFactory<PersonalVidIQDbContext> contextFactory) : IConnectedChannelStore
{
    public async Task<IReadOnlyList<ConnectedChannel>> ListAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await Ordered(db.ConnectedChannels.AsNoTracking()).ToListAsync(cancellationToken);
    }

    public async Task<ConnectedChannel?> FindAsync(string channelIdOrHandle, CancellationToken cancellationToken)
    {
        var input = (channelIdOrHandle ?? string.Empty).Trim();
        if (input.Length == 0)
        {
            return null;
        }

        var handle = input.TrimStart('@').ToLowerInvariant();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.ConnectedChannels.AsNoTracking()
            .Where(c => c.ChannelId == input || c.Handle.ToLower() == handle || c.Handle.ToLower() == "@" + handle)
            .OrderBy(c => c.ChannelId == input ? 0 : 1)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task UpsertAsync(ConnectedChannel channel, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        var existing = await db.ConnectedChannels.SingleOrDefaultAsync(c => c.ChannelId == channel.ChannelId, cancellationToken);
        if (existing is null)
        {
            db.ConnectedChannels.Add(new ConnectedChannel
            {
                ChannelId = channel.ChannelId,
                Handle = channel.Handle,
                Title = channel.Title,
                IsDefault = !await db.ConnectedChannels.AnyAsync(c => c.IsDefault, cancellationToken),
                ConnectedAtUtc = channel.ConnectedAtUtc,
                LastSignedInAtUtc = channel.LastSignedInAtUtc,
            });
        }
        else
        {
            existing.Handle = channel.Handle;
            existing.Title = channel.Title;
            existing.LastSignedInAtUtc = channel.LastSignedInAtUtc;
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task SetDefaultAsync(string channelId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        if (!await db.ConnectedChannels.AnyAsync(c => c.ChannelId == channelId, cancellationToken))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"Channel {channelId} isn't connected. Run `personalvidiq auth --list` to see connected channels.");
        }

        // Clear first, then set: the partial unique index is checked per statement.
        await db.ConnectedChannels.Where(c => c.IsDefault && c.ChannelId != channelId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDefault, false), cancellationToken);
        await db.ConnectedChannels.Where(c => c.ChannelId == channelId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDefault, true), cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task RemoveAsync(string channelId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        await db.ConnectedChannels.Where(c => c.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken);
        if (!await db.ConnectedChannels.AnyAsync(c => c.IsDefault, cancellationToken))
        {
            var oldest = await Ordered(db.ConnectedChannels).Select(c => c.ChannelId).FirstOrDefaultAsync(cancellationToken);
            if (oldest is not null)
            {
                await db.ConnectedChannels.Where(c => c.ChannelId == oldest)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDefault, true), cancellationToken);
            }
        }

        await tx.CommitAsync(cancellationToken);
    }

    private static IQueryable<ConnectedChannel> Ordered(IQueryable<ConnectedChannel> query) =>
        query.OrderBy(c => c.ConnectedAtUtc).ThenBy(c => c.ChannelId);
}
