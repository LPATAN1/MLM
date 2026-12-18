using System;
using System.Collections.Generic;
using KittenJeb.Core.Math;

namespace KittenJeb.Core.Guidance;

/// <summary>Snapshot of the vehicle handed to guidance every physics tick. All vectors inertial (CCI).</summary>
public struct VehicleState
{
    public double Time;
    public Vec3 Position;
    public Vec3 Velocity;
    public double Mass;

    /// <summary>Thrust of all active engines at full throttle in current ambient conditions (N).</summary>
    public double MaxThrust;

    /// <summary>Hard minimum throttle of the active engines (0..1).</summary>
    public double MinThrottle;

    /// <summary>Propellant mass flow at full throttle (kg/s).</summary>
    public double MassFlowMax;

    /// <summary>Propellant usable by the active engines (kg).</summary>
    public double PropellantMass;

    /// <summary>Unit vector along which the engines currently push (inertial).</summary>
    public Vec3 ThrustAxis;

    /// <summary>
    /// Angular acceleration the attitude control can give for pitch/yaw (rad/s^2), from the host's control
    /// authority (0 = unknown). Guidance keeps lateral control slower than the vehicle can rotate.
    /// </summary>
    public double AttitudeAccel;

    /// <summary>Non-gravitational acceleration currently measured (thrust + aero), inertial. NaN if unknown.</summary>
    public Vec3 MeasuredAccel;

    /// <summary>Currently commanded throttle (0 when the engine is off), used to separate thrust from drag.</summary>
    public double CurrentThrottle;

    /// <summary>Height of the vehicle origin above terrain/sea directly below it (NaN when unknown).</summary>
    public double RadarAltitude;

    /// <summary>Distance from the vehicle origin to its lowest point along the thrust axis (landing legs).</summary>
    public double BottomOffset;

    /// <summary>True when the vehicle touches the ground.</summary>
    public bool Contact;

    /// <summary>True while the engines are actually producing thrust (whoever commanded it: pilot or guidance).</summary>
    public bool EngineThrusting;

    /// <summary>Drag area / mass estimated from the vehicle geometry (m^2/kg), 0 if unknown. Used until drag is measured.</summary>
    public double BallisticPrior;

    /// <summary>
    /// Host's structural limit on non-gravitational acceleration (thrust + aero), in g; 0 = none. MaxThrust,
    /// MassFlowMax and MinThrottle are already reduced so that full throttle stays inside it.
    /// </summary>
    public double StructuralGLimit;

    /// <summary>Fraction of the engines' real full thrust that MaxThrust represents (1 = not limited).</summary>
    public double ThrustCap;

    public double MaxAccel => Mass > 0 ? MaxThrust / Mass : 0;

    /// <summary>Thrust the landing burn will have when it differs from what burns now (a Super Heavy flips on its
    /// centre 3 and lands on 13), N; 0 = the present thrust.</summary>
    public double LandingThrust;

    /// <summary>Translation acceleration the RCS jets give (m/s^2) across the thrust axis and along it; 0 = none/unknown.</summary>
    public double RcsLateralAccel;
    public double RcsAxialAccel;
    public double ExhaustVelocity => MassFlowMax > 0 ? MaxThrust / MassFlowMax : 0;

    public double DeltaVLeft => MathUtil.DeltaV(ExhaustVelocity, Mass, System.Math.Max(Mass - PropellantMass, 1e-6));
}

/// <summary>What guidance wants the vehicle to do for the next tick.</summary>
public struct GuidanceCommand
{
    public bool EngineOn;
    public double Throttle;

    /// <summary>Desired pointing of the thrust axis (inertial unit vector). Ignored when <see cref="HoldAttitude"/> is false.</summary>
    public Vec3 Direction;

    public bool HoldAttitude;

    /// <summary>Optional reference for the vehicle roll (inertial). Zero = keep the current roll.</summary>
    public Vec3 RollReference;

    /// <summary>
    /// Stop commanding a direction and just null the rotation relative to the ground (used once the legs
    /// touch: forcing an attitude against the ground can tip the vehicle over).
    /// </summary>
    public bool KillRotation;

    /// <summary>Lateral acceleration wanted from aerodynamic steering (grid fins), inertial m/s^2. Zero = none.</summary>
    public Vec3 AeroAccel;

    /// <summary>Starship belly-first flight: where the heat shield (belly) must face, inertial. Zero = not used.
    /// With it, <see cref="Direction"/> is the nose, not a burn direction.</summary>
    public Vec3 Belly;

    /// <summary>RCS translation wanted (inertial unit vector, zero = none): small trajectory trims without the engines.</summary>
    public Vec3 Translate;

    public static GuidanceCommand Settle => new() { EngineOn = false, Throttle = 0, HoldAttitude = false, KillRotation = true };

    public static GuidanceCommand Idle => new() { EngineOn = false, Throttle = 0, HoldAttitude = false };

    /// <summary>Let the vehicle drift: no attitude hold at all (no RCS spent). Long waits in orbit.</summary>
    public bool Drift;

    public static GuidanceCommand Free => new() { EngineOn = false, Throttle = 0, HoldAttitude = false, Drift = true };

    public static GuidanceCommand Point(Vec3 dir) => new() { EngineOn = false, Throttle = 0, Direction = dir.Normalized(), HoldAttitude = true };

    public static GuidanceCommand Burn(Vec3 dir, double throttle) => new()
    {
        EngineOn = throttle > 0,
        Throttle = throttle,
        Direction = dir.Normalized(),
        HoldAttitude = true,
    };
}

/// <summary>Queue of human readable guidance events, drained by the host for logging and UI.</summary>
public sealed class EventLog
{
    private readonly List<string> _pending = new();
    private readonly List<string> _recent = new();

    public int RecentCapacity { get; set; } = 60;

    public IReadOnlyList<string> Recent => _recent;

    public void Add(double time, string message)
    {
        string line = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[T+{time,8:0.0}] {message}");
        _pending.Add(line);
        _recent.Add(line);
        if (_recent.Count > RecentCapacity) _recent.RemoveAt(0);
    }

    public List<string> Drain()
    {
        var copy = new List<string>(_pending);
        _pending.Clear();
        return copy;
    }

    public void Clear()
    {
        _pending.Clear();
        _recent.Clear();
    }
}
