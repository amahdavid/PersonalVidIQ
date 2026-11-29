namespace PersonalVidIQ.Application.Media;

public sealed record CaptionTrackInfo(string Language, bool IsAutomatic, bool IsOriginalLanguage);

public sealed record VideoMediaInfo(
    string VideoId,
    string Title,
    double DurationSeconds,
    string? OriginalLanguage,
    bool IsLive,
    string? Availability,
    IReadOnlyList<CaptionTrackInfo> Tracks);

public sealed record FrameImage(double TimestampSeconds, byte[] Jpeg);

public sealed record MediaToolStatus(bool YtDlpFound, string? YtDlpVersion, bool FfmpegFound, string? FfmpegVersion);

public static class MediaSources
{
    /// <summary>The Source string carried by transcript and frame output.</summary>
    public const string YtDlp = "yt-dlp (reads YouTube's player data; not the YouTube Data API)";
}
