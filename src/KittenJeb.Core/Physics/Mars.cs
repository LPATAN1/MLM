using System;

namespace KittenJeb.Core.Physics;

/// <summary>KSA's Mars (Content/Core/Astronomicals.xml, build 6121) for the offline simulator: the same layers of air the
/// game builds (636 Pa, 95 % CO2, COSPAR temperatures). In the game the real body is read instead.</summary>
public static class Mars
{
    /// <summary>SpaceX's and JPL's site AP-1, "the safest site" (Golombek et al., LPSC 2021, abstract 2420).</summary>
    public const double SiteLat = 39.8, SiteLon = 202.1;
    private static readonly double[] Km = { 0, 5, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 150, 200 };
    private static readonly double[] K = { 214, 209.5, 205, 186, 174, 162, 153, 146, 140, 135, 130, 128, 130, 140, 160, 190, 210 };
    private const double R = 3_389_500, Gm = 6.4171e23 * 6.6743e-11, Gas = 8.314462618 / 0.043343;

    /// <summary>Air density (kg/m3) at a height over the mean radius.</summary>
    public static double Density(double h)
    {
        double g = Gm / (R * R), p = 636, hg = R * h / (R + h), b = 0;
        for (int i = 0; ; i++)
        {
            double t = K[i], top = i + 1 < Km.Length ? R * Km[i + 1] * 1000 / (R + Km[i + 1] * 1000) : double.PositiveInfinity;
            double lapse = i + 1 < Km.Length ? (K[i + 1] - t) / (top - b) : 0, d = System.Math.Min(hg, top) - b, at = t + lapse * d;
            p *= System.Math.Abs(lapse) < 1e-12 ? System.Math.Exp(-g / Gas * d / t) : System.Math.Pow(at / t, -g / Gas / lapse);
            if (hg <= top) return p / (Gas * at);
            b = top;
        }
    }

    public static PlanetModel Model(double ground) => new()
    {
        Mu = Gm, Radius = R, RotationRate = 2 * System.Math.PI / (24.622962 * 3600), AtmosphereHeight = 200_000, MaxTerrainHeight = System.Math.Max(ground, 0),
        Density = Density, TerrainHeight = _ => ground,
    };
}
