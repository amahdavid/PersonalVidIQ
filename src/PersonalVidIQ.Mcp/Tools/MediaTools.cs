using System.ComponentModel;
using ModelContextProtocol.Server;
using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Mcp.Tools;

[McpServerToolType]
public sealed class MediaTools(ITranscriptService transcripts)
{
    [McpServerTool(Name = "get_video_transcript", Title = "Get video transcript", ReadOnly = true, OpenWorld = true)]
    [Description("A video's captions as text (manual captions preferred, else YouTube's auto-generated captions in the video's own language; never machine translations). " +
                 "Long transcripts come back in parts: call again with startSeconds = continueFromSeconds. Uses yt-dlp, not the YouTube API: 0 quota units. Cached for 7 days.")]
    public Task<TranscriptReport> GetVideoTranscript(
        [Description("Video id or URL.")] string video,
        [Description("Preferred caption language code, e.g. en. Defaults to the configured preference.")] string? language = null,
        [Description("Prefix each paragraph with [mm:ss]. Default true.")] bool timestamps = true,
        [Description("Start of the range to return, in seconds.")] double? startSeconds = null,
        [Description("End of the range to return, in seconds.")] double? endSeconds = null,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => transcripts.GetTranscriptAsync(new TranscriptQuery(video, language, timestamps, startSeconds, endSeconds), cancellationToken));
}
