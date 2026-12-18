using System;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Game;
using KSA;

namespace KittenJeb.Modules;

internal enum AttitudeMode
{
    Prograde,
    Retrograde,
    Normal,
    AntiNormal,
    RadialOut,
    RadialIn,
    SurfacePrograde,
    SurfaceRetrograde,
    Up,
    HeadingPitch,
    Hold,
    Target,
    AntiTarget,
    ManeuverNode,
}

/// <summary>
/// Attitude autopilot (Smart A.S.S. style). Directions are computed from the vehicle state and handed to
/// KSA's flight computer as a custom attitude target, so the stock controller does the actuation.
/// </summary>
internal sealed class AttitudeModule : AutopilotModule
{
    public AttitudeModule(VehicleAutopilot owner) : base(owner)
    {
    }

    public override DriverKind Kind => DriverKind.Attitude;
    public override bool CutEngineOnRelease => false;

    public AttitudeMode Mode { get; set; } = AttitudeMode.Prograde;
    public double Heading = 90;
    public double Pitch = 45;
    public double Roll;

    /// <summary>Also control the throttle (off = leave the pilot's throttle alone).</summary>
    public bool ControlThrottle;

    public double Throttle;

    private Vec3 _holdDir;
    private Vec3 _holdRoll;

    public override bool OnEngage(in VehicleState s)
    {
        _holdDir = s.ThrustAxis;
        _holdRoll = KsaBridge.V(Brutal.Numerics.double3.UnitY.Transform(Vehicle.GetHelm2Cci()));
        return true;
    }

    public void SetMode(AttitudeMode mode)
    {
        Mode = mode;
        if (mode == AttitudeMode.Hold && Owner.HasState)
        {
            _holdDir = KsaBridge.ThrustAxis(Vehicle);
            _holdRoll = KsaBridge.V(Brutal.Numerics.double3.UnitY.Transform(Vehicle.GetHelm2Cci()));
        }
    }

    public override bool Tick(in VehicleState s, double dt)
    {
        IParentBody parent = Vehicle.Orbit.Parent;
        var planet = KsaBridge.Planet(parent);
        Vec3 r = s.Position, v = s.Velocity;
        Vec3 vSurf = v - planet.SurfaceVelocity(r);
        Vec3 n = Vec3.Cross(r, v).Normalized();
        var frame = LocalFrame.At(r);
        Vec3 rollRef = frame.Up;

        Vec3? dir = Mode switch
        {
            AttitudeMode.Prograde => v.Normalized(),
            AttitudeMode.Retrograde => (-v).Normalized(),
            AttitudeMode.Normal => n,
            AttitudeMode.AntiNormal => -n,
            AttitudeMode.RadialOut => Vec3.Cross(v, n).Normalized(),
            AttitudeMode.RadialIn => (-Vec3.Cross(v, n)).Normalized(),
            AttitudeMode.SurfacePrograde => vSurf.LengthSquared > 0.01 ? vSurf.Normalized() : frame.Up,
            AttitudeMode.SurfaceRetrograde => vSurf.LengthSquared > 0.01 ? (-vSurf).Normalized() : frame.Up,
            AttitudeMode.Up => frame.Up,
            AttitudeMode.Target => TargetDirection(s, +1),
            AttitudeMode.AntiTarget => TargetDirection(s, -1),
            AttitudeMode.ManeuverNode => NodeDirection(),
            _ => null,
        };

        if (Mode == AttitudeMode.HeadingPitch)
        {
            Control.HoldHeadingPitch(Heading, Pitch, Roll);
            Status = $"Heading {Heading:0.0}°, pitch {Pitch:0.0}°, roll {Roll:0}°";
        }
        else if (Mode == AttitudeMode.Hold)
        {
            Control.PointAt(_holdDir, _holdRoll);
            Status = "Holding inertial attitude";
        }
        else if (dir.HasValue)
        {
            if (Mode is AttitudeMode.Up) rollRef = frame.North;
            Control.PointAt(dir.Value, rollRef);
            Status = $"{Mode}: error {Vec3.Angle(s.ThrustAxis, dir.Value) * MathUtil.Rad2Deg:0.0}°";
        }
        else
        {
            Status = Mode is AttitudeMode.ManeuverNode ? "No maneuver node" : "No target selected";
            Control.HoldRates(VehicleReferenceFrame.EclBody);
        }

        if (ControlThrottle) Control.SetEngine(Throttle > 0, Throttle);
        return true;
    }

    private Vec3? TargetDirection(in VehicleState s, int sign)
    {
        IOrbiter? target = Vehicle.Target;
        if (target == null || target.Parent != Vehicle.Orbit.Parent) return null;
        Vec3 rel = KsaBridge.V(target.GetPositionCci()) - s.Position;
        return rel.LengthSquared > 1e-6 ? rel.Normalized() * sign : null;
    }

    private Vec3? NodeDirection()
    {
        BurnTarget? burn = Vehicle.FlightComputer.Burn;
        if (burn == null) return null;
        Vec3 dv = KsaBridge.V(burn.DeltaVToGoCci);
        return dv.LengthSquared > 1e-6 ? dv.Normalized() : null;
    }
}
