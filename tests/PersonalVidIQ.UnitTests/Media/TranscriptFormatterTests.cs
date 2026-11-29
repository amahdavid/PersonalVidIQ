using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class TranscriptFormatterTests
{
    private static CaptionSegment Seg(double start, string text = "words here") => new(start, 5, text);

    [Fact]
    public void Groups_into_about_30_second_paragraphs_with_mm_ss()
    {
        var segments = new[] { Seg(0), Seg(10), Seg(20), Seg(31), Seg(40) };

        var result = TranscriptFormatter.Format(segments, timestamps: true, null, null, 10_000);

        var paragraphs = result.Text.Split("\n\n");
        Assert.Equal(2, paragraphs.Length);
        Assert.StartsWith("[00:00] ", paragraphs[0], StringComparison.Ordinal);
        Assert.StartsWith("[00:31] ", paragraphs[1], StringComparison.Ordinal);
        Assert.False(result.Truncated);
        Assert.Null(result.ContinueFromSeconds);
        Assert.Equal(10, result.WordCount);
    }

    [Fact]
    public void Hours_use_h_mm_ss()
    {
        var result = TranscriptFormatter.Format([Seg(3725)], timestamps: true, null, null, 10_000);

        Assert.StartsWith("[1:02:05] ", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Timestamps_can_be_left_out()
    {
        var result = TranscriptFormatter.Format([Seg(0, "one two"), Seg(40, "three")], timestamps: false, null, null, 10_000);

        Assert.Equal("one two\n\nthree", result.Text);
    }

    [Fact]
    public void Applies_range()
    {
        var segments = Enumerable.Range(0, 20).Select(i => Seg(i * 10, $"s{i}")).ToArray();

        var result = TranscriptFormatter.Format(segments, timestamps: false, start: 60, end: 120, 10_000);

        Assert.Contains("s6", result.Text, StringComparison.Ordinal);
        Assert.Contains("s11", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("s5 ", result.Text + " ", StringComparison.Ordinal);
        Assert.DoesNotContain("s12", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Truncates_at_last_whole_paragraph()
    {
        var segments = Enumerable.Range(0, 10).Select(i => Seg(i * 31, "alpha beta gamma delta epsilon zeta eta theta")).ToArray();

        var result = TranscriptFormatter.Format(segments, timestamps: true, null, null, maxChars: 200);

        Assert.True(result.Text.Length <= 200);
        Assert.True(result.Truncated);
        var paragraphCount = result.Text.Split("\n\n").Length;
        Assert.Equal(paragraphCount * 31.0, result.ContinueFromSeconds);
        Assert.False(result.Text.EndsWith("\n", StringComparison.Ordinal));
    }

    [Fact]
    public void A_single_oversized_paragraph_is_split_so_progress_is_made()
    {
        var segments = Enumerable.Range(0, 50).Select(i => Seg(i, "word word word word word word")).ToArray();

        var result = TranscriptFormatter.Format(segments, timestamps: true, null, null, maxChars: 150);

        Assert.True(result.Text.Length <= 150);
        Assert.True(result.Truncated);
        Assert.True(result.ContinueFromSeconds > 0);
    }

    [Fact]
    public void Empty_input_gives_empty_text()
    {
        var result = TranscriptFormatter.Format([], timestamps: true, null, null, 1000);

        Assert.Equal(string.Empty, result.Text);
        Assert.Equal(0, result.WordCount);
        Assert.False(result.Truncated);
    }
}
