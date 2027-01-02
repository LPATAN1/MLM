using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Game.Payload;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rideshare;

/// <summary>
/// The column in the ship. The order itself (turn, doors, doors shut) is the payload's (PayloadDeploy); here is what lies between: the column's clock runs, a row goes out, two taps, the column turns.
/// Each satellite that leaves is written down with its place and speed (RideBook.Flown) and is from then on a sum of the time (RidePath), drawn by RideDraw: no vehicle, nothing to fly or to choose.
/// </summary>
internal static class RideOps
{
    /// <summary>The adapter's push, m/s.</summary>
    public const double Push = 0.6;
    /// <summary>Of a row the first goes a little faster than the next: they draw apart for ever.</summary>
    public static double PushOf(int kind, int nth) => Push - 0.012 * (nth % RideClock.Col(kind).Levels);

    // ------------------------------------------------------------------ the column
    public static int KindOf(Part? p) => p?.Template?.Id is { } id && id.Length == RideGeo.Part.Length + 1 && id.StartsWith(RideGeo.Part, StringComparison.Ordinal) && id[^1] - '1' is >= 0 and var k && k < RideGeo.Kinds.Length ? k : -1;
    public static Part? Column(Vehicle? v) => PayloadBay.Payload(v) is { } p && KindOf(p) >= 0 ? p : null;
    public static KeyframeAnimationModule? Clip(Part column) { foreach (KeyframeAnimationModule a in column.Modules.Get<KeyframeAnimationModule>()) return a; return null; }
    /// <summary>The column's clock, s.</summary>
    public static double Clock(Part column) => Clip(column) is { } a ? PayloadBay.TimeOf(a) : 0;
    /// <summary>The mission aboard: by the ship's books, or the first open one of that kind (a ship from the VAB).</summary>
    public static RideBook.Ride? Aboard(Vehicle? v)
    {
        if (v == null || Column(v) is not { } col) return null;
        int kind = KindOf(col);
        if (RideBook.Of(Econ.Fleet.In(v.Id).FirstOrDefault(c => c.Payload.Length > 0)?.Payload) is { } r && r.Kind == kind) return r;
        return RideBook.Open().Concat(RideBook.Open(true)).Select(q => q.ride).FirstOrDefault(q => q.Kind == kind) ?? RideBook.Of(kind + 1);
    }
    public static int Left(Vehicle v) => Column(v) is { } c ? RideClock.Count(KindOf(c)) - RideClock.Out(KindOf(c), Clock(c)) : 0;
    public static string Line(Vehicle v, Part col) { int k = KindOf(col), n = Left(v); return $"{Aboard(v)?.Name}: {(n == 0 ? "the column is empty" : $"{n} of {RideClock.Count(k)} satellites aboard")}, {RideClock.Kg(k, Clock(col)) / 1000:0.0} t"; }

    // ------------------------------------------------------------------ what it weighs
    private static void Weigh(Part col, double t)
    {
        int k = KindOf(col);
        foreach (InertMass im in col.Modules.Get<InertMass>())
        {
            var mp = im.MassPropertiesAsmb;
            float want = (float)RideClock.Kg(k, t), had = mp.Props.Mass;
            if (Math.Abs(want - had) < 0.5f || had <= 0) return;
            mp.Props.Inertia = mp.Props.Inertia.Scale(want / had);
            mp.Props.Mass = want;
            col.SetInertMassPropertiesAsmb(in mp);
            return;
        }
    }

    public static void InstallHooks(Harmony h)
    {
        var m = AccessTools.Method(typeof(KeyframeAnimationModule), nameof(KeyframeAnimationModule.ApplySaveData));
        if (m == null) { Log.Warn("rideshare: KeyframeAnimationModule.ApplySaveData not found"); return; }
        h.Patch(m, postfix: new HarmonyMethod(typeof(RideOps), nameof(SavePostfix)));
    }
    /// <summary>A saved game, a copy, the same ship made again: KSA gives the part its first mass, the column's clock says how much of it has gone. Before the vehicle is made, so its hull stands right.</summary>
    private static void SavePostfix(KeyframeAnimationModule __instance, ModuleBase.SaveDataBase saveDataBase)
    {
        try { if (saveDataBase is KeyframeAnimationModule.SaveData d && __instance.Parent?.FullPart is { } p && KindOf(p) >= 0) Weigh(p, d.TimeCurrent); }
        catch (Exception ex) { Log.Error("rideshare: the column's mass after a load", ex); }
    }

