using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

public sealed class WatchService(IMediaToolRunner runner, ITranscriptService transcripts, IOptions<MediaOptions> options) : IWatchService
{
    private static readonly HashSet<string> PlayableAvailability = new(StringComparer.OrdinalIgnoreCase) { "public", "unlisted" };

    public async Task<WatchReport> WatchAsync(WatchQuery query, CancellationToken cancellationToken)
    {
        var id = YouTubeInput.ParseVideoId(query.Video);
        if (query.StartSeconds is < 0 || query.EndSeconds is < 0
            || (query.StartSeconds is { } s && query.EndSeconds is { } e && e <= s))
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, "startSeconds must be 0 or more and endSeconds must be greater than startSeconds.");
        }

        var info = await runner.GetInfoAsync(id, cancellationToken);
        if (info.IsLive)
        {
            throw new YouTubeApiException(YouTubeErrorKind.VideoUnavailable, "This video is live or an upcoming premiere, so there is nothing finished to take frames from.");
        }

        if (info.Availability is not null && !PlayableAvailability.Contains(info.Availability))
        {
            throw new YouTubeApiException(YouTubeErrorKind.VideoUnavailable, $"This video is not publicly available (availability: {info.Availability}).");
        }

        if (info.DurationSeconds <= 0 || query.StartSeconds >= info.DurationSeconds)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"startSeconds is past the end of this {info.DurationSeconds:0}-second video.");
        }

        var notes = new List<string>();
        var maxFrames = Math.Min(FrameTimestampPlanner.MaxFrames, Math.Max(FrameTimestampPlanner.MinFrames, options.Value.MaxFrames));
        var requested = Math.Clamp(query.Frames, FrameTimestampPlanner.MinFrames, maxFrames);
        if (requested != query.Frames)
        {
            notes.Add($"frames was {query.Frames}; using {requested} (allowed range {FrameTimestampPlanner.MinFrames}-{maxFrames}).");
        }

        var plan = FrameTimestampPlanner.Plan(info.DurationSeconds, requested, query.StartSeconds, query.EndSeconds);
        var images = await runner.GetFramesAsync(id, plan, cancellationToken);
        if (images.Count == 0)
        {
            throw new YouTubeApiException(YouTubeErrorKind.MediaToolFailed, "No frames could be extracted from this video. Try: brew upgrade yt-dlp ffmpeg");
        }

        var missed = plan.Where(t => images.All(i => Math.Abs(i.TimestampSeconds - t) > 0.001)).ToList();
        if (missed.Count > 0)
        {
            notes.Add($"Frames at {string.Join(", ", missed.Select(t => TranscriptFormatter.Stamp(t)))} could not be extracted and are missing.");
        }

        var segments = await transcripts.GetCachedSegmentsAsync(id, cancellationToken);
        var paragraphs = segments is { Count: > 0 } ? TranscriptFormatter.Paragraphs(segments) : null;
        if (paragraphs is null)
        {
            notes.Add("No cached transcript; call get_video_transcript first to see what's said at each frame");
        }

        var frames = images
            .OrderBy(i => i.TimestampSeconds)
            .Select(i => new WatchedFrame(
                i.TimestampSeconds,
                TranscriptFormatter.Stamp(i.TimestampSeconds),
                paragraphs?.FirstOrDefault(p => i.TimestampSeconds >= p.StartSeconds && i.TimestampSeconds <= p.EndSeconds)?.Text,
                i.Jpeg))
            .ToList();

        return new WatchReport(id, info.Title, info.DurationSeconds, frames, notes);
    }
}
