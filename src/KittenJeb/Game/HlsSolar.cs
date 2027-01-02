using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The solar arrays of the Starship HLS V3 and of the depot (tools/hls/solar.py: accordion blankets out of the nose hatches).
/// One clip: 0-120 s out and unfolded, VERTICAL (down along the hull); 120-150 s swung on the root to HORIZONTAL (straight out
/// from the hull). It stops at either, so the two swap without folding (user 11-04).
/// Deploying is only ever a command, from the flight computer or the screens (user 11-04): never by itself. It is refused in
/// flight unless in a stable orbit: pressed during the 10-26 lunar descent, the engine lock cut the Raptors 8 s before touchdown.
/// While they are not fully stowed every engine is kept off and they are brought in (user 10-26).
/// </summary>
internal static class HlsSolar
{
    public const string ModuleSuffix = "_SOL_Deploy";
    private const float VerticalT = 120f;

    /// <summary>How long before an ignition an automatic trip starts bringing them in: the whole clip and a margin.</summary>
    public const double StowLeadS = 210;

    private static readonly ConditionalWeakTable<Vehicle, StrongBox<bool>> Logged = new();
    private static readonly List<KeyframeAnimationModule> Found = new();

    /// <summary>The arrays' clips: more than one on a docked HLS + depot.</summary>
    private static List<KeyframeAnimationModule> Find(Vehicle v)
    {
        Found.Clear();
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if ((a.TemplateId ?? "").EndsWith(ModuleSuffix, StringComparison.Ordinal)) Found.Add(a);
        return Found;
    }

    private static float Current(Vehicle v, KeyframeAnimationModule a)
    {
        if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
            return al.GetModuleAndState(a).State.TimeCurrent;
        return a.TimeGoal;
    }

    public static bool Has(Vehicle v) => Find(v).Count > 0;

    /// <summary>Commanded out (deploying, deployed or swinging).</summary>
    public static bool GoalOut(Vehicle v)
    {
        foreach (var a in Find(v)) if (a.TimeGoal > 0) return true;
        return false;
    }

    /// <summary>Commanded to the horizontal position.</summary>
    public static bool Horizontal(Vehicle v)
    {
        foreach (var a in Find(v)) if (a.TimeGoal > VerticalT) return true;
        return false;
    }

    /// <summary>Unfolded fraction now (0 stowed .. 1 unfolded, in either position), and whether anything is moving.</summary>
    public static (double fraction, bool moving) State(Vehicle v)
    {
        double f = 0;
        bool moving = false;
        foreach (var a in Find(v))
        {
            float cur = Current(v, a);
            f = System.Math.Max(f, System.Math.Min(cur / VerticalT, 1f));
            moving |= System.Math.Abs(a.TimeGoal - cur) > 1e-3f;
        }
        return (f, moving);
    }

    public static string Text(Vehicle v)
    {
        var (f, moving) = State(v);
        if (moving)
        {
            if (!GoalOut(v)) return $"retracting, {f * 100:0} %";
            return f >= 0.999 ? (Horizontal(v) ? "swinging to horizontal" : "swinging to vertical") : $"deploying, {f * 100:0} %";
        }
        return f <= 1e-4 ? "stowed" : Horizontal(v) ? "horizontal" : "vertical";
    }

    /// <summary>Stowed: no arrays, or at rest fully in.</summary>
    public static bool Stowed(Vehicle v)
    {
        foreach (var a in Find(v))
            if (a.TimeGoal > 0 || Current(v, a) > 1e-3f) return false;
        return true;
    }

    /// <summary>LAND is only waiting in orbit for its ignition, with this much time left (its two Raptors stand armed, not burning).</summary>
    private static bool LandWaiting(Vehicle v, double margin) =>
        Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind == DriverKind.Landing && ap.Landing.HlsBrakeState == 1
        && double.IsFinite(ap.Landing.HlsBrakeIn) && ap.Landing.HlsBrakeIn > margin;

    /// <summary>In before the deorbit's poll opens (5.5 min before the ignition): the whole clip and a margin.</summary>
    private const double StowBeforeBrakeS = 330 + 170;

    /// <summary>A burn node further off than this leaves time to bring them in.</summary>
    private const double NodeFarS = 600;

