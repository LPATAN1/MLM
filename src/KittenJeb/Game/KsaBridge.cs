using System;
using System.Runtime.CompilerServices;
using Brutal.Numerics;
using KittenJeb.Core.Guidance;
using KittenJeb.Core.Math;
using KittenJeb.Core.Physics;
using KittenJeb.Game.Payload;
using KSA;
using KSA.Rendering.Water.Data;

namespace KittenJeb.Game;

/// <summary>
/// The single place where KSA types meet the guidance library: vector conversions, planet models and
/// vehicle state capture. Everything here uses KSA APIs found by inspecting KSA.dll v2026.9.22.
/// </summary>
internal static class KsaBridge
{
    public static Vec3 V(double3 d) => new(d.X, d.Y, d.Z);
    public static Vec3 V(float3 f) => new(f.X, f.Y, f.Z);
    public static double3 D(Vec3 v) => new(v.X, v.Y, v.Z);

    public static double Now => Universe.GetElapsedSeconds();

    // --------------------------------------------------------------------------------------------
    // Planet
    // --------------------------------------------------------------------------------------------

    private static readonly ConditionalWeakTable<object, PlanetModel> PlanetCache = new();

    /// <summary>
    /// Guidance model of a body. The terrain callback answers for directions in the body's CCI frame at the
    /// moment of the call, which is the "epoch" frame the predictor uses (predictions run synchronously).
    /// </summary>
    public static PlanetModel Planet(IParentBody body)
    {
        return PlanetCache.GetValue(body, b => BuildPlanet((IParentBody)b));
    }

    private static PlanetModel BuildPlanet(IParentBody body)
    {
        // KSA 6067: the built atmosphere (layered temperature profile) replaced the scale-height reference
        PhysicalAtmosphere? atmo = body.GetPhysicalAtmosphere();
        double atmoHeight = atmo != null ? atmo.Height : 0;
        OceanReference? ocean = body.GetOceanReference();
        double oceanLevel = ocean != null ? (double)ocean.Level : double.NegativeInfinity;
        Celestial? celestial = body as Celestial;
        double maxTerrain = System.Math.Max(body.MaxTerrainRadius - body.MeanRadius, 0);
        if (ocean != null) maxTerrain = System.Math.Max(maxTerrain, oceanLevel);

        Func<Vec3, double>? terrain = null;
        if (celestial != null)
        {
            terrain = dirCci =>
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                double h = celestial.GetTerrainHeightFromDirCci(D(dirCci), accurate: false);
                TerrainCalls++; TerrainTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                return System.Math.Max(h, oceanLevel);
            };
        }

