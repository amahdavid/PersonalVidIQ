using PersonalVidIQ.Application.DTOs.Analysis;

namespace PersonalVidIQ.Application.Interfaces;

/// <param name="Channel">Channel id, @handle or URL.</param>
/// <param name="MaxResults">Channels to return (clamped to 1-25).</param>
/// <param name="SearchKeywords">Keyword searches to run on the target's top keywords, 0-2 (100 quota units each).</param>
public sealed record SimilarChannelsQuery(string Channel, int MaxResults, int SearchKeywords);

public interface ISimilarChannelService
{
    Task<SimilarChannelsReport> FindAsync(SimilarChannelsQuery query, CancellationToken cancellationToken);
}
