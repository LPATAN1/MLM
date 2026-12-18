using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Constellation phase 3, the launch planner (docs/STARLINK_CONSTELLATION.md). Shell (altitude, inclination) > plane
/// (RAAN, found from the satellites in service) > ring: each launch continues its plane's train behind the tail until the
/// circle closes; then a new plane (the largest RAAN gap of the shell) or another shell. Launch windows: the site passes
/// under the plane twice a day, northbound and southbound.
/// </summary>
internal static class ConstellationPlanner
{
    /// <summary>Satellites within this many degrees of RAAN are one plane.</summary>
    public const double PlaneTolDeg = 2.0;

    public sealed class Plane
    {
        public Constellation.Shell Shell;
        public double RaanDeg, InclDeg;
        /// <summary>Satellite names (real or virtual) and their orbits.</summary>
        public List<string> Sats = new();
        public List<Orbit> Orbits = new();
        /// <summary>The satellite at the back of the train (the next launch joins behind it) and at its front.</summary>
        public string? Tail, Head;
        /// <summary>Share of the circle the train covers (satellites x spacing / circumference), 0..1.</summary>
        public double RingFull;
        public string Name => $"{Shell.Name}, RAAN {RaanDeg:0.0} deg";
    }

    /// <summary>What the next launch is for (session only): a plane to continue, or a new plane of a shell.</summary>
    public sealed class Mission
    {
        public Constellation.Shell Shell;
        public double RaanDeg;
        public string? Anchor;           // continue behind this satellite (the plane's tail); null = a new plane
        public double InsertionKm;
        public bool Northbound;
        public string Label = "";
    }

    public static Mission? Planned;
    /// <summary>The mission each launch group was flown for (group number -> mission), set when its first satellite leaves.</summary>
    public static readonly Dictionary<int, Mission> ByGroup = new();

    // ---- frames

    /// <summary>The parent's spin axis (CCI).</summary>
    public static double3 North(IParentBody p) => double3.Normalize(new double3(0, 0, 1).Transform(p.GetCcf2Cci()));

    /// <summary>A fixed equatorial reference direction (CCI X put in the equator), and the one 90 deg east of it.</summary>
    private static (double3 x, double3 y) Equator(double3 north)
    {
        double3 x = new double3(1, 0, 0);
        x = double3.Normalize(x - north * double3.Dot(x, north));
        return (x, double3.Cross(north, x));
    }

    public static double RaanDeg(Vehicle v) => RaanDeg(v.Orbit);

    public static double RaanDeg(Orbit o)
    {
        var sv = o.GetStateVectorsAt(Universe.GetElapsedTime());
        double3 north = North(o.Parent);
        double3 h = double3.Cross(sv.PositionCci, sv.VelocityCci);
        double3 node = double3.Cross(north, h);
        if (node.LengthSquared() < 1e-9) return 0;
        var (ex, ey) = Equator(north);
        double raan = Math.Atan2(double3.Dot(node, ey), double3.Dot(node, ex)) * 180 / Math.PI;
        return raan < 0 ? raan + 360 : raan;
    }

    /// <summary>Unit normal of a plane given by RAAN and inclination (prograde: h direction).</summary>
    public static double3 PlaneNormal(IParentBody p, double raanDeg, double inclDeg)
    {
        double3 north = North(p);
        var (ex, ey) = Equator(north);
        double O = raanDeg * Math.PI / 180, i = inclDeg * Math.PI / 180;
        double3 node = ex * Math.Cos(O) + ey * Math.Sin(O);
        double3 inPlane = double3.Cross(north, node);          // 90 deg ahead of the node, in the equator
        // the normal is the north axis tipped by i about the node line, away from the in-plane equatorial direction
        return double3.Normalize(north * Math.Cos(i) - inPlane * Math.Sin(i));
    }

    public static double AngleDiff(double a, double b)
    {
        double d = Math.IEEERemainder(a - b, 360);
        return Math.Abs(d);
    }

    // ---- planes from the satellites in service

    public static List<Plane> Planes()
    {
        var planes = new List<Plane>();
        foreach (var (_, sats) in Constellation.Groups())
            foreach (var s in sats)
            {
                if (s.State != Constellation.State.InService || s.On == null) continue;
                double raan = RaanDeg(s.Orbit);
                var pl = planes.FirstOrDefault(p => p.Shell == s.On && AngleDiff(p.RaanDeg, raan) < PlaneTolDeg);
                if (pl == null) planes.Add(pl = new Plane { Shell = s.On.Value, RaanDeg = raan, InclDeg = s.InclDeg });
                pl.Sats.Add(s.Id);
                pl.Orbits.Add(s.Orbit);
            }
        foreach (var pl in planes) Train(pl);
        return planes.OrderBy(p => p.Shell.AltKm).ThenBy(p => p.RaanDeg).ToList();
    }

