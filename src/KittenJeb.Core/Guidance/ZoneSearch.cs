using System;
using System.Collections.Generic;
using System.Linq;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>
/// The best place to come down in a big zone (user 01-01-2027: "que busque la mejor zona de aterrizaje con un escaneo rapido, de una zona grande designada"), in three looks, each on less ground and finer: the whole zone every few km,
/// round the best of them every few hundred metres, and there every 50 m with the ground under the legs every 10. A little of it every frame. Knows no game: the heights are asked for.
/// </summary>
public sealed class ZoneSearch
{
    /// <summary>Slope in degrees of the ground a ship stands on, and its farthest departure from a plane, m.</summary>
    public readonly record struct Spot(double Lat, double Lon, double Slope, double Rough, double Score);

    private readonly Func<double, double, double> _height; private readonly Func<double, double, bool> _free; private readonly double _lat, _lon, _zone, _r; private readonly IEnumerator<bool> _work;
    public bool Done { get; private set; }
    public bool Ok { get; private set; }
    public double Part { get; private set; }
    public int Looked { get; private set; }
    public Spot Best { get; private set; }

    /// <param name="height">m at a latitude and longitude, deg</param><param name="free">nothing stands there</param><param name="zone">radius of the zone, m</param><param name="radius">of the body, m</param>
    public ZoneSearch(Func<double, double, double> height, Func<double, double, bool> free, double lat, double lon, double zone, double radius) { _height = height; _free = free; _lat = lat; _lon = lon; _zone = zone; _r = radius; _work = Work().GetEnumerator(); }

    /// <summary>On with it while there is time; true once it is over.</summary>
    public bool Step(Func<bool> more) { while (!Done && more()) if (!_work.MoveNext()) Done = true; return Done; }

    private (double lat, double lon) At(double lat, double lon, double e, double n)
    {
        Vec3 c = Geo.DirectionFromLatLon(lat, lon), east = Vec3.Cross(Vec3.UnitZ, c).Normalized(); return Geo.LatLonFromDirection((c * _r + east * e + Vec3.Cross(c, east) * n).Normalized());
    }

    /// <summary>The plane through a square of heights: its slope, and how far the ground leaves it.</summary>
    private Spot Look(double lat, double lon, double half, int n)
    {
        double step = 2 * half / (n - 1), sz = 0, xz = 0, yz = 0, xx = 0; var h = new double[n * n];
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) { double x = -half + i * step, y = -half + j * step; var (a, b) = At(lat, lon, x, y); double z = _height(a, b); h[i * n + j] = z; sz += z; xz += x * z; yz += y * z; xx += x * x; }
        double m = sz / h.Length, gx = xz / xx, gy = yz / xx, worst = 0; for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) worst = System.Math.Max(worst, System.Math.Abs(h[i * n + j] - m - gx * (-half + i * step) - gy * (-half + j * step)));
        Looked += h.Length; double s = System.Math.Atan(System.Math.Sqrt(gx * gx + gy * gy)) * MathUtil.Rad2Deg; return new(lat, lon, s, worst, double.IsFinite(m) ? s + worst * (half > 60 ? 1 : 5) : double.PositiveInfinity);
    }

    private double Apart(Spot a, Spot b) => Vec3.Angle(Geo.DirectionFromLatLon(a.Lat, a.Lon), Geo.DirectionFromLatLon(b.Lat, b.Lon)) * _r;
    private List<Spot> Pick(List<Spot> from, int most, double apart) { var l = new List<Spot>(); foreach (var s in from.OrderBy(x => x.Score)) { if (l.All(x => Apart(x, s) > apart)) l.Add(s); if (l.Count >= most) break; } return l; }

    private IEnumerable<bool> Work()
    {
        double d = _zone / 16; var all = new List<Spot>(); int k = (int)(_zone / d);
        for (int i = -k; i <= k; i++) { for (int j = -k; j <= k; j++) { double x = i * d, y = j * d; if (x * x + y * y > _zone * _zone) continue; var (a, b) = At(_lat, _lon, x, y); all.Add(Look(a, b, 150, 5)); yield return true; } Part = 0.3 * (i + k + 1) / (2 * k + 1); }
        var good = Pick(all, 20, 0); all = new(); int n = 0;
        foreach (var g in good) { for (int i = -3; i <= 3; i++) for (int j = -3; j <= 3; j++) { var (a, b) = At(g.Lat, g.Lon, i * d / 7, j * d / 7); all.Add(Look(a, b, 100, 5)); yield return true; } Part = 0.3 + 0.3 * ++n / good.Count; }
        good = Pick(all, 10, 500); all = new(); n = 0;
        foreach (var g in good) { for (int i = -4; i <= 4; i++) for (int j = -4; j <= 4; j++) { var (a, b) = At(g.Lat, g.Lon, i * 50, j * 50); if (_free(a, b)) all.Add(Look(a, b, 40, 9)); yield return true; } Part = 0.6 + 0.4 * ++n / good.Count; }
        if (all.Count > 0) { Best = all.OrderBy(x => x.Score).First(); Ok = double.IsFinite(Best.Score); } Part = 1;
    }
}
