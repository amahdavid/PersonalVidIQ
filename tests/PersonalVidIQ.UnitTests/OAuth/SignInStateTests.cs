using PersonalVidIQ.Application.OAuth;

namespace PersonalVidIQ.UnitTests.OAuth;

public sealed class SignInStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Two_days_old_is_ok()
    {
        Assert.Equal(SignInState.Ok, SignInStateCalc.For(Now.AddDays(-2), 7, Now));
    }

    [Fact]
    public void Six_days_old_is_expiring()
    {
        Assert.Equal(SignInState.Expiring, SignInStateCalc.For(Now.AddDays(-6), 7, Now));
    }

    [Fact]
    public void Eight_days_old_is_expired()
    {
        Assert.Equal(SignInState.Expired, SignInStateCalc.For(Now.AddDays(-8), 7, Now));
    }

    [Fact]
    public void Lifetime_zero_is_always_ok()
    {
        Assert.Equal(SignInState.Ok, SignInStateCalc.For(Now.AddDays(-400), 0, Now));
    }

    [Fact]
    public void A_sign_in_stamped_expired_is_expired_whatever_the_lifetime()
    {
        Assert.Equal(SignInState.Expired, SignInStateCalc.For(DateTimeOffset.MinValue, 7, Now));
        Assert.Equal(SignInState.Expired, SignInStateCalc.For(DateTimeOffset.MinValue, 0, Now));
    }

    [Fact]
    public void Runs_out_at_is_last_sign_in_plus_lifetime_or_null()
    {
        Assert.Equal(Now.AddDays(7), SignInStateCalc.RunsOutAt(Now, 7));
        Assert.Null(SignInStateCalc.RunsOutAt(Now, 0));
        Assert.Null(SignInStateCalc.RunsOutAt(DateTimeOffset.MinValue, 7));
    }
}
