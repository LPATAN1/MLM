using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Simulation;

/// <summary>Truth model of a single-engine rocket for offline guidance testing (3-DOF + slew-rate attitude).</summary>
public sealed class SimVehicle
{
    public Vec3 Position;
    public Vec3 Velocity;
    public double Mass;
    public double DryMass;

    public double MaxThrustVacuum;
    public double MaxThrustSeaLevel;
    public double MassFlowMax;
    /// <summary>What the landing burn will have, told to the guidance (engine sets of a Super Heavy); 0 = as now.</summary>
    public double LandingThrust;
    public double MinThrottle;

    /// <summary>Actual thrust / thrust reported to guidance (engine model error).</summary>
    public double ThrustTruthScale = 1.0;

    /// <summary>The engines push this much off the way the vehicle points (rad): one of them is out.</summary>
    public double PushOff;

    /// <summary>True drag area (Cd*A, m^2). Guidance does not know it and must estimate it in flight.</summary>
    public double DragArea;

    public Vec3 Axis = Vec3.UnitZ;

    /// <summary>Attitude slew rate (rad/s).</summary>
    public double SlewRate = 20 * MathUtil.Deg2Rad;

    /// <summary>
    /// Angular acceleration the attitude control can produce (rad/s^2). 0 = rotation rate changes instantly
    /// (old model). A finite value makes the vehicle lag its attitude commands like a real booster does.
    /// </summary>
    public double AngularAccel;

    /// <summary>Delay between an attitude command and the attitude control acting on it (s).</summary>
    public double AttitudeDelay;

    /// <summary>Factor on the attitude authority reported to the guidance (models a wrong host estimate).</summary>
    public double ReportedAgilityScale = 1.0;

    /// <summary>Current rotation rate (rad/s), used when <see cref="AngularAccel"/> is set.</summary>
    public Vec3 AngularRate;

    /// <summary>Throttle response time constant (s).</summary>
    public double ThrottleTau = 0.25;

    public double BottomOffset = 20;

    public double Throttle;
    public bool EngineOn;

    /// <summary>Lateral acceleration grid fins + body lift give per kPa of dynamic pressure (0 = no fins).</summary>
    public double AeroAuthorityPerKPa;

    /// <summary>
    /// Fraction of the commanded aerodynamic acceleration the vehicle really gets (1 = as advertised; lower models
    /// a vehicle that cannot hold its angle of attack, e.g. weak RCS and no fins).
    /// </summary>
    public double AeroEffectiveness = 1.0;

    /// <summary>Currently realised aerodynamic lateral acceleration (lags the command).</summary>
    public Vec3 AeroAccel;

    /// <summary>RCS translation acceleration across the vehicle axis (m/s^2; 0 = no translation jets) and the one firing now.</summary>
    public double RcsLateralAccel;

    /// <summary>When non-zero the side force comes from the body's real lean off the airflow: m/s^2 per rad per kPa,
    /// negative = away from the side the nose leans to (KSA's Super Heavy). The fin command is then ignored.</summary>
    public double LeanSideForcePerKPa;
    public bool LeanForceWithEngines = true;
    public Vec3 RcsAccel;

    /// <summary>-1: the jets push opposite to the translation asked for (a mis-mapped vehicle).</summary>
    public double RcsTruthSign = 1;

    public double Propellant => Mass - DryMass;
}

public sealed class SimResult
{
    public bool Touchdown;
    public bool Landed;
    public double Time;
    public double TouchdownVerticalSpeed;
    public double TouchdownLateralSpeed;
    public double Miss;
    public double TiltAtTouchdownDeg;
    public double PropellantUsed;
    public double PropellantLeft;
    public LandingPhase FinalPhase;
    public List<string> Events = new();
    public string? FailureReason;

    public override string ToString() => string.Format(CultureInfo.InvariantCulture,
        "touchdown={0} landed={1} t={2:0.0}s v_down={3:0.00} v_lat={4:0.00} miss={5:0.0}m tilt={6:0.0}° prop_used={7:0}kg left={8:0}kg phase={9} {10}",
        Touchdown, Landed, Time, TouchdownVerticalSpeed, TouchdownLateralSpeed, Miss, TiltAtTouchdownDeg, PropellantUsed,
        PropellantLeft, FinalPhase, FailureReason ?? "");
}

/// <summary>
/// Closed-loop simulation: truth vehicle + planet + <see cref="LandingGuidance"/>.
/// The landing site is fixed to the rotating surface.
/// </summary>
public sealed class LandingSimulation
{
    public PlanetModel Planet { get; }
    public SimVehicle Vehicle { get; }
    public LandingGuidance Guidance { get; }

