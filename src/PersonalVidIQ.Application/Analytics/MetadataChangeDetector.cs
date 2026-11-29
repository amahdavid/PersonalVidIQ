using System.Security.Cryptography;
using System.Text;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.Application.Analytics;

[Flags]
public enum MetadataChange
{
    None = 0,
    Title = 1,
    Description = 2,
    Tags = 4,
    Thumbnail = 8,
}

/// <summary>Compares two metadata versions of one video. Pure and deterministic.</summary>
public static class MetadataChangeDetector
{
    private const MetadataChange Everything = MetadataChange.Title | MetadataChange.Description | MetadataChange.Tags | MetadataChange.Thumbnail;

    /// <summary>
    /// What changed from <paramref name="previous"/> to <paramref name="current"/>. With no previous version everything is
    /// new (a baseline, not a change). The thumbnail counts as changed when its URL changes, or when both image hashes are
    /// known and differ; a hash appearing for the first time is not a change.
    /// </summary>
    public static MetadataChange Compare(VideoMetadataVersion? previous, VideoMetadataVersion current)
    {
        if (previous is null)
        {
            return Everything;
        }

        var change = MetadataChange.None;
        if (!string.Equals(previous.Title, current.Title, StringComparison.Ordinal))
        {
            change |= MetadataChange.Title;
        }

        if (!string.Equals(previous.DescriptionHash, current.DescriptionHash, StringComparison.Ordinal))
        {
            change |= MetadataChange.Description;
        }

        if (!string.Equals(previous.TagsHash, current.TagsHash, StringComparison.Ordinal))
        {
            change |= MetadataChange.Tags;
        }

        if (!SameThumbnail(previous.ThumbnailUrl, current.ThumbnailUrl) || ImageChanged(previous, current))
        {
            change |= MetadataChange.Thumbnail;
        }

        return change;
    }

    private static readonly string[] Variants = ["maxresdefault", "sddefault", "hqdefault", "mqdefault", "default"];

    /// <summary>True when the two URLs point at the same thumbnail, ignoring resolution and format variants.</summary>
    public static bool SameThumbnail(string? a, string? b) => string.Equals(ThumbnailKey(a), ThumbnailKey(b), StringComparison.Ordinal);

    /// <summary>
    /// A comparison key for a thumbnail URL. YouTube serves one thumbnail in several sizes and formats
    /// (i.ytimg.com/vi/&lt;id&gt;/hqdefault.jpg, /maxresdefault.jpg, /vi_webp/&lt;id&gt;/sddefault.webp, ..., also with a
    /// "_live" suffix), and the API's best size changes after HD processing. Those all map to one key; any other URL is its own key.
    /// </summary>
    public static string? ThumbnailKey(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Host, "i.ytimg.com", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 3)
        {
            return url;
        }

        var extension = segments[0] switch
        {
            "vi" => ".jpg",
            "vi_webp" => ".webp",
            _ => null,
        };
        if (extension is null || !segments[2].EndsWith(extension, StringComparison.Ordinal))
        {
            return url;
        }

        var name = segments[2][..^extension.Length];
        var live = name.EndsWith("_live", StringComparison.Ordinal);
        var core = live ? name[..^"_live".Length] : name;
        return Variants.Contains(core, StringComparer.Ordinal)
            ? $"i.ytimg.com/{segments[1]}/default{(live ? "_live" : "")}"
            : url;
    }

    /// <summary>True when both thumbnail image hashes are known and differ.</summary>
    public static bool ImageChanged(VideoMetadataVersion previous, VideoMetadataVersion current) =>
        previous.ThumbnailHash is not null && current.ThumbnailHash is not null &&
        !string.Equals(previous.ThumbnailHash, current.ThumbnailHash, StringComparison.Ordinal);

    /// <summary>Lower-case SHA-256 hex of the UTF-8 text.</summary>
    public static string HashText(string text) => Hex(Encoding.UTF8.GetBytes(text));

    /// <summary>Hash of the tags in order. A separator that can't appear in a tag keeps ["ab","c"] and ["a","bc"] apart.</summary>
    public static string HashTags(IEnumerable<string> tags) => HashText(string.Join('\u001f', tags));

    /// <summary>Lower-case SHA-256 hex of the bytes.</summary>
    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
