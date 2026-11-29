using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Infrastructure.Persistence;

namespace PersonalVidIQ.IntegrationTests.Persistence;

public sealed class StudioImportStoreTests(DatabaseFixture db) : IAsyncLifetime
{
    private const string Main = "UCmainmainmainmainmainma";
    private const string Other = "UCotherotherotherotherot";

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await db.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private StudioImportStore Create() => new(db.Factory);

    private static StudioImport Row(string channel, string video, double ctr, DateOnly start, DateOnly end, int importedDaysAgo) => new()
    {
        ChannelId = channel, VideoId = video, Impressions = 1000, CtrPercent = ctr, Views = 50, WatchHours = 2, Subscribers = 1,
        RangeStart = start, RangeEnd = end, ImportedAtUtc = TestData.Now.AddDays(-importedDaysAgo), SourceFileName = "export.zip",
    };

    private static readonly DateOnly S1 = new(2026, 10, 31), E1 = new(2026, 11, 28);

    [Fact]
    public async Task Upsert_on_the_same_key_replaces_the_row()
    {
        var store = Create();
        await store.UpsertAsync([Row(Main, "aaaaaaaaaaa", 4.0, S1, E1, 2)], Ct);
        await store.UpsertAsync([Row(Main, "aaaaaaaaaaa", 6.5, S1, E1, 1)], Ct);

        var latest = await store.LatestForAsync(Main, ["aaaaaaaaaaa"], Ct);

        Assert.Equal(6.5, latest["aaaaaaaaaaa"].CtrPercent);
        await using var ctx = await db.Factory.CreateDbContextAsync(Ct);
        Assert.Equal(1, ctx.StudioImports.Count());
    }

    [Fact]
    public async Task Latest_for_returns_the_most_recently_imported_range_per_video()
    {
        var store = Create();
        await store.UpsertAsync(
        [
            Row(Main, "aaaaaaaaaaa", 4.0, new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 28), 10),
            Row(Main, "aaaaaaaaaaa", 7.0, S1, E1, 1),
            Row(Main, "bbbbbbbbbbb", 3.0, S1, E1, 5),
        ], Ct);

        var latest = await store.LatestForAsync(Main, ["aaaaaaaaaaa", "bbbbbbbbbbb", "ccccccccccc"], Ct);

        Assert.Equal(7.0, latest["aaaaaaaaaaa"].CtrPercent);
        Assert.Equal(S1, latest["aaaaaaaaaaa"].Start);
        Assert.Equal(3.0, latest["bbbbbbbbbbb"].CtrPercent);
        Assert.False(latest.ContainsKey("ccccccccccc"));
    }

    [Fact]
    public async Task Clear_deletes_only_that_channels_rows()
    {
        var store = Create();
        await store.UpsertAsync([Row(Main, "aaaaaaaaaaa", 4.0, S1, E1, 1), Row(Other, "bbbbbbbbbbb", 3.0, S1, E1, 1)], Ct);

        var removed = await store.ClearAsync(Main, Ct);

        Assert.Equal(1, removed);
        Assert.Empty(await store.LatestForAsync(Main, ["aaaaaaaaaaa"], Ct));
        Assert.Single(await store.LatestForAsync(Other, ["bbbbbbbbbbb"], Ct));
    }
}
