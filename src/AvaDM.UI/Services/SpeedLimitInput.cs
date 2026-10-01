using System.Globalization;

namespace AvaDM.UI.Services;

/// <summary>Parsing of the MB/s fields (total limit, per-download limit): 1 MB = 1,048,576 bytes, 0.1 to 10000 MB/s.</summary>
public static class SpeedLimitInput
{
    public const decimal BytesPerMegabyte = 1024 * 1024;
    public const decimal MinMegabytes = 0.1m;
    public const decimal MaxMegabytes = 10000m;

    public static bool TryParse(string? text, out long bytesPerSecond)
    {
        bytesPerSecond = 0;
        if (!decimal.TryParse(text?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var mb)
            || mb < MinMegabytes || mb > MaxMegabytes)
            return false;

        bytesPerSecond = (long)Math.Round(mb * BytesPerMegabyte);
        return true;
    }

    public static string Message => $"Enter a speed from {MinMegabytes} to {MaxMegabytes:0} MB/s.";

    public static string Format(long bytesPerSecond) =>
        ((decimal)bytesPerSecond / BytesPerMegabyte).ToString("0.##", CultureInfo.InvariantCulture);
}
