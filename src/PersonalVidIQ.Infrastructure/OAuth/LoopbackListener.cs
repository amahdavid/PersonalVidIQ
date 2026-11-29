using System.Net;
using System.Net.Sockets;
using System.Text;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Infrastructure.OAuth;

/// <summary>
/// Receives Google's sign-in redirect on <c>http://127.0.0.1:&lt;free port&gt;/</c> (loopback only, never another
/// interface). The first request carrying <c>code</c>, <c>error</c> or <c>state</c> is answered with a short page and
/// ends the listener; anything else (a favicon request) gets a 404. The code is never logged or echoed in the page.
/// </summary>
public sealed class LoopbackListener : ILoopbackListener
{
    private const int BindAttempts = 5;

    private const string DonePage =
        "<!doctype html><html><head><meta charset=\"utf-8\"><title>PersonalVidIQ</title></head>" +
        "<body style=\"font-family:-apple-system,sans-serif;margin:3em\"><h2>PersonalVidIQ</h2>" +
        "<p>{0}</p><p>You can close this tab and go back to Terminal.</p></body></html>";

    public Task<(string RedirectUri, Task<LoopbackResult> Result)> StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (listener, redirectUri) = Bind();
        return Task.FromResult((redirectUri, ListenAsync(listener, cancellationToken)));
    }

    private static (HttpListener Listener, string RedirectUri) Bind()
    {
        for (var attempt = 1; ; attempt++)
        {
            var port = FreeLoopbackPort();
            var redirectUri = $"http://127.0.0.1:{port}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(redirectUri);
            try
            {
                listener.Start();
                return (listener, redirectUri);
            }
            catch (HttpListenerException) when (attempt < BindAttempts)
            {
                // Another process took the port between probing and binding; try another.
                listener.Close();
            }
            catch (HttpListenerException ex)
            {
                listener.Close();
                throw new YouTubeApiException(YouTubeErrorKind.Other, $"Couldn't listen on 127.0.0.1 for the sign-in redirect: {ex.Message}");
            }
        }
    }

    private static int FreeLoopbackPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }

    private static async Task<LoopbackResult> ListenAsync(HttpListener listener, CancellationToken cancellationToken)
    {
        await using var stop = cancellationToken.Register(() =>
        {
            try
            {
                listener.Stop();
            }
            catch (ObjectDisposedException)
            {
                // Already closed.
            }
        });

        try
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    throw new OperationCanceledException("Stopped waiting for the sign-in redirect.", ex, cancellationToken);
                }

                var query = context.Request.QueryString;
                var code = query["code"];
                var state = query["state"];
                var error = query["error"];
                if (context.Request.Url?.AbsolutePath != "/" || (code is null && state is null && error is null))
                {
                    await RespondAsync(context, HttpStatusCode.NotFound, "Not the sign-in redirect.");
                    continue;
                }

                await RespondAsync(
                    context,
                    HttpStatusCode.OK,
                    error is null ? "Sign-in received." : "Sign-in didn't finish; Terminal says what to do next.");
                return new LoopbackResult(code, state, error);
            }
        }
        finally
        {
            listener.Close();
        }
    }

    private static async Task RespondAsync(HttpListenerContext context, HttpStatusCode status, string message)
    {
        try
        {
            var body = Encoding.UTF8.GetBytes(string.Format(System.Globalization.CultureInfo.InvariantCulture, DonePage, WebUtility.HtmlEncode(message)));
            context.Response.StatusCode = (int)status;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = body.Length;
            context.Response.Headers["Cache-Control"] = "no-store";
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The browser went away; the redirect's parameters were still received.
        }
    }
}
