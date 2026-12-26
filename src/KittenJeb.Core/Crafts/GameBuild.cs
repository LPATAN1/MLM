using System.Text.RegularExpressions;

namespace KittenJeb.Core.Crafts;

/// <summary>The game build MLM needs. KSA's versions end in a revision that only grows (2026.12.16.6121), so that number alone is compared.</summary>
public static class GameBuild
{
    public const int Needed = 6121;
    public const string NeededText = "2026.12.16.6121";

    /// <summary>The revision of "v2026.12.16.6121" (0 = cannot be read).</summary>
    public static int Revision(string? version)
    {
        Match m = Regex.Match(version ?? "", @"^\D*\d+\.\d+\.\d+\.(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out int r) ? r : 0;
    }

    /// <summary>Older than MLM needs. A version that cannot be read is let through.</summary>
    public static bool TooOld(string? version) => Revision(version) is > 0 and < Needed;
}
