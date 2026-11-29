using System.ComponentModel;
using ModelContextProtocol.Server;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;

namespace PersonalVidIQ.Mcp.Tools;

[McpServerToolType]
public sealed class CommentTools(ICommentService comments)
{
    [McpServerTool(Name = "get_video_comments", Title = "Get video comments", ReadOnly = true, OpenWorld = true)]
    [Description("Top comments for 1-10 videos (up to 100 each, 300 in total), with likes, reply counts and question-like comments flagged (a simple heuristic). " +
                 "Replies optional (up to 5 per comment). Not stored. 1 quota unit per 100 comments per video, plus 1 for the video lookup.")]
    public Task<CommentReport> GetVideoComments(
        [Description("Video ids or URLs, 1 to 10.")] string[] videos,
        [Description("Most top-level comments to read per video. Default 40; more than 100 reads extra pages (1 unit each), and the 300 total still applies.")] int maxPerVideo = 40,
        [Description("relevance (YouTube's ranking, default) or time (newest first).")] string order = "relevance",
        [Description("Include replies (up to 5 per comment). They count towards the 300 total. Default false.")] bool includeReplies = false,
        CancellationToken cancellationToken = default) =>
        ToolGuard.Run(() => comments.GetCommentsAsync(
            new CommentQuery(videos, maxPerVideo, ToolGuard.ParseEnum(order, CommentOrder.Relevance, "order"), includeReplies),
            cancellationToken));
}
