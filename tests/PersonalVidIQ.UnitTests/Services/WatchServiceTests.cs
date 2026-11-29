using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using PersonalVidIQ.Application.DTOs.Media;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Media;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Mcp.Tools;

namespace PersonalVidIQ.UnitTests.Services;

public sealed class WatchServiceTests
{
    private const string VideoId = "dQw4w9WgXcQ";
    private readonly FakeRunner _runner = new();
    private readonly FakeTranscripts _transcripts = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WatchService Create() => new(_runner, _transcripts, Options.Create(new MediaOptions { PreferredCaptionLanguages = ["en"] }));

    private static WatchQuery Query(int frames = 4, double? start = null, double? end = null) => new(VideoId, frames, start, end);

    [Fact]
    public async Task Attaches_the_cached_transcript_paragraph_at_each_frame()
    {
        _transcripts.Segments =
        [
            new CaptionSegment(0, 5, "intro line"),
            new CaptionSegment(5, 5, "second line"),
            new CaptionSegment(100, 5, "much later"),
        ];

        var report = await Create().WatchAsync(Query(4, 0, 40), Ct);

        Assert.Equal(4, report.Frames.Count);
        Assert.Equal("intro line second line", report.Frames[0].TranscriptExcerpt);
        Assert.Null(report.Frames[3].TranscriptExcerpt);
        Assert.Equal("00:05", report.Frames[0].Timestamp);
        Assert.DoesNotContain(report.Notes, n => n.Contains("No cached transcript", StringComparison.Ordinal));
        Assert.Equal(MediaSources.YtDlp, report.Source);
    }

    [Fact]
    public async Task Without_cached_transcript_excerpt_is_null_and_note_says_so()
    {
        var report = await Create().WatchAsync(Query(), Ct);

        Assert.All(report.Frames, f => Assert.Null(f.TranscriptExcerpt));
        Assert.Contains("No cached transcript; call get_video_transcript first to see what's said at each frame", report.Notes);
    }

    [Fact]
    public async Task Live_video_is_unavailable()
    {
        _runner.Info = _runner.Info with { IsLive = true };

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().WatchAsync(Query(), Ct));

        Assert.Equal(YouTubeErrorKind.VideoUnavailable, ex.Kind);
        Assert.Equal(0, _runner.FrameCalls);
    }

    [Fact]
    public async Task Notes_list_timestamps_that_could_not_be_extracted()
    {
        _runner.Drop = 1;

        var report = await Create().WatchAsync(Query(), Ct);

        Assert.Equal(3, report.Frames.Count);
        Assert.Contains(report.Notes, n => n.Contains("could not be extracted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_frames_at_all_is_a_media_tool_failure()
    {
        _runner.Drop = 99;

        var ex = await Assert.ThrowsAsync<YouTubeApiException>(() => Create().WatchAsync(Query(), Ct));

        Assert.Equal(YouTubeErrorKind.MediaToolFailed, ex.Kind);
    }

    [Fact]
    public async Task Tool_returns_one_text_block_then_one_jpeg_image_per_frame()
    {
        var tools = new MediaTools(_transcripts.AsService(), Create());

        var result = await tools.WatchVideo(VideoId, 4, cancellationToken: Ct);

        Assert.Equal(5, result.Content.Count);
        var text = Assert.IsType<TextContentBlock>(result.Content[0]);
        Assert.Contains(VideoId, text.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("jpeg\":", text.Text, StringComparison.OrdinalIgnoreCase);
        var images = result.Content.Skip(1).Cast<ImageContentBlock>().ToList();
        Assert.Equal(4, images.Count);
        Assert.All(images, i => Assert.Equal("image/jpeg", i.MimeType));
        Assert.Equal(new byte[] { 1, 2, 3 }, images[0].DecodedData.ToArray());
    }

    private sealed class FakeTranscripts : ITranscriptService
    {
        public IReadOnlyList<CaptionSegment>? Segments { get; set; }

        public Task<TranscriptReport> GetTranscriptAsync(TranscriptQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CaptionSegment>?> GetCachedSegmentsAsync(string videoId, CancellationToken cancellationToken) =>
            Task.FromResult(Segments);

        public ITranscriptService AsService() => this;
    }

    private sealed class FakeRunner : IMediaToolRunner
    {
        public VideoMediaInfo Info { get; set; } = new(VideoId, "A title", 1000, "en", false, "public", []);
        public int Drop { get; set; }
        public int FrameCalls { get; private set; }

        public Task<VideoMediaInfo> GetInfoAsync(string videoId, CancellationToken cancellationToken) => Task.FromResult(Info);

        public Task<string> DownloadCaptionJson3Async(string videoId, CaptionTrackInfo track, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<FrameImage>> GetFramesAsync(string videoId, IReadOnlyList<double> timestamps, CancellationToken cancellationToken)
        {
            FrameCalls++;
            IReadOnlyList<FrameImage> frames = timestamps.Skip(Drop).Select(t => new FrameImage(t, [1, 2, 3])).ToList();
            return Task.FromResult(frames);
        }

        public Task<MediaToolStatus> GetStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
