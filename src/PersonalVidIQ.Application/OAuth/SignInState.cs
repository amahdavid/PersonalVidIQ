namespace PersonalVidIQ.Application.OAuth;

public enum SignInState
{
    Ok,

    /// <summary>Runs out within 24 hours.</summary>
    Expiring,

    /// <summary>Ran out, or Google rejected the refresh token.</summary>
    Expired,
}

/// <summary>Google doesn't report when a refresh token will be cancelled, so a sign-in runs out at last sign-in + lifetime.</summary>
public static class SignInStateCalc
{
    private static readonly TimeSpan ExpiringWindow = TimeSpan.FromHours(24);

    /// <param name="lastSignedIn"><see cref="DateTimeOffset.MinValue"/> means Google rejected it: always Expired.</param>
    /// <param name="lifetimeDays">0 means sign-ins never run out.</param>
    public static SignInState For(DateTimeOffset lastSignedIn, int lifetimeDays, DateTimeOffset now)
    {
        if (lastSignedIn == DateTimeOffset.MinValue)
        {
            return SignInState.Expired;
        }

        if (lifetimeDays <= 0)
        {
            return SignInState.Ok;
        }

        var runsOut = lastSignedIn.AddDays(lifetimeDays);
        if (now >= runsOut)
        {
            return SignInState.Expired;
        }

        return runsOut - now <= ExpiringWindow ? SignInState.Expiring : SignInState.Ok;
    }

    /// <summary>When the sign-in runs out, or null when it never does or Google already rejected it.</summary>
    public static DateTimeOffset? RunsOutAt(DateTimeOffset lastSignedIn, int lifetimeDays) =>
        lastSignedIn == DateTimeOffset.MinValue || lifetimeDays <= 0 ? null : lastSignedIn.AddDays(lifetimeDays);
}
