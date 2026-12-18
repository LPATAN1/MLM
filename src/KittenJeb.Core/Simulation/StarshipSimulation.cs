using System.Collections.Generic;
using System.Globalization;
using System.IO;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;

namespace KittenJeb.Core.Simulation;

/// <summary>
/// 6-DOF truth model of a Starship ship for the belly flop, flip and landing burn, with KSA's aerodynamics:
/// bounding-box drag (+X 0.3, -X 1.0, sides 1.2 x face area, plus 0.1 x box surface) along the air velocity at the
/// CoM, KSA's rotation damping, flaps as flat plates at their hinges, Raptors on a +-15 deg gimbal at the tail.
/// Body frame: X = nose (thrust axis), Z = belly (heat shield), Y = Z x X.
/// </summary>
public sealed class StarshipSimVehicle
{
    public Vec3 Position;
    public Vec3 Velocity;
    public Mat3 Attitude = Mat3.Identity;     // body -> inertial
    public Vec3 Omega;                         // body rad/s
    public double Mass = 150_000;
    public double DryMass = 120_000;
    public double Length = 50;
    public double Diameter = 9;
    public double BoxWidthY = 16;              // flaps widen the collider box
    public double EngineX = -25;               // engines (and the bottom) behind the CoM
    public double MaxThrustVacuum = 3 * 2_750_000;
    public double MaxThrustSeaLevel = 3 * 2_450_000;
    public double MassFlowMax = 3 * 2_450_000 / (327 * MathUtil.G0);
    public double MinThrottle = 0.13;          // one of three engines at 40 %
    public double GimbalMaxRad = 15 * MathUtil.Deg2Rad;
    public double GimbalRate = 20 * MathUtil.Deg2Rad;
    /// <summary>Reaction control torque available about each axis (N m).</summary>
    public double RcsTorque = 300_000;
    public double Throttle;
    public bool EngineOn;
    public double ThrottleTau = 0.3;
    public Vec3 Gimbal;                        // body Y/Z deflection (rad)
    public List<FlapModel> Flaps = new();
    public double[] FlapAngles = System.Array.Empty<double>();
    public double FlapRate = 50;               // deg/s

    public double Propellant => Mass - DryMass;

    /// <summary>Factor on the pitch/yaw inertia of the uniform-cylinder model (mass at the ends: flaps, nose).</summary>
    public double InertiaScale = 1;

    public Vec3 Inertia
    {
        get
        {
            double r = Diameter / 2;
            double lat = Mass * (3 * r * r + Length * Length) / 12 * InertiaScale;
            return new Vec3(Mass * r * r / 2, lat, lat);
        }
    }

    /// <summary>Moves the centre of mass forward by dx (m): everything the body frame holds shifts aft by dx.</summary>
    public void ShiftCom(double dx)
    {
        EngineX -= dx;
        foreach (var f in Flaps)
            for (int i = 0; i < f.Centers.Length; i++) f.Centers[i] = f.Centers[i] - new Vec3(dx, 0, 0);
    }

    /// <summary>KSA drag area for an air-velocity direction in the body frame (dir = direction of motion through the air).</summary>
    public double KsaCdA(Vec3 dirBody)
    {
        double ax = System.Math.PI / 4 * BoxWidthY * Diameter, ay = Length * Diameter, az = Length * BoxWidthY;
        double pos = System.Math.Max(dirBody.X, 0) * 0.3 * ax + System.Math.Max(-dirBody.X, 0) * 1.0 * ax;
        double side = System.Math.Abs(dirBody.Y) * 1.2 * ay + System.Math.Abs(dirBody.Z) * 1.2 * az;
        double surface = 2 * (ax + ay + az);
        return pos + side + 0.1 * surface;
    }

    /// <summary>the old ship parts Starship-like flaps: fore pair 29 m2, aft pair 33 m2, hinged along the body at the sides,
    /// folding towards the back (0 deg) and spreading in plane (90 deg).</summary>
    public static List<FlapModel> DefaultFlaps(double radius = 4.5)
    {
        var list = new List<FlapModel>();
        foreach (var (x, chord, area, fore) in new[] { (17.0, 3.2, 29.0, 1.0), (-20.0, 3.7, 33.0, -1.0) })
        {
            foreach (double side in new[] { 1.0, -1.0 })
            {
                var f = new FlapModel { Area = area, Lo = 0, Hi = 90, Fore = fore };
                var angs = new List<double>();
                var cs = new List<Vec3>();
                var ns = new List<Vec3>();
                for (int k = 0; k <= 6; k++)
                {
                    double a = 15 * k * MathUtil.Deg2Rad;
                    Vec3 hinge = new(x, side * radius, 0);
                    Vec3 d = new(0, side * System.Math.Sin(a), -System.Math.Cos(a));
                    Vec3 n = new(0, side * System.Math.Cos(a), System.Math.Sin(a));
                    angs.Add(15 * k);
                    cs.Add(hinge + d * (chord / 2));
                    ns.Add(n);
                }
                f.Angles = angs.ToArray();
                f.Centers = cs.ToArray();
                f.Normals = ns.ToArray();
                list.Add(f);
            }
        }
        return list;
    }
}

