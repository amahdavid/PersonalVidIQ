namespace PersonalVidIQ.Application.YouTube;

/// <summary>YouTube Analytics dates are Pacific days (the same day the quota resets on).</summary>
public static class PacificDay
{
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

    public static DateOnly Of(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Pacific).DateTime);

    public static DateOnly Yesterday(DateTimeOffset now) => Of(now).AddDays(-1);
}
