namespace PersonalVidIQ.Application.Analytics;

/// <summary>An RPM assumption in USD per 1,000 views. Origin is "config" (the Earnings settings) or "given" (this call).</summary>
public sealed record RpmRange(double Low, double High, string Origin);

/// <summary>Views × RPM. An assumption-driven estimate, never YouTube revenue data.</summary>
public static class EarningsCalculator
{
    public const string Unit = "USD";

    public const string NotRevenueNote =
        "An estimate from assumed RPM (USD per 1,000 views), not YouTube revenue data: real RPM depends on audience, geography, season, ad mix and format, and not every view earns.";

    /// <summary>Caveats every earnings report states (video, views and channel, available or not).</summary>
    public static readonly IReadOnlyList<string> RequiredNotes =
    [
        NotRevenueNote,
        "Not all views are monetised: Shorts, ad-blocked, Premium, non-advertiser-friendly or unclaimed-content views may earn nothing.",
        "The channel may not be in the YouTube Partner Programme, in which case it may earn nothing from ads at all.",
        "RPM varies a lot by audience country and niche; treat the default range as a rough placeholder and set rpmLow and rpmHigh when you know better.",
    ];

    public static (CalculatedMetric Low, CalculatedMetric High) ForViews(long views, RpmRange rpm) =>
        Estimate(views, rpm, "estimated_earnings", "the views given");

    /// <summary>Same arithmetic for a non-integer view count, with a caller-chosen metric name prefix and window text.</summary>
    public static (CalculatedMetric Low, CalculatedMetric High) Estimate(double views, RpmRange rpm, string namePrefix, string? window) =>
        (Build($"{namePrefix}_low", views, rpm.Low, rpm, window), Build($"{namePrefix}_high", views, rpm.High, rpm, window));

    public static (CalculatedMetric Low, CalculatedMetric High) Unavailable(string namePrefix, string reason) =>
        (CalculatedMetric.Unavailable($"{namePrefix}_low", Unit, Formula, reason),
         CalculatedMetric.Unavailable($"{namePrefix}_high", Unit, Formula, reason));

    /// <summary>Linear blend of each bound by the Shorts share of views (0 = all long-form, 1 = all Shorts).</summary>
    public static RpmRange Blend(RpmRange longForm, RpmRange shorts, double shortsViewShare) => new(
        longForm.Low * (1 - shortsViewShare) + shorts.Low * shortsViewShare,
        longForm.High * (1 - shortsViewShare) + shorts.High * shortsViewShare,
        longForm.Origin == shorts.Origin ? longForm.Origin : "config");

    public const string Formula = "views ÷ 1,000 × RPM bound (USD per 1,000 views)";

    private static CalculatedMetric Build(string name, double views, double rpm, RpmRange range, string? window) => new(
        name,
        Statistics.Round(views / 1000d * rpm),
        Unit,
        Confidence.Low,
        Formula,
        window,
        1,
        [
            $"RPM {range.Low:0.####}-{range.High:0.####} USD per 1,000 views (origin: {range.Origin}).",
            .. RequiredNotes,
            CalculatedMetric.Disclaimer,
        ]);
}
