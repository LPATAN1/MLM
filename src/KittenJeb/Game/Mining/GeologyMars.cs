using System;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>
/// Mars' own ground (429, user 01-01-2027: "habra que mapear bien cada sitio, lo bueno que el agua tiene que ser mas comun no? en Marte"). It had the Moon's, generated: highlands full of alumina, and no water at Arcadia.
/// - Iron, silicon, chlorine and the water bound in minerals are the real maps of Mars Odyssey's gamma-ray spectrometer (5 degrees, PDS). Aluminium, titanium, magnesium and calcium, which those maps lack, are the rovers'
///   average soil. Small patches on top, the same at one place forever.
/// - Ice: what the radars and fresh craters say. Poleward of about 40 degrees it is everywhere, a few centimetres to a metre down; between 30 and 40 in patches and deeper; Arcadia's is the best known of it all,
///   clean and shallow. Nearer the equator there is none, only the 2-7 % of water in the minerals.
/// - Rich spots: iron meteorites (the rovers found several lying there) and hematite beds (Meridiani).
/// </summary>
internal static partial class Geology
{
    private sealed record MarsMaps(Grid Fe, Grid Si, Grid H2O, Grid Cl);
    private static MarsMaps? _mars;
    private static bool _marsTried;

    private static MarsMaps? RealMars()
    {
        if (_marsTried) return _mars;
        _marsTried = true;
        try
        {
            using var st = typeof(Geology).Assembly.GetManifestResourceStream("KittenJeb.mars_composition.bin");
            if (st == null) { Log.Warn("Geology: Mars' composition maps are not in the build: its average ground everywhere"); return null; }
            using var br = new System.IO.BinaryReader(st);
            if (new string(br.ReadChars(5)) != "KJMC1") return null;
            Grid Read()
            {
                var g = new Grid { NLat = br.ReadInt32(), NLon = br.ReadInt32(), Lat0 = br.ReadSingle(), DLat = br.ReadSingle(), Lon0 = br.ReadSingle(), DLon = br.ReadSingle(), Scale = br.ReadSingle() };
                g.D = br.ReadBytes(g.NLat * g.NLon);
                return g;
            }
            _mars = new MarsMaps(Read(), Read(), Read(), Read());
            Log.Info("Geology: Mars' real composition maps loaded (Mars Odyssey GRS, 5 deg)");
        }
        catch (Exception ex) { Log.Warn($"Geology: Mars' maps unreadable ({ex.Message}): its average ground everywhere"); }
        return _mars;
    }

    private static Comp MarsAt(Celestial body, double3 dir, double3 p)
    {
        Comp c = MarsGround(dir, p);
        c.Rocks = Stones(body, dir, p);
        var (lit, _, low) = Light(body, dir);
        c.Lit = lit; c.Low = low;
        return c;
    }

    private static double MarsRegolith(double3 p) => 8 * (0.6 + 0.8 * Fbm(p, 400, 61, 2));

    /// <summary>How sure the ice is at a place (over 0: there is some), before its small patches: by latitude, Arcadia's own, regions of tens of km.</summary>
    internal static double MarsIce(double lat, double lon, double region)
    {
        lon = (lon % 360 + 360) % 360;
        double In(double v, double a, double b, double soft) => Math.Clamp((v - a) / soft, 0, 1) * Math.Clamp((b - v) / soft, 0, 1);
        double arcadia = In(lon, 165, 240, 10) * In(lat, 33, 64, 4);
        return (Math.Abs(lat) - 37) / 8 + 0.9 * arcadia + (region - 0.5) * 1.6;
    }

    /// <summary>The ground without what depends on the terrain (pure: bench MARSGROUND=1).</summary>
    internal static Comp MarsGround(double3 dir, double3 p)
    {
        var (lat, lon) = Geo.LatLonFromDirection(new Vec3(dir.X, dir.Y, dir.Z));
        double patch = Fbm(p, 60, 23, 3) - 0.5, fine = Fbm(p, 8, 37, 2) - 0.5;
        MarsMaps? m = RealMars();
        double fe = m?.Fe.At(lat, lon) ?? 14.5, si = m?.Si.At(lat, lon) ?? 20.3, h2o = m?.H2O.At(lat, lon) ?? 4.0;
        var c = new Comp
        {
            FeO = fe * 1.2865 * (1 + 0.16 * patch + 0.06 * fine),          // all its iron counted as FeO
            SiO2 = si * 2.1393 * (1 + 0.03 * fine),
            Al2O3 = 9.8 * (1 - 0.20 * patch),
            TiO2 = 1.0 * (1 + 0.40 * patch + 0.10 * fine) * 2,            // (twice the real, as the Moon's scarce ores are raised)
            CaO = 6.3, MgO = 8.5 * (1 + 0.10 * patch),
            FeMetal = 0.08 * (0.6 + 0.8 * Fbm(p, 120, 53, 2)),
            Regolith = MarsRegolith(p),
        };
        MarsSpots(p, ref c, patch);
        double local = Fbm(p, 120, 157, 3), sure = MarsIce(lat, lon, Fbm(p, 60000, 151, 2)) + (local - 0.5) * 0.5;
        if (sure > 0)
        {
            c.IceTop = Math.Clamp(3.5 * Math.Exp(-1.6 * sure) * (0.6 + 0.8 * local), 0.03, 5);
            c.H2O = Math.Clamp((12 + 30 * Math.Min(1, sure / 1.5)) * (0.65 + 0.7 * local), h2o, 50);
        }
        else c.H2O = Math.Clamp(h2o * (1 + 0.30 * patch), 1, 9);                 // from the surface down, bound in sulphates and clays
        return c;
    }

    /// <summary>One possible spot a kilometre: an iron meteorite's remains in 6 % of them, a hematite bed in 14 %.</summary>
    private static void MarsSpots(double3 p, ref Comp c, double patch)
    {
        double R = p.Length();
        long cx = (long)Math.Floor(p.X / SpotCell), cy = (long)Math.Floor(p.Y / SpotCell), cz = (long)Math.Floor(p.Z / SpotCell);
        for (long x = cx - 1; x <= cx + 1; x++)
            for (long y = cy - 1; y <= cy + 1; y++)
                for (long z = cz - 1; z <= cz + 1; z++)
                {
                    double h = Hash(x, y, z, 197);
                    if (h >= 0.20) continue;
                    double3 j = new(Hash(x, y, z, 201), Hash(x, y, z, 203), Hash(x, y, z, 207));
                    double d = (p - double3.Normalize((new double3(x, y, z) + j) * SpotCell) * R).Length();
                    bool iron = h < 0.06;
                    double r = iron ? 10 + 25 * Hash(x, y, z, 209) : 30 + 70 * Hash(x, y, z, 211);
                    if (d > r * 2.2) continue;
                    double w = d < r ? 1 : Math.Exp(-Math.Pow((d - r) / (0.4 * r), 2));
                    if (iron) c.FeMetal += (2 + 5 * Hash(x, y, z, 213)) * w * (1 + 0.3 * patch);
                    else
                    {
                        c.FeO = Lerp(c.FeO, 27 + 7 * Hash(x, y, z, 217), w * (0.85 + 0.2 * patch));
                        c.SiO2 = Lerp(c.SiO2, 37, w * 0.8);
                    }
                }
    }
}
