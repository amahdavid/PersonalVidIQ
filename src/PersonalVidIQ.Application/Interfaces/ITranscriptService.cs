using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.Application.Interfaces;

public sealed record TranscriptQuery(string Video, string? Language, bool Timestamps, double? StartSeconds, double? EndSeconds);

public interface ITranscriptService
{
    Task<TranscriptReport> GetTranscriptAsync(TranscriptQuery query, CancellationToken cancellationToken);

    /// <summary>Segments of the most recently cached transcript for the video, or null. Never runs yt-dlp.</summary>
    Task<IReadOnlyList<CaptionSegment>?> GetCachedSegmentsAsync(string videoId, CancellationToken cancellationToken);
}