    /// <summary>Tail and head of a plane's train: the satellites either side of the largest gap around the circle.</summary>
    private static void Train(Plane pl)
    {
        if (pl.Sats.Count == 0) return;
        var now = Universe.GetElapsedTime();
        var s0 = pl.Orbits[0].GetStateVectorsAt(now);
        double3 hN = double3.Normalize(double3.Cross(s0.PositionCci, s0.VelocityCci));
        double3 p = double3.Normalize(s0.PositionCci), q = double3.Cross(hN, p);
        var u = pl.Sats.Select((id, k) =>
        {
            var r = pl.Orbits[k].GetStateVectorsAt(now).PositionCci;
            double a = Math.Atan2(double3.Dot(r, q), double3.Dot(r, p));
            return (v: id, a < 0 ? a + 2 * Math.PI : a);
        }).OrderBy(x => x.Item2).ToList();
        int gapAt = u.Count - 1;
        double gap = u[0].Item2 + 2 * Math.PI - u[^1].Item2;
        for (int i = 0; i + 1 < u.Count; i++)
            if (u[i + 1].Item2 - u[i].Item2 > gap) { gap = u[i + 1].Item2 - u[i].Item2; gapAt = i; }
        // motion is +u: the train runs from just after the gap (its back) to just before it (its front)
        pl.Tail = u[(gapAt + 1) % u.Count].v;
        pl.Head = u[gapAt].v;
        double a0 = pl.Orbits[0].SemiMajorAxis;
        pl.RingFull = Math.Min(1, pl.Sats.Count * Config.Current.Starship.StarlinkTrainSpacingKm * 1000 / (2 * Math.PI * a0));
    }

    /// <summary>The RAAN for a new plane of a shell: the middle of the largest gap between its planes (none yet: NaN).</summary>
    public static double NewPlaneRaan(Constellation.Shell shell, List<Plane> planes)
    {
        var r = planes.Where(p => p.Shell == shell).Select(p => p.RaanDeg).OrderBy(x => x).ToList();
        if (r.Count == 0) return double.NaN;
        if (r.Count == 1) return (r[0] + 180) % 360;
        double best = -1, at = 0;
        for (int i = 0; i < r.Count; i++)
        {
            double a = r[i], b = i + 1 < r.Count ? r[i + 1] : r[0] + 360;
            if (b - a > best) { best = b - a; at = (a + (b - a) / 2) % 360; }
        }
        return at;
    }

    // ---- launch windows

    /// <summary>OffDeg: how far the plane still misses the site there (a graze that never quite reaches it), deg.</summary>
    public readonly record struct Window(double InSeconds, bool Northbound, double AzimuthDeg, double OffDeg = 0);

