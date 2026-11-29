using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Domain.Enums;

namespace PersonalVidIQ.UnitTests.Services;

internal sealed class FakeYouTube : IYouTubeDataClient
{
    public Dictionary<string, ChannelData> Channels { get; } = new();
    public Dictionary<string, VideoData> Videos { get; } = new();
    public Dictionary<string, List<string>> Playlists { get; } = new();
    public int Calls { get; private set; }

    /// <summary>Comment threads per video, served 100 per page; page tokens are "page2", "page3", ...</summary>
    public Dictionary<string, List<CommentData>> Comments { get; } = new();

    /// <summary>Videos for which commentThreads.list answers commentsDisabled.</summary>
    public HashSet<string> CommentsDisabled { get; } = [];

    /// <summary>Threads per comment page (YouTube allows up to 100; smaller pages let tests prove paging).</summary>
    public int CommentPageSize { get; set; } = 100;

    public List<(string VideoId, CommentOrder Order, string? PageToken)> CommentCalls { get; } = [];

    /// <summary>Playlists for which YouTube answers playlistNotFound (a channel that has never uploaded).</summary>
    public HashSet<string> MissingPlaylists { get; } = [];

    /// <summary>Video ids returned for any search.</summary>
    public List<string> SearchResults { get; } = [];

    /// <summary>Every search.list request made.</summary>
    public List<SearchRequest> SearchRequests { get; } = [];

    /// <summary>When set, any search throws it (for example a SearchCapReached error).</summary>
    public YouTubeApiException? SearchFailure { get; set; }

    /// <summary>Featured channel ids (channelSections.list) per channel.</summary>
    public Dictionary<string, List<string>> Featured { get; } = new();

    /// <summary>Every channels.list batch requested, in order.</summary>
    public List<IReadOnlyCollection<string>> ChannelBatches { get; } = [];

    public Task<IReadOnlyList<string>> GetFeaturedChannelIdsAsync(string channelId, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult<IReadOnlyList<string>>(Featured.TryGetValue(channelId, out var ids) ? ids : []);
    }

    public Task<SearchResult> SearchVideosAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        SearchRequests.Add(request);
        if (SearchFailure is not null)
        {
            throw SearchFailure;
        }

        var hits = SearchResults.Select(id => Videos[id]).Select(v => new SearchHit(v.Id, v.ChannelId, v.ChannelTitle, v.Title, v.Description, v.PublishedAtUtc, null)).ToList();
        return Task.FromResult(new SearchResult(request, hits, 1_000_000, false, DateTimeOffset.UtcNow));
    }

    public Task<IReadOnlyList<ChannelData>> GetChannelsAsync(IReadOnlyCollection<string> channelIds, CancellationToken cancellationToken)
    {
        Calls++;
        ChannelBatches.Add(channelIds);
        return Task.FromResult<IReadOnlyList<ChannelData>>(channelIds.Where(Channels.ContainsKey).Select(id => Channels[id]).ToList());
    }

    public Task<ChannelData> GetChannelAsync(ChannelRef channel, CancellationToken cancellationToken)
    {
        Calls++;
        var match = Channels.Values.FirstOrDefault(c => c.Id == channel.Value || c.CustomUrl == channel.Value)
            ?? throw new YouTubeApiException(YouTubeErrorKind.NotFound, $"No channel {channel.Value}");
        return Task.FromResult(match);
    }

    public Task<VideoBatch> GetVideosAsync(IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        Calls++;
        var found = videoIds.Where(Videos.ContainsKey).Select(id => Videos[id]).ToList();
        return Task.FromResult(new VideoBatch(found, videoIds.Where(id => !Videos.ContainsKey(id)).ToList()));
    }

    public Task<CommentPage> GetCommentThreadsAsync(string videoId, CommentOrder order, string? pageToken, CancellationToken cancellationToken)
    {
        Calls++;
        CommentCalls.Add((videoId, order, pageToken));
        if (CommentsDisabled.Contains(videoId))
        {
            throw new YouTubeApiException(YouTubeErrorKind.Other, "Comments are turned off for this video.", "commentsDisabled");
        }

        var all = Comments.TryGetValue(videoId, out var list) ? list : [];
        var page = pageToken is null ? 1 : int.Parse(pageToken["page".Length..], System.Globalization.CultureInfo.InvariantCulture);
        var threads = all.Skip((page - 1) * CommentPageSize).Take(CommentPageSize).ToList();
        return Task.FromResult(new CommentPage(threads, page * CommentPageSize < all.Count ? $"page{page + 1}" : null));
    }

    public Task<IReadOnlyList<PlaylistVideo>> GetPlaylistVideosAsync(string playlistId, int maxResults, CancellationToken cancellationToken)
    {
        Calls++;
        if (MissingPlaylists.Contains(playlistId))
        {
            throw new YouTubeApiException(YouTubeErrorKind.NotFound, "YouTube playlistItems.list: not found (playlistNotFound).", "playlistNotFound");
        }

        var ids = Playlists.TryGetValue(playlistId, out var list) ? list : [];
        return Task.FromResult<IReadOnlyList<PlaylistVideo>>(ids.Take(maxResults).Select(id => new PlaylistVideo(id, "", Videos[id].PublishedAtUtc)).ToList());
    }
}

internal sealed class FakeSnapshots : ISnapshotStore
{
    public Dictionary<string, List<Observation>> VideoHistory { get; } = new();
    public List<ChannelSnapshot> ChannelHistory { get; } = [];
    public List<VideoData> VideoWrites { get; } = [];
    public List<ChannelData> ChannelWrites { get; } = [];

