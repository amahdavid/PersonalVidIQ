namespace PersonalVidIQ.Application.DTOs.YouTube;

public enum CommentOrder
{
    Relevance,
    Time,
}

/// <summary>
/// A comment thread (or a reply, which has no replies of its own) from commentThreads.list.
/// No author name is kept. <see cref="IsFromVideoOwner"/> is true when the author is the video's channel.
/// </summary>
public sealed record CommentData(
    string Id,
    string Text,
    long LikeCount,
    int ReplyCount,
    DateTimeOffset PublishedAtUtc,
    bool IsFromVideoOwner,
    IReadOnlyList<CommentData> Replies);

public sealed record CommentPage(IReadOnlyList<CommentData> Threads, string? NextPageToken);
