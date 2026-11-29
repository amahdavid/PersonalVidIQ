using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PersonalVidIQ.Application.Interfaces;
using PersonalVidIQ.Application.Options;
using PersonalVidIQ.Application.YouTube;

namespace PersonalVidIQ.Infrastructure.OAuth;

/// <summary>
/// Google's OAuth token and revoke endpoints. Codes, verifiers, tokens and the client secret only ever travel in POST
/// bodies; they are never logged, put in a URL or in an exception message. Error messages carry only Google's
/// error code (e.g. invalid_grant), never its free-text description.
/// </summary>
public sealed partial class OAuthTokenClient(
    HttpClient http,
    IOptions<YouTubeOAuthOptions> options,
    TimeProvider timeProvider,
    ILogger<OAuthTokenClient> logger) : IOAuthTokenClient
{
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    public const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    public const int TimeoutSeconds = 30;

    public Task<TokenResponse> ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken)
    {
        var (clientId, clientSecret) = Client();
        return PostTokenAsync(
            "code exchange",
            [
                new("grant_type", "authorization_code"),
                new("code", code),
                new("code_verifier", verifier),
                new("redirect_uri", redirectUri),
                new("client_id", clientId),
                new("client_secret", clientSecret),
            ],
            cancellationToken);
    }

    public Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var (clientId, clientSecret) = Client();
        return PostTokenAsync(
            "token refresh",
            [
                new("grant_type", "refresh_token"),
                new("refresh_token", refreshToken),
                new("client_id", clientId),
                new("client_secret", clientSecret),
            ],
            cancellationToken);
    }

    public async Task RevokeAsync(string token, CancellationToken cancellationToken)
    {
        using var response = await SendAsync("revoke", RevokeEndpoint, [new("token", token)], cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorCodeAsync(response, cancellationToken);
            throw new YouTubeApiException(
                YouTubeErrorKind.Other,
                $"Google couldn't revoke the sign-in ({(int)response.StatusCode}{(error is null ? string.Empty : ", " + error)}).",
                error);
        }
    }

    private (string ClientId, string ClientSecret) Client()
    {
        var o = options.Value;
        if (!o.IsClientConfigured)
        {
            throw new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                "The Google OAuth client isn't configured. Set it with: dotnet user-secrets set \"YouTubeOAuth:ClientId\" \"<id>\" " +
                "--project src/PersonalVidIQ.Host, and the same for \"YouTubeOAuth:ClientSecret\".",
                "client_not_configured");
        }

        return (o.ClientId!, o.ClientSecret!);
    }

    private async Task<TokenResponse> PostTokenAsync(string operation, KeyValuePair<string, string>[] form, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(operation, TokenEndpoint, form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorCodeAsync(response, cancellationToken);
            logger.LogWarning("Google OAuth {Operation} failed: {Status} {Error}", operation, (int)response.StatusCode, error ?? "(no error code)");
            throw MapError(operation, response.StatusCode, error);
        }

        TokenJson? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync(OAuthJsonContext.Default.TokenJson, cancellationToken);
        }
        catch (JsonException ex)
        {
            // The JsonException message can quote the payload, which holds tokens: never pass it on.
            throw new YouTubeApiException(YouTubeErrorKind.Other, $"Google's {operation} returned a response PersonalVidIQ couldn't read (at {ex.Path}).");
        }

        if (string.IsNullOrEmpty(body?.AccessToken))
        {
            throw new YouTubeApiException(YouTubeErrorKind.Other, $"Google's {operation} returned no access token.");
        }

        var expiresIn = body.ExpiresIn is > 0 ? body.ExpiresIn.Value : 3600;
        return new TokenResponse(
            body.AccessToken,
            timeProvider.GetUtcNow().AddSeconds(expiresIn),
            string.IsNullOrEmpty(body.RefreshToken) ? null : body.RefreshToken);
    }

    private async Task<HttpResponseMessage> SendAsync(string operation, string url, KeyValuePair<string, string>[] form, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var content = new FormUrlEncodedContent(form);
            var response = await http.PostAsync(url, content, cancellationToken);
            logger.LogInformation("Google OAuth {Operation} -> {Status} in {ElapsedMs} ms", operation, (int)response.StatusCode, stopwatch.ElapsedMilliseconds);
            return response;
        }
        catch (HttpRequestException ex)
        {
            throw new YouTubeApiException(YouTubeErrorKind.Transient, $"Network error during Google's {operation}. Check the connection and try again.", inner: ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new YouTubeApiException(YouTubeErrorKind.Transient, $"Google's {operation} timed out after {TimeoutSeconds} s.", inner: ex);
        }
    }

    internal static YouTubeApiException MapError(string operation, HttpStatusCode status, string? error)
    {
        var code = (int)status;
        return error switch
        {
            "invalid_grant" => new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                "Google rejected the saved sign-in (it was revoked or has run out). Run `personalvidiq auth --renew` in Terminal, then try again.",
                error),
            "invalid_client" or "unauthorized_client" => new YouTubeApiException(
                YouTubeErrorKind.AuthRequired,
                $"Google rejected the OAuth client ({error}). Check YouTubeOAuth:ClientId and YouTubeOAuth:ClientSecret in user secrets.",
                error),
            _ when code is 429 or >= 500 => new YouTubeApiException(
                YouTubeErrorKind.Transient, $"Google's {operation} is temporarily unavailable ({code}).", error),
            _ => new YouTubeApiException(
                YouTubeErrorKind.Other, $"Google's {operation} failed ({code}{(error is null ? string.Empty : ", " + error)}).", error),
        };
    }

    /// <summary>Google's machine-readable error code, only if it looks like one (so nothing echoed back can leak through).</summary>
    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            var error = JsonSerializer.Deserialize(body, OAuthJsonContext.Default.TokenJson)?.Error;
            return error is not null && ErrorCodePattern().IsMatch(error) ? error : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[a-z_]{1,64}$")]
    private static partial Regex ErrorCodePattern();
}

internal sealed record TokenJson(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("expires_in")] int? ExpiresIn,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("error")] string? Error)
{
    public override string ToString() => "TokenJson";
}

[JsonSourceGenerationOptions(NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(TokenJson))]
internal sealed partial class OAuthJsonContext : JsonSerializerContext;
