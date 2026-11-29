using System.ComponentModel.DataAnnotations;

namespace PersonalVidIQ.Application.Options;

/// <summary>
/// Google sign-in for the user's own channels. ClientId and ClientSecret come from .NET user secrets only, never from
/// tracked config. Both are optional so the server starts without them; using a sign-in without them fails with AuthRequired.
/// </summary>
public sealed class YouTubeOAuthOptions
{
    public const string SectionName = "YouTubeOAuth";

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    /// <summary>Days a sign-in lasts. Google cancels refresh tokens of apps in Testing after 7 days. 0 means never.</summary>
    [Range(0, 365)]
    public int RefreshTokenLifetimeDays { get; set; } = 7;

    [Range(30, 3600)]
    public int SignInTimeoutSeconds { get; set; } = 300;

    public bool IsClientConfigured => !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}
