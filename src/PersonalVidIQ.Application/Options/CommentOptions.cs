using System.ComponentModel.DataAnnotations;

namespace PersonalVidIQ.Application.Options;

/// <summary>Settings for get_video_comments.</summary>
public sealed class CommentOptions
{
    public const string SectionName = "Comments";

    /// <summary>Most comments (threads plus included replies) returned by one call, across all requested videos.</summary>
    [Range(1, 1000)]
    public int MaxTotalComments { get; set; } = 300;

    [Range(50, 5000)]
    public int MaxCommentChars { get; set; } = 600;

    /// <summary>Words that start a question. The English defaults live in appsettings.json, not in code: the config binder appends to any non-empty default array, so a code default would turn an override into defaults plus the override.</summary>
    [MinLength(1)]
    public string[] QuestionWords { get; set; } = [];
}
