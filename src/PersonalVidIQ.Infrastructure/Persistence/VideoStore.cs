using Microsoft.EntityFrameworkCore;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Domain.Enums;

namespace PersonalVidIQ.Infrastructure.Persistence;

public sealed class VideoStore(IDbContextFactory<PersonalVidIQDbContext> contextFactory, TimeProvider timeProvider) : IVideoStore
{
    public async Task<IReadOnlyList<Video>> UpsertAsync(IReadOnlyCollection<VideoData> videos, TrackingSource? trackAs, CancellationToken cancellationToken)
    {
        if (videos.Count == 0)
        {
            return [];
        }

        var byId = videos.GroupBy(v => v.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            var now = timeProvider.GetUtcNow();
            var ids = byId.Keys.ToList();
            var channelIds = byId.Values.Select(v => v.ChannelId).Where(id => id.Length > 0).Distinct().ToList();

            var existing = await db.Videos.Where(v => ids.Contains(v.YouTubeVideoId)).ToDictionaryAsync(v => v.YouTubeVideoId, StringComparer.Ordinal, cancellationToken);
            var channels = await db.Channels.Where(c => channelIds.Contains(c.YouTubeChannelId))
                .ToDictionaryAsync(c => c.YouTubeChannelId, c => c.Id, StringComparer.Ordinal, cancellationToken);
            var existingKeys = existing.Values.Select(v => v.Id).ToList();
            var latestVersions = await db.VideoMetadataVersions // tracked: unchanged ones get confirmed in place
                .Where(m => existingKeys.Contains(m.VideoId))
                .GroupBy(m => m.VideoId)
                .Select(g => g.OrderByDescending(m => m.CapturedAtUtc).ThenByDescending(m => m.Id).First())
                .ToDictionaryAsync(m => m.VideoId, cancellationToken);

            var result = new List<Video>(byId.Count);
            foreach (var data in byId.Values)
            {
                if (!existing.TryGetValue(data.Id, out var video))
                {
                    video = new Video { YouTubeVideoId = data.Id, Title = data.Title, CreatedAtUtc = now };
                    db.Videos.Add(video);
                }

                video.Title = data.Title;
                video.Description = data.Description;
                video.PublishedAtUtc = data.PublishedAtUtc;
                video.DurationSeconds = data.Duration is { } d ? (int)Math.Round(d.TotalSeconds) : null;
                video.ThumbnailUrl = data.ThumbnailUrl;
                video.Tags = data.Tags.ToList();
                video.CategoryId = data.CategoryId;
                video.LiveBroadcastContent = data.LiveBroadcastContent;
                if (channels.TryGetValue(data.ChannelId, out var channelId))
                {
                    video.ChannelId = channelId;
                }

                if (trackAs is { } source && !video.IsTracked)
                {
                    video.IsTracked = true;
                    video.TrackingSource = source;
                    video.TrackedAtUtc = now;
                }

                video.LastRefreshedAtUtc = data.RetrievedAtUtc;
                video.UpdatedAtUtc = now;
                RecordVersion(db, video, data, video.Id == 0 ? null : latestVersions.GetValueOrDefault(video.Id));
                result.Add(video);
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return result;
            }
            catch (DbUpdateException ex) when (attempt == 0 && DbErrors.IsUniqueViolation(ex))
            {
                // Another process inserted one of these first; retry as updates.
            }
        }
    }

    /// <summary>
    /// Adds a metadata version on first sight or when the title, description, tags or thumbnail changed. Lives in the
    /// same SaveChanges as the video, so the unique-violation retry never double-inserts. The thumbnail image hash and ETag
    /// carry forward while the URL points at the same thumbnail (a resolution variant counts as the same; a different
    /// thumbnail URL is a different image, so its hash starts empty). When nothing changed, the latest version is stamped
    /// as confirmed (so retention keeps it) and takes the current URL in place if only the resolution variant moved.
    /// </summary>
    private static void RecordVersion(PersonalVidIQDbContext db, Video video, VideoData data, VideoMetadataVersion? previous)
    {
        var current = new VideoMetadataVersion
        {
            Video = video,
            Title = data.Title,
            DescriptionHash = MetadataChangeDetector.HashText(data.Description),
            TagsHash = MetadataChangeDetector.HashTags(data.Tags),
            ThumbnailUrl = data.ThumbnailUrl,
            CapturedAtUtc = data.RetrievedAtUtc,
            LastConfirmedAtUtc = data.RetrievedAtUtc,
        };

        if (previous is not null && MetadataChangeDetector.SameThumbnail(previous.ThumbnailUrl, current.ThumbnailUrl))
        {
            current.ThumbnailHash = previous.ThumbnailHash;
            current.ThumbnailETag = previous.ThumbnailETag;
            current.ThumbnailHashUrl = previous.ThumbnailHashUrl;
        }

        if (previous is null || MetadataChangeDetector.Compare(previous, current) != MetadataChange.None)
        {
            db.VideoMetadataVersions.Add(current);
            return;
        }

        previous.ThumbnailUrl = current.ThumbnailUrl;
        if (data.RetrievedAtUtc > previous.LastConfirmedAtUtc)
        {
            previous.LastConfirmedAtUtc = data.RetrievedAtUtc;
        }
    }