    /// <summary>Site position in the body-fixed frame at t = 0.</summary>
    public Vec3 SiteEpoch0 { get; }

    public double Time { get; private set; }
    public double Dt { get; set; } = 0.02;
    public double MaxTime { get; set; } = 1200;

    /// <summary>Factor between the drag prior handed to guidance and the truth.</summary>
    public double PriorError { get; set; } = 0.6;

    /// <summary>Time constant of the acceleration measurement filter (the game adapter uses 0.15 s).</summary>
    public double AccelFilterTau { get; set; } = 0.15;

    /// <summary>Hide the real engine state from guidance (worst case: thrust it did not command).</summary>
    public bool IgnoreEngineState { get; set; }

    /// <summary>When true the ground supports the vehicle instead of ending the run (launch pads).</summary>
    public bool GroundSupport { get; set; }
    public TextWriter? Telemetry { get; set; }
    public double TelemetryInterval { get; set; } = 1.0;

    private Vec3 _lastNonGravAccel = new(double.NaN, double.NaN, double.NaN);
    private readonly System.Collections.Generic.Queue<(double t, Vec3 dir)> _cmdHistory = new();
    private Vec3 _lastDelayedGoal;

    public LandingSimulation(PlanetModel planet, SimVehicle vehicle, Vec3 siteEpoch0, LandingSettings? settings = null)
    {
        Planet = planet;
        Vehicle = vehicle;
        SiteEpoch0 = siteEpoch0;
        Guidance = new LandingGuidance(settings);
    }

    public Vec3 SiteNow => Planet.FromEpoch(SiteEpoch0, Time);

    /// <summary>The aim point handed to the guidance (null = the site), as the game's host moves it for a tower catch.</summary>
    public Func<LandingSimulation, Vec3>? Aim { get; set; }

    /// <summary>Called every step before the guidance (tests: pushes, recordings).</summary>
    public Action<LandingSimulation>? BeforeStep { get; set; }

    /// <summary>A hull of the test's own: turns the vehicle (its Axis) for the command and gives the way the engines push. Null = the simple model, pushing along the axis.</summary>
    public Func<LandingSimulation, GuidanceCommand, Vec3>? Hull { get; set; }
    /// <summary>The axis the guidance is told, when it is not the vehicle's.</summary>
    public Func<Vec3>? SeenAxis { get; set; }
    private Vec3 _push;

    public VehicleState Measure()
    {
        var v = Vehicle;
        double alt = v.Position.Length - Planet.Radius;
        return new VehicleState
        {
            Time = Time,
            Position = v.Position,
            Velocity = v.Velocity,
            Mass = v.Mass,
            MaxThrust = v.Propellant > 0 ? ThrustAt(alt) : 0,
            LandingThrust = v.LandingThrust,
            MinThrottle = v.MinThrottle,
            MassFlowMax = v.MassFlowMax,
            PropellantMass = v.Propellant,
            ThrustAxis = SeenAxis?.Invoke() ?? v.Axis,
            RcsLateralAccel = v.RcsLateralAccel,
            AttitudeAccel = (v.AngularAccel > 0 ? v.AngularAccel : 4 * v.SlewRate) * v.ReportedAgilityScale,
            MeasuredAccel = _lastNonGravAccel,
            CurrentThrottle = v.EngineOn ? v.Throttle : 0,
            RadarAltitude = alt - Planet.TerrainAt(Planet.ToEpoch(v.Position.Normalized(), Time)),
            BottomOffset = v.BottomOffset,
            Contact = false,
            EngineThrusting = v.EngineOn && v.Throttle > 0 && !IgnoreEngineState,
            // Deliberately imperfect guess (guidance must refine it in flight).
            BallisticPrior = v.DragArea > 0 ? v.DragArea * PriorError / v.Mass : 0,
        };
    }

    private double ThrustAt(double alt)
    {
        double rho0 = Planet.HasAtmosphere ? Planet.DensityAt(0) : 0;
        double rho = Planet.DensityAt(alt);
        double frac = rho0 > 0 ? rho / rho0 : 0;
        return Vehicle.MaxThrustVacuum + (Vehicle.MaxThrustSeaLevel - Vehicle.MaxThrustVacuum) * frac;
    }

