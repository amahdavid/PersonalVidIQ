using System.Web;
using PersonalVidIQ.Application.OAuth;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class PkceTests
{
    [Fact]
    public void Pkce_challenge_matches_rfc7636_example()
    {
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.ChallengeFor("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void Create_makes_a_64_char_url_safe_verifier_and_its_challenge()
    {
        var (verifier, challenge) = Pkce.Create();
        var (other, _) = Pkce.Create();

        Assert.Equal(64, verifier.Length);
        Assert.Matches("^[A-Za-z0-9_-]{64}$", verifier);
        Assert.NotEqual(verifier, other);
        Assert.Equal(Pkce.ChallengeFor(verifier), challenge);
        Assert.DoesNotContain('=', challenge);
    }

    [Fact]
    public void Create_state_is_random_and_url_safe()
    {
        var state = Pkce.CreateState();

        Assert.Matches("^[A-Za-z0-9_-]{32,}$", state);
        Assert.NotEqual(state, Pkce.CreateState());
    }

    [Fact]
    public void Auth_url_has_required_params()
    {
        var url = Pkce.BuildAuthUrl("fake-client.apps.googleusercontent.com", "http://127.0.0.1:53682/", "CHALLENGE", "STATE123");

        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", url, StringComparison.Ordinal);
        Assert.Contains("access_type=offline", url, StringComparison.Ordinal);
        Assert.Contains("prompt=consent", url, StringComparison.Ordinal);
        Assert.Contains("code_challenge_method=S256", url, StringComparison.Ordinal);
        Assert.Contains("response_type=code", url, StringComparison.Ordinal);
        Assert.Contains(
            "scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/youtube.readonly https://www.googleapis.com/auth/yt-analytics.readonly"),
            url,
            StringComparison.Ordinal);

        var query = HttpUtility.ParseQueryString(new Uri(url).Query);
        Assert.Equal("STATE123", query["state"]);
        Assert.Equal("CHALLENGE", query["code_challenge"]);
        Assert.Equal("fake-client.apps.googleusercontent.com", query["client_id"]);
        Assert.StartsWith("http://127.0.0.1:", query["redirect_uri"], StringComparison.Ordinal);
    }
}
