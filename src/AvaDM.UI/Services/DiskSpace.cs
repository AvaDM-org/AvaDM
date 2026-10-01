namespace AvaDM.UI.Services;

/// <summary>Free disk space for a destination folder that may not exist yet.</summary>
public static class DiskSpace
{
    /// <summary>Free bytes on the drive holding <paramref name="directory"/> (the nearest existing parent is used);
    /// <c>null</c> when it can't be determined.</summary>
    public static long? GetFreeBytes(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return null;

        try
        {
            var path = Path.GetFullPath(directory);
            while (!string.IsNullOrEmpty(path) && !Directory.Exists(path))
                path = Path.GetDirectoryName(path);

            return string.IsNullOrEmpty(path) ? null : new DriveInfo(path).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
