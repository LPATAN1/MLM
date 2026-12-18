using System;
using KittenJeb.Core.Math;
using KSA;
using KittenJeb.Util;

namespace KittenJeb.Game;

/// <summary>
/// HLS hazard detection: how flat the ground is under the legs' circle around a latitude/longitude, and the flattest
/// spot near one. 25 heights (centre + rings at 4, 8, 12 m: the feet are 9.5 m out), KSA's accurate terrain (the smooth
/// one the predictions use showed no relief at all), a least-squares plane through them: its slope, and the roughness
/// (largest departure from it - rocks, crater rims). On a slope two legs could not reach the ground and it tipped over
/// (lunar tests, user 10-25).
/// </summary>
internal static class HlsSite
{
    public readonly record struct Pick(double Lat, double Lon, double Slope, double Rough, double Dist);

    /// <summary>Score used to rank sites: degrees of slope + 5 per metre of roughness + 2 per km away.</summary>
    public static double Score(double slope, double rough, double dist) => slope + 5 * rough + dist * 0.002;

    private static (Vec3 c, Vec3 east, Vec3 north) Frame(double lat, double lon)
    {
        Vec3 c = Geo.DirectionFromLatLon(lat, lon);
        Vec3 east = Vec3.Cross(new Vec3(0, 0, 1), c).Normalized();
        return (c, east, Vec3.Cross(c, east));
    }

    private static (double lat, double lon) Offset(IParentBody body, double lat, double lon, double e, double n)
    {
        var (c, east, north) = Frame(lat, lon);
        return Geo.LatLonFromDirection((c * body.MeanRadius + east * e + north * n).Normalized());
    }

    public static (double slope, double rough) Judge(IParentBody body, double lat, double lon)
    {
        var (c, east, north) = Frame(lat, lon);
        double R = body.MeanRadius;
        Span<double> xs = stackalloc double[25], ys = stackalloc double[25], hs = stackalloc double[25];
        int n = 0;
        double sx = 0, sy = 0, sh = 0, sxx = 0, syy = 0, sxy = 0, sxh = 0, syh = 0;
        for (int ring = 0; ring <= 3; ring++)
        {
            int m = ring == 0 ? 1 : 8;
            for (int k = 0; k < m; k++)
            {
                double a = k * 2 * System.Math.PI / 8 + ring * 0.3, rr = ring * 4.0;
                double x = rr * System.Math.Cos(a), y = rr * System.Math.Sin(a);
                var (la, lo) = Geo.LatLonFromDirection((c * R + east * x + north * y).Normalized());
                double h = KsaBridge.TerrainHeightAccurate(body, la, lo);
                xs[n] = x; ys[n] = y; hs[n] = h; n++;
                sx += x; sy += y; sh += h; sxx += x * x; syy += y * y; sxy += x * y; sxh += x * h; syh += y * h;
            }
        }
        double mx = sx / n, my = sy / n, mh = sh / n;
        double cxx = sxx / n - mx * mx, cyy = syy / n - my * my, cxy = sxy / n - mx * my;
        double cxh = sxh / n - mx * mh, cyh = syh / n - my * mh;
        double det = cxx * cyy - cxy * cxy;
        double b = det > 1e-9 ? (cxh * cyy - cyh * cxy) / det : 0, cc = det > 1e-9 ? (cyh * cxx - cxh * cxy) / det : 0;
        double worst = 0;
        for (int k = 0; k < n; k++)
            worst = System.Math.Max(worst, System.Math.Abs(hs[k] - (mh + b * (xs[k] - mx) + cc * (ys[k] - my))));
        return (System.Math.Atan(System.Math.Sqrt(b * b + cc * cc)) * 57.2958, worst);
    }

    public readonly record struct Zone(double Lat, double Lon, double Slope, double Rough, double ZoneSlope, double ZoneRough, double Dist, string Kind);

