using System.ComponentModel.DataAnnotations;

namespace PersonalVidIQ.Application.Options;

/// <summary>
/// Default RPM assumptions for estimate_earnings, in USD per 1,000 views. They are plain assumptions, not YouTube data:
/// real RPM varies by audience, season and format, so override them per call or here.
/// </summary>
public sealed class EarningsOptions : IValidatableObject
{
    public const string SectionName = "Earnings";

    [Range(0, 1000)]
    public double LongFormRpmLow { get; set; } = 1.00;

    [Range(0, 1000)]
    public double LongFormRpmHigh { get; set; } = 5.00;

    [Range(0, 1000)]
    public double ShortsRpmLow { get; set; } = 0.02;

    [Range(0, 1000)]
    public double ShortsRpmHigh { get; set; } = 0.10;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (LongFormRpmLow > LongFormRpmHigh)
        {
            yield return new ValidationResult("LongFormRpmLow must not exceed LongFormRpmHigh.", [nameof(LongFormRpmLow)]);
        }

        if (ShortsRpmLow > ShortsRpmHigh)
        {
            yield return new ValidationResult("ShortsRpmLow must not exceed ShortsRpmHigh.", [nameof(ShortsRpmLow)]);
        }
    }
}