    // ------------------------------------------------------------------ the order (PayloadDeploy)
    public static void Go(Part col) { if (Clip(col) is { } a) a.TimeGoal = (float)RideClock.End(KindOf(col)); }
    /// <summary>Held where it is; never while one of them is letting go.</summary>
    public static void Hold(Part col)
    {
        if (Clip(col) is not { } a) return;
        int k = KindOf(col); double t = PayloadBay.TimeOf(a);
        for (int n = 0; n < RideClock.Count(k); n++) { double at = RideClock.Nth(k, n).at; if (t > at - 0.1 && t < at + RideGeo.Gone + 0.1) { t = at + RideGeo.Gone + 0.1; break; } }
        a.TimeGoal = (float)Math.Min(t, RideClock.End(k));
    }

    /// <summary>In the physics hand-off: the ship grows lighter as they go. KSA would leave the centre of mass where it was and move the hull (0.4 m a row): the hull stays, the centre goes.</summary>
    public static void Lighten(Vehicle v, Part col)
    {
        double t = Clock(col), had = 0;
        foreach (InertMass im in col.Modules.Get<InertMass>()) { had = im.MassPropertiesAsmb.Props.Mass; break; }
        if (had <= 0 || Math.Abs(had - RideClock.Kg(KindOf(col), t)) < 0.5) return;
        var ps = v.GetPhysicsStatesMutable();
        double3 was = double3.Unpack(ps.Props.CenterOfMassAsmb);
        Weigh(col, t);
        ps.Props.InertMassPropsAsmb = v.Parts.ComputeInertMassPropertiesAsmb().EnsureNonzero();
        ps.Props.RecomputeMassProperties(v.Parts.SubstanceStores, v.Parts.Moles.States);
        ps.Kinematic.PositionPhys += (double3.Unpack(ps.Props.CenterOfMassAsmb) - was).Transform(ps.Kinematic.Body2Phys);
    }

    /// <summary>Those that the clock has let go since the last look, written down. True: there were some.</summary>
    public static bool Release(Vehicle v, Part col, RideBook.Ride ride)
    {
        int k = KindOf(col); double t = Clock(col);
        var f = RideBook.FlownOf(ride.N);
        int had = f?.Sats.Count ?? 0, now = RideClock.Out(k, t);
        if (now <= had || v.Orbit?.Parent is not Celestial body) return false;
        if (f == null) RideBook.S.Flown.Add(f = new RideBook.Flown { N = ride.N, Body = body.Id });
        var sv = v.Orbit.StateVectors;
        double at = sv.StateTime.Seconds();
        doubleQuat asmb2Cci = doubleQuat.Concatenate(col.Asmb2VehicleAsmb, v.GetBody2Cci()), b2c = v.GetBody2Cci();
        double4x4 m = col.MatrixAsmb2VehicleAsmb;
        double3 dir = double3.Normalize((-double3.UnitZ).Transform(asmb2Cci)), rates = v.BodyRates;
        for (int n = had; n < now; n++)
        {
            var (face, level, gone) = RideClock.Nth(k, n);
            var (q, p) = RideClock.Slot(k, face, level, RideClock.Angle(k, gone));
            double late = Math.Clamp(t - gone, 0, 2);
            double3 arm = v.PosAsmbToBody(p.Transform(m)), pos = sv.PositionCci + arm.Transform(b2c) + dir * (PushOf(k, n) * late);
            double3 vel = sv.VelocityCci + double3.Cross(rates, arm).Transform(b2c) + dir * PushOf(k, n);
            doubleQuat a = doubleQuat.Concatenate(q, asmb2Cci);
            f.Sats.Add(new[] { at, Math.Round(pos.X, 4), Math.Round(pos.Y, 4), Math.Round(pos.Z, 4), Math.Round(vel.X, 7), Math.Round(vel.Y, 7), Math.Round(vel.Z, 7), Math.Round(a.X, 6), Math.Round(a.Y, 6), Math.Round(a.Z, 6), Math.Round(a.W, 6), at - late });
        }
        if (now == ride.Count || had == 0) Log.Info(FormattableString.Invariant($"RIDESHARE '{v.Id}': {ride.Name}, {now} of {ride.Count} out, {RideClock.Kg(k, t) / 1000:0.0} t left on the column"));
        return true;
    }

    // ------------------------------------------------------------------ those that are out
    internal sealed class Sat { public RidePath Path = null!; public RideGeo.Sat Geo = null!; public int Model, N; public doubleQuat Left; public double Since; public string Id = ""; }
    internal sealed class Group { public RideBook.Flown Of = null!; public RideBook.Ride Ride = null!; public Celestial Body = null!; public readonly List<Sat> Sats = new(); }
    private static readonly List<Group> _groups = new();
    private static object? _from, _system;

