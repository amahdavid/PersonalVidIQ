using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PersonalVidIQ.Application;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Cli;
using PersonalVidIQ.Infrastructure;
using PersonalVidIQ.Infrastructure.Persistence;
using PersonalVidIQ.Mcp;

// Usage:
//   personalvidiq            start the MCP server on stdio (what Claude launches)
//   personalvidiq mcp        same as above
//   personalvidiq status     print the setup/status report and exit
//   personalvidiq migrate    apply pending database migrations
//   personalvidiq purge      delete data past the 30-day retention window
//   personalvidiq collect [--force] [--dry-run]   refresh tracked items that are due
//   personalvidiq auth [--renew | --list | --remove @handle | --default @handle]   Google sign-in for your own channels
//   personalvidiq export-tracked [path]   write the tracked channel/video IDs to a file (default: iCloud Drive)
//   personalvidiq import-tracked [path]   track whatever that file lists that isn't tracked here yet
var command = args.Length > 0 ? args[0].ToLowerInvariant() : "mcp";
var flags = args.Skip(1).Where(a => a.StartsWith("--", StringComparison.Ordinal)).Select(a => a.ToLowerInvariant()).ToHashSet();

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    // auth and the tracked-list commands take their own arguments, which must not become configuration.
    Args = command is "auth" or "export-tracked" or "import-tracked" ? [] : args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal) || a.Contains('=')).ToArray(),
    // Claude starts the server from an arbitrary working directory; load config next to the binary.
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Configuration.AddUserSecrets<Program>(optional: true);

// stdout carries the MCP protocol, so every log line goes to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
if (command == "auth")
{
    builder.Logging.SetMinimumLevel(LogLevel.Warning); // the terminal shows the sign-in prompts, not request logs
}

builder.Services.AddPersonalVidIQInfrastructure(builder.Configuration);
builder.Services.AddPersonalVidIQApplication();

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

switch (command)
{
    case "mcp":
    {
        builder.Services.AddPersonalVidIQMcpServer();
        using var host = builder.Build();
        await DatabaseStartup.PrepareAsync(host.Services, CancellationToken.None);
        try
        {
            // Only folders over an hour old, so another running server keeps its in-use ones.
            PersonalVidIQ.Infrastructure.Media.MediaTempFolder.CleanupStale(DateTimeOffset.UtcNow, TimeSpan.FromHours(1));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Media temp cleanup failed: {ex.Message}");
        }

        await host.RunAsync();
        return 0;
    }

    case "status":
    {
        using var host = builder.Build();
        var status = await host.Services.GetRequiredService<ISystemStatusService>().GetStatusAsync(CancellationToken.None);
        Console.WriteLine(JsonSerializer.Serialize(status, json));
        return status.Problems.Count == 0 ? 0 : 1;
    }

    case "migrate":
    {
        using var host = builder.Build();
        var applied = await host.Services.GetRequiredService<IDatabaseMigrator>().MigrateAsync(CancellationToken.None);
        Console.WriteLine(applied.Count == 0 ? "Database is up to date." : $"Applied: {string.Join(", ", applied)}");
        return 0;
    }

    case "purge":
    {
        using var host = builder.Build();
        var result = await host.Services.GetRequiredService<IRetentionService>().PurgeAsync(CancellationToken.None);
        Console.WriteLine(JsonSerializer.Serialize(result, json));
        return 0;
    }

    case "collect":
    {
        using var host = builder.Build();
        await DatabaseStartup.PrepareAsync(host.Services, CancellationToken.None);
        var report = await host.Services.GetRequiredService<PersonalVidIQ.Application.Interfaces.ICollectionService>()
            .CollectAsync(new PersonalVidIQ.Application.Collection.CollectRequest("cli", flags.Contains("--force"), flags.Contains("--dry-run")), CancellationToken.None);
        Console.WriteLine(JsonSerializer.Serialize(report, json));
        return report.Status is "Succeeded" or "Planned" ? 0 : 1;
    }

    case "auth":
    {
        // Never starts the MCP server. The refresh token is written only to the Keychain.
        AuthCommand.Register(builder.Services);
        using var host = builder.Build();
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        return await AuthCommand.RunAsync(host.Services, args.Skip(1).ToList(), cancel.Token);
    }

    case "export-tracked":
    case "import-tracked":
    {
        using var host = builder.Build();
        await DatabaseStartup.PrepareAsync(host.Services, CancellationToken.None);
        var sync = host.Services.GetRequiredService<PersonalVidIQ.Application.Services.TrackedListSync>();
        var path = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) ?? PersonalVidIQ.Application.Services.TrackedListSync.DefaultPath;
        try
        {
            if (command == "export-tracked")
            {
                Console.WriteLine(JsonSerializer.Serialize(await sync.ExportAsync(path, CancellationToken.None), json));
                return 0;
            }

            var imported = await sync.ImportAsync(path, CancellationToken.None);
            Console.WriteLine(JsonSerializer.Serialize(imported, json));
            return imported.Failed.Count == 0 ? 0 : 1;
        }
        catch (PersonalVidIQ.Application.YouTube.YouTubeApiException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    default:
        Console.Error.WriteLine($"Unknown command '{command}'. Use: mcp | status | migrate | purge | collect [--force] [--dry-run] | auth [--renew | --list | --remove @handle | --default @handle] | export-tracked [path] | import-tracked [path]");
        return 2;
}

public partial class Program;
