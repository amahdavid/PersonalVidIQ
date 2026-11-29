using PersonalVidIQ.Application.DTOs.YouTube;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>
/// YouTube Data API v3 calls made with a channel's sign-in (an <c>Authorization: Bearer</c> access token, no API key).
/// Same quota costs and ledger as <see cref="IYouTubeDataClient"/>. The access token is never logged or put in a message.
/// </summary>
public interface IOwnChannelDataClient
{
    /// <summary>channels.list?part=snippet&amp;mine=true (1 unit): the channel the token belongs to. NotFound when the account has none.</summary>
    Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>
    /// The channel's latest uploads, newest first, including private and unlisted videos (playlistItems.list, 1 unit
    /// per page of 50). Gets its own access token for the channel; a 401 refreshes the token once and retries.
    /// </summary>
    Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken);

    /// <summary>
    /// videos.list with parts snippet, contentDetails, statistics and status (1 unit per 50 ids), so each video carries
    /// its <see cref="VideoData.PrivacyStatus"/>.
    /// </summary>
    Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken);
}