    public SimResult Run(double maxTime = double.NaN)
    {
        if (double.IsNaN(maxTime)) maxTime = MaxTime;
        var result = new SimResult();
        double startProp = Vehicle.Propellant;
        Guidance.Start(Measure(), Planet, SiteNow);
        double nextTelemetry = 0;
        Telemetry?.WriteLine("t,phase,alt,h_pad,v_up,v_lat,lat_dist,miss,throttle,tilt,mass,aero_eff,aero_cmd,aero_ach,status");

        while (Time < maxTime)
        {
            BeforeStep?.Invoke(this);
            var state = Measure();
            var cmd = Guidance.Step(state, Planet, Aim?.Invoke(this) ?? SiteNow);
            result.Events.AddRange(Guidance.Events.Drain());

            if (Guidance.Phase is LandingPhase.Landed or LandingPhase.Aborted)
            {
                break;
            }

            ApplyCommand(cmd);
            bool contact = Integrate(out Vec3 contactVel);

            if (Telemetry != null && Time >= nextTelemetry)
            {
                nextTelemetry = Time + TelemetryInterval;
                var d = Guidance.Diag;
                Telemetry.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0:0.00},{1},{2:0},{3:0.0},{4:0.00},{5:0.00},{6:0.0},{7:0},{8:0.000},{9:0.0},{10:0},{12:0.00},{13:0.00},{14:0.00},\"{11}\"",
                    Time, Guidance.Phase, Vehicle.Position.Length - Planet.Radius, d.HeightAbovePad, d.VerticalSpeed, d.LateralSpeed,
                    d.LateralDistance, d.Miss, Vehicle.EngineOn ? Vehicle.Throttle : 0, d.CommandTiltDeg, Vehicle.Mass, d.Status,
                    d.AeroEfficiency, d.AeroCommand, d.AeroAchieved));
            }

            if (contact)
            {
                Vec3 up = SiteNow.Normalized();
                result.Touchdown = true;
                result.TouchdownVerticalSpeed = -Vec3.Dot(contactVel, up);
                result.TouchdownLateralSpeed = contactVel.RejectFrom(up).Length;
                result.Miss = (Vehicle.Position - SiteNow).RejectFrom(up).Length;
                result.TiltAtTouchdownDeg = Vec3.Angle(Vehicle.Axis, Vehicle.Position.Normalized()) * MathUtil.Rad2Deg;

                // Let guidance see the contact and shut down.
                for (int i = 0; i < 200; i++)
                {
                    var st = Measure();
                    st.Contact = true;
                    st.Velocity = Planet.SurfaceVelocity(Vehicle.Position);
                    Guidance.Step(st, Planet, SiteNow);
                    result.Events.AddRange(Guidance.Events.Drain());
                    Time += Dt;
                    Vehicle.Position = Vehicle.Position.RotateZ(Planet.RotationRate * Dt); // sits on the rotating ground
                    if (Guidance.Phase == LandingPhase.Landed) break;
                }
                result.Landed = result.TouchdownVerticalSpeed < 4 && result.TouchdownLateralSpeed < 2.5 && result.TiltAtTouchdownDeg < 12;
                if (!result.Landed) result.FailureReason = "hard or tilted touchdown";
                break;
            }
        }

        if (!result.Touchdown && result.FailureReason == null) result.FailureReason = "timeout";
        result.Time = Time;
        result.PropellantUsed = startProp - Vehicle.Propellant;
        result.PropellantLeft = Vehicle.Propellant;
        result.FinalPhase = Guidance.Phase;
        return result;
    }

    public void ApplyCommand(in GuidanceCommand cmd)
    {
        var v = Vehicle;
        Vec3 tr = cmd.Translate.RejectFrom(v.Axis);
        v.RcsAccel = v.RcsLateralAccel > 0 && tr.LengthSquared > 1e-6 ? tr.Normalized() * (v.RcsLateralAccel * v.RcsTruthSign) : Vec3.Zero;
        if (v.AeroAuthorityPerKPa > 0)
        {
            double alt = v.Position.Length - Planet.Radius;
            Vec3 vAir = v.Velocity - Planet.SurfaceVelocity(v.Position);
            double q = 0.5 * Planet.DensityAt(alt) * vAir.LengthSquared / 1000;
            double auth = v.AeroAuthorityPerKPa * q;
            Guidance.AeroSteeringAvailable = true;
            Guidance.AeroAuthority = auth;
            Vec3 want = cmd.AeroAccel.RejectFrom(vAir.Normalized());
            if (want.Length > auth) want = want.Normalized() * auth;
            if (v.LeanSideForcePerKPa != 0 && vAir.LengthSquared > 1)
            {
                Vec3 lean = v.Axis.RejectFrom(vAir.Normalized());
                want = Vec3.Dot(v.Axis, -vAir.Normalized()) > 0.5 && (v.LeanForceWithEngines || !(v.EngineOn && v.Throttle > 0))
                    ? lean * (v.LeanSideForcePerKPa * q) : Vec3.Zero;   // with the engines on too (KSA)
            }
            want *= v.AeroEffectiveness;
            v.AeroAccel += (want - v.AeroAccel) * (Dt / (1.0 + Dt)); // ~1 s to trim to a new angle of attack
        }
        if (Hull != null) _push = Hull(this, cmd);
        else if (v.AngularAccel > 0)
        {
            // time-optimal attitude control with limited angular acceleration (brakes to arrive at rest),
            // acting on the command given AttitudeDelay seconds ago
            Vec3 goalNow = cmd.HoldAttitude && cmd.Direction.LengthSquared > 0.5 ? cmd.Direction.Normalized() : v.Axis;
            _cmdHistory.Enqueue((Time, goalNow));
            while (_cmdHistory.Count > 0 && _cmdHistory.Peek().t <= Time - v.AttitudeDelay)
                _lastDelayedGoal = _cmdHistory.Dequeue().dir;
            Vec3 goal = _lastDelayedGoal.LengthSquared > 0.5 ? _lastDelayedGoal : v.Axis;
            double angle = Vec3.Angle(v.Axis, goal);
            Vec3 axisE = Vec3.Cross(v.Axis, goal);
            Vec3 wantRate = axisE.LengthSquared > 1e-12
                ? axisE.Normalized() * System.Math.Min(v.SlewRate, System.Math.Sqrt(2 * v.AngularAccel * angle) * 0.9)
                : Vec3.Zero;
            Vec3 dw = wantRate - v.AngularRate;
            double maxDw = v.AngularAccel * Dt;
            if (dw.Length > maxDw) dw = dw.Normalized() * maxDw;
            v.AngularRate += dw;
            v.AngularRate = v.AngularRate.RejectFrom(v.Axis);
            double rot = v.AngularRate.Length * Dt;
            if (rot > 1e-12) v.Axis = v.Axis.RotateAbout(v.AngularRate.Normalized(), rot).Normalized();
        }
        else if (cmd.HoldAttitude && cmd.Direction.LengthSquared > 0.5)
        {
            double angle = Vec3.Angle(v.Axis, cmd.Direction);
            double maxStep = v.SlewRate * Dt;
            if (angle <= maxStep)
            {
                v.Axis = cmd.Direction.Normalized();
            }
            else
            {
                Vec3 axis = Vec3.Cross(v.Axis, cmd.Direction);
                if (axis.LengthSquared < 1e-12) axis = v.Axis.AnyPerpendicular();
                v.Axis = v.Axis.RotateAbout(axis.Normalized(), maxStep).Normalized();
            }
        }

        bool on = cmd.EngineOn && v.Propellant > 0;
        double target = on ? MathUtil.Clamp(cmd.Throttle, v.MinThrottle, 1) : 0;
        if (on && !v.EngineOn) v.Throttle = v.MinThrottle; // ignition at minimum
        if (on)
        {
            v.EngineOn = true;
            v.Throttle += (target - v.Throttle) * (Dt / (v.ThrottleTau + Dt));
        }
        else if (v.EngineOn)
        {
            // Spool-down: thrust tails off instead of vanishing.
            v.Throttle -= v.Throttle * (Dt / (v.ThrottleTau + Dt));
            if (v.Throttle < 0.02) { v.EngineOn = false; v.Throttle = 0; }
        }
    }

    /// <summary>One RK4 step with frozen controls. Returns true on ground contact.</summary>
    public bool Integrate(out Vec3 contactVelocity)
    {
        var v = Vehicle;
        double mdot = v.EngineOn ? v.MassFlowMax * v.Throttle : 0;
        contactVelocity = Vec3.Zero;

        Vec3 NonGrav(Vec3 r, Vec3 vel, double m)
        {
            double alt = r.Length - Planet.Radius;
            Vec3 a = Vec3.Zero;
            if (v.EngineOn && v.Propellant > 0) a += (Hull != null ? _push : v.PushOff != 0 ? v.Axis.RotateAbout(Vec3.UnitZ, v.PushOff) : v.Axis) * (ThrustAt(alt) * v.ThrustTruthScale * v.Throttle / m);
            double rho = Planet.DensityAt(alt);
            if (rho > 0)
            {
                Vec3 vAir = vel - Planet.SurfaceVelocity(r);
                a -= vAir * (0.5 * rho * vAir.Length * v.DragArea / m);
            }
            return a;
        }

        Vec3 Acc(Vec3 r, Vec3 vel, double m) => Planet.Gravity(r) + NonGrav(r, vel, m) + v.AeroAccel + v.RcsAccel;

        double dt = Dt;
        double m0 = v.Mass, m1 = System.Math.Max(v.Mass - mdot * dt, v.DryMass);
        double mh = 0.5 * (m0 + m1);
        Vec3 r0 = v.Position, v0 = v.Velocity;
        Vec3 a1 = Acc(r0, v0, m0);
        Vec3 a2 = Acc(r0 + v0 * (dt / 2), v0 + a1 * (dt / 2), mh);
        Vec3 v2 = v0 + a1 * (dt / 2);
        Vec3 v3 = v0 + a2 * (dt / 2);
        Vec3 a3 = Acc(r0 + v2 * (dt / 2), v3, mh);
        Vec3 v4 = v0 + a3 * dt;
        Vec3 a4 = Acc(r0 + v3 * dt, v4, m1);
        Vec3 rn = r0 + (v0 + v2 * 2 + v3 * 2 + v4) * (dt / 6);
        Vec3 vn = v0 + (a1 + a2 * 2 + a3 * 2 + a4) * (dt / 6);

        // Like the game adapter: measured acceleration is a lightly filtered finite difference.
        Vec3 raw = NonGrav(rn, vn, m1) + v.AeroAccel + v.RcsAccel;
        _lastNonGravAccel = _lastNonGravAccel.IsFinite ? MathUtil.LowPass(_lastNonGravAccel, raw, dt, AccelFilterTau) : raw;
        v.Position = rn;
        v.Velocity = vn;
        v.Mass = m1;
        Time += dt;

        double terrain = Planet.TerrainAt(Planet.ToEpoch(rn.Normalized(), Time));
        double heightBottom = rn.Length - Planet.Radius - terrain - v.BottomOffset;
        if (heightBottom <= 0)
        {
            contactVelocity = vn - Planet.SurfaceVelocity(rn);
            if (GroundSupport)
            {
                // Sitting on the pad: the ground holds the vehicle up.
                double surface = Planet.Radius + terrain + v.BottomOffset;
                v.Position = rn.Normalized() * surface;
                v.Velocity = Planet.SurfaceVelocity(v.Position);
                return false;
            }
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------
    // Scenario helpers
    // ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// Places a vehicle relative to a site: <paramref name="east"/>/<paramref name="north"/> metres along the surface,
    /// <paramref name="altitude"/> above the site radius, with a ground-relative velocity given in the local ENU frame.
    /// </summary>
    public static (Vec3 r, Vec3 v) StateRelativeToSite(PlanetModel planet, Vec3 site, double east, double north,
        double altitude, Vec3 velocityEnu)
    {
        var f = LocalFrame.At(site);
        double radius = site.Length;
        Vec3 horiz = f.East * east + f.North * north;
        double dist = horiz.Length;
        Vec3 dir = dist > 0
            ? (f.Up * System.Math.Cos(dist / radius) + horiz.Normalized() * System.Math.Sin(dist / radius)).Normalized()
            : f.Up;
        Vec3 r = dir * (radius + altitude);
        var fv = LocalFrame.At(r);
        Vec3 vRel = fv.FromLocal(velocityEnu);
        return (r, vRel + planet.SurfaceVelocity(r));
    }

    public static SimVehicle Falcon9LikeBooster(double propellant = 30_000) => new()
    {
        DryMass = 25_000,
        Mass = 25_000 + propellant,
        MaxThrustVacuum = 1_200_000,
        MaxThrustSeaLevel = 1_100_000,
        MassFlowMax = 1_100_000 / (282 * MathUtil.G0),
        MinThrottle = 0.4,
        DragArea = 8.5,
        SlewRate = 15 * MathUtil.Deg2Rad,
        BottomOffset = 22,
    };

    public static SimVehicle Lander() => new()
    {
        DryMass = 6_000,
        Mass = 14_000,
        MaxThrustVacuum = 45_000,
        MaxThrustSeaLevel = 45_000,
        MassFlowMax = 45_000 / (311 * MathUtil.G0),
        MinThrottle = 0.1,
        DragArea = 0,
        SlewRate = 25 * MathUtil.Deg2Rad,
        BottomOffset = 3,
    };

    public static string FormatEvents(SimResult r)
    {
        var sb = new StringBuilder();
        foreach (var e in r.Events) sb.AppendLine(e);
        return sb.ToString();
    }
}
