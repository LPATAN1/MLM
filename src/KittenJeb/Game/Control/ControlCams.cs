using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.GroundCrew;
using KittenJeb.Game.Starfactory;
using KSA;
using CrewPlan = KittenJeb.Game.Crew.CrewPlan;

namespace KittenJeb.Game.Control;

/// <summary>The cameras the wall can show: the site's own, those built into the crafts, and one that flies beside each.</summary>
internal static class ControlCams
{
    /// <summary>The pad this flight left, or comes back to.</summary>
    public static int Pad;
    public static Vehicle? Ship, Boost;
    public static bool Apart, Ground, Tall;
    /// <summary>A craft of ours whose cameras are on (Used).</summary>
    internal readonly record struct Out(string Name, bool Booster, Vehicle V);
    /// <summary>Its cameras are on: on a pad (or hanging from its tower's arms), flying or landed away, caught, or standing at Massey's to be tested. Off in the Gigabay, on a stand that waits and on the road
    /// (user 12-29: "me salen las camaras de las ships y booster que hay en las bays").</summary>
    internal static bool Used(string state, bool onPad, bool atMassey) => state is "pad" or "flight" or "arms" || onPad || atMassey;
    internal static bool Used(Econ.Craft c) => Used(c.State, GroundOps.PadOf(c.Vehicle) >= 0, AtMassey(c.Vehicle) != null);
    /// <summary>All of them, those of the flight that is followed first; and the names of these.</summary>
    public static List<Out> Crafts = new();
    public static string ShipName = "", BoostName = "";
    private static readonly Dictionary<string, (Vehicle v, int parts, long at, List<Cam> l)> _own = new();
    private static readonly Dictionary<string, double> _side = new();

    // the long lens stands on the Gigabay's roof, 3 km from the pads; the wide one on the dunes by the sea
    private static readonly Pt Roof = PlantSite.ToSite(30, -192), Dunes = new(820, 180);
    private const double RoofZ = 121, DunesZ = 16;

    /// <summary>Every camera there is: the site's, both pads', Massey's, and each craft's own wherever it is (user 12-28: "todas las camaras disponibles"). First those of what is followed.</summary>
    public static List<Cam> All()
    {
        var l = new List<Cam>();
        string Up(int pad) => GroundOps.PadName(pad).ToUpperInvariant();
        foreach (Out o in Crafts) if (AtMassey(o.V.Id) != null) l.Add(new("s:test" + o.Name, "MASSEY'S, " + o.Name));
        for (int i = 0; i < 2; i++) { int pad = i == 0 ? Pad : 1 - Pad; if (Crew.BoardOps.Job(pad) != null) { l.Add(new("s:crewcar" + pad, "THE CREW'S CARS, " + Up(pad))); l.Add(new("s:crewarm" + pad, "ACCESS ARM, " + Up(pad))); } }
        l.Add(new("s:track", "LONG LENS"));
        l.Add(new("s:tower" + Pad, "TOWER, " + Up(Pad))); l.Add(new("s:pad" + Pad, Up(Pad) + ", GROUND"));
        l.Add(new("s:wide", "THE DUNES"));
        if (GroundOps.TowerAt(1 - Pad) != null) { l.Add(new("s:tower" + (1 - Pad), "TOWER, " + Up(1 - Pad))); l.Add(new("s:pad" + (1 - Pad), Up(1 - Pad) + ", GROUND")); }
        l.Add(new(Globe.Id, "EARTH, ORBITS"));
        if (ControlRoom.Data.Globe.Lunar) l.Add(new(Globe.MoonId, "THE MOON"));
        foreach (Out o in Crafts)
        {
            char g = o.Name == ShipName ? 'S' : o.Name == BoostName ? 'B' : 'O';
            foreach (Cam c in Own(o)) l.Add(c with { Group = g });
            if (Flies(o.V)) l.Add(new("v:" + o.Name, "FROM BESIDE", g, o.Name));
        }
        return l;
    }
    private static bool Flies(Vehicle v) => !GroundHold.Is(v) && !KsaBridge.OnGround(v) && v.GetRadarAltitude() > 1500;
    internal static Stand? AtMassey(string vehicle) => GroundOps.Yard?.Stands.FirstOrDefault(q => q.ForTest && q.Load == vehicle && q.Spot == q.Home);

