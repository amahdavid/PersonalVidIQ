using PersonalVidIQ.Domain.Entities;
using PersonalVidIQ.Infrastructure.Persistence;

namespace PersonalVidIQ.IntegrationTests.Persistence;

public sealed class ConnectedChannelStoreTests(DatabaseFixture db) : IAsyncLifetime
{
    private const string First = "UCfirstfirstfirstfirstfi";
    private const string Second = "UCsecondsecondsecondseco";
    private const string Third = "UCthirdthirdthirdthirdth";

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await db.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private ConnectedChannelStore Create() => new(db.Factory);

    private static ConnectedChannel Make(string id, string handle, int connectedDaysAgo) => new()
    {
        ChannelId = id,
        Handle = handle,
        Title = "Title " + handle,
        IsDefault = false,
        ConnectedAtUtc = TestData.Now.AddDays(-connectedDaysAgo),
        LastSignedInAtUtc = TestData.Now.AddDays(-1),
    };

    private async Task SeedThreeAsync(ConnectedChannelStore store)
    {
        await store.UpsertAsync(Make(First, "@firstchan", 30), Ct);
        await store.UpsertAsync(Make(Second, "@secondchan", 20), Ct);
        await store.UpsertAsync(Make(Third, "@thirdchan", 10), Ct);
    }

    [Fact]
    public async Task First_upsert_is_default_and_later_ones_are_not()
    {
        var store = Create();
        await SeedThreeAsync(store);

        var all = await store.ListAsync(Ct);

        Assert.Equal([First, Second, Third], all.Select(c => c.ChannelId));
        Assert.Equal(First, Assert.Single(all, c => c.IsDefault).ChannelId);
    }

    [Fact]
    public async Task Upsert_of_a_known_channel_updates_sign_in_and_keeps_default_and_connected_at()
    {
        var store = Create();
        await SeedThreeAsync(store);
        var again = Make(First, "@renamed", 0);
        again.Title = "Renamed";
        again.LastSignedInAtUtc = TestData.Now;

        await store.UpsertAsync(again, Ct);

        var row = await store.FindAsync(First, Ct);
        Assert.NotNull(row);
        Assert.Equal("@renamed", row.Handle);
        Assert.Equal("Renamed", row.Title);
        Assert.Equal(TestData.Now, row.LastSignedInAtUtc);
        Assert.Equal(TestData.Now.AddDays(-30), row.ConnectedAtUtc);
        Assert.True(row.IsDefault);
        Assert.Equal(3, (await store.ListAsync(Ct)).Count);
    }

    [Fact]
    public async Task SetDefault_leaves_exactly_one()
    {
        var store = Create();
        await SeedThreeAsync(store);

        await store.SetDefaultAsync(Third, Ct);
        await store.SetDefaultAsync(Second, Ct);

        var all = await store.ListAsync(Ct);
        Assert.Equal(Second, Assert.Single(all, c => c.IsDefault).ChannelId);
    }

    [Fact]
    public async Task SetDefault_of_an_unknown_channel_throws_and_changes_nothing()
    {
        var store = Create();
        await SeedThreeAsync(store);

        await Assert.ThrowsAsync<PersonalVidIQ.Application.YouTube.YouTubeApiException>(() => store.SetDefaultAsync("UCnobodynobodynobodynobo", Ct));

        Assert.Equal(First, Assert.Single(await store.ListAsync(Ct), c => c.IsDefault).ChannelId);
    }

    [Fact]
    public async Task Removing_the_default_promotes_the_oldest()
    {
        var store = Create();
        await SeedThreeAsync(store);
        await store.SetDefaultAsync(Second, Ct);

        await store.RemoveAsync(Second, Ct);

        var all = await store.ListAsync(Ct);
        Assert.Equal([First, Third], all.Select(c => c.ChannelId));
        Assert.Equal(First, Assert.Single(all, c => c.IsDefault).ChannelId);
    }

    [Fact]
    public async Task Removing_a_non_default_keeps_the_default_and_removing_the_last_leaves_none()
    {
        var store = Create();
        await store.UpsertAsync(Make(First, "@firstchan", 30), Ct);
        await store.UpsertAsync(Make(Second, "@secondchan", 20), Ct);

        await store.RemoveAsync(Second, Ct);
        Assert.Equal(First, Assert.Single(await store.ListAsync(Ct), c => c.IsDefault).ChannelId);

        await store.RemoveAsync(First, Ct);
        Assert.Empty(await store.ListAsync(Ct));
    }

    [Theory]
    [InlineData("@SecondChan")]
    [InlineData("secondchan")]
    [InlineData("  @SECONDCHAN ")]
    [InlineData(Second)]
    public async Task Handle_lookup_is_case_insensitive_with_or_without_at(string input)
    {
        var store = Create();
        await SeedThreeAsync(store);

        var found = await store.FindAsync(input, Ct);

        Assert.Equal(Second, found?.ChannelId);
    }

    [Fact]
    public async Task Find_unknown_returns_null()
    {
        var store = Create();
        await SeedThreeAsync(store);

        Assert.Null(await store.FindAsync("@nobody", Ct));
        Assert.Null(await store.FindAsync(string.Empty, Ct));
    }

    [Fact]
    public async Task Expired_stamp_round_trips()
    {
        var store = Create();
        await SeedThreeAsync(store);
        var expired = Make(First, "@firstchan", 30);
        expired.LastSignedInAtUtc = DateTimeOffset.MinValue;

        await store.UpsertAsync(expired, Ct);

        Assert.Equal(DateTimeOffset.MinValue, (await store.FindAsync(First, Ct))!.LastSignedInAtUtc);
    }
}
