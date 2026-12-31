using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KSA;

namespace KittenJeb.Game.Control;

/// <summary>What the globe shows, from the game: where each craft is over the Earth, and the way ahead of the chosen one along KSA's own flight plan, with the burns that are planned in it.
/// The same over the Moon, and for one that goes there the whole way.</summary>
internal static class GlobeFeed
{
    private static readonly Dictionary<string, Vehicle> _v = new();
    private static readonly Dictionary<string, double> _bound = new();
    private static double _pathAt, _dotsAt;
    private const int Samples = 300;

    private static char World(IParentBody? p) => p is Celestial c ? c.Id switch { "Earth" => 'E', "Luna" => 'M', _ => '-' } : '-';
    private static Celestial? Luna => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet("Luna", out Astronomical? a) ? a as Celestial : null;

    private static (double X, double Y, double Z) Km(Celestial c, double3 cci, UniverseTime t)
    {
        double3 ccf = cci.Transform(c.GetCci2Ccf(t));
        return Globe.At(Celestial.GetLatitudeFromCcf(ccf), Celestial.GetLongitudeFromCcf(ccf), World(c) == 'M' ? Globe.R * cci.Length() / c.MeanRadius : Globe.R + (cci.Length() - c.MeanRadius) / 1000);
    }

    /// <summary>Which crafts there are, and their numbers: with the rest of the room's, five times a second. Those that stand at a stand or in a hall are not on it.</summary>
    public static void Read(List<Craft> all, double now)
    {
        GlobeData g = ControlRoom.Data.Globe;
        _v.Clear();
        var old = new Dictionary<string, GlobeCraft>();
        foreach (GlobeCraft c in g.All) old[c.Name] = c;
        g.All.Clear();
        foreach (Craft c in all)
        {
            if (c.State is not ("pad" or "flight" or "arms") || MissionMenu.World(c) is not { Orbit: not null } v) continue;
            GlobeCraft q = old.GetValueOrDefault(c.Name) ?? new GlobeCraft { Name = c.Name };
            q.Kind = c.Booster ? "booster" : ControlRoom.KindOf(c.Name);
            q.Vehicle = v.Id;
            q.Where = MissionMenu.Where(c);
            q.Body = World(v.Orbit.Parent);
            bool ground = KsaBridge.OnGround(v) || GroundHold.Is(v);
            q.Alt = ground ? 0 : Math.Max(0, v.GetRadarAltitude());
            if (ground) q.Speed = 0;
            else
            {
                Vec3 r = KsaBridge.V(v.GetPositionCci()), vel = KsaBridge.V(v.GetVelocityCci());
                q.Speed = v.Orbit.PeriapsisAltitude > 0 ? vel.Length : (vel - KsaBridge.Planet(v.Orbit.Parent).SurfaceVelocity(r)).Length;
            }
            double t0 = c.Story.Where(l => l.What.StartsWith("flight", StringComparison.Ordinal)).Select(l => l.T).DefaultIfEmpty(double.NaN).Max();
            // its plan is made anew during a burn, and has no Moon in it for a moment: for so long it still goes there
            double wall = Environment.TickCount64 / 1000.0;
            if (!ground && q.Body == 'E' && c.State == "flight" && Legs(v, null)) _bound[c.Name] = wall;
            q.ToMoon = q.Body == 'E' && !ground && _bound.TryGetValue(c.Name, out double seen) && wall - seen < 15;
            q.T = c.State == "flight" && !ground && now >= t0 ? now - t0 : double.NaN;
            g.All.Add(q);
            _v[c.Name] = v;
        }
        double w2 = Environment.TickCount64 / 1000.0;
        if (w2 < _dotsAt) return;
        _dotsAt = w2 + 2;
        Dots(g);
    }

