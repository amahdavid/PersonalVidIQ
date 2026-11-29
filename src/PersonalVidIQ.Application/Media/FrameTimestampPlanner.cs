namespace PersonalVidIQ.Application.Media;

/// <summary>Picks evenly spaced frame times. A whole-video request keeps off the first and last percent (usually black or an end card).</summary>
public static class FrameTimestampPlanner
{
    public const int MinFrames = 4;
    public const int MaxFrames = 20;

    public static IReadOnlyList<double> Plan(double durationSeconds, int frames, double? start, double? end)
    {
        var count = Math.Clamp(frames, MinFrames, MaxFrames);
        var duration = Math.Max(0, durationSeconds);
        var wholeVideo = start is null && end is null;

        var lo = wholeVideo ? duration * 0.01 : Math.Clamp(start ?? 0, 0, duration);
        var hi = wholeVideo ? duration * 0.99 : Math.Clamp(end ?? duration, 0, duration);
        if (hi <= lo)
        {
            return [Math.Round(lo, 2)];
        }

        // Midpoints of equal slices keep every frame strictly inside the range.
        var step = (hi - lo) / count;
        return Enumerable.Range(0, count).Select(i => Math.Round(lo + ((i + 0.5) * step), 2)).ToList();
    }
}
