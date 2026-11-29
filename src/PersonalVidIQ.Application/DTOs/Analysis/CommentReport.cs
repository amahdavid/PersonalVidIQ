using PersonalVidIQ.Application.Analytics;

namespace PersonalVidIQ.Application.DTOs.Analysis;

public sealed record CommentView(
    string Id,
    string Text,
    bool TextTruncated,
    long LikeCount,
    int ReplyCount,
    DateTimeOffset PublishedAtUtc,
    bool IsFromVideoOwner,
    bool LooksLikeQuestion,
    IReadOnlyList<CommentView> Replies);

public sealed record VideoComments(
    string VideoId,
    string? Title,
    bool Available,
    string? UnavailableReason,
    long? CommentCountFromApi,
    int ThreadsFetched,
    int CommentsFetched,
    int QuestionsFlagged,
    CalculatedMetric QuestionShare,
    IReadOnlyList<CommentView> TopByLikes,
    IReadOnlyList<CommentView> Comments);

public sealed record CutShortVideo(string VideoId, int ThreadsRequested, int ThreadsFetched, int ThreadsNotFetched);

public sealed record CommentReport(
    string Order,
    int TotalCommentsFetched,
    int TotalCommentCap,
    IReadOnlyList<VideoComments> Videos,
    IReadOnlyList<CutShortVideo> CutShort,
    IReadOnlyList<string> Notes,
    string Source = "YouTube Data API v3 (commentThreads.list, videos.list)");
