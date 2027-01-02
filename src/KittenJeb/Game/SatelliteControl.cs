using System.Linq;
using System;
using System.Collections.Generic;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Modules;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// What turns and pushes a Starlink V3 (part id containing STARLINK, on its own after the PEZ): KSA has no reaction
/// wheels and no electric propulsion, so both go into KSA's force sum (PhysicsStates.ComputeDerivatives, as the
/// aerodynamics do).
///  * reaction wheels: the pilot's rotation keys command a body rate (up to WheelRate), released they hold the
///    attitude still (rate damping), with at most WheelAccel of angular acceleration;
///  * two argon Hall thrusters on the -Y end (thrust along +Y): KSA's engine switch and throttle, ThrustN each,
///    Isp 2,500 s, from a 150 kg argon reserve; their blue glow is HallPlume.
/// Only for vehicles made of Starlink parts alone (a satellite still in the ship never takes the ship's controls).
/// </summary>
internal static class SatelliteControl
{
    public const double WheelRate = 4.2 * Math.PI / 180;     // rad/s per axis at full key (+40 %, user 10-07)
    public const double WheelAccel = 1.4 * Math.PI / 180;    // rad/s2 at most
    public const double ThrustN = 2.5;                       // per thruster (user 10-08: 0.25 N was too weak to see; x10, Isp kept)
    public const int Thrusters = 2;
    public const double IspS = 2500;

    private sealed class Info
    {
        public int PartCount = -1;
        public bool IsSat;
        public double ArgonKg;
        public float ArgonLeftKg = -1;
        public double DeployGoalSince = double.NaN;
        public bool Ready, ThrustOk;
        /// <summary>The pilot's Hall thruster switch (StarshipTab), its throttle and where the attitude hold points them.</summary>
        public bool HallOn;
        public float HallThrottle = 1f;
        public BurnDir Dir = BurnDir.Prograde;
        /// <summary>The thrust level of this frame (0..1), set on the main thread, read by the physics step.</summary>
        public volatile float Fire;
        public double RailsDv, RailsLastApply = double.NaN;
        /// <summary>Thrust only added to the orbit, never as a physics force (ConstellationControl, satellites away from
        /// the pilot): a physics force kept them off rails (KSA sees the acceleration), and 58 bunched satellites in
        /// physics at x1000 knocked into each other (10-14: 8 fps, the leader sank to 262 km).</summary>
        public volatile bool Analytic;
        /// <summary>Analytic raise/lower: the semi-major axis to stop at (m), NaN: none (ConstellationControl).</summary>
        public double TargetSma = double.NaN;
        /// <summary>Wall clock (s) of its last orbit edit.</summary>
        public double LastEditWall = double.NegativeInfinity;
        /// <summary>Deploy asked for: turning to the working attitude first, then the animation starts.</summary>
        public bool Orienting;
        public double PointErrDeg = 180, RateDegS = 99;
        /// <summary>Hall check: orbital energy when the burn started, the energy the thrust should have added since,
        /// and the clock of the last check / log line.</summary>
        public double CheckE0 = double.NaN, CheckExpected, CheckLast = double.NaN, CheckLogAt;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, Info> Infos = new();

    public static bool IsSatPart(Part p) => (p.Template?.Id ?? "").Contains("STARLINK", StringComparison.OrdinalIgnoreCase);

    /// <summary>A free-flying Starlink: every full part of the vehicle is one.</summary>
    public static bool IsSatellite(Vehicle v)
    {
        var info = Infos.GetValue(v, _ => new Info());
        PartTree? tree = v.Parts;
        if (tree == null) return false;
        if (info.PartCount != tree.Count)
        {
            info.PartCount = tree.Count;
            bool any = false, other = false;
            foreach (Part p in tree.Parts)
            {
                if (p.IsSubPart) continue;
                if (IsSatPart(p)) any = true; else other = true;
            }
            info.IsSat = any && !other;
        }
        return info.IsSat;
    }

    public static bool Debug;
    private static double _dbgAt;