/// <summary>Closed loop: <see cref="LandingGuidance"/> in belly-flop mode + a host that turns its attitude commands
/// into flap angles and gimbal like the game's STARSHIP module does.</summary>
public sealed class StarshipSimulation
{
    public PlanetModel Planet { get; }
    public StarshipSimVehicle Vehicle { get; }
    public LandingGuidance Guidance { get; }
    public Vec3 SiteEpoch0 { get; }
    public double Time { get; private set; }
    public double Dt { get; set; } = 0.02;
    public System.Action<string>? Debug { get; set; }
    public TextWriter? Telemetry { get; set; }
    public double TelemetryInterval { get; set; } = 1.0;
    public double MaxAttitudeErrorDeg { get; private set; }
    public double MaxBellyErrorDeg { get; private set; }

    /// <summary>Attitude loop of the host (natural frequency rad/s, damping).</summary>
    public double Wn = 1.0, Zeta = 0.9;
    public double MaxRate = 20 * MathUtil.Deg2Rad;   // turn-rate limit of the attitude controller (rad/s)

    private Vec3 _lastNonGrav = new(double.NaN, double.NaN, double.NaN);

    public StarshipSimulation(PlanetModel planet, StarshipSimVehicle v, Vec3 siteEpoch0, LandingSettings settings)
    {
        Planet = planet;
        Vehicle = v;
        SiteEpoch0 = siteEpoch0;
        Guidance = new LandingGuidance(settings);
        if (v.Flaps.Count == 0) v.Flaps = StarshipSimVehicle.DefaultFlaps(v.Diameter / 2);
        if (v.FlapAngles.Length != v.Flaps.Count)
        {
            v.FlapAngles = new double[v.Flaps.Count];
            System.Array.Fill(v.FlapAngles, 50.0);
        }
    }

    public Vec3 SiteNow => Planet.FromEpoch(SiteEpoch0, Time);

    private double ThrustAt(double alt)
    {
        double rho0 = Planet.DensityAt(0), rho = Planet.DensityAt(alt);
        double f = rho0 > 0 ? rho / rho0 : 0;
        return Vehicle.MaxThrustVacuum + (Vehicle.MaxThrustSeaLevel - Vehicle.MaxThrustVacuum) * f;
    }

    public VehicleState Measure()
    {
        var v = Vehicle;
        double alt = v.Position.Length - Planet.Radius;
        Vec3 air = v.Velocity - Planet.SurfaceVelocity(v.Position);
        Vec3 dirB = air.LengthSquared > 1 ? v.Attitude.TransposeTimes(air.Normalized()) : -Vec3.UnitX;
        return new VehicleState
        {
            Time = Time,
            Position = v.Position,
            Velocity = v.Velocity,
            Mass = v.Mass,
            MaxThrust = v.Propellant > 0 ? ThrustAt(alt) : 0,
            MinThrottle = v.MinThrottle,
            MassFlowMax = v.MassFlowMax,
            PropellantMass = v.Propellant,
            ThrustAxis = v.Attitude.C0,
            AttitudeAccel = 1.5,
            MeasuredAccel = _lastNonGrav,
            CurrentThrottle = v.EngineOn ? v.Throttle : 0,
            RadarAltitude = alt - Planet.TerrainAt(Planet.ToEpoch(v.Position.Normalized(), Time)),
            BottomOffset = -v.EngineX,
            Contact = false,
            EngineThrusting = v.EngineOn && v.Throttle > 0,
            RcsLateralAccel = RcsLateralAccel,
            BallisticPrior = v.KsaCdA(Vec3.UnitZ) / v.Mass,       // like the game: belly-on drag, whatever it points at
        };
    }

    /// <summary>RCS translation acceleration (m/s2, 0 = none); the jets push along GuidanceCommand.Translate.</summary>
    public double RcsLateralAccel { get; set; }

    /// <summary>No RCS torque for a belly-first ship above this dynamic pressure (Pa); 0 = always available.</summary>
    public double RcsOffAboveQ { get; set; }

