using System.ComponentModel.DataAnnotations;

namespace PersonalVidIQ.Application.Options;

/// <summary>Settings for the yt-dlp and ffmpeg based tools (transcripts and frames).</summary>
public sealed class MediaOptions
{
    public const string SectionName = "Media";

    [Required]
    public string YtDlpPath { get; set; } = "/opt/homebrew/bin/yt-dlp";

    [Required]
    public string FfmpegPath { get; set; } = "/opt/homebrew/bin/ffmpeg";

    [Range(5, 600)]
    public int TranscriptTimeoutSeconds { get; set; } = 60;

    [Range(10, 1800)]
    public int WatchTimeoutSeconds { get; set; } = 180;

    [Range(1, 60)]
    public int MaxFrames { get; set; } = 20;

    [Range(160, 1920)]
    public int FrameWidth { get; set; } = 640;

    [Range(1000, 1_000_000)]
    public int MaxTranscriptChars { get; set; } = 60_000;

    [Range(0, 7)]
    public int TranscriptCacheDays { get; set; } = 7;

    /// <summary>Caption languages to prefer, in order. The default ("en") lives in appsettings.json, not in code: the config binder appends to any non-empty default, array or list, so a code default would turn an override of ["es"] into ["en","es"]. Configuration layers merge by index, so an override of index 0 replaces it. Nothing is translated; see get_video_transcript.</summary>
    [MinLength(1)]
    public string[] PreferredCaptionLanguages { get; set; } = [];
}
