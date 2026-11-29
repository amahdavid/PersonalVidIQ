using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;

namespace PersonalVidIQ.Infrastructure.Persistence;

/// <summary>
/// Deletes stored YouTube data that is past its allowed age:
/// snapshots older than the retention window, untracked videos/channels not refreshed within
/// StaleMetadataDays (their metadata versions cascade), expired search cache rows, old quota bookkeeping, cached
/// transcripts, and metadata versions whose replacement is older than the retention window (or are the latest
/// and haven't been confirmed within it).
/// </summary>
public sealed class RetentionService(
    IDbContextFactory<PersonalVidIQDbContext> contextFactory,
    IOptions<DataCollectionOptions> options,
    IOptions<MediaOptions> mediaOptions,
    TimeProvider timeProvider,
    ILogger<RetentionService> logger) : IRetentionService
{
    public async Task<RetentionResult> PurgeAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var now = timeProvider.GetUtcNow();
        var snapshotCutoff = now.AddDays(-o.SnapshotRetentionDays);
        var staleCutoff = now.AddDays(-o.StaleMetadataDays);
        var quotaCutoff = now.AddDays(-o.QuotaHistoryDays);
        var transcriptCutoff = now.AddDays(-Math.Min(mediaOptions.Value.TranscriptCacheDays, o.SnapshotRetentionDays));

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        var videoSnapshots = await db.VideoSnapshots.Where(s => s.CapturedAtUtc < snapshotCutoff).ExecuteDeleteAsync(cancellationToken);
        var channelSnapshots = await db.ChannelSnapshots.Where(s => s.CapturedAtUtc < snapshotCutoff).ExecuteDeleteAsync(cancellationToken);
        var videos = await db.Videos.Where(v => !v.IsTracked && v.LastRefreshedAtUtc < staleCutoff).ExecuteDeleteAsync(cancellationToken);
        var channels = await db.Channels
            .Where(c => !c.IsTracked && c.LastRefreshedAtUtc < staleCutoff && !c.Videos.Any())
            .ExecuteDeleteAsync(cancellationToken);
        var searchCache = await db.SearchCache.Where(s => s.ExpiresAtUtc <= now).ExecuteDeleteAsync(cancellationToken);
        var quota = await db.QuotaUsage.Where(q => q.QuotaDayStartUtc < quotaCutoff).ExecuteDeleteAsync(cancellationToken);
        await db.CollectionRuns.Where(r => r.StartedAtUtc < quotaCutoff).ExecuteDeleteAsync(cancellationToken);
        var transcripts = await db.Transcripts.Where(t => t.FetchedAtUtc < transcriptCutoff).ExecuteDeleteAsync(cancellationToken);
        // A superseded version goes once the version that replaced it (the next newer one) was captured before the cutoff,
        // so the change itself is still visible while it is inside the window. The latest goes only once nothing has
        // confirmed it for that long, so a stable video keeps its baseline.
        var versions = await db.VideoMetadataVersions
            .Where(m => db.VideoMetadataVersions.Any(n => n.VideoId == m.VideoId && (n.CapturedAtUtc > m.CapturedAtUtc || (n.CapturedAtUtc == m.CapturedAtUtc && n.Id > m.Id)))
                ? db.VideoMetadataVersions
                    .Where(n => n.VideoId == m.VideoId && (n.CapturedAtUtc > m.CapturedAtUtc || (n.CapturedAtUtc == m.CapturedAtUtc && n.Id > m.Id)))
                    .OrderBy(n => n.CapturedAtUtc).ThenBy(n => n.Id)
                    .Select(n => n.CapturedAtUtc)
                    .First() < snapshotCutoff
                : m.LastConfirmedAtUtc < snapshotCutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var result = new RetentionResult(videoSnapshots, channelSnapshots, videos, channels, searchCache, quota, transcripts, versions, now);
        if (result.Total > 0)
        {
            logger.LogInformation(
                "Retention purge: {VideoSnapshots} video snapshots, {ChannelSnapshots} channel snapshots, {Videos} stale videos, {Channels} stale channels, {Search} search cache rows, {Quota} quota rows, {Transcripts} transcripts, {Versions} metadata versions",
                videoSnapshots, channelSnapshots, videos, channels, searchCache, quota, transcripts, versions);
        }

        return result;
    }
}