    /// <summary>Hull lift (cross-flow normal force, <see cref="HullModel"/>) as in the game with Starship.HullLift; 0 = off
    /// (KSA's own aero: no body lift).</summary>
    public double HullLiftScale { get; set; }

    /// <summary>What the guidance believes of the hull lift relative to the real one (robustness tests).</summary>
    public double HullLiftModelError { get; set; } = 1;

    /// <summary>Real drag relative to the measured KSA curve (robustness tests: it varied 15-20 % between flights).</summary>
    public double DragError { get; set; } = 1;

    /// <summary>The RCS cannot push against the velocity (the game's the old ship parts ship in its entry attitude: 6 trims, only the
    /// forward ones fired).</summary>
    public bool RcsForwardOnly { get; set; } = true;

    private HullModel Hull => new(Vec3.UnitX, Vehicle.Length, Vehicle.Diameter, HullLiftScale);
    private bool _flapsOnly;

    /// <summary>A velocity kick (inertial, m/s) given once when this returns non-zero: the game's attitude turn above the
    /// air pushed the ship by unbalanced jets.</summary>
    public System.Func<StarshipSimulation, Vec3>? Kick { get; set; }

    /// <summary>Predicted miss when the landing burn was lit (before any walking): the entry's own precision.</summary>
    public double MissAtIgnition { get; private set; } = double.NaN;
    private bool _kicked;
    private Vec3 _rcsAccel;

