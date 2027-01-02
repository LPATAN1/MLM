using System;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Modules;

/// <summary>A ship V3 alone off the ground of Mars and into a low round orbit, as Core/Guidance/ThinAirAscent flies it (offline: tools/MarsSim ascent=1). Ordered by Game/MarsBase/MarsAscent.</summary>
internal sealed class MarsAscentModule : AutopilotModule
{
    public MarsAscentModule(VehicleAutopilot owner) : base(owner) { }

    public override DriverKind Kind => DriverKind.MarsAscent;

    public ThinAirAscent Way { get; } = new();

    private double _startAt, _lastLog;
    private bool _vacOn, _vacOnly;
    private ThinAirAscent.Leg _was;

    public override bool OnEngage(in VehicleState s)
    {
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        Way.Altitude = ThinAirAscent.OrbitFor(planet);
        Way.Normal = ThinAirAscent.PlaneEast(s.Position);
        Way.Start();
        _was = Way.Now; _startAt = s.Time; _vacOn = _vacOnly = false;
        KsaBridge.ShutdownEngines(Vehicle);
        int n = KsaBridge.SetSeaLevelEngines(Vehicle, true);
        Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': Mars liftoff: {n} sea-level Raptors, to {Way.Altitude / 1000:0} km, {s.Mass / 1000:0} t of which {Vent.TankPropellant(Vehicle) / 1000:0} t of propellant"));
        return true;
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        var planet = KsaBridge.Planet(Vehicle.Orbit.Parent);
        double aMax = s.MaxThrust / Math.Max(s.Mass, 1), h = s.RadarAltitude - s.BottomOffset;
        if (aMax < 0.01 && Way.Now != ThinAirAscent.Leg.Coast)
        {
            Status = "Waiting for thrust";
            Control.Apply(GuidanceCommand.Point(s.Position.Normalized()));
            return s.Time - _startAt < 20 || Way.Now > ThinAirAscent.Leg.Up && Fail("no thrust: out of propellant?") || Way.Now == ThinAirAscent.Leg.Up && Fail("no thrust");
        }
        if (!_vacOn && s.Time - _startAt > 2 && h > 3)
        {
            _vacOn = true;
            Log.Info($"'{Vehicle.Id}': Mars liftoff: {KsaBridge.SetVacuumEngines(Vehicle, true)} vacuum Raptors");
        }
        var (dir, a) = Way.Step(planet, s.Position, s.Velocity, h, aMax);
        if (Way.Now != _was)
        {
            _was = Way.Now;
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': Mars climb: {Way.Now} at {h / 1000:0.0} km, {s.Velocity.Length:0} m/s, {Vent.TankPropellant(Vehicle) / 1000:0.0} t left"));
            // the last burn is small: the vacuum ones alone
            if (Way.Now == ThinAirAscent.Leg.Coast && !_vacOnly && _vacOn) { _vacOnly = true; KsaBridge.SetSeaLevelEngines(Vehicle, false); }
        }
        if (Way.Done)
        {
            Status = "Orbit reached";
            KsaBridge.ShutdownEngines(Vehicle);
            Vec3 v = s.Velocity; double e = v.LengthSquared / 2 - planet.Mu / s.Position.Length, sma = -planet.Mu / (2 * e), hm = Vec3.Cross(s.Position, v).Length, ecc = Math.Sqrt(Math.Max(0, 1 - hm * hm / (planet.Mu * sma)));
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': Mars climb over: {(sma * (1 - ecc) - planet.Radius) / 1000:0} x {(sma * (1 + ecc) - planet.Radius) / 1000:0} km, {Vent.TankPropellant(Vehicle) / 1000:0.0} t left"));
            return false;
        }
        Status = Way.Now switch
        {
            ThinAirAscent.Leg.Up => FormattableString.Invariant($"Liftoff: {h:0} m"),
            ThinAirAscent.Leg.Turn => FormattableString.Invariant($"Climb: {h / 1000:0.0} km, {s.Velocity.Length:0} m/s, engines off in {Dur.Of(Way.TimeLeft)}"),
            ThinAirAscent.Leg.Coast => $"Engines off, up to the orbit's height: {Dur.Of(Way.TimeLeft)}",
            _ => "Making the orbit round",
        };
        if (s.Time - _lastLog >= 10)
        {
            _lastLog = s.Time;
            Log.Info(FormattableString.Invariant($"'{Vehicle.Id}': Mars climb {Way.Now} h {h / 1000:0.0} km, {s.Velocity.Length:0} m/s, up {Vec3.Dot(s.Velocity, s.Position.Normalized()):0}, thr {(aMax > 0 ? a / aMax : 0):0.00}, {s.Mass / 1000:0} t"));
        }
        Control.Apply(a <= 0 ? GuidanceCommand.Point(dir) : GuidanceCommand.Burn(dir, MathUtil.Clamp(a / aMax, 0, 1)));
        return true;
    }

    private bool Fail(string why)
    {
        Status = "Stopped: " + why;
        Log.Warn($"'{Vehicle.Id}': Mars liftoff stopped: {why}");
        return false;
    }
}