    /// <summary>
    /// The landing ZONE: the centre within radius (m) of lat/lon whose whole circle of zoneR (m, the landing dispersion)
    /// is flat - not a flat point. The 10-26 test picked a 0.2 deg spot but touched down 25 m from it, on ground nobody
    /// had judged (user: "hay que hacer un detector de mejor zona de aterrizaje"). Heights once on a grid of cell (m), the
    /// legs' plane (10 m window) per cell, the zone value = the worst slope and roughness of its cells within zoneR.
    /// Safe (slope &lt;= maxSlope, roughness &lt;= maxRough) under the target: kept; else the nearest safe zone; none: the best.
    /// </summary>
    public static Zone FindZone(IParentBody body, double lat, double lon, double radius, double zoneR, double cell, double maxSlope, double maxRough)
    {
        const double legR = 10;
        int half = (int)System.Math.Ceiling((radius + zoneR + legR) / cell), n = 2 * half + 1;
        var (c, east, north) = Frame(lat, lon);
        double R = body.MeanRadius;
        var h = new double[n, n];
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var (la, lo) = Geo.LatLonFromDirection((c * R + east * ((i - half) * cell) + north * ((j - half) * cell)).Normalized());
                h[i, j] = KsaBridge.TerrainHeightAccurate(body, la, lo);
            }
        // legs' plane per cell: least squares over the window, slope (deg) and worst departure (m)
        int w = (int)System.Math.Ceiling(legR / cell);
        var slope = new double[n, n];
        var rough = new double[n, n];
        for (int i = w; i < n - w; i++)
            for (int j = w; j < n - w; j++)
            {
                double sx = 0, sy = 0, sh = 0, sxx = 0, syy = 0, sxy = 0, sxh = 0, syh = 0;
                int m = 0;
                for (int a = -w; a <= w; a++)
                    for (int b = -w; b <= w; b++)
                    {
                        if (a * a + b * b > w * w) continue;
                        double x = a * cell, y = b * cell, z = h[i + a, j + b];
                        sx += x; sy += y; sh += z; sxx += x * x; syy += y * y; sxy += x * y; sxh += x * z; syh += y * z; m++;
                    }
                double mx = sx / m, my = sy / m, mz = sh / m;
                double cxx = sxx / m - mx * mx, cyy = syy / m - my * my, cxy = sxy / m - mx * my, cxh = sxh / m - mx * mz, cyh = syh / m - my * mz;
                double det = cxx * cyy - cxy * cxy;
                double gx = det > 1e-9 ? (cxh * cyy - cyh * cxy) / det : 0, gy = det > 1e-9 ? (cyh * cxx - cxh * cxy) / det : 0;
                double worst = 0;
                for (int a = -w; a <= w; a++)
                    for (int b = -w; b <= w; b++)
                        if (a * a + b * b <= w * w)
                            worst = System.Math.Max(worst, System.Math.Abs(h[i + a, j + b] - (mz + gx * (a * cell - mx) + gy * (b * cell - my))));
                slope[i, j] = System.Math.Atan(System.Math.Sqrt(gx * gx + gy * gy)) * 57.2958;
                rough[i, j] = worst;
            }
        int zr = (int)System.Math.Ceiling(zoneR / cell), sr = (int)System.Math.Floor(radius / cell);
        (double zs, double zro) ZoneAt(int i, int j)
        {
            double zs = 0, zro = 0;
            for (int a = -zr; a <= zr; a++)
                for (int b = -zr; b <= zr; b++)
                {
                    if (a * a + b * b > zr * zr) continue;
                    zs = System.Math.Max(zs, slope[i + a, j + b]);
                    zro = System.Math.Max(zro, rough[i + a, j + b]);
                }
            return (zs, zro);
        }
        bool Safe(double zs, double zro) => zs <= maxSlope && zro <= maxRough;
        Zone Make(int i, int j, double zs, double zro, string kind)
        {
            var (la, lo) = Offset(body, lat, lon, (i - half) * cell, (j - half) * cell);
            var (s0, r0) = Judge(body, la, lo);
            return new Zone(la, lo, s0, r0, zs, zro, System.Math.Sqrt((i - half) * (i - half) + (j - half) * (j - half)) * cell, kind);
        }
        // the ground under the target is GOOD (not just safe): land there (user 10-26: the flattest spot of 300 m sent it
        // 100-200 m away for nothing)
        var here = ZoneAt(half, half);
        var cs = Config.Current.Starship;
        if (here.zs <= cs.HlsGoodSlope && here.zro <= maxRough) return Make(half, half, here.zs, here.zro, "target good, kept");
        // otherwise the best SAFE zone weighing its slope against the divert (user 10-28 at Malapert: "había sitios más
        // planos" - the nearest safe one was a 5.5 deg zone): zone slope + HlsDivertDegPer100m per 100 m; none safe: the best
        double bestScore = double.MaxValue, bestSafe = double.MaxValue;
        int bi = half, bj = half, si = -1, sj = -1;
        double bzs = here.zs, bzr = here.zro, szs = 0, szr = 0;
        double perM = cs.HlsDivertDegPer100m / 100.0;
        for (int i = half - sr; i <= half + sr; i++)
            for (int j = half - sr; j <= half + sr; j++)
            {
                int di = i - half, dj = j - half;
                if (di * di + dj * dj > sr * sr) continue;
                double d = System.Math.Sqrt(di * di + dj * dj) * cell;
                var (zs, zro) = ZoneAt(i, j);
                double sv = zs + 2 * zro + d * perM;
                if (Safe(zs, zro) && sv < bestSafe)
                {
                    bestSafe = sv; si = i; sj = j; szs = zs; szr = zro;
                }
                double sc = Score(zs, zro, d);
                if (sc < bestScore) { bestScore = sc; bi = i; bj = j; bzs = zs; bzr = zro; }
            }
        if (si < 0) return Make(bi, bj, bzs, bzr, "no safe zone: the best one");
        // the target itself is safe and nothing nearby beats it by the divert's worth: kept
        if (Safe(here.zs, here.zro) && here.zs + 2 * here.zro <= bestSafe) return Make(half, half, here.zs, here.zro, "target safe, kept");
        return Make(si, sj, szs, szr, "best safe zone");
    }

    /// <summary>The best-scoring spot on a grid of step (m) within radius (m) of lat/lon.</summary>
    public static Pick Search(IParentBody body, double lat, double lon, double radius, double step)
    {
        Pick best = default;
        double bestScore = double.MaxValue;
        for (double x = -radius; x <= radius; x += step)
            for (double y = -radius; y <= radius; y += step)
            {
                double d = System.Math.Sqrt(x * x + y * y);
                if (d > radius) continue;
                var (la, lo) = Offset(body, lat, lon, x, y);
                var (sl, ro) = Judge(body, la, lo);
                double sc = Score(sl, ro, d);
                if (sc < bestScore) { bestScore = sc; best = new Pick(la, lo, sl, ro, d); }
            }
        return best;
    }
}
