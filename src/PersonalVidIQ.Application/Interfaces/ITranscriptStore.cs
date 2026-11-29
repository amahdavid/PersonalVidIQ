using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Interfaces;

public interface ITranscriptStore
{
    /// <summary>The cached transcript for this video and language if it was fetched within TranscriptCacheDays.</summary>
    Task<Transcript?> GetFreshAsync(string videoId, string language, CancellationToken cancellationToken);

    /// <summary>The most recently fetched fresh transcript for the video in any language.</summary>
    Task<Transcript?> GetLatestAsync(string videoId, CancellationToken cancellationToken);

    Task SaveAsync(Transcript transcript, CancellationToken cancellationToken);
}
