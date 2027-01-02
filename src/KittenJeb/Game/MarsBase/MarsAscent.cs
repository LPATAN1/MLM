using System;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game.Payload;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.MarsBase;

/// <summary>The way back: a refuelled ship V3 lifts off from Mars into a low orbit (user 01-01-2027: "Recargar y lanzar de vuelta").</summary>
internal static class MarsAscent
{
    /// <summary>Kg of propellant that take it to a low orbit, and a little to come down from it. For every kilo in orbit 2.1 are burnt on the way with the engines' real 349 s (tools/MarsSim climbs=1; 1.88 until 435, too little), 3 % more here.</summary>
    public static double Needs(Vehicle v) => NeedsKg(v.TotalMass - Vent.TankPropellant(v));
    internal static double NeedsKg(double dry) => 1.03 * 2.1 * (dry + 15e3) + 15e3;

    public static bool Can(Vehicle v)
    {
        try { return KsaBridge.OnGround(v) && v.Orbit?.Parent is Celestial c && StarshipControl.IsShip(v) && !StarshipControl.IsHls(v) && c.Id == "Mars"; }
        catch { return false; }
    }

    /// <summary>Why not now; "" it can.</summary>
    public static string WhyNot(Vehicle v)
    {
        if (!Can(v)) return "only a Starship standing on Mars";
        if (MarsSqd.Near(v) != null) return "the refuelling robot is at the ship: disconnect it and let it go home";
        if (!MarsLift.Stowed(v)) return "its cargo lift is out: raise it and shut the doors";
        if (PayloadBay.Is(v) && (PayloadBay.DoorsOpen(v) || PayloadBay.DoorAt(v) > 0.01)) return "its bay doors are open";
        double has = Vent.TankPropellant(v), need = Needs(v);
        return has < need ? FormattableString.Invariant($"{has / 1000:0} t of propellant aboard, a low orbit takes {need / 1000:0} t") : "";
    }

    public static string LiftOff(Vehicle v)
    {
        if (WhyNot(v) is { Length: > 0 } no) return "Not done: " + no;
        var ap = Autopilots.For(v);
        ap.Staging.Armed = false;
        return ap.Engage(DriverKind.MarsAscent) ? "Lifting off" : "Not done: " + ap.MarsAscent.Status;
    }

    private static bool _ours;
    /// <summary>Once a frame: the warp of the coast, as the Moon ship's burns have it (the pilot may lower it).</summary>
    public static void Update()
    {
        Vehicle? v = Program.ControlledVehicle;
        if (v == null || v.IsDisposed || !Autopilots.TryGet(v, out var ap) || ap?.DriverKind != DriverKind.MarsAscent)
        {
            if (_ours) { _ours = false; WarpPilot.Reset(); if (Universe.GetSimulationSpeed() > 1) Universe.SetSimulationSpeed(1, false); }
            return;
        }
        _ours = true;
        MarsLegs.AfterLiftOff(v);
        var w = ap.MarsAscent.Way; double left = double.IsFinite(w.TimeLeft) ? w.TimeLeft : 0;
        double want = w.Now switch { ThinAirAscent.Leg.Coast => MathUtil.Clamp((left - 20) / 4, 1, 30), ThinAirAscent.Leg.Turn => MathUtil.Clamp(left / 5, 1, 4), _ => 1 };
        WarpPilot.Apply(want, want);
    }
}
