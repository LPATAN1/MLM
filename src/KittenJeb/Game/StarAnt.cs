using HarmonyLib;
using BepuUtilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>StarAnt (docs/LUNAR_MOVER.md), phase A: one unit on real wheels. KSA has no wheels, so each is a spring and a tyre simulated here and written
/// as impulses in Vehicle.PrepareWorker, the one window in KSA's frame where they are read: the method of KSACars by LaurensDeV (MIT, github.com/LaurensDeV/KSACars),
/// simplified. Alone it drives like a car (user 11-05): W/S throttle, A/D steer, Q/E round on the spot, R wheels up or down. The wheels steer each on its own: going sideways is for groups.</summary>
internal static class StarAnt
{
    private const double MaxSpeed = 3.0, MaxTurn = 0.7, MaxSteer = 0.55, WheelBase = 0.92, SteerSpeed = 1.0, IdleW = 60, DriveWPerMs = 400, Accel = 1.2, SpringSag = 0.05, Damping = 0.7, Grip = 0.9, TurnGrip = 0.8, Settle = 0.7, SteerRate = 3.0, RideRate = 0.08;

    private sealed class State
    {
        public double Ride = StarAntGeo.RideCruise, RideGoal = StarAntGeo.RideCruise, CmdY, CmdZ, CmdW, CarSteer, LogAt, RestFor, G = 1.6;
        public readonly double[] Steer = new double[4], Spin = new double[4], Press = new double[4], Dir = { 1, 1, 1, 1 };
        public readonly Part?[] Wheels = new Part?[4], Forks = new Part?[4];
        public bool Found, Logged, ParkNow, HasOrder, SlotOn, LockOn;
        public double3 OrderCcf, SlotCcf, SlotVel, SlotY, LockUp;
        public double LockSpin, WarpParkAt = double.NegativeInfinity, BackUntil, BackDir, BackTurn;
        public int Tries, PathAt;
        public double3[]? Path;
        public bool WantPlan;
        public double WaitSince;
        public double HeadY = 1, HeadZ, HeadAt;
        public bool Backing;
        public double OrderAt, OrderBest = double.MaxValue;
        public double Motion, DiagLoad, DiagDt, DiagAt, DiagUp;
        public int DiagSteps, DiagPressed;
        public string DiagExit = "";
    }

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    private static bool _complained;
    /// <summary>Test only (LegTest antperf): every unit drives ahead at this share of its speed, with no keys.</summary>
    public static double TestAhead;

