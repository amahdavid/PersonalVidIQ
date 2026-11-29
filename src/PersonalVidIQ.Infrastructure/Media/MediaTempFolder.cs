namespace PersonalVidIQ.Infrastructure.Media;

/// <summary>Scratch folders under the system temp dir (personalvidiq/&lt;guid&gt;) for downloaded captions and video.</summary>
public static class MediaTempFolder
{
    public static string DefaultRoot => Path.Combine(Path.GetTempPath(), "personalvidiq");

    public static string Create(string? root = null)
    {
        var path = Path.Combine(root ?? DefaultRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Deletes folders last written more than <paramref name="maxAge"/> ago. Only old folders go, so a second
    /// server running at the same time keeps its in-use ones.
    /// </summary>
    public static void CleanupStale(DateTimeOffset now, TimeSpan maxAge, string? root = null)
    {
        var dir = root ?? DefaultRoot;
        if (!Directory.Exists(dir))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(dir))
        {
            var lastWrite = new DateTimeOffset(Directory.GetLastWriteTimeUtc(folder), TimeSpan.Zero);
            if (now - lastWrite > maxAge)
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // In use or locked; the next startup retries.
                }
            }
        }
    }
}
