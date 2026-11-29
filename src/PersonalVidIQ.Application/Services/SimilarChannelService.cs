using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Research;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Application.Services;

/// <summary>
/// Finds channels related to a channel and shows the evidence for each. Quota (about 5): the channel (1), its latest 50 uploads (2),
/// its featured channels (1) and one channels.list for the final results (1), plus 100 per optional keyword search.
/// Caches, stored videos and the featured list cost nothing beyond that.
/// </summary>
public sealed class SimilarChannelService(
    IYouTubeDataClient youTube,
    ChannelVideoLoader loader,
    ISearchCache searchCache,
    IResearchDataStore store,
    IOptions<ResearchOptions> researchOptions) : ISimilarChannelService
{
    public const int UploadsRead = 50;
    public const int TopKeywordCount = 10;
    public const int MinSharedKeywords = 3;
    public const int MinVideosPerKeyword = 2;
    public const int MaxResultsLimit = 25;
    public const int MaxSearchKeywords = 2;

    public async Task<SimilarChannelsReport> FindAsync(SimilarChannelsQuery query, CancellationToken cancellationToken)
    {
        if (query.SearchKeywords is < 0 or > MaxSearchKeywords)
        {
            throw new YouTubeApiException(YouTubeErrorKind.InvalidInput, $"searchKeywords must be 0 to {MaxSearchKeywords} (got {query.SearchKeywords}).");
        }

        var notes = new List<string>();
        var maxResults = Math.Clamp(query.MaxResults, 1, MaxResultsLimit);
        if (maxResults != query.MaxResults)
        {
            notes.Add($"maxResults {query.MaxResults} is outside 1-{MaxResultsLimit}, so {maxResults} was used.");
        }

        var target = await loader.GetChannelAsync(query.Channel, cancellationToken);
        var uploads = await loader.GetRecentUploadsAsync(target, UploadsRead, cancellationToken);
        var extractor = new TermExtractor(researchOptions.Value.ExtraStopWords);
        var keywords = SimilarChannelRanker.TopKeywords(uploads.Select(v => extractor.Extract(v.Title, v.Tags)), TopKeywordCount, MinVideosPerKeyword);
        var hits = new List<(string ChannelId, SimilarSignal Signal)>();

        if (uploads.Count == 0)
        {
            notes.Add("The channel has no public uploads to read keywords from, so the stored-keyword and keyword-search signals were skipped.");
        }

        var featured = await youTube.GetFeaturedChannelIdsAsync(target.Id, cancellationToken);
        hits.AddRange(featured.Select(id => (id, SimilarSignal.Featured)));

        // Results cached by this tool's own keyword search would count twice (CachedSearch and KeywordSearch), so skip those queries.
        hits.AddRange(await CachedSearchHitsAsync(target.Id, keywords.Take(query.SearchKeywords).ToList(), cancellationToken));

        if (keywords.Count >= MinSharedKeywords)
        {
            hits.AddRange(await SharedKeywordHitsAsync(target.Id, keywords, extractor, cancellationToken));
        }
        else if (uploads.Count > 0)
        {
            notes.Add($"Only {keywords.Count} keyword(s) were used by at least {MinVideosPerKeyword} of the channel's {uploads.Count} recent uploads, fewer than the {MinSharedKeywords} needed, so the shared-keywords signal was skipped.");
        }

        if (query.SearchKeywords > 0 && keywords.Count == 0)
        {
            if (uploads.Count > 0)
            {
                notes.Add($"No keyword was used by at least {MinVideosPerKeyword} of the channel's recent uploads, so no keyword search was run.");
            }
        }
        else if (query.SearchKeywords > 0)
        {
            hits.AddRange(await SearchHitsAsync(keywords.Take(query.SearchKeywords).ToList(), query.SearchKeywords, notes, cancellationToken));
        }

        var ranked = SimilarChannelRanker.Rank(hits, target.Id, maxResults);
        var channels = new List<SimilarChannel>(ranked.Count);
        if (ranked.Count == 0)
        {
            notes.Add(query.SearchKeywords == 0
                ? "Nothing related was found in featured channels, cached searches or stored videos. Try searchKeywords: 1 to search the channel's top keyword (100 quota units)."
                : "Nothing related was found, even with a keyword search.");
        }
        else
        {
            var details = (await youTube.GetChannelsAsync(ranked.Select(c => c.ChannelId).ToList(), cancellationToken))
                .ToDictionary(c => c.Id, StringComparer.Ordinal);
            foreach (var candidate in ranked)
            {
                if (!details.TryGetValue(candidate.ChannelId, out var channel))
                {
                    notes.Add($"Channel {candidate.ChannelId} was found but YouTube did not return it (deleted or private), so it was left out.");
                    continue;
                }

                channels.Add(new SimilarChannel(
                    channel.Id,
                    channel.Title,
                    ChannelVideoLoader.Summarize(channel).Url,
                    channel.SubscriberCountHidden ? null : channel.SubscriberCount,
                    channel.VideoCount,
                    channel.ViewCount,
                    candidate.Counts
                        .OrderByDescending(kv => kv.Value)
                        .ThenBy(kv => kv.Key)
                        .Select(kv => new SimilarSignalEvidence(kv.Key, kv.Value, Meaning(kv.Key)))
                        .ToList()));
            }
        }

        notes.Add("Channels are ordered by how many different signals found them, then by their largest single count. The signals are evidence, not a similarity score.");
        notes.Add("Channel stats are YouTube API values; the signals and their counts are calculated by PersonalVidIQ. Stored-keyword and cached-search signals only cover channels and searches this tool has already seen.");
        return new SimilarChannelsReport(ChannelVideoLoader.Summarize(target), keywords, uploads.Count, channels, notes);
    }

    private async Task<IEnumerable<(string, SimilarSignal)>> CachedSearchHitsAsync(
        string targetId, IReadOnlyList<string> searchedKeywords, CancellationToken cancellationToken)
    {
        var searched = searchedKeywords.Select(NormaliseQuery).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = await searchCache.ListRecentAsync(cancellationToken);
        return results
            .Where(r => !searched.Contains(NormaliseQuery(r.Request.Query)))
            .Where(r => r.Hits.Any(h => string.Equals(h.ChannelId, targetId, StringComparison.Ordinal)))
            .SelectMany(r => r.Hits.Select(h => h.ChannelId).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal))
            .Where(id => !string.Equals(id, targetId, StringComparison.Ordinal))
            .Select(id => (id, SimilarSignal.CachedSearch))
            .ToList();
    }

    private async Task<IEnumerable<(string, SimilarSignal)>> SharedKeywordHitsAsync(
        string targetId, IReadOnlyList<string> keywords, TermExtractor extractor, CancellationToken cancellationToken)
    {
        var wanted = keywords.ToHashSet(StringComparer.Ordinal);
        var stored = await store.GetAllVideosAsync(cancellationToken);
        return stored
            .Where(v => !string.Equals(v.ChannelId, targetId, StringComparison.Ordinal))
            .Where(v => extractor.Extract(v.Title, v.Tags).Count(wanted.Contains) >= MinSharedKeywords)
            .Select(v => (v.ChannelId, SimilarSignal.SharedKeywords))
            .ToList();
    }

    private async Task<IEnumerable<(string, SimilarSignal)>> SearchHitsAsync(
        IReadOnlyList<string> keywords, int requested, List<string> notes, CancellationToken cancellationToken)
    {
        var hits = new List<(string, SimilarSignal)>();
        if (keywords.Count < requested)
        {
            notes.Add($"Only {keywords.Count} keyword(s) could be taken from the channel's uploads, so {keywords.Count} search(es) ran instead of {requested}.");
        }

        foreach (var keyword in keywords)
        {
            try
            {
                var result = await youTube.SearchVideosAsync(new SearchRequest(keyword), cancellationToken);
                hits.AddRange(result.Hits.Select(h => (h.ChannelId, SimilarSignal.KeywordSearch)));
                if (result.FromCache)
                {
                    notes.Add($"The search for \"{keyword}\" came from the 24-hour cache and cost 0 units.");
                }
            }
            catch (YouTubeApiException ex) when (ex.Kind == YouTubeErrorKind.SearchCapReached)
            {
                notes.Add($"The daily search cap is reached, so \"{keyword}\" was not searched: {ex.Message}");
                break;
            }
        }

        return hits;
    }

    private static string NormaliseQuery(string? query) =>
        string.Join(' ', (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Meaning(SimilarSignal signal) => signal switch
    {
        SimilarSignal.Featured => "The target channel features this channel on its channel page.",
        SimilarSignal.CachedSearch => "Appears in a recent cached search result alongside the target's videos (count = result sets).",
        SimilarSignal.SharedKeywords => $"Count of its stored videos that share at least {MinSharedKeywords} of the target's top {TopKeywordCount} keywords.",
        SimilarSignal.KeywordSearch => "Count of its videos in searches for the target's top keywords.",
        _ => string.Empty,
    };
}
