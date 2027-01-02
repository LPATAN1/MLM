using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Game.Sci;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;
using Sample = KittenJeb.Game.Sci.Sample;

namespace KittenJeb.Game.Rover;

/// <summary>
/// What the rover carries for science: four lockers on its flanks with real room behind their doors, and the floor of its airlock for what is too tall for them. The same kit as the HLS's
/// (Game/Sci): a thing in here is in a "locker" of this rover, so it is saved, and a full sample box is a full sample box. And the bench inside: whoever sits at it looks at the samples
/// aboard one by one; each gives a third of its science at once, and its full worth when it reaches the Earth.
/// </summary>
internal static class RoverStow
{
    /// <summary>The compartments: the lockers' numbers (their clips), then the airlock.</summary>
    public static readonly int[] Lockers = { 1, 2, 6, 7 };
    public const int Lock = 4, Count = 5;
    public const double Deep = 0.60, Tall = 0.285, Low = 1.190, Face = 2.110;
    private static readonly (double y, double w)[] Door = { (-0.85, 0.78), (-0.03, 0.78), (-0.85, 0.78), (-0.03, 0.78) };

    public static string ClipOf(int comp) => comp == Lock ? "door" : "lock" + Lockers[comp];
    public static string NameOf(int comp) => comp switch { 0 => "Left locker, rear", 1 => "Left locker, front", 2 => "Right locker, rear", 3 => "Right locker, front", _ => "Airlock floor" };

    /// <summary>Where a kitten reaches it from (the rover's frame).</summary>
    public static double3 At(int comp) => comp == Lock ? new double3(1.0, -2.55, 0) : new double3(1.33, Door[comp].y, comp < 2 ? Face + 0.05 : -Face - 0.05);

    public readonly record struct Place(Thing T, double4x4 M, double3 Lo, double3 Hi);

    /// <summary>How a thing lies to be as low as it can: on its feet, its back or its side.</summary>
    public static (int tip, double3 lo, double3 hi) Lie(Kind k)
    {
        int best = 0; double low = double.MaxValue;
        for (int tip = 0; tip < 3; tip++) { var (_, lo, hi) = SciPlace.Stand(k, tip); double h = hi.Z - lo.Z; if (h < low - 0.004) { low = h; best = tip; } }
        var b = SciPlace.Stand(k, best); return (best, b.lo, b.hi);
    }

