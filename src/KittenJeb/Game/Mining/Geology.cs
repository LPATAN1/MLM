using System;
using System.Collections.Generic;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Base;

/// <summary>What the ground is made of at one point (docs/MINING.md 2): oxides in wt % of the regolith, native iron, water ice, how deep the dry
/// layer over the ice is, how deep the loose regolith goes, how rocky it is, and how much of the time the Sun reaches it.</summary>
internal struct Comp
{
    public double FeO, TiO2, Al2O3, SiO2, CaO, MgO;     // wt % (the rest: Na2O, K2O, Cr2O3, MnO, P2O5...)
    public double FeMetal;                              // wt % native iron (metal grains, the magnetic fraction with the ilmenite)
    public double H2O;                                  // wt % water ice (below IceTop)
    public double IceTop;                               // m of dry regolith over the ice
    public double Regolith;                             // m of loose regolith over the megaregolith / bedrock
    public double Rocks;                                // 0..1 of the volume in stones the drums cannot take
    public double Lit;                                  // 0..1 of the time in sunlight (a year of lunar days)
    public bool Psr;                                    // permanently shadowed: never sunlit
    public double Low;                                  // m: how far below its surroundings (100 m round) it lies (negative: a hollow)

    /// <summary>Ilmenite (FeTiO3, 52.6 % TiO2) in wt % - nearly all of the regolith's titanium is in it.</summary>
    public readonly double Ilmenite => TiO2 / 0.526;
    /// <summary>Plagioclase (anorthite, CaAl2Si2O8, 36.6 % Al2O3) in wt % - the highlands' aluminium mineral.</summary>
    public readonly double Anorthite => Math.Min(95, Al2O3 / 0.366);
}

/// <summary>
/// The Moon's ground, generated (user 11-11, "realista"): there are no metre-scale composition data, so it is built from realistic rules (docs/MINING.md 2),
/// the same at one place forever:
/// - highlands (anorthosite: Al2O3 ~27 %, FeO ~5 %, TiO2 ~0.5 %) or mare (basalt: FeO ~18 %, TiO2 1-8 %, Al2O3 ~11 %), by a broad field that keeps
///   the poles in the highlands; patches of a few tens of metres on top;
/// - native iron 0.1-0.6 %, the regolith 4-15 m deep, stones where the ground is steep;
/// - the light from the real terrain: its horizon in 16 directions out to 40 km against the Sun's path at that latitude over a year (declination
///   +-1.54 deg); permanently shadowed ground holds ice up to ~5.6 % (LCROSS, Cabeus) near the surface; cold, mostly dark hollows near the pole hold
///   a little under a dry layer; sunlit ground none.
/// </summary>
internal static partial class Geology
{
    // ------------------------------------------------------------------ noise (value noise on the 3D position: no seams, no poles)
    private static double Hash(long x, long y, long z, int seed)
    {
        ulong h = (ulong)(x * 73856093L) ^ (ulong)(y * 19349663L) ^ (ulong)(z * 83492791L) ^ (ulong)(seed * 2654435761L);
        h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33;
        return (h & 0xFFFFFF) / (double)0xFFFFFF;
    }

    private static double S(double t) => t * t * (3 - 2 * t);

    /// <summary>Smooth value noise 0..1 at p (m), features about 'scale' metres across.</summary>
    public static double Value(double3 p, double scale, int seed)
    {
        double x = p.X / scale, y = p.Y / scale, z = p.Z / scale;
        long xi = (long)Math.Floor(x), yi = (long)Math.Floor(y), zi = (long)Math.Floor(z);
        double fx = S(x - xi), fy = S(y - yi), fz = S(z - zi);
        double L(double a, double b, double t) => a + (b - a) * t;
        double c00 = L(Hash(xi, yi, zi, seed), Hash(xi + 1, yi, zi, seed), fx), c10 = L(Hash(xi, yi + 1, zi, seed), Hash(xi + 1, yi + 1, zi, seed), fx);
        double c01 = L(Hash(xi, yi, zi + 1, seed), Hash(xi + 1, yi, zi + 1, seed), fx), c11 = L(Hash(xi, yi + 1, zi + 1, seed), Hash(xi + 1, yi + 1, zi + 1, seed), fx);
        return L(L(c00, c10, fy), L(c01, c11, fy), fz);
    }

