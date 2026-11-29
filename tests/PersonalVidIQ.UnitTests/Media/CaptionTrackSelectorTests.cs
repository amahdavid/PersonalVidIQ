using PersonalVidIQ.Application.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class CaptionTrackSelectorTests
{
    private static readonly string[] English = ["en"];

    private static CaptionTrackInfo Manual(string lang) => new(lang, false, true);

    private static CaptionTrackInfo Auto(string lang, bool original) => new(lang, true, original);

    [Fact]
    public void Prefers_manual_over_auto_of_the_same_language()
    {
        var choice = CaptionTrackSelector.Choose([Auto("en", true), Manual("en")], English);

        Assert.NotNull(choice);
        Assert.False(choice.Track.IsAutomatic);
        Assert.Equal("en", choice.Track.Language);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void Uses_original_auto_track_when_there_is_no_manual_one()
    {
        var choice = CaptionTrackSelector.Choose([Auto("en", true), Auto("fr", false)], English);

        Assert.NotNull(choice);
        Assert.True(choice.Track.IsAutomatic);
        Assert.Equal("en", choice.Track.Language);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void Spanish_video_with_manual_spanish_returns_it_with_a_note()
    {
        var choice = CaptionTrackSelector.Choose([Manual("es"), Auto("en", false)], English);

        Assert.NotNull(choice);
        Assert.Equal("es", choice.Track.Language);
        Assert.False(choice.Track.IsAutomatic);
        Assert.Contains("not in the requested language", choice.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Spanish_video_with_only_auto_captions_never_gets_the_english_translation()
    {
        var choice = CaptionTrackSelector.Choose([Auto("es", true), Auto("en", false)], English);

        Assert.NotNull(choice);
        Assert.Equal("es", choice.Track.Language);
        Assert.NotNull(choice.Note);
    }

    [Fact]
    public void Only_translated_tracks_gives_null()
    {
        Assert.Null(CaptionTrackSelector.Choose([Auto("en", false), Auto("fr", false)], English));
        Assert.Null(CaptionTrackSelector.Choose([], English));
    }

    [Fact]
    public void Orig_track_matches_its_base_language()
    {
        var choice = CaptionTrackSelector.Choose([Auto("en-orig", true), Auto("fr", false)], English);

        Assert.NotNull(choice);
        Assert.Equal("en-orig", choice.Track.Language);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void Manual_track_in_a_regional_variant_matches_the_base_language()
    {
        var choice = CaptionTrackSelector.Choose([Manual("en-GB")], English);

        Assert.NotNull(choice);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void Honours_preference_order()
    {
        var choice = CaptionTrackSelector.Choose([Manual("en"), Manual("de")], ["de", "en"]);

        Assert.Equal("de", choice!.Track.Language);
    }

    [Fact]
    public void Language_code_strips_the_orig_suffix()
    {
        Assert.Equal("en", CaptionTrackSelector.LanguageCode("en-orig"));
        Assert.Equal("en-GB", CaptionTrackSelector.LanguageCode("en-GB"));
    }
}
