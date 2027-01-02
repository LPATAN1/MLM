using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using BepuPhysics;
using HarmonyLib;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The Starship HLS V3's crew elevator (tools/hls/elevator.py; user 10-26, the NASA HLS elevator photos): one clip on the
/// nose, KJHLS_ELV_Clip - 0..DeployTime s the two booms run straight out carrying the airlock door on their ends (the
/// NASA render, user 10-28) and the cage hung behind it out of the airlock, then the cage goes down 1 m per clip second. KittenJeb drives its time: speed with gentle starts
/// and stops, the stop on the ground measured under the cage, raise, stow.
/// The kittens: the EVADoor is the cage's, so they go out INSIDE the airlock onto the cage (user: "tiene que salir dentro
/// de la esclusa") and are handed on to its railing (a grab rail on the cage subpart: KSA re-reads it from the cage's
/// pose every step, so they ride it); out and back in only with the cage up at the airlock.
/// </summary>
internal static class HlsElevator
{
    public const string ModuleId = "KJHLS_ELV_Clip";
    public const string CageId = "KJHLS_ELV_Cage1";
    public const double DeployTime = 16.0, LiftMax = 41.0;
    private const double FloorBelowOrigin = 1.08;      // the cage origin is at the railing, 1.0 m over the floor top

    private sealed class Drive
    {
        public double Target = double.NaN, Cmd = double.NaN, From, StartT, StowAt = double.NaN, Vel, LastT = double.NaN;
        public bool StowAfter, GateInWhenOut, LowerOnRopes;
        public double LetGoAt = double.NaN;
        public bool EnginesLogged;
    }
    private static readonly ConditionalWeakTable<Vehicle, Drive> Drives = new();

    // ------------------------------------------------------------------------------------------------ state