    /// <summary>What a craft carries. Looking through a ship's parts costs: again only when they change, or every ten seconds (a camera put on it).</summary>
    private static List<Cam> Own(Out o)
    {
        long now = Environment.TickCount64;
        if (_own.TryGetValue(o.Name, out var q) && ReferenceEquals(q.v, o.V) && q.parts == o.V.Parts.Count && now - q.at < 10000) return q.l;
        var l = new List<Cam>();
        // stacked, or docked: the booster has what is on its own parts, the first of the others all the rest
        var with = Crafts.Where(c => ReferenceEquals(c.V, o.V)).ToList();
        bool Mine(string host) => with.Count < 2 || (with.FirstOrDefault(c => c.Booster == host.StartsWith("KJV3_BOOSTER", StringComparison.Ordinal)) is { V: not null } its ? its.Name : with[0].Name) == o.Name;
        foreach (var (id, name, host) in HlsScreens.LiveFeeds.ShipCameras(o.V).Concat(HlsScreens.LiveFeeds.PlacedCameras(o.V)))
            if (Mine(host)) l.Add(new($"c:{o.Name}:{id}", name.ToUpperInvariant(), 'O', o.Name));
        _own[o.Name] = (o.V, o.V.Parts.Count, now, l);
        return l;
    }

    /// <summary>The craft an id is of ("c:S42:part/0/1", "v:S42").</summary>
    internal static (string craft, string cam) Of(string id) { int k = id.IndexOf(':', 2); return k < 0 ? (id[2..], "") : (id[2..k], id[(k + 1)..]); }
    private static Vehicle? By(string craft) => Crafts.FirstOrDefault(c => c.Name == craft).V;
    private static int PadOf(string id) => id.StartsWith("s:tower", StringComparison.Ordinal) || id.StartsWith("s:pad", StringComparison.Ordinal) || id.StartsWith("s:crew", StringComparison.Ordinal) ? id[^1] is '0' or '1' ? id[^1] - '0' : Pad : -1;

    /// <summary>The vehicle a view goes with (KSA wants one for each).</summary>
    public static Vehicle? With(string id)
    {
        if (id.Length < 3) return null;
        if (id[0] != 's') return By(Of(id).craft);
        if (id.StartsWith("s:test", StringComparison.Ordinal)) return By(id[6..]);
        return (PadOf(id) == 1 - Pad ? GroundOps.TowerAt(1 - Pad) : null) ?? Subject() ?? GroundOps.TowerAt(Pad) ?? GroundOps.TowerAt(1 - Pad) ?? Program.ControlledVehicle;
    }

    /// <summary>What the site's cameras look at: the one that comes down, else the ship or the stack.</summary>
    public static Vehicle? Subject()
    {
        if (Apart && Boost is { } b && Falling(b)) return b;
        if (Apart && Ship is { } s && Falling(s)) return s;
        return Apart && Boost is { } low && low.GetRadarAltitude() < 90000 && !KsaBridge.OnGround(low) ? low : Ship ?? Boost;
    }
    private static bool Falling(Vehicle v) => v.GetRadarAltitude() < 30000 && !KsaBridge.OnGround(v);

    private static double Long(Vehicle? v)
    {
        bool ship = false, boost = false;
        foreach (Out o in Crafts) if (ReferenceEquals(o.V, v)) { if (o.Booster) boost = true; else ship = true; }
        return ship && boost ? 125 : boost ? 72 : 52;
    }