    public static double Fbm(double3 p, double scale, int seed, int oct = 3)
    {
        double sum = 0, amp = 1, tot = 0;
        for (int i = 0; i < oct; i++) { sum += Value(p, scale, seed + i * 101) * amp; tot += amp; amp *= 0.5; scale *= 0.5; }
        return sum / tot;
    }

    // ------------------------------------------------------------------ the ground's height (natural, not our pads)
    public static double Raw(Celestial body, double3 dir)
    {
        BaseWorld.RawTerrain = true;
        try { return body.GetTerrainHeightFromDirCcf(dir, true); }
        finally { BaseWorld.RawTerrain = false; }
    }

    public static double Lat(double3 dir) => Geo.LatLonFromDirection(new Vec3(dir.X, dir.Y, dir.Z)).latDeg;

    // ------------------------------------------------------------------ light: the horizon against the Sun's path
    private static readonly Dictionary<(string, long, long, long), (double lit, bool psr, double low)> LightCache = new();
    private const double LightCell = 10;
    // out to 40 km (11-13, a KSA dev asked about heightmap craters): the floor of a big crater (Shackleton, 21 km) is shaded by a rim kilometres away
    private static readonly double[] HorizonD = { 20, 40, 80, 160, 320, 600, 1200, 2500, 5000, 10000, 20000, 40000 };
    private const int Az = 16;

    /// <summary>How much of the time this place is sunlit (0..1), whether never, and how low it lies; cached in 10 m cells.</summary>
    public static (double lit, bool psr, double low) Light(Celestial body, double3 dir)
    {
        double R = body.MeanRadius;
        double3 p = dir * R;
        var key = (body.Id, (long)Math.Floor(p.X / LightCell), (long)Math.Floor(p.Y / LightCell), (long)Math.Floor(p.Z / LightCell));
        if (LightCache.TryGetValue(key, out var hit)) return hit;
        double lat = Lat(dir) * Math.PI / 180;
        // a local frame: up, east, north (north from the spin axis, CCF +Z)
        double3 up = dir;
        double3 east = double3.Cross(new double3(0, 0, 1), up);
        if (east.LengthSquared() < 1e-12) east = new double3(1, 0, 0);
        east = double3.Normalize(east);
        double3 north = double3.Cross(up, east);
        double h0 = Raw(body, dir);
        var horizon = new double[Az];
        double ring = 0;
        int ringN = 0;
        for (int a = 0; a < Az; a++)
        {
            double az = 2 * Math.PI * a / Az;                    // from north, toward east
            double3 hd = north * Math.Cos(az) + east * Math.Sin(az);
            double best = -Math.PI / 2;
            foreach (double d in HorizonD)
            {
                double3 q = double3.Normalize(dir * R + hd * d);
                double h = Raw(body, q);
                if (d is 40 or 80) { ring += h; ringN++; }
                double drop = d * d / (2 * R);                   // the Moon's curve
                best = Math.Max(best, Math.Atan2(h - h0 - drop, d));
            }
            horizon[a] = best;
        }
        double low = h0 - ring / Math.Max(1, ringN);
        double tilt = body.Id == "Mars" ? 25.19 : 1.54;
        // the Sun over a year: declination -1.54, 0, +1.54 deg (Mars: its seasons, 25.19), every 7.5 deg of hour angle
        int lit = 0, total = 0;
        bool ever = false;
        foreach (double decDeg in new[] { -tilt, 0.0, tilt })
        {
            double dec = decDeg * Math.PI / 180;
            for (int k = 0; k < 48; k++)
            {
                double H = 2 * Math.PI * k / 48;
                double sinEl = Math.Sin(lat) * Math.Sin(dec) + Math.Cos(lat) * Math.Cos(dec) * Math.Cos(H);
                double el = Math.Asin(Math.Clamp(sinEl, -1, 1));
                total++;
                if (el < -0.01) continue;
                // azimuth from north (east positive)
                double azS = Math.Atan2(-Math.Sin(H) * Math.Cos(dec), Math.Cos(lat) * Math.Sin(dec) - Math.Sin(lat) * Math.Cos(dec) * Math.Cos(H));
                if (azS < 0) azS += 2 * Math.PI;
                double fa = azS / (2 * Math.PI) * Az;
                int i0 = (int)Math.Floor(fa) % Az, i1 = (i0 + 1) % Az;
                double t = fa - Math.Floor(fa);
                double hz = horizon[i0] * (1 - t) + horizon[i1] * t;
                // the Sun is half a degree across: lit while its upper edge clears the horizon
                if (el + 0.0045 > hz) { lit++; ever = true; }
            }
        }
        var res = ((double)lit / total, !ever, low);
        if (LightCache.Count > 200000) LightCache.Clear();
        LightCache[key] = res;
        return res;
    }

