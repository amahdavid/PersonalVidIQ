using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Collection;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Domain.Enums;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// On-demand collector (DECISIONS.md #6). Snapshots tracked channels and videos that are due, picks up new
/// uploads from tracked channels, untracks videos that disappeared, and stays inside the day's quota budget.
/// Uses real elapsed time, so gaps from a sleeping laptop are fine.
/// </summary>
public sealed class CollectionService(
    IYouTubeDataClient youTube,
    ICollectionStateStore state,
    ICollectionRunLog runLog,
    IChannelStore channelStore,
    IVideoStore videoStore,
    ISnapshotStore snapshots,
    IRetentionService retention,
    IQuotaLedger quotaLedger,
    IThumbnailFetcher thumbnails,
    IOwnChannelAuth ownAuth,
    IOwnChannelDataClient ownData,
    IOptions<DataCollectionOptions> options,
    TimeProvider timeProvider,
    ILogger<CollectionService> logger) : ICollectionService
{
    private const int MaxNewUploadsListed = 20;
    private const int MaxConcurrentThumbnailChecks = 8;

    public async Task<CollectionReport> CollectAsync(CollectRequest request, CancellationToken cancellationToken)
    {
        var o = options.Value;
        var policy = new DuePolicy(o);
        var purge = request.DryRun ? null : await retention.PurgeAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();
        var channels = await state.GetTrackedChannelsAsync(cancellationToken);
        var videos = await state.GetTrackedVideosAsync(cancellationToken);
        var plan = CollectionPlanner.Plan(channels, videos, policy, now, request.Force);
        var usageBefore = await quotaLedger.GetUsageAsync(cancellationToken);
        var notes = new List<string>();

        // Budget: leave QuotaReserveUnits for searches and lookups. Channel work is cheap; trim videos (oldest tier last) if needed.
        var budget = Math.Max(0, usageBefore.UnitsRemaining - o.QuotaReserveUnits);
        var channelCost = Batches(plan.ChannelsToSnapshot.Count) + plan.ChannelsToCheckForUploads.Count + (plan.ChannelsToCheckForUploads.Count > 0 ? 1 : 0);
        var doChannels = channelCost <= budget;
        var videoBudget = budget - (doChannels ? channelCost : 0);
        var videosToRefresh = plan.VideosToSnapshot.Take(Math.Max(0, videoBudget) * 50).ToList();
        var skippedForQuota = plan.VideosToSnapshot.Count - videosToRefresh.Count;
        if (!doChannels || skippedForQuota > 0)
        {
            notes.Add($"Quota budget: {budget} units available after keeping {o.QuotaReserveUnits} in reserve; some work was skipped and stays due.");
        }

        if (request.DryRun)
        {
            notes.Insert(0, "Dry run: nothing was fetched or saved.");
            return Report("Planned", 0, 0, [], new Dictionary<string, int>(), [], 0, usageBefore.UnitsRemaining);
        }

        if (plan.ChannelsToSnapshot.Count + plan.ChannelsToCheckForUploads.Count + videosToRefresh.Count == 0)
        {
            notes.Add(channels.Count + videos.Count == 0
                ? "Nothing is tracked yet. Use track_channel or track_video."
                : "Nothing is due yet.");
        }

        // Connected (own) channels come from the local database only; no Keychain or Google call here.
        var connected = await ownAuth.ListAsync(cancellationToken);
        var connectedIds = connected.Select(c => c.ChannelId).ToHashSet(StringComparer.Ordinal);

        var runId = await runLog.StartAsync(request.Trigger, request.Force, cancellationToken);
        var channelsSnapshotted = 0;
        var uploadChecks = 0;
        var saved = 0;
        var newUploads = new List<NewUpload>();
        var byTier = new Dictionary<string, int>();
        var gone = new List<string>();
        var thumbnailCandidates = new List<VideoData>();
        string status = "Succeeded";
        string? error = null;

        try
        {
            if (doChannels && plan.ChannelsToSnapshot.Count > 0)
            {
                var fresh = await youTube.GetChannelsAsync(plan.ChannelsToSnapshot.Select(c => c.ChannelId).ToList(), cancellationToken);
                foreach (var channel in fresh)
                {
                    await channelStore.UpsertAsync(channel, cancellationToken);
                }

                saved += await snapshots.AddChannelSnapshotsAsync(fresh, cancellationToken);
                channelsSnapshotted = fresh.Count;
                foreach (var missing in plan.ChannelsToSnapshot.Where(c => fresh.All(f => f.Id != c.ChannelId)))
                {
                    notes.Add($"Channel '{missing.Title}' wasn't returned by YouTube (deleted or hidden?). It's still tracked; untrack it if it's gone.");
                }
            }

            if (doChannels && plan.ChannelsToCheckForUploads.Count > 0)
            {
                var candidates = new List<string>();
                foreach (var channel in plan.ChannelsToCheckForUploads)
                {
                    try
                    {
                        var latest = await youTube.GetPlaylistVideosAsync(channel.UploadsPlaylistId!, o.UploadsCheckDepth, cancellationToken);
                        candidates.AddRange(latest.Select(v => v.VideoId));
                        await channelStore.MarkUploadsCheckedAsync(channel.ChannelId, cancellationToken);
                        uploadChecks++;
                    }
                    catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.NotFound)
                    {
                        notes.Add($"Couldn't read uploads for '{channel.Title}': {ex.Message}");
                    }
                }

                var stored = await state.GetStoredVideoIdsAsync(candidates, cancellationToken);
                var newIds = candidates.Where(id => !stored.Contains(id)).Distinct().ToList();
                if (newIds.Count > 0)
                {
                    var batch = await youTube.GetVideosAsync(newIds, cancellationToken);
                    await videoStore.UpsertAsync(batch.Videos, TrackingSource.Channel, cancellationToken);
                    saved += await snapshots.AddVideoSnapshotsAsync(batch.Videos, cancellationToken);
                    thumbnailCandidates.AddRange(batch.Videos);
                    newUploads.AddRange(batch.Videos.OrderByDescending(v => v.PublishedAtUtc)
                        .Select(v => new NewUpload(v.Id, v.Title, v.ChannelTitle, v.PublishedAtUtc)));
                }
            }

            if (videosToRefresh.Count > 0)
            {
                var batch = await youTube.GetVideosAsync(videosToRefresh.Select(v => v.Video.VideoId).ToList(), cancellationToken);
                await videoStore.UpsertAsync(batch.Videos, null, cancellationToken);
                saved += await snapshots.AddVideoSnapshotsAsync(batch.Videos, cancellationToken);
                thumbnailCandidates.AddRange(batch.Videos);
                var found = batch.Videos.Select(v => v.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var (video, tier) in videosToRefresh.Where(v => found.Contains(v.Video.VideoId)))
                {
                    var key = tier.ToString().ToLowerInvariant();
                    byTier[key] = byTier.GetValueOrDefault(key) + 1;
                }

                var keptOwn = 0;
                foreach (var missing in batch.MissingIds)
                {
                    // The public API also omits the user's own private videos; never untrack those.
                    if (connectedIds.Count > 0
                        && (await videoStore.FindAsync(missing, cancellationToken))?.Channel?.YouTubeChannelId is { } owner
                        && connectedIds.Contains(owner))
                    {
                        keptOwn++;
                        continue;
                    }

                    await videoStore.SetTrackedAsync(missing, false, cancellationToken);
                    gone.Add(missing);
                }

                if (keptOwn > 0)
                {
                    notes.Add($"{keptOwn} tracked video(s) on your connected channels aren't public (private or unlisted) and were kept tracked.");
                }

                if (gone.Count > 0)
                {
                    notes.Add($"{gone.Count} tracked videos are no longer public (deleted or made private) and were untracked.");
                }
            }
        }
        catch (YouTubeApiException ex) when (ex.Kind is YouTubeErrorKind.QuotaExceeded or YouTubeErrorKind.Transient)
        {
            status = "Partial";
            error = ex.Message;
            notes.Add($"Stopped early: {ex.Message} Everything collected before that was saved.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Collection run failed");
            await runLog.CompleteAsync(runId, new CollectionRun { Trigger = request.Trigger, Status = "Failed", Error = ex.Message }, CancellationToken.None);
            throw;
        }

        thumbnailCandidates.AddRange(await RefreshOwnUploadsAsync(connected, notes, cancellationToken));

        if (thumbnailCandidates.Count > 0)
        {
            var (checkedCount, changed) = await CheckThumbnailsAsync(thumbnailCandidates, cancellationToken);
            notes.Add($"Thumbnail checks: {changed} thumbnail change{(changed == 1 ? "" : "s")} detected across {checkedCount} tracked video{(checkedCount == 1 ? "" : "s")} (image hashes, no quota).");
        }

        var usageAfter = await quotaLedger.GetUsageAsync(cancellationToken);
        var unitsUsed = Math.Max(0, usageAfter.UnitsUsed - usageBefore.UnitsUsed);
        await runLog.CompleteAsync(runId, new CollectionRun
        {
            Trigger = request.Trigger,
            Status = status,
            ChannelsRefreshed = channelsSnapshotted,
            VideosRefreshed = byTier.Values.Sum(),
            NewVideosTracked = newUploads.Count,
            SnapshotsSaved = saved,
            UnitsUsed = unitsUsed,
            Error = error,
        }, cancellationToken);

        notes.Add("Velocity needs at least two snapshots per video; run refresh_tracked again after the next due time to keep history building.");
        return Report(status, channelsSnapshotted, uploadChecks, newUploads, byTier, gone, saved, usageAfter.UnitsRemaining, unitsUsed);

        CollectionReport Report(
            string reportStatus, int snapshotted, int checks, List<NewUpload> uploads, Dictionary<string, int> tiers,
            List<string> unavailable, int snapshotsSaved, int remaining, int used = 0) => new(
            now,
            reportStatus,
            request.Force,
            request.DryRun,
            channels.Count,
            videos.Count,
            snapshotted,
            checks,
            uploads.Take(MaxNewUploadsListed).ToList(),
            tiers,
            plan.VideosNotDue,
            skippedForQuota,
            unavailable,
            snapshotsSaved,
            plan.EstimatedUnits,
            used,
            remaining,
            plan.NextDueUtc,
            purge,
            notes);
    }

    private const int OwnUploadsChecked = 50;

    /// <summary>
    /// Saves the latest uploads of each connected channel with a valid sign-in (private ones included), so title and
    /// thumbnail changes are recorded without tracking. About 2 Data units per channel. Never fails the refresh.
    /// </summary>
    private async Task<List<VideoData>> RefreshOwnUploadsAsync(IReadOnlyList<OwnChannel> connected, List<string> notes, CancellationToken cancellationToken)
    {
        var fetched = new List<VideoData>();
        foreach (var channel in connected)
        {
            if (channel.State == OAuth.SignInState.Expired)
            {
                notes.Add($"{channel.Title}: sign-in ran out, so your uploads weren't checked; run personalvidiq auth --renew.");
                continue;
            }

            try
            {
                var uploads = await ownData.GetUploadsAsync(channel.ChannelId, OwnUploadsChecked, cancellationToken);
                if (uploads.Count == 0)
                {
                    continue;
                }

                var batch = await ownData.GetVideosAsync(channel.ChannelId, uploads.Select(u => u.VideoId).ToList(), cancellationToken);
                if (batch.Videos.Count > 0)
                {
                    await videoStore.UpsertAsync(batch.Videos, null, cancellationToken);
                    fetched.AddRange(batch.Videos);
                }
            }
            catch (YouTubeApiException ex)
            {
                logger.LogWarning("Own-channel upload check failed for {ChannelId}: {Kind}", channel.ChannelId, ex.Kind);
                notes.Add($"{channel.Title}: couldn't check your uploads ({ex.Message}).");
            }
        }

        if (fetched.Count > 0)
        {
            notes.Add($"Checked {fetched.Count} upload(s) on your connected channels for title and thumbnail changes.");
        }

        return fetched;
    }

    /// <summary>
    /// Hashes the thumbnails of tracked videos refreshed or picked up in this run, at most 8 at a time. Runs after the
    /// snapshot work and never fails the refresh: a failed check is logged and skipped.
    /// </summary>
    private async Task<(int Checked, int Changed)> CheckThumbnailsAsync(List<VideoData> fetched, CancellationToken cancellationToken)
    {
        var videosToCheck = fetched
            .Where(v => !string.IsNullOrEmpty(v.ThumbnailUrl))
            .GroupBy(v => v.Id, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToList();
        var changed = 0;
        try
        {
            await Parallel.ForEachAsync(
                videosToCheck,
                new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrentThumbnailChecks, CancellationToken = cancellationToken },
                async (video, ct) =>
                {
                    try
                    {
                        var versions = await videoStore.GetVersionsAsync(video.Id, ct);
                        if (versions.Count == 0)
                        {
                            return;
                        }

                        var latest = versions[^1];
                        var etag = string.Equals(latest.ThumbnailHashUrl, video.ThumbnailUrl, StringComparison.Ordinal) ? latest.ThumbnailETag : null;
                        var fetch = await thumbnails.FetchAsync(video.ThumbnailUrl!, etag, ct);
                        if (fetch.NotModified || fetch.Hash is null)
                        {
                            return;
                        }

                        if (await videoStore.SetThumbnailHashAsync(video.Id, video.ThumbnailUrl!, fetch.Hash, fetch.ETag, video.RetrievedAtUtc, ct))
                        {
                            Interlocked.Increment(ref changed);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogWarning(ex, "Thumbnail check for {VideoId} failed", video.Id);
                    }
                });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Thumbnail checks stopped early");
        }

        return (videosToCheck.Count, changed);
    }

    private static int Batches(int count) => (count + 49) / 50;
}
