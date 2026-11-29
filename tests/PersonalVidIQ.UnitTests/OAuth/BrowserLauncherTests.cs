using System.ComponentModel;
using System.Diagnostics;
using PersonalVidIQ.Infrastructure.Media;
using PersonalVidIQ.Infrastructure.OAuth;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class BrowserLauncherTests
{
    private const string Url = "https://accounts.google.com/o/oauth2/v2/auth?client_id=x&state=y";

    [Fact]
    public void Open_runs_usr_bin_open_with_the_url_as_one_argument()
    {
        var runner = new FakeProcessRunner();

        Assert.True(new BrowserLauncher(runner).Open(Url));

        var call = Assert.Single(runner.Calls);
        Assert.Equal("/usr/bin/open", call.FileName);
        Assert.Equal([Url], call.ArgumentList);
    }

    [Fact]
    public void Open_returns_false_on_failure_exit_timeout_or_missing_binary()
    {
        Assert.False(new BrowserLauncher(new FakeProcessRunner { Respond = _ => new ProcessResult(1, string.Empty, "no browser", false) }).Open(Url));
        Assert.False(new BrowserLauncher(new FakeProcessRunner { Respond = _ => new ProcessResult(-1, string.Empty, string.Empty, true) }).Open(Url));
        Assert.False(new BrowserLauncher(new FakeProcessRunner { Respond = _ => throw new Win32Exception(2) }).Open(Url));
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessStartInfo> Calls { get; } = [];

        public Func<ProcessStartInfo, ProcessResult> Respond { get; set; } = _ => new ProcessResult(0, string.Empty, string.Empty, false);

        public Task<ProcessResult> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(info);
            return Task.FromResult(Respond(info));
        }
    }
}
