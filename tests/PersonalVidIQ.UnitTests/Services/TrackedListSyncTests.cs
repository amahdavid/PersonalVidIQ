using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using PersonalVidIQ.Application.DTOs.Analysis;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class TrackedListSyncTests : IDisposable
{
    private const string ChannelA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    private const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    private readonly string _dir = Directory.CreateTempSubdirectory("pviq-sync-").FullName;
    private readonly FakeTracking _tracking = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    private string FilePath => Path.Combine(_dir, "nested", "tracked.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private TrackedListSync Create() => new(_tracking, _time);

    [Fact]
    public async Task Export_writes_only_ids_of_tracked_channels_and_manually_tracked_videos()
    {
        _tracking.Channels.AddRange([ChannelA, ChannelB]);
        _tracking.ManualVideos.Add("vvvvvvvvvvv");

        var report = await Create().ExportAsync(FilePath, Ct);

        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath, Ct));
        Assert.Equal("personalvidiq-tracked", json.RootElement.GetProperty("format").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
        Assert.Equal([ChannelA, ChannelB], json.RootElement.GetProperty("channels").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["vvvvvvvvvvv"], json.RootElement.GetProperty("videos").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("Title", await File.ReadAllTextAsync(FilePath, Ct), StringComparison.Ordinal); // ids only, no stats or titles
        Assert.Equal((2, 1), (report.Channels, report.Videos));
    }

    [Fact]
    public async Task Import_tracks_only_what_is_missing_and_never_untracks()
    {
        _tracking.Channels.Add(ChannelA);
        _tracking.ManualVideos.Add("localonly01");
        await WriteAsync([ChannelA, ChannelB], ["vvvvvvvvvvv"]);

        var report = await Create().ImportAsync(FilePath, Ct);

        Assert.Equal([ChannelB], _tracking.TrackedChannelCalls);
        Assert.Equal(["vvvvvvvvvvv"], _tracking.TrackedVideoCalls);
        Assert.Contains("localonly01", _tracking.ManualVideos); // still tracked
        Assert.Equal((1, 1, 1), (report.ChannelsAdded.Count, report.VideosAdded.Count, report.AlreadyTracked));
    }

    [Fact]
    public async Task One_failing_item_is_reported_and_the_rest_still_import()
    {
        _tracking.FailOn.Add(ChannelA);
        await WriteAsync([ChannelA, ChannelB], []);

        var report = await Create().ImportAsync(FilePath, Ct);

        Assert.Equal([ChannelB], report.ChannelsAdded);
        Assert.Contains(report.Failed, f => f.Contains(ChannelA, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invalid_ids_in_the_file_are_skipped_and_reported()
    {
        await WriteAsync(["not-a-channel", ChannelB], ["--exec=bad"]);

        var report = await Create().ImportAsync(FilePath, Ct);

        Assert.Equal([ChannelB], _tracking.TrackedChannelCalls);
        Assert.Empty(_tracking.TrackedVideoCalls);
        Assert.Equal(2, report.Failed.Count);
    }

    [Fact]
    public async Task A_missing_or_foreign_file_is_invalid_input()
    {
        await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(Path.Combine(_dir, "none.json"), Ct));

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, """{"something":"else"}""", Ct);
        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().ImportAsync(FilePath, Ct));
        Assert.Equal(YouTubeErrorKind.InvalidInput, ex.Kind);
    }

    [Fact]
    public async Task Export_then_import_round_trips()
    {
        _tracking.Channels.Add(ChannelA);
        _tracking.ManualVideos.Add("vvvvvvvvvvv");
        await Create().ExportAsync(FilePath, Ct);

        var other = new FakeTracking();
        var report = await new TrackedListSync(other, _time).ImportAsync(FilePath, Ct);

        Assert.Equal([ChannelA], other.TrackedChannelCalls);
        Assert.Equal(["vvvvvvvvvvv"], other.TrackedVideoCalls);
        Assert.Empty(report.Failed);
    }

    private async Task WriteAsync(string[] channels, string[] videos)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(new { format = "personalvidiq-tracked", version = 1, channels, videos }), Ct);
    }

    private sealed class FakeTracking : ITrackingService
    {
        public List<string> Channels { get; } = [];
        public List<string> ManualVideos { get; } = [];
        public List<string> TrackedChannelCalls { get; } = [];
        public List<string> TrackedVideoCalls { get; } = [];
        public HashSet<string> FailOn { get; } = [];

        public Task<TrackedList> ListTrackedAsync(CancellationToken cancellationToken) => Task.FromResult(new TrackedList(
            Channels.Select(id => new TrackedChannelItem(new ChannelRefSummary(id, "Title " + id, null, ""), null, 0, null, DateTimeOffset.UnixEpoch)).ToList(),
            ManualVideos.Select(id => new TrackedVideoItem(id, "Title " + id, null, null, "manual", DateTimeOffset.UnixEpoch)).ToList(),
            ManualVideos.Count,
            []));

        public Task<TrackChannelResult> TrackChannelAsync(string channel, CancellationToken cancellationToken)
        {
            if (FailOn.Contains(channel))
            {
                throw new YouTubeApiException(YouTubeErrorKind.NotFound, "Channel not found.");
            }

            TrackedChannelCalls.Add(channel);
            Channels.Add(channel);
            return Task.FromResult<TrackChannelResult>(null!);
        }

        public Task<TrackVideoResult> TrackVideoAsync(string video, CancellationToken cancellationToken)
        {
            TrackedVideoCalls.Add(video);
            ManualVideos.Add(video);
            return Task.FromResult<TrackVideoResult>(null!);
        }

        public Task<UntrackResult> UntrackChannelAsync(string channel, CancellationToken cancellationToken) => throw new NotSupportedException("import never untracks");
        public Task<UntrackResult> UntrackVideoAsync(string video, CancellationToken cancellationToken) => throw new NotSupportedException("import never untracks");
    }
}
