using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Lists the title, thumbnail, description and tag changes stored for a video, with views/day before and after each
/// title or thumbnail change. Reads stored data only, so it costs no quota. The first stored version is the baseline
/// ("history starts"), never a change.
/// </summary>
public sealed class ChangeHistoryService(
    IVideoStore videos,
    ISnapshotStore snapshots,
    IOptions<DataCollectionOptions> options,
    TimeProvider timeProvider) : IChangeHistoryService
{
    public const string NoHistoryNote = "no history yet; track it with track_video";

    public async Task<ChangeHistoryReport> GetHistoryAsync(string video, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(video);
        var now = timeProvider.GetUtcNow();
        var retentionDays = options.Value.SnapshotRetentionDays;
        var url = $"https://www.youtube.com/watch?v={id}";

        var stored = await videos.FindAsync(id, cancellationToken);
        var versions = stored is null ? [] : await videos.GetVersionsAsync(id, cancellationToken);
        var tracked = stored?.IsTracked ?? false;
        var notes = new List<string>();

        if (stored is null || versions.Count == 0)
        {
            notes.Add(NoHistoryNote);
            notes.Add(Limitations.Retention(retentionDays));
            return new ChangeHistoryReport(id, url, NullIfEmpty(stored?.Title), tracked, null, [], retentionDays, now, notes);
        }

        var observations = (await snapshots.GetVideoSnapshotsAsync(id, null, cancellationToken))
            .Select(s => new Observation(s.CapturedAtUtc, s.ViewCount))
            .ToList();

        var detected = new List<(VideoMetadataVersion Previous, VideoMetadataVersion Current, MetadataChange Change)>();
        for (var i = 1; i < versions.Count; i++)
        {
            var change = MetadataChangeDetector.Compare(versions[i - 1], versions[i]);
            if (change != MetadataChange.None)
            {
                detected.Add((versions[i - 1], versions[i], change));
            }
        }

        // Title and thumbnail changes split the snapshot history: each one's before/after stops at its neighbours.
        var impactTimes = detected.Where(d => HasImpact(d.Change)).Select(d => d.Current.CapturedAtUtc).ToList();
        var changes = detected.Select(d => Entry(d.Previous, d.Current, d.Change, observations, impactTimes)).ToList();

        if (!tracked && changes.Count == 0)
        {
            notes.Add($"No changes seen since {versions[0].CapturedAtUtc:u}; track it with track_video to catch thumbnail changes.");
        }
        else if (!tracked)
        {
            notes.Add("This video isn't tracked, so changes are only seen when another tool happens to fetch it, and thumbnail images aren't checked. Track it with track_video.");
        }
        else if (changes.Count == 0)
        {
            notes.Add($"No changes seen since history starts ({versions[0].CapturedAtUtc:u}).");
        }

        notes.Add("Changes are dated when PersonalVidIQ first saw them; the edit happened between the previous refresh and then. A change that was reverted before the next refresh isn't seen.");
        notes.Add("Description and tag changes are detected from hashes, so only the fact that they changed is shown.");
        if (changes.Any(c => c.ViewsPerDayBefore is not null))
        {
            notes.Add("Views/day before and after a change are correlation, not proof that the change caused the difference. " + CalculatedMetric.Disclaimer);
        }

        notes.Add(Limitations.Retention(retentionDays));
        return new ChangeHistoryReport(id, url, versions[^1].Title, tracked, versions[0].CapturedAtUtc, changes, retentionDays, now, notes);
    }

    private static MetadataChangeEntry Entry(
        VideoMetadataVersion previous,
        VideoMetadataVersion current,
        MetadataChange change,
        List<Observation> observations,
        List<DateTimeOffset> impactTimes)
    {
        CalculatedMetric? before = null;
        CalculatedMetric? after = null;
        if (HasImpact(change))
        {
            var at = current.CapturedAtUtc;
            var from = impactTimes.Where(t => t < at).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            var to = impactTimes.Where(t => t > at).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
            var segment = observations.Where(o => o.AtUtc >= from && o.AtUtc < to).ToList();
            var (b, a) = ChangeImpact.Calculate(segment, at);
            before = b.Metric;
            after = a.Metric;
        }

        return new MetadataChangeEntry(
            current.CapturedAtUtc,
            Names(change),
            change.HasFlag(MetadataChange.Title) ? new TitleChange(previous.Title, current.Title) : null,
            change.HasFlag(MetadataChange.Thumbnail)
                ? new ThumbnailChange(previous.ThumbnailUrl, current.ThumbnailUrl,
                    MetadataChangeDetector.SameThumbnail(previous.ThumbnailUrl, current.ThumbnailUrl) ? "image changed" : "URL changed")
                : null,
            change.HasFlag(MetadataChange.Description),
            change.HasFlag(MetadataChange.Tags),
            before,
            after);
    }

    private static bool HasImpact(MetadataChange change) => (change & (MetadataChange.Title | MetadataChange.Thumbnail)) != 0;

    private static List<string> Names(MetadataChange change)
    {
        var names = new List<string>(4);
        if (change.HasFlag(MetadataChange.Title))
        {
            names.Add("title");
        }

        if (change.HasFlag(MetadataChange.Thumbnail))
        {
            names.Add("thumbnail");
        }

        if (change.HasFlag(MetadataChange.Description))
        {
            names.Add("description");
        }

        if (change.HasFlag(MetadataChange.Tags))
        {
            names.Add("tags");
        }

        return names;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
