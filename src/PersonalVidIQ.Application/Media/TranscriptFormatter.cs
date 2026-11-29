using System.Globalization;
using System.Text;

namespace PersonalVidIQ.Application.Media;

public sealed record FormattedTranscript(string Text, int WordCount, bool Truncated, double? ContinueFromSeconds);

/// <summary>Turns segments into roughly 30-second paragraphs, optionally with [mm:ss] stamps, cut to a character budget.</summary>
public static class TranscriptFormatter
{
    private const double ParagraphSeconds = 30;
    private const string Separator = "\n\n";

    private sealed class Paragraph(double start)
    {
        public double Start { get; } = start;

        public StringBuilder Text { get; } = new();

        public int Words { get; set; }

        public double End { get; set; } = start;
    }

    /// <summary>One ~30 s block of transcript text and the time it spans.</summary>
    public sealed record TranscriptParagraph(double StartSeconds, double EndSeconds, string Text);

    /// <summary>The same ~30 s paragraphs <see cref="Format"/> builds, without stamps or a size limit.</summary>
    public static IReadOnlyList<TranscriptParagraph> Paragraphs(IReadOnlyList<CaptionSegment> segments) =>
        BuildParagraphs(segments, int.MaxValue)
            .Select(p => new TranscriptParagraph(p.Start, p.End, p.Text.ToString()))
            .ToList();

    public static FormattedTranscript Format(IReadOnlyList<CaptionSegment> segments, bool timestamps, double? start, double? end, int maxChars)
    {
        var inRange = segments
            .Where(s => (end is null || s.StartSeconds < end) && (start is null || s.StartSeconds >= start || s.EndSeconds > start))
            .ToList();

        // Leave room for the "[mm:ss] " stamp so a paragraph can always fit when it is the only one.
        var paragraphBudget = Math.Max(1, maxChars - (timestamps ? 12 : 0));
        var paragraphs = BuildParagraphs(inRange, paragraphBudget);

        var output = new StringBuilder();
        var words = 0;
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var paragraph = paragraphs[i];
            var rendered = timestamps ? $"[{Stamp(paragraph.Start)}] {paragraph.Text}" : paragraph.Text.ToString();
            var added = (output.Length == 0 ? 0 : Separator.Length) + rendered.Length;
            if (output.Length + added > maxChars)
            {
                if (output.Length == 0)
                {
                    // A single segment longer than the whole budget: cut it so the caller still makes progress.
                    output.Append(rendered.AsSpan(0, Math.Min(rendered.Length, maxChars)));
                    words += paragraph.Words;
                    i++;
                }

                return new FormattedTranscript(output.ToString(), words, true, i < paragraphs.Count ? paragraphs[i].Start : null);
            }

            if (output.Length > 0)
            {
                output.Append(Separator);
            }

            output.Append(rendered);
            words += paragraph.Words;
        }

        return new FormattedTranscript(output.ToString(), words, false, null);
    }

    private static List<Paragraph> BuildParagraphs(IEnumerable<CaptionSegment> segments, int paragraphBudget)
    {
        var paragraphs = new List<Paragraph>();
        Paragraph? current = null;
        foreach (var segment in segments)
        {
            var needsNew = current is null
                || segment.StartSeconds - current.Start >= ParagraphSeconds
                || current.Text.Length + 1 + segment.Text.Length > paragraphBudget;
            if (needsNew)
            {
                current = new Paragraph(segment.StartSeconds);
                paragraphs.Add(current);
            }

            if (current!.Text.Length > 0)
            {
                current.Text.Append(' ');
            }

            current.Text.Append(segment.Text);
            current.Words += CountWords(segment.Text);
            current.End = Math.Max(current.End, segment.EndSeconds);
        }

        return paragraphs;
    }

    public static string Stamp(double seconds)
    {
        var total = (long)Math.Floor(seconds);
        var h = total / 3600;
        var m = total % 3600 / 60;
        var s = total % 60;
        return h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{s:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{m:00}:{s:00}");
    }

    private static int CountWords(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}