    /// <summary>What there is on the Moon that is not of the fleet: each base once, and the vehicles that are not by one.</summary>
    private static void Dots(GlobeData g)
    {
        g.Dots.Clear();
        if (Luna is not { } moon) return;
        var at = new List<double3>();
        bool New(double3 p) { if (at.Exists(o => (o - p).Length() < 5000)) return false; at.Add(p); return true; }
        (double, double, double) Km2(double3 ccf) => Globe.At(Celestial.GetLatitudeFromCcf(ccf), Celestial.GetLongitudeFromCcf(ccf), Globe.R * ccf.Length() / moon.MeanRadius);
        foreach (var s in Base.BaseWorld.Sites) if (s.Body == "Luna" && New(s.Origin)) g.Dots.Add(("BASE", Km2(s.Origin)));
        var ours = _v.Values.Select(v => v.Id).ToHashSet();
        doubleQuat turn = moon.GetCci2Ccf(Universe.GetElapsedTime());
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (g.Dots.Count >= 40) break;
            if (v.IsDisposed || v is KittenEva || World(v.Orbit?.Parent) != 'M' || ours.Contains(v.Id)) continue;
            double3 p = v.GetPositionCci().Transform(turn);
            if (New(p)) g.Dots.Add(("", Km2(p)));
        }
    }

    /// <summary>Each frame while a globe is looked at: where they are now; and twice a second the way ahead.</summary>
    public static void Step(double wall)
    {
        bool Seen(Globe.Ball b) => wall - b.Wanted <= 1 || Globe.Wanted < 0;
        bool earth = Seen(Globe.Earth), moon = Seen(Globe.Moon);
        if (!earth && !moon) return;
        GlobeData g = ControlRoom.Data.Globe;
        g.Now = KsaBridge.Now;
        UniverseTime now = Universe.GetElapsedTime();
        foreach (GlobeCraft q in g.All)
            if (q.Body != '-' && _v.TryGetValue(q.Name, out Vehicle? v) && !v.IsDisposed && v.Orbit?.Parent is Celestial c && World(c) == q.Body) q.At = Km(c, v.GetPositionCci(), now);
        if (g.Way.Of == Globe.Earth.Pick && g.MoonWay.Of == Globe.Moon.Pick && wall < _pathAt) return;
        _pathAt = wall + 0.5;
        foreach (Globe.Ball b in new[] { Globe.Earth, Globe.Moon })
        {
            if (b == Globe.Earth ? !earth : !moon) continue;
            GlobeWay way = g.WayOf(b.World);
            way.Of = b.Pick;
            way.At.Clear();
            if (g.All.Find(q => q.Name == b.Pick) is not { } me || !_v.TryGetValue(b.Pick, out Vehicle? v) || v.IsDisposed) continue;
            if (me.Body == b.World && me.Alt >= 500) Path(v, way);
            else if (b.World == 'M' && me.ToMoon) Trip(v, me.Name, g.Trip);
        }
    }

    /// <summary>The whole way to the Moon, in the ground's axes of this moment, that do not turn: what is flown of this orbit, what is to come, and the Moon where it will stand.</summary>
    private static void Trip(Vehicle v, string name, GlobeTrip to)
    {
        if (v.Orbit?.Parent is not Celestial c || Luna is not { } moon) return;
        UniverseTime t0 = Universe.GetElapsedTime();
        double3 here = v.GetPositionCci();
        var ahead = new List<(double, double, double)>();
        (double, double, double) Put(double3 cci) => Km(c, cci, t0);
        _put = Put; _moonAt = null; _arrive = double.NaN;
        bool there = Legs(v, ahead);
        if (!there && to.Of == name) { to.Now = Put(here); return; }          // the plan is being made anew: the last one stays
        to.Of = name;
        to.Now = Put(here);
        to.Left = (((IOrbiter)moon).GetPositionCci(t0) - here).Length() / 1000 - moon.MeanRadius / 1000;
        to.Arrive = _arrive;
        if (_moonAt is { } m) to.Moon = Put(m);
        to.Ahead.Clear(); to.Ahead.AddRange(ahead);
        to.Back.Clear();
        if (v.Orbit is { } o && (o.Eccentricity >= 1 || o.Apoapsis > 5e7))
        {
            double since = o.GetTimeSincePeriapsisThisOrbit(t0).Seconds();
            if (since > 0 && since < 20 * 86400) for (int i = 0; i <= 80; i++) to.Back.Add(Put(o.GetStateVectorsAt(t0 - since * (1 - Math.Pow(i / 80.0, 2))).PositionCci));
        }
    }
    private static Func<double3, (double, double, double)>? _put;
    private static double3? _moonAt;
    private static double _arrive;

    /// <summary>Along the plan, leg by leg, a planned burn's own from its moment on: true if it comes to the Moon. to: its points too, as far as the closest to the Moon, that being held where it is when the craft comes
    /// into its reach (so the line is one).</summary>
    private static bool Legs(Vehicle v, List<(double, double, double)>? to)
    {
        if (!v.HasMeaningfulOrbit || v.Orbit?.Parent is not Celestial c) return false;
        BurnPlan burns = v.FlightComputer.BurnPlan;
        FlightPlan plan = v.FlightPlan;
        UniverseTime t = Universe.GetElapsedTime(), last = t + 20 * 86400.0;
        int b = 0;
        for (int leg = 0; leg < 24 && t < last; leg++)
        {
            for (; burns.TryGetBurn(b, out Burn burn) && burn.BranchTime <= t; b++) if (burn.FlightPlan.Patches.Count > 0) plan = burn.FlightPlan;
            PatchedConic? p = plan.TryFindPatch(t);
            if (p == null) return false;
            UniverseTime end = UniverseTime.Min(p.EndTime, last);
            if (World(p.PrimaryBody) == 'M')
            {
                if (to == null) return true;
                var moon = (Celestial)p.PrimaryBody;
                double3 at = ((IOrbiter)moon).GetPositionCci(t);
                _moonAt = at;
                UniverseTime low = p.Orbit.TimeAtPeriapsis;
                UniverseTime close = low > t && low < end ? low : p.EndTransition == PatchTransition.Impact ? end : t;
                _arrive = close.Seconds();
                doubleQuat turn = moon.GetCce2Cci().Inverse(), turn2 = c.GetCce2Cci();
                double span = (close - t).Seconds();
                for (int i = 0; i <= 60 && span > 0; i++) to.Add(_put!(at + p.GetStateVectorsAt(t + span * i / 60).PositionCci.Transform(turn).Transform(turn2)));
                return true;
            }
            if (p.PrimaryBody != c) return false;
            bool cut = false;
            if (burns.TryGetBurn(b, out Burn next) && next.BranchTime < end) { end = next.BranchTime; cut = true; }
            if (to != null)
            {
                double span = (end - t).Seconds();
                for (int i = 0; i <= 120; i++) to.Add(_put!(p.GetStateVectorsAt(t + span * Math.Pow(i / 120.0, 2)).PositionCci));
            }
            if (!cut && p.EndTransition is PatchTransition.Impact or PatchTransition.Final) return false;
            t = end + 0.001;
        }
        return false;
    }

    /// <summary>One time round, or down to the ground: KSA's flight plan, and that of each planned burn once it comes (as HlsScreensMap.MapTrack).</summary>
    private static void Path(Vehicle v, GlobeWay way)
    {
        var to = way.At;
        way.Open = false;
        if (!v.HasMeaningfulOrbit || v.Orbit is not { Parent: Celestial c } orbit) return;
        way.Open = !orbit.IsBound();
        double span = orbit.IsBound() ? orbit.Period : 86400, now = KsaBridge.Now;
        if (!(span > 0)) return;
        span = Math.Min(span, 10 * 86400);
        UniverseTime t0 = Universe.GetElapsedTime();
        BurnPlan burns = v.FlightComputer.BurnPlan;
        FlightPlan plan = v.FlightPlan;
        PatchedConic? last = null;
        int b = 0;
        for (int j = 0; j < Samples; j++)
        {
            double dt = span * j / (Samples - 1);
            UniverseTime t = t0 + dt;
            for (; burns.TryGetBurn(b, out Burn burn); b++)
            {
                if (!(burn.BranchTime <= t)) break;
                if (burn.FlightPlan.Patches.Count > 0) plan = burn.FlightPlan;
            }
            PatchedConic? p = plan.TryFindPatch(t);
            if (p == null && last != null && last.EndTransition == PatchTransition.Impact && t > last.EndTime) p = last;
            if (p == null || p.PrimaryBody != c) break;
            last = p;
            bool end = p.EndTransition == PatchTransition.Impact && t >= p.EndTime;
            if (end) t = p.EndTime;
            to.Add((now + dt, Km(c, p.GetStateVectorsAt(t).PositionCci, t)));
            if (end) break;
        }
    }
}
