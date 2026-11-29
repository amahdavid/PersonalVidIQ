using PersonalVidIQ.Infrastructure.Media;

namespace PersonalVidIQ.UnitTests.Media;

public sealed class MediaTempFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pvidiq-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Create_makes_a_new_folder_under_the_root()
    {
        var a = MediaTempFolder.Create(_root);
        var b = MediaTempFolder.Create(_root);

        Assert.True(Directory.Exists(a));
        Assert.NotEqual(a, b);
        Assert.Equal(_root, Path.GetDirectoryName(a));
    }

    [Fact]
    public void CleanupStale_keeps_recent_folders()
    {
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var old = MediaTempFolder.Create(_root);
        var recent = MediaTempFolder.Create(_root);
        Directory.SetLastWriteTimeUtc(old, now.AddHours(-2).UtcDateTime);
        Directory.SetLastWriteTimeUtc(recent, now.AddMinutes(-10).UtcDateTime);

        MediaTempFolder.CleanupStale(now, TimeSpan.FromHours(1), _root);

        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void CleanupStale_with_no_root_folder_does_nothing()
    {
        MediaTempFolder.CleanupStale(DateTimeOffset.UtcNow, TimeSpan.FromHours(1), _root);
    }
}
