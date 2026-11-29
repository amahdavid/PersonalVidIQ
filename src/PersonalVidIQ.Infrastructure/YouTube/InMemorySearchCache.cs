using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Infrastructure.YouTube;

/// <summary>Per-process search cache for tests. The app uses <see cref="PostgresSearchCache"/>.</summary>
public sealed class InMemorySearchCache(IMemoryCache cache) : ISearchCache
{
    private readonly ConcurrentDictionary<string, long> _keys = new(StringComparer.Ordinal);
    private long _sequence;

    public Task<SearchResult?> GetAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(cache.TryGetValue(key, out SearchResult? result) ? result : null);

    public Task SetAsync(string key, SearchResult result, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        cache.Set(key, result, timeToLive);
        _keys[key] = Interlocked.Increment(ref _sequence);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SearchResult>> ListRecentAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SearchResult>>(
            _keys.OrderByDescending(kv => kv.Value)
                .Select(kv => cache.TryGetValue(kv.Key, out SearchResult? result) ? result : null)
                .OfType<SearchResult>()
                .ToList());
}
