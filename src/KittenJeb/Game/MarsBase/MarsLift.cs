using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Game.Payload;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>
/// The lift that makes a Starship V3 Cargo a Martian one (user 01-01-2027: "añadir el ascensor para convertir una v3 cargo en una v3 cargo Martian"): a frame that stands on the
/// payload adapter like any payload and stays there, three telescopic beams a side that come out of the bay's doors, the lunar cargo ship's platform on two ropes, two crates.
/// It goes by the lunar lift's clock (CargoLiftGeo: doors, beams out, down, ramps), so all that is written for that one works with it (CargoLift); only the way down is its own,
/// measured to the ground each time: whatever legs the ship gets, or none, it arrives. Its pieces are put by code, not by a clip.
/// </summary>
internal static class MarsLift
{
    /// <summary>One ship's lift: T and Goal are seconds of the lunar clock, H the second crate's ropes, Drop how far the platform has to go down.</summary>
    public sealed class State
    {
        public double T, Goal, H, HGoal, Drop = 34, At = double.NaN, UpSince = double.NaN;
        /// <summary>The ship stands on its own legs: two of their feet are where the side ramps come down, so only the front one does.</summary>
        public bool Legs;
        internal Part? Root;
        internal readonly Dictionary<string, Part> Pieces = new();
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    public static State Of(Vehicle v) => States.GetOrCreateValue(v);

    public static bool IsKit(Part? p) => p?.Template?.Id == MarsGeo.Lift;
    public static Part? KitOf(Vehicle? v) => PayloadBay.Payload(v) is { } p && IsKit(p) ? p : null;
    public static bool Has(Vehicle? v) => KitOf(v) != null;

    // ------------------------------------------------------------------ the sums (tools/mars/lift.py poses(); bench MARS=1)
    internal static double Ease(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    /// <summary>The way down, 0..1, over the time of it: it starts and stops gently, in between at one speed.</summary>
    internal static double Way(double f)
    {
        const double a = 0.05;
        f = Math.Clamp(f, 0, 1);
        if (f > 0.5) return 1 - Way(1 - f);
        return f < a ? f * f / (2 * a * (1 - a)) : (f - a / 2) / (1 - a);
    }
    /// <summary>With its own legs out the platform goes this much (m) further from the hull: an arm of the two legs beside it is where its inner corners were (build/legplat.py: 11 cm into it).</summary>
    public const double LegsOut = 0.45;
    public static double Out(double t) => Ease((t - CargoLiftGeo.DoorsOpen) / (CargoLiftGeo.ArmsOut - CargoLiftGeo.DoorsOpen));
    public static double Down(State s) => s.Drop * Way((s.T - CargoLiftGeo.ArmsOut) / (CargoLiftGeo.Lowered - CargoLiftGeo.ArmsOut));
    public static double Ramps(double t) => Ease((t - CargoLiftGeo.Lowered) / (CargoLiftGeo.End - CargoLiftGeo.Lowered));

    internal readonly record struct Pose(string Key, double3 At, doubleQuat Rot, double3 Scale);
    private static readonly double3 One = new(1, 1, 1);
    private static readonly doubleQuat Round = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), Math.PI);

    /// <summary>Where every piece that moves is, in the kit's own frame (x up from the adapter, the doors at -z).</summary>
    internal static List<Pose> Poses(double t, double down, double hoist, bool sides = true)
    {
        double o = Out(t), z = -(MarsGeo.OutZ + (sides ? 0 : LegsOut)) * o, px = MarsGeo.Floor - down, open = MarsGeo.RampTurn * Ramps(t), h = Ease(hoist / CargoLiftGeo.HoistEnd), yoke = MarsGeo.Yoke - MarsGeo.Shelf * h;
        doubleQuat q0 = doubleQuat.Identity;
        double more = sides ? 0 : LegsOut;          // the beams too, half of it each
        var l = new List<Pose>(28) { new("SECOND", new double3(0, 0, -(MarsGeo.Second + more / 2) * o), q0, One), new("THIRD", new double3(0, 0, -(MarsGeo.Third + more) * o), q0, One) };
        for (int i = 0; i < 2; i++)
        {
            double s = i == 0 ? 1 : -1;
            l.Add(new("TROLLEY" + i, new double3(0, s * MarsGeo.BeamY, z), i == 0 ? q0 : Round, One));
            l.Add(new("ROPE" + i, new double3(MarsGeo.RopeX, s * MarsGeo.RopeY, z), q0, new double3(MarsGeo.RopeX - (px + MarsGeo.Post + 0.10), 1, 1)));
            l.Add(new("BLOCK" + i, new double3(px + MarsGeo.Post, s * MarsGeo.RopeY, z), q0, One));
        }
        l.Add(new("YOKE", new double3(yoke, 0, 0), q0, One));
        for (int i = 0; i < 4; i++)
            l.Add(new("ROPEY" + i, new double3(MarsGeo.WinchX, i is 0 or 3 ? -MarsGeo.WinchY : MarsGeo.WinchY, i < 2 ? -MarsGeo.WinchZ : MarsGeo.WinchZ), q0, new double3(MarsGeo.WinchX - yoke - 0.12, 1, 1)));
        double3 p = new(px, 0, z);
        foreach (string k in new[] { "Platform", "Crate", "Ants" }) l.Add(new(k, p, Round, One));
        l.Add(new("CrateShelf", new double3(MarsGeo.Floor + MarsGeo.Shelf * (1 - h), 0, 0), Round, One));
        // the ramps: in the platform's frame its outward side is +z, here turned half round. The one at the ship's side stays up: the hull is there
        void Wall(string k, double3 hinge, double3 axis, double turn) => l.Add(new(k, p + hinge.Transform(Round), doubleQuat.Concatenate(doubleQuat.CreateFromAxisAngle(axis, turn), Round), One));
        Wall("WallF", new double3(0, 0, 2.25), new double3(0, -1, 0), open);
        Wall("WallB", new double3(0, 0, -2.25), new double3(0, 1, 0), 0);
        Wall("WallS", new double3(0, -2.60, 0), new double3(0, 0, -1), sides ? open : 0);
        Wall("WallP", new double3(0, 2.60, 0), new double3(0, 0, 1), sides ? open : 0);
        return l;
    }

