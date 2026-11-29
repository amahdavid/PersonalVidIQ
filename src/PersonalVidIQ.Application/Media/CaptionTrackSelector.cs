namespace PersonalVidIQ.Application.Media;

public sealed record TrackChoice(CaptionTrackInfo Track, string? Note);

/// <summary>
/// Chooses which caption track to read. Machine translations (auto tracks that are not the video's own language)
/// are never chosen; the order is preferred-language manual, preferred-language original auto, any manual, any original auto.
/// </summary>
public static class CaptionTrackSelector
{
    public static TrackChoice? Choose(IReadOnlyList<CaptionTrackInfo> tracks, IReadOnlyList<string> preferredLanguages)
    {
        var usable = tracks.Where(t => !t.IsAutomatic || t.IsOriginalLanguage).ToList();

        foreach (var preferred in preferredLanguages)
        {
            var wanted = BaseLanguage(preferred);
            var match = usable.FirstOrDefault(t => !t.IsAutomatic && BaseLanguage(t.Language) == wanted)
                ?? usable.FirstOrDefault(t => t.IsAutomatic && BaseLanguage(t.Language) == wanted);
            if (match is not null)
            {
                return new TrackChoice(match, null);
            }
        }

        var fallback = usable.FirstOrDefault(t => !t.IsAutomatic) ?? usable.FirstOrDefault();
        if (fallback is null)
        {
            return null;
        }

        return new TrackChoice(fallback, LanguageNote(preferredLanguages, fallback.Language, fallback.IsAutomatic));
    }

    /// <summary>The "not in the requested language" note, or null when the track's language matches one of the requested ones.</summary>
    public static string? LanguageNote(IReadOnlyList<string> requestedLanguages, string trackLanguage, bool isAutomatic)
    {
        var have = BaseLanguage(trackLanguage);
        if (requestedLanguages.Any(r => BaseLanguage(r) == have))
        {
            return null;
        }

        var kind = isAutomatic ? "auto-generated" : "manual";
        return $"No captions in the requested language ({string.Join(", ", requestedLanguages)}). Returned the video's own {kind} '{LanguageCode(trackLanguage)}' captions, which are not in the requested language. Machine translations are never used.";
    }

    /// <summary>yt-dlp marks a video's original auto track as "xx-orig"; the language itself is "xx".</summary>
    public static string LanguageCode(string key) =>
        key.EndsWith("-orig", StringComparison.OrdinalIgnoreCase) ? key[..^"-orig".Length] : key;

    private static string BaseLanguage(string code)
    {
        var language = LanguageCode(code);
        var dash = language.IndexOf('-', StringComparison.Ordinal);
        return (dash < 0 ? language : language[..dash]).ToLowerInvariant();
    }
}
