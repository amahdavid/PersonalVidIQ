using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class Json3ParserTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "media", name));

    [Fact]
    public void Parses_events_into_segments()
    {
        var segments = Json3Parser.Parse(Fixture("captions-manual.json3"));

        Assert.Equal(0.0, segments[0].StartSeconds);
        Assert.Equal("hello everyone", segments[0].Text);
        Assert.Equal(2.5, segments[0].DurationSeconds);
        Assert.Equal("welcome to the channel", segments[1].Text);
        Assert.Equal("today we look at tactics", segments[2].Text);
    }

    [Fact]
    public void Drops_newline_only_and_empty_append_events()
    {
        var segments = Json3Parser.Parse(Fixture("captions-manual.json3"));

        Assert.Equal(3, segments.Count);
        Assert.All(segments, s => Assert.False(string.IsNullOrWhiteSpace(s.Text)));
    }

    [Fact]
    public void Collapses_rolling_auto_caption_duplicates()
    {
        var segments = Json3Parser.Parse(Fixture("captions-auto.json3"), isAutomatic: true);

        for (var i = 1; i < segments.Count; i++)
        {
            Assert.NotEqual(segments[i - 1].Text, segments[i].Text);
        }

        Assert.Equal(["so today", "we talk", "about football"], segments.Select(s => s.Text).ToArray());
        Assert.Equal([0.0, 4.0, 8.0], segments.Select(s => s.StartSeconds).ToArray());
    }

    [Fact]
    public void Segments_do_not_overlap_the_next_one()
    {
        var segments = Json3Parser.Parse(Fixture("captions-auto.json3"), isAutomatic: true);

        for (var i = 1; i < segments.Count; i++)
        {
            Assert.True(segments[i - 1].StartSeconds + segments[i - 1].DurationSeconds <= segments[i].StartSeconds + 1e-9);
        }
    }

    [Fact]
    public void Manual_cues_that_extend_the_previous_one_are_kept_intact()
    {
        var segments = Json3Parser.Parse("""{"events":[{"tStartMs":0,"dDurationMs":1000,"segs":[{"utf8":"No."}]},{"tStartMs":1000,"dDurationMs":1000,"segs":[{"utf8":"No. way"}]}]}""");

        Assert.Equal(["No.", "No. way"], segments.Select(s => s.Text).ToArray());
    }

    [Fact]
    public void Manual_cues_that_repeat_are_both_kept()
    {
        var segments = Json3Parser.Parse("""{"events":[{"tStartMs":0,"dDurationMs":1000,"segs":[{"utf8":"Yeah."}]},{"tStartMs":1000,"dDurationMs":1000,"segs":[{"utf8":"Yeah."}]}]}""");

        Assert.Equal(["Yeah.", "Yeah."], segments.Select(s => s.Text).ToArray());
    }

    [Fact]
    public void Empty_or_eventless_json_gives_no_segments()
    {
        Assert.Empty(Json3Parser.Parse("{}"));
        Assert.Empty(Json3Parser.Parse("{\"events\":[]}"));
    }
}
