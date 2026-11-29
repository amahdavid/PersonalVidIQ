namespace PersonalVidIQ.Application.Interfaces;

/// <summary>Tokens from Google. Never log or print any of these values.</summary>
public sealed record TokenResponse(string AccessToken, DateTimeOffset ExpiresAtUtc, string? RefreshToken)
{
    public override string ToString() => $"TokenResponse {{ ExpiresAtUtc = {ExpiresAtUtc:O} }}";
}

/// <summary>Google's OAuth token endpoint. A rejected refresh token (invalid_grant) throws YouTubeApiException(AuthRequired) with Reason "invalid_grant".</summary>
public interface IOAuthTokenClient
{
    Task<TokenResponse> ExchangeCodeAsync(string code, string verifier, string redirectUri, CancellationToken cancellationToken);

    Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    Task RevokeAsync(string token, CancellationToken cancellationToken);
}
