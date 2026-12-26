using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A kitten out on the ground does not hold the time warp back (user 12-25: "cuando hay un kitten en el suelo es dificil hacer warp"). Standing on a
/// building's floor, Solids holds it there every physics step, so KSA never sees it at rest and never puts it on rails; the ships' parking counted it as
/// parked all the same, and the whole base ran in full physics for one kitten doing nothing: x14400 asked, x95 real. Now, over x10 (as the robots), a kitten
/// that stands still with no key pressed is put on rails by KSA's own step - exactly as a frozen Optimus is - and let go when the warp comes down.
/// Also the robot whose controls the player has: the others were frozen and it was not.
/// </summary>
internal static partial class HlsPark
{
    public const double RestOver = 10, RestSpeed = 0.15;
    private static readonly HashSet<Vehicle> NoOne = new();
    private static volatile HashSet<Vehicle> _resting = NoOne;          // read by the physics threads: replaced whole

    /// <summary>A kitten standing still under warp: KSA parks it at its next step and nothing takes it off the rails.</summary>
    public static bool Rests(Vehicle v) { var r = _resting; return r.Count > 0 && r.Contains(v); }

    private static void LookWhoRests(double speed)
    {
        var next = new HashSet<Vehicle>();
        if (speed > RestOver)
            foreach (KittenEva k in Universe.CurrentSystem!.All.OfType<KittenEva>())
                if (!k.IsDisposed && (!Optimus.Is(k) || Program.ControlledVehicle == k) && CanRest(k)) next.Add(k);
        _resting = next;
    }

    // 12-25 13:57 (user: "otra vez el warp jodido"): from x1 to x3600 in two seconds the long steps lifted the kitten off the floor before it was on rails.
    // KSA called it Airborne and Maneuvering from then on, so it never rested, and the base ran at x110 for good. Two robots were lifted in the same moment, and
    // parked "on their feet" by their own rule (Optimus.UpdateFrozen); a kitten had none
    private const double LostReach = 1.0, LostS = 0.5;
    private sealed class Stood { public double3 Place; public object? Body; public double LostAt = double.NaN; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Stood> StoodAt = new();
    private static double _standCheck;

    /// <summary>Where each kitten last stood on its feet, at any warp.</summary>
    private static void NoteStanding(double wall)
    {
        if (wall - _standCheck < 0.25) return;
        _standCheck = wall;
        foreach (KittenEva k in Universe.CurrentSystem!.All.OfType<KittenEva>())
        {
            if (k.IsDisposed || Optimus.Is(k) && Program.ControlledVehicle != k) continue;
            if (k.LocomotionState.Mode != LocomotionMode.Grounded || !k.Situation.HasAnyContact()) continue;
            Stood s = StoodAt.GetOrCreateValue(k);
            s.Place = PlaceOf(k); s.Body = BodyOf(k); s.LostAt = double.NaN;
        }
    }

    private static object? BodyOf(Vehicle v) => v.Orbit.Parent;
    private static double3 PlaceOf(Vehicle v) => v.Orbit.StateVectors.PositionCci.Transform(v.Orbit.Parent.GetCci2Ccf());

    /// <summary>Off the ground for half a second of a warp over x10 (over 5 s of its own time: no jump lasts so long within a metre), where it stood: the warp did it.</summary>
    private static bool LostItsFeet(KittenEva k)
    {
        LocomotionMode mode = k.LocomotionState.Mode;
        if (mode == LocomotionMode.Ladder || mode == LocomotionMode.Swimming || mode == LocomotionMode.Grounded && k.Situation.HasAnyContact()) return false;
        if (!StoodAt.TryGetValue(k, out Stood? s)) return false;
        if (BodyOf(k) != s.Body || (PlaceOf(k) - s.Place).Length() > LostReach) { s.LostAt = double.NaN; return false; }
        double wall = Environment.TickCount64 / 1000.0;
        if (double.IsNaN(s.LostAt)) s.LostAt = wall;
        if (wall - s.LostAt < LostS) return false;
        if (!Rests(k)) KittenJeb.Util.Log.Info($"'{k.Id}': lifted off its feet by the warp ({mode}, {k.Situation}) - parked where it stood");
        return true;
    }

    /// <summary>Standing on something that stands still itself, with nothing to do.</summary>
    private static bool CanRest(KittenEva k)
    {
        if (k.GetTranslateInput()) return false;
        if (Optimus.Of(k) is Optimus.Bot b && (b.Goal != null || b.Fall != Optimus.FallState.None)) return false;
        if (k.LocomotionState.Mode == LocomotionMode.Ladder) return false;
        if (!(k.Situation.IsOnRails() && k.Situation.HasAnyContact()) && !LostItsFeet(k))
        {
            if (!k.Situation.HasAnyContact() || k.LocomotionState.Mode != LocomotionMode.Grounded) return false;
        }
        else if (!k.Situation.IsOnRails()) return HostStill(k);          // lifted: its speed is the bounce's
        if (SpeedOverGround(k) > RestSpeed) return false;
        return HostStill(k);
    }

    private static bool HostStill(KittenEva k)
    {
        // in a ship, its airlock, its elevator: only while the ship itself is at rest on the ground
        if (HlsElevator.NearbyHls(k, 60) is not Vehicle host) return true;
        if (!KsaBridge.OnGround(host) || KsaBridge.EngineThrusting(host) || HlsElevator.Moving(host) || HlsRope.IsPending(host)) return false;
        return HlsRope.Pod(host) is not Vehicle pod || Still(pod);
    }

    private static double SpeedOverGround(Vehicle v)
    {
        var sv = v.Orbit.StateVectors;
        return (sv.VelocityCci - Brutal.Numerics.double3.Cross(v.Orbit.Parent.GetAngularVelocityCci(), sv.PositionCci)).Length();
    }

    private static void RestUnit(KittenEva k)
    {
        bool rests = Rests(k);
        if (Marks.TryGetValue(k, out var m) && m.Unit) { if (!rests) ReleaseUnit(k); return; }
        if (!rests || !k.Situation.IsOnRails()) return;                 // KSA puts it on rails at its next step
        m = Marks.GetOrCreateValue(k);
        m.On = m.Unit = true;
        _units++;
    }
}