    public static bool Is(Vehicle v)
    {
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id == StarAntGeo.Part) return true;
        return false;
    }

    public static void Physics(Vehicle v, double dt)
    {
        if (!(dt > 0) || !Is(v)) return;
        try { Step(v, dt); }
        catch (Exception ex)
        {
            if (_complained) return;
            _complained = true;
            Log.Error($"StarAnt physics failed on '{v.Id}'", ex);
        }
    }

    public static void Apply(Harmony h)
    {
        try
        {
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), "TryToPutCoastingOnRails"), prefix: new HarmonyMethod(typeof(StarAnt), nameof(NoCoastPrefix)));
        }
        catch (Exception ex) { Log.Error("StarAnt: hook on coasting failed", ex); }
        try
        {
            _bubbleStates = AccessTools.Field(typeof(PhysicsBubble), "_vehicleStates");
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), "ComputeBubbleUnconstrainedTime"), prefix: new HarmonyMethod(typeof(StarAnt), nameof(PairsPrefix)),
                finalizer: new HarmonyMethod(typeof(StarAnt), nameof(PairsFinalizer)));
        }
        catch (Exception ex) { Log.Error("StarAnt: hook on the pairs failed", ex); }
    }

    // KSA compares every pair of vehicles in a bubble, every step: half a million with 1000 units, 68 % of the frame (KPROF 11-05). Units are only compared with their neighbours,
    // on a grid; the loop keeps everything else. Only bubbles with 2+ units change. A close pair still says "near contact", so they still collide.
    private static FieldInfo? _bubbleStates;
    private const double GridM = 2.5, NearM = 2.2;
    [ThreadStatic] private static List<VehicleUpdateState>? _pairsAll;
    [ThreadStatic] private static bool _pairsNear;

    private static void PairsPrefix(PhysicsBubble __instance)
    {
        _pairsAll = null;
        _pairsNear = false;
        if (_bubbleStates?.GetValue(__instance) is not List<VehicleUpdateState> all || all.Count < 8) return;
        var rest = new List<VehicleUpdateState>();
        var grid = new Dictionary<(long, long, long), int>(all.Count);
        int units = 0;
        bool near = false;
        double3[] at = new double3[all.Count];
        for (int i = 0; i < all.Count; i++)
        {
            VehicleUpdateState vs = all[i];
            if (!Is(vs.ReadOnlyVehicle)) { rest.Add(vs); continue; }
            units++;
            double3 p = vs.Kinematic.PositionPhys;
            at[i] = p;
            if (near) continue;
            long cx = (long)Math.Floor(p.X / GridM), cy = (long)Math.Floor(p.Y / GridM), cz = (long)Math.Floor(p.Z / GridM);
            for (long a = cx - 1; a <= cx + 1 && !near; a++)
                for (long b = cy - 1; b <= cy + 1 && !near; b++)
                    for (long c = cz - 1; c <= cz + 1 && !near; c++)
                        if (grid.TryGetValue((a, b, c), out int other) && (at[other] - p).Length() < NearM) near = true;
            grid[(cx, cy, cz)] = i;
        }
        if (units < 2) return;
        // what is not a unit is still compared with every unit near it
        if (rest.Count > 0)
        {
            var others = rest.ToArray();
            for (int i = 0; i < all.Count; i++)
            {
                VehicleUpdateState vs = all[i];
                if (!Is(vs.ReadOnlyVehicle)) continue;
                foreach (VehicleUpdateState o in others)
                    if ((o.Kinematic.PositionPhys - at[i]).Length() < 500) { rest.Add(vs); break; }
            }
        }
        _pairsAll = all;
        _pairsNear = near;
        _bubbleStates.SetValue(__instance, rest);
    }

    private static Exception? PairsFinalizer(PhysicsBubble __instance, ref bool anyPairNearContact, Exception? __exception)
    {
        if (_pairsAll != null)
        {
            _bubbleStates!.SetValue(__instance, _pairsAll);
            _pairsAll = null;
            if (_pairsNear) anyPairNearContact = true;
        }
        return __exception;
    }

    /// <summary>On its springs it has no contact, and in vacuum KSA can put such a vehicle in free fall, a Kepler orbit from the surface: never a unit.</summary>
    private static bool NoCoastPrefix(VehicleUpdateState vehicleState, ref bool __result)
    {
        if (StarAntRail.Wanted && (Is(vehicleState.ReadOnlyVehicle) || CargoLift.IsCrate(vehicleState.ReadOnlyVehicle)))
        {
            vehicleState.GetNewStates().Props.MotionlessTime = 2f;   // PhysicsStates.TryToPutOnRails: Landed, on rails, where it is, speeds zero
            __result = false;
            return false;
        }
        if (StarAntCarry.Holds(vehicleState.ReadOnlyVehicle) || (States.TryGetValue(vehicleState.ReadOnlyVehicle, out State? locked) && locked.LockOn))
        {
            vehicleState.GetNewStates().Props.MotionlessTime = 0f;
            __result = false;
            return false;
        }
        if (StarAntCarry.ParksNow(vehicleState.ReadOnlyVehicle))
        {
            vehicleState.GetNewStates().Props.MotionlessTime = 2f;
            __result = false;
            return false;
        }
        if (Rover.RoverOps.Parks(vehicleState.ReadOnlyVehicle) is bool parks)
        {
            vehicleState.GetNewStates().Props.MotionlessTime = parks ? 2f : 0f;
            __result = false;
            return false;
        }
        if (!Is(vehicleState.ReadOnlyVehicle)) return true;
        // KSA goes straight on to TryToPutOnRails: this is the state it reads
        // only when it asks: KSA parking it by itself and waking it again left steps with gravity and no springs, a sink of ~1.3 cm/s (user 11-05, log: 0.13 -> 0.03 m in 12 s)
        vehicleState.GetNewStates().Props.MotionlessTime = States.TryGetValue(vehicleState.ReadOnlyVehicle, out State? s) && s.ParkNow ? 2f : 0f;
        __result = false;
        return false;
    }

    public const double BatteryCapacityJ = 36e6, MaxSpeedMs = MaxSpeed, AccelMs2 = Accel, IdleWatts = IdleW, DriveWattsPerMs = DriveWPerMs, SagM = SpringSag;
    private const double RestGap = 0.03, RestUp = 0.97;
    private const double MaxSpringDt = 0.05, RestAfter = 1.0, RestSpeed = 0.05;
    public static double MaxDt;

    /// <summary>One with nothing to do and still for a moment is parked by KSA's own path (PhysicsStates.TryToPutOnRails, it asks for 1 s motionless): Landed, on rails, fixed to
    /// the ground, and KSA stops recalculating its trajectory, the cost of a unit (KPROF 11-05: 3.6 s of CPU per second with 1000 awake). Not the one being driven.</summary>
    private static void Rest(State s, bool mine, bool asked, double motion, bool standing)
    {
        // in real seconds: with many units the game runs far slower than real time (0.002 s of simulation a step, 11-05), it would take minutes
        double wall = Environment.TickCount64 / 1000.0;
        s.Motion = motion;
        if (!asked && standing && wall - s.WarpParkAt < 1) { s.ParkNow = true; return; }
        if (mine || asked || TestAhead != 0 || motion >= RestSpeed || !standing) { s.RestFor = wall; s.ParkNow = false; return; }
        if (s.RestFor == 0) s.RestFor = wall;
        s.ParkNow = wall - s.RestFor > RestAfter;
    }

    /// <summary>For the log: its first wheel: turns so far, where it points, how far it is pressed in.</summary>
    public static string WheelText(Vehicle v) => States.TryGetValue(v, out State? s) ? FormattableString.Invariant($"spin {s.Spin[0]:0.0} steer {s.Steer[0]:0.00} press {s.Press[0]:0.00}") : "";

    /// <summary>For the log: what a unit's physics last did.</summary>
    public static string Diag(Vehicle v) => States.TryGetValue(v, out State? s)
        ? FormattableString.Invariant($"steps {s.DiagSteps}, last {Environment.TickCount64 / 1000.0 - s.DiagAt:0.00} s ago, exit '{s.DiagExit}', dt {s.DiagDt:0.0000}, load {s.DiagLoad:0} N, wheels pressed {s.DiagPressed}, up {s.DiagUp:0.000}, asking {s.ParkNow}, motion {s.Motion:0.000}, ride {s.Ride:0.00}")
        : "no state";

    /// <summary>For the test's log: is it asking to be parked, and how much it still moves.</summary>
    public static (bool asking, double motion) RestState(Vehicle v) => States.TryGetValue(v, out State? s) ? (s.ParkNow, s.Motion) : (false, 0);

    // ------------------------------------------------------------------ orders (StarAntRts)
    private const double HeadRate = 4;
    private const double StuckS = 5, BackS = 1.6, BackMs = 0.7;
    private const int MaxTries = 6;
    private const double NextPointM = 1.0, GoalNoTrafficM = 1.2, YieldM = 3.0, StopM = 1.9, AheadCos = 0.35, ReplanWaitS = 3;
    private const double ArriveM = 0.35, BackUpM = 5, TurnGain = 1.5, SlowGain = 0.7, ReachedAfterS = 45;

    public static double3 CcfOf(Vehicle v)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat _);
        return pos;
    }

    public static doubleQuat Body2Ccf(Vehicle v)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 _, out double3 _, out doubleQuat q);
        return q;
    }

    /// <summary>Go there. On rails it gets off them: KSA does not always step what is parked.</summary>
    public static void Order(Vehicle v, double3 ccf)
    {
        State s = States.GetOrCreateValue(v);
        HlsPark.ReleaseUnit(v);
        s.OrderCcf = ccf;
        s.HasOrder = true;
        s.Path = StarAntNav.Plan(CcfOf(v), ccf, StarAntNav.UnitRadius, new HashSet<Vehicle> { v });
        s.PathAt = 0;
        s.WantPlan = false;
        s.WaitSince = 0;
        s.OrderAt = Environment.TickCount64 / 1000.0;
        s.OrderBest = double.MaxValue;
        s.Tries = 0;
        s.RestFor = s.OrderAt;
        s.ParkNow = false;
        if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
    }

    /// <summary>Keep to this place (under a crate), going at this speed, the nose along this line: sideways too, it does not turn to go there.</summary>
    public static void Follow(Vehicle v, double3 ccf, double3 vel, double3 y)
    {
        State s = States.GetOrCreateValue(v);
        HlsPark.ReleaseUnit(v);
        s.HasOrder = false;
        s.SlotCcf = ccf;
        s.SlotVel = vel;
        s.SlotY = y;
        if (!s.SlotOn)
        {
            s.SlotOn = true;
            s.RestFor = Environment.TickCount64 / 1000.0;
            s.ParkNow = false;
            if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
        }
    }

    /// <summary>The angle between its long side and this line.</summary>
    public static double YawOff(Vehicle v, double3 y)
    {
        double3 yb = y.Transform(Body2Ccf(v).Inverse());
        return Math.Abs(Math.Atan2(yb.Z, yb.Y));
    }

    /// <summary>Forget the order it has.</summary>
    public static void ClearOrder(Vehicle v)
    {
        if (States.TryGetValue(v, out State? s)) s.HasOrder = false;
    }

    /// <summary>As it travels aboard: low, its deck under the crate's floor. At once, with no travel.</summary>
    public static void StartLow(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        s.Ride = s.RideGoal = StarAntGeo.RideLow;
    }

    /// <summary>For time warp: KSA parks it the clean way as soon as it stands quiet on its springs (its own hook held it badly: the driven one lost 10 cm, 11-05).</summary>
    public static void ParkForWarp(Vehicle v) => States.GetOrCreateValue(v).WarpParkAt = Environment.TickCount64 / 1000.0;

    /// <summary>Not to be parked for now.</summary>
    public static void KeepAwake(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        s.RestFor = Environment.TickCount64 / 1000.0;
        s.ParkNow = false;
        if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
    }

    public static void Unfollow(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        s.SlotOn = false;
        s.CmdY = s.CmdZ = s.CmdW = 0;
    }

    public static void SetRide(Vehicle v, double ride)
    {
        State s = States.GetOrCreateValue(v);
        s.RideGoal = ride;
        s.RestFor = Environment.TickCount64 / 1000.0;
        s.ParkNow = false;
        if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
    }

    public static double RideOf(Vehicle v) => States.TryGetValue(v, out State? s) ? s.Ride : StarAntGeo.RideCruise;
    public static double RideGoalOf(Vehicle v) => States.TryGetValue(v, out State? s) ? s.RideGoal : StarAntGeo.RideCruise;

    /// <summary>A saved game's wheels: at that height at once, no travel (11-06).</summary>
    public static void SetRideNow(Vehicle v, double ride, double goal)
    {
        State s = States.GetOrCreateValue(v);
        s.Ride = ride;
        s.RideGoal = goal;
    }

    // ------------------------------------------------------------------ locked to a crate (user 11-05: "fisicamente pegados, como imanes"): no springs and no tyres, the whole
    // team and the crate are one rigid body: each is put by its speeds exactly where the one pose says
    private const double LockDroop = 0.03;
    private const double PoseGain = 8, PoseMaxMs = 3, AttGain = 4;

    /// <summary>Where it must be, how the team is moving and turning. Off rails from here on.</summary>
    public static void Lock(Vehicle v, double3 ccf, double3 vel, double3 y, double3 up, double spin)
    {
        State s = States.GetOrCreateValue(v);
        s.HasOrder = false;
        s.SlotOn = false;
        s.SlotCcf = ccf;
        s.SlotVel = vel;
        s.SlotY = y;
        s.LockUp = up;
        s.LockSpin = spin;
        s.ParkNow = false;
        s.RestFor = Environment.TickCount64 / 1000.0;
        s.LockOn = true;
        HlsPark.ReleaseUnit(v);
        // every frame: KSA creates what it spawns already parked, and one call did not always hold (11-05: two of a team stayed behind)
        if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
    }

    public static void Unlock(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        if (!s.LockOn) return;
        s.LockOn = false;
        s.CmdY = s.CmdZ = s.CmdW = 0;
    }

    /// <summary>Puts a body where it must be, by setting its speeds: for the units of a team and for its crate.</summary>
    public static void DriveTo(Vehicle v, double dt, Celestial body, double3 target, double3 feed, double3 upWant, double3 yWant, double spin)
    {
        // a step of warp, before it is taken off: held as it is, no speed that would carry it far in such a step
        if (dt > MaxSpringDt * 2) { PhysicsStates held = v.GetPhysicsStatesMutable(); held.Kinematic.AngularVelocityPhys = double3.Zero; return; }
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 vel, out doubleQuat body2Ccf);
        doubleQuat ccf2Body = body2Ccf.Inverse(), body2Phys = st.Kinematic.Body2Phys;
        double3 err = target - pos;
        double e = err.Length();
        double3 want = feed + (e > 1e-6 ? err / e * Math.Min(e * PoseGain, PoseMaxMs) : double3.Zero);
        double r0 = pos.Length();
        double g = ((IParentBody)body).Mu / (r0 * r0);
        double3 dvCcf = want - vel + upWant * (g * dt);
        double3 xNow = new double3(1, 0, 0).Transform(body2Ccf), yNow = new double3(0, 1, 0).Transform(body2Ccf);
        double3 wCcf = (double3.Cross(xNow, upWant) + double3.Cross(yNow, yWant)) * AttGain + upWant * spin;
        if (!double.IsFinite(dvCcf.X + dvCcf.Y + dvCcf.Z + wCcf.X + wCcf.Y + wCcf.Z)) return;
        st.Kinematic.VelocityPhys += dvCcf.Transform(ccf2Body).Transform(body2Phys);
        st.Kinematic.AngularVelocityPhys = wCcf.Transform(ccf2Body).Transform(body2Phys);
    }

    private static void LockedStep(Vehicle v, State s, double dt, Celestial body)
    {
        DriveTo(v, dt, body, s.SlotCcf, s.SlotVel, s.LockUp, s.SlotY, s.LockSpin);
        // the wheels on the ground under them, turned the way the team goes
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        doubleQuat ccf2Body = body2Ccf.Inverse();
        double3 com = v.CenterOfMassAsmb, vb = s.SlotVel.Transform(ccf2Body), x = new(1, 0, 0);
        double wUp = s.LockSpin;
        for (int i = 0; i < StarAntGeo.Hubs.Length; i++)
        {
            var (hy, hz) = StarAntGeo.Hubs[i];
            double3 at = pos + (new double3(0, hy, hz) - com).Transform(body2Ccf);
            double rad = at.Length();
            double ground = body.GetTerrainHeightFromDirCcf(at / rad, true);
            if (CargoLift.FloorAt(at, out double onFloor)) ground = Math.Max(ground, onFloor);
            double3 upLocal = at / rad;
            double hubOver = (rad - body.MeanRadius - ground) / Math.Max(double3.Dot(upLocal, s.LockUp), 0.5);
            s.Press[i] = Math.Max(s.Ride - hubOver, -LockDroop);
            double3 want = new double3(0, vb.Y, vb.Z) + double3.Cross(x * wUp, new double3(0, hy, hz));
            double speed = Math.Sqrt(want.Y * want.Y + want.Z * want.Z);
            if (speed > 0.02)
            {
                double goal = Math.Atan2(want.Z, want.Y), d = Math.IEEERemainder(goal - s.Steer[i], Math.PI);
                s.Steer[i] = Ramp(s.Steer[i], s.Steer[i] + d, SteerRate * dt);
                s.Dir[i] = Math.Cos(goal - s.Steer[i]) >= 0 ? 1 : -1;
                s.Spin[i] += s.Dir[i] * speed / StarAntGeo.WheelR * dt;
            }
        }
        PoseWheels(s);
    }

    private const double SlotGain = 1.5, SlotMaxMs = MaxSpeed;

    // ------------------------------------------------------------------ on rails (StarAntRail): the same commands as in physics, the body put where they take it, on the ground
    private const double RailSubStep = 0.05;

    /// <summary>One warp step on rails: locked to a team, exactly where the team says; following a place or an order, its own commands integrated in short sub-steps over the
    /// ground (height from the terrain or the lift's floor, tilt from it); the wheels turn and the battery drains as they would. KSA's surface path then takes the new place.</summary>
    private static void RailStep(Vehicle v, State s, double dt, Celestial body)
    {
        if (!(dt > 0)) return;
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat q);
        double3 com = v.CenterOfMassAsmb;
        double3 fwd = new double3(0, 1, 0).Transform(q);
        bool any = s.LockOn || s.SlotOn || s.HasOrder || Math.Abs(s.CmdY) + Math.Abs(s.CmdZ) + Math.Abs(s.CmdW) > 1e-4 || Math.Abs(s.Ride - s.RideGoal) > 1e-4;
        double travelled = 0;
        if (!any)
        {
            // idle: held where it stands, on the ground - an absolute place every step, so a step of physics in between can never add up to a sink
            q = OnGround(body, ref pos, fwd, s.Ride - SpringSag + com.X);
            st.UpdateFromSurface(Universe.GetElapsedTime(), body, pos, q, st.Props.Situation);
            return;
        }
        if (s.LockOn)
        {
            s.Ride = Ramp(s.Ride, s.RideGoal, RideRate * dt);
            // the team's place for the end of this step (StarAntCarry sets it each frame, with the team's speed)
            pos = s.SlotCcf + s.SlotVel * dt;
            double3 up = double3.Normalize(s.LockUp);
            double3 y = s.SlotY - up * double3.Dot(s.SlotY, up);
            if (y.Length() > 1e-6) fwd = double3.Normalize(y);
            q = KittenJeb.Modules.DockJets.FromAxes(up, fwd, double3.Cross(up, fwd));
            travelled = s.SlotVel.Length() * dt;
        }
        else
        {
            double pct = BatteryFraction(v);
            for (double left = dt; left > 1e-9;)
            {
                double h = Math.Min(left, RailSubStep);
                left -= h;
                s.Ride = Ramp(s.Ride, s.RideGoal, RideRate * h);
                if (s.SlotOn) ApplySlotAt(s, pos, q, h);
                else
                {
                    double sp = 0, w = 0;
                    if (!(s.HasOrder && pct > 0 && FollowOrderAt(v, s, pos, q, h, out sp, out w))) { sp = 0; w = 0; }
                    s.CmdY = Ramp(s.CmdY, sp, Accel * h);
                    s.CmdZ = Ramp(s.CmdZ, 0, Accel * h);
                    s.CmdW = Ramp(s.CmdW, w, Accel * h);
                }
                double3 upNow = new double3(1, 0, 0).Transform(q), side = new double3(0, 0, 1).Transform(q);
                fwd = new double3(0, 1, 0).Transform(q);
                pos += (fwd * s.CmdY + side * s.CmdZ) * h;
                travelled += Math.Sqrt(s.CmdY * s.CmdY + s.CmdZ * s.CmdZ) * h;
                // + turns Y towards Z, about up
                double a = s.CmdW * h;
                fwd = fwd * Math.Cos(a) + double3.Cross(upNow, fwd) * Math.Sin(a);
                q = OnGround(body, ref pos, fwd, s.Ride - SpringSag + com.X);
            }
            Drain(v, (IdleW + DriveWPerMs * travelled / dt) * dt);
        }
        // the wheels roll with the distance (the look; their real job is the physics')
        for (int i = 0; i < 4; i++) s.Spin[i] += travelled / StarAntGeo.WheelR;
        PoseWheels(s);
        st.UpdateFromSurface(Universe.GetElapsedTime(), body, pos, q, st.Props.Situation);
    }

    /// <summary>Its centre of mass 'over' over the ground under its four wheels (terrain or the lift's floor), tilted along it, its nose along 'fwd'.</summary>
    private static doubleQuat OnGround(Celestial body, ref double3 pos, double3 fwd, double over)
    {
        double3 p0 = pos, radial = double3.Normalize(p0);
        fwd = double3.Normalize(fwd - radial * double3.Dot(fwd, radial));
        double3 side = double3.Cross(radial, fwd);
        double G(double a, double b)
        {
            double3 at = p0 + fwd * a + side * b;
            double g = body.GetTerrainHeightFromDirCcf(double3.Normalize(at), true);
            return CargoLift.FloorAt(at, out double floor) ? Math.Max(g, floor) : g;
        }
        double hy = StarAntGeo.Hubs[0].Y, hz = Math.Abs(StarAntGeo.Hubs[0].Z);
        double pp = G(hy, hz), pm = G(hy, -hz), mp = G(-hy, hz), mm = G(-hy, -hz);
        double3 up = double3.Normalize(radial - fwd * ((pp + pm - mp - mm) / (4 * hy)) - side * ((pp + mp - pm - mm) / (4 * hz)));
        pos = radial * (body.MeanRadius + (pp + pm + mp + mm) / 4 + over);
        double3 y = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        return KittenJeb.Modules.DockJets.FromAxes(up, y, double3.Cross(up, y));
    }

    private static void ApplySlot(Vehicle v, State s, double dt)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        ApplySlotAt(s, pos, body2Ccf, dt);
    }

    private static void ApplySlotAt(State s, double3 pos, doubleQuat body2Ccf, double dt)
    {
        doubleQuat ccf2Body = body2Ccf.Inverse();
        double3 to = (s.SlotCcf - pos).Transform(ccf2Body), ff = s.SlotVel.Transform(ccf2Body), yb = s.SlotY.Transform(ccf2Body);
        double wy = ff.Y + SlotGain * to.Y, wz = ff.Z + SlotGain * to.Z, sp = Math.Sqrt(wy * wy + wz * wz);
        if (sp > SlotMaxMs) { wy *= SlotMaxMs / sp; wz *= SlotMaxMs / sp; }
        s.CmdY = Ramp(s.CmdY, wy, Accel * dt);
        s.CmdZ = Ramp(s.CmdZ, wz, Accel * dt);
        s.CmdW = Ramp(s.CmdW, Math.Clamp(Math.Atan2(yb.Z, yb.Y) * TurnGain, -MaxTurn, MaxTurn), Accel * dt);
    }

    /// <summary>Does it have somewhere to be.</summary>
    public static bool IsMoving(Vehicle v) => States.TryGetValue(v, out State? s) && (s.HasOrder || s.SlotOn || s.LockOn);

    /// <summary>On the main thread, one a frame: those that were blocked plan again, what moves being a wall this time.</summary>
    public static void PlanAgain(Vehicle v)
    {
        if (!States.TryGetValue(v, out State? s) || !s.WantPlan || !s.HasOrder) return;
        s.WantPlan = false;
        s.Path = StarAntNav.Plan(CcfOf(v), s.OrderCcf, StarAntNav.UnitRadius, new HashSet<Vehicle> { v }, moving: true);
        s.PathAt = 0;
    }

    public static bool WantsPlan(Vehicle v) => States.TryGetValue(v, out State? s) && s.WantPlan;

    public static double3? OrderOf(Vehicle v) => States.TryGetValue(v, out State? s) && s.HasOrder ? s.OrderCcf : null;

    private static void NextRide(State s) =>
        s.RideGoal = s.RideGoal < StarAntGeo.RideCruise - 0.01 ? StarAntGeo.RideCruise : s.RideGoal < StarAntGeo.RideHigh - 0.01 ? StarAntGeo.RideHigh : StarAntGeo.RideLow;

    public static void CycleRide(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        if (s.LockOn || StarAntCarry.OfAnt(v) != null) return;   // locked under a crate its height is the team's (11-05: they went on with their bodies on the ground)
        NextRide(s);
        s.RestFor = Environment.TickCount64 / 1000.0;
        s.ParkNow = false;
        if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
    }

    /// <summary>The speed and turn that take it to its order: it turns towards it and drives, slowing as it gets there, backing if it is close behind; others in the way push the line it
    /// takes. False when it has arrived, or gave up: 45 s of no progress would have it pushing forever against what blocks it.</summary>
    private static bool FollowOrder(Vehicle v, State s, out double speed, out double turn)
    {
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        return FollowOrderAt(v, s, pos, body2Ccf, double.NaN, out speed, out turn);
    }

    /// <summary>headDt: the game time of this step on rails (the heading's smoothing goes by it; NaN = the wall clock, as in physics). On rails nothing is ever stuck against
    /// anything: no backing out (1.6 s of the wall clock is minutes of game time at x100).</summary>
    private static bool FollowOrderAt(Vehicle v, State s, double3 pos, doubleQuat body2Ccf, double headDt, out double speed, out double turn)
    {
        speed = turn = 0;
        bool rail = !double.IsNaN(headDt);
        doubleQuat ccf2Body = body2Ccf.Inverse();
        double3 to = (s.OrderCcf - pos).Transform(ccf2Body);
        double dist = Math.Sqrt(to.Y * to.Y + to.Z * to.Z), wall = Environment.TickCount64 / 1000.0;
        if (dist < s.OrderBest - 0.2) { s.OrderBest = dist; s.OrderAt = wall; s.Tries = 0; }
        if (!rail && wall < s.BackUntil)
        {
            speed = -BackMs * s.BackDir;
            turn = s.BackTurn * MaxTurn;
            return true;
        }
        if (!rail && wall - s.OrderAt > StuckS * (s.Tries + 1) && s.Tries < MaxTries)
        {
            s.Tries++;
            s.BackDir = s.CmdY >= 0 ? 1 : -1;
            s.BackTurn = s.Tries % 2 == 0 ? 1 : -1;
            s.BackUntil = wall + BackS;
            return true;
        }
        if (dist < ArriveM || wall - s.OrderAt > ReachedAfterS)
        {
            s.HasOrder = false;
            return false;
        }
        // the next point of its plan
        double3 path = s.Path != null && s.PathAt < s.Path.Length ? s.Path[s.PathAt] : s.OrderCcf;
        double3 toPoint = (path - pos).Transform(ccf2Body);
        double pointDist = Math.Sqrt(toPoint.Y * toPoint.Y + toPoint.Z * toPoint.Z);
        if (s.Path != null && s.PathAt < s.Path.Length - 1 && pointDist < NextPointM)
        {
            s.PathAt++;
            path = s.Path[s.PathAt];
            toPoint = (path - pos).Transform(ccf2Body);
            pointDist = Math.Sqrt(toPoint.Y * toPoint.Y + toPoint.Z * toPoint.Z);
        }
        double y = toPoint.Y / Math.Max(pointDist, 1e-6), z = toPoint.Z / Math.Max(pointDist, 1e-6);
        // traffic: it does not dodge, it gives way. To one in front that stands still or that goes first. The one that goes first only stops when it has to; if nothing changes it plans again
        bool blocked = false;
        if (dist > GoalNoTrafficM)
            foreach (var (other, ccf, keepOut) in StarAntRts.Around)
            {
                if (other == v || keepOut != StarAntRts.KeepUnit) continue;
                double3 rel = (ccf - pos).Transform(ccf2Body);
                double d = Math.Sqrt(rel.Y * rel.Y + rel.Z * rel.Z);
                if (d > YieldM || d < 1e-3) continue;
                if ((rel.Y * y + rel.Z * z) / d < AheadCos) continue;
                bool moving = IsMoving(other);
                bool first = string.CompareOrdinal(v.Id, other.Id) < 0;
                if (moving ? (first ? d < StopM : true) : d < StopM) { blocked = true; break; }
            }
        if (blocked)
        {
            if (s.WaitSince == 0) s.WaitSince = wall;
            s.OrderAt = wall;
            if (wall - s.WaitSince > ReplanWaitS) { s.WantPlan = true; s.WaitSince = wall; }
            speed = 0;
            turn = 0;
            return true;
        }
        s.WaitSince = 0;
        double norm = Math.Sqrt(y * y + z * z);
        if (norm > 1e-6) { y /= norm; z /= norm; }
        double blend = Math.Min(HeadRate * (rail ? headDt : Math.Max(wall - s.HeadAt, 0)), 1);
        s.HeadAt = wall;
        s.HeadY += (y - s.HeadY) * blend;
        s.HeadZ += (z - s.HeadZ) * blend;
        double angle = Math.Atan2(s.HeadZ, s.HeadY), dir = 1;
        if (s.Backing ? Math.Abs(angle) > 1.3 && pointDist < BackUpM + 1 : Math.Abs(angle) > 2.4 && pointDist < BackUpM) s.Backing = true;
        else s.Backing = false;
        if (s.Backing)
        {
            dir = -1;
            angle -= Math.Sign(angle) * Math.PI;
        }
        double c = Math.Max(0, Math.Cos(angle));
        speed = dir * Math.Min(MaxSpeed, SlowGain * pointDist + (s.Path != null && s.PathAt < s.Path.Length - 1 ? 0.8 : 0.2)) * c * c;
        turn = Math.Clamp(angle * TurnGain, -MaxTurn, MaxTurn);
        return true;
    }

    /// <summary>The speed up that leaves a body at its height after a step of this long. KSA lets gravity pull all through the step: the whole g dt given at its start, as until 427, carried it up by g dt2 / 2 (2 cm in a
    /// step at x3; 8 m in one of 2 s on Mars).</summary>
    internal static double Hover(double g, double dt) => g * dt / 2;

    internal static double SetDown(double dt) => dt > 0.5 ? 8 : 0.3;          // from how high it is put straight on the ground: under warp any hop; with only few frames a second it comes down in sight

    private static double Ramp(double now, double goal, double step) => now + Math.Clamp(goal - now, -step, step);

    private static void Step(Vehicle v, double dt)
    {
        var s = States.GetOrCreateValue(v);
        s.DiagSteps++; s.DiagDt = dt; MaxDt = Math.Max(MaxDt, dt); s.DiagAt = Environment.TickCount64 / 1000.0; s.DiagExit = "start";
        if (!s.Found)
        {
            FindWheels(v, s);
            // a new unit starts charged; one from a saved game keeps what it had, even empty (11-06)
            if (BatteryFraction(v) <= 0 && !StarAntSave.Known(v.Id)) HlsPower.FillBattery(v);
            double kept = VirtualAnts.TakeBattery(v.Id);
            if (kept >= 0) Drain(v, (1 - kept) * BatteryCapacityJ);
        }
        if (!v.HasPhysicsBubble || v.Parent is not Celestial body) { s.DiagExit = "no bubble"; return; }
        // StarAntRail: on rails, moved by its own orders over the ground; waiting for the rails, still
        if (StarAntRail.Wanted && v.Situation.IsOnRails())
        {
            if (StarAntRail.Engaged) { RailStep(v, s, dt, body); s.DiagExit = "rail"; }
            else s.DiagExit = "waiting for the rails";
            return;
        }
        // in time warp HlsPark holds it where it stands
        if (s.LockOn) { s.Ride = Ramp(s.Ride, s.RideGoal, RideRate * dt); LockedStep(v, s, dt, body); s.DiagExit = "locked"; return; }
        if (HlsPark.IsParked(v)) { s.CmdY = s.CmdZ = s.CmdW = 0; s.DiagExit = "parked by warp"; return; }

        ThrusterMapFlags f = default;
        bool mine = Program.ControlledVehicle == v;
        if (mine && !StarAntRts.On) { try { f = v.GetThrusterFlags(); } catch { } }
        double ahead = (f.HasFlag(ThrusterMapFlags.PitchDown) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.PitchUp) ? 1 : 0);
        double side = (f.HasFlag(ThrusterMapFlags.YawLeft) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.YawRight) ? 1 : 0);   // a turn about up: + takes Y towards Z, to the left seen from above
        double turn = (f.HasFlag(ThrusterMapFlags.RollLeft) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.RollRight) ? 1 : 0);
        if (mine && !StarAntRts.On && !s.LockOn && !ImGui.GetIO().WantCaptureKeyboard && ImGui.IsKeyPressed(ImGuiKey.R)) NextRide(s);
        s.Ride = Ramp(s.Ride, s.RideGoal, RideRate * dt);

        // like a car: the wheel is turned, and the car turns as it rolls, by its speed. Q/E, still, turn it on the spot
        double pct = BatteryFraction(v);
        if (TestAhead != 0) ahead = TestAhead;
        if (pct <= 0) ahead = turn = side = 0;
        double orderW = 0;
        if (s.SlotOn) ApplySlot(v, s, dt);
        else
        {
        if (s.HasOrder && ahead == 0 && side == 0 && turn == 0 && pct > 0 && FollowOrder(v, s, out double orderY, out orderW))
            ahead = orderY / MaxSpeed;
        s.CarSteer = Ramp(s.CarSteer, side * MaxSteer, SteerSpeed * dt);
        s.CmdY = Ramp(s.CmdY, ahead * MaxSpeed, Accel * dt);
        s.CmdZ = 0;
        double spot = turn * MaxTurn * (Math.Abs(s.CmdY) < 0.3 ? 1 : 0) + orderW;
        // the Moon's weak grip sets how sharply it can turn at speed: asked for more it only spun (log 11-05: 2 rad/s at 3 m/s, forward speed gone)
        double rate = s.CmdY * Math.Tan(s.CarSteer) / WheelBase, rateMax = TurnGrip * Grip * s.G / Math.Max(Math.Abs(s.CmdY), 0.1);
        s.CmdW = Ramp(s.CmdW, Math.Clamp(rate, -rateMax, rateMax) + spot, Accel * dt);
        }
        Drain(v, (IdleW + DriveWPerMs * Math.Abs(s.CmdY)) * dt);
        bool asked = s.HasOrder || s.SlotOn || Math.Abs(s.CmdY) + Math.Abs(s.CmdZ) + Math.Abs(s.CmdW) > 1e-3 || Math.Abs(s.Ride - s.RideGoal) > 1e-4;

        // parked: KSA rails what stands still, and it costs nothing until it is asked to move
        bool railed = v.Situation.IsOnRails();
        // parked and lower than it should stand: awake, the springs lift it
        if (railed && !asked && v.GetRadarAltitude() < s.Ride - SpringSag + v.CenterOfMassAsmb.X - RestGap) asked = true;
        if (railed && !asked) { s.DiagExit = "on rails"; return; }
        s.DiagExit = "ran";

        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 posCcf, out double3 velCcf, out doubleQuat body2Ccf);
        doubleQuat ccf2Body = body2Ccf.Inverse();
        doubleQuat body2Phys = st.Kinematic.Body2Phys;
        double3 spinBody = st.Kinematic.AngularVelocityPhys.Transform(body2Phys.Inverse());
        double3 velBody = velCcf.Transform(ccf2Body);
        double3 com = v.CenterOfMassAsmb;
        double mass = v.TotalMass;
        double r0 = posCcf.Length();
        double g = ((IParentBody)body).Mu / (r0 * r0);
        s.G = g;
        double share = mass / StarAntGeo.Hubs.Length;
        double k = share * g / SpringSag;
        double damp = 2 * Damping * Math.Sqrt(k * share);
        MaxDt = Math.Max(MaxDt, dt);
        if (dt > MaxSpringDt)
        {
            // a step too long for a spring (few fps): the speeds are set outright, whatever its length. Never left to fall
            double ground0 = body.GetTerrainHeightFromDirCcf(posCcf / r0, true);
            if (CargoLift.FloorAt(posCcf, out double onFloor0)) ground0 = Math.Max(ground0, onFloor0);
            double h0 = r0 - body.MeanRadius - ground0;
            double3 up0 = (posCcf / r0).Transform(ccf2Body);
            double vn0 = double3.Dot(velBody, up0);
            double3 goal0 = new double3(0, 1, 0) * s.CmdY;
            goal0 -= up0 * double3.Dot(goal0, up0);
            // h0 is the height of the centre of mass: the belly is com.X under it, and at rest it sags on the springs
            double gap0 = s.Ride - SpringSag + com.X - h0;
            // with nothing to do it is put down there, still, on KSA's rails (428)
            if (!asked && !railed && up0.X > RestUp && Math.Abs(gap0) < SetDown(dt))
            {
                st.UpdateFromSurface(st.Origin.Time, body, posCcf + posCcf / r0 * gap0, body2Ccf, Situation.Landed);
                s.Motion = 0; s.ParkNow = true; return;
            }
            double3 dv0 = up0 * (Math.Clamp(gap0 / Math.Max(dt, 0.2), -1, 1) + Hover(g, dt) - vn0) + goal0 - (velBody - up0 * vn0);
            double3 dw0 = up0 * s.CmdW - spinBody;
            if (!double.IsFinite(dv0.X + dv0.Y + dv0.Z + dw0.X + dw0.Y + dw0.Z)) return;
            if (asked && railed && !StarAntRail.Wanted) v.TakeOffRails();
            st.Kinematic.VelocityPhys += dv0.Transform(body2Phys);
            st.Kinematic.AngularVelocityPhys += dw0.Transform(body2Phys);
            PoseWheels(s);
            Rest(s, mine, asked, velBody.Length() + spinBody.Length(), Math.Abs(gap0) < RestGap && up0.X > RestUp);
            return;
        }

        double3 linear = double3.Zero, angular = double3.Zero, upSum = double3.Zero;
        double sumLoad = 0;
        double3 x = new(1, 0, 0), y = new(0, 1, 0), z = new(0, 0, 1);
        for (int i = 0; i < StarAntGeo.Hubs.Length; i++)
        {
            var (hy, hz) = StarAntGeo.Hubs[i];
            double3 hub = new double3(0, hy, hz) - com;
            double3 at = posCcf + hub.Transform(body2Ccf);
            double rad = at.Length();
            double3 dir = at / rad;
            double ground = body.GetTerrainHeightFromDirCcf(dir, true);
            if (CargoLift.FloorAt(at, out double onFloor)) ground = Math.Max(ground, onFloor);
            double h = rad - body.MeanRadius - ground;
            double3 up = dir.Transform(ccf2Body);
            double upX = double3.Dot(up, x);
            if (!(upX > 0.2)) { s.Press[i] = 0; continue; }
            double c = s.Ride - h * upX;                   // how far the wheel is pressed in
            // where this wheel must go
            double3 r = new(0, hy, hz);
            double3 want = y * s.CmdY + z * s.CmdZ + double3.Cross(x * s.CmdW, r);
            double speed = Math.Sqrt(want.Y * want.Y + want.Z * want.Z);
            if (speed > 0.02)
            {
                double goal = Math.Atan2(want.Z, want.Y), d = Math.IEEERemainder(goal - s.Steer[i], Math.PI);   // the shortest way, ahead or backing
                s.Steer[i] = Ramp(s.Steer[i], s.Steer[i] + d, SteerRate * dt);
                s.Dir[i] = Math.Cos(goal - s.Steer[i]) >= 0 ? 1 : -1;
            }
            double3 velHub = velBody + double3.Cross(spinBody, hub);
            double along = velHub.Y * Math.Cos(s.Steer[i]) + velHub.Z * Math.Sin(s.Steer[i]);
            s.Spin[i] += along / StarAntGeo.WheelR * dt;
            s.Press[i] = Math.Max(c, 0);
            if (c <= 0) continue;
            double vn = double3.Dot(velHub, up);
            double load = Math.Clamp(k * c - damp * vn, 0, 4 * share * g);
            double3 j = up * (load * dt);
            linear += j;
            angular += double3.Cross(hub, j);
            sumLoad += load;
            upSum += up;
        }
        // the tyres, all together: the whole unit towards the speed and the turn it is asked for, as far as the grip on the ground goes. Wheel by wheel
        // they fought each other through the turn and it spun away (user 11-05)
        double3 groundUp = upSum.Length() > 1e-6 ? upSum * (1 / upSum.Length()) : x;
        double vnCom = double3.Dot(velBody, groundUp);
        double3 wantV = y * s.CmdY + z * s.CmdZ;
        wantV -= groundUp * double3.Dot(wantV, groundUp);
        double3 slipV = wantV - (velBody - groundUp * vnCom);
        double3 tyre = slipV * (mass * Settle);
        double limit = Grip * sumLoad * dt, tl = tyre.Length();
        if (tl > limit && tl > 0) tyre *= limit / tl;
        linear += tyre;
        double wUp = double3.Dot(spinBody, groundUp);
        double iUp = v.TotalMassPropsBody.Inertia.XX;
        double turnL = Math.Clamp((s.CmdW - wUp) * iUp * Settle, -limit * 0.6, limit * 0.6);
        angular += groundUp * turnL;
        Symmetric3x3 inv = Symmetric3x3.Invert(v.TotalMassPropsBody.Inertia);
        double3 dv = linear / mass;
        double3 dw = new(inv.XX * angular.X + inv.YX * angular.Y + inv.ZX * angular.Z,
                         inv.YX * angular.X + inv.YY * angular.Y + inv.ZY * angular.Z,
                         inv.ZX * angular.X + inv.ZY * angular.Y + inv.ZZ * angular.Z);
        if (!double.IsFinite(dv.X + dv.Y + dv.Z + dw.X + dw.Y + dw.Z)) return;
        if (asked && railed && !StarAntRail.Wanted) v.TakeOffRails();
        st.Kinematic.VelocityPhys += dv.Transform(body2Phys);
        st.Kinematic.AngularVelocityPhys += dw.Transform(body2Phys);
        PoseWheels(s);
        s.DiagLoad = sumLoad; s.DiagUp = double3.Dot(groundUp, x); s.DiagPressed = Array.FindAll(s.Press, q => q > 0).Length;
        // standing on its springs, upright: never parked sunk or tilted (user 11-05, a knocked one stayed half in the ground)
        Rest(s, mine, asked, velBody.Length() + spinBody.Length(), Math.Abs(sumLoad - mass * g) < 0.25 * mass * g && double3.Dot(groundUp, x) > RestUp);
        double wall = Environment.TickCount64 / 1000.0;
        if (mine && wall >= s.LogAt && (ahead != 0 || side != 0 || turn != 0))
        {
            s.LogAt = wall + 1;
            bool scrape = false;
            try { scrape = v.Situation.HasTerrainContact(); } catch { }
            Log.Info($"StarAnt '{v.Id}': keys {ahead:0}/{side:0}/{turn:0}, asked {s.CmdY:0.0} {s.CmdZ:0.0} {s.CmdW:0.00}, speed along {velBody.Y:0.00} across {velBody.Z:0.00}, spin {wUp:0.00}, load {sumLoad:0} N, hull on ground {scrape}, ride {s.Ride:0.00}");
        }
        if (!s.Logged)
        {
            s.Logged = true;
            Log.Info($"StarAnt '{v.Id}': {mass:0} kg, g {g:0.00}, spring {k:0} N/m, wheels found {Array.FindAll(s.Wheels, q => q != null).Length}");
        }
    }

    // ------------------------------------------------------------------ battery and its displays
    /// <summary>The share of the battery left, 0..1.</summary>
    public static double BatteryFraction(Vehicle v)
    {
        double have = 0, cap = 0;
        PartTree tree = v.Parts;
        if (tree.States.TryGetTypeList(out ModuleStateful<Battery, BatteryState, EmptyStruct, EmptyStruct>.StateList bats))
            foreach (Battery b in tree.Modules.Get<Battery>())
            {
                have += bats.GetModuleAndAllMutableStatesForInitialization(b).State.Charge.Value();
                cap += b.MaximumCapacity.Value();
            }
        return cap > 0 ? Math.Clamp(have / cap, 0, 1) : 0;
    }

    /// <summary>Puts energy into its battery (the lift's inductive pad, 11-06); returns what it took.</summary>
    public static double Charge(Vehicle v, double joules) => joules <= 0 ? 0 : BatteryEdit.Add(v, joules);   // (KSA 6067: BatteryEdit)

    private static void Drain(Vehicle v, double joules) { if (joules > 0) BatteryEdit.Add(v, -joules); }

    private static readonly bool[][] Digits =
    {
        new[] { true, true, true, true, true, true, false }, new[] { false, true, true, false, false, false, false }, new[] { true, true, false, true, true, false, true },
        new[] { true, true, true, true, false, false, true }, new[] { false, true, true, false, false, true, true }, new[] { true, false, true, true, false, true, true },
        new[] { true, false, true, true, true, true, true }, new[] { true, true, true, false, false, false, false }, new[] { true, true, true, true, true, true, true },
        new[] { true, true, true, true, false, true, true },
    };

    private const double DisplayRange = 8, DispZ = 0.502, DispH = 0.113, DispY = 0.145, DispHalfH = 0.032;

    /// <summary>The percentage on both flanks: segments and a bar in the display's plane, on the picture (as the HLS screens are), for every StarAnt near the camera with that side towards it.</summary>
    public static void DrawDisplays()
    {
        try
        {
            if (Universe.CurrentSystem == null) return;
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            float2 origin = vp.Position;
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v is KittenEva || !Is(v)) continue;
                double3 hostEgo = cam.GetPositionEgo(v);
                if (hostEgo.Length() > DisplayRange) continue;
                doubleQuat a2e = v.Asmb2Ego;
                double3 com = v.CenterOfMassAsmb;
                double pct = BatteryFraction(v) * 100;
                foreach (double side in new[] { -1.0, 1.0 })
                {
                    double3 Ego(double h, double y) => hostEgo + (new double3(h, y, side * DispZ) - com).Transform(a2e);
                    double3 normal = new double3(0, 0, side).Transform(a2e);
                    if (double3.Dot(normal, -Ego(DispH, 0)) <= 0) continue;
                    double3 c0 = Ego(DispH, 0);
                    if (float.IsNaN(cam.EgoToScreen(c0).X)) continue;
                    // reading from outside, left to right along the flank
                    double dir = side > 0 ? -1 : 1;
                    float2 P(double u, double w) => origin + cam.EgoToScreen(Ego(DispH + w * DispHalfH, u * DispY * dir));
                    void Q(double u0, double w0, double u1, double w1, ImColor8 c) => dl.AddQuadFilled(P(u0, w0), P(u1, w0), P(u1, w1), P(u0, w1), c);
                    ImColor8 col = pct > 40 ? new ImColor8(90, 225, 140, 255) : pct > 15 ? new ImColor8(255, 184, 48, 255) : new ImColor8(255, 72, 62, 255);
                    ImColor8 dim = new(40, 46, 52, 255);
                    // the bar on the right of the digits, ten cells
                    for (int i = 0; i < 10; i++)
                    {
                        double u0 = 0.18 + i * 0.081;
                        Q(u0, -0.7, u0 + 0.06, 0.7, pct >= (i + 0.5) * 10 ? col : dim);
                    }
                    // digits on the left, %
                    string t = Math.Round(pct).ToString("0", System.Globalization.CultureInfo.InvariantCulture).PadLeft(3);
                    double w = 0.17, gap = 0.05, x0 = -0.95;
                    for (int d = 0; d < t.Length; d++)
                    {
                        double x = x0 + d * (w + gap);
                        if (t[d] == ' ') continue;
                        bool[] sg = Digits[t[d] - '0'];
                        double th = 0.14, tw = 0.03;
                        if (sg[0]) Q(x, 0.85 - th, x + w, 0.85, col);
                        if (sg[1]) Q(x + w - tw, 0, x + w, 0.85, col);
                        if (sg[2]) Q(x + w - tw, -0.85, x + w, 0, col);
                        if (sg[3]) Q(x, -0.85, x + w, -0.85 + th, col);
                        if (sg[4]) Q(x, -0.85, x + tw, 0, col);
                        if (sg[5]) Q(x, 0, x + tw, 0.85, col);
                        if (sg[6]) Q(x, -th / 2, x + w, th / 2, col);
                    }
                    // the sign: a small square, a slash, a small square
                    double px = x0 + 3 * (w + gap);
                    Q(px, 0.35, px + 0.05, 0.85, col);
                    Q(px + 0.09, -0.85, px + 0.14, -0.35, col);
                    dl.AddQuadFilled(P(px, -0.85), P(px + 0.03, -0.85), P(px + 0.14, 0.85), P(px + 0.11, 0.85), col);
                }
            }
        }
        catch (Exception ex)
        {
            if (_complained) return;
            _complained = true;
            Log.Error("StarAnt displays failed", ex);
        }
    }

    private static void FindWheels(Vehicle v, State s)
    {
        s.Found = true;
        foreach (Part p in v.Parts.Parts)
        {
            if (p.Template.Id != StarAntGeo.Part) continue;
            foreach (Part sp in p.SubParts)
                for (int i = 0; i < StarAntGeo.Wheels.Length; i++)
                {
                    if (sp.Id == StarAntGeo.Wheels[i]) s.Wheels[i] = sp;
                    if (sp.Id == StarAntGeo.Forks[i]) s.Forks[i] = sp;
                }
        }
    }

    private static void PoseWheels(State s)
    {
        for (int i = 0; i < s.Wheels.Length; i++)
        {
            if (s.Wheels[i] is not Part w) continue;
            var (hy, hz) = StarAntGeo.Hubs[i];
            // no further up than its travel, whatever the spring is pressed by (a knock, user 11-05: the rods came out through the roof). At the top of its travel: the rod just under the deck
            w.PositionParentAsmb = new double3(Math.Min(StarAntGeo.WheelR - s.Ride + s.Press[i], StarAntGeo.WheelR - StarAntGeo.RideLow), hy, hz);
            doubleQuat steer = doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), s.Steer[i]);
            doubleQuat spin = doubleQuat.CreateFromAxisAngle(new double3(0, 0, 1), s.Spin[i]);
            w.Asmb2ParentAsmb = doubleQuat.Concatenate(spin, steer);
            if (s.Forks[i] is Part k)
            {
                k.PositionParentAsmb = w.PositionParentAsmb;
                k.Asmb2ParentAsmb = steer;
            }
        }
    }
}
