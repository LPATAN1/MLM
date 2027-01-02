using System;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// The colour of the glow comes from the gas being heated: N2/O2 (Earth) pink-orange, CO2 (Mars, Venus) the blue-white
/// of the CO bands, N2/CH4 (Titan) the violet of CN, H2/He (the giants) the magenta-red of hydrogen. Earth and any world
/// not listed use the colours in the settings.
/// </summary>
internal static class Palette
{
    // glow, hot glow, trail, outer trail, wrap rim, tail
    private static readonly float[][] Co2 =
    {
        new[] { 0.62f, 0.58f, 1.0f }, new[] { 0.85f, 0.82f, 1.0f }, new[] { 0.68f, 0.62f, 1.0f },
        new[] { 0.5f, 0.45f, 0.95f }, new[] { 0.55f, 0.65f, 1.0f }, new[] { 0.38f, 0.32f, 0.85f },
    };
    private static readonly float[][] Titan =
    {
        new[] { 0.82f, 0.42f, 1.0f }, new[] { 0.95f, 0.72f, 1.0f }, new[] { 0.86f, 0.46f, 1.0f },
        new[] { 0.7f, 0.36f, 0.95f }, new[] { 0.62f, 0.46f, 1.0f }, new[] { 0.46f, 0.3f, 0.9f },
    };
    private static readonly float[][] Hydrogen =
    {
        new[] { 1.0f, 0.36f, 0.6f }, new[] { 1.0f, 0.62f, 0.86f }, new[] { 1.0f, 0.42f, 0.7f },
        new[] { 0.9f, 0.3f, 0.6f }, new[] { 0.85f, 0.42f, 1.0f }, new[] { 0.6f, 0.3f, 0.85f },
    };
    private static readonly float[] Scale = { 0.8f, 0.9f, 1f, 1f, 1f, 0.5f };

    private static float[][]? For(string id)
    {
        string n = id.ToLowerInvariant();
        if (n.Contains("mars") || n.Contains("venus")) return Co2;
        if (n.Contains("titan")) return Titan;
        if (n.Contains("jupiter") || n.Contains("saturn") || n.Contains("uranus") || n.Contains("neptune")) return Hydrogen;
        return null;
    }

    public static string Name(Celestial? body)
    {
        if (body == null) return "-";
        string id = ((IObjectId)body).Id ?? "";
        var p = For(id);
        return p == Co2 ? "CO2" : p == Titan ? "N2/CH4" : p == Hydrogen ? "H2/He" : "air (settings)";
    }

    /// <summary>How easily a world's air glows against our own: the airspeed it starts to ionise at and the heating it needs, as shares of the Earth's,
    /// and the speed by which the gas has its full colour (slower, the Earth's air goes orange).
    /// Carbon dioxide breaks up and shines at some 2 km/s, and a ship comes into Mars's air at 3.4 - 7 km/s, not at 7.8.</summary>
    internal static (double speed, double flux, double colour) Ease(Celestial? body)
    {
        var p = body == null ? null : For(((IObjectId)body).Id ?? "");
        return p == Co2 ? (0.62, 0.38, 0.42) : p == Titan ? (0.7, 0.5, 0.5) : (1, 1, 1);
    }

    /// <summary>Replaces the block's colours with the world's own, when it has some.</summary>
    internal static void Apply<T>(ref T block, Celestial? body) where T : struct
    {
        if (body == null) return;
        var p = For(((IObjectId)body).Id ?? "");
        if (p == null) return;
        Span<float4> c = System.Runtime.InteropServices.MemoryMarshal.Cast<T, float4>(System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref block, 1));
        // colors[0..5] follow the header
        for (int i = 0; i < 6; i++)
        {
            float k = Scale[i];
            // (the gas is seen through metres of itself: a purer colour than the list's)
            float P(int j) => i == 1 ? p[i][j] : p[i][j] * p[i][j];
            c[1 + i] = new float4(P(0) * k, P(1) * k, P(2) * k, c[1 + i].W);          // (W is the trail's strength: it was wiped away from home)
        }
    }
}
