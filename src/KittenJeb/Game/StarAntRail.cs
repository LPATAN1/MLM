using System;
using System.Linq;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The StarAnts at work in time warp (user 11-06: a build of days must run at ~1 real minute = 1 hour). Their springs and tyres cannot take KSA's warp steps (measured: 0.33 s at x10,
/// a locked team came apart), so above x1 nothing of the base is simulated with forces: every unit and crate, and the ship, is parked on rails (KSA's cheap surface path, the one
/// HlsPark uses for days of warp) and, every step, each unit and crate is PUT on the ground where its own logic says it is now: the same orders, paths and teams as at x1, only
/// without wheels and springs. Absolute places, never a step on from the last one: whatever KSA does in between, nothing sinks or drifts. The same vehicles all along: nothing is
/// removed, made again or jumped.
///
/// 11-06 first try (units destroyed): they were parked one by one while the rest ran in physics, the ship's watchdog gave up, and units waiting with no springs fell. Now:
/// everything at once in one frame, at x1; the warp goes up only once KSA steps the bubble the cheap way; if it ever stops doing so, x1 at once.
/// </summary>
internal static class StarAntRail
{
    /// <summary>The most warp with the base at work: x100 = 1 real minute is 1 h 40 min (user: "1m = 1h").</summary>
    public const double MaxWarp = 100;
    private const double ReadyGiveUpS = 2;

    /// <summary>On rails: units and crates are put where their logic says each step (StarAnt.RailStep, StarAntCarry.CratePhysics).</summary>
    public static volatile bool Engaged;
    /// <summary>Kept for the callers that only need to know nothing may leave the rails.</summary>
    public static bool Wanted => Engaged;

    private static bool _raised;
    private static double _want, _engagedAt, _logAt;

    /// <summary>The most warp the base allows now: x1 with the lift moving or anything on its platform (no collider there: on rails they would stand on nothing real); x100 with
    /// work going on; no limit idle.</summary>
    public static double Cap
    {
        get
        {
            Vehicle? ship = ShipNear();
            if (ship != null && (CargoLift.Moving(ship) || CargoLift.Fetching || CargoLift.AutoText.Length > 0)) return 1;
            if (StarAntCarry.Jobs.Any(j => j.Boarding)) return 1;
            if (AnyOnPlatform()) return 1;
            return Busy() ? MaxWarp : double.PositiveInfinity;
        }
    }