    // ------------------------------------------------------------------ the composition
    /// <summary>The ground at a point (CCF direction from the body's centre).</summary>
    public static Comp At(Celestial body, double3 dir)
    {
        double R = body.MeanRadius;
        double3 p = dir * R;
        if (body.Id == "Mars") return MarsAt(body, dir, p);
        double absLat = Math.Abs(Lat(dir));
        var c = new Comp();
        double patch = Fbm(p, 60, 23, 3) - 0.5;              // tens of metres: ejecta, fresh craters
        double fine = Fbm(p, 8, 37, 2) - 0.5;
        double mare;
        if (body.Id == "Luna" && RealMaps() is Maps mp)
        {
            // the real Moon (user 11-12): FeO, TiO2 and Al2O3 from the Lunar Prospector gamma-ray maps (FeO 0.5 deg, Ti 2 deg, Al 5 deg), the small-scale
            // variation on top; how much mare it is follows the iron (highlands ~6 % FeO, maria ~18 %)
            var (lat, lon) = Geo.LatLonFromDirection(new Vec3(dir.X, dir.Y, dir.Z));
            double feo = mp.Fe.At(lat, lon), tio2 = mp.Ti.At(lat, lon), al2o3 = mp.Al.At(lat, lon);
            mare = Math.Clamp((feo - 6.0) / 12.0, 0, 1);
            c.FeO = feo * (1 + 0.18 * patch + 0.06 * fine);
            c.TiO2 = Math.Max(0.15, tio2) * (1 + 0.30 * patch + 0.10 * fine);
            c.Al2O3 = al2o3 * (1 - 0.06 * patch);
        }
        else
        {
            // anywhere else: mare or highland from a broad field (km), damped toward the poles (the polar regions are highland)
            double broad = Fbm(p, 9000, 11, 2);
            mare = Math.Clamp((broad - 0.58) * 4.0, 0, 1) * Math.Clamp((70 - absLat) / 20, 0, 1);
            double tiField = Fbm(p, 2500, 41, 2);            // high- and low-titanium basalts
            c.FeO = Lerp(5.2, 18.0, mare) * (1 + 0.18 * patch + 0.06 * fine);
            c.TiO2 = Lerp(0.45, 1.0 + 7.0 * tiField, mare) * (1 + 0.30 * patch + 0.10 * fine);
            c.Al2O3 = Lerp(26.8, 11.0, mare) * (1 - 0.06 * patch);
        }
        c.SiO2 = Lerp(44.8, 42.5, mare) * (1 + 0.01 * fine);
        c.CaO = Lerp(15.4, 10.8, mare);
        c.MgO = Lerp(5.8, 9.2, mare) * (1 + 0.08 * patch);
        double maturity = Fbm(p, 120, 53, 2);                // mature soils have more native iron (space weathering)
        c.FeMetal = Lerp(0.15, 0.55, mare) * (0.6 + 0.8 * maturity);
        Spots(p, ref c, patch);
        // the loose regolith's depth, and stones where the ground is steep (crater walls, ejecta)
        c.Regolith = Lerp(11.0, 5.0, mare) * (0.6 + 0.8 * Fbm(p, 400, 61, 2));
        c.Rocks = Stones(body, dir, p);
        // light and ice
        var (lit, psr, low) = Light(body, dir);
        c.Lit = lit; c.Psr = psr; c.Low = low;
        double icePatch = Fbm(p, 40, 83, 3);
        if (psr)
        {
            // a cold trap: ice mixed into the regolith (LCROSS: 5.6 +- 2.9 wt %), patchy, under a thin dry lag
            c.H2O = Math.Clamp(0.4 + 6.0 * (icePatch - 0.25), 0.3, 8.5);
            c.IceTop = 0.05 + 0.15 * Fbm(p, 15, 89, 2);
        }
        else if (absLat > 70 && lit < 0.35)
        {
            // craters and hollows that see little sun (user 11-11): cold enough below a dry layer from ~70 deg; the darker, the deeper the hollow and
            // the nearer the pole, the more ice and the thinner the dry layer over it (nearer the equator the long lunar day warms even shadowed floors)
            double cold = (0.35 - lit) / 0.35;
            double hollow = Math.Clamp(-low / 4.0, 0.15, 1.0);
            double polar = Math.Clamp((absLat - 70) / 15, 0, 1);
            c.H2O = Math.Clamp(cold * (0.4 + 0.6 * hollow) * (0.5 + 0.5 * polar) * 2.0 * (0.4 + icePatch), 0, 2.0);
            c.IceTop = 0.15 + 0.9 * lit / 0.35 + 0.3 * (1 - polar) + 0.15 * Fbm(p, 15, 89, 2);
            if (c.H2O < 0.03) c.H2O = 0;
        }
        // game balance (user 11-18: "boostea un poco los materiales ... no totalmente realista pero tampoco exagerado ... algo que podría llegar a ser
        // factible en algunos puntos"): richer grades, within what real local deposits show - TiO2 x3 with at least 0.6 % (the Apollo 16 highland
        // soils' ilmenite), native iron x2 (mature soils' agglutinate iron), FeO +20 %, the cold traps' ice +30 %
        // 11-18 second pass (user: "los que tienen muy poco porcentaje puedes subirlos bastante pero sin pasarte, que el juego sea divertido"):
        // the scarce ones raised more - TiO2 x4 with at least 1.5 % (a good mare soil), native iron x3 with at least 0.4 %, ice x1.6 and at least
        // 0.5 % where a shaded hollow has any; the abundant ones (Al2O3 ~26 %, SiO2 ~45 %) as they are
        c.TiO2 = Math.Min(12, Math.Max(1.5, c.TiO2 * 4));
        c.FeMetal = Math.Min(2.0, Math.Max(0.4, c.FeMetal * 3));
        c.FeO = Math.Min(24, c.FeO * 1.2);
        c.H2O = c.H2O > 0 ? Math.Min(10, Math.Max(0.5, c.H2O * 1.6)) : 0;
        return c;
    }