    private static void Put(Part kit, State s)
    {
        if (s.Root != kit)
        {
            s.Root = kit;
            s.Pieces.Clear();
            foreach (Part sp in kit.SubParts) s.Pieces[sp.Id] = sp;
        }
        foreach (Pose p in Poses(s.T, Down(s), s.H, !s.Legs))
            if (s.Pieces.TryGetValue($"{MarsGeo.Lift}_{p.Key}1", out Part? part)) { part.PositionParentAsmb = p.At; part.Asmb2ParentAsmb = p.Rot; if (part.Scale.X != p.Scale.X) part.Scale = p.Scale; }
    }

    /// <summary>The platform of this ship, the piece itself.</summary>
    public static Part? Platform(Vehicle v) => KitOf(v) is { } kit ? kit.SubParts.ToArray().FirstOrDefault(p => p.Id == MarsGeo.Lift + "_Platform1") : null;

    // ------------------------------------------------------------------ its clock
    /// <summary>"": it can go there.</summary>
    public static string WhyNot(Vehicle v, double t)
    {
        if (t <= 0.01) return "";
        if (Starfactory.LiftOps.At(v.Id)) return "the payload lift works at it";
        if (!KsaBridge.Stands(v)) return "the Mars lift works once landed";
        if (MarsSqd.Near(v) != null) return "the refuelling robot is at the ship's port, under the lift: disconnect it first";
        if (t > CargoLiftGeo.ArmsOut + 0.01 && v.Orbit?.Parent is Celestial { Id: "Earth" }) return "the platform goes down on another world, not at the pad";
        return "";
    }

    public static void GoTo(Vehicle v, double t)
    {
        State s = Of(v);
        t = Math.Clamp(t, 0, CargoLiftGeo.End);
        if (t > s.T && WhyNot(v, t) is { Length: > 0 } no) { UI.MainWindow.Notify(no); return; }
        s.Goal = t;
    }

    /// <summary>The platform right out, in the ship's frame, from where the kit sits in her: its middle, along it, and out away from her.</summary>
    internal static (double3 at, double3 y, double3 z) Spot(double3 kit, doubleQuat rot, bool legs)
    {
        Pose p = Poses(CargoLiftGeo.ArmsOut, 0, 0, !legs).Single(x => x.Key == "Platform");
        doubleQuat q = doubleQuat.Concatenate(p.Rot, rot);
        return (kit + p.At.Transform(rot), new double3(0, 1, 0).Transform(q), new double3(0, 0, 1).Transform(q));
    }

    /// <summary>From the platform as it hangs out there to the highest ground under it, along the ship.</summary>
    private static double Measure(Vehicle v, Part kit)
    {
        if (v.Parent is not Celestial c) return 34;
        doubleQuat q = StarAnt.Body2Ccf(v);
        double3 Ccf(double y, double z) => StarAnt.CcfOf(v) + (kit.PositionVehicleAsmb + new double3(MarsGeo.Floor, y, z).Transform(kit.Asmb2VehicleAsmb) - v.CenterOfMassAsmb).Transform(q);
        double3 up = new double3(1, 0, 0).Transform(kit.Asmb2VehicleAsmb).Transform(q);
        double least = double.PositiveInfinity;
        foreach (double y in new[] { -2.3, 0, 2.3 })
            foreach (double z in new[] { -2.0, 0, 2.0 })
            {
                double3 at = Ccf(y, z - MarsGeo.OutZ - (MarsLegs.Has(v) ? LegsOut : 0));
                double r = at.Length(), lean = Math.Max(0.7, double3.Dot(up, at / r));
                least = Math.Min(least, (r - c.MeanRadius - c.GetTerrainHeightFromDirCcf(at / r, true)) / lean);
            }
        return Math.Clamp(least - MarsGeo.Under - 0.01, 1, 70);
    }

