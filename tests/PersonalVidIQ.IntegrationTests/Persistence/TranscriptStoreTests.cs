using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Infrastructure.Persistence;

namespace PersonalVidIQ.IntegrationTests.Persistence;

public sealed class TranscriptStoreTests(DatabaseFixture db) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(TestData.Now);

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await db.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private TranscriptStore Create() =>
        new(db.Factory, Options.Create(new MediaOptions { PreferredCaptionLanguages = ["en"] }), _time);

    private Transcript Make(string language, DateTimeOffset fetched, string segments = "[{\"startSeconds\":0,\"durationSeconds\":1,\"text\":\"hi\"}]") => new()
    {
        VideoId = "aaaaaaaaaaa",
        Language = language,
        Kind = "manual",
        Title = "T",
        DurationSeconds = 12.5,
        OtherLanguages = ["es", "fr"],
        Note = "n",
        SegmentsJson = segments,
        FetchedAtUtc = fetched,
    };

    [Fact]
    public async Task Round_trips_and_overwrites_the_same_video_and_language()
    {
        var store = Create();
        await store.SaveAsync(Make("en", TestData.Now), Ct);
        await store.SaveAsync(Make("en", TestData.Now, "[]"), Ct);

        var found = await store.GetFreshAsync("aaaaaaaaaaa", "en", Ct);

        Assert.NotNull(found);
        Assert.Equal("[]", found.SegmentsJson);
        Assert.Equal(["es", "fr"], found.OtherLanguages);
        Assert.Equal(12.5, found.DurationSeconds);
        Assert.Equal("n", found.Note);
        Assert.Null(await store.GetFreshAsync("aaaaaaaaaaa", "es", Ct));
    }

    [Fact]
    public async Task Fresh_means_within_the_cache_days_and_latest_picks_the_newest_language()
    {
        var store = Create();
        await store.SaveAsync(Make("en", TestData.Now.AddDays(-8)), Ct);
        await store.SaveAsync(Make("es", TestData.Now.AddDays(-2)), Ct);
        await store.SaveAsync(Make("de", TestData.Now.AddDays(-1)), Ct);

        Assert.Null(await store.GetFreshAsync("aaaaaaaaaaa", "en", Ct));
        Assert.Equal("de", (await store.GetLatestAsync("aaaaaaaaaaa", Ct))!.Language);
        Assert.Null(await store.GetLatestAsync("bbbbbbbbbbb", Ct));
    }
}
