using System.ComponentModel;
using System.Diagnostics;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Infrastructure.Media;

namespace PersonalVidIQ.Infrastructure.OAuth;

/// <summary>Opens a URL in the default browser with <c>/usr/bin/open</c>. The URL is never logged.</summary>
public sealed class BrowserLauncher(IProcessRunner processRunner) : IBrowserLauncher
{
    public const string OpenPath = "/usr/bin/open";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public bool Open(string url)
    {
        var info = new ProcessStartInfo(OpenPath);
        info.ArgumentList.Add(url);
        try
        {
            // Only the auth CLI calls this (no synchronization context), so blocking here is safe.
            var result = processRunner.RunAsync(info, Timeout, CancellationToken.None).GetAwaiter().GetResult();
            return result is { TimedOut: false, ExitCode: 0 };
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
    }
}
