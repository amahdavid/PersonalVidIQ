using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class ChangeHistoryServiceTests
{
    private const string Id = "aaaaaaaaaaa";
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private const string ThumbUrl = "https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg";

    private readonly FakeVideoStore _videos = new();
    private readonly FakeSnapshots _snapshots = new();
    private readonly FakeTimeProvider _time = new(T0.AddDays(5));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ChangeHistoryService Create() => new(_videos, _snapshots, Options.Create(new DataCollectionOptions()), _time);

    private static VideoMetadataVersion Version(double day, string title, string? hash = "h1", string description = "desc") => new()
    {
        Title = title,
        DescriptionHash = MetadataChangeDetector.HashText(description),
        TagsHash = MetadataChangeDetector.HashTags(["a"]),
        ThumbnailUrl = ThumbUrl,
        ThumbnailHash = hash,
        CapturedAtUtc = T0.AddDays(day),
    };

    [Fact]
    public async Task Unstored_video_has_no_history_yet()
    {
        var report = await Create().GetHistoryAsync(Id, Ct);

        Assert.Equal(Id, report.VideoId);
        Assert.Empty(report.Changes);
        Assert.Null(report.HistoryStartsUtc);
        Assert.Contains("no history yet; track it with track_video", report.Notes);
    }

    [Fact]
    public async Task Untracked_video_with_only_a_baseline_says_no_changes_since_history_starts()
    {
        _videos.Versions[Id] = [Version(0, "Title")];

        var report = await Create().GetHistoryAsync(Id, Ct);

        Assert.False(report.IsTracked);
        Assert.Empty(report.Changes);
        Assert.NotNull(report.HistoryStartsUtc);
        Assert.Contains($"No changes seen since {report.HistoryStartsUtc:u}; track it with track_video to catch thumbnail changes.", report.Notes);
        Assert.DoesNotContain("no history yet; track it with track_video", report.Notes);
    }

    [Fact]
    public async Task Invalid_video_is_rejected()
    {
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().GetHistoryAsync("--exec=rm", Ct));
        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
    }

    [Fact]
    public async Task Title_change_lists_old_and_new_titles_with_views_per_day_before_and_after()
    {
        _videos.Tracked.Add(Id);
        _videos.Versions[Id] = [Version(0, "Old title"), Version(3, "New title")];
        _snapshots.VideoHistory[Id] =
        [
            new(T0, 1_000), new(T0.AddDays(1), 2_000), new(T0.AddDays(2), 3_000),
            new(T0.AddDays(3), 5_000), new(T0.AddDays(4), 9_000),
        ];

        var report = await Create().GetHistoryAsync(Id, Ct);

        Assert.True(report.IsTracked);
        Assert.Equal("New title", report.Title);
        Assert.Equal(T0, report.HistoryStartsUtc);
        var change = Assert.Single(report.Changes);
        Assert.Equal(["title"], change.Changed);
        Assert.Equal(T0.AddDays(3), change.SeenAtUtc);
        Assert.Equal("Old title", change.Title!.Old);
        Assert.Equal("New title", change.Title.New);
        Assert.Null(change.Thumbnail);
        Assert.Equal(1_000, change.ViewsPerDayBefore!.Value);
        Assert.Equal(4_000, change.ViewsPerDayAfter!.Value);
    }

    [Fact]
    public async Task Thumbnail_change_shows_url_and_image_changed_and_description_only_a_flag()
    {
        _videos.Tracked.Add(Id);
        _videos.Versions[Id] = [Version(0, "T"), Version(2, "T", hash: "h2"), Version(4, "T", hash: "h2", description: "edited")];

        var report = await Create().GetHistoryAsync(Id, Ct);

        Assert.Equal(2, report.Changes.Count);
        var thumb = report.Changes[0];
        Assert.Equal(["thumbnail"], thumb.Changed);
        Assert.Equal(ThumbUrl, thumb.Thumbnail!.NewUrl);
        Assert.Equal("image changed", thumb.Thumbnail.Detail);
        Assert.NotNull(thumb.ViewsPerDayBefore); // unavailable without snapshots, but still reported
        Assert.Null(thumb.ViewsPerDayBefore.Value);

        var description = report.Changes[1];
        Assert.Equal(["description"], description.Changed);
        Assert.True(description.DescriptionChanged);
        Assert.False(description.TagsChanged);
        Assert.Null(description.Title);
        Assert.Null(description.ViewsPerDayBefore); // only for title or thumbnail changes
    }
}