    private static bool NodeFar(Vehicle v)
    {
        var b = v.FlightComputer.Burn;
        return b == null || b.ImpulsiveInstant.Seconds() - KsaBridge.Now > NodeFarS;
    }

    /// <summary>A landing-ring thruster is lit.</summary>
    private static bool RingOn(Vehicle v)
    {
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++) if (span[i].IsActive && HlsRing.IsRing(span[i])) return true;
        return false;
    }

    /// <summary>Why they may not move out now, or "".</summary>
    private static string Refused(Vehicle v)
    {
        // 12-13 (user): out while the Raptors burn, SL or vacuum, is fine; only the landing ring's thrusters need them in
        bool waiting = LandWaiting(v, StowBeforeBrakeS);
        if (!waiting && RingOn(v)) return "the landing thrusters are lit";
        if (DockHardwareOut(v)) return "the refuelling hardware is out";
        if (KsaBridge.OnGround(v)) return "";
        if (!waiting && Autopilots.TryGet(v, out var ap) && ap != null && (ap.DriverKind is DriverKind.Ascent or DriverKind.Landing) && v.Orbit.Parent is Celestial pc && pc.Id != "Earth")
            return "a landing or a liftoff is coming";
        // a stable orbit: the low point clear of the atmosphere (airless: of the mountains, 12 km on the Moon)
        double top = KsaBridge.Planet(v.Orbit.Parent).AtmosphereHeight;
        if (v.Orbit.Periapsis - v.Orbit.Parent.MeanRadius < System.Math.Max(top, 12_000) || v.Orbit.Eccentricity >= 1)
            return "only landed or in a stable orbit";
        return "";
    }

    /// <summary>Out to the position asked for, or across from the other one. Returns "" or why not (nothing changes then).</summary>
    public static string Deploy(Vehicle v, bool horizontal, string why)
    {
        var mods = Find(v);
        if (mods.Count == 0) return "no solar arrays";
        string no = Refused(v);
        if (no.Length > 0) return no;
        foreach (var a in mods) a.TimeGoal = horizontal ? a.Shared.Duration : VerticalT;
        Log.Info($"'{v.Id}': solar arrays going {(horizontal ? "horizontal" : "vertical")}: {why}");
        return "";
    }

    /// <summary>The HLS tank's refuelling arms (module ..._Dock) not fully in: they swing out through the back arrays.</summary>
    private static bool DockHardwareOut(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
        {
            if (!(a.TemplateId ?? "").EndsWith("_Dock", StringComparison.Ordinal)) continue;
            if (a.TimeGoal > 0 || Current(v, a) > 1e-3f) return true;
        }
        return false;
    }

    private static bool AnyEngineOn(Vehicle v)
    {
        var span = v.Parts.Own<EngineController>();
        for (int i = 0; i < span.Length; i++)
            if (span[i].IsActive) return true;
        return false;
    }

    public static void Retract(Vehicle v, string why)
    {
        bool any = false;
        foreach (var a in Find(v))
        {
            if (a.TimeGoal <= 0) continue;
            a.TimeGoal = 0;
            any = true;
        }
        if (any) Log.Info($"'{v.Id}': solar arrays retracting: {why}");
    }

    /// <summary>Every frame: arrays not stowed and an engine commanded on -> that engine off again and the arrays brought in;
    /// ASCENT/LAND refuse until they are stowed.</summary>
    public static void Update(Vehicle v)
    {
        try
        {
            if (Stowed(v)) { Logged.GetOrCreateValue(v).Value = false; return; }
            // LAND waiting in orbit: its armed Raptors are no reason to bring them in, the time left is
            if (LandWaiting(v, 0))
            {
                if (!LandWaiting(v, StowBeforeBrakeS)) Retract(v, "the deorbit is coming");
                return;
            }
            var span = v.Parts.Own<EngineController>();
            int n = 0;
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (!c.IsActive || !HlsRing.IsRing(c)) continue;          // the Raptors may burn with them out (12-13)
                c.SetIsActive(v, false);
                n++;
            }
            if (n > 0)
            {
                Retract(v, "landing thrusters commanded with the arrays out");
                var logged = Logged.GetOrCreateValue(v);
                if (!logged.Value) Log.Info($"'{v.Id}': landing thrusters kept off ({n} controller(s)) until the solar arrays are stowed");
                logged.Value = true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS solar: {ex.Message}");
        }
    }
}
