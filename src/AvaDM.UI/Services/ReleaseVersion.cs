namespace AvaDM.UI.Services;

/// <summary>A release version with SemVer 2.0 precedence: <c>4.1.1-rc.1</c> is older than <c>4.1.1</c>. <see cref="System.Version"/>
/// can't carry a pre-release suffix, and the assembly version drops it, so the update check compares these instead.
/// Build metadata (<c>+sha</c>) is ignored, as SemVer says.</summary>
public sealed record ReleaseVersion(int Major, int Minor, int Patch, IReadOnlyList<string> PreRelease) : IComparable<ReleaseVersion>
{
    public bool IsPreRelease => PreRelease.Count > 0;

    /// <summary>Parses <c>4.1.1</c>, <c>v4.1.1</c>, <c>4.1.1-rc.1</c> and <c>4.1.1-rc.1+abc123</c>. Anything else (two parts, a
    /// non-numeric core, an empty or malformed pre-release) is not a release version and returns null.</summary>
    public static ReleaseVersion? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var s = text.Trim().TrimStart('v', 'V');
        var plus = s.IndexOf('+');
        if (plus >= 0)
            s = s[..plus];

        var preRelease = Array.Empty<string>();
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            preRelease = s[(dash + 1)..].Split('.');
            s = s[..dash];
            if (preRelease.Any(id => id.Length == 0 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
                return null;
        }

        var core = s.Split('.');
        if (core.Length != 3 || !core.All(IsNumber))
            return null;

        return new ReleaseVersion(int.Parse(core[0]), int.Parse(core[1]), int.Parse(core[2]), preRelease);
    }

    private static bool IsNumber(string part) => part.Length > 0 && part.All(char.IsAsciiDigit) && part.Length < 10;

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
            return 1;

        var core = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (core != 0)
            return core;

        // A version with a pre-release is lower than the same version without one.
        if (!IsPreRelease || !other.IsPreRelease)
            return IsPreRelease == other.IsPreRelease ? 0 : IsPreRelease ? -1 : 1;

        for (var i = 0; i < Math.Min(PreRelease.Count, other.PreRelease.Count); i++)
        {
            var result = CompareIdentifier(PreRelease[i], other.PreRelease[i]);
            if (result != 0)
                return result;
        }

        return PreRelease.Count.CompareTo(other.PreRelease.Count);
    }

    /// <summary>Numeric identifiers compare as numbers and rank below alphanumeric ones, which compare ordinally.</summary>
    private static int CompareIdentifier(string a, string b)
    {
        var aNumeric = a.All(char.IsAsciiDigit);
        var bNumeric = b.All(char.IsAsciiDigit);
        if (aNumeric && bNumeric)
            return decimal.Parse(a).CompareTo(decimal.Parse(b));
        if (aNumeric != bNumeric)
            return aNumeric ? -1 : 1;
        return string.CompareOrdinal(a, b);
    }

    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    /// <summary>Equality by precedence, so records with equal parts are equal whatever list instance holds the identifiers.</summary>
    public bool Equals(ReleaseVersion? other) => other is not null && CompareTo(other) == 0;

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, string.Join('.', PreRelease));

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (IsPreRelease ? "-" + string.Join('.', PreRelease) : string.Empty);
}
