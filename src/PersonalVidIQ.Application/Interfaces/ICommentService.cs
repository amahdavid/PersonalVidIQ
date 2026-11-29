using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.DTOs.YouTube;

namespace PersonalVidIQ.Application.Interfaces;

public sealed record CommentQuery(IReadOnlyList<string> Videos, int MaxPerVideo, CommentOrder Order, bool IncludeReplies);

public interface ICommentService
{
    Task<CommentReport> GetCommentsAsync(CommentQuery query, CancellationToken cancellationToken);
}
