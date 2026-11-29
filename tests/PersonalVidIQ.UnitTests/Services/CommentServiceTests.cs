using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class CommentServiceTests
{
    private const string A = "aaaaaaaaaaa";
    private const string B = "bbbbbbbbbbb";
    private const string C = "ccccccccccc";

    private readonly FakeYouTube _youtube = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CommentService Create(CommentOptions? options = null) => new(
        _youtube,
        Options.Create(options ?? new CommentOptions { QuestionWords = ["how", "what", "why", "is"] }));

    private void AddVideo(string id, long? commentCount = null) =>
        _youtube.Videos[id] = new VideoData(id, "UC" + id, "Chan", "Title " + id, "", null, null, null, [], null, null, 100, 10, commentCount, DateTimeOffset.UtcNow);

    private static CommentData Thread(int i, int likes = 0, int replies = 0, string? text = null) => new(
        $"t{i}", text ?? $"Comment number {i}", likes, replies, DateTimeOffset.UnixEpoch.AddDays(i), false,
        Enumerable.Range(0, replies).Select(j => new CommentData($"t{i}r{j}", $"Reply {j}", 0, 0, DateTimeOffset.UnixEpoch, false, [])).ToList());

    private void AddThreads(string id, int count, int replies = 0, Func<int, int>? likes = null)
    {
        AddVideo(id, count);
        _youtube.Comments[id] = Enumerable.Range(0, count).Select(i => Thread(i, likes?.Invoke(i) ?? 0, replies)).ToList();
    }

    private static CommentQuery Query(string[] videos, int max = 40, bool replies = false, CommentOrder order = CommentOrder.Relevance) =>
        new(videos, max, order, replies);

    [Fact]
    public async Task Stops_paging_at_maxPerVideo()
    {
        _youtube.CommentPageSize = 60;
        AddThreads(A, 250);

        var report = await Create().GetCommentsAsync(Query([A], max: 100), Ct);

        Assert.Equal(2, _youtube.CommentCalls.Count);
        Assert.Equal(100, report.Videos[0].ThreadsFetched);
        Assert.Empty(report.CutShort);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(500, 100)]
    public async Task MaxPerVideo_is_clamped_to_1_to_100_with_a_note(int requested, int used)
    {
        AddThreads(A, 250);

        var report = await Create().GetCommentsAsync(Query([A], max: requested), Ct);

        Assert.Equal(used, report.Videos[0].ThreadsFetched);
        Assert.Contains(report.Notes, n => n.Contains("allowed range 1-100", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Default_40_needs_one_page_and_passes_the_order()
    {
        AddThreads(A, 250);

        var report = await Create().GetCommentsAsync(Query([A], order: CommentOrder.Time), Ct);

        var call = Assert.Single(_youtube.CommentCalls);
        Assert.Equal(CommentOrder.Time, call.Order);
        Assert.Equal(40, report.Videos[0].ThreadsFetched);
        Assert.Equal(1, _youtube.Calls - 1); // one videos.list is the other call
    }

    [Fact]
    public async Task Caps_total_at_300_including_replies_and_reports_what_was_cut()
    {
        AddThreads(A, 100, replies: 1);
        AddThreads(B, 100, replies: 1);
        AddThreads(C, 100, replies: 1);

        var report = await Create().GetCommentsAsync(Query([A, B, C], max: 100, replies: true), Ct);

        Assert.Equal(300, report.TotalCommentsFetched);
        Assert.Equal(200, report.Videos[0].CommentsFetched);
        Assert.Equal(100, report.Videos[1].CommentsFetched);
        Assert.Equal(50, report.Videos[1].ThreadsFetched);
        Assert.Equal(0, report.Videos[2].CommentsFetched);
        Assert.All(report.Videos, v => Assert.True(v.Available));
        Assert.Collection(
            report.CutShort,
            b => { Assert.Equal(B, b.VideoId); Assert.Equal(100, b.ThreadsRequested); Assert.Equal(50, b.ThreadsFetched); Assert.Equal(50, b.ThreadsNotFetched); },
            c => { Assert.Equal(C, c.VideoId); Assert.Equal(0, c.ThreadsFetched); Assert.Equal(100, c.ThreadsNotFetched); });
        Assert.DoesNotContain(_youtube.CommentCalls, call => call.VideoId == C);
    }

    [Fact]
    public async Task Replies_are_left_out_and_not_counted_unless_asked_for()
    {
        AddThreads(A, 10, replies: 2);

        var without = await Create().GetCommentsAsync(Query([A], replies: false), Ct);
        var with = await Create().GetCommentsAsync(Query([A], replies: true), Ct);

        Assert.Equal(10, without.TotalCommentsFetched);
        Assert.All(without.Videos[0].Comments, c => Assert.Empty(c.Replies));
        Assert.Equal(30, with.TotalCommentsFetched);
        Assert.Equal(2, with.Videos[0].Comments[0].Replies.Count);
        Assert.Equal(2, with.Videos[0].Comments[0].ReplyCount);
    }

    [Fact]
    public async Task Truncates_text_at_600_chars_and_marks_it()
    {
        AddVideo(A);
        _youtube.Comments[A] = [Thread(0, text: new string('x', 650)), Thread(1, text: new string('y', 600))];

        var report = await Create().GetCommentsAsync(Query([A]), Ct);

        var longComment = report.Videos[0].Comments[0];
        Assert.True(longComment.TextTruncated);
        Assert.StartsWith(new string('x', 600), longComment.Text, StringComparison.Ordinal);
        Assert.EndsWith("[truncated]", longComment.Text, StringComparison.Ordinal);
        Assert.True(longComment.Text.Length < 650);
        var exact = report.Videos[0].Comments[1];
        Assert.False(exact.TextTruncated);
        Assert.Equal(600, exact.Text.Length);
    }

    [Fact]
    public async Task Disabled_video_is_unavailable_others_return()
    {
        AddThreads(A, 5);
        AddThreads(B, 5);
        AddThreads(C, 5);
        _youtube.CommentsDisabled.Add(B);

        var report = await Create().GetCommentsAsync(Query([A, B, C]), Ct);

        Assert.Equal([A, B, C], report.Videos.Select(v => v.VideoId));
        Assert.True(report.Videos[0].Available);
        Assert.False(report.Videos[1].Available);
        Assert.Contains("turned off", report.Videos[1].UnavailableReason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(report.Videos[1].Comments);
        Assert.True(report.Videos[2].Available);
        Assert.Equal(5, report.Videos[2].ThreadsFetched);
        Assert.Equal(10, report.TotalCommentsFetched);
    }

    [Fact]
    public async Task Unknown_video_is_unavailable_others_return()
    {
        AddThreads(A, 3);

        var report = await Create().GetCommentsAsync(Query([A, B]), Ct);

        Assert.True(report.Videos[0].Available);
        Assert.False(report.Videos[1].Available);
        Assert.Contains("not found", report.Videos[1].UnavailableReason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_youtube.CommentCalls, call => call.VideoId == B);
    }

    [Fact]
    public async Task Looks_up_all_videos_in_one_call()
    {
        AddThreads(A, 1);
        AddThreads(B, 1);

        await Create().GetCommentsAsync(Query([A, B]), Ct);

        Assert.Equal(1 + 2, _youtube.Calls); // one videos.list + one commentThreads per video
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    public async Task Rejects_zero_or_more_than_10_videos(int count)
    {
        var ids = Enumerable.Range(0, count).Select(i => $"vid{i:D8}").ToArray();

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetCommentsAsync(Query(ids), Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Equal(0, _youtube.Calls);
    }

    [Fact]
    public async Task Summary_has_question_share_and_top_10_by_likes()
    {
        AddVideo(A, 20);
        _youtube.Comments[A] = Enumerable.Range(0, 20)
            .Select(i => Thread(i, likes: i, text: i < 5 ? $"How do you do number {i}" : $"Nice number {i}"))
            .ToList();

        var report = await Create().GetCommentsAsync(Query([A], max: 20), Ct);

        var video = report.Videos[0];
        Assert.Equal(5, video.QuestionsFlagged);
        Assert.Equal(0.25, video.QuestionShare.Value);
        Assert.Equal(20, video.QuestionShare.SampleSize);
        Assert.Equal(20, video.CommentCountFromApi);
        Assert.Equal(10, video.TopByLikes.Count);
        Assert.Equal(Enumerable.Range(10, 10).Reverse().Select(i => $"t{i}"), video.TopByLikes.Select(c => c.Id));
        Assert.True(video.Comments[0].LooksLikeQuestion);
        Assert.False(video.Comments[10].LooksLikeQuestion);
    }

    [Fact]
    public async Task Question_share_is_null_when_nothing_was_fetched()
    {
        AddVideo(A);

        var report = await Create().GetCommentsAsync(Query([A]), Ct);

        Assert.Null(report.Videos[0].QuestionShare.Value);
    }
}
