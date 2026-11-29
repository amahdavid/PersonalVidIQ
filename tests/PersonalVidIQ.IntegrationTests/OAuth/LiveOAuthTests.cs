using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace PersonalVidIQ.IntegrationTests.OAuth;

/// <summary>
/// A real YouTube Analytics call for the default connected channel, through the real server. Skipped unless
/// PERSONALVIDIQ_LIVE_OAUTH=1 and a channel has been connected with `personalvidiq auth` (uses the real database and
/// Keychain, read-only apart from Analytics bookkeeping).
/// </summary>
public sealed class LiveOAuthTests
{
    [Fact]
    public async Task Default_channel_analytics_come_back()
    {
        if (Environment.GetEnvironmentVariable("PERSONALVIDIQ_LIVE_OAUTH") != "1")
        {
            Assert.Skip("Set PERSONALVIDIQ_LIVE_OAUTH=1 (after personalvidiq auth) to run the live own-channel test.");
        }

        var ct = TestContext.Current.CancellationToken;
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "personalvidiq",
            Command = "dotnet",
            Arguments = [Path.Combine(AppContext.BaseDirectory, "personalvidiq.dll"), "mcp"],
            WorkingDirectory = Path.GetTempPath(),
        }), cancellationToken: ct);

        var result = await client.CallToolAsync("get_my_channel_analytics", new Dictionary<string, object?> { ["periodDays"] = 7 }, cancellationToken: ct);

        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.NotEqual(true, result.IsError);
        using var json = JsonDocument.Parse(text);
        Assert.Equal(7, json.RootElement.GetProperty("periodDays").GetInt32());
    }
}
