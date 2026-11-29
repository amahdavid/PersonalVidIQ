using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PersonalVidIQ.IntegrationTests.Media;

/// <summary>
/// Real yt-dlp and ffmpeg through the real server, against a long-lived public video with manual English captions.
/// Skipped unless PERSONALVIDIQ_LIVE_MEDIA=1. Uses no YouTube API quota.
/// </summary>
public sealed class LiveMediaTests
{
    // A public music video with manual English captions that has been up for years.
    private const string VideoId = "dQw4w9WgXcQ";

    private static async Task<McpClient> StartAsync(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("PERSONALVIDIQ_LIVE_MEDIA") != "1")
        {
            Assert.Skip("Set PERSONALVIDIQ_LIVE_MEDIA=1 to run the live yt-dlp/ffmpeg tests.");
        }

        return await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "personalvidiq",
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "personalvidiq.dll"), "mcp"],
            WorkingDirectory = Path.GetTempPath(),
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["Database__ConnectionString"] = TestSettings.ConnectionString,
                // The media tools don't use the YouTube API; keep it unreachable.
                ["YouTube__BaseUrl"] = "http://127.0.0.1:9/",
                ["YouTube__MaxRetries"] = "0",
            },
        }), cancellationToken: ct);
    }

    [Fact]
    public async Task Transcript_of_a_public_video_has_text()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await StartAsync(ct);

        var result = await client.CallToolAsync("get_video_transcript",
            new Dictionary<string, object?> { ["video"] = VideoId, ["language"] = "en" }, cancellationToken: ct);

        Assert.NotEqual(true, result.IsError);
        using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("text").GetString()));
        Assert.True(json.RootElement.GetProperty("wordCount").GetInt32() > 0);
    }

    [Fact]
    public async Task Watch_video_returns_four_jpegs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await StartAsync(ct);

        var result = await client.CallToolAsync("watch_video",
            new Dictionary<string, object?> { ["video"] = VideoId, ["frames"] = 4 }, cancellationToken: ct);

        Assert.NotEqual(true, result.IsError);
        var images = result.Content.OfType<ImageContentBlock>().ToList();
        Assert.Equal(4, images.Count);
        foreach (var image in images)
        {
            Assert.Equal("image/jpeg", image.MimeType);
            var bytes = image.DecodedData.ToArray();
            Assert.True(bytes.Length > 2);
            Assert.Equal(0xFF, bytes[0]);
            Assert.Equal(0xD8, bytes[1]);
        }
    }
}
