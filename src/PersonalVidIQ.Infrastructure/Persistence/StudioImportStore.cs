using Microsoft.EntityFrameworkCore;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Infrastructure.Persistence;

/// <summary>Imported Studio export rows, kept until replaced or cleared (the user's own file, not API data).</summary>
public sealed class StudioImportStore(IDbContextFactory<PersonalVidIQDbContext> contextFactory) : IStudioImportStore
{
    public async Task<IReadOnlyDictionary<string, StudioCtr>> LatestForAsync(string channelId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        if (videoIds.Count == 0)
        {
            return new Dictionary<string, StudioCtr>();
        }

        var ids = videoIds.Distinct().ToList();
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.StudioImports.AsNoTracking()
            .Where(s => s.ChannelId == channelId && ids.Contains(s.VideoId))
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(s => s.VideoId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(s => s.ImportedAtUtc).ThenByDescending(s => s.Id).Select(s => new StudioCtr(s.Impressions, s.CtrPercent, s.RangeStart, s.RangeEnd)).First());
    }

    public async Task<int> UpsertAsync(IReadOnlyCollection<StudioImport> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var row in rows)
        {
            var existing = await db.StudioImports.SingleOrDefaultAsync(
                s => s.ChannelId == row.ChannelId && s.VideoId == row.VideoId && s.RangeStart == row.RangeStart && s.RangeEnd == row.RangeEnd, cancellationToken);
            if (existing is null)
            {
                db.StudioImports.Add(row);
            }
            else
            {
                existing.Impressions = row.Impressions;
                existing.CtrPercent = row.CtrPercent;
                existing.Views = row.Views;
                existing.WatchHours = row.WatchHours;
                existing.Subscribers = row.Subscribers;
                existing.ImportedAtUtc = row.ImportedAtUtc;
                existing.SourceFileName = row.SourceFileName;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return rows.Count;
    }

    public async Task<int> ClearAsync(string channelId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.StudioImports.Where(s => s.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken);
    }
}