    /// <summary>Stones: more where the ground is steep (0..0.6 of the volume).</summary>
    private static double Stones(Celestial body, double3 dir, double3 p)
    {
        double3 e = double3.Cross(new double3(0, 0, 1), dir);
        if (e.LengthSquared() < 1e-12) e = new double3(1, 0, 0);
        e = double3.Normalize(e);
        double3 n = double3.Cross(dir, e);
        double hE = Raw(body, double3.Normalize(p + e * 3)), hW = Raw(body, double3.Normalize(p - e * 3));
        double hN = Raw(body, double3.Normalize(p + n * 3)), hS = Raw(body, double3.Normalize(p - n * 3));
        double slope = Math.Sqrt((hE - hW) * (hE - hW) + (hN - hS) * (hN - hS)) / 6.0;
        return Math.Clamp(slope * 1.2 + (Fbm(p, 25, 71, 2) - 0.5) * 0.25 + 0.03, 0, 0.6);
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>The loose regolith's thickness here (m), as At() gives it, without the light and the slope (cheap: the mine zones' depth limits).</summary>
    public static double RegolithDepth(Celestial body, double3 dir)
    {
        double3 p = dir * body.MeanRadius;
        if (body.Id == "Mars") return MarsRegolith(p);
        double mare;
        if (body.Id == "Luna" && RealMaps() is Maps mp)
        {
            var (lat, lon) = Geo.LatLonFromDirection(new Vec3(dir.X, dir.Y, dir.Z));
            mare = Math.Clamp((mp.Fe.At(lat, lon) - 6.0) / 12.0, 0, 1);
        }
        else
        {
            double absLat = Math.Abs(Lat(dir));
            mare = Math.Clamp((Fbm(p, 9000, 11, 2) - 0.58) * 4.0, 0, 1) * Math.Clamp((70 - absLat) / 20, 0, 1);
        }
        return Lerp(11.0, 5.0, mare) * (0.6 + 0.8 * Fbm(p, 400, 61, 2));
    }