    /// <summary>The crew's two cameras, in the tower's plan: the cars at the back door, and the access arm from beside it (one that jumped from the first to the second until 12-29).</summary>
    internal static bool CrewUp(int pad) => (Crew.BoardOps.Job(pad) ?? Crew.BoardOps.Job(1 - pad)) is { } j && (j.Leaving ? j.Riders.Exists(r => r.Leg < Crew.Leg.OffLift) : !j.Riders.Exists(r => r.Leg < Crew.Leg.ToShip));
    internal static (Crew.P3 eye, Crew.P3 look, double fov) CrewView(CrewPlan p, bool arm)
    {
        if (!arm) return (new(-17, 29, 6.5), new(-4, 13.5, 1.6), 52);
        Crew.P3 a = p.Along(12, 27, p.Floor + 6), b = p.Along(12, -27, p.Floor + 6);
        return (a.X * a.X + a.Y * a.Y > b.X * b.X + b.Y * b.Y ? a : b, p.Along(13, 0, p.Floor), 56);
    }

    /// <summary>Where the site's cameras stand (site metres).</summary>
    internal static (Pt at, double z) Stand(string id, GPose m)
    {
        return id switch
        {
            "s:track" => (Roof, RoofZ),
            "s:wide" => (Dunes, DunesZ),
            "s:pad" or "s:pad0" or "s:pad1" => (CrewPlan.ToSite(m.E, m.N, m.H, CrewPlan.MountX + 104, CrewPlan.MountY - 58), 5),
            _ => (CrewPlan.ToSite(m.E, m.N, m.H, 10.6, -14.2), 143.5),
        };
    }

    public static double3 Ecl(Celestial c, double3 ccf) => c.GetPositionEcl() + ccf.Transform(c.GetCcf2Cce());

    /// <summary>What a camera of the site aims at: the stack's middle on its mount, and what flies once it does; how long it is.</summary>
    private static (double3 at, double len) Aim(Celestial c, int pad)
    {
        GPose m = StarbasePad.Home(pad);
        if (pad != Pad)          // the other pad: what stands on its mount, as tall as it is
        {
            bool tall = Crafts.Any(o => !o.Booster && StarbasePad.PadOf(o.V) == pad);
            return (Ecl(c, GroundSite.Point(m.E, m.N, tall ? 74 : 46)), tall ? 122 : 84);
        }
        double3 mount = Ecl(c, GroundSite.Point(m.E, m.N, Tall ? 74 : 46));
        if (Ground || Subject() is not { } v) return (mount, Tall ? 122 : 84);
        double3 at = v.GetPositionEcl();
        double k = Math.Clamp(1 - v.GetRadarAltitude() / 500, 0, 1);          // from the mount's picture to the craft's own without a jump
        if (Apart || k <= 0) return (at, Long(v) * 1.25);
        return (at + (mount - at) * (k * Math.Clamp(1 - (at - mount).Length() / 400, 0, 1)), Long(v) * 1.25);
    }

    /// <summary>The long lens sees it: over the horizon, and not too far.</summary>
    public static bool Seen(Vehicle? v)
    {
        if (v?.Orbit?.Parent is not Celestial { Id: "Earth" } || !GroundSite.Ready(out Celestial c)) return false;
        double3 me = Ecl(c, GroundSite.Point(Roof.E, Roof.N, RoofZ)), up = (me - c.GetPositionEcl()).Normalized(), d = v.GetPositionEcl() - me;
        double far = d.Length();
        return far < 350_000 && (Ground || double3.Dot(d, up) / far > 0.008);
    }

