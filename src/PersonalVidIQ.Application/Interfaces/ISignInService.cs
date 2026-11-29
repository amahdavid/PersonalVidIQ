namespace PersonalVidIQ.Application.Interfaces;

/// <summary>
/// The <c>personalvidiq auth</c> commands: Google sign-in per channel (installed-app flow with PKCE and a loopback
/// redirect), renewal, removal and the default channel. Used only from the CLI, never on the <c>mcp</c> path.
/// </summary>
public interface ISignInService
{
    /// <summary>Signs in with Google and connects (or re-connects) the channel the user picks.</summary>
    Task<OwnChannel> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Re-runs sign-in, one at a time, for every connected channel whose sign-in has run out or runs out within 24 h.</summary>
    Task<IReadOnlyList<OwnChannel>> RenewDueAsync(CancellationToken cancellationToken);

    /// <summary>Revokes the token at Google (best effort), deletes the Keychain item and removes the record.</summary>
    Task RemoveAsync(string channel, CancellationToken cancellationToken);

    Task SetDefaultAsync(string channel, CancellationToken cancellationToken);
}

/// <summary>What the browser was redirected back with. Holds the one-time authorization code: never log or print it.</summary>
public sealed record LoopbackResult(string? Code, string? State, string? Error)
{
    public override string ToString() => $"LoopbackResult {{ HasCode = {!string.IsNullOrEmpty(Code)}, Error = {Error} }}";
}

/// <summary>A one-shot HTTP listener on <c>http://127.0.0.1:&lt;free port&gt;/</c> that receives Google's redirect.</summary>
public interface ILoopbackListener
{
    /// <summary>
    /// Starts listening. The result completes with the first redirect (answered with a "You can close this tab" page),
    /// after which the listener stops; cancelling the token stops it too and cancels the result.
    /// </summary>
    Task<(string RedirectUri, Task<LoopbackResult> Result)> StartAsync(CancellationToken cancellationToken);
}

public interface IBrowserLauncher
{
    /// <summary>Opens the URL in the default browser. False when that failed (the caller then prints the URL).</summary>
    bool Open(string url);
}

/// <summary>Where the sign-in flow talks to the user (the terminal running <c>personalvidiq auth</c>).</summary>
public interface ISignInConsole
{
    void WriteLine(string line);
}