    /// <summary>All the satellites that are out, made anew when a game is loaded.</summary>
    public static List<Group> Groups()
    {
        var s = Econ.Money.S.Rides;
        if (!ReferenceEquals(_from, s) || !ReferenceEquals(_system, Universe.CurrentSystem)) { _groups.Clear(); _from = s; _system = Universe.CurrentSystem; }
        if (s == null || s.Flown.Count == 0) { if (_groups.Count > 0) _groups.Clear(); return _groups; }
        for (int i = 0; i < s.Flown.Count; i++)
        {
            var f = s.Flown[i];
            Group? g = i < _groups.Count ? _groups[i] : null;
            if (g != null && !ReferenceEquals(g.Of, f)) { _groups.Clear(); return Groups(); }
            if (g == null)
            {
                if (Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet(f.Body, out Astronomical a) || a is not Celestial body || RideBook.Of(RideBook.Prefix + f.N) is not { } r) return _groups;
                _groups.Add(g = new Group { Of = f, Ride = r, Body = body });
            }
            while (g.Sats.Count < f.Sats.Count) g.Sats.Add(Make(g.Ride, g.Sats.Count, f.Sats[g.Sats.Count], ((IParentBody)g.Body).Mu, g.Body.MeanRadius));
        }
        return _groups;
    }

    internal static Sat Make(RideBook.Ride r, int n, double[] x, double mu, double radius)
    {
        var (face, level, _) = RideClock.Nth(r.Kind, n); int model = RideClock.SatOf(r.Kind, face, level);
        return new Sat
        {
            N = n, Model = model, Geo = RideGeo.Sats[model], Left = new doubleQuat(x[7], x[8], x[9], x[10]), Since = x[11], Id = $"{r.Name}-{n + 1}",
            Path = new RidePath(mu, x[0], new double3(x[1], x[2], x[3]), new double3(x[4], x[5], x[6]), radius + r.FinalKm * 1000, n, r.Count),
        };
    }

    /// <summary>Of a mission that is out: how many are on their orbit already, and when the last one will be.</summary>
    public static (int home, double last) Homes(int n)
    {
        double now = KsaBridge.Now, last = 0; int home = 0;
        foreach (Group g in Groups()) if (g.Ride.N == n) foreach (Sat s in g.Sats) { if (s.Path.Home(now)) home++; last = Math.Max(last, s.Path.T2); }
        return (home, last);
    }

    // ------------------------------------------------------------------ the orbit the ship goes to
    private static double _lookAt, _needed = double.NegativeInfinity;
    /// <summary>While a ship with a mission aboard counts down or climbs, the ascent aims at the mission's orbit; afterwards the player's own numbers are back (kept in the config meanwhile: a crash loses nothing).</summary>
    public static void Update()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall < _lookAt || Universe.CurrentSystem == null || Program.IsEditorOpen) return;
        _lookAt = wall + 0.25;
        var a = Config.Current.Ascent; var sc = Config.Current.Starship;
        (string Name, double ShipKm, double Incl)? want = null;
        if (RendezvousLaunch.State == RendezvousLaunch.Stage.Off)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v.IsDisposed || v.Parts == null || v is KittenEva) continue;
                var big = Column(v) == null ? BigSats.BigOps.Aboard(v) : null;
                if (Column(v) == null && big == null) continue;
                bool climbs = Autopilots.TryGet(v, out var ap) && ap is { DriverKind: DriverKind.Ascent };
                if (!climbs && !PadLaunch.Running(v) && !Poll.LaunchPoll.Running(v)) continue;
                if (big != null) { want = (big.Name, big.ShipKm, big.Incl); break; }
                if (Left(v) == 0 || Aboard(v) is not { } ride) continue;
                want = (ride.Name, ride.ShipKm, ride.Incl); break;
            }
        if (want is { } to)
        {
            _needed = wall;
            if (sc.RideKeptAlt <= 0) { sc.RideKeptAlt = a.TargetAltitude; sc.RideKeptIncl = a.TargetInclination; Log.Info(FormattableString.Invariant($"RIDESHARE: {to.Name}: the ascent goes to {to.ShipKm:0} km at {to.Incl:0} deg (the player's {a.TargetAltitude / 1000:0} km at {a.TargetInclination:0.0} deg come back after it)")); }
            if (Math.Abs(a.TargetAltitude - to.ShipKm * 1000) > 1 || Math.Abs(a.TargetInclination - to.Incl) > 1e-6) { a.TargetAltitude = to.ShipKm * 1000; a.TargetInclination = to.Incl; Config.Save(); }
        }
        else if (sc.RideKeptAlt > 0 && wall - _needed > 5)
        {
            a.TargetAltitude = sc.RideKeptAlt; a.TargetInclination = sc.RideKeptIncl; sc.RideKeptAlt = 0;
            Config.Save();
            Log.Info(FormattableString.Invariant($"RIDESHARE: the ascent's numbers are the player's again: {a.TargetAltitude / 1000:0} km at {a.TargetInclination:0.0} deg"));
        }
    }
}