    /// <summary>The make-up at a depth below the surface (11-15, user: "contra más hondo..."): the top ~20 cm is the most mature soil (space weathering:
    /// more nanophase native iron), deeper less of it; stones grow with depth (toward the fractured megaregolith).</summary>
    public static Comp AtDepth(Comp c, double depth)
    {
        c.FeMetal *= 0.75 + 0.6 * Math.Exp(-depth / 0.2);
        c.Rocks = Math.Clamp(c.Rocks + 0.018 * depth + (depth > c.Regolith - 1.0 ? 0.3 : 0), 0, 0.9);
        return c;
    }

    // ------------------------------------------------------------------ the real maps (Data/lunar_composition.bin, from tools: Lunar Prospector GRS, PDS Geosciences
    // reduced special products ironhd / titanium2d / aluminum5d, as oxide wt %)
    private sealed class Grid
    {
        public int NLat, NLon;
        public float Lat0, DLat, Lon0, DLon, Scale;
        public byte[] D = Array.Empty<byte>();

        /// <summary>Bilinear between the cell centres; longitude wraps, latitude clamps.</summary>
        public double At(double lat, double lon)
        {
            lon = ((lon + 180) % 360 + 360) % 360 - 180;
            double fi = (lat - Lat0) / DLat - 0.5, fj = (lon - Lon0) / DLon - 0.5;
            int i0 = (int)Math.Floor(fi), j0 = (int)Math.Floor(fj);
            double ti = fi - i0, tj = fj - j0;
            double V(int i, int j) { i = Math.Clamp(i, 0, NLat - 1); j = ((j % NLon) + NLon) % NLon; return D[i * NLon + j] * Scale; }
            return Lerp(Lerp(V(i0, j0), V(i0, j0 + 1), tj), Lerp(V(i0 + 1, j0), V(i0 + 1, j0 + 1), tj), ti);
        }
    }

    private sealed record Maps(Grid Fe, Grid Ti, Grid Al);
    private static Maps? _maps;
    private static bool _mapsTried;

    private static Maps? RealMaps()
    {
        if (_mapsTried) return _maps;
        _mapsTried = true;
        try
        {
            using var st = typeof(Geology).Assembly.GetManifestResourceStream("KittenJeb.lunar_composition.bin");
            if (st == null) { Log.Warn("Geology: the lunar composition maps are not in the build: generated ground"); return null; }
            using var br = new System.IO.BinaryReader(st);
            if (new string(br.ReadChars(5)) != "KJLC1") return null;
            Grid Read()
            {
                var g = new Grid { NLat = br.ReadInt32(), NLon = br.ReadInt32(), Lat0 = br.ReadSingle(), DLat = br.ReadSingle(), Lon0 = br.ReadSingle(), DLon = br.ReadSingle(), Scale = br.ReadSingle() };
                g.D = br.ReadBytes(g.NLat * g.NLon);
                return g;
            }
            _maps = new Maps(Read(), Read(), Read());
            Log.Info("Geology: real lunar composition maps loaded (Lunar Prospector GRS: FeO 0.5 deg, TiO2 2 deg, Al2O3 5 deg)");
        }
        catch (Exception ex) { Log.Warn($"Geology: lunar maps unreadable ({ex.Message}): generated ground"); }
        return _maps;
    }