    private static bool AnyOnPlatform()
    {
        if (Universe.CurrentSystem == null) return false;
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && (StarAnt.Is(k) || CargoLift.IsCrate(k)) && CargoLift.OutwardZ(StarAnt.CcfOf(k)) != null) return true;
        return false;
    }

    private static Vehicle? ShipNear()
    {
        if (Universe.CurrentSystem == null) return null;
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && CargoLift.Has(k)) return k;
        return null;
    }

    /// <summary>Any StarAnt or crate in the game's bubble region (the ship's lift is not needed).</summary>
    public static bool AnyAbout()
    {
        if (Universe.CurrentSystem == null) return false;
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && k.HasPhysicsBubble && (StarAnt.Is(k) || CargoLift.IsCrate(k))) return true;
        return false;
    }

    /// <summary>A team at work or a unit with somewhere to go.</summary>
    public static bool Busy()
    {
        if (StarAntCarry.Jobs.Count > 0) return true;
        if (Universe.CurrentSystem == null) return false;
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && StarAnt.Is(k) && StarAnt.IsMoving(k)) return true;
        return false;
    }

    /// <summary>OFF (user 11-06: units jumped into place and flew; not ready). Off: a team at work keeps the warp at x1, as before 11-06; idle units are parked by HlsPark.</summary>
    public const bool Enabled = false;

    /// <summary>Called once a frame (HlsPark.Update), before the parking.</summary>
    public static void Tick()
    {
        if (!Enabled)
        {
            Engaged = false;
            double limit = PhysicsCap(out string capWhy), now = Universe.GetSimulationSpeed();
            if (now > limit + 0.5)
            {
                WarpPilot.Set(limit);
                double w = Environment.TickCount64 / 1000.0;
                if (w >= _logAt) { _logAt = w + 10; Log.Info($"base warp: at most x{limit:0} ({capWhy})"); }
            }
            return;
        }
        if (Universe.CurrentSystem == null) { Engaged = false; _raised = false; return; }
        double speed = Universe.GetSimulationSpeed(), wall = Environment.TickCount64 / 1000.0;
        if (Engaged)
        {
            bool cheap = HlsPark.CheapRecently(0.25);
            if (!_raised)
            {
                // everything parked this frame: up only once KSA steps the bubble the cheap way
                if (speed > 1.5) Universe.SetSimulationSpeed(1, false);
                if (cheap && wall - _engagedAt > 0.1)
                {
                    _raised = true;
                    double to = Math.Min(_want, Cap);
                    Universe.SetSimulationSpeed(to, false);
                    Log.Info($"StarAnt rail: on rails, the bubble steps the cheap way: warp x{to:0}");
                }
                else if (wall - _engagedAt > ReadyGiveUpS) Leave($"KSA still steps the bubble in full physics ({HlsPark.LastFullReason})");
                return;
            }
            if (speed <= 1.5) { Leave("back to x1"); return; }
            double cap = Cap;
            if (speed > cap + 0.5)
            {
                WarpPilot.Set(cap);
                if (cap <= 1) { Leave("the lift or its platform is in use"); return; }
                if (wall >= _logAt) { _logAt = wall + 10; Log.Info($"StarAnt rail: warp at most x{cap:0} now"); }
            }
            // the guard: KSA in full physics at warp with them on rails breaks things (11-06 at x10): x1 the very next frame
            if (!cheap) { Universe.SetSimulationSpeed(1, false); Leave($"KSA stepped the bubble in full physics at warp ({HlsPark.LastFullReason})"); }
            return;
        }
        // any warp with units or crates about goes through the rails, busy or not (11-06: units let go at x100 in physics flew 27 m)
        if (speed <= 1.5 || !AnyAbout()) return;
        double c0 = Cap;
        if (c0 <= 1)
        {
            WarpPilot.Set(1);
            if (wall >= _logAt) { _logAt = wall + 10; Log.Info("StarAnt rail: the lift is moving or something stands on its platform: x1 until it ends"); }
            return;
        }
        // asked for warp with work going on: everything onto the rails in this one frame, at x1
        _want = speed;
        Universe.SetSimulationSpeed(1, false);
        string why = HlsPark.RailParkAll();
        if (why.Length > 0)
        {
            WarpPilot.Set(1);
            if (wall >= _logAt) { _logAt = wall + 10; Log.Warn($"StarAnt rail: cannot park everything ({why}): x1"); }
            return;
        }
        Engaged = true;
        _raised = false;
        _engagedAt = wall;
        Log.Info($"StarAnt rail: x{speed:0} asked with work going on: everything parked at once, waiting for KSA's cheap path");
    }

    private static void Leave(string why)
    {
        Engaged = false;
        _raised = false;
        if (Universe.GetSimulationSpeed() > 1.5) Universe.SetSimulationSpeed(1, false);
        HlsPark.RailRelease();
        Log.Info($"StarAnt rail: back to physics: {why}");
    }

    /// <summary>The most warp with real physics, by what is going on (user 11-06: "mientras se usen los ascensores máximo x10"; idle, as much as wanted). One place for every
    /// limit: a team at work or units boarding x1 (measured 11-06: at x10 KSA steps 0.33 s and a locked team came apart; nothing between x1 and x10 measured yet); the lift moving x10
    /// (lowering crates at x10 worked, 11-05); nothing moving: no limit (HlsPark parks it all).</summary>
    /// Measured 11-06 (cargotest ctsweep): a team carrying a crate on open ground, worst unit off its place / longest physics step: x1 0.17 m / 0.034 s, x2 0.07 / 0.034,
    /// x3 0.10 / 0.051, x4 0.19 / 0.134, x5 0.17 / 0.086. From x4 the steps pass the springs' 0.05 s and the fallbacks take over (at x10 they came apart): x3.
    public const double DrivingWarp = 3;

    public static double PhysicsCap(out string why)
    {
        why = "";
        double cap = double.PositiveInfinity;
        Vehicle? ship = ShipNear();
        if (ship != null && (CargoLift.Moving(ship) || CargoLift.Fetching || CargoLift.AutoText.Length > 0)) { why = "the lift is in use"; cap = 10; }
        bool moving = StarAntCarry.Jobs.Count > 0, onLift = false;
        if (Universe.CurrentSystem != null)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (k is KittenEva || k.IsDisposed || !StarAnt.Is(k)) continue;
                bool busy = StarAnt.IsMoving(k) || StarAntCarry.OfAnt(k) != null;
                if (!busy) continue;
                moving = true;
                // on the platform or its ramps (a floor with no collider): not measured above x1
                if (CargoLift.FloorAt(StarAnt.CcfOf(k), out double _)) onLift = true;
            }
        if (moving)
        {
            double drive = !double.IsNaN(TestTeamCap) ? TestTeamCap : onLift ? 1 : DrivingWarp;
            if (drive < cap) { cap = drive; why = onLift ? "StarAnts on the lift's platform or ramps" : "StarAnts driving or carrying"; }
        }
        return cap;
    }

    /// <summary>Test only (LegTest ctsweep): the team's limit for the warp sweep.</summary>
    public static double TestTeamCap = double.NaN;

    /// <summary>A game loaded: nothing held.</summary>
    public static void Reset() { Engaged = false; _raised = false; }
}
