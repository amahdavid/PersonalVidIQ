using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.OAuth;
using PersonalVidIQ.Application.Services;
using PersonalVidIQ.Application.YouTube;
using PersonalVidIQ.Infrastructure.Persistence;

namespace PersonalVidIQ.Cli;

/// <summary>
/// <c>personalvidiq auth [--renew | --list | --remove @handle | --default @handle]</c>. Runs in Terminal, never on the
/// <c>mcp</c> path, so it may write to stdout. Tokens go only to the Keychain and are never printed.
/// Exit code 0 on success, 1 on failure (one line on stderr).
/// </summary>
internal static class AuthCommand
{
    public const string Usage = "Use: personalvidiq auth [--renew | --list | --remove @handle | --default @handle]";

    public static void Register(IServiceCollection services)
    {
        services.AddSingleton<ISignInConsole, StdOutSignInConsole>();
        services.AddTransient<ISignInService, SignInService>();
    }

    /// <param name="args">Everything after <c>auth</c>.</param>
    public static async Task<int> RunAsync(IServiceProvider services, IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        if (!TryParse(args, out var action, out var channel, out var usageError))
        {
            Console.Error.WriteLine(usageError);
            return 1;
        }

        try
        {
            await DatabaseStartup.PrepareAsync(services, cancellationToken); // creates connected_channels on first use
            var signIn = services.GetRequiredService<ISignInService>();
            switch (action)
            {
                case "--renew":
                    var renewed = await signIn.RenewDueAsync(cancellationToken);
                    if (renewed.Count == 0)
                    {
                        Console.WriteLine("No sign-in has run out or runs out within 24 hours. Nothing to renew.");
                    }

                    break;
                case "--list":
                    PrintList(await services.GetRequiredService<IOwnChannelAuth>().ListAsync(cancellationToken));
                    break;
                case "--remove":
                    await signIn.RemoveAsync(channel!, cancellationToken);
                    break;
                case "--default":
                    await signIn.SetDefaultAsync(channel!, cancellationToken);
                    break;
                default:
                    await signIn.ConnectAsync(cancellationToken);
                    break;
            }

            return 0;
        }
        catch (YouTubeApiException ex)
        {
            Console.Error.WriteLine(OneLine(ex.Message));
            return 1;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.Error.WriteLine("Sign-in cancelled.");
            return 1;
        }
        catch (Exception ex)
        {
            // Our own messages never carry tokens; this is for e.g. the database being down.
            Console.Error.WriteLine($"personalvidiq auth failed: {OneLine(ex.Message)}");
            return 1;
        }
    }

    internal static bool TryParse(IReadOnlyList<string> args, out string? action, out string? channel, out string error)
    {
        action = null;
        channel = null;
        error = string.Empty;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            var name = (eq > 0 ? arg[..eq] : arg).ToLowerInvariant();
            string? value = eq > 0 ? arg[(eq + 1)..] : null;

            switch (name)
            {
                case "--renew" or "--list" when value is null:
                case "--remove" or "--default":
                    if (action is not null)
                    {
                        error = $"Pick one of --renew, --list, --remove or --default. {Usage}";
                        return false;
                    }

                    action = name;
                    if (name is "--remove" or "--default")
                    {
                        if (value is null && i + 1 < args.Count && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        {
                            value = args[++i];
                        }

                        if (string.IsNullOrWhiteSpace(value))
                        {
                            error = $"{name} needs a channel: @handle or its UC… id. {Usage}";
                            return false;
                        }

                        channel = value.Trim();
                    }

                    break;
                default:
                    error = $"Unknown auth option '{arg}'. {Usage}";
                    return false;
            }
        }

        return true;
    }

    private static void PrintList(IReadOnlyList<OwnChannel> channels)
    {
        if (channels.Count == 0)
        {
            Console.WriteLine("No channel is connected. Run `personalvidiq auth` to connect one.");
            return;
        }

        var rows = channels.Select(c => new[]
        {
            c.Handle,
            c.Title,
            c.IsDefault ? "yes" : string.Empty,
            c.State switch
            {
                SignInState.Ok => "ok",
                SignInState.Expiring => "expiring",
                _ => "expired",
            },
            c.RunsOutAtUtc is { } at
                ? at.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
                : c.State == SignInState.Expired ? "now (renew)" : "never",
        }).ToList();
        string[] header = ["HANDLE", "TITLE", "DEFAULT", "STATE", "RUNS OUT"];

        var widths = header.Select((h, i) => Math.Max(h.Length, rows.Max(r => r[i].Length))).ToArray();
        string Line(string[] cells) => string.Join("  ", cells.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd();

        Console.WriteLine(Line(header));
        foreach (var row in rows)
        {
            Console.WriteLine(Line(row));
        }

        if (channels.Any(c => c.State != SignInState.Ok))
        {
            Console.WriteLine("Run `personalvidiq auth --renew` to renew expired or expiring sign-ins.");
        }
    }

    private static string OneLine(string message) =>
        string.Join(' ', message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private sealed class StdOutSignInConsole : ISignInConsole
    {
        public void WriteLine(string line) => Console.WriteLine(line);
    }
}
