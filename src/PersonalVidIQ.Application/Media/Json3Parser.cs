using System.Text;
using System.Text.Json;

namespace PersonalVidIQ.Application.Media;

public sealed record CaptionSegment(double StartSeconds, double DurationSeconds, string Text)
{
    public double EndSeconds => StartSeconds + DurationSeconds;
}

/// <summary>Reads YouTube's json3 caption format (as written by yt-dlp) into plain timed segments.</summary>
public static class Json3Parser
{
    /// <param name="isAutomatic">Rolling-caption de-duplication runs only for auto-generated tracks; manual cues are kept as written.</param>
    public static IReadOnlyList<CaptionSegment> Parse(string json, bool isAutomatic = false)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("events", out var events) || events.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var segments = new List<CaptionSegment>();
        string? lastFull = null;

        foreach (var ev in events.EnumerateArray())
        {
            if (!ev.TryGetProperty("segs", out var segs) || segs.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var text = Normalise(segs);
            if (text.Length == 0)
            {
                continue;
            }

            var start = Millis(ev, "tStartMs") / 1000.0;
            var duration = Millis(ev, "dDurationMs") / 1000.0;

            // Auto captions roll: each event repeats the previous text (and sometimes extends it).
            if (isAutomatic && lastFull is not null && text == lastFull && segments.Count > 0)
            {
                var previous = segments[^1];
                segments[^1] = previous with { DurationSeconds = Math.Max(previous.DurationSeconds, start + duration - previous.StartSeconds) };
            }
            else if (isAutomatic && lastFull is not null && text.StartsWith(lastFull + " ", StringComparison.Ordinal))
            {
                segments.Add(new CaptionSegment(start, duration, text[lastFull.Length..].Trim()));
            }
            else
            {
                segments.Add(new CaptionSegment(start, duration, text));
            }

            lastFull = text;
        }

        // Rolling windows overlap in time; keep each segment from running into the next.
        for (var i = 0; i < segments.Count - 1; i++)
        {
            var gap = segments[i + 1].StartSeconds - segments[i].StartSeconds;
            if (segments[i].DurationSeconds > gap && gap >= 0)
            {
                segments[i] = segments[i] with { DurationSeconds = gap };
            }
        }

        return segments;
    }

    private static string Normalise(JsonElement segs)
    {
        var builder = new StringBuilder();
        foreach (var seg in segs.EnumerateArray())
        {
            if (seg.TryGetProperty("utf8", out var utf8) && utf8.ValueKind == JsonValueKind.String)
            {
                builder.Append(utf8.GetString());
            }
        }

        var collapsed = new StringBuilder(builder.Length);
        var space = false;
        foreach (var c in builder.ToString())
        {
            if (char.IsWhiteSpace(c))
            {
                space = collapsed.Length > 0;
                continue;
            }

            if (space)
            {
                collapsed.Append(' ');
                space = false;
            }

            collapsed.Append(c);
        }

        return collapsed.ToString();
    }

    private static double Millis(JsonElement ev, string name) =>
        ev.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
}