    private static KeyframeAnimationModule? Find(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.TemplateId == ModuleId) return a;
        return null;
    }

    public static bool Has(Vehicle v) => Find(v) != null;

    /// <summary>Clip time now (s): 0 stowed, DeployTime the cage hanging at the airlock, beyond: metres down.</summary>
    public static double Time(Vehicle v)
    {
        var a = Find(v);
        if (a == null) return 0;
        float cur = a.TimeGoal;
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            cur = al.GetModuleAndState(a).State.TimeCurrent;
        return cur;
    }

    public static bool Stowed(Vehicle v)
    {
        var a = Find(v);
        return a == null || (a.TimeGoal <= 0 && Time(v) <= 1e-3);
    }

    public static bool Moving(Vehicle v)
    {
        var a = Find(v);
        bool driving = Drives.TryGetValue(v, out var d) && !double.IsNaN(d.Target);
        if (HlsRope.Active(v)) return driving;
        return a != null && (System.Math.Abs(a.TimeGoal - Time(v)) > 1e-3 || driving);
    }

    /// <summary>The cage up at the airlock (stowed inside it, or hanging at its door) and still: kittens out and in.</summary>
    public static bool CageUp(Vehicle v)
    {
        double t = Time(v);
        return !Moving(v) && (t <= 1e-3 || System.Math.Abs(t - DeployTime) < 0.05);
    }

    public static bool AtAirlock(Vehicle v) => !Moving(v) && System.Math.Abs(Pos(v) - DeployTime) < 0.05;

    public static double Down(Vehicle v) => System.Math.Max(Pos(v) - DeployTime, 0);

    /// <summary>Where the cage is, in clip seconds: the clip's time, or on real ropes (the clip held at DeployTime, it
    /// would pose and show the drawn cage beside the rope one - user 10-28) the airlock plus the rope paid out.</summary>
    public static double Pos(Vehicle v) => HlsRope.Active(v) ? DeployTime + HlsRope.Payout(v) : Time(v);

    public static string Status(Vehicle v)
    {
        double t = Pos(v);
        var a = Find(v);
        if (a == null) return "no elevator";
        if (Stowed(v)) return "stowed in the airlock";
        bool mv = Moving(v);
        if (t < DeployTime - 0.05) return mv ? (a.TimeGoal > t ? $"deploying, {t / DeployTime * 100:0} %" : $"stowing, {t / DeployTime * 100:0} %") : $"part deployed ({t / DeployTime * 100:0} %)";
        double h = HeightAboveGround(v);
        string hs = double.IsNaN(h) ? "" : $", {h:0.0} m above the ground";
        if (!mv) return t - DeployTime < 0.05 ? "at the airlock" + hs : (h < 0.15 ? "on the ground" : "stopped" + hs);
        return (Drives.TryGetValue(v, out var d) && d.Target < t ? "going up" : "going down") + hs;
    }

    // ------------------------------------------------------------------------------------------------ the cage in the world

    private static Part? Cage(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
            foreach (Part sp in p.SubParts)
                if (sp.Id == CageId) return sp;
        return null;
    }

    private static double3 AsmbToCci(Vehicle v, double3 pAsmb) =>
        v.Orbit.StateVectors.PositionCci + (pAsmb - v.CenterOfMassAsmb).Transform(v.GetAsmb2Cci());

    /// <summary>The cage origin (at its railing) in CCI, now.</summary>
    public static double3? CageCci(Vehicle v)
    {
        Part? c = Cage(v);
        return c == null ? null : AsmbToCci(v, c.PositionVehicleAsmb);
    }

    /// <summary>The cage floor's underside above the terrain under it (m), now.</summary>
    public static double HeightAboveGround(Vehicle v)
    {
        try
        {
            double3 p;
            if (HlsRope.Pod(v) is Vehicle pod && pod.Parts.Parts.Length > 0)
            {
                // on real ropes the cage is its own vehicle; the drawn one is hidden far off (10-31: "-4960 m above the
                // ground" on the screen, its diagram drawn off the scale)
                Part root = pod.Parts.Parts[0];
                p = AsmbToCci(pod, root.PositionVehicleAsmb - new double3(FloorBelowRail, 0, 0).Transform(root.Asmb2VehicleAsmb));
            }
            else
            {
                Part? c = Cage(v);
                if (c == null) return double.NaN;
                p = AsmbToCci(v, c.PositionVehicleAsmb - new double3(FloorBelowOrigin, 0, 0));   // vehicle X is up the vehicle
            }
            IParentBody body = v.Orbit.Parent;
            var (lat, lon) = KsaBridge.LatLonOf(body, KsaBridge.V(p));
            return p.Length() - body.MeanRadius - KsaBridge.TerrainHeightAccurate(body, lat, lon);
        }
        catch
        {
            return double.NaN;
        }
    }

    // ------------------------------------------------------------------------------------------------ the doors

    public const string GateIn = "KJHLS_ELV_GateIn", GateOut = "KJHLS_ELV_GateOut";

    private static KeyframeAnimationModule? Module(Vehicle v, string id)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if (a.TemplateId == id) return a;
        return null;
    }

    private static float Current(Vehicle v, KeyframeAnimationModule a)
    {
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            return al.GetModuleAndState(a).State.TimeCurrent;
        return a.TimeGoal;
    }

    /// <summary>A gate's module and the vehicle holding its state: the HLS's drawn cage, or on real ropes the rope
    /// cage's own ramps (user 10-28: "las puertas desaparecen" - the drawn cage is hidden then).</summary>
    private static (Vehicle owner, KeyframeAnimationModule? a) Gate(Vehicle v, string id)
    {
        if (HlsRope.Pod(v) is Vehicle pod) return (pod, Module(pod, id.Replace("KJHLS_ELV_", "KJHLS_ELV_POD_")));
        return (v, Module(v, id));
    }

    /// <summary>A door or gate: 1 fully open, 0 shut, between: moving or part open.</summary>
    public static double Opening(Vehicle v, string id)
    {
        var (o, a) = Gate(v, id);
        return a == null || a.Shared.Duration <= 0 ? 0 : Current(o, a) / a.Shared.Duration;
    }

    public static bool IsOpen(Vehicle v, string id) => Gate(v, id).a is { } a && a.TimeGoal >= a.Shared.Duration && Opening(v, id) > 0.999;
    public static bool IsShut(Vehicle v, string id) => Gate(v, id).a is not { } a || (a.TimeGoal <= 0 && Opening(v, id) < 0.001);
    public static bool Commanded(Vehicle v, string id) => Gate(v, id).a is { } a && a.TimeGoal > 0;

    /// <summary>A pair of the cage's little gates (In: the hull side, into the airlock; Out: onto the ground). Never opened
    /// while the cage moves.</summary>
    public static string SetGate(Vehicle v, string id, bool open)
    {
        var a = Gate(v, id).a;
        if (a == null) return "no gate";
        if (open && Drives.TryGetValue(v, out var d) && !double.IsNaN(d.Target)) return "not while the cage moves";
        a.TimeGoal = open ? a.Shared.Duration : 0;
        Log.Info($"'{v.Id}': HLS elevator {(id == GateIn ? "hull-side" : "outer")} gate {(open ? "opening" : "closing")}");
        return "";
    }

    /// <summary>Both gates shut; returns the seconds to wait before the cage may move.</summary>
    private static double ShutGates(Vehicle v)
    {
        double wait = 0;
        foreach (string id in new[] { GateIn, GateOut })
        {
            var (o, a) = Gate(v, id);
            if (a == null || IsShut(v, id)) continue;
            a.TimeGoal = 0;
            wait = System.Math.Max(wait, Current(o, a) + 0.3);
            Log.Info($"'{v.Id}': HLS elevator {(id == GateIn ? "hull-side" : "outer")} gate closing before the cage moves");
        }
        return wait;
    }

    // ------------------------------------------------------------------------------------------------ commands

    public static bool AnyEngineOn(Vehicle v)
    {
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++)
            if (span[i].IsActive) return true;
        return false;
    }

    /// <summary>The outer door out: through the airlock's cycle (HlsAirlock: inner hatch shut, chamber pumped down),
    /// which then calls DeployNow. Returns "" or why not.</summary>
    public static string Deploy(Vehicle v)
    {
        if (Find(v) == null) return "no elevator";
        if (AnyEngineOn(v)) return "engines are lit";
        if (!HlsAirlock.ReadyForOuter(v))
        {
            string m = HlsAirlock.CycleOut(v, deployAfter: true);
            return m.StartsWith("no:", StringComparison.Ordinal) ? m : "";
        }
        return DeployNow(v);
    }

    /// <summary>The booms carry the door out ahead and the cage out to hang behind it. Returns "" or why not.</summary>
    public static string DeployNow(Vehicle v)
    {
        var a = Find(v);
        if (a == null) return "no elevator";
        if (AnyEngineOn(v)) return "engines are lit";
        var d = Drives.GetValue(v, _ => new Drive());
        d.Target = double.NaN;
        d.StowAfter = false;
        d.StowAt = double.NaN;
        a.TimeGoal = (float)DeployTime;
        d.GateInWhenOut = Config.Current.Starship.HlsElevatorAutoGates;
        Log.Info($"'{v.Id}': HLS elevator deploying (the booms with the door and the cage, {DeployTime:0} s)");
        return "";
    }

    /// <summary>Down to the ground under the cage (or to a height above it).</summary>
    public static string Lower(Vehicle v, double stopAbove = 0.02)
    {
        if (Find(v) == null) return "no elevator";
        if (Time(v) < DeployTime - 0.05) return "deploy it first";
        if (!KsaBridge.OnGround(v)) return "only once landed";
        if (Config.Current.Starship.HlsElevatorRopes)
        {
            // real ropes (HlsRope): the cage becomes a vehicle on four rope joints; the winch pays out until it is down
            if (!HlsRope.Active(v))
            {
                if (Cage(v) is null || Nose(v) is null) return "no cage";
                var dr = Drives.GetValue(v, _ => new Drive());
                dr.LetGoAt = KsaBridge.Now + ShutGates(v);                     // its gates shut, then it is let go
                dr.LowerOnRopes = true;                                        // and the winch pays out once it exists
                return "";
            }
            Go(v, DeployTime + LiftMax, false);
            Log.Info($"'{v.Id}': HLS elevator paying the ropes out (stops when the cage is on the ground)");
            return "";
        }
        double h = HeightAboveGround(v);
        if (double.IsNaN(h)) return "no ground under the cage";
        double target = System.Math.Clamp(Time(v) + h - stopAbove, DeployTime, DeployTime + LiftMax);
        Go(v, target, false);
        Log.Info(FormattableString.Invariant($"'{v.Id}': HLS elevator going down {h - stopAbove:0.0} m to the ground"));
        return "";
    }

    /// <summary>To a place under the airlock given in clip seconds, on its cables and never on the ropes: down into the tower's access arm (Crew.BoardOps).</summary>
    public static string LowerTo(Vehicle v, double clip)
    {
        if (Find(v) == null) return "no elevator";
        if (HlsRope.Active(v)) return "it hangs on its ropes";
        if (Time(v) < DeployTime - 0.05) return "deploy it first";
        Go(v, System.Math.Clamp(clip, DeployTime, DeployTime + LiftMax), false);
        Log.Info(FormattableString.Invariant($"'{v.Id}': HLS elevator to {clip - DeployTime:0.00} m under the airlock"));
        return "";
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool, bool)> CageCache = new();

    /// <summary>(the cage stowed in the airlock, its hull ramp down) as of the last frame, for the physics step (HlsDecks).</summary>
    public static (bool In, bool RampOpen) StowedCageCached(Vehicle v) => CageCache.TryGetValue(v.Id, out var c) ? c : (false, false);

    /// <summary>The stowed cage's hull-side ramp down (the cycle in done, the inner hatch opening): a kitten that rode
    /// it in walks out to the hatch - its gates shut for the stow had boxed it in (10-31).</summary>
    public static void OpenHullGateStowed(Vehicle v)
    {
        if (Find(v) == null || !Stowed(v) || Opening(v, GateIn) > 0.95) return;
        SetGate(v, GateIn, true);
    }

    public static string Raise(Vehicle v)
    {
        if (Find(v) == null) return "no elevator";
        if (Pos(v) < DeployTime - 0.05) return "";
        Go(v, DeployTime, false);
        Log.Info($"'{v.Id}': HLS elevator going up to the airlock");
        return "";
    }

    /// <summary>Back up if down, then everything in (gates shut, cage into the airlock, booms and door in).</summary>
    public static string Stow(Vehicle v)
    {
        var a = Find(v);
        if (a == null) return "no elevator";
        var d = Drives.GetValue(v, _ => new Drive());
        d.GateInWhenOut = false;
        if (Pos(v) > DeployTime + 0.05)
        {
            Go(v, DeployTime, true);
            Log.Info($"'{v.Id}': HLS elevator up, then stowing");
        }
        else
        {
            d.Target = double.NaN;
            d.StowAt = KsaBridge.Now + ShutGates(v);
            Log.Info($"'{v.Id}': HLS elevator stowing");
        }
        return "";
    }

    // ------------------------------------------------------------------------------------------------ the control panels
    // Two physical panels (tools/hls/elv_panel.py, user 11-01): on the airlock's wall by the outer door and inside the
    // cage. Their five buttons (HlsInteract) and their status screens (HlsScreens.DrawElevatorPanel).

    private const double PanelNoseX0 = -37.9233;                       // nose part X of the vehicle base

    /// <summary>A point of the cage's frame (x up from its railing, y across, z out) in the nose frame (h over the vehicle
    /// base, y, z), now: on real ropes the cage is the pod vehicle (the drawn one is hidden far off), else the nose's
    /// cage subpart.</summary>
    public static double3? CageToNose(Vehicle v, double3 local)
    {
        Part? np = Nose(v);
        if (np == null) return null;
        double3 cci;
        if (HlsRope.Pod(v) is Vehicle pod && pod.Parts.Parts.Length > 0)
        {
            Part root = pod.Parts.Parts[0];
            cci = AsmbToCci(pod, root.PositionVehicleAsmb + local.Transform(root.Asmb2VehicleAsmb));
        }
        else
        {
            Part? c = Cage(v);
            if (c == null) return null;
            cci = AsmbToCci(v, c.PositionVehicleAsmb + local.Transform(c.Asmb2VehicleAsmb));
        }
        double3 asmb = (cci - v.Orbit.StateVectors.PositionCci).Transform(v.GetAsmb2Cci().Inverse()) + v.CenterOfMassAsmb;
        double3 n = (asmb - np.PositionVehicleAsmb).Transform(np.Asmb2VehicleAsmb.Inverse());
        return new double3(n.X - PanelNoseX0, n.Y, n.Z);
    }

    /// <summary>Whether a panel button does anything now (the same rules as the flight deck's ELEVATOR screen).</summary>
    public static bool PanelEnabled(Vehicle v, string id)
    {
        if (Find(v) == null) return false;
        bool stowed = Stowed(v), moving = Moving(v);
        return id switch
        {
            "deploy" => stowed && !moving,
            "lower" => Time(v) >= DeployTime - 0.05 && !moving,
            "raise" => Down(v) > 0.05 && !moving,
            "stop" => moving,
            "stow" => !stowed,
            _ => false,
        };
    }

    /// <summary>A panel button pressed: "" done, or why not.</summary>
    public static string PanelPress(Vehicle v, string id)
    {
        switch (id)
        {
            case "deploy": return Deploy(v);
            case "lower": return Lower(v);
            case "raise": return Raise(v);
            case "stop": Stop(v); return "";
            case "stow": return Stow(v);
        }
        return "unknown button";
    }

    public static void Stop(Vehicle v)
    {
        var a = Find(v);
        if (a == null) return;
        var d = Drives.GetValue(v, _ => new Drive());
        d.Target = double.NaN;
        d.StowAfter = false;
        d.StowAt = double.NaN;
        if (!HlsRope.Active(v)) a.TimeGoal = (float)Time(v);
        Log.Info(FormattableString.Invariant($"'{v.Id}': HLS elevator stopped at {Down(v):0.0} m down"));
    }

    private static void Go(Vehicle v, double target, bool stowAfter)
    {
        var d = Drives.GetValue(v, _ => new Drive());
        d.From = Pos(v);
        d.Cmd = d.From;
        d.Vel = 0;
        d.LastT = double.NaN;
        d.StartT = KsaBridge.Now + ShutGates(v);          // the gates shut first, then it moves
        d.Target = target;
        d.StowAfter = stowAfter;
        d.GateInWhenOut = false;
    }

    /// <summary>One step of the move to 'to': speed up to vmax at acc, brake at acc to stop on it. Stepped from the
    /// current speed, so a new speed or acceleration set during the move just changes the profile from here on - the
    /// time-based profile jumped the cage metres at once (a rope cage broke loose, user 10-30).</summary>
    private static void Step(Drive d, double to, double dt, double vmax, double acc)
    {
        double rem = to - d.Cmd, s = System.Math.Sign(rem);
        double vWant = s * System.Math.Min(vmax, System.Math.Sqrt(2 * acc * System.Math.Abs(rem)));
        d.Vel += System.Math.Clamp(vWant - d.Vel, -acc * dt, acc * dt);
        double step = d.Vel * dt;
        if (System.Math.Abs(step) >= System.Math.Abs(rem) || (s != 0 && System.Math.Sign(d.Vel) != s && System.Math.Abs(rem) < 1e-3))
        {
            d.Cmd = to;
            d.Vel = 0;
        }
        else d.Cmd += step;
    }

    // ------------------------------------------------------------------------------------------------ every frame

    /// <summary>
    /// No fast time warp with somebody riding the moving cage (user 12-15: stowing at x600 the kitten fell out: the frame the rope cage was taken
    /// in and the booms started back lasted seconds, and the cage left from under its feet). On the ropes x30 carried it well; the last metres
    /// to the airlock, the hand-over and the booms' 16 s run at x1. An empty cage: any warp.
    /// On its clip (no ropes) x1 all the way was a 76 s wait (user 12-16): x10 in the middle of the run - the cage steps 12.5 cm a frame at most
    /// (the dt clamp in Update) and a kitten's feet up to 0.5 m off the floor are put back on it - and x1 for the first and the last 2 m.
    /// </summary>
    private static void HoldWarp(Vehicle v, Drive d)
    {
        double sp = KSA.Universe.SimulationSpeed;
        if (sp <= 1.0001) return;
        bool rope = HlsRope.Active(v);
        if (!Moving(v) && double.IsNaN(d.StowAt) && !d.StowAfter) return;
        // (on the ropes the cage is a vehicle of its own, the drawn one hidden far off)
        if ((HlsRope.Pod(v) is Vehicle pod && pod.Parts.Parts.Length > 0 ? Riders(pod, pod.Parts.Parts[0]) : KittensOnCage(v)) == 0) return;
        // (user 12-16 "porque no puedo hacer warp en el ascensor": seven tries refused in the first 6 m on the way down, then x10 ran well from
        // 9.7 m. Only the last metres on the way UP, into the airlock, need real time)
        double pay = rope ? HlsRope.Payout(v) : 0;
        bool down = !double.IsNaN(d.Target) && !double.IsNaN(d.Cmd) && d.Target > d.Cmd;
        double cap = rope ? pay > 6 ? 30 : down ? pay > 3 ? 10 : pay > 1 ? 4 : 1 : 1
            : !double.IsNaN(d.Target) && KsaBridge.Now >= d.StartT && System.Math.Abs(d.Target - d.Cmd) > 2 && System.Math.Abs(d.Cmd - DeployTime) > 2 ? 10 : 1;
        if (sp <= cap * 1.001) return;
        if (KSA.Universe.IsAutoWarpActive) KSA.Universe.AutoWarpStop(true);
        KSA.Universe.SetNearestSimulationSpeed(cap);
        Log.Info(FormattableString.Invariant($"'{v.Id}': time warp x{sp:0} -> x{cap:0} (a kitten riding the elevator)"));
    }

    public static void Update(Vehicle v)
    {
        try
        {
            var a = Find(v);
            if (a == null) return;
            var d = Drives.GetValue(v, _ => new Drive());
            double now = KsaBridge.Now;
            bool autoGates = Config.Current.Starship.HlsElevatorAutoGates;
            HoldWarp(v, d);
            if (Moving(v)) WakeRiders(v);
            CageCache[v.Id] = (Stowed(v) && !HlsRope.Active(v), Opening(v, GateIn) > 0.95);
            // deploy: the hull-side gate opens once the cage hangs at the airlock
            if (d.GateInWhenOut && !HlsRope.Active(v) && a.TimeGoal >= DeployTime - 0.01 && System.Math.Abs(Time(v) - DeployTime) < 0.01)
            {
                d.GateInWhenOut = false;
                SetGate(v, GateIn, true);
            }
            // stow from the airlock: once the gates are shut the booms bring the cage and the door in
            if (!double.IsNaN(d.StowAt) && now >= d.StowAt)
            {
                d.StowAt = double.NaN;
                a.TimeGoal = 0;
            }
            // real ropes: the winch follows the clip ('down' = rope paid out); the cage on the ground stops it; back at
            // the airlock the cage vehicle goes and the drawn one comes back
            if (d.LowerOnRopes && !double.IsNaN(d.LetGoAt) && now >= d.LetGoAt && !HlsRope.Active(v) && !HlsRope.IsPending(v))
            {
                d.LetGoAt = double.NaN;
                string why = Cage(v) is Part cg && Nose(v) is Part ns ? HlsRope.LetGo(v, cg, ns) : "no cage";
                if (why.Length > 0) { d.LowerOnRopes = false; Log.Warn($"'{v.Id}': HLS elevator: {why}"); }
            }
            if (d.LowerOnRopes && HlsRope.Active(v))
            {
                d.LowerOnRopes = false;
                Go(v, DeployTime + LiftMax, false);
                Log.Info($"'{v.Id}': HLS elevator paying the ropes out (stops when the cage is on the ground)");
            }
            if (d.LowerOnRopes && double.IsNaN(d.LetGoAt) && !HlsRope.IsPending(v) && !HlsRope.Active(v)) d.LowerOnRopes = false;
            if (!HlsRope.Active(v) && HlsRope.AdoptSaved(v, Cage(v), a.TimeGoal >= DeployTime - 0.01))
            {
                d.Target = d.LetGoAt = d.StowAt = double.NaN;
                d.StowAfter = d.LowerOnRopes = d.GateInWhenOut = false;
                a.TimeGoal = (float)DeployTime;
            }
            bool rope = HlsRope.Active(v);
            if (rope)
            {
                if (!HlsRope.Update(v, Cage(v)))
                {
                    // the rope cage lost: the winch stopped, the drawn cage back at the airlock (10-29: the clip went on
                    // lowering the hidden cage, 5 km off, and the next let-go came out with 4998 m of rope)
                    rope = false;
                    d.Target = double.NaN;
                    d.LowerOnRopes = false;
                    d.LetGoAt = double.NaN;
                    a.TimeGoal = (float)DeployTime;
                    a.ApplyAnimationTransforms((float)DeployTime);
                }
                else if (!double.IsNaN(d.Target) && d.Target > Pos(v) && HlsRope.PodGrounded(v))
                {
                    d.Target = double.NaN;
                    HlsRope.SetPayout(v, System.Math.Min(HlsRope.Payout(v) + 0.3, LiftMax));    // 30 cm of slack, as a winch would
                    if (autoGates) SetGate(v, GateOut, true);                                      // its outer ramp down
                    Log.Info(FormattableString.Invariant($"'{v.Id}': HLS elevator cage on the ground ({Down(v):0.0} m of rope out, 0.3 m slack)"));
                }
                if (double.IsNaN(d.Target) && !d.LowerOnRopes && HlsRope.Payout(v) <= 0.01)
                {
                    HlsRope.TakeIn(v);
                    rope = false;
                    a.TimeGoal = (float)DeployTime;
                    a.ApplyAnimationTransforms((float)DeployTime);
                    // up to be stowed (CYCLE IN from the ground): the take-in reset the clip to the airlock over the
                    // stow (10-31: it took a second press)
                    if (d.StowAfter) { d.StowAfter = false; d.GateInWhenOut = false; d.StowAt = now + ShutGates(v); }
                }
            }
            // the lift: a trapezoidal profile on the clip time (1 s = 1 m) worked out from the time since the start
            if (!double.IsNaN(d.Target))
            {
                var cfg = Config.Current.Starship;
                double vmax = System.Math.Clamp(cfg.HlsElevatorSpeed, 0.05, 1.0), acc = System.Math.Clamp(cfg.HlsElevatorAccel, 0.02, 1.0);
                if (now >= d.StartT)
                {
                    double dt = double.IsNaN(d.LastT) ? 0 : System.Math.Clamp(now - d.LastT, 0, 0.25);
                    Step(d, d.Target, dt, vmax, acc);
                    d.LastT = now;
                }
                if (System.Math.Abs(d.Target - d.Cmd) < 1e-4)
                {
                    d.Cmd = d.Target;
                    d.Target = double.NaN;
                    if (rope) HlsRope.SetPayout(v, d.Cmd - DeployTime);
                    else a.TimeGoal = (float)d.Cmd;
                    if (d.StowAfter) { if (!rope) { d.StowAfter = false; d.StowAt = now; } }   // on ropes: once taken in
                    else if (autoGates)
                    {
                        if (System.Math.Abs(d.Cmd - DeployTime) < 0.01)
                        {
                            if (rope) d.GateInWhenOut = true;                                                  // after the take-in
                            else SetGate(v, GateIn, true);                                                     // at the airlock
                        }
                        else if (!rope && HeightAboveGround(v) < 0.3) SetGate(v, GateOut, true);              // on the ground
                    }
                    Log.Info(FormattableString.Invariant($"'{v.Id}': HLS elevator at {Down(v):0.0} m down ({Status(v)})"));
                }
                else if (rope) HlsRope.SetPayout(v, d.Cmd - DeployTime);
                else a.TimeGoal = (float)d.Cmd;
            }
            // no engine with the elevator out: the cage hangs past the hull to the ground
            if (!Stowed(v))
            {
                var span = v.Parts.Own<EngineController>();
                int n = 0;
                for (int i = 0; i < span.Length; i++)
                {
                    if (!span[i].IsActive) continue;
                    span[i].SetIsActive(v, false);
                    n++;
                }
                if (n > 0 && !d.EnginesLogged) Log.Info($"'{v.Id}': HLS engines kept off ({n} controller(s)) until the elevator is stowed");
                d.EnginesLogged = n > 0 || d.EnginesLogged;
            }
            else d.EnginesLogged = false;
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS elevator: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------------------------------------ the kittens

    /// <summary>
    /// The kittens are free (user 10-26: "no tienen que estar fijados en la caja sino poder incluso moverse"): the cage,
    /// its ramps and the airlock floor are solid, they stand and walk on them. KSA's locomotion only stands a kitten on
    /// TERRAIN (on the cage it flailed in the air), so a kitten touching the HLS counts as standing on ground here. Out of
    /// the airlock (EVADoor = the inner hatch on its back wall) it is put once standing in the airlock's corridor, behind
    /// the cage when that is stowed - KSA left it floating by the hatch.
    /// </summary>
    private sealed class Placement
    {
        public string HostId = "";
        public double Y, Z, FloorH = 34.98;
    }
    private static readonly System.Collections.Generic.Dictionary<string, Placement> ToPlace = new();
    private const double CorridorFloorH = 34.98, NoseX0 = -37.9233;   // the airlock floor above the base; nose X of the base
    private const double FloorBelowRail = 1.00;                         // the cage floor top under the cage origin (its railing)

    internal static Part? NosePart(Vehicle v) => Nose(v);

    /// <summary>The HLS whose elevator 'v' can drive: itself, the HLS of its rope cage, or for anything else (a kitten)
    /// the nearest HLS with an elevator within 'range' metres.</summary>
    public static Vehicle? NearbyHls(Vehicle v, double range = 150)
    {
        if (Has(v)) return v;
        if (HlsRope.OwnerOf(v) is Vehicle owner) return owner;
        Vehicle? best = null;
        double bestD = range;
        try
        {
            foreach (Vehicle o in Program.VehiclesInFrame)
            {
                if (o == v || o is KittenEva || o.IsDisposed || o.Orbit.Parent != v.Orbit.Parent || !Has(o)) continue;
                // measured to the NOSE (the cabin), not to the vehicle's centre of mass: on the pad the HLS is one vehicle with the
                // tower and its 383 000 t launch mount, its centre of mass ~113 m below the cabin (12-22: indoors kittens there were
                // "in no HLS" - no decks held them and they fell through the ship to the ground; the same caught on the arms)
                double d = (NoseCci(o) - v.Orbit.StateVectors.PositionCci).Length();
                if (d < bestD) { bestD = d; best = o; }
            }
        }
        catch { }
        return best;
    }
    /// <summary>Where the HLS's nose (its cabin) is, CCI; the vehicle's own position if it has none.</summary>
    internal static double3 NoseCci(Vehicle o)
    {
        double3 c = o.Orbit.StateVectors.PositionCci;
        if (Nose(o) is not Part np) return c;
        return c + (np.PositionVehicleAsmb - o.CenterOfMassAsmb).Transform(o.GetAsmb2Cci());
    }

    internal static Part? CagePart(Vehicle v) => Cage(v);

    private static Part? Nose(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id == "KJHLS_NOSE") return p;
        return null;
    }

    /// <summary>Kittens standing on the cage (inside its floor and walls).</summary>
    public static int KittensOnCage(Vehicle v)
    {
        Part? c = Cage(v);
        return c == null ? 0 : Riders(v, c);
    }

    /// <summary>Whoever is in the cage (or where it just was, up to 4 m over its floor) awake while it moves. KSA puts to sleep what stood still for a
    /// second: the rope cage went down and the kitten stayed up there in the air until it was moved (user 12-16: "me he quedado en el aire").</summary>
    private static void WakeRiders(Vehicle hls)
    {
        Vehicle host = HlsRope.Pod(hls) is Vehicle pod && pod.Parts.Parts.Length > 0 ? pod : hls;
        Part? c = host == hls ? Cage(hls) : host.Parts.Parts[0];
        if (c == null) return;
        doubleQuat toAsmb = host.GetAsmb2Cci().Inverse();
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o is not KittenEva k || k.IsDisposed || k.Orbit.Parent != host.Orbit.Parent) continue;
            double3 pa = (k.Orbit.StateVectors.PositionCci - host.Orbit.StateVectors.PositionCci).Transform(toAsmb) + host.CenterOfMassAsmb;
            double3 q = (pa - c.PositionVehicleAsmb).Transform(c.Asmb2VehicleAsmb.Inverse());
            if (System.Math.Abs(q.Y) > 1.3 || System.Math.Abs(q.Z) > 1.0 || q.X < -1.3 || q.X > 3) continue;
            var ps = k.GetPhysicsStatesMutable();
            ps.Props.MotionlessTime = 0;
            if (ps.Props.Situation.IsOnRails()) ps.Props.SetOnRails(isOnRails: false);
        }
    }

    private static int Riders(Vehicle v, Part c)
    {
        int n = 0;
        doubleQuat toAsmb = v.GetAsmb2Cci().Inverse();
        foreach (Vehicle o in Program.VehiclesInFrame)
        {
            if (o is not KittenEva k || k.Orbit.Parent != v.Orbit.Parent) continue;
            double3 pa = (k.Orbit.StateVectors.PositionCci - v.Orbit.StateVectors.PositionCci).Transform(toAsmb) + v.CenterOfMassAsmb;
            double3 q = (pa - c.PositionVehicleAsmb).Transform(c.Asmb2VehicleAsmb.Inverse());
            if (System.Math.Abs(q.Y) < 1.1 && System.Math.Abs(q.Z) < 0.8 && q.X > -1.1 && q.X < 0.95) n++;
        }
        return n;
    }

    // ------------------------------------------------------------------------------------------------ KSA hooks

    public static void Apply(Harmony harmony)
    {
        try
        {
            var spawn = AccessTools.Method(typeof(EVADoor), nameof(EVADoor.SpawnEva));
            var simulate = AccessTools.Method(typeof(ConstraintSim), "Simulate");
            if (spawn != null) harmony.Patch(spawn, postfix: new HarmonyMethod(typeof(HlsElevator), nameof(SpawnPostfix)));
            if (simulate != null)
                harmony.Patch(simulate, prefix: new HarmonyMethod(typeof(HlsElevator), nameof(SimulatePrefix)),
                              postfix: new HarmonyMethod(typeof(HlsElevator), nameof(SimulatePostfix)));
            Log.Info($"HLS elevator: EVA hook {(spawn != null ? "on" : "MISSING")}, kittens on the HLS {(simulate != null ? "on" : "MISSING")}");
            HlsRope.Apply(harmony);
            HlsInterior.Apply(harmony);
            HlsCrew.Apply(harmony);
            HlsScreens.ApplyMapHook(harmony);
            CargoLift.Apply(harmony);
        }
        catch (Exception ex)
        {
            Log.Error("HLS elevator: hooking failed", ex);
        }
    }

    /// <summary>The kitten that just came out stands in the airlock's corridor (behind the cage if that is stowed).</summary>
    private static void SpawnPostfix(Vehicle vehicle)
    {
        try
        {
            if (vehicle == null || !Has(vehicle) || Program.ControlledVehicle is not KittenEva k || k == vehicle) return;
            int others = 0;
            foreach (var pl in ToPlace.Values) if (pl.HostId == vehicle.Id) others++;
            // the cage stowed fills the airlock: the kitten stands in it (behind it, 0.7 m from the back wall, it was boxed in
            // and kept falling over, 10-26); the cage out: on the airlock floor
            if (HlsCrew.PendingStand is var (sy, sz, sh))
            {
                // Y from a seat (HlsCrew): the kitten stands up beside it on its deck, not out at the airlock
                HlsCrew.PendingStand = null;
                ToPlace[k.Id] = new Placement { HostId = vehicle.Id, Y = sy, Z = sz, FloorH = sh };
                Log.Info($"'{vehicle.Id}': '{k.Id}' unbuckled, standing beside the seat");
                HlsHelmet.TakeOffIndoors(k);                       // inside the cabin: no helmet (the suit stations)
                return;
            }
            bool stowed = Time(vehicle) < DeployTime * 0.5;
            ToPlace[k.Id] = new Placement { HostId = vehicle.Id, Y = (others % 2 == 0 ? -0.35 : 0.35), Z = stowed ? 3.05 : 2.70,
                                            FloorH = stowed ? 35.07 : CorridorFloorH };
            Log.Info($"'{vehicle.Id}': EVA '{k.Id}' inside the airlock ({(stowed ? "on the stowed cage" : "on its floor, the cage is out")})");
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS elevator spawn: {ex.Message}");
        }
    }

    private static System.Numerics.Vector3 F(double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static double3 D(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Once: the new kitten standing upright on the airlock floor, facing the door, moving with the HLS.</summary>
    private static readonly System.Collections.Generic.Dictionary<string, (string host, double3 floorAsmb)> ToUpright = new();

    /// <summary>A kitten's body pose standing upright at a point of its host (asmb), facing 'fwd' (bubble), moving with it.</summary>
    private static void StandAt(BodyReference kb, VehicleUpdateState ks, BodyReference hb, VehicleUpdateState hs, Vehicle host,
                                double3 feetAsmb, System.Numerics.Vector3 fwd)
    {
        double kh = Config.Current.Starship.HlsElevatorKittenHeight;
        System.Numerics.Quaternion q = hb.Pose.Orientation;
        var up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, q));
        var rel = System.Numerics.Vector3.Transform(F(feetAsmb + new double3(kh, 0, 0) - host.CenterOfMassAsmb), q);
        double3 abs = hs.Origin.PositionBub + D(hb.Pose.Position) + D(rel);
        fwd -= up * System.Numerics.Vector3.Dot(fwd, up);
        if (fwd.LengthSquared() < 1e-4) fwd = System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitZ, q);
        fwd = System.Numerics.Vector3.Normalize(fwd);
        var bz = -up;                                            // the kitten's body: +X its front, -Z its up
        var by = System.Numerics.Vector3.Cross(bz, fwd);
        var m = new System.Numerics.Matrix4x4(fwd.X, fwd.Y, fwd.Z, 0, by.X, by.Y, by.Z, 0, bz.X, bz.Y, bz.Z, 0, 0, 0, 0, 1);
        kb.Pose.Position = F(abs - ks.Origin.PositionBub);
        kb.Pose.Orientation = System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(m));
        kb.Velocity.Linear = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, rel);
        kb.Velocity.Angular = hb.Velocity.Angular;
        kb.Awake = true;
    }

    private const double JumpSpeed = 0.6;   // m/s up from the cage floor: over it the kitten is jumping
    private const double KittenR = 0.28;    // a kitten's reach out from its centre to a wall

    /// <summary>A kitten inside the cage stays inside: a shut ramp (the hull and outer sides) or a side wall up to the
    /// railing holds it back. The shut hull-side ramp's collider did not stop it - it slipped out there (10-26).</summary>
    private static void CageWalls(ConstraintSim sim0, System.Collections.Generic.List<(BodyHandle h, VehicleUpdateState s, Vehicle v)> hosts)
    {
        var sim = sim0.Simulation;
        foreach (var kv in sim0.HandleToState)
        {
            if (kv.Value.ReadOnlyVehicle is not KittenEva) continue;
            BodyReference kb = sim.Bodies[kv.Key];
            if (!kb.Exists) continue;
            double3 kAbs = kv.Value.Origin.PositionBub + D(kb.Pose.Position);
            foreach (var (hh, hs, hv) in hosts)
            {
                BodyReference hb = sim.Bodies[hh];
                if (!hb.Exists) continue;
                // the drawn cage, or the rope cage (its own vehicle: floor and side walls are real colliders, only its
                // shut gates are held here - user 10-28)
                Part? cp = Cage(hv);
                Vehicle gv = hv;
                bool pod = false;
                if (cp == null && HlsRope.OwnerOf(hv) is Vehicle owner) { cp = hv.Parts.Parts[0]; gv = owner; pod = true; }
                if (cp is not Part c) continue;
                System.Numerics.Quaternion hq = hb.Pose.Orientation, hqi = System.Numerics.Quaternion.Conjugate(hq);
                double3 rel = D(System.Numerics.Vector3.Transform(F(kAbs - hs.Origin.PositionBub - D(hb.Pose.Position)), hqi));
                double3 pAsmb = rel + hv.CenterOfMassAsmb;
                doubleQuat cr = c.Asmb2VehicleAsmb, cri = cr.Inverse();
                double3 q = (pAsmb - c.PositionVehicleAsmb).Transform(cri);
                double above = q.X + FloorBelowRail;
                if (above < -0.6 || above > 1.6 || System.Math.Abs(q.Y) > 1.3 || System.Math.Abs(q.Z) > CD2 + RampL + 0.1) continue;
                double ymax = CW2 - KittenR, zlo = -(CD2 - KittenR), zhi = CD2 - KittenR;
                bool inShut = Opening(gv, GateIn) < 0.05, outShut = Opening(gv, GateOut) < 0.05;
                double3 nq = q;
                // the drawn cage on its way carries the kitten: its floor has a speed (user 12-16: "daba saltitos mientras bajaba" - put back on the
                // floor with the ship's speed, not the cage's, the floor left at 0.5 m/s and it fell after it, 8 cm in the air, again and again,
                // and a kitten in the air does not walk). Cage x = up, the drive's speed = down.
                double cageUp = !pod && Drives.TryGetValue(hv, out var dr) && !double.IsNaN(dr.Target) ? -dr.Vel : 0;
                var cageV = System.Numerics.Vector3.Transform(F(new double3(cageUp, 0, 0).Transform(cr)), hq);
                bool carried = cageUp != 0;
                if (System.Math.Abs(q.Z) <= CD2 + 0.2 && above > -0.6)
                {
                    // in the cage: its floor, the side walls up to the railing, the shut ramps (no colliders on the cage:
                    // set down on the ground they lifted the whole HLS, 10-26)
                    double feet = q.X - Config.Current.Starship.HlsElevatorKittenHeight;
                    // (12-14: the seam CD2..CD2+0.2 between the cage floor and an open ramp held nothing: a kitten pushing the
                    // science cart stopped right there, the cart against the far side, sank and fell - "me volví a caer por el
                    // ascensor con el carro". An open ramp's side carries it at the floor's height there too)
                    bool seamOpen = q.Z < 0 ? !inShut && Opening(gv, GateIn) > 0.95 : !outShut && Opening(gv, GateOut) > 0.95;
                    bool onFloor = System.Math.Abs(q.Z) <= CD2 && System.Math.Abs(q.Y) <= CW2 || seamOpen && System.Math.Abs(q.Y) <= RampW2;
                    if (!pod && onFloor && feet < -FloorBelowRail && feet > -FloorBelowRail - 0.6)
                        nq.X = -FloorBelowRail + Config.Current.Starship.HlsElevatorKittenHeight;
                    else if (carried && onFloor && feet >= -FloorBelowRail && feet < -FloorBelowRail + 0.15)
                    {
                        // standing, not jumping: it stays on the floor that goes down under it
                        double up = D(System.Numerics.Vector3.Transform(kb.Velocity.Linear - hb.Velocity.Linear - cageV, hqi)).Transform(cri).X;
                        if (up < JumpSpeed) nq.X = -FloorBelowRail + Config.Current.Starship.HlsElevatorKittenHeight;
                    }
                    if (!pod && above < 1.0) nq.Y = System.Math.Clamp(q.Y, -ymax, ymax);
                    if (inShut && q.Z < zlo) nq.Z = zlo;
                    if (outShut && q.Z > zhi) nq.Z = zhi;
                }
                else
                {
                    // on an open ramp: it carries the kitten (its collider, in a subpart nested in the cage, stayed shut
                    // where KSA put it - an invisible wall between the ship and the cage, 10-26)
                    bool inner = q.Z < 0;
                    if (pod || System.Math.Abs(q.Y) > RampW2 || (inner ? Opening(gv, GateIn) : Opening(gv, GateOut)) < 0.95) break;
                    double run = System.Math.Abs(q.Z) - CD2, drop = System.Math.Tan((inner ? RampInDown : RampOutDown) * System.Math.PI / 180);
                    double surface = -FloorBelowRail - run * drop;          // the ramp's top under the kitten (cage x)
                    double feet = q.X - Config.Current.Starship.HlsElevatorKittenHeight;
                    if (feet < surface && feet > surface - 0.5) nq.X = surface + Config.Current.Starship.HlsElevatorKittenHeight;
                }
                if (nq.X == q.X && nq.Y == q.Y && nq.Z == q.Z) break;
                // back inside, and no speed out through that side (relative to the cage)
                double3 nAsmb = c.PositionVehicleAsmb + nq.Transform(cr);
                var nRel = System.Numerics.Vector3.Transform(F(nAsmb - hv.CenterOfMassAsmb), hq);
                kb.Pose.Position = F(hs.Origin.PositionBub + D(hb.Pose.Position) + D(nRel) - kv.Value.Origin.PositionBub);
                var hostV = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, nRel) + cageV;
                double3 vq = D(System.Numerics.Vector3.Transform(kb.Velocity.Linear - hostV, hqi)).Transform(cri);
                if (nq.Y != q.Y) vq.Y = 0;
                if (nq.Z != q.Z) vq.Z = 0;
                if (nq.X != q.X && vq.X < (carried ? JumpSpeed : 0)) vq.X = 0;                    // held up on a ramp: no speed down into it
                kb.Velocity.Linear = hostV + System.Numerics.Vector3.Transform(F(vq.Transform(cr)), hq);
                kb.Awake = true;
                break;
            }
        }
    }
    private const double CW2 = 1.10, CD2 = 0.75;   // the cage's half width and half depth
    // the ramps (tools/hls/elevator.py): length, half width, open slope below level (In 94.04 deg, Out 95 deg)
    private const double RampL = 0.95, RampW2 = 1.04, RampInDown = 4.04, RampOutDown = 5.0;

    private static void SimulatePrefix(ConstraintSim __instance)
    {
        try
        {
            System.Collections.Generic.List<(BodyHandle h, VehicleUpdateState s, Vehicle v)>? hosts = null;
            foreach (var kv in __instance.HandleToState)
                if (kv.Value.ReadOnlyVehicle is Vehicle v && v is not KittenEva && (Has(v) || HlsRope.OwnerOf(v) != null)) (hosts ??= new()).Add((kv.Key, kv.Value, v));
            if (hosts != null) CageWalls(__instance, hosts);
            if (hosts != null) HlsDecks.Constrain(__instance, hosts, Nose);        // the interior's decks (tools/hls/iva_decks.py)
            HlsRope.BeforeStep(__instance);
        }
        catch
        {
            // never break KSA's physics
        }
        if (ToPlace.Count == 0 && ToUpright.Count == 0) return;
        try
        {
            var sim = __instance.Simulation;
            if (sim == null) return;
            var byId = new System.Collections.Generic.Dictionary<string, (BodyHandle h, VehicleUpdateState s)>();
            foreach (var kv in __instance.HandleToState)
                if (kv.Value.ReadOnlyVehicle is Vehicle veh) byId[veh.Id] = (kv.Key, kv.Value);
            var done = new System.Collections.Generic.List<string>();
            foreach (var kv in ToPlace)
            {
                if (!byId.TryGetValue(kv.Key, out var k) || !byId.TryGetValue(kv.Value.HostId, out var h)) continue;
                BodyReference kb = sim.Bodies[k.h], hb = sim.Bodies[h.h];
                if (!kb.Exists || !hb.Exists || h.s.ReadOnlyVehicle is not Vehicle host || Nose(host) is not Part nose) continue;
                double kh = Config.Current.Starship.HlsElevatorKittenHeight;
                double3 local = new double3(kv.Value.FloorH + kh + NoseX0, kv.Value.Y, kv.Value.Z);
                double3 spotAsmb = nose.PositionVehicleAsmb + local.Transform(nose.Asmb2VehicleAsmb);
                System.Numerics.Quaternion q = hb.Pose.Orientation;
                var rel = System.Numerics.Vector3.Transform(F(spotAsmb - host.CenterOfMassAsmb), q);
                double3 abs = h.s.Origin.PositionBub + D(hb.Pose.Position) + D(rel);
                var up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(F(new double3(1, 0, 0).Transform(nose.Asmb2VehicleAsmb)), q));
                var fwd = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(F(new double3(0, 0, 1).Transform(nose.Asmb2VehicleAsmb)), q));
                var bz = -up;                                    // the kitten's body: +X its front, -Z its up
                var by = System.Numerics.Vector3.Cross(bz, fwd);
                var m = new System.Numerics.Matrix4x4(fwd.X, fwd.Y, fwd.Z, 0, by.X, by.Y, by.Z, 0, bz.X, bz.Y, bz.Z, 0, 0, 0, 0, 1);
                kb.Pose.Position = F(abs - k.s.Origin.PositionBub);
                kb.Pose.Orientation = System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(m));
                kb.Velocity.Linear = hb.Velocity.Linear + System.Numerics.Vector3.Cross(hb.Velocity.Angular, rel);
                kb.Velocity.Angular = hb.Velocity.Angular;
                kb.Awake = true;
                done.Add(kv.Key);
            }
            foreach (string id in done) ToPlace.Remove(id);
            foreach (var kv in ToUpright)
            {
                if (!byId.TryGetValue(kv.Key, out var k) || !byId.TryGetValue(kv.Value.host, out var h)) continue;
                BodyReference kb = sim.Bodies[k.h], hb = sim.Bodies[h.h];
                if (!kb.Exists || !hb.Exists || h.s.ReadOnlyVehicle is not Vehicle host) continue;
                StandAt(kb, k.s, hb, h.s, host, kv.Value.floorAsmb, System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, kb.Pose.Orientation));
            }
            ToUpright.Clear();
        }
        catch
        {
            // never break KSA's physics
        }
    }

    private static readonly System.Collections.Generic.Dictionary<string, double> DiagAt = new();

    /// <summary>Which of the HLS's walkable surfaces a kitten stands on (feet within reach of it), from its position in
    /// the HLS's frame: the airlock floor, the cage floor, an open ramp. "" = none. The contacts KSA's physics keeps did
    /// not show the kittens on the cage (10-26: they lay there, "como si estuviesen tontos").</summary>
    /// <summary>A kitten body's position in the host's vehicle assembly frame.</summary>
    private static double3 KittenAsmb(Simulation sim, BodyHandle kh, VehicleUpdateState ks, Vehicle host, ConstraintSim cs)
    {
        double3 kAbs = ks.Origin.PositionBub + D(sim.Bodies[kh].Pose.Position);
        foreach (var kv in cs.HandleToState)
        {
            if (kv.Value.ReadOnlyVehicle != host) continue;
            BodyReference hb = sim.Bodies[kv.Key];
            var rel = System.Numerics.Vector3.Transform(F(kAbs - kv.Value.Origin.PositionBub - D(hb.Pose.Position)),
                                                        System.Numerics.Quaternion.Conjugate(hb.Pose.Orientation));
            return D(rel) + host.CenterOfMassAsmb;
        }
        return default;
    }

    private static string Surface(Vehicle host, double3 pAsmb, out double3 floorAsmb)
    {
        floorAsmb = default;
        double kh = Config.Current.Starship.HlsElevatorKittenHeight, reach = kh + 0.30;
        if (HlsRope.OwnerOf(host) is Vehicle owner)
        {
            // the rope cage (its assembly frame is the cage's: origin at the railing, floor top 1 m under it)
            Part root = host.Parts.Parts[0];
            double3 q = (pAsmb - root.PositionVehicleAsmb).Transform(root.Asmb2VehicleAsmb.Inverse());
            double above = q.X + FloorBelowRail;
            double zLo = -0.76 - (Opening(owner, GateIn) > 0.95 ? 0.95 : 0), zHi = 0.76 + (Opening(owner, GateOut) > 0.95 ? 0.95 : 0);
            if (System.Math.Abs(q.Y) < 1.15 && q.Z > zLo && q.Z < zHi && above > -0.10 && above < reach)
            {
                floorAsmb = root.PositionVehicleAsmb + new double3(-FloorBelowRail, q.Y, q.Z).Transform(root.Asmb2VehicleAsmb);
                return q.Z < -0.76 ? "hull ramp" : q.Z > 0.76 ? "outer ramp" : "cage floor";
            }
            return "";
        }
        // the cage first: stowed it stands on the airlock floor, 9 cm over it
        if (Cage(host) is Part c)
        {
            double3 q = (pAsmb - c.PositionVehicleAsmb).Transform(c.Asmb2VehicleAsmb.Inverse());
            double above = q.X + FloorBelowRail;
            double zLo = -0.76 - (Opening(host, GateIn) > 0.95 ? 0.95 : 0), zHi = 0.76 + (Opening(host, GateOut) > 0.95 ? 0.95 : 0);
            if (System.Math.Abs(q.Y) < 1.15 && q.Z > zLo && q.Z < zHi && above > -0.10 && above < reach)
            {
                floorAsmb = c.PositionVehicleAsmb + new double3(-FloorBelowRail, q.Y, q.Z).Transform(c.Asmb2VehicleAsmb);
                return q.Z < -0.76 ? "hull ramp" : q.Z > 0.76 ? "outer ramp" : "cage floor";
            }
        }
        if (Nose(host) is Part nose)
        {
            double3 l = (pAsmb - nose.PositionVehicleAsmb).Transform(nose.Asmb2VehicleAsmb.Inverse());
            double above = l.X - NoseX0 - CorridorFloorH;
            if (System.Math.Abs(l.Y) < HlsAirlockGeo.AirY - 0.02 && l.Z > HlsAirlockGeo.AirZ + 0.02 && l.Z < 4.50 && above > -0.10 && above < reach)
            {
                floorAsmb = nose.PositionVehicleAsmb + new double3(NoseX0 + CorridorFloorH, l.Y, l.Z).Transform(nose.Asmb2VehicleAsmb);
                return "airlock floor";
            }
            string deck = HlsDecks.Surface(nose, pAsmb, out floorAsmb);
            if (deck.Length > 0) return deck;
        }
        return "";
    }

    /// <summary>A kitten standing on the HLS (airlock floor, cage, ramps) stands on ground as far as KSA's locomotion
    /// knows: standing pose, walking.</summary>
    private static void SimulatePostfix(ConstraintSim __instance)
    {
        try
        {
            var sim = __instance.Simulation;
            if (sim == null) return;
            var hosts = new System.Collections.Generic.List<(BodyHandle h, VehicleUpdateState s, Vehicle v)>();
            foreach (var kv in __instance.HandleToState)
                if (kv.Value.ReadOnlyVehicle is Vehicle v && v is not KittenEva && (Has(v) || HlsRope.OwnerOf(v) != null))
                    hosts.Add((kv.Key, kv.Value, v));
            if (hosts.Count == 0) return;
            double now = KsaBridge.Now;
            foreach (var kv in __instance.HandleToState)
            {
                if (kv.Value.ReadOnlyVehicle is not KittenEva k) continue;
                BodyReference kb = sim.Bodies[kv.Key];
                if (!kb.Exists) continue;
                double3 kAbs = kv.Value.Origin.PositionBub + D(kb.Pose.Position);
                string on = "";
                Vehicle? host = null;
                System.Numerics.Vector3 up = default;
                foreach (var (hh, hs, hv) in hosts)
                {
                    BodyReference hb = sim.Bodies[hh];
                    if (!hb.Exists) continue;
                    var rel = System.Numerics.Vector3.Transform(F(kAbs - hs.Origin.PositionBub - D(hb.Pose.Position)),
                                                                System.Numerics.Quaternion.Conjugate(hb.Pose.Orientation));
                    on = Surface(hv, D(rel) + hv.CenterOfMassAsmb, out double3 floor);
                    if (on.Length == 0) continue;
                    host = hv;
                    // lying on the HLS's floor KSA never got it upright again (stuck in Rightening, no control, 10-26):
                    // stood up here, on its feet, facing where it faced
                    var mode = k.LocomotionState.Mode;
                    if (mode is LocomotionMode.Tumbling or LocomotionMode.Rightening && !ToUpright.ContainsKey(k.Id) && !HlsDecks.Weightless(hv))
                        ToUpright[k.Id] = (hv.Id, floor);
                    up = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX, hb.Pose.Orientation));
                    break;
                }
                bool real = __instance.BodyHasFreshTerrainContact.Contains(kv.Key.Value);
                // weightless (orbit, coasting): no ground - the kitten floats and its suit's RCS flies it
                if (on.Length > 0 && HlsDecks.Weightless(host)) on = "";
                if (on.Length == 0 && !real && !kb.Awake) kb.Awake = true;       // on nothing: it falls, it does not sleep in the air
                if (on.Length > 0 && !real)
                {
                    __instance.BodyHasFreshTerrainContact.Add(kv.Key.Value, __instance.BufferPool);
                    kv.Value.TerrainContactNormalSumPhys = new float3(up.X, up.Y, up.Z);
                    kv.Value.TerrainContactNormalCount = 1;
                    // KSA's walking and upright servos take their impulse budget from the terrain contact's impulse:
                    // on the HLS it was 0 - no grip, the kitten slid about and kept falling over (10-26). Its weight
                    // over the step, as standing on ground gives
                    ref readonly VehicleProperties props = ref kv.Value.GetReadOnlyProps();
                    float support = props.TotalMass * (float)kv.Value.Disturbances[0].GravitationMagnitude * (float)__instance.SimStep.DeltaTime;
                    __instance.BodyTerrainAccumulatedImpulse[kv.Key] = support;
                }
                double wallD = Environment.TickCount64 / 1000.0;       // real seconds, as above (12-25)
                if (!DiagAt.TryGetValue(k.Id, out double last) || wallD - last > (k is KittenEva && Optimus.Is(k) ? 30 : 3))
                {
                    DiagAt[k.Id] = wallD;
                    // its body's height over what it stands on: on the ground KSA's own (the true standing height, to
                    // set HlsElevatorKittenHeight from - the kittens floated over the cage floor, user 10-28)
                    string hgt = "";
                    try
                    {
                        if (host != null)
                        {
                            Surface(host, KittenAsmb(sim, kv.Key, kv.Value, host, __instance), out double3 fl);
                            hgt = FormattableString.Invariant($", body {(KittenAsmb(sim, kv.Key, kv.Value, host, __instance) - fl).X:0.000} m over it");
                            if (HlsDecks.NoseLocal(host, k) is var (nh, ny, nz))
                                hgt += FormattableString.Invariant($", nose h {nh:0.00} y {ny:0.00} z {nz:0.00}, hatch {HlsAirlock.HatchOpeningCached(host):0.00}");
                        }
                        else if (real)
                        {
                            IParentBody pb = k.Orbit.Parent;
                            double3 pc = k.Orbit.StateVectors.PositionCci;
                            var (lat, lon) = KsaBridge.LatLonOf(pb, KsaBridge.V(pc));
                            hgt = FormattableString.Invariant($", body {pc.Length() - pb.MeanRadius - KsaBridge.TerrainHeightAccurate(pb, lat, lon):0.000} m over the terrain");
                        }
                    }
                    catch { }
                    Log.Info($"HLS elevator: kitten '{k.Id}' {k.LocomotionState.Mode}, {(on.Length > 0 ? $"standing on the {on} of '{host!.Id}'" : real ? "on the ground" : "not on the HLS")}{hgt}");
                }
            }
        }
        catch (Exception ex)
        {
            if (!_postfixLogged) { _postfixLogged = true; Log.Warn($"HLS elevator: kitten ground check failed: {ex.Message}"); }
        }
    }
    private static bool _postfixLogged;
}