        return new PlanetModel
        {
            Mu = body.Mu,
            Radius = body.MeanRadius,
            RotationRate = body.GetAngularVelocity(),
            AtmosphereHeight = atmoHeight,
            MaxTerrainHeight = maxTerrain,
            Density = atmo != null ? h =>
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                double d = atmo.ComputeDensityAtAltitude(h);
                DensityCalls++; DensityTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                return d;
            } : _ => 0,
            TerrainHeight = terrain,
        };
    }

    public static double TerrainHeight(IParentBody body, Vec3 dirCci)
    {
        var p = Planet(body);
        return p.TerrainHeight?.Invoke(dirCci.Normalized()) ?? 0;
    }

    /// <summary>Terrain height (m over the mean radius) at a latitude/longitude, KSA's accurate sampling - the detail the
    /// ground collision has, not the smooth one the trajectory predictions use (the HLS hazard detection, 10-25).</summary>
    public static double TerrainHeightAccurate(IParentBody body, double latDeg, double lonDeg)
    {
        if (body is not Celestial c) return 0;
        Vec3 dirCcf = Geo.DirectionFromLatLon(latDeg, lonDeg);
        Vec3 dirCci = V(D(dirCcf).Transform(body.GetCcf2Cci())).Normalized();
        return c.GetTerrainHeightFromDirCci(D(dirCci), accurate: true);
    }

    /// <summary>The ground itself, below the sea too (m over the mean radius).</summary>
    public static double Ground(IParentBody body, Vec3 dirCci, bool accurate) => body is Celestial c ? c.GetTerrainHeightFromDirCci(D(dirCci.Normalized()), accurate) : 0;

    /// <summary>Surface point (CCI, now) of a latitude/longitude on a body, at terrain height.</summary>
    public static Vec3 SiteFromLatLon(IParentBody body, double latDeg, double lonDeg)
    {
        Vec3 dirCcf = Geo.DirectionFromLatLon(latDeg, lonDeg);
        Vec3 dirCci = V(D(dirCcf).Transform(body.GetCcf2Cci())).Normalized();
        double h = TerrainHeight(body, dirCci);
        return dirCci * (body.MeanRadius + h);
    }

    /// <summary>
    /// Point of <paramref name="body"/>'s surface under the mouse cursor (hovered viewport): the cursor ray is
    /// intersected with the body, refined against the terrain height. False when the cursor misses the body.
    /// </summary>
    public static bool PickSurface(IParentBody body, out double latDeg, out double lonDeg)
    {
        latDeg = lonDeg = 0;
        try
        {
            IGameViewport vp = Program.HoveredViewport;
            Camera cam = vp.GetCamera();
            Ray ray = Cursor.GetEgoRay(vp);
            if (body is not IPosition pos) return false;
            double3 centerEgo = cam.GetPositionEgo(pos);
            double3 d = ray.Direction;
            double dl = System.Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
            if (dl < 1e-12) return false;
            d = new double3(d.X / dl, d.Y / dl, d.Z / dl);
            doubleQuat cce2cci = body.GetCce2Cci();
            double radius = body.MeanRadius;
            for (int iter = 0; iter < 4; iter++)
            {
                double3 oc = ray.Origin - centerEgo;
                double b = oc.X * d.X + oc.Y * d.Y + oc.Z * d.Z;
                double c = oc.X * oc.X + oc.Y * oc.Y + oc.Z * oc.Z - radius * radius;
                double disc = b * b - c;
                if (disc < 0) return false;
                double t = -b - System.Math.Sqrt(disc);
                if (t < 0) t = -b + System.Math.Sqrt(disc);
                if (t < 0) return false;
                double3 hitRel = oc + d * t;                       // ecliptic axes, relative to the body centre
                Vec3 hitCci = V(hitRel.Transform(cce2cci));
                (latDeg, lonDeg) = LatLonOf(body, hitCci);
                radius = SiteFromLatLon(body, latDeg, lonDeg).Length;  // terrain at that point
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static (double lat, double lon) LatLonOf(IParentBody body, Vec3 posCci)
    {
        Vec3 ccf = V(D(posCci).Transform(body.GetCci2Ccf()));
        return Geo.LatLonFromDirection(ccf);
    }

    // --------------------------------------------------------------------------------------------
    // Vehicle state
    // --------------------------------------------------------------------------------------------

    /// <summary>Per-vehicle memory needed to derive measured acceleration.</summary>
    internal sealed class Memory
    {
        public double LastTime = double.NaN;
        public Vec3 LastVelocity;
        public Vec3 FilteredAccel = new(double.NaN, double.NaN, double.NaN);
        public double CommandedThrottle;
        public double Bottom;
        public double BottomAt = double.NaN;
        /// <summary>Structural safety: fraction of full thrust allowed (1 = none), feedback trim, KSA g limit.</summary>
        public double ThrustCap = 1;
        public double GTrim = 1;
        public double GLimit;
        public double PeakG;
    }

    /// <summary>
    /// KSA's structural g limit of a vehicle (VehicleStructuralLimits.EffectiveMaxGLoad: 50 g for small craft, down to
    /// 5 g for big ones - 50 * 5 m / bounding-sphere radius). Beyond it the vehicle is destroyed ("excessive G force").
    /// It counts every non-gravitational acceleration: thrust plus aerodynamic drag.
    /// </summary>
    public static double StructuralGLimit(Vehicle vehicle)
    {
        try
        {
            return VehicleStructuralLimits.EffectiveMaxGLoad(vehicle.Props.ComputeBoundingSphereRadiusAsmb());
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Fraction of full thrust the engines may give without breaking the vehicle: safety margin x the g limit,
    /// minus the drag deceleration (it adds to the load in retro burns), trimmed down by the measured load.
    /// </summary>
    private static double ThrustCapFor(Vehicle vehicle, Memory mem, double thrust, Vec3 r, Vec3 v, double ballistic)
    {
        var cfg = Util.Config.Current.StructuralSafety;
        double gLim = StructuralGLimit(vehicle);
        mem.GLimit = gLim;
        double m = vehicle.TotalMass;
        if (!cfg.Enabled || !(gLim > 0) || !(thrust > 0) || !(m > 0)) return 1;
        const double g0 = 9.80665;
        // measured load (thrust + aero) feedback: back off quickly when close, recover slowly
        double measured = mem.FilteredAccel.IsFinite ? mem.FilteredAccel.Length : 0;
        mem.PeakG = measured / g0;
        bool contact = false;
        try { contact = vehicle.Situation.HasTerrainContact() || vehicle.Situation.HasOceanContact(); } catch { }
        if (!contact && measured > 0.97 * cfg.Margin * gLim * g0 && mem.CommandedThrottle > 0) mem.GTrim = System.Math.Max(0.5, mem.GTrim * 0.93);
        else mem.GTrim = System.Math.Min(1, mem.GTrim + 0.01);
        double capAcc = cfg.Margin * gLim * g0 * mem.GTrim;
        double aero = 0;
        try
        {
            double rho = vehicle.PhysicsEnvironment.AtmosphericDensity;
            if (rho > 0 && ballistic > 0)
            {
                Vec3 vAir = v - Planet(vehicle.Orbit.Parent).SurfaceVelocity(r);
                aero = 0.5 * rho * vAir.LengthSquared * ballistic;
            }
        }
        catch
        {
        }
        double thrustAcc = System.Math.Max(capAcc - aero, 0.05 * capAcc);
        return System.Math.Clamp(thrustAcc * m / thrust, 0.001, 1);
    }

    private static readonly ConditionalWeakTable<Vehicle, Memory> Memories = new();

    public static Memory MemoryOf(Vehicle v) => Memories.GetOrCreateValue(v);

    /// <summary>Calls into KSA's atmosphere and terrain from the predictions, and the time they took (Stopwatch ticks).</summary>
    public static long DensityCalls, DensityTicks, TerrainCalls, TerrainTicks;

    public static VehicleState Capture(Vehicle vehicle)
    {
        var mem = MemoryOf(vehicle);
        Orbit orbit = vehicle.Orbit;
        IParentBody parent = orbit.Parent;
        double t = Now;
        Vec3 r = V(orbit.StateVectors.PositionCci);
        Vec3 v = V(orbit.StateVectors.VelocityCci);

        // Measured non-gravitational acceleration from successive velocities (model free, filtered).
        if (double.IsFinite(mem.LastTime) && t > mem.LastTime + 1e-4)
        {
            double dt = t - mem.LastTime;
            Vec3 g = Planet(parent).Gravity(r);
            Vec3 a = (v - mem.LastVelocity) / dt - g;
            if (a.IsFinite && a.Length < 2000)
            {
                mem.FilteredAccel = MathUtil.LowPass(mem.FilteredAccel, a, dt, 0.15);
            }
        }
        else if (t < mem.LastTime)
        {
            mem.FilteredAccel = new Vec3(double.NaN, double.NaN, double.NaN); // time went backwards (load)
        }
        mem.LastTime = t;
        mem.LastVelocity = v;

        double pressure = vehicle.PhysicsEnvironment.AtmosphericPressure;
        var (thrust, flow) = EnginePerformance(vehicle, 1.0, pressure);
        double heldBack = HlsRing.CappedThrustMissing(vehicle);
        if (heldBack > 0 && thrust > heldBack)
        {
            flow *= (thrust - heldBack) / thrust;
            thrust -= heldBack;
        }
        double minThrottle = System.Math.Clamp(vehicle.GetMinThrottle(), 0f, 1f);
        double minFraction = minThrottle;
        if (thrust > 0 && minThrottle > 0)
        {
            // Guidance thinks in thrust fractions; the engine floor may not be linear in throttle.
            minFraction = System.Math.Clamp(EnginePerformance(vehicle, minThrottle, pressure).thrust / thrust, 0, 1);
        }

        double ballisticPrior = CurrentBallistic(vehicle, v - Planet(parent).SurfaceVelocity(r)) + FinDragPrior(vehicle);
        double cap = ThrustCapFor(vehicle, mem, thrust, r, v, ballisticPrior);
        mem.ThrustCap = cap;

        var rcs = RcsTranslation(vehicle);
        return new VehicleState
        {
            Time = t,
            Position = r,
            Velocity = v,
            Mass = vehicle.TotalMass,
            // structural safety: guidance plans with the thrust the vehicle can take, the engines never exceed it
            MaxThrust = thrust * cap,
            MinThrottle = System.Math.Min(1, minFraction / cap),
            MassFlowMax = flow * cap,
            StructuralGLimit = mem.GLimit,
            ThrustCap = cap,
            PropellantMass = vehicle.PropellantMass,
            ThrustAxis = ThrustAxis(vehicle),
            AttitudeAccel = AttitudeAuthority(vehicle, thrust > 0 ? mem.CommandedThrottle : 0),
            RcsLateralAccel = rcs.lateral,
            RcsAxialAccel = rcs.axial,
            MeasuredAccel = mem.FilteredAccel,
            CurrentThrottle = mem.CommandedThrottle,
            RadarAltitude = vehicle.GetRadarAltitude(),
            BottomOffset = BottomOffset(vehicle),
            Contact = OnGround(vehicle),
            EngineThrusting = EngineThrusting(vehicle),
            BallisticPrior = ballisticPrior,
        };
    }

    /// <summary>Metres the middle of a vehicle steered by the engines at its foot is thrown the other way per radian it leans over: inertia / (mass x arm). A Super Heavy coming home: 12 - 14 m.</summary>
    public static double SwingArm(Vehicle vehicle, double foot)
    {
        try
        {
            var I = vehicle.TotalMassPropsBody.Inertia;
            double x = I.XX, y = I.YY, z = I.ZZ, across = x + y + z - System.Math.Max(x, System.Math.Max(y, z)) - System.Math.Min(x, System.Math.Min(y, z));
            double arm = across / (vehicle.TotalMass * System.Math.Max(foot, 5));
            return arm is > 6 and < 25 ? arm : 13;
        }
        catch { return 13; }
    }

    /// <summary>
    /// Pitch/yaw angular acceleration the flight computer can command (rad/s^2): RCS plus gimbal authority at
    /// the present throttle (KSA computes both as torque / inertia). Halved: KSA's attitude controller does not
    /// use its full authority, and over-estimating agility is what makes landings wobble.
    /// </summary>
    public static double AttitudeAuthority(Vehicle vehicle, double throttle)
    {
        try
        {
            FlightComputer fc = vehicle.FlightComputer;
            float3 rcs = fc.RcsTorqueAuthority;
            float3 tvc = fc.TvcTorqueAuthorityMax;
            double r = System.Math.Min(System.Math.Abs(rcs.Y), System.Math.Abs(rcs.Z));
            double t = System.Math.Min(System.Math.Abs(tvc.Y), System.Math.Abs(tvc.Z)) * System.Math.Clamp(throttle, 0.3, 1.0);
            double a = 0.5 * (r + t);
            return double.IsFinite(a) ? a : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Translation acceleration of the RCS jets (m/s^2) from KSA's thruster authority (control frame, X = nose; each axis
    /// is already the weaker of its two directions). Lateral = the weaker of Y and Z.
    /// </summary>
    public static (double lateral, double axial) RcsTranslation(Vehicle vehicle)
    {
        try
        {
            if (vehicle.FlightComputer.RCSMode != FlightComputerRCSMode.Enabled) return (0, 0);
            if (!vehicle.Parts.States.TryGetTypeList(out ModuleStateful<ThrusterController, ThrusterControllerState, ThrusterControllerGlobalState, EmptyStruct>.StateList list))
                return (0, 0);
            float3 f = list.GlobalState.Authority.TotalForce;
            double m = vehicle.TotalMass;
            if (!(m > 0)) return (0, 0);
            double lat = System.Math.Min(System.Math.Abs(f.Y), System.Math.Abs(f.Z)) / m;
            double ax = System.Math.Abs(f.X) / m;
            return (double.IsFinite(lat) ? lat : 0, double.IsFinite(ax) ? ax : 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>RCS translation flags (bang-bang per control axis) that push along an inertial direction.</summary>
    public static ThrusterMapFlags TranslationFor(Vehicle vehicle, Vec3 dir, double deadband = 0.3)
    {
        if (dir.LengthSquared < 1e-9) return ThrusterMapFlags.None;
        doubleQuat ctrl2Cci = vehicle.GetHelm2Cci();
        Vec3 d = dir.Normalized();
        double ax = Vec3.Dot(d, V(double3.UnitX.Transform(ctrl2Cci)));
        double ay = Vec3.Dot(d, V(double3.UnitY.Transform(ctrl2Cci)));
        double az = Vec3.Dot(d, V(double3.UnitZ.Transform(ctrl2Cci)));
        var flags = ThrusterMapFlags.None;
        if (ax > deadband) flags |= ThrusterMapFlags.TranslateForward; else if (ax < -deadband) flags |= ThrusterMapFlags.TranslateBackward;
        if (ay > deadband) flags |= ThrusterMapFlags.TranslateRight; else if (ay < -deadband) flags |= ThrusterMapFlags.TranslateLeft;
        if (az > deadband) flags |= ThrusterMapFlags.TranslateDown; else if (az < -deadband) flags |= ThrusterMapFlags.TranslateUp;
        return flags;
    }

    private static readonly HarmonyLib.AccessTools.FieldRef<Tank, AsmbTankTemplate>? TankTemplate =
        HarmonyLib.AccessTools.FieldRefAccess<Tank, AsmbTankTemplate>("_template");

    /// <summary>Largest cylindrical tank diameter of the vehicle (m), from the tanks' own template (not the bounding
    /// box, which counts the grid fins); 0 when unknown.</summary>
    public static double TankDiameter(Vehicle vehicle)
    {
        double best = 0;
        try
        {
            foreach (Tank t in vehicle.Parts.Own<Tank>())
                if (TankTemplate != null && TankTemplate(t) is CylindricalTankTemplate c)
                    best = System.Math.Max(best, 2 * (double)c.OuterRadius);
        }
        catch
        {
            return 0;
        }
        return double.IsFinite(best) ? best : 0;
    }

    /// <summary>
    /// Whether the engines are being commanded to burn right now, by anyone: the pilot's inputs or KSA's
    /// auto-burn. Guidance must not mistake that thrust for drag.
    /// </summary>
    public static bool EngineThrusting(Vehicle vehicle)
    {
        try
        {
            if (VehicleControl.EngineOn(vehicle) && VehicleControl.Throttle(vehicle) > 0) return true;
            FlightComputer fc = vehicle.FlightComputer;
            return fc.BurnMode == FlightComputerBurnMode.Auto && fc.Burn != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Drag area / mass straight from KSA's own drag model (VehicleProperties.AerodynamicCdABody: bounding-box
    /// areas with Cd 0.3 nose-first, 1.0 tail-first, 1.2 sideways), evaluated for the attitude guidance flies
    /// while descending: engines first (air flowing along -thrust axis).
    /// </summary>
    public static double GeometricBallistic(Vehicle vehicle)
    {
        try
        {
            double m = vehicle.TotalMass;
            if (m <= 0) return 0;
            double3 tailFirstBody = (-double3.UnitX).Transform(vehicle.Helm2Body);
            double beta = KsaDragArea(vehicle, tailFirstBody) / m;
            return double.IsFinite(beta) && beta > 0 ? beta : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// KSA's full drag area for a flow along <paramref name="motionDirBody"/> (PhysicsStates.ComputeDrag):
    /// the bounding-box CdA for that direction PLUS 0.1 x the box's total surface area. The second term is
    /// attitude independent and large for wide or cluttered vehicles (a Falcon-9-sized stack ~110 m2 in all;
    /// ~370 m2 for a booster with radial tanks, SRBs, legs and fins) - leaving it out made every prediction
    /// think the vehicle dragged 3-7x less than it does.
    /// </summary>
    public static double KsaDragArea(Vehicle vehicle, double3 motionDirBody)
    {
        try
        {
            double cda = vehicle.Props.AerodynamicCdABody.ComputeCdA(motionDirBody);
            double surf = vehicle.Props.TotalSurfaceArea;
            double a = cda + 0.1 * System.Math.Max(surf, 0);
            return double.IsFinite(a) && a > 0 ? a : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Drag area / mass for the attitude the vehicle has now (flow along its present air velocity).</summary>
    public static double CurrentBallistic(Vehicle vehicle, Vec3 vAirCci)
    {
        try
        {
            double m = vehicle.TotalMass;
            if (m <= 0 || vAirCci.LengthSquared < 400) return GeometricBallistic(vehicle);
            double3 dirCtrl = D(vAirCci.Normalized()).Transform(vehicle.GetHelm2Cci().Inverse());
            double3 dirBody = dirCtrl.Transform(vehicle.Helm2Body);
            double beta = KsaDragArea(vehicle, dirBody) / m;
            return double.IsFinite(beta) && beta > 0 ? beta : GeometricBallistic(vehicle);
        }
        catch
        {
            return GeometricBallistic(vehicle);
        }
    }

    /// <summary>Drag area / mass falling engines first (air from the engines' side) plus the grid fins: a booster's
    /// entry attitude. The attitude of the moment (swinging through the apogee) gave 0.0013..0.0046 and the predicted
    /// impact wandered 1-1.5 km in vacuum with nothing happening.</summary>
    public static double EnginesFirstBallistic(Vehicle vehicle)
    {
        try
        {
            double m = vehicle.TotalMass;
            if (m <= 0) return 0;
            double3 dirBody = new double3(-1, 0, 0).Transform(vehicle.Helm2Body);
            double beta = KsaDragArea(vehicle, dirBody) / m + FinDragPrior(vehicle);
            return double.IsFinite(beta) && beta > 0 ? beta : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static double FinDragPrior(Vehicle vehicle)
    {
        var st = GridFins.Get(vehicle);
        if (st == null || !st.Deployed || !st.HasFins || vehicle.TotalMass <= 0) return 0;
        return GridFinAero.FinDragArea(st.Fins) / vehicle.TotalMass;
    }

    /// <summary>Forward (thrust) axis of the control frame in CCI.</summary>
    public static Vec3 ThrustAxis(Vehicle vehicle) => V(double3.UnitX.Transform(vehicle.GetHelm2Cci())).Normalized();

    /// <summary>
    /// Standing on something solid: KSA terrain contact (its collision solver touched the ground or a pad) or a
    /// suspension foot pressed on the ground. KSA's "ocean contact" is deliberately NOT used: it fires as soon
    /// as the vehicle's bounding SPHERE (radius ~ half the vehicle length) reaches sea level, i.e. a tall rocket
    /// landing on a pad near the coast is "in contact" 20-30 m up (that cut the engines mid-air).
    /// </summary>
    public static bool OnGround(Vehicle vehicle)
    {
        try
        {
            return vehicle.Situation.HasTerrainContact() || Tower.IsAnchored(vehicle) || LegSuspension.InContact(vehicle) || FloatingInOcean(vehicle);
        }
        catch
        {
            return false;
        }
    }

    private sealed class Stood { public double At = double.NegativeInfinity, Wall = double.NegativeInfinity; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Stood> StoodAt = new();

    /// <summary>
    /// It stands there, for whatever acts on a ship that has LEFT the ground (shuts its bay, takes its lift in). A ship on its own legs hangs from their springs and KSA sees no contact at all; the springs'
    /// own flag goes off for a moment each time it is parked for a warp or woken from it (S93 on Mars, 01-01-2027: in one such moment the lift went home with four StarAnts on it). So: on the ground
    /// a moment ago and not moving is on the ground.
    /// </summary>
    public static bool Stands(Vehicle v)
    {
        Stood s = StoodAt.GetOrCreateValue(v);
        double now = Now, wall = Environment.TickCount64 / 1000.0;
        if (OnGround(v)) { s.At = now; s.Wall = wall; return true; }
        try { return Stands(now - s.At, wall - s.Wall, v.GetSurfaceSpeed()); } catch { return false; }
    }
    /// <summary>Since it was last seen on the ground (s of the game, s of the clock) and its speed over it (m/s).</summary>
    internal static bool Stands(double since, double wall, double speed) => since >= 0 && (speed < 1 && (since < 10 || wall < 3) || speed < 3 && since < 1.5);          // (a hop on its springs is no take-off: 428)

    /// <summary>Really in the water: ocean flag AND the lowest point below sea level.</summary>
    private static bool FloatingInOcean(Vehicle vehicle)
    {
        if (!vehicle.Situation.HasOceanContact()) return false;
        OceanReference? ocean = vehicle.Orbit.Parent.GetOceanReference();
        if (ocean == null) return false;
        double r = vehicle.Orbit.StateVectors.PositionCci.Length();
        double seaRadius = vehicle.Orbit.Parent.MeanRadius + (double)ocean.Level;
        return r - BottomOffset(vehicle) <= seaRadius + 0.5;
    }

    /// <summary>
    /// Distance from the centre of mass to the lowest point of the vehicle along the thrust axis, i.e. how high
    /// the CoM sits above the ground at the moment of first contact.
    /// </summary>
    public static double BottomOffset(Vehicle vehicle)
    {
        // Lowest point from what actually touches the ground: every collider in its CURRENT pose (deployed legs
        // move their colliders with the animation) and the feet of suspension legs at full extension. The
        // render-mesh boxes used before overestimated it by metres once the legs were out (rotated boxes of
        // long leg meshes): LAND then thought it was still ~3 m up while standing, cut the burn early and
        // dropped the vehicle. Cached ~5 Hz.
        var mem = MemoryOf(vehicle);
        double now = Now;
        if (double.IsFinite(mem.BottomAt) && now - mem.BottomAt < 0.2 && now >= mem.BottomAt) return mem.Bottom;
        double3 axis = double3.Normalize(double3.UnitX.Transform(vehicle.Helm2Body));
        double result = LowestCollider(vehicle, axis);
        double foot = LegSuspension.LowestFoot(vehicle, axis);
        if (double.IsFinite(foot) && !(foot <= result)) result = foot;
        if (!(result > 0)) result = LowestPoint(vehicle);
        if (!(result > 0)) result = StaticBottomOffset(vehicle);
        mem.Bottom = result;
        mem.BottomAt = now;
        return result;
    }

    /// <summary>
    /// Lowest point of all colliders along -axis (asmb frame, from the CoM): Bepu's exact bounds of each shape
    /// at its current pose. NaN if the vehicle has no colliders.
    /// </summary>
    private static bool _colliderBottomWarned;

    private static double LowestCollider(Vehicle vehicle, double3 axis)
    {
        try
        {
            double3 com = vehicle.CenterOfMassAsmb;
            var shapes = ConstraintSim.ReadOnlyShapes;
            double best = double.NaN;
            Span<ColliderModule> cols = vehicle.Parts.Modules.Get<ColliderModule>();
            for (int i = 0; i < cols.Length; i++)
            {
                ColliderModule c = cols[i];
                if (!c.Handle.Exists) continue;
                var pose = new BepuPhysics.RigidPose((c.PositionVehicleAsmb - com).ToBepu(), c.Collider2VehicleAsmb.ToBepu());
                shapes.UpdateBounds(pose, c.Handle, out BepuUtilities.BoundingBox b);
                for (int k = 0; k < 8; k++)
                {
                    var p = new double3((k & 1) != 0 ? b.Max.X : b.Min.X, (k & 2) != 0 ? b.Max.Y : b.Min.Y, (k & 4) != 0 ? b.Max.Z : b.Min.Z);
                    double d = -double3.Dot(p, axis);
                    if (!(d <= best)) best = d;
                }
            }
            return best;
        }
        catch (Exception ex)
        {
            if (!_colliderBottomWarned) Util.Log.Warn($"collider bottom failed (falling back to mesh bounds): {ex.Message}");
            _colliderBottomWarned = true;
            return double.NaN;
        }
    }

    private static double LowestPoint(Vehicle vehicle)

    {
        try
        {
            Vec3 axis = V(double3.UnitX.Transform(vehicle.Helm2Body)).Normalized();
            double3 com = vehicle.CenterOfMassAsmb;
            double best = double.NaN;
            foreach (Part part in vehicle.Parts.Parts)
            {
                foreach (Part sp in part.SubParts)
                {
                    var views = sp.Modules.Get<MeshViewModule>();
                    if (views.IsEmpty) continue;
                    double4x4 m = sp.MatrixAsmb2VehicleAsmb;
                    for (int v = 0; v < views.Length; v++)
                    {
                        MeshReference mesh = views[v].MeshView.Get();
                        if (mesh.HostPrimitives == null || mesh.HostPrimitives.Length == 0) continue;
                        double3 lo = mesh.HostMesh.PositionMinimum, hi = mesh.HostMesh.PositionMaximum;
                        for (int i = 0; i < 8; i++)
                        {
                            var c = new double3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z);
                            Vec3 p = V(c.Transform(m) - com);
                            double d = -Vec3.Dot(p, axis);
                            if (!(d <= best)) best = d;
                        }
                    }
                }
            }
            return best;
        }
        catch
        {
            return double.NaN;
        }
    }

    private static double StaticBottomOffset(Vehicle vehicle)
    {
        Vec3 axisAsmb = V(double3.UnitX.Transform(vehicle.Helm2Body)).Normalized();
        Vec3 center = V(vehicle.MassToGeometryAsmb);
        Vec3 half = V(vehicle.BoundingBoxHalfExtentsAsmb);
        double best = 0;
        for (int i = 0; i < 8; i++)
        {
            var c = new Vec3(
                center.X + ((i & 1) != 0 ? half.X : -half.X),
                center.Y + ((i & 2) != 0 ? half.Y : -half.Y),
                center.Z + ((i & 4) != 0 ? half.Z : -half.Z));
            best = System.Math.Max(best, -Vec3.Dot(c, axisAsmb));
        }
        return best;
    }

    /// <summary>
    /// Thrust and propellant flow of every active engine with propellant, at a throttle and ambient
    /// pressure. Uses the engines' own performance model (EngineController.ComputeActivePerformance).
    /// </summary>
    /// <summary>KSA 6067: number of combustion cores under a controller's Rocket[] (was EngineController.Cores).</summary>
    public static int CoreCount(Rocket[]? rockets)
    {
        if (rockets == null) return 0;
        int n = 0;
        foreach (Rocket r in rockets) n += r.Cores.Length;
        return n;
    }

    /// <summary>KSA 6067: every core of a controller's rockets (was EngineController/ThrusterController.Cores).</summary>
    public static System.Collections.Generic.List<RocketCore> CoresOf(Rocket[]? rockets)
    {
        var list = new System.Collections.Generic.List<RocketCore>();
        if (rockets == null) return list;
        foreach (Rocket r in rockets) foreach (RocketCore c in r.Cores) list.Add(c);
        return list;
    }

    /// <summary>KSA 6067: the single core a rocket drives (null when none); was Rocket.Core.</summary>
    public static RocketCore? FirstCore(Rocket r) => r.Cores.Length > 0 ? r.Cores[0] : null;

    public static (double thrust, double massFlow) EnginePerformance(Vehicle vehicle, double throttle, double ambientPressure)
    {
        try
        {
            if (vehicle?.Parts?.States == null) return (0, 0);
            if (!ModuleStateful<EngineController, EngineControllerState, EngineControllerGlobalState, EmptyStruct>.TryGetFrom(
                    vehicle.Parts.States, out var engines)) return (0, 0);
            // KSA 6067: propellant availability lives on each Rocket (RocketState), a controller drives Rocket[]
            if (!ModuleStateful<Rocket, RocketState, EmptyStruct, EmptyStruct>.TryGetFrom(
                    vehicle.Parts.States, out var rocketStates)) return (0, 0);

            float thr = (float)System.Math.Clamp(throttle, vehicle.GetMinThrottle(), 1.0);
            float p = (float)System.Math.Max(ambientPressure, 0);
            double thrust = 0, flow = 0;
            var e = engines.ModulesAndStates.GetEnumerator();
            while (e.MoveNext())
            {
                var cur = e.Current;
                if (!cur.Module.IsActive || !cur.State.IsPropellantAvailable) continue;
                Rocket[]? rc = cur.Module.Rockets;
                if (rc == null || rc.Length == 0) continue;
                bool all = true;
                foreach (var c in rc) all &= rocketStates.States[c.StatesIdx].IsPropellantAvailable && EngineModes.ShareOf(c) >= 1;
                RocketControllerData data;
                if (all)
                {
                    data = cur.Module.ComputeActivePerformance(in cur.State, vehicle.TotalMassPropsAsmb.Offset, p, thr);
                }
                else
                {
                    data = RocketControllerData.Zero;
                    for (int j = 0; j < rc.Length; j++)
                    {
                        if (!rocketStates.States[rc[j].StatesIdx].IsPropellantAvailable) continue;
                        var part = RocketControllerData.ComputeFromRockets(rc.AsSpan(j, 1), p, thr * (float)EngineModes.ShareOf(rc[j]));
                        data.ThrustMax += part.ThrustMax;
                        data.MassFlowRateMax += part.MassFlowRateMax;
                    }
                }
                double tl = data.ThrustMax.Length();
                if (!double.IsFinite(tl) || !float.IsFinite(data.MassFlowRateMax)) continue;
                thrust += tl;
                flow += data.MassFlowRateMax;
            }
            return (thrust, flow);
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"engine performance failed: {ex.Message}");
            return (0, 0);
        }
    }

    /// <summary>
    /// Throttle setting that produces a given fraction of full thrust (bisection on the engines' own
    /// performance model; KSA's throttle-to-thrust relation need not be linear).
    /// </summary>
    public static double ThrottleForThrustFraction(Vehicle vehicle, double fraction)
    {
        fraction = System.Math.Clamp(fraction, 0, 1);
        if (fraction <= 0 || fraction >= 0.999) return fraction;
        double pressure = vehicle.PhysicsEnvironment.AtmosphericPressure;
        double full = EnginePerformance(vehicle, 1.0, pressure).thrust;
        if (full <= 0) return fraction;
        double want = fraction * full;
        double lo = System.Math.Clamp(vehicle.GetMinThrottle(), 0f, 1f), hi = 1.0;
        if (EnginePerformance(vehicle, lo, pressure).thrust >= want) return lo;
        for (int i = 0; i < 14; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (EnginePerformance(vehicle, mid, pressure).thrust < want) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    /// <summary>True when there is any engine (active or not yet staged) on the vehicle.</summary>
    public static int EngineCount(Vehicle vehicle)
    {
        try { return vehicle.Parts.Own<EngineController>().Length; }
        catch { return 0; }
    }

    /// <summary>Active engines, and how many of them have run dry.</summary>
    public static (int active, int dry) EngineStatus(Vehicle vehicle)
    {
        int active = 0, dry = 0;
        try
        {
            if (vehicle?.Parts?.States == null) return (0, 0);
            if (!ModuleStateful<EngineController, EngineControllerState, EngineControllerGlobalState, EmptyStruct>.TryGetFrom(
                    vehicle.Parts.States, out var engines)) return (0, 0);
            var e = engines.ModulesAndStates.GetEnumerator();
            while (e.MoveNext())
            {
                var cur = e.Current;
                if (!cur.Module.IsActive) continue;
                active++;
                if (!cur.State.IsPropellantAvailable) dry++;
            }
        }
        catch { }
        return (active, dry);
    }

    /// <summary>Next sequence that would fire, and whether it contains engines / decouplers.</summary>
    /// <summary>The next sequence to fire would separate something (a decoupler among its parts).</summary>
    public static bool NextSequenceHasDecoupler(Vehicle vehicle)
    {
        try
        {
            SequenceList? list = vehicle.Parts?.SequenceList;
            if (list == null) return false;
            var seqs = list.Sequences;
            for (int i = 0; i < seqs.Length; i++)
            {
                Sequence s = seqs[i];
                if (s.Activated || s.Parts.IsEmpty || Payload.PayloadBay.Hers(vehicle, s)) continue;
                foreach (Part p in s.Parts)
                    if (p.SubtreeModules.Get<Decoupler>().Length > 0) return true;
                return false;
            }
        }
        catch { }
        return false;
    }

    public static (bool exists, bool hasEngines, int number) NextSequence(Vehicle vehicle)
    {
        try
        {
            SequenceList? list = vehicle.Parts?.SequenceList;
            if (list == null) return (false, false, -1);
            var seqs = list.Sequences;
            for (int i = 0; i < seqs.Length; i++)
            {
                Sequence s = seqs[i];
                if (s.Activated || s.Parts.IsEmpty || Payload.PayloadBay.Hers(vehicle, s)) continue;
                bool engines = false;
                foreach (Part p in s.Parts)
                {
                    if (p.SubtreeModules.Get<EngineController>().Length > 0)
                    {
                        engines = true;
                        break;
                    }
                }
                return (true, engines, s.Number);
            }
        }
        catch { }
        return (false, false, -1);
    }

    public static (int center, int outer, bool outerActive) ClusterCores(Vehicle vehicle)
    {
        int center = 0, outer = 0;
        bool outerActive = false;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                string id = c.TemplateId ?? "";
                int cores = KsaBridge.CoreCount(c.Rockets);
                if (id.EndsWith("_Center", StringComparison.Ordinal)) center += cores;
                else if (id.EndsWith("_Outer", StringComparison.Ordinal))
                {
                    outer += cores;
                    outerActive |= c.IsActive;
                }
            }
        }
        catch { }
        return (center, outer, outerActive);
    }

    /// <summary>Shuts every engine controller down (a recovered booster: nothing may relight). Returns controllers changed.</summary>
    public static int ShutdownEngines(Vehicle vehicle)
    {
        int n = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                if (!span[i].IsActive) continue;
                span[i].SetIsActive(vehicle, false);
                n++;
            }
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"engine shutdown: {ex.Message}");
        }
        return n;
    }

    /// <summary>Lights or shuts down the outer ring of converted engine clusters. Returns controllers changed.</summary>
    public static int SetOuterEngines(Vehicle vehicle, bool on)
    {
        int n = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                if (!(c.TemplateId ?? "").EndsWith("_Outer", StringComparison.Ordinal) || c.IsActive == on) continue;
                c.SetIsActive(vehicle, on);
                n++;
            }
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"outer engines: {ex.Message}");
        }
        return n;
    }

    /// <summary>What the vacuum engines that still work give and eat in space, lit or not.</summary>
    public static (double thrust, double flow) VacuumEngines(Vehicle vehicle)
    {
        double f = 0, m = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                string id = (span[i].TemplateId ?? "").ToUpperInvariant();
                if (!(id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC")) || EngineModes.Dead(span[i])) continue;
                f += span[i].VacuumData.ThrustMax.Length(); m += span[i].VacuumData.MassFlowRateMax;
            }
        }
        catch (Exception ex) { Util.Log.Debug($"vacuum engines: {ex.Message}"); }
        return (f, m);
    }

    /// <summary>Vacuum engines (Raptor Vacuum & co: controller ids with _VAC / R1V / RVAC) on or off - a Starship
    /// lands on its sea-level engines only.</summary>
    public static int SetVacuumEngines(Vehicle vehicle, bool on)
    {
        int n = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                string id = (c.TemplateId ?? "").ToUpperInvariant();
                bool vac = id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
                if (!vac || c.IsActive == on || on && EngineModes.Dead(c)) continue;
                c.SetIsActive(vehicle, on);
                n++;
            }
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"vacuum engines: {ex.Message}");
        }
        return n;
    }

    /// <summary>Every engine that is not a vacuum engine on (Starship: the sea-level Raptors for the flip, the landing burn
    /// and the corrections, whatever the pilot left switched off in orbit).</summary>
    public static int SetSeaLevelEngines(Vehicle vehicle, bool on)
    {
        int n = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++)
            {
                EngineController c = span[i];
                string id = (c.TemplateId ?? "").ToUpperInvariant();
                bool vac = id.Contains("_VAC") || id.Contains("R1V") || id.Contains("RVAC");
                if (vac || c.IsActive == on || on && EngineModes.Dead(c)) continue;
                c.SetIsActive(vehicle, on);
                n++;
            }
        }
        catch (Exception ex)
        {
            Util.Log.Debug($"sea-level engines: {ex.Message}");
        }
        return n;
    }

    public static int ActiveEngineCount(Vehicle vehicle)
    {
        int n = 0;
        try
        {
            var span = vehicle.Parts.Own<EngineController>();
            for (int i = 0; i < span.Length; i++) if (span[i].IsActive) n++;
        }
        catch { }
        return n;
    }
}