    /// <summary>Everything in a compartment, each in its place (its own frame to the rover's); whether all of it fits.</summary>
    public static (List<Place> places, bool fits) Layout(int comp, IEnumerable<Thing> things)
    {
        var l = new List<Place>(); bool fits = true, air = comp == Lock;
        double e = comp is 2 or 3 ? -1 : 1, width = air ? 1.40 : Door[comp].w - 0.06, deep = air ? 0.58 : Deep - 0.03, tall = air ? 0.95 : Tall - 0.008, at = -width / 2;
        foreach (Thing t in things)
        {
            var (tip, lo, hi) = Lie(t.K);
            if (air) { var st = SciPlace.Stand(t.K, 0); (tip, lo, hi) = (0, st.lo, st.hi); }
            double x = hi.X - lo.X, y = hi.Y - lo.Y, h = hi.Z - lo.Z; bool turn = x > y && x <= deep || y > deep && x <= deep; double w = turn ? y : x, d = turn ? x : y;
            if (at + w > width / 2 + 1e-9 || d > deep || h > tall) fits = false;
            // its middle on the floor, turned if it takes less of the width so; then across -> along the locker, deep -> into it, up -> up
            double4x4 m = SciPlace.Stand(t.K, tip).m * double4x4.CreateTranslation(new double3(-(lo.X + hi.X) / 2, -(lo.Y + hi.Y) / 2, -lo.Z)) * double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), turn ? Math.PI / 2 : 0));
            double3 up = new(1, 0, 0), across = air ? new double3(0, 0, -1) : new double3(0, -e, 0), into = double3.Cross(up, across);      // its front to whoever opens the door
            double3 foot = air ? new double3(1.262, -1.60, at + w / 2) : new double3(Low + 0.010, Door[comp].y + e * (at + w / 2), e * (Face - 0.04 - d / 2));
            m = m * double4x4.CreateFromQuaternion(KittenJeb.Modules.DockJets.FromAxes(across, into, up)) * double4x4.CreateTranslation(foot);
            l.Add(new Place(t, m, lo, hi)); at += w + 0.015;
        }
        return (l, fits);
    }

    public static IEnumerable<Thing> In(string rover, int comp) => SciWorld.Things.Where(t => t.W == Where.Locker && t.Host == rover && t.Slot == comp).OrderBy(t => t.Id);
    public static bool Room(string rover, int comp, Thing t) => t.K != Kind.Cart && Layout(comp, In(rover, comp).Where(x => x != t).Append(t)).fits;

    /// <summary>Wherever there is room for it: the lockers, then the airlock's floor.</summary>
    public static bool Stow(Vehicle v, Thing t)
    {
        for (int c = 0; c < Count; c++) if (Room(v.Id, c, t)) { SciWorld.PutInLocker(t, v, c); return true; }
        return false;
    }

    public static Vehicle? NearRover(KittenEva k)
    {
        double3 me = StarAnt.CcfOf(k); Vehicle? best = null; double bd = 80;
        foreach (Vehicle v in Program.VehiclesInFrame) if (!v.IsDisposed && v.Parent == k.Parent && RoverOps.Is(v) && (RoverOps.CcfOf(v) - me).Length() is var d && d < bd) { bd = d; best = v; }
        return best;
    }

    // ------------------------------------------------------------------ drawn (SciDraw): only what can be seen, behind an open door
    public static void Draw(Vehicle v, Camera cam, Action<Thing, double4x4> item)
    {
        RoverOps.State s = RoverOps.Of(v);
        double3 com = v.CenterOfMassAsmb, ego = cam.GetPositionEgo(v); doubleQuat a2e = v.Asmb2Ego;
        for (int c = 0; c < Count; c++)
        {
            if (s.Clips[ClipOf(c)].T < 0.02 && !(c == Lock && s.Clips["hatch"].T > 0)) continue;
            foreach (Place p in Layout(c, In(v.Id, c)).places)
                item(p.T, p.M * double4x4.CreateTranslation(-com) * double4x4.CreateFromQuaternion(a2e) * double4x4.CreateTranslation(ego));
        }
    }

    // ------------------------------------------------------------------ the bench
    public const double LookS = 25, Share = 1 / 3.0;
    public static readonly HashSet<int> Looked = new();
    public static int Now = -1; public static double Done; private static double _at = double.NaN;

    /// <summary>The samples aboard: in the pouches of who is in it, or in a box in its lockers.</summary>
    public static List<Sample> Aboard(Vehicle v)
    {
        var crew = RoverCrew.Seats(v).Select(RoverCrew.Who).Where(n => n.Length > 0).ToHashSet();
        var boxes = SciWorld.Things.Where(t => t.W == Where.Locker && t.Host == v.Id).Select(t => t.Id).ToHashSet();
        return SciWorld.Samples.Where(s => !s.Returned && (s.Box >= 0 ? boxes.Contains(s.Box) : crew.Contains(s.Holder))).ToList();
    }
    public static double Worth(Sample s) => s.Kg * PtsPerKg(s.Type) * (0.6 + 0.4 * s.Doc) * Share;

    public static void Update(double wallDt)
    {
        double now = KsaBridge.Now, dt = double.IsNaN(_at) || now < _at ? 0 : Math.Min(now - _at, 3600); _at = now;
        // what a kitten held when the game was saved, if it had come from a rover: back in it (SciWorld.Load leaves it without a place)
        foreach (Thing t in SciWorld.Things.Where(x => x.W == Where.Locker && x.Slot < 0).ToList())
            if (RoverOps.All().FirstOrDefault(r => r.Id == t.Host) is Vehicle home && !Stow(home, t) && home.Parent is Celestial land) SciWorld.PutOnGround(t, land, RoverOps.PointCcf(home, new double3(0, -4.5, 1)), 0);
        if (Now < 0) return;
        Vehicle? v = RoverOps.All().FirstOrDefault(r => Aboard(r).Any(s => s.No == Now));
        Sample? smp = SciWorld.Samples.FirstOrDefault(s => s.No == Now);
        if (v == null || smp == null || RoverCrew.Seat(v, "bench") is not IVASeat b || b.AssignedKittenHash == KeyHash.Zero) { Now = -1; Done = 0; return; }
        Done += dt / LookS;
        if (Done < 1) return;
        Looked.Add(Now); double pts = Worth(smp);
        SciLedger.Add(pts, "rover's bench");
        SciWorld.Say($"Sample {smp.No} looked at: {SciCatalog.RockName(smp.Type)}, {pts:0.0} science points. Its full worth still waits on Earth.");
        Now = Aboard(v).FirstOrDefault(s => !Looked.Contains(s.No))?.No ?? -1; Done = 0;                         // and on with the next one
    }
}