    private static void Step(Vehicle v, Part kit, State s, double now)
    {
        double dt = double.IsNaN(s.At) || now < s.At ? 0 : Math.Min(now - s.At, 5);
        s.At = now;
        s.Legs = MarsLegs.Has(v);
        Clock(s, dt, PayloadBay.DoorAt(v) >= 0.995, PayloadBay.DoorsOpen(v), open => PayloadBay.SetDoors(v, open), () =>
        {
            s.Drop = Measure(v, kit);
            Log.Info(FormattableString.Invariant($"'{v.Id}': Mars lift: {s.Drop:0.0} m down to the ground"));
        });
    }

    /// <summary>Its clock alone (bench MARSLIFT=1): doorOpen all the way, doorAsked open or on its way; aim: the way down is measured, with the beams right out and the platform still up.</summary>
    internal static void Clock(State s, double dt, bool doorOpen, bool doorAsked, Action<bool> doors, Action aim)
    {
        if (Math.Abs(s.Goal - s.T) > 1e-6)
        {
            double to = s.Goal;
            if (to > s.T)
            {
                if (s.T < CargoLiftGeo.ArmsOut && to > CargoLiftGeo.ArmsOut && s.T + dt >= CargoLiftGeo.ArmsOut)
                {
                    s.T = CargoLiftGeo.ArmsOut; dt = 0;
                    aim();
                }
                else if (s.T == CargoLiftGeo.ArmsOut) aim();
                // the bay's own doors are slower than the lunar ship's: the beams wait for them
                doors(true);
                if (s.T + dt > CargoLiftGeo.DoorsOpen && !doorOpen) to = Math.Min(to, CargoLiftGeo.DoorsOpen);
                s.T = Math.Max(s.T, Math.Min(to, s.T + dt));
            }
            // and on the way in nothing of it crosses a door that is not right out of the way
            else if (s.T > CargoLiftGeo.DoorsOpen + 0.01 && !doorOpen) doors(true);
            else s.T = Math.Max(to, s.T - dt);
        }
        else s.T = s.Goal;          // to the last digit: it asks itself whether the beams are right out
        if (s.T > 0.01 && s.T < CargoLiftGeo.DoorsOpen - 0.01 && s.Goal <= 0.01 && doorAsked) doors(false);
        if (Math.Abs(s.HGoal - s.H) > 1e-6) s.H = s.HGoal > s.H ? Math.Min(s.HGoal, s.H + dt) : Math.Max(s.HGoal, s.H - dt);
    }

    /// <summary>Has the ship really gone, with its lift out? Engines lit, or off the ground for a while. A hop on its springs is not it: 428, the crate let go, she hopped 0.4 m and the lift went home with four StarAnts
    /// and the crate on it. With somebody on it, it waits longer still.</summary>
    internal static bool Gone(bool stands, bool burning, double up, bool occupied) => !stands && (burning || up > (occupied ? 20 : 3));

    /// <summary>Once a frame, before the floors are read.</summary>
    public static void Update()
    {
        if (Universe.CurrentSystem == null) return;
        double now = KsaBridge.Now;
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed || KitOf(v) is not { } kit) continue;
            State s = Of(v);
            bool stands = s.T <= 0.01 || KsaBridge.Stands(v);
            double wall = Environment.TickCount64 / 1000.0;
            if (stands) s.UpSince = double.NaN; else if (double.IsNaN(s.UpSince)) s.UpSince = wall;
            if (s.Goal > 0.01 && !stands && Gone(stands, Tower.Burning(v), wall - s.UpSince, CargoLift.Occupied(v).Length > 0)) { s.Goal = 0; Log.Info($"'{v.Id}': it has left the ground with the lift out: in with it"); }
            Step(v, kit, s, now);
            Put(kit, s);
        }
    }

    /// <summary>Its beams are through the bay's doors.</summary>
    public static bool Through(Vehicle v) => Has(v) && Of(v).T > CargoLiftGeo.DoorsOpen + 0.01;

    /// <summary>In and shut: nothing of it is outside the hull.</summary>
    public static bool Stowed(Vehicle v) => !Has(v) || Of(v) is { T: <= 0.01, Goal: <= 0.01 };
}
