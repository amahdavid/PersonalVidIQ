using System.Security.Cryptography;
using System.Text;

namespace PersonalVidIQ.Application.OAuth;

/// <summary>PKCE (RFC 7636, S256) and Google's installed-app authorization URL.</summary>
public static class Pkce
{
    public const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    /// <summary>Read-only access to the channel and its analytics. Nothing else is ever requested.</summary>
    public const string Scopes = "https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/yt-analytics.readonly";

    /// <summary>A random 64-character URL-safe verifier and its S256 challenge.</summary>
    public static (string Verifier, string Challenge) Create()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48)); // 48 bytes -> exactly 64 chars, no padding
        return (verifier, ChallengeFor(verifier));
    }

    /// <summary>base64url(SHA-256(verifier)) without padding.</summary>
    public static string ChallengeFor(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    /// <summary>A random value for the OAuth <c>state</c> parameter.</summary>
    public static string CreateState() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string BuildAuthUrl(string clientId, string redirectUri, string challenge, string state)
    {
        var parameters = new (string Key, string Value)[]
        {
            ("client_id", clientId),
            ("redirect_uri", redirectUri),
            ("response_type", "code"),
            ("scope", Scopes),
            ("access_type", "offline"),
            ("prompt", "consent"),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
            ("state", state),
        };

        return AuthEndpoint + "?" + string.Join('&', parameters.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
