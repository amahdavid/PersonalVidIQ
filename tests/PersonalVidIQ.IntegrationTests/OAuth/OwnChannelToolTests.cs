using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using PersonalVidIQ.IntegrationTests.Persistence;

namespace PersonalVidIQ.IntegrationTests.OAuth;

/// <summary>The own-channel tools through the real stdio server, with no channel connected.</summary>
public sealed class OwnChannelToolTests(DatabaseFixture db) : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await db.ResetAsync(); // no connected channels

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Get_my_videos_with_nothing_connected_says_sign_in_needed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "personalvidiq",
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "personalvidiq.dll"), "mcp"],
            WorkingDirectory = Path.GetTempPath(),
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["Database__ConnectionString"] = TestSettings.ConnectionString,
                ["YouTube__BaseUrl"] = "http://127.0.0.1:9/",
                ["YouTube__MaxRetries"] = "0",
            },
        }), cancellationToken: ct);

        var result = await client.CallToolAsync("get_my_videos", cancellationToken: ct);

        Assert.True(result.IsError);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.Contains("Sign-in needed", text, StringComparison.Ordinal);
        Assert.Contains("personalvidiq auth", text, StringComparison.Ordinal);
    }
}
