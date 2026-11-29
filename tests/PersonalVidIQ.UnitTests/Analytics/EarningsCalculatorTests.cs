using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Domain.Enums;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class EarningsCalculatorTests
{
    [Fact]
    public void Million_views_at_rpm_1_to_5_is_1000_to_5000_usd()
    {
        var (low, high) = EarningsCalculator.ForViews(1_000_000, new RpmRange(1, 5, "config"));

        Assert.Equal(1000, low.Value);
        Assert.Equal(5000, high.Value);
        Assert.Equal("USD", low.Unit);
        Assert.Equal("USD", high.Unit);
        Assert.Equal(MetricSource.Calculated, low.Source);
        Assert.Contains(low.Notes, n => n.Contains("not YouTube revenue data", StringComparison.Ordinal));
        Assert.Contains(high.Notes, n => n.Contains("not YouTube revenue data", StringComparison.Ordinal));
    }

    [Fact]
    public void Blend_is_linear_per_bound()
    {
        var blended = EarningsCalculator.Blend(new RpmRange(1, 5, "config"), new RpmRange(0.02, 0.10, "config"), 0.25);

        Assert.Equal(0.755, blended.Low, 6);
        Assert.Equal(3.775, blended.High, 6);
        Assert.Equal("config", blended.Origin);
    }

    [Fact]
    public void Blend_at_the_extremes_returns_each_format()
    {
        var longForm = new RpmRange(1, 5, "config");
        var shorts = new RpmRange(0.02, 0.10, "config");

        Assert.Equal(1, EarningsCalculator.Blend(longForm, shorts, 0).Low);
        Assert.Equal(0.10, EarningsCalculator.Blend(longForm, shorts, 1).High, 6);
    }

    [Fact]
    public void Zero_views_is_zero_dollars()
    {
        var (low, high) = EarningsCalculator.ForViews(0, new RpmRange(1, 5, "given"));

        Assert.Equal(0, low.Value);
        Assert.Equal(0, high.Value);
    }
}
