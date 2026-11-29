using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>The user's imported YouTube Studio exports (impressions and CTR), which the API doesn't offer.</summary>
public interface IStudioImportStore
{
    /// <summary>The most recent import per video that has one; videos without an import are absent from the result.</summary>
    Task<IReadOnlyDictionary<string, StudioCtr>> LatestForAsync(string channelId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken);

    /// <summary>Saves rows, replacing any with the same channel, video and date range. Returns the number saved.</summary>
    Task<int> UpsertAsync(IReadOnlyCollection<StudioImport> rows, CancellationToken cancellationToken);

    /// <summary>Deletes every import for the channel. Returns the number deleted.</summary>
    Task<int> ClearAsync(string channelId, CancellationToken cancellationToken);
}
