using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.Application.Interfaces;

/// <summary>Runs yt-dlp and ffmpeg. Not the YouTube Data API; costs no quota.</summary>
public interface IMediaToolRunner
{
    Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken cancellationToken);

    /// <summary>Downloads one caption track as json3 and returns the file's text.</summary>
    Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken cancellationToken);

    Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken cancellationToken);

    Task<MediaToolStatus> GetStatusAsync(CancellationToken cancellationToken);
}