    /// <summary>
    /// The next times the launch site lies in the plane (the next two days, 60 s scan then bisection). From the vehicle's
    /// place on the ground (its position turned with the planet).
    /// </summary>
    public static List<Window> Windows(Vehicle site, double raanDeg, double inclDeg, int count = 3, double horizonDays = 2, double grazeTol = 0.005)
    {
        var parent = site.Orbit.Parent;
        double3 siteCcf = site.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(Universe.GetElapsedTime()).Inverse());
        return Windows(parent, siteCcf, raanDeg, inclDeg, count, horizonDays, grazeTol);
    }

    /// <summary>The same from a place on the planet (CCF), no vehicle there needed.</summary>
    public static List<Window> Windows(IParentBody parent, double3 siteCcf, double raanDeg, double inclDeg, int count = 3, double horizonDays = 2, double grazeTol = 0.005)
    {
        var res = new List<Window>();
        var now = Universe.GetElapsedTime();
        double3 n = PlaneNormal(parent, raanDeg, inclDeg);
        double3 north = North(parent);
        double F(double t) => double3.Dot(n, siteCcf.Transform(parent.GetCcf2Cci(now + t)));
        const double step = 60;
        double horizon = horizonDays * 86400;
        double t0 = 0, f0 = F(0), fPrev = double.NaN;
        for (double t = step; t <= horizon && res.Count < count; t += step)
        {
            double f1 = F(t);
            bool cross = f0 == 0 || Math.Sign(f0) != Math.Sign(f1);
            // the plane only grazes the site (its inclination = the site's latitude, a launch due east): no sign change,
            // a minimum of |F| under 0.3 deg - the one window of the day (10-18: 26 deg orbits from Starbase)
            bool graze = !cross && !double.IsNaN(fPrev) && Math.Abs(f0) < grazeTol && Math.Abs(f0) <= Math.Abs(fPrev) && Math.Abs(f0) <= Math.Abs(f1);
            if (cross || graze)
            {
                double a = t0, b = t, fa = f0;
                if (cross)
                    for (int k = 0; k < 30; k++)
                    {
                        double m = 0.5 * (a + b), fm = F(m);
                        if (Math.Sign(fm) == Math.Sign(fa)) { a = m; fa = fm; } else b = m;
                    }
                else
                {
                    a = t0 - step; b = t;
                    for (int k = 0; k < 40; k++)
                    {
                        double x1 = b - 0.618034 * (b - a), x2 = a + 0.618034 * (b - a);
                        if (Math.Abs(F(x1)) < Math.Abs(F(x2))) b = x2; else a = x1;
                    }
                }
                double tw = 0.5 * (a + b);
                double3 r = double3.Normalize(siteCcf.Transform(parent.GetCcf2Cci(now + tw)));
                double3 dir = double3.Normalize(double3.Cross(n, r));        // the orbit's motion there
                double3 east = double3.Normalize(double3.Cross(north, r)), up = r, nLocal = double3.Cross(up, east);
                double az = Math.Atan2(double3.Dot(dir, east), double3.Dot(dir, nLocal)) * 180 / Math.PI;
                res.Add(new Window(tw, double3.Dot(dir, nLocal) > 0, az < 0 ? az + 360 : az, cross ? 0 : Math.Asin(Math.Min(1, Math.Abs(F(tw)))) * 180 / Math.PI));
            }
            fPrev = f0;
            t0 = t;
            f0 = f1;
        }
        return res;
    }

    /// <summary>
    /// RAAN of the plane of a shell's inclination that passes over the site a given time from now (northbound or
    /// southbound): for a shell's first plane, so its first window is soon.
    /// </summary>
    public static double RaanThroughSite(Vehicle site, double inclDeg, double inSeconds, bool northbound)
    {
        var parent = site.Orbit.Parent;
        var now = Universe.GetElapsedTime();
        double3 siteCcf = site.Orbit.StateVectors.PositionCci.Transform(parent.GetCcf2Cci(now).Inverse());
        return RaanThroughPoint(parent, siteCcf.Transform(parent.GetCcf2Cci(now + inSeconds)), inclDeg, northbound);
    }

    /// <summary>RAAN (deg) of the plane of this inclination through a point (CCI), crossing it north- or southbound.</summary>
    public static double RaanThroughPoint(IParentBody parent, double3 pointCci, double inclDeg, bool northbound)
    {
        double3 r = double3.Normalize(pointCci);
        double3 north = North(parent);
        var (ex, ey) = Equator(north);
        double lat = Math.Asin(Math.Clamp(double3.Dot(r, north), -1, 1));
        double lon = Math.Atan2(double3.Dot(r, ey), double3.Dot(r, ex));
        double i = inclDeg * Math.PI / 180;
        double u = Math.Asin(Math.Clamp(Math.Sin(lat) / Math.Max(1e-9, Math.Sin(i)), -1, 1));
        if (!northbound) u = Math.PI - u;
        double dl = Math.Atan2(Math.Cos(i) * Math.Sin(u), Math.Cos(u));
        double raan = (lon - dl) * 180 / Math.PI;
        return ((raan % 360) + 360) % 360;
    }

    // ---- warp to a window

    private static double _warpUntil = double.NaN;
    public static bool WarpingToWindow => !double.IsNaN(_warpUntil);

    public static void WarpTo(double inSeconds)
    {
        _warpUntil = KsaBridge.Now + inSeconds - 180;
        Log.Info($"CONSTELLATION plan: warping to the window ({KittenJeb.Util.Dur.Of(inSeconds)}), back to x1 at T-3 min");
    }

    public static void StopWarp() { _warpUntil = double.NaN; Universe.SetSimulationSpeed(1, false); }

    /// <summary>Every frame: the warp toward a window, slowing as it comes.</summary>
    public static void Update()
    {
        if (double.IsNaN(_warpUntil)) return;
        double left = _warpUntil - KsaBridge.Now;
        if (left <= 0) { StopWarp(); Log.Info("CONSTELLATION plan: T-3 min to the window"); return; }
        double want = left > 6 * 3600 ? 10000 : left > 3600 ? 1000 : left > 600 ? 100 : left > 60 ? 10 : 1;
        if (Math.Abs(Universe.GetSimulationSpeed() - want) > 0.5) Universe.SetSimulationSpeed(want, false);
    }

    // ---- planning

    /// <summary>The ascent for a mission: inclination, direction of the window, insertion orbit.</summary>
    public static void SetAscent(Mission m)
    {
        var a = Config.Current.Ascent;
        a.TargetInclination = m.Shell.InclDeg;
        a.Northbound = m.Northbound;
        a.TargetAltitude = m.InsertionKm * 1000;
        Planned = m;
        Log.Info($"CONSTELLATION plan: {m.Label}; ascent set to {m.InsertionKm:0} km, {m.Shell.InclDeg:0.0} deg, {(m.Northbound ? "northbound" : "southbound")}");
    }

    /// <summary>A launch group got its number: it carries the planned mission (once).</summary>
    public static void OnNewGroup(int group)
    {
        if (Planned == null) return;
        ByGroup[group] = Planned;
        Log.Info($"CONSTELLATION plan: {Constellation.Prefix}{group} flies '{Planned.Label}'");
        Planned = null;
    }
}
