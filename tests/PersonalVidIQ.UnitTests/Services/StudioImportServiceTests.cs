using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.Analytics;
using PersonalVidIQ.Application.DTOs.YouTube;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class StudioImportServiceTests : IDisposable
{
    private const string ChannelId = "UCmainmainmainmainmainma";
    private static readonly DateOnly S = new(2026, 10, 31), E = new(2026, 11, 28);

    private readonly string _home = Directory.CreateTempSubdirectory("pviq-home-").FullName;
    private readonly FakeReader _reader = new();
    private readonly FakeStore _store = new();
    private readonly FakeData _data = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private StudioImportService Create() => new(new FakeAuth(), _data, _reader, _store, _time, _home);

    private string File(string name, int bytes = 10)
    {
        var path = Path.Combine(_home, name);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static StudioRow Total() => new(null, null, 1000, 5.0, 50, 2, 1, IsTotal: true);

    private static StudioRow ForVideo(string id) => new(id, $"Title {id}", 500, 4.0, 20, 1, 0, IsTotal: false);

    [Fact]
    public async Task Rows_with_video_ids_are_imported_per_video_and_the_total_row_is_skipped()
    {
        _reader.Export = new StudioExport([Total(), ForVideo("aaaaaaaaaaa"), ForVideo("bbbbbbbbbbb")], S, E, "My Channel", []);

        var report = await Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct);

        Assert.Equal(["aaaaaaaaaaa", "bbbbbbbbbbb"], _store.Saved.Select(r => r.VideoId));
        Assert.All(_store.Saved, r => Assert.Equal((S, E, ChannelId), (r.RangeStart, r.RangeEnd, r.ChannelId)));
        Assert.Equal(2, report.Imported);
        Assert.Equal(0, _data.UploadCalls);
    }

    [Fact]
    public async Task A_total_only_export_with_a_video_given_is_imported_for_that_video()
    {
        _reader.Export = new StudioExport([Total()], S, E, "Some title", []);

        await Create().ImportAsync(File("Content.zip"), null, "https://youtu.be/vvvvvvvvvvv", null, null, Ct);

        var row = Assert.Single(_store.Saved);
        Assert.Equal("vvvvvvvvvvv", row.VideoId);
        Assert.Equal(5.0, row.CtrPercent);
    }

    [Fact]
    public async Task A_total_only_export_matches_the_title_from_the_file_name_against_uploads()
    {
        _reader.Export = new StudioExport([Total()], S, E, "  my GREAT video ", []);
        _data.Uploads.AddRange([new PlaylistVideo("vvvvvvvvvvv", "My great video", null), new PlaylistVideo("wwwwwwwwwww", "Another", null)]);

        await Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct);

        Assert.Equal("vvvvvvvvvvv", Assert.Single(_store.Saved).VideoId);
    }

    [Theory]
    [InlineData("No match")]
    [InlineData("Twice")]
    public async Task A_total_only_export_without_exactly_one_title_match_asks_for_the_video(string name)
    {
        _reader.Export = new StudioExport([Total()], S, E, name, []);
        _data.Uploads.AddRange([new PlaylistVideo("vvvvvvvvvvv", "Twice", null), new PlaylistVideo("wwwwwwwwwww", "Twice", null)]);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("video", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task No_date_range_from_the_file_or_the_call_is_refused()
    {
        _reader.Export = new StudioExport([ForVideo("aaaaaaaaaaa")], null, null, null, []);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("Table data.csv"), null, null, null, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("startDate", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dates_given_in_the_call_are_used_when_the_file_has_none()
    {
        _reader.Export = new StudioExport([ForVideo("aaaaaaaaaaa")], null, null, null, []);

        await Create().ImportAsync(File("Table data.csv"), null, null, S, E, Ct);

        Assert.Equal((S, E), (Assert.Single(_store.Saved).RangeStart, _store.Saved[0].RangeEnd));
    }

    [Fact]
    public async Task Paths_outside_home_wrong_types_and_big_files_are_refused_before_reading()
    {
        var outside = Path.Combine(Path.GetTempPath(), $"outside-{Guid.NewGuid():N}.csv");
        System.IO.File.WriteAllBytes(outside, [1]);
        try
        {
            await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(outside, null, null, S, E, Ct));
            await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("notes.txt"), null, null, S, E, Ct));
            await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("big.csv", 10 * 1024 * 1024 + 1), null, null, S, E, Ct));
            await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(Path.Combine(_home, "missing.zip"), null, null, S, E, Ct));
            Assert.Equal(0, _reader.Reads);
        }
        finally
        {
            System.IO.File.Delete(outside);
        }
    }

    [Fact]
    public async Task Clear_removes_the_channels_imports()
    {
        var removed = await Create().ClearAsync(null, Ct);

        Assert.Equal(ChannelId, _store.ClearedChannel);
        Assert.Equal(3, removed);
    }

    [Fact]
    public async Task A_channel_wide_export_from_another_connected_channel_is_refused_and_names_it()
    {
        _reader.Export = new StudioExport([Total(), ForVideo("aaaaaaaaaaa")], S, E, "other channel", []);

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("@other", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_store.Saved);
    }

    [Fact]
    public async Task A_channel_wide_export_whose_name_matches_no_connected_channel_is_imported_with_a_note()
    {
        _reader.Export = new StudioExport([Total(), ForVideo("aaaaaaaaaaa")], S, E, "Renamed Channel", []);

        var report = await Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct);

        Assert.Single(_store.Saved);
        Assert.Contains(report.Notes, n => n.Contains("Renamed Channel", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("io")]
    [InlineData("access")]
    [InlineData("zip")]
    public async Task File_errors_become_a_readable_invalid_input(string kind)
    {
        _reader.Throws = kind switch
        {
            "io" => new IOException("disk"),
            "access" => new UnauthorizedAccessException("denied"),
            _ => new System.IO.InvalidDataException("bad zip"),
        };

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(File("Content.zip"), null, null, null, null, Ct));

        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
        Assert.Contains("read", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_impossible_date_in_the_file_name_gives_no_range_instead_of_throwing()
    {
        var (start, end, _) = StudioExportReader.ParseName("Content 2026-02-30_2026-03-05 Something");

        Assert.Null(start);
        Assert.Null(end);
    }

    private sealed class FakeReader : IStudioExportReader
    {
        public StudioExport Export { get; set; } = new([], null, null, null, []);
        public int Reads { get; private set; }

        public Exception? Throws { get; set; }

        public StudioExport Read(string path)
        {
            Reads++;
            return Throws is { } error ? throw error : Export;
        }
    }

    private sealed class FakeStore : IStudioImportStore
    {
        public List<StudioImport> Saved { get; } = [];
        public string? ClearedChannel { get; private set; }

        public Task<IReadOnlyDictionary<string, StudioCtr>> LatestForAsync(string channelId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<int> UpsertAsync(IReadOnlyCollection<StudioImport> rows, CancellationToken cancellationToken)
        {
            Saved.AddRange(rows);
            return Task.FromResult(rows.Count);
        }

        public Task<int> ClearAsync(string channelId, CancellationToken cancellationToken)
        {
            ClearedChannel = channelId;
            return Task.FromResult(3);
        }
    }

    private sealed class FakeData : IOwnChannelDataClient
    {
        public List<PlaylistVideo> Uploads { get; } = [];
        public int UploadCalls { get; private set; }

        public Task<ChannelData> GetMineAsync(string accessToken, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<PlaylistVideo>> GetUploadsAsync(string channelId, int max, CancellationToken cancellationToken)
        {
            UploadCalls++;
            return Task.FromResult<IReadOnlyList<PlaylistVideo>>(Uploads);
        }

        public Task<VideoBatch> GetVideosAsync(string channelId, IReadOnlyCollection<string> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeAuth : IOwnChannelAuth
    {
        public Task<OwnChannel> ResolveAsync(string? channel, CancellationToken cancellationToken) =>
            Task.FromResult(new OwnChannel(ChannelId, "@main", "Main", true, SignInState.Ok, null));

        public Task<string> GetAccessTokenAsync(string channelId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void InvalidateAccessToken(string channelId) => throw new NotSupportedException();
        public Task<IReadOnlyList<OwnChannel>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<OwnChannel>>(
        [
            new OwnChannel(ChannelId, "@main", "Main", true, SignInState.Ok, null),
            new OwnChannel("UCotherotherotherotherot", "@other", "Other Channel", false, SignInState.Ok, null),
        ]);
    }
}
