using System;

namespace KittenJeb.Game;

/// <summary>
/// Part ids of the Starship pack: KJV3_.
/// </summary>
internal static class ShipParts
{
    public const string V3 = "KJV3_";

    public static bool IsStarship(string id) => id.StartsWith(V3, StringComparison.Ordinal);
}