    public Task<int> AddVideoSnapshotsAsync(IReadOnlyCollection<VideoData> videos, CancellationToken cancellationToken)
    {
        VideoWrites.AddRange(videos);
        return Task.FromResult(videos.Count);
    }

    public Task<int> AddChannelSnapshotsAsync(IReadOnlyCollection<ChannelData> channels, CancellationToken cancellationToken)
    {
        ChannelWrites.AddRange(channels);
        return Task.FromResult(channels.Count);
    }

    public Task<IReadOnlyList<VideoSnapshot>> GetVideoSnapshotsAsync(string youTubeVideoId, DateTimeOffset? sinceUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<VideoSnapshot>>(
            (VideoHistory.TryGetValue(youTubeVideoId, out var history) ? history : [])
                .Where(o => sinceUtc is null || o.AtUtc >= sinceUtc)
                .OrderBy(o => o.AtUtc)
                .Select(o => new VideoSnapshot { ViewCount = o.Views, CapturedAtUtc = o.AtUtc })
                .ToList());

    public Task<IReadOnlyDictionary<string, IReadOnlyList<Observation>>> GetVideoHistoriesAsync(
        IReadOnlyCollection<string> youTubeVideoIds, DateTimeOffset? sinceUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<Observation>>>(
            youTubeVideoIds.Where(VideoHistory.ContainsKey)
                .ToDictionary(id => id, id => (IReadOnlyList<Observation>)VideoHistory[id].Where(o => sinceUtc is null || o.AtUtc >= sinceUtc).ToList()));

    public Task<IReadOnlyList<ChannelSnapshot>> GetChannelSnapshotsAsync(string youTubeChannelId, DateTimeOffset? sinceUtc, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ChannelSnapshot>>(ChannelHistory.Where(s => sinceUtc is null || s.CapturedAtUtc >= sinceUtc).ToList());
}

internal sealed class FakeVideoStore : IVideoStore
{
    public HashSet<string> Tracked { get; } = [];

    /// <summary>Metadata versions per video, oldest first. A video with versions counts as stored (untracked unless in <see cref="Tracked"/>).</summary>
    public Dictionary<string, List<VideoMetadataVersion>> Versions { get; } = new();

    /// <summary>Stored titles per video; a video listed here counts as stored.</summary>
    public Dictionary<string, string> Titles { get; } = new();

    public Task<Video?> FindAsync(string youTubeVideoId, CancellationToken cancellationToken) =>
        Task.FromResult(Tracked.Contains(youTubeVideoId) || Versions.ContainsKey(youTubeVideoId) || Titles.ContainsKey(youTubeVideoId)
            ? new Video { YouTubeVideoId = youTubeVideoId, Title = Titles.GetValueOrDefault(youTubeVideoId, ""), IsTracked = Tracked.Contains(youTubeVideoId) }
            : null);

    public Task<IReadOnlyList<VideoMetadataVersion>> GetVersionsAsync(string youTubeVideoId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<VideoMetadataVersion>>(Versions.TryGetValue(youTubeVideoId, out var list) ? list.OrderBy(v => v.CapturedAtUtc).ToList() : []);

    public Task<bool> SetThumbnailHashAsync(string youTubeVideoId, string url, string hash, string? etag, DateTimeOffset seenAtUtc, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>Every UpsertAsync call: the videos and the tracking source passed.</summary>
    public List<(IReadOnlyCollection<VideoData> Videos, TrackingSource? TrackAs)> Upserts { get; } = [];

    public Task<IReadOnlyList<Video>> UpsertAsync(IReadOnlyCollection<VideoData> videos, TrackingSource? trackAs, CancellationToken cancellationToken)
    {
        Upserts.Add((videos, trackAs));
        return Task.FromResult<IReadOnlyList<Video>>(videos.Select(v => new Video { YouTubeVideoId = v.Id, Title = v.Title }).ToList());
    }

    public Task<bool> SetTrackedAsync(string youTubeVideoId, bool tracked, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<int> UntrackChannelVideosAsync(string youTubeChannelId, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IReadOnlyList<Video>> ListTrackedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    /// <summary>Stored videos per YouTube channel id.</summary>
    public Dictionary<string, List<Video>> ByChannel { get; } = new();

    public Task<IReadOnlyList<Video>> ListByChannelAsync(string youTubeChannelId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Video>>(ByChannel.TryGetValue(youTubeChannelId, out var list) ? list : []);
}

internal sealed class FakeChannelStore : IChannelStore
{
    public HashSet<string> Tracked { get; } = [];

    public Task<Channel?> FindAsync(string youTubeChannelId, CancellationToken cancellationToken) =>
        Task.FromResult(Tracked.Contains(youTubeChannelId) ? new Channel { YouTubeChannelId = youTubeChannelId, Title = "", IsTracked = true } : null);

    public Task<Channel?> FindByHandleAsync(string handle, CancellationToken cancellationToken) => Task.FromResult<Channel?>(null);
    public Task<Channel> UpsertAsync(ChannelData data, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<bool> SetTrackedAsync(string youTubeChannelId, bool tracked, CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<IReadOnlyList<Channel>> ListTrackedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task MarkUploadsCheckedAsync(string youTubeChannelId, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>Returns a scripted result per thumbnail URL (NotModified by default) and records every call.</summary>
internal sealed class FakeThumbnailFetcher : IThumbnailFetcher
{
    private readonly object _gate = new();

    /// <summary>Result for any URL; set per test.</summary>
    public Func<string, ThumbnailFetch> Result { get; set; } = _ => new ThumbnailFetch(true, null, null);

    public List<(string Url, string? ETag)> Calls { get; } = [];

    public Task<ThumbnailFetch> FetchAsync(string url, string? etag, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Calls.Add((url, etag));
        }

        return Task.FromResult(Result(url));
    }
}