    public static double ArgonUsed(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.ArgonKg : 0;
    /// <summary>The Hall thrusters are pushing (switch, throttle, power and argon all there): HallPlume draws the glow.</summary>
    public enum BurnDir { Prograde, Retrograde, Free }

    public static bool HallOn(Vehicle v) => Infos.TryGetValue(v, out var i) && i.HallOn;
    public static void SetHall(Vehicle v, bool on) => Infos.GetValue(v, _ => new Info()).HallOn = on;
    public static float HallThrottle(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.HallThrottle : 1f;
    public static void SetHallThrottle(Vehicle v, float t) => Infos.GetValue(v, _ => new Info()).HallThrottle = Math.Clamp(t, 0f, 1f);
    public static BurnDir Direction(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.Dir : BurnDir.Prograde;
    public static void SetDirection(Vehicle v, BurnDir d) => Infos.GetValue(v, _ => new Info()).Dir = d;
    public static BurnDir DirOf(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.Dir : BurnDir.Prograde;
    public static double ArgonUsedKg(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.ArgonKg : 0;

    /// <summary>A satellite made real again from data: open and settled at once (no 62 s wait), its argon, its burn direction.</summary>
    public static void Restore(Vehicle v, double argonUsedKg, bool retro)
    {
        var info = Infos.GetValue(v, _ => new Info());
        info.ArgonKg = argonUsedKg;
        info.Dir = retro ? BurnDir.Retrograde : BurnDir.Prograde;
        info.DeployGoalSince = KsaBridge.Now - 100;
        info.Ready = true;
    }
    public static void SetAnalytic(Vehicle v, bool on) => Infos.GetValue(v, _ => new Info()).Analytic = on;
    public static void SetTargetSma(Vehicle v, double a) => Infos.GetValue(v, _ => new Info()).TargetSma = a;
    public static float FireLevel(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.Fire : 0f;

    /// <summary>Delta-v the argon left still gives, m/s (rocket equation on the satellite's mass).</summary>
    public static double DvLeft(Vehicle v)
    {
        float ar = ArgonLeft(v);
        double m = v.TotalMass;
        if (ar <= 0 || !(m > ar)) return 0;
        return IspS * 9.80665 * Math.Log(m / (m - ar));
    }

    public static bool Firing(Vehicle v) => Infos.TryGetValue(v, out var i) && i.IsSat && i.ThrustOk;

    public static float ArgonLeft(Vehicle v) => Infos.TryGetValue(v, out var i) ? i.ArgonLeftKg : -1;

    /// <summary>Argon on board, kg (part of the satellite's 2000 kg; no tank model, so nothing to clip).</summary>
    public const double ArgonCapacityKg = 150;

    /// <summary>Argon left, kg: the reserve less what the Hall thrusters burned (counted in the physics step).</summary>
    private static float Argon(Vehicle v, Info info) => (float)Math.Max(0, ArgonCapacityKg - info.ArgonKg);

    public static void Apply(Harmony harmony)
    {
        try
        {
            var tp = AccessTools.Method(typeof(InputEvents.TeleportInputData), nameof(InputEvents.TeleportInputData.Apply));
            if (tp != null) harmony.Patch(tp, postfix: new HarmonyMethod(typeof(SatelliteControl), nameof(TeleportApplyPostfix)));
            else Log.Warn("satellites: TeleportInputData.Apply not found - orbit edits take the satellite off rails");
        }
        catch (Exception ex) { Log.Warn($"satellites: teleport hook failed ({ex.Message})"); }
        var compute = AccessTools.Method(typeof(PhysicsStates), "ComputeDerivatives", new[]
        {
            typeof(BubbleOrigin).MakeByRefType(), typeof(KinematicStates).MakeByRefType(), typeof(VehicleProperties).MakeByRefType(),
            typeof(PhysicsEnvironment).MakeByRefType(), typeof(double), typeof(double), typeof(double3), typeof(double3),
            typeof(ReadOnlySpan<ActiveNozzle>), typeof(ReadOnlySpan<ActiveChute>), typeof(PartTree),   // KSA 6067 added the PartTree
        });
        if (compute == null || !GridFins.PhysicsHooked)
        {
            Log.Warn("satellites: PhysicsStates.ComputeDerivatives not found, no reaction wheels / Hall thrusters");
            return;
        }
        harmony.Patch(compute, postfix: new HarmonyMethod(typeof(SatelliteControl), nameof(ComputeDerivativesPostfix)));
        var tvc = AccessTools.Method(typeof(FlightComputer), "ComputeTvcControl");
        if (tvc != null) harmony.Patch(tvc, postfix: new HarmonyMethod(typeof(SatelliteControl), nameof(DishPostfix)));
        Log.Info($"satellites: reaction wheels and Hall thrusters hooked, dish gimbals {(tvc != null ? "hooked" : "NOT hooked")}");
    }

    /// <summary>
    /// The four Ka/E dishes track the Earth below (nadir) on their two-axis gimbals, whatever the bus attitude, within
    /// their limits. Their deployed frame in the part (tools/starlink/generate.py, dish_poses): boresight -Z, gimbal
    /// Y = side * Y, Z = side * X; KSA turns the gimbal by Y then Z.
    /// </summary>
    private static void DishPostfix(FlightComputer __instance, ref FlightComputerOutput outputs)
    {
        try
        {
            var list = __instance.VehicleConfig?.Gimbals;
            if (list == null) return;
            bool any = false;
            var awake = _awake;
            foreach (GimbalController g in list)
            {
                if (awake.Count > 0 && g.Parent?.FullPart?.Tree?.OwningVehicle is { } ov && awake.Contains(ov)) any = true;
                Part? sp = g.Parent;
                string id = sp?.Template?.Id ?? "";
                if (sp == null || !id.Contains("STARLINK", StringComparison.OrdinalIgnoreCase) || !id.Contains("_Dish", StringComparison.Ordinal)) continue;
                Part full = sp.FullPart;
                Vehicle? v = full.Tree?.OwningVehicle;
                if (v == null || !IsSatellite(v) || !TracksDishes(v)) continue;
                double side = id.Contains("_DishA", StringComparison.Ordinal) ? 1 : -1;
                double3 nadirCci = -double3.Normalize(v.Orbit.StateVectors.PositionCci);
                double3 nadirBody = nadirCci.Transform(v.GetBody2Cci().Inverse());
                double3 d = nadirBody.Transform(full.Asmb2VehicleAsmb.Inverse());
                double dx = -d.Z, dy = side * d.Y, dz = side * d.X;
                double ay = Math.Asin(Math.Clamp(-dz, -1, 1)), az = Math.Atan2(dy, dx);
                float maxY = g.Gimbal.AxisY.MaxAngle, maxZ = g.Gimbal.AxisZ.MaxAngle;
                var ms = outputs.Gimbals.GetModuleAndNewState(g);
                ms.State.CommandY = maxY > 1e-6f ? (float)Math.Clamp(ay / maxY, -1, 1) : 0f;
                ms.State.CommandZ = maxZ > 1e-6f ? (float)Math.Clamp(az / maxZ, -1, 1) : 0f;
                if (Debug && id.Contains("_DishA1", StringComparison.Ordinal) && KsaBridge.Now - _dbgAt > 2)
                {
                    _dbgAt = KsaBridge.Now;
                    Log.Info($"DISH {id}: nadir in part ({d.X:0.00}, {d.Y:0.00}, {d.Z:0.00}) -> gimbal Y {ay * 57.3:0.0} Z {az * 57.3:0.0} deg (limits {maxY * 57.3:0}/{maxZ * 57.3:0})");
                }
                any = true;
            }
            if (any)
            {
                outputs.AnyActuatorCommanded = true;
                outputs.NextWakeupDeltaTime = Math.Min(0.1, outputs.NextWakeupDeltaTime);
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// Whether a satellite's dishes follow the Earth now. Commanding them keeps KSA from putting the satellite on rails
    /// (PhysicsBubble: AnyActuatorCommanded, 0.1 s wakeup): with 58 free Starlinks all in full physics x30 warp fell to
    /// 16 fps (legtest slperf 10-14, 0 of 58 on rails, folded or open alike). Only at x1, on the satellite flown or
    /// within 1 km of it (in view); under warp none, and they coast on rails with the dishes where they were.
    /// </summary>
    /// <summary>Vehicles kept off rails whatever the warp: a ship running its STARLINK SEQUENCE and the satellites still
    /// within AwakeRangeM of it. On rails the exit push is lost (10-14 at x30: 32 of 34 left at 0 m/s, stayed in the
    /// hull or came out anywhere, the ship was destroyed). Rebuilt on the main thread, read by the physics worker.</summary>
    private static volatile HashSet<Vehicle> _awake = new();
    private const double AwakeRangeM = 300;

    public static bool KeptAwake(Vehicle v) => _awake.Contains(v);

    private static void UpdateAwake()
    {
        var set = new HashSet<Vehicle>();
        foreach (var (ship, sat) in Starlink.Out)
        {
            // only while the ship releases: afterwards the 58 lie within 300 m of it for a long time, and kept in
            // physics they cost x1000 warp everything (10-14: 8 fps)
            if (ship.IsDisposed || sat.IsDisposed || !Starlink.IsRunning(ship)) continue;
            if ((sat.Orbit.StateVectors.PositionCci - ship.Orbit.StateVectors.PositionCci).LengthSquared() < AwakeRangeM * AwakeRangeM)
            {
                set.Add(sat);
                set.Add(ship);
            }
        }
        foreach (Vehicle ship in Starlink.RunningShips()) set.Add(ship);
        Payload.PayloadDeploy.Awake(set);
        BigSats.ScopeOps.Awake(set);
        if (set.Count != _awake.Count || !set.SetEquals(_awake)) _awake = set;
    }

    internal static bool TracksDishes(Vehicle v)
    {
        if (_awake.Contains(v)) return true;
        if (Universe.GetSimulationSpeed() > 1.01) return false;
        Vehicle? c = Program.ControlledVehicle;
        if (c == null) return false;
        if (ReferenceEquals(c, v)) return true;
        return (v.Orbit.StateVectors.PositionCci - c.Orbit.StateVectors.PositionCci).LengthSquared() < 1000.0 * 1000.0;
    }

    // ---- deployment after the PEZ: the satellite drifts clear, then unfolds its dishes and wings (KSA's animation)

    private static readonly List<(Vehicle sat, Vehicle ship, double at)> PendingDeploy = new();

    /// <summary>Auto-deploy once the timer has run and the satellite is far enough from its ship.</summary>
    public static void ScheduleDeploy(Vehicle sat, Vehicle ship) =>
        PendingDeploy.Add((sat, ship, KsaBridge.Now + Config.Current.Starship.StarlinkDeployDelay));

    /// <summary>Unfolds the satellite's dishes and wings now (the pilot's DEPLOY button).</summary>
    public static void DeployNow(Vehicle sat)
    {
        var info = Infos.GetValue(sat, _ => new Info());
        if (!Config.Current.Starship.StarlinkNadirHold) { StartAnimations(sat); return; }
        info.Orienting = true;
        Log.Info($"STARLINK '{sat.Id}': deploy asked: turning to the working attitude first");
    }

    /// <summary>Which camera pod of a Starlink V3 (cameras) looks at the ship it left: 1 = the +X pod (KittenCam
    /// "Starlink cam 1"), 2 = the -X pod; 0 = no camera pods or no ship.</summary>
    public static int CameraTowardShip(Vehicle sat, out double distance)
    {
        distance = double.NaN;
        Vehicle? ship = null;
        foreach (var (sh, s) in Starlink.Out) if (s == sat && !sh.IsDisposed) ship = sh;
        if (ship == null) return 0;
        Part? body = null;
        foreach (Part p in sat.Parts.Parts) if (!p.IsSubPart && (p.Template?.Id ?? "").EndsWith("V3C", StringComparison.Ordinal)) body = p;
        if (body == null) return 0;
        double3 toShip = ship.Orbit.StateVectors.PositionCci - sat.Orbit.StateVectors.PositionCci;
        distance = toShip.Length();
        double3 xCci = double3.UnitX.Transform(body.Asmb2VehicleAsmb).Transform(sat.GetBody2Cci());
        return double3.Dot(xCci, toShip) >= 0 ? 1 : 2;
    }

    /// <summary>For KPROF: how the free Starlinks stand (physics or on rails, orienting, unfolding, open and settling, ready).</summary>
    public static string DeployStats()
    {
        int n = 0, phys = 0, orient = 0, anim = 0, settling = 0, ready = 0, folded = 0;
        var system = Universe.CurrentSystem;
        if (system == null) return "-";
        foreach (Vehicle v in system.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed || !IsSatellite(v)) continue;
            n++;
            if (!v.Situation.IsOnRails()) phys++;
            Infos.TryGetValue(v, out var i);
            if (i != null && i.Orienting) orient++;
            else if (KeyframeAnimationModule.AnyAnimating(v.Parts.States)) anim++;
            else if (i != null && i.Ready) ready++;
            else if (IsDeployed(v)) settling++;
            else folded++;
        }
        return $"{n} free, {phys} in physics / {n - phys} on rails; folded {folded}, orienting {orient}, unfolding {anim}, open <62 s {settling}, ready {ready}; warp x{Universe.GetSimulationSpeed():0.#}";
    }

    public static bool IsOrienting(Vehicle sat) => Infos.TryGetValue(sat, out var i) && i.Orienting;

    /// <summary>Open and settled (62 s after its unfold was asked): bus on, holding its working attitude.</summary>
    public static bool IsReady(Vehicle sat) => Infos.TryGetValue(sat, out var i) && i.Ready;

    private static void StartAnimations(Vehicle sat)
    {
        // while it unfolds (60 s) KSA re-poses its ~70 animated subparts and flags its colliders every physics step;
        // the satellites leave the PEZ seconds apart, so a dozen unfolded at once: the fps fell as the wings opened
        // (user 10-13). Only StarlinkMaxUnfolding of them (and always the one being flown) play the animation; the
        // others are set open in one step
        int max = Config.Current.Starship.StarlinkMaxUnfolding;
        bool animate = Universe.GetSimulationSpeed() <= 1.01 && (max < 0 || ReferenceEquals(Program.ControlledVehicle, sat) || Unfolding(sat) < max);
        int n = 0;
        foreach (KeyframeAnimationModule an in sat.Parts.Modules.Get<KeyframeAnimationModule>()) { an.TimeGoal = an.Shared.Duration; n++; }
        if (!animate) lock (SnapOpen) SnapOpen.Add(sat);
        Log.Info($"STARLINK '{sat.Id}': deploying dishes and arrays ({n} animation(s){(animate ? "" : Universe.GetSimulationSpeed() > 1.01 ? ", opened at once: time warp" : ", opened at once: others are unfolding")})");
    }

    /// <summary>Satellites set open in one step, applied in their next physics hand-off (the worker is not using their states then).</summary>
    private static readonly HashSet<Vehicle> SnapOpen = new();

    /// <summary>How many other Starlinks are playing their unfold animation now.</summary>
    private static int Unfolding(Vehicle except)
    {
        int n = 0;
        var system = Universe.CurrentSystem;
        if (system == null) return 0;
        foreach (Vehicle v in system.All.OfType<Vehicle>())
            if (!ReferenceEquals(v, except) && v is not KittenEva && IsSatellite(v) && !v.IsDisposed && KeyframeAnimationModule.AnyAnimating(v.Parts.States)) n++;
        return n;
    }

    /// <summary>Called before KSA hands a vehicle to the physics worker: a satellite waiting to be opened at once gets its
    /// animations' current time set to the end (as a save file loads an open one).</summary>
    public static void PhysicsTick(Vehicle v)
    {
        bool snap;
        lock (SnapOpen) snap = SnapOpen.Count > 0 && SnapOpen.Remove(v);
        // under time warp the 60 s unfold passes in a couple of seconds and nobody sees it, but while it plays KSA keeps
        // the satellite in full physics at the warped rate: 1-3 unfolding at x30 cost 60 -> 15 fps (slperf 10-14). Warped,
        // it ends at once
        if (!snap && Universe.GetSimulationSpeed() > 1.01 && IsSatellite(v) && KeyframeAnimationModule.AnyAnimating(v.Parts.States)) snap = true;
        if (!snap) return;
        try
        {
            foreach (KeyframeAnimationModule an in v.Parts.Modules.Get<KeyframeAnimationModule>())
            {
                float d = an.Shared.Duration;
                an.ApplySaveData(new KeyframeAnimationModule.SaveData { TimeGoal = d, TimeCurrent = d }, v.Parts.States);
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"STARLINK '{v.Id}': could not open at once ({ex.Message}) - it unfolds normally");
        }
    }

    public static bool IsDeployed(Vehicle sat)
    {
        foreach (KeyframeAnimationModule an in sat.Parts.Modules.Get<KeyframeAnimationModule>())
            if (an.TimeGoal < an.Shared.Duration - 1e-3f) return false;
        return true;
    }

    public const float BusW = 8000f, HallW = 9000f;

    /// <summary>The satellite's light switch (the camera version's lights): KSA lights shine while the part's
    /// light-switch consumer has LightIsActive (saved with the vehicle). Null when the satellite has no lights.</summary>
    public static bool? Lights(Vehicle v, bool? set = null)
    {
        bool? on = null;
        foreach (PowerConsumer pc in v.Parts.Modules.Get<PowerConsumer>())
        {
            if (!pc.LightSwitch) continue;
            if (set.HasValue) pc.LightIsActive = set.Value;
            on = (on ?? false) | pc.LightIsActive;
        }
        return on;
    }

    /// <summary>Switches (set) / reads one of the satellite's KSA power consumers, found by its rating.</summary>
    private static bool Consumer(Vehicle v, float watts, bool? set)
    {
        PartTree tree = v.Parts;
        if (!tree.States.TryGetTypeList(out ModuleStateful<PowerConsumer, PowerConsumerState, EmptyStruct, EmptyStruct>.StateList list)) return false;
        foreach (PowerConsumer pc in tree.Modules.Get<PowerConsumer>())
        {
            if (pc.LightSwitch || Math.Abs(pc.Consumed.Value() - watts) > 1f) continue;
            ref PowerConsumerState st = ref list.GetModuleAndAllMutableStatesForInitialization(pc).State;
            if (set.HasValue && st.Active != set.Value) st.Active = set.Value;
            return st.Active;
        }
        return false;
    }

    /// <summary>Every free Starlink: deployed (its animation done) -> bus electronics on and Earth-pointing; the Hall
    /// thrusters draw their power from the battery and only push while KSA keeps them powered.</summary>
    private static void UpdateSatellites(double now)
    {
        var system = Universe.CurrentSystem;
        if (system == null) return;
        foreach (Vehicle v in system.All.OfType<Vehicle>())
        {
            if (v is KittenEva || !IsSatellite(v)) continue;
            var info = Infos.GetValue(v, _ => new Info());
            if (info.Orienting && info.PointErrDeg < 5 && info.RateDegS < 0.3)
            {
                info.Orienting = false;
                Log.Info($"STARLINK '{v.Id}': in attitude ({info.PointErrDeg:0.0} deg)");
                StartAnimations(v);
            }
            else if (info.Orienting && v.Situation.IsOnRails())
            {
                // on rails (warped, or at x1 far from the satellite flown: dishes idle, 10-14) its wheels never turn it:
                // it would wait forever
                info.Orienting = false;
                Log.Info($"STARLINK '{v.Id}': on rails - opens without turning first");
                StartAnimations(v);
            }
            bool goal = false;
            foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>()) goal |= a.TimeGoal >= a.Shared.Duration - 1e-3f;
            if (!goal) info.DeployGoalSince = double.NaN;
            else if (double.IsNaN(info.DeployGoalSince)) info.DeployGoalSince = now;
            info.Ready = goal && now - info.DeployGoalSince > 62;
            Consumer(v, BusW, info.Ready);
            var inputs = VehicleControl.Inputs(v);
            float level = info.HallOn ? info.HallThrottle : inputs.EngineOn ? Math.Clamp(inputs.EngineThrottle, 0f, 1f) : 0f;
            bool fire = level > 0;
            info.ArgonLeftKg = Argon(v, info);
            info.ThrustOk = Consumer(v, HallW, fire) && fire && info.ArgonLeftKg != 0;
            info.Fire = info.ThrustOk ? level : 0f;
            RailsThrust(v, info);
            HallCheck(v, info);
        }
    }

    /// <summary>
    /// While the Hall thrusters fire, every 10 s: the specific orbital energy the satellite really gained against what
    /// its thrust should have given (sum of a . v dt), so the log shows whether the push reaches the orbit (5 N on
    /// 2 t is 2.5 mm/s2: ~4.5 m in the first minute).
    /// </summary>
    private static void HallCheck(Vehicle v, Info info)
    {
        double now = Universe.GetElapsedSeconds();
        if (info.Fire <= 0 || v.Orbit == null)
        {
            if (!double.IsNaN(info.CheckE0)) Log.Info($"HALLCHECK '{v.Id}': thrusters off");
            info.CheckE0 = double.NaN;
            return;
        }
        var sv = v.Orbit.StateVectors;
        double e = 0.5 * sv.VelocityCci.LengthSquared() - v.Orbit.Parent.Mu / sv.PositionCci.Length();
        if (double.IsNaN(info.CheckE0))
        {
            info.CheckE0 = e;
            info.CheckExpected = 0;
            info.CheckLast = info.CheckLogAt = now;
            Log.Info($"HALLCHECK '{v.Id}': thrusters on, level {info.Fire:0.00}, mass {v.TotalMass:0} kg, on rails {v.Situation.IsOnRails()}");
            return;
        }
        double dt = now - info.CheckLast;
        info.CheckLast = now;
        double m = v.TotalMass;
        if (dt > 0 && dt < 3600 && m > 0)
        {
            double3 a = new double3(0, ThrustN * Thrusters * info.Fire / m, 0).Transform(v.GetBody2Cci());
            info.CheckExpected += double3.Dot(a, sv.VelocityCci) * dt;
        }
        if (Environment.TickCount64 / 1000.0 - info.CheckLogAt < 10) return;   // wall time: under x1000 warp 10 game s is every frame
        info.CheckLogAt = Environment.TickCount64 / 1000.0;
        double got = e - info.CheckE0, speed = sv.VelocityCci.Length();
        Log.Info($"HALLCHECK '{v.Id}': energy gained {got:0.0} J/kg, thrust should give {info.CheckExpected:0.0} J/kg " +
                 $"(about {got / speed * 1000:0} vs {info.CheckExpected / speed * 1000:0} mm/s along the track), on rails {v.Situation.IsOnRails()}, argon {info.ArgonLeftKg:0.00} kg");
    }

    private const double RailsStepDv = 0.02;

    /// <summary>Orbit edits (Teleport: a full trajectory computation each) allowed per frame across all satellites; the
    /// rest keep adding up their delta-v and take their turn (hundreds of satellites under warp stay cheap).</summary>
    private const int MaxOrbitEditsPerFrame = 3;

    private static void RailsThrust(Vehicle v, Info info)
    {
        double now = Universe.GetElapsedSeconds();
        if (info.Fire <= 0 || !(v.Situation.IsOnRails() || info.Analytic) || v.Orbit == null)
        {
            info.RailsLastApply = now;
            info.RailsDv = 0;
            return;
        }
        if (double.IsNaN(info.RailsLastApply)) info.RailsLastApply = now;
        double dt = now - info.RailsLastApply;
        info.RailsLastApply = now;
        if (dt <= 0) return;
        dt = Math.Min(dt, 86400);
        double m = v.TotalMass;
        if (!(m > 0)) return;
        double thrust = ThrustN * Thrusters * info.Fire;
        // only as long as the push is of use: at x86400 and more a frame is a day of thrust, all of its argon was charged and all but the few m/s to the
        // height asked for thrown away - followed at that warp, two satellites were empty in three frames and held their whole group down (12-25)
        if (info.Dir != BurnDir.Free) dt = Math.Min(dt, Math.Max(0, DvTo(v.Orbit.SemiMajorAxis, info.TargetSma, info.Dir == BurnDir.Retrograde ? -1 : 1, v.Orbit.Parent.Mu) - info.RailsDv) * m / thrust);
        if (dt <= 0) { if (info.RailsDv > 0) EditQueue.Add((v, info)); return; }
        double burn = thrust / (IspS * 9.80665) * dt;
        double left = Argon(v, info);
        if (burn > left) { dt *= left / burn; burn = left; }
        info.ArgonKg += burn;
        info.RailsDv += thrust / m * dt;
        if (info.RailsDv >= RailsStepDv) EditQueue.Add((v, info));
    }

    /// <summary>What a low-thrust spiral still has to spend (m/s) from this height to the one asked for, that way; no height asked for: no end.</summary>
    internal static double DvTo(double a, double target, int dir, double mu)
    {
        if (double.IsNaN(target)) return double.PositiveInfinity;
        return Math.Max(0, (Math.Sqrt(mu / a) - Math.Sqrt(mu / target)) * dir);
    }

    /// <summary>The argon a climb through a fault of ours took for nothing (until 12-25): back, less what the way really costs.</summary>
    internal const double RefilledUsedKg = 15;
    internal static bool Refill(Vehicle v)
    {
        if (!Infos.TryGetValue(v, out var i) || i.ArgonKg < ArgonCapacityKg - 0.01) return false;
        i.ArgonKg = RefilledUsedKg;
        return true;
    }

    /// <summary>Satellites with delta-v waiting this frame; the largest go first, MaxOrbitEditsPerFrame of them.</summary>
    private static readonly List<(Vehicle v, Info info)> EditQueue = new();

    /// <summary>
    /// Each edit is a KSA teleport: the satellite leaves its physics bubble for a moment and blinks (10-14 the pilot saw
    /// them flicker and jump under warp). So: at most one edit every MinEditIntervalS per satellite (the spiral applies
    /// whatever has added up, exactly), and under warp none within VisualZoneM of the vehicle flown - those coast on their
    /// orbit, seen smooth, and take their push once out of it (or once it reaches VisualZoneMaxDv, so a group is never
    /// held back by the pilot flying beside it).
    /// </summary>
    private const double MinEditIntervalS = 2.0, VisualZoneM = 5_000, VisualZoneMaxDv = 2.0;   // 30 km stalled the climb: the pilot flies the ship right beside them (10-14)

    private static void ApplyOrbitEdits()
    {
        if (EditQueue.Count == 0) return;
        double wall = Environment.TickCount64 / 1000.0;
        Vehicle? flown = Program.ControlledVehicle;
        bool warped = Universe.GetSimulationSpeed() > 1.01;
        EditQueue.Sort((a, b) => b.info.RailsDv.CompareTo(a.info.RailsDv));
        int done = 0;
        foreach (var (v, info) in EditQueue)
        {
            if (done >= MaxOrbitEditsPerFrame) break;
            if (v.IsDisposed || v.Orbit == null || wall - info.LastEditWall < MinEditIntervalS) continue;
            if (warped && flown != null && flown != v && info.RailsDv < VisualZoneMaxDv
                && (v.Orbit.StateVectors.PositionCci - flown.Orbit.StateVectors.PositionCci).LengthSquared() < VisualZoneM * VisualZoneM)
                continue;
            info.LastEditWall = wall;
            ApplyDv(v, info);
            done++;
        }
        EditQueue.Clear();
    }

    private static void ApplyDv(Vehicle v, Info info)
    {
        if (info.Analytic && info.Dir != BurnDir.Free) { Spiral(v, info); return; }
        var sv = v.Orbit.StateVectors;
        double3 dir;
        if (info.Dir == BurnDir.Free) dir = new double3(0, 1, 0).Transform(v.GetBody2Cci());
        else
        {
            double3 up = double3.Normalize(sv.PositionCci);
            double3 h = sv.VelocityCci - up * double3.Dot(sv.VelocityCci, up);
            if (h.LengthSquared() < 1e-6) return;
            dir = double3.Normalize(h) * (info.Dir == BurnDir.Retrograde ? -1 : 1);
        }
        // the epoch is the state's own time: with the frame's time the satellite jumped ahead along its orbit by one frame
        // of warp at every edit (x1000: ~16 s, ~120 km), and the train flew apart (10-14)
        var orbit = Orbit.CreateFromStateCci(v.Orbit.Parent, sv.StateTime, sv.PositionCci, sv.VelocityCci + dir * info.RailsDv, v.Orbit.OrbitLineColor);
        // through KSA's input queue, applied where it is safe: Teleport straight from the mod loop takes the vehicle out
        // of its physics bubble while the bubble's jobs run (10-14: 58 satellites with the ship in one bubble at x1000 -
        // "Collection was modified" in PhysicsBubble, the game closed)
        InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = v, Orbit = orbit });
        Log.Debug($"STARLINK '{v.Id}': {info.RailsDv * 1000:0} mm/s of Hall thrust added on rails");
        info.RailsDv = 0;
    }

    /// <summary>
    /// The analytic satellites' push as a low-thrust spiral: a Hall thruster firing along the track keeps the orbit
    /// circular, and the delta-v it spends is the difference of the circular speeds (v1 - v2). So the new orbit is the
    /// circular one at a2 = mu / (v1 -+ dv)^2, same plane, same place along it, never past TargetSma. Edits of several
    /// m/s (58 satellites share 3 edits a frame at x1000) applied as impulses overshot the shell and left Ap-Pe ~14 km
    /// (10-14); as a spiral they leave neither.
    /// </summary>
    private static void Spiral(Vehicle v, Info info)
    {
        var o = v.Orbit;
        var sv = o.StateVectors;
        double mu = o.Parent.Mu;
        double a1 = o.SemiMajorAxis;
        double v1 = Math.Sqrt(mu / a1);
        double v2 = info.Dir == BurnDir.Retrograde ? v1 + info.RailsDv : v1 - info.RailsDv;
        double a2 = mu / (v2 * v2);
        if (!double.IsNaN(info.TargetSma))
        {
            if (info.Dir == BurnDir.Prograde && a2 > info.TargetSma) a2 = Math.Max(a1, info.TargetSma);
            if (info.Dir == BurnDir.Retrograde && a2 < info.TargetSma) a2 = Math.Min(a1, info.TargetSma);
        }
        double3 rHat = double3.Normalize(sv.PositionCci);
        double3 hHat = double3.Normalize(double3.Cross(sv.PositionCci, sv.VelocityCci));
        double3 tHat = double3.Cross(hHat, rHat);
        var orbit = Orbit.CreateFromStateCci(o.Parent, sv.StateTime, rHat * a2, tHat * Math.Sqrt(mu / a2), o.OrbitLineColor);
        // in the burn attitude, as the attitude hold would hold it (antenna face -Z to the Earth, the push +Y along the
        // track: forward to climb, backward to descend), turning with the orbit: the Hall thrusters really point the way
        // the orbit changes (10-14 the pilot saw them firing sideways)
        double3 yB = info.Dir == BurnDir.Retrograde ? -tHat : tHat, zB = rHat, xB = double3.Cross(yB, zB);
        doubleQuat body2Cci = doubleQuat.CreateFromRotationMatrix(new double4x4(
            xB.X, xB.Y, xB.Z, 0.0, yB.X, yB.Y, yB.Z, 0.0, zB.X, zB.Y, zB.Z, 0.0, 0.0, 0.0, 0.0, 1.0));
        doubleQuat body2Cce = doubleQuat.Concatenate(body2Cci, doubleQuat.Inverse(o.Parent.GetCce2Cci()));
        double n = Math.Sqrt(mu / (a2 * a2 * a2));
        double3 w = hHat * n;
        var rates = new double3(double3.Dot(w, xB), double3.Dot(w, yB), double3.Dot(w, zB));
        LightEdits.Add(v);
        InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = v, Orbit = orbit, Body2Cce = body2Cce, BodyRates = rates });
        info.RailsDv = 0;
    }

    /// <summary>Satellites whose queued teleport must leave them on rails (main thread only).</summary>
    private static readonly HashSet<Vehicle> LightEdits = new();

    /// <summary>
    /// After KSA's own teleport (at its safe point): the satellite put back on rails. Vehicle.Teleport resets the states as
    /// Maneuvering (off rails), and while one satellite is off rails its whole bubble is stepped in full physics at the
    /// warp rate - KPROF 10-14 at x1000: ~1.3 s of CPU a second (ApplyFreefallMotion x50,000/s), always 3 in physics, the
    /// 3 edits of each frame. Freefall is on rails (as KSA puts a new vehicle). An edit kept in the bubble (flight plan +
    /// states with the situation kept) was tried and failed: all 58 went off rails and the orbits went wrong.
    /// </summary>
    private static void TeleportApplyPostfix(ref InputEvents.TeleportInputData __instance)
    {
        Vehicle v = __instance.Vehicle;
        if (v == null || !LightEdits.Remove(v)) return;
        try
        {
            var ps = v.GetPhysicsStatesMutable();
            ps.OverwriteFromLeaderAnalytic(v.Orbit, in v.Orbit.StateVectors, v.Body2Cce, v.BodyRates, Situation.Freefall);
        }
        catch (Exception ex) { Log.Debug($"STARLINK '{v.Id}': back on rails failed ({ex.Message})"); }
    }

    public static void Update()
    {
        double now = KsaBridge.Now;
        try { UpdateAwake(); } catch (Exception ex) { Log.Debug($"satellites awake: {ex.Message}"); }
        try { UpdateSatellites(now); } catch (Exception ex) { Log.Debug($"satellites: {ex.Message}"); }
        try { ApplyOrbitEdits(); } catch (Exception ex) { Log.Debug($"satellites orbit edits: {ex.Message}"); EditQueue.Clear(); }
        if (PendingDeploy.Count == 0) return;
        for (int i = PendingDeploy.Count - 1; i >= 0; i--)
        {
            var (sat, ship, at) = PendingDeploy[i];
            if (sat.IsDisposed) { PendingDeploy.RemoveAt(i); continue; }
            if (now < at) continue;
            double dist = ship.IsDisposed ? double.PositiveInfinity
                : (sat.Orbit.StateVectors.PositionCci - ship.Orbit.StateVectors.PositionCci).Length();
            if (dist < Config.Current.Starship.StarlinkDeployDistance) continue;
            Log.Info($"STARLINK '{sat.Id}': {dist:0} m from the ship, deploy");
            DeployNow(sat);
            PendingDeploy.RemoveAt(i);
        }
    }

    public const double ShipWheelNm = 100_000 * 6.0;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, System.Runtime.CompilerServices.StrongBox<int>> WheelCount = new();

    /// <summary>Test switch (legtest reach=1): the ship's manual wheel off, so only the RCS turn it.</summary>
    public static volatile bool ShipWheelsOff;

    private static void ShipWheels(ref Disturbances result, Vehicle v)
    {
        if (ShipWheelsOff) return;
        if (Autopilots.TryGet(v, out var ap) && ap != null && ap.DriverKind != DriverKind.None) return;
        ThrusterMapFlags f = VehicleControl.PilotFlags(v);
        double roll = ((f & ThrusterMapFlags.RollRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.RollLeft) != 0 ? 1 : 0);
        double pitch = ((f & ThrusterMapFlags.PitchUp) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.PitchDown) != 0 ? 1 : 0);
        double yaw = ((f & ThrusterMapFlags.YawRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.YawLeft) != 0 ? 1 : 0);
        if (roll == 0 && pitch == 0 && yaw == 0) return;
        var box = WheelCount.GetValue(v, _ => new System.Runtime.CompilerServices.StrongBox<int>(-1));
        if (box.Value < 0 || (v.Parts.Count & 0xFF) != ((box.Value >> 8) & 0xFF))
        {
            int n = 0;
            foreach (Part p in v.Parts.Parts)
            {
                string id = p.Template?.Id ?? "";
                if (!p.IsSubPart && ShipParts.IsStarship(id) && id.Contains("SHIP_CORE", StringComparison.Ordinal)) n++;
            }
            box.Value = n | ((v.Parts.Count & 0xFF) << 8);
        }
        int wheels = box.Value & 0xFF;
        if (wheels == 0) return;
        double3 torque = new double3(roll, pitch, yaw).Transform(v.Helm2Body) * (ShipWheelNm * wheels);
        result.AddPureTorqueBody(torque);
    }

    private static void ComputeDerivativesPostfix(ref Disturbances __result, in BubbleOrigin origin, in KinematicStates kinematic,
        in VehicleProperties props, in PhysicsEnvironment environment, double dt, double3 positionOriginBub, double3 velocityOriginBub)
    {
        try
        {
            Vehicle? v = GridFins.CurrentPhysicsVehicle;
            if (v == null) return;
            if (!IsSatellite(v))
            {
                ShipWheels(ref __result, v);
                return;
            }
            ThrusterMapFlags f = VehicleControl.PilotFlags(v);
            double roll = ((f & ThrusterMapFlags.RollRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.RollLeft) != 0 ? 1 : 0);
            double pitch = ((f & ThrusterMapFlags.PitchUp) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.PitchDown) != 0 ? 1 : 0);
            double yaw = ((f & ThrusterMapFlags.YawRight) != 0 ? 1 : 0) - ((f & ThrusterMapFlags.YawLeft) != 0 ? 1 : 0);
            double3 cmdBody = new double3(roll, pitch, yaw).Transform(v.Helm2Body) * WheelRate;
            double3 omega = kinematic.AngularVelocityPhys.Transform(kinematic.Body2Phys.Inverse());
            // keys released: the satellite holds its working attitude (Earth face -Z down, +Y along the track: the wings
            // lie in the local horizontal, edge-on to the flow)
            var infoW = Infos.GetValue(v, _ => new Info());
            infoW.RateDegS = omega.Length() * 180 / Math.PI;
            if (roll == 0 && pitch == 0 && yaw == 0 && Config.Current.Starship.StarlinkNadirHold && (infoW.Ready || infoW.Orienting)
                && !(infoW.Dir == BurnDir.Free && infoW.HallOn))
            {
                var sv = v.Orbit.StateVectors;
                doubleQuat toBody = v.GetBody2Cci().Inverse();
                double3 zen = double3.Normalize(sv.PositionCci).Transform(toBody);
                double3 vel = sv.VelocityCci;
                double3 horiz = vel - double3.Normalize(sv.PositionCci) * double3.Dot(vel, double3.Normalize(sv.PositionCci));
                if (horiz.LengthSquared() > 1e-6)
                {
                    double3 trk = double3.Normalize(horiz).Transform(toBody);
                    if (infoW.Dir == BurnDir.Retrograde) trk = -trk;   // the thrusters (on -Y, pushing +Y) brake
                    double3 err = double3.Cross(new double3(0, 0, 1), zen) + double3.Cross(new double3(0, 1, 0), trk);
                    infoW.PointErrDeg = Math.Max(Math.Acos(Math.Clamp(zen.Z, -1, 1)), Math.Acos(Math.Clamp(trk.Y, -1, 1))) * 180 / Math.PI;
                    if (double3.Dot(new double3(0, 0, 1), zen) < 0 && err.LengthSquared() < 0.25) err += new double3(1, 0, 0);   // upside down
                    double3 w = err * 0.25;
                    double wl = w.Length();
                    cmdBody = wl > WheelRate ? w * (WheelRate / wl) : w;
                }
            }
            // rate loop: reach the commanded rate in ~1 s, at most WheelAccel
            double3 alpha = cmdBody - omega;
            double a = alpha.Length();
            if (a > WheelAccel) alpha *= WheelAccel / a;
            var I = props.TotalMassPropsAsmb.Props.Inertia;
            double3 torque = new double3(
                I.XX * alpha.X + I.YX * alpha.Y + I.ZX * alpha.Z,
                I.YX * alpha.X + I.YY * alpha.Y + I.ZY * alpha.Z,
                I.ZX * alpha.X + I.ZY * alpha.Y + I.ZZ * alpha.Z);
            if (torque.IsFinite()) __result.AddPureTorqueBody(torque);

            // Hall thrusters: KSA's engine switch and throttle
            float level = infoW.Fire;
            if (level > 0 && infoW.ThrustOk && !infoW.Analytic)
            {
                double thrust = ThrustN * Thrusters * level;
                __result.AddForceBody(double3.Zero, new double3(0, thrust, 0));
                var info = Infos.GetValue(v, _ => new Info());
                info.ArgonKg += thrust / (IspS * 9.80665) * dt;
            }
        }
        catch
        {
            // never break KSA's physics
        }
    }
}
