using PersonalVidIQ.Application.Analytics;
using PersonalVidIQ.Domain.Entities;

namespace PersonalVidIQ.UnitTests.Analytics;

public sealed class MetadataChangeDetectorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private static VideoMetadataVersion Version(
        string title = "Title",
        string description = "desc",
        string[]? tags = null,
        string? url = "https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg",
        string? hash = "hash1") => new()
    {
        Title = title,
        DescriptionHash = MetadataChangeDetector.HashText(description),
        TagsHash = MetadataChangeDetector.HashTags(tags ?? ["a", "b"]),
        ThumbnailUrl = url,
        ThumbnailHash = hash,
        CapturedAtUtc = T0,
    };

    [Fact]
    public void Same_fields_is_none() =>
        Assert.Equal(MetadataChange.None, MetadataChangeDetector.Compare(Version(), Version()));

    [Fact]
    public void New_title_is_title() =>
        Assert.Equal(MetadataChange.Title, MetadataChangeDetector.Compare(Version(), Version(title: "New title")));

    [Fact]
    public void Same_url_and_new_hash_is_thumbnail() =>
        Assert.Equal(MetadataChange.Thumbnail, MetadataChangeDetector.Compare(Version(), Version(hash: "hash2")));

    [Fact]
    public void Previous_hash_null_is_not_thumbnail() =>
        Assert.Equal(MetadataChange.None, MetadataChangeDetector.Compare(Version(hash: null), Version(hash: "hash2")));

    [Fact]
    public void Current_hash_null_is_not_thumbnail() =>
        Assert.Equal(MetadataChange.None, MetadataChangeDetector.Compare(Version(), Version(hash: null)));

    [Fact]
    public void Url_change_is_thumbnail() =>
        Assert.Equal(MetadataChange.Thumbnail, MetadataChangeDetector.Compare(Version(), Version(url: "https://i.ytimg.com/vi/aaaaaaaaaaa/hq2.jpg")));

    [Fact]
    public void Description_edit_is_description() =>
        Assert.Equal(MetadataChange.Description, MetadataChangeDetector.Compare(Version(), Version(description: "desc, edited")));

    [Fact]
    public void Tag_edit_is_tags() =>
        Assert.Equal(MetadataChange.Tags, MetadataChangeDetector.Compare(Version(), Version(tags: ["a", "c"])));

    [Fact]
    public void Several_changes_combine() =>
        Assert.Equal(
            MetadataChange.Title | MetadataChange.Description,
            MetadataChangeDetector.Compare(Version(), Version(title: "New", description: "other")));

    [Fact]
    public void No_previous_version_is_new_not_none() =>
        Assert.NotEqual(MetadataChange.None, MetadataChangeDetector.Compare(null, Version()));

    [Fact]
    public void Hashes_are_sha256_hex_and_tags_are_not_ambiguous()
    {
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", MetadataChangeDetector.HashText("hello"));
        Assert.NotEqual(MetadataChangeDetector.HashTags(["ab", "c"]), MetadataChangeDetector.HashTags(["a", "bc"]));
    }

    [Theory]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", "https://i.ytimg.com/vi/aaaaaaaaaaa/maxresdefault.jpg")]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/default.jpg", "https://i.ytimg.com/vi/aaaaaaaaaaa/sddefault.jpg")]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/mqdefault.jpg", "https://i.ytimg.com/vi_webp/aaaaaaaaaaa/maxresdefault.webp")]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault_live.jpg", "https://i.ytimg.com/vi/aaaaaaaaaaa/maxresdefault_live.jpg")]
    public void Resolution_variant_of_the_same_video_is_not_a_thumbnail_change(string before, string after) =>
        Assert.Equal(MetadataChange.None, MetadataChangeDetector.Compare(Version(url: before), Version(url: after)));

    [Theory]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", "https://i.ytimg.com/vi/bbbbbbbbbbb/hqdefault.jpg")]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", "https://i.ytimg.com/vi/aaaaaaaaaaa/hq1.jpg")]
    [InlineData("https://yt3.ggpht.com/a.jpg", "https://yt3.ggpht.com/b.jpg")]
    [InlineData("https://example.com/vi/aaaaaaaaaaa/hqdefault.jpg", "https://example.com/vi/aaaaaaaaaaa/maxresdefault.jpg")]
    [InlineData("https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg", null)]
    public void Different_video_or_non_variant_url_change_is_a_thumbnail_change(string before, string? after) =>
        Assert.Equal(MetadataChange.Thumbnail, MetadataChangeDetector.Compare(Version(url: before), Version(url: after)));

    [Fact]
    public void Variant_change_with_a_new_image_hash_is_still_a_thumbnail_change() =>
        Assert.Equal(
            MetadataChange.Thumbnail,
            MetadataChangeDetector.Compare(
                Version(url: "https://i.ytimg.com/vi/aaaaaaaaaaa/hqdefault.jpg"),
                Version(url: "https://i.ytimg.com/vi/aaaaaaaaaaa/maxresdefault.jpg", hash: "hash2")));
}