    public async Task<IReadOnlyList<VideoMetadataVersion>> GetVersionsAsync(string youTubeVideoId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.VideoMetadataVersions.AsNoTracking()
            .Where(m => m.Video!.YouTubeVideoId == youTubeVideoId)
            .OrderBy(m => m.CapturedAtUtc).ThenBy(m => m.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> SetThumbnailHashAsync(
        string youTubeVideoId, string url, string hash, string? etag, DateTimeOffset seenAtUtc, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var latest = await db.VideoMetadataVersions
            .Where(m => m.Video!.YouTubeVideoId == youTubeVideoId)
            .OrderByDescending(m => m.CapturedAtUtc).ThenByDescending(m => m.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return false;
        }

        if (seenAtUtc > latest.LastConfirmedAtUtc)
        {
            latest.LastConfirmedAtUtc = seenAtUtc;
        }

        if (latest.ThumbnailHash is null || !string.Equals(latest.ThumbnailHashUrl, url, StringComparison.Ordinal))
        {
            // First hash for this exact URL (including a new resolution variant of the same thumbnail): a baseline, not a change.
            latest.ThumbnailHash = hash;
            latest.ThumbnailETag = etag;
            latest.ThumbnailHashUrl = url;
            await db.SaveChangesAsync(cancellationToken);
            return false;
        }

        if (string.Equals(latest.ThumbnailHash, hash, StringComparison.Ordinal))
        {
            if (etag is not null)
            {
                latest.ThumbnailETag = etag;
            }

            await db.SaveChangesAsync(cancellationToken);
            return false;
        }

        if (latest.CapturedAtUtc >= seenAtUtc)
        {
            // The latest version came from this same refresh (say, a title change) with the old hash carried forward.
            latest.ThumbnailHash = hash;
            latest.ThumbnailETag = etag;
        }
        else
        {
            db.VideoMetadataVersions.Add(new VideoMetadataVersion
            {
                VideoId = latest.VideoId,
                Title = latest.Title,
                DescriptionHash = latest.DescriptionHash,
                TagsHash = latest.TagsHash,
                ThumbnailUrl = latest.ThumbnailUrl,
                ThumbnailHash = hash,
                ThumbnailETag = etag,
                ThumbnailHashUrl = url,
                CapturedAtUtc = seenAtUtc,
                LastConfirmedAtUtc = seenAtUtc,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<Video?> FindAsync(string youTubeVideoId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Videos.AsNoTracking().Include(v => v.Channel).SingleOrDefaultAsync(v => v.YouTubeVideoId == youTubeVideoId, cancellationToken);
    }

    public async Task<bool> SetTrackedAsync(string youTubeVideoId, bool tracked, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var video = await db.Videos.SingleOrDefaultAsync(v => v.YouTubeVideoId == youTubeVideoId, cancellationToken);
        if (video is null)
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        if (tracked)
        {
            if (!video.IsTracked)
            {
                video.IsTracked = true;
                video.TrackingSource = TrackingSource.Manual;
                video.TrackedAtUtc = now;
            }
        }
        else
        {
            video.IsTracked = false;
            video.TrackingSource = null;
            video.TrackedAtUtc = null;
        }

        video.UpdatedAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> UntrackChannelVideosAsync(string youTubeChannelId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        return await db.Videos
            .Where(v => v.Channel!.YouTubeChannelId == youTubeChannelId && v.IsTracked && v.TrackingSource == TrackingSource.Channel)
            .ExecuteUpdateAsync(
                s => s.SetProperty(v => v.IsTracked, false)
                    .SetProperty(v => v.TrackingSource, (TrackingSource?)null)
                    .SetProperty(v => v.TrackedAtUtc, (DateTimeOffset?)null)
                    .SetProperty(v => v.UpdatedAtUtc, now),
                cancellationToken);
    }

    public async Task<IReadOnlyList<Video>> ListTrackedAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Videos.AsNoTracking().Include(v => v.Channel).Where(v => v.IsTracked)
            .OrderByDescending(v => v.PublishedAtUtc).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Video>> ListByChannelAsync(string youTubeChannelId, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Videos.AsNoTracking().Where(v => v.Channel!.YouTubeChannelId == youTubeChannelId)
            .OrderByDescending(v => v.PublishedAtUtc).ToListAsync(cancellationToken);
    }
}