    public SimResult Run(double maxTime = 600)
    {
        var result = new SimResult();
        var v = Vehicle;
        double startProp = v.Propellant;
        if (HullLiftScale > 0)
        {
            var hull = Hull;
            double cda90 = v.KsaCdA(Vec3.UnitZ);
            double believed = HullLiftModelError;
            Guidance.HullLiftOverDrag = (aoa, speed) => believed * StarshipAero.HullLiftOverDrag(hull, cda90, aoa, speed);
        }
        Guidance.Start(Measure(), Planet, SiteNow);
        double nextTel = 0;
        Telemetry?.WriteLine("t,phase,alt,v_up,v_lat,miss,throttle,aoa,att_err,belly_err,flaps,status,along,cross,aero_cmd,aero_ach,aero_auth");
        while (Time < maxTime)
        {
            var st = Measure();
            var cmd = Guidance.Step(st, Planet, SiteNow);
            if (double.IsNaN(MissAtIgnition) && Guidance.Phase == LandingPhase.LandingBurn) MissAtIgnition = Guidance.Diag.Miss;
            result.Events.AddRange(Guidance.Events.Drain());
            if (Guidance.Phase is LandingPhase.Landed or LandingPhase.Aborted) break;
            Host(cmd, out double attErr, out double bellyErr);
            _rcsAccel = RcsLateralAccel > 0 && cmd.Translate.LengthSquared > 1e-6 ? cmd.Translate.Normalized() * RcsLateralAccel : Vec3.Zero;
            // as the game's the old ship parts ship in its entry attitude: no jets push it backwards along its path
            if (RcsForwardOnly && _rcsAccel.LengthSquared > 0 && Vec3.Dot(_rcsAccel, Vehicle.Velocity) < 0) _rcsAccel = Vec3.Zero;
            if (!_kicked && Kick != null)
            {
                Vec3 kv = Kick(this);
                if (kv.LengthSquared > 0) { v.Velocity += kv; _kicked = true; }
            }
            if (Time > 5)
            {
                MaxAttitudeErrorDeg = System.Math.Max(MaxAttitudeErrorDeg, attErr);
                // belly error where it matters: with real dynamic pressure (in vacuum it is only a slow RCS turn)
                Vec3 airNow = v.Velocity - Planet.SurfaceVelocity(v.Position);
                double qNow = 0.5 * Planet.DensityAt(v.Position.Length - Planet.Radius) * airNow.LengthSquared;
                if (cmd.Belly.LengthSquared > 0.5 && qNow > 100) MaxBellyErrorDeg = System.Math.Max(MaxBellyErrorDeg, bellyErr);
            }
            bool contact = Step(out Vec3 cv);
            if (Recorder != null) Record(cmd);
            if (Telemetry != null && Time >= nextTel)
            {
                nextTel = Time + TelemetryInterval;
                var d = Guidance.Diag;
                Vec3 up = v.Position.Normalized();
                Vec3 air = v.Velocity - Planet.SurfaceVelocity(v.Position);
                double aoa = air.Length > 1 ? Vec3.Angle(v.Attitude.C0, air) * MathUtil.Rad2Deg : 0;
                Telemetry.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:0.0},{1},{2:0},{3:0.0},{4:0.0},{5:0},{6:0.00},{7:0},{8:0.0},{9:0.0},{10},\"{11}\"",
                    Time, Guidance.Phase, v.Position.Length - Planet.Radius, Vec3.Dot(air, up), air.RejectFrom(up).Length, d.Miss,
                    v.EngineOn ? v.Throttle : 0, aoa, attErr, bellyErr, string.Join("/", System.Array.ConvertAll(v.FlapAngles, a => a.ToString("0", CultureInfo.InvariantCulture))), d.Status)
                    + string.Format(CultureInfo.InvariantCulture, ",{0:0},{1:0},{2:0.000},{3:0.000},{4:0.000}", d.MissAlongTrack, d.MissCrossTrack, d.AeroCommand, d.AeroAchieved, Guidance.AeroAuthority));
            }
            if (contact)
            {
                Vec3 up = SiteNow.Normalized();
                result.Touchdown = true;
                result.TouchdownVerticalSpeed = -Vec3.Dot(cv, up);
                result.TouchdownLateralSpeed = cv.RejectFrom(up).Length;
                result.Miss = (v.Position - SiteNow).RejectFrom(up).Length;
                result.TiltAtTouchdownDeg = Vec3.Angle(v.Attitude.C0, v.Position.Normalized()) * MathUtil.Rad2Deg;
                result.Landed = result.TouchdownVerticalSpeed < 4 && result.TouchdownLateralSpeed < 2.5 && result.TiltAtTouchdownDeg < 12;
                if (!result.Landed) result.FailureReason = "hard or tilted touchdown";
                break;
            }
        }
        if (!result.Touchdown && result.FailureReason == null) result.FailureReason = "timeout";
        result.Time = Time;
        result.PropellantUsed = startProp - v.Propellant;
        result.PropellantLeft = v.Propellant;
        result.FinalPhase = Guidance.Phase;
        return result;
    }

    /// <summary>The host: attitude target from the command, PD torque, flaps + gimbal + RCS; engine throttle.</summary>
    private void Host(in GuidanceCommand cmd, out double attErrDeg, out double bellyErrDeg)
    {
        var v = Vehicle;
        double alt = v.Position.Length - Planet.Radius;
        double rho = Planet.DensityAt(alt);
        Vec3 air = v.Velocity - Planet.SurfaceVelocity(v.Position);
        Vec3 airBody = -v.Attitude.TransposeTimes(air);
        attErrDeg = 0;
        bellyErrDeg = 0;
        Vec3 torqueWanted = Vec3.Zero;
        bool belly = cmd.Belly.LengthSquared > 0.5;
        if (cmd.HoldAttitude && cmd.Direction.LengthSquared > 0.5)
        {
            // belly given: full attitude; otherwise nose only, keeping the belly where it is (least rotation)
            Vec3 noseW = cmd.Direction, bellyW = cmd.Belly;
            if (belly && rho > 0)
            {
                // glide: tilt the belly for the lateral acceleration the guidance asks, publish the authority
                // authority from the flaps at their trim, NOT their current angles: the current ones move with the
                // command this very tick (algebraic loop: tilt -> flaps -> force -> tilt, period-2 flap wobble)
                var trimAngles = new double[v.Flaps.Count];
                System.Array.Fill(trimAngles, 50.0);
                double auth;
                (noseW, bellyW, auth) = FlapControl.SteerBellyModel(noseW, bellyW, cmd.AeroAccel, air, v.Flaps, trimAngles, rho, v.Mass, Vec3.UnitX, Vec3.UnitZ,
                    maxTiltDeg: Hull.Valid ? Guidance.Settings.HullGlideMaxTiltDeg : 25,
                    bankOnly: air.Length > Guidance.Settings.BellyAoAHighSpeed, up: v.Position.Normalized(), hull: Hull);
                Guidance.AeroSteeringAvailable = true;
                Guidance.AeroAuthority = auth;
            }
            else
            {
                Guidance.AeroSteeringAvailable = false;
            }
            Mat3 desired = belly ? Mat3.FromTwoVectors(Vec3.UnitX, Vec3.UnitZ, noseW, bellyW)
                : FlapControl.LeastRotation(v.Attitude, cmd.Direction);
            if (belly)
            {
                if (_hasLastDesired) desired = FlapControl.RateLimit(_lastDesired, desired, 6 * MathUtil.Deg2Rad * Dt);
                _lastDesired = desired;
                _hasLastDesired = true;
            }
            else _hasLastDesired = false;
            torqueWanted = FlapControl.AttitudeTorque(v.Attitude, desired, v.Omega, v.Inertia, Wn, Zeta, maxRate: MaxRate);
            attErrDeg = Vec3.Angle(v.Attitude.C0, cmd.Direction) * MathUtil.Rad2Deg;
            if (belly) bellyErrDeg = Vec3.Angle(v.Attitude.C2, cmd.Belly) * MathUtil.Rad2Deg;
        }
        // gimbal takes what it can while thrusting (torque = r x F, engine at EngineX on the X axis)
        double thrust = v.EngineOn ? ThrustAt(alt) * v.Throttle : 0;
        Vec3 gimbalWanted = Vec3.Zero;
        if (thrust > 0)
        {
            double lever = -v.EngineX;
            // thrust tilted by (gy, gz): F = T (1, -gy?, ...) small angles: F_y = T*gz_y, torque_z = -lever*F_y ...
            // engine at (EngineX, 0, 0) = (-lever, 0, 0), F = T (1, gy, gz): torque = (0, lever T gz, -lever T gy)
            double gy = System.Math.Clamp(-torqueWanted.Z / (thrust * lever), -v.GimbalMaxRad, v.GimbalMaxRad);
            double gz = System.Math.Clamp(torqueWanted.Y / (thrust * lever), -v.GimbalMaxRad, v.GimbalMaxRad);
            gimbalWanted = new Vec3(0, gy, gz);
            Vec3 tg = GimbalTorque(new Vec3(0, gy, gz), thrust);
            torqueWanted -= new Vec3(0, tg.Y, tg.Z);
        }
        Vec3 dg = gimbalWanted - v.Gimbal;
        double maxDg = v.GimbalRate * Dt;
        if (dg.Length > maxDg) dg = dg.Normalized() * maxDg;
        v.Gimbal += dg;

        // flaps: trim by phase (the old ship parts: belly 50 deg; flip: fore 0 / aft 90; landing: 90 all), then allocation
        if (belly || thrust <= 0) _flipDone = false;
        else if (attErrDeg <= 20 + 2 * v.Omega.Length * MathUtil.Rad2Deg) _flipDone = true;
        bool flipping = thrust > 0 && !_flipDone && attErrDeg > 20;   // as the game: the flip trim only once
        var trim = new double[v.Flaps.Count];
        for (int i = 0; i < trim.Length; i++)
            trim[i] = belly ? 50 : flipping ? (v.Flaps[i].Fore > 0 ? 0 : 90) : 90;
        bool poweredUpright = thrust > 0 && attErrDeg <= 10 && v.Omega.Length < 3 * MathUtil.Deg2Rad;   // as the game
        double[] want = rho > 0 && !poweredUpright ? FlapControl.Allocate(v.Flaps, trim, torqueWanted, airBody, v.Omega, rho, v.FlapAngles) : trim;
        if (rho > 0 && airBody.Length > 5) AirTime += Dt;
        Debug?.Invoke(string.Format(CultureInfo.InvariantCulture, "t {0:0.00} torque {1:0} {2:0} {3:0} kNm omega {4:0.000} {5:0.000} {6:0.000} want {7} have {8}", Time,
            torqueWanted.X / 1000, torqueWanted.Y / 1000, torqueWanted.Z / 1000, v.Omega.X, v.Omega.Y, v.Omega.Z,
            string.Join("/", System.Array.ConvertAll(want, a => a.ToString("0", CultureInfo.InvariantCulture))),
            string.Join("/", System.Array.ConvertAll(v.FlapAngles, a => a.ToString("0", CultureInfo.InvariantCulture))))
            + string.Format(CultureInfo.InvariantCulture, " | auth {0:0.00} cmd {1:0.00} eff {2:0.00} active {3} reach {4:0} miss {5:0}", Guidance.AeroAuthority, Guidance.Diag.AeroCommand, Guidance.Diag.AeroEfficiency, Guidance.AeroSteeringActive, Guidance.Diag.GlideReach, Guidance.Diag.Miss));
        if (FlapReversals.Length != want.Length)
        {
            FlapReversals = new int[want.Length];
            _flapDir = new int[want.Length];
        }
        for (int i = 0; i < want.Length; i++)
        {
            double d = System.Math.Clamp(want[i] - v.FlapAngles[i], -v.FlapRate * Dt, v.FlapRate * Dt);
            v.FlapAngles[i] += d;
            // wobble meter: a flap that keeps reversing (the pilot's "the right flap goes crazy")
            if (System.Math.Abs(d) > 0.05 * v.FlapRate * Dt)
            {
                int dir = System.Math.Sign(d);
                if (_flapDir[i] != 0 && dir != _flapDir[i] && rho > 0) FlapReversals[i]++;
                _flapDir[i] = dir;
            }
        }
        _rcs = new Vec3(System.Math.Clamp(torqueWanted.X, -v.RcsTorque, v.RcsTorque),
            System.Math.Clamp(torqueWanted.Y, -v.RcsTorque, v.RcsTorque), System.Math.Clamp(torqueWanted.Z, -v.RcsTorque, v.RcsTorque));
        // as the game with RcsOffAboveQ: in thick enough air the flaps alone hold the belly attitude (KSA's own attitude
        // control fired the jets at 20-110 kg/s through the entry: 18-25 t, and an unknown push)
        double qHost = 0.5 * rho * air.LengthSquared;
        if (!belly || thrust > 0 || RcsOffAboveQ <= 0 || attErrDeg > 15) _flapsOnly = false;
        else if (qHost > RcsOffAboveQ && attErrDeg < 8) _flapsOnly = true;
        else if (qHost < 0.7 * RcsOffAboveQ) _flapsOnly = false;
        if (_flapsOnly) _rcs = Vec3.Zero;

        bool on = cmd.EngineOn && v.Propellant > 0;
        double target = on ? MathUtil.Clamp(cmd.Throttle, v.MinThrottle, 1) : 0;
        if (on && !v.EngineOn) v.Throttle = v.MinThrottle;
        if (on)
        {
            v.EngineOn = true;
            v.Throttle += (target - v.Throttle) * (Dt / (v.ThrottleTau + Dt));
        }
        else if (v.EngineOn)
        {
            v.Throttle -= v.Throttle * (Dt / (v.ThrottleTau + Dt));
            if (v.Throttle < 0.02) { v.EngineOn = false; v.Throttle = 0; }
        }
    }

    private Vec3 _rcs;
    private Mat3 _lastDesired;
    private bool _hasLastDesired;
    private bool _flipDone;

    /// <summary>Optional flight recording in the in-game FlightRecorder CSV format (tools/flight_analysis.py).</summary>
    public TextWriter? Recorder { get; set; }
    private double _recNext = double.NegativeInfinity, _recT = double.NaN;
    private Vec3 _recV;

    private static readonly string RecHeader = "t,driver,phase,alt,radar,mass,prop,rx,ry,rz,vx,vy,vz,vrx,vry,vrz,qw,qx,qy,qz,wx,wy,wz,"
        + "rho,q,airspeed,aoa,sideslip,bank,ax,ay,az,abx,aby,abz,nosex,nosey,nosez,bellyx,bellyy,bellyz,throttle,engine_on,max_thrust,"
        + "cmd_dirx,cmd_diry,cmd_dirz,cmd_bellyx,cmd_bellyy,cmd_bellyz,cmd_throttle,cmd_engine,cmd_aerox,cmd_aeroy,cmd_aeroz,"
        + "sitex,sitey,sitez,miss,miss_along,miss_cross,impact_t,belly_aoa_cmd,glide_reach,aero_auth,stop_height,com_x,com_y,com_z,box_x,box_y,box_z";

    private void Record(in GuidanceCommand cmd)
    {
        if (Time < _recNext) return;
        var v = Vehicle;
        if (double.IsNaN(_recT))
        {
            var h = new System.Text.StringBuilder(RecHeader);
            for (int i = 0; i < v.Flaps.Count; i++) h.Append(",flap").Append(i).Append("_cmd");
            Recorder!.WriteLine(h.ToString());
        }
        Vec3 aNg = double.IsFinite(_recT) && Time > _recT ? (v.Velocity - _recV) / (Time - _recT) - Planet.Gravity(v.Position) : new Vec3(double.NaN, double.NaN, double.NaN);
        _recT = Time;
        _recV = v.Velocity;
        _recNext = Time + 0.1;
        double alt = v.Position.Length - Planet.Radius;
        Vec3 vr = v.Velocity - Planet.SurfaceVelocity(v.Position);
        double rho = Planet.DensityAt(alt), sp = vr.Length;
        Vec3 nose = v.Attitude.C0, belly = v.Attitude.C2;
        double aoa = sp > 1 ? Vec3.Angle(nose, vr) * MathUtil.Rad2Deg : double.NaN;
        double bank = double.NaN, beta = double.NaN;
        if (sp > 1)
        {
            Vec3 u = vr / sp, side = Vec3.Cross(belly, nose).Normalized();
            beta = System.Math.Asin(System.Math.Clamp(Vec3.Dot(u, side), -1, 1)) * MathUtil.Rad2Deg;
            Vec3 lift0 = v.Position.Normalized().RejectFrom(u), ba = (-belly).RejectFrom(u);
            if (ba.LengthSquared > 1e-6 && lift0.LengthSquared > 1e-6)
                bank = Vec3.Angle(ba.Normalized(), lift0.Normalized()) * MathUtil.Rad2Deg * System.Math.Sign(Vec3.Dot(Vec3.Cross(lift0, ba), u));
        }
        var d = Guidance.Diag;
        Vec3 site = SiteNow;
        var sb = new System.Text.StringBuilder(600);
        void N(double x) { sb.Append(','); if (double.IsFinite(x)) sb.Append(x.ToString("R", CultureInfo.InvariantCulture)); }
        void V3(Vec3 x) { N(x.X); N(x.Y); N(x.Z); }
        var qt = QuatOf(v.Attitude);
        sb.Append(Time.ToString("R", CultureInfo.InvariantCulture)).Append(",Landing,").Append(Guidance.Phase);
        N(alt); N(alt); N(v.Mass); N(v.Propellant);
        V3(v.Position); V3(v.Velocity); V3(vr);
        N(qt.w); N(qt.x); N(qt.y); N(qt.z); V3(v.Omega);
        N(rho); N(0.5 * rho * sp * sp); N(sp); N(aoa); N(beta); N(bank);
        V3(aNg); V3(aNg.IsFinite ? v.Attitude.TransposeTimes(aNg) : aNg);
        V3(nose); V3(belly);
        N(v.EngineOn ? v.Throttle : 0); N(v.EngineOn ? 1 : 0); N(v.MaxThrustSeaLevel);
        V3(cmd.Direction); V3(cmd.Belly); N(cmd.Throttle); N(cmd.EngineOn ? 1 : 0); V3(cmd.AeroAccel);
        V3(site); N(d.Miss); N(d.MissAlongTrack); N(d.MissCrossTrack); N(d.HasImpact ? d.ImpactTime : double.NaN);
        N(d.BellyAoA); N(d.GlideReach); N(Guidance.AeroAuthority); N(d.PredictedStopHeight);
        N(0); N(0); N(0); N(v.Length / 2); N(v.BoxWidthY / 2); N(v.Diameter / 2);
        for (int i = 0; i < v.FlapAngles.Length; i++) N(v.FlapAngles[i]);
        Recorder!.WriteLine(sb.ToString());
    }

    private static (double w, double x, double y, double z) QuatOf(Mat3 m)
    {
        double m00 = m.C0.X, m11 = m.C1.Y, m22 = m.C2.Z, tr = m00 + m11 + m22;
        double w, x, y, z;
        if (tr > 0)
        {
            double s = System.Math.Sqrt(tr + 1) * 2;
            w = 0.25 * s; x = (m.C1.Z - m.C2.Y) / s; y = (m.C2.X - m.C0.Z) / s; z = (m.C0.Y - m.C1.X) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = System.Math.Sqrt(1 + m00 - m11 - m22) * 2;
            w = (m.C1.Z - m.C2.Y) / s; x = 0.25 * s; y = (m.C1.X + m.C0.Y) / s; z = (m.C2.X + m.C0.Z) / s;
        }
        else if (m11 > m22)
        {
            double s = System.Math.Sqrt(1 + m11 - m00 - m22) * 2;
            w = (m.C2.X - m.C0.Z) / s; x = (m.C1.X + m.C0.Y) / s; y = 0.25 * s; z = (m.C2.Y + m.C1.Z) / s;
        }
        else
        {
            double s = System.Math.Sqrt(1 + m22 - m00 - m11) * 2;
            w = (m.C0.Y - m.C1.X) / s; x = (m.C2.X + m.C0.Z) / s; y = (m.C2.Y + m.C1.Z) / s; z = 0.25 * s;
        }
        return (w, x, y, z);
    }
    private int[] _flapDir = System.Array.Empty<int>();

    /// <summary>Direction reversals of each flap while in the air (chatter / wobble).</summary>
    public int[] FlapReversals { get; private set; } = System.Array.Empty<int>();

    /// <summary>Time spent in the air with flaps active (s), to turn reversals into a rate.</summary>
    public double AirTime { get; private set; }

    private Vec3 GimbalTorque(Vec3 g, double thrust)
    {
        // thrust direction in body: X tilted by gy towards +Y and gz towards +Z, applied at (EngineX, 0, 0)
        Vec3 f = new Vec3(1, g.Y, g.Z).Normalized() * thrust;
        return Vec3.Cross(new Vec3(Vehicle.EngineX, 0, 0), f);
    }

    /// <summary>Semi-implicit Euler with small steps (rotation needs it anyway). Returns true on ground contact.</summary>
    public bool Step(out Vec3 contactVelocity)
    {
        var v = Vehicle;
        contactVelocity = Vec3.Zero;
        double alt = v.Position.Length - Planet.Radius;
        double rho = Planet.DensityAt(alt);
        Vec3 air = v.Velocity - Planet.SurfaceVelocity(v.Position);
        Vec3 airBody = -v.Attitude.TransposeTimes(air);
        Vec3 forceB = Vec3.Zero, torqueB = _rcs;
        // KSA drag at the CoM, along the air velocity
        if (rho > 0 && air.Length > 0.1)
        {
            double q = 0.5 * rho * air.LengthSquared;
            Vec3 airDirB = v.Attitude.TransposeTimes(air.Normalized());
            double cda = v.KsaCdA(airDirB);
            // belly first: the drag-against-angle curve measured in KSA (peak ~67 deg), not the box's projection
            double aoaB = System.Math.Acos(System.Math.Clamp(airDirB.X, -1, 1)) * MathUtil.Rad2Deg;
            if (aoaB > 20 && aoaB < 110) cda = v.KsaCdA(Vec3.UnitZ) * StarshipAero.BellyDrag(aoaB);
            forceB += -v.Attitude.TransposeTimes(air.Normalized()) * (q * cda * DragError);
            // KSA rotation damping: 0.1 * surface * 0.5 rho (|w| R)^2 against w
            double R = 0.5 * System.Math.Sqrt(v.Length * v.Length + v.BoxWidthY * v.BoxWidthY + v.Diameter * v.Diameter);
            double surface = 2 * (System.Math.PI / 4 * v.BoxWidthY * v.Diameter + v.Length * v.Diameter + v.Length * v.BoxWidthY);
            double wr = v.Omega.Length * R;
            if (v.Omega.LengthSquared > 1e-12) torqueB -= v.Omega.Normalized() * (0.1 * surface * 0.5 * rho * wr * wr);
            FlapControl.Total(v.Flaps, v.FlapAngles, airBody, v.Omega, rho, out Vec3 ff, out Vec3 ft);
            forceB += ff + Hull.Force(airBody, rho);
            torqueB += ft;
        }
        double thrust = v.EngineOn && v.Propellant > 0 ? ThrustAt(alt) * v.Throttle : 0;
        if (thrust > 0)
        {
            Vec3 f = new Vec3(1, v.Gimbal.Y, v.Gimbal.Z).Normalized() * thrust;
            forceB += f;
            torqueB += Vec3.Cross(new Vec3(v.EngineX, 0, 0), f);
            v.Mass = System.Math.Max(v.Mass - v.MassFlowMax * v.Throttle * Dt, v.DryMass);
        }
        Vec3 aNonGrav = v.Attitude * forceB / v.Mass;
        _lastNonGrav = _lastNonGrav.IsFinite ? MathUtil.LowPass(_lastNonGrav, aNonGrav, Dt, 0.15) : aNonGrav;
        v.Velocity += (Planet.Gravity(v.Position) + aNonGrav + _rcsAccel) * Dt;
        v.Position += v.Velocity * Dt;
        // Euler's rotation equation, diagonal inertia
        Vec3 I = v.Inertia;
        Vec3 w = v.Omega;
        Vec3 Iw = new(I.X * w.X, I.Y * w.Y, I.Z * w.Z);
        Vec3 dw = torqueB - Vec3.Cross(w, Iw);
        v.Omega = w + new Vec3(dw.X / I.X, dw.Y / I.Y, dw.Z / I.Z) * Dt;
        double ang = v.Omega.Length * Dt;
        if (ang > 1e-12) v.Attitude = (v.Attitude * Mat3.AxisAngle(v.Omega.Normalized(), ang)).Orthonormalized();
        Time += Dt;
        double terrain = Planet.TerrainAt(Planet.ToEpoch(v.Position.Normalized(), Time));
        // lowest point: the tail (engines) or, lying flat, the side
        Vec3 up = v.Position.Normalized();
        double tail = Vec3.Dot(v.Attitude * new Vec3(v.EngineX, 0, 0), up);
        double low = System.Math.Min(tail, -v.Diameter / 2);
        if (v.Position.Length - Planet.Radius - terrain + low <= 0)
        {
            contactVelocity = v.Velocity - Planet.SurfaceVelocity(v.Position);
            return true;
        }
        return false;
    }
}
