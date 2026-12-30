using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game.Econ;
using KittenJeb.Game.GroundCrew;
using KSA;

namespace KittenJeb.Game.Control;

/// <summary>What the globe shows, from the game: where each craft is over the Earth, and the way ahead of the chosen one along KSA's own flight plan, with the burns that are planned in it.</summary>
internal static class GlobeFeed
{
    private static readonly Dictionary<string, Vehicle> _v = new();
    private static double _pathAt;
    private const int Samples = 300;

    private static (double X, double Y, double Z) Km(Celestial c, double3 cci, UniverseTime t)
    {
        double3 ccf = cci.Transform(c.GetCci2Ccf(t));
        return Globe.At(Celestial.GetLatitudeFromCcf(ccf), Celestial.GetLongitudeFromCcf(ccf), Globe.R + (cci.Length() - c.MeanRadius) / 1000);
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
            q.Here = v.Orbit.Parent is Celestial { Id: "Earth" };
            bool ground = KsaBridge.OnGround(v) || GroundHold.Is(v);
            q.Alt = ground ? 0 : Math.Max(0, v.GetRadarAltitude());
            if (ground) q.Speed = 0;
            else
            {
                Vec3 r = KsaBridge.V(v.GetPositionCci()), vel = KsaBridge.V(v.GetVelocityCci());
                q.Speed = v.Orbit.PeriapsisAltitude > 0 ? vel.Length : (vel - KsaBridge.Planet(v.Orbit.Parent).SurfaceVelocity(r)).Length;
            }
            double t0 = c.Story.Where(l => l.What.StartsWith("flight", StringComparison.Ordinal)).Select(l => l.T).DefaultIfEmpty(double.NaN).Max();
            q.T = c.State == "flight" && !ground && now >= t0 ? now - t0 : double.NaN;
            g.All.Add(q);
            _v[c.Name] = v;
        }
    }

    /// <summary>Each frame while a globe is looked at: where they are now; and twice a second the way ahead.</summary>
    public static void Step(double wall)
    {
        if (wall - Globe.Wanted > 1 && Globe.Wanted > 0) return;
        GlobeData g = ControlRoom.Data.Globe;
        g.Now = KsaBridge.Now;
        UniverseTime now = Universe.GetElapsedTime();
        foreach (GlobeCraft q in g.All)
            if (q.Here && _v.TryGetValue(q.Name, out Vehicle? v) && !v.IsDisposed && v.Orbit?.Parent is Celestial { Id: "Earth" } c) q.At = Km(c, v.GetPositionCci(), now);
        if (g.PathOf == Globe.Pick && wall < _pathAt) return;
        _pathAt = wall + 0.5;
        g.PathOf = Globe.Pick;
        g.Path.Clear();
        if (g.All.Find(q => q.Name == Globe.Pick) is { Here: true, Alt: >= 500 } && _v.TryGetValue(Globe.Pick, out Vehicle? me) && !me.IsDisposed) Path(me, g.Path);
    }

    /// <summary>One time round, or down to the ground: KSA's flight plan, and that of each planned burn once it comes (as HlsScreensMap.MapTrack).</summary>
    private static void Path(Vehicle v, List<(double, (double, double, double))> to)
    {
        if (!v.HasMeaningfulOrbit || v.Orbit is not { Parent: Celestial { Id: "Earth" } c } orbit) return;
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