    /// <summary>Where a camera is now, which way it looks and its field of view (ECL, degrees).</summary>
    public static (double3, double3, double3, double)? Pose(string id)
    {
        if (id.Length < 3 || !GroundSite.Ready(out Celestial c)) return null;
        if (id[0] == 'c') return With(id) is { } h ? HlsScreens.LiveFeeds.ShipCameraPose(h, Of(id).cam) : null;
        if (id[0] == 'v') return With(id) is { } v ? Beside(v, id) : null;
        int pad = PadOf(id) is var n and >= 0 ? n : Pad;
        GPose m = StarbasePad.Home(pad);
        double3 up0 = Ecl(c, GroundSite.Point(m.E, m.N, 0)) - c.GetPositionEcl();
        up0 = up0.Normalized();
        (double3, double3, double3, double) To(double3 from, double3 at, double fov)
        {
            double3 f = (at - from).Normalized(), u = up0;
            if (Math.Abs(double3.Dot(f, u)) > 0.985) { GroundSite.Axes(m.E, m.N, m.H, out _, out double3 ahead, out _); u = ahead.Transform(c.GetCcf2Cce()); }
            double3 r = double3.Cross(f, u).Normalized();
            return (from, f, double3.Cross(r, f), fov);
        }
        double3 Site(double e, double n, double z) => Ecl(c, GroundSite.Point(e, n, z));
        double3 Plan(double x, double y, double z) { Pt p = CrewPlan.ToSite(m.E, m.N, m.H, x, y); return Site(p.E, p.N, z); }
        if (id.StartsWith("s:test", StringComparison.Ordinal))
        {
            if (With(id) is not { } on || AtMassey(on.Id) is not { } st) return null;
            return To(Site(st.E + 62, st.N - 74, 14), Site(st.E, st.N, st.Kind == StandKind.Fire ? 26 : 34), 58);
        }
        if (id.StartsWith("s:crew", StringComparison.Ordinal))
        {
            if (Crew.BoardOps.Plan is not { } p2) return null;
            var (eye, look, lens) = CrewView(p2, id.StartsWith("s:crewarm", StringComparison.Ordinal));
            return To(Plan(eye.X, eye.Y, eye.Z), Plan(look.X, look.Y, look.Z), lens);
        }
        var (at, len) = Aim(c, pad);
        var (stand, z) = Stand(id, m);
        double3 p = Site(stand.E, stand.N, z);
        switch (id)
        {
            case "s:track": return To(p, at, Director.Fov((at - p).Length(), len));
            case "s:wide": return To(p, at, Director.Fov((at - p).Length(), len * 2.6, 2, 45));
            case "s:pad" or "s:pad0" or "s:pad1": return To(p, at, Director.Fov((at - p).Length(), len, 3, 66));
            default:
            {
                double far = (at - p).Length();
                // down along the stack; out at whatever comes, once it is near
                if (Ground || pad != Pad || far > 6000) return To(p, Plan(CrewPlan.MountX, CrewPlan.MountY, pad != Pad ? len > 100 ? 84 : 46 : Tall ? 84 : 46), 74);
                return To(p, at, Director.Fov(far, len * 1.5, 5, 72));
            }
        }
    }

    /// <summary>Beside it, on the side the sun lights, seeing it whole.</summary>
    private static (double3, double3, double3, double)? Beside(Vehicle v, string id)
    {
        if (v.Orbit?.Parent is not Celestial c) return null;
        double3 at = v.GetPositionEcl(), up = (at - c.GetPositionEcl()).Normalized(), vel = v.Orbit.StateVectors.VelocityCci.Transform(c.GetCcf2Cci().Inverse().Concatenate(c.GetCcf2Cce()));
        double3 along = vel - up * double3.Dot(vel, up);
        if (along.Length() < 5) along = double3.Cross(double3.UnitZ, up);
        double3 side = double3.Cross(along, up).Normalized();
        double lit = Universe.WorldSun is { } sun ? double3.Dot(side, (sun.GetPositionEcl() - at).Normalized()) : 1;
        if (!_side.TryGetValue(id, out double s) || lit * s < -0.35) _side[id] = s = lit >= 0 ? 1 : -1;          // it does not jump about when the sun is ahead
        double len = Long(v);
        double3 p = at + side * (s * len * 1.55) + up * (len * 0.22) + along.Normalized() * (len * 0.35), f = (at - p).Normalized(), r = double3.Cross(f, up).Normalized();
        return (p, f, double3.Cross(r, f), 46);
    }
}