    // ------------------------------------------------------------------ rare crater spots (user 11-12: "pequeños sitios de concentración ... cráteres, si un meteorito
    // cayó allí debería tener más concentración"), few and fixed, found only by scanning:
    //  - iron-meteorite remnants (~5 % of meteorites are iron-nickel; at ~18 km/s most of it melts or vaporises, but slow or grazing impacts leave some in
    //    the floor and rim: impactor origin proposed for lunar magnetic anomalies, Wieczorek et al. 2012): native iron 2-8 % in a crater 20-80 m across;
    //  - dark-halo craters (real: a small impact digs through the highland layer into buried mare basalt - cryptomare - and throws it round): FeO 12-18 %,
    //    TiO2 1.5-5 % in the crater and its halo of ejecta (40-150 m crater, halo out to ~2.5 radii).
    // One possible spot a 1 km cell of space: iron in ~10 % of them, a dark halo in ~15 % (about one iron spot every ~7 km2, a halo every ~5 km2).
    private const double SpotCell = 1000;

    private static void Spots(double3 p, ref Comp c, double patch)
    {
        double R = p.Length();
        long cx = (long)Math.Floor(p.X / SpotCell), cy = (long)Math.Floor(p.Y / SpotCell), cz = (long)Math.Floor(p.Z / SpotCell);
        for (long x = cx - 1; x <= cx + 1; x++)
            for (long y = cy - 1; y <= cy + 1; y++)
                for (long z = cz - 1; z <= cz + 1; z++)
                {
                    double h = Hash(x, y, z, 97);
                    int kind = h < 0.10 ? 1 : h < 0.25 ? 2 : 0;
                    if (kind == 0) continue;
                    double3 j = new(Hash(x, y, z, 101), Hash(x, y, z, 103), Hash(x, y, z, 107));
                    double3 centre = double3.Normalize((new double3(x, y, z) + j) * SpotCell) * R;       // on the ground
                    double d = (p - centre).Length();
                    if (kind == 1)
                    {
                        double r = 10 + 30 * Hash(x, y, z, 109);
                        if (d > r * 2.2) continue;
                        // the floor rich, the rim richest, falling off over the ejecta
                        double w = d < r ? 0.75 + 0.25 * d / r : Math.Exp(-Math.Pow((d - r) / (0.35 * r), 2));
                        double strength = 2.0 + 6.0 * Hash(x, y, z, 113);
                        c.FeMetal += strength * w * (1 + 0.3 * patch);
                    }
                    else
                    {
                        double r = 20 + 55 * Hash(x, y, z, 127);
                        if (d > r * 3.0) continue;
                        double w = d < r ? 0.65 : 0.9 * Math.Exp(-Math.Pow((d - r) / (0.9 * r), 2));
                        w *= 1 + 0.2 * patch;
                        double feo = 12 + 6 * Hash(x, y, z, 131), tio2 = 1.5 + 3.5 * Hash(x, y, z, 137);
                        c.FeO = Lerp(c.FeO, Math.Max(c.FeO, feo), w);
                        c.TiO2 = Lerp(c.TiO2, Math.Max(c.TiO2, tio2), w);
                        c.Al2O3 = Lerp(c.Al2O3, Math.Min(c.Al2O3, 12.5), w);
                        c.MgO = Lerp(c.MgO, Math.Max(c.MgO, 9.0), w);
                    }
                }
    }
}
