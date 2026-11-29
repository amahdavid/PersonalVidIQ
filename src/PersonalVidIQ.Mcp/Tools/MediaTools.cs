using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Mcp.Tools;

[McpServerToolType]
public sealed class MediaTools(ITranscriptService transcripts, IWatchService watcher)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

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

    [McpServerTool(Name = "watch_video", Title = "Watch a video (frames)", ReadOnly = true, OpenWorld = true)]
    [Description("Still frames from a video, returned as images with timestamps and the transcript line at each frame when a transcript is cached. " +
                 "4-20 frames, evenly spaced over the video or a range (endSeconds: 30 to check the hook). " +
                 "Uses yt-dlp and ffmpeg, not the YouTube API: 0 quota units. Doesn't download the whole video.")]
    public Task<CallToolResult> WatchVideo(
        [Description("Video id or URL.")] string video,
        [Description("Number of frames, 4 to 20. Default 10.")] int frames = 10,
        [Description("Start of the range, in seconds.")] double? startSeconds = null,
        [Description("End of the range, in seconds.")] double? endSeconds = null,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(async () =>
        {
            var report = await watcher.WatchAsync(new WatchQuery(video, frames, startSeconds, endSeconds), cancellationToken);
            var content = new List<ContentBlock> { new TextContentBlock { Text = JsonSerializer.Serialize(report, Json) } };
            content.AddRange(report.Frames.Select(f => ImageContentBlock.FromBytes(f.Jpeg, "image/jpeg")));
            return new CallToolResult { Content = content };
        });
}
