namespace PersonalVidIQ.Application.Research;

/// <summary>Why a channel was suggested as similar to the target.</summary>
public enum SimilarSignal
{
    /// <summary>The target features the channel in a channel-page section.</summary>
    Featured,

    /// <summary>The channel appears in a cached search result that also contains one of the target's videos.</summary>
    CachedSearch,

    /// <summary>The channel has stored videos sharing several of the target's top keywords.</summary>
    SharedKeywords,

    /// <summary>The channel appears in a search for one of the target's top keywords (opt-in, 100 units per search).</summary>
    KeywordSearch,
}

public sealed record Candidate(string ChannelId, IReadOnlyDictionary<SimilarSignal, int> Counts);

public static class SimilarChannelRanker
{
    /// <summary>
    /// Groups hits by channel (one hit = one sighting), drops the target and blank ids, and orders channels by how many
    /// different signals found them, then by their highest single count, then by channel id.
    /// </summary>
    public static IReadOnlyList<Candidate> Rank(IEnumerable<(string ChannelId, SimilarSignal Signal)> hits, string targetChannelId, int max) =>
        hits.Where(h => !string.IsNullOrWhiteSpace(h.ChannelId) && !string.Equals(h.ChannelId, targetChannelId, StringComparison.Ordinal))
            .GroupBy(h => h.ChannelId, StringComparer.Ordinal)
            .Select(g => new Candidate(g.Key, g.GroupBy(h => h.Signal).ToDictionary(s => s.Key, s => s.Count())))
            .OrderByDescending(c => c.Counts.Count)
            .ThenByDescending(c => c.Counts.Values.Max())
            .ThenBy(c => c.ChannelId, StringComparer.Ordinal)
            .Take(Math.Max(0, max))
            .ToList();

    /// <summary>
    /// The terms used by the most videos (each element of <paramref name="termsPerVideo"/> is one video's terms), most
    /// used first, then phrases before single words, then alphabetical. A single word used by exactly the videos of a
    /// phrase containing it ("air" inside "air fryer") is dropped so the phrase isn't repeated as its words.
    /// </summary>
    public static IReadOnlyList<string> TopKeywords(IEnumerable<IReadOnlySet<string>> termsPerVideo, int count, int minVideos = 1)
    {
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var terms in termsPerVideo)
        {
            foreach (var term in terms)
            {
                uses[term] = uses.GetValueOrDefault(term) + 1;
            }
        }

        uses = uses.Where(kv => kv.Value >= minVideos).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var redundant = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (phrase, phraseUses) in uses.Where(kv => kv.Key.Contains(' ', StringComparison.Ordinal)))
        {
            foreach (var word in phrase.Split(' '))
            {
                if (uses.TryGetValue(word, out var wordUses) && wordUses == phraseUses)
                {
                    redundant.Add(word);
                }
            }
        }

        return uses.Where(kv => !redundant.Contains(kv.Key))
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => kv.Key.Contains(' ', StringComparison.Ordinal))
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(Math.Max(0, count))
            .Select(kv => kv.Key)
            .ToList();
    }
}
