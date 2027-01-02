using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using C = KittenJeb.Game.OptimusCrateGeo;
using O = KittenJeb.Game.OptimusGeo;
using KittenJeb.Game.Base;

namespace KittenJeb.Game;

/// <summary>
/// The Optimus robots (user 11-06, docs/OPTIMUS.md): 14 in each crate, named after it ("Optimus 1-3" = crate 1, place 3).
///  - In its place, a robot hangs on its seat with its back on the charging port (it charges from the crate's bank). It is drawn, not a vehicle.
///  - Sent out, it steps down off its foot rest, walks to the aisle, along it, out of the door and down the ramp - drawn and posed by code in the crate's frame -
///    and at the foot of the ramp it becomes a real body in the very same place and pose: a KSA character (KittenEva) with the KJ_OPTIMUS part (its capsule
///    collides, KSA's kitten locomotion walks it). It walks on to its spot in front of the crate.
///  - Real, it is controlled as a kitten (WASD, V first person) or as an RTS unit (StarAntRts: select, right click), and its battery drains as it works.
///  - Called back, it walks to the foot of the ramp, becomes drawn again there, walks up, in, to its place, turns, steps up onto its foot rest: back on charge.
/// Every robot is drawn the same way: its 15 segments (KJ_OPTVIS) instanced, posed by OptimusAnim. The kitten model of the KittenEva is never drawn.
/// </summary>
internal static partial class Optimus
{
    public enum Where { Seat, Inside, Out }
    public enum FallState { None, Down, GettingUp }

    public sealed class Bot
    {
        public string Name = "";                    // "1-3"
        public string CrateId = "";
        public int CrateNumber, Seat;
        public Where At = Where.Seat;
        public double Battery = 1.0, TempC = 15;
        public readonly OptimusAnim Anim;
        // drawn in the crate (Seat / Inside): its feet and heading in the crate's Blender frame
        public double3 KinPos;
        public double KinYaw;
        public List<double3> Path = new();
        public int PathAt;
        public bool Outward;                         // Inside: walking out (true) or in
        public double WaitUntil;
        // real
        public KittenEva? Body;
        public double3? Goal;                        // where it walks to (Ccf)
        public string Task = "STANDBY";
        public bool Returning, ToPort, Backing;
        public double3 LastCcf;
        public bool HasLast;
        public double Since;
        // falling and getting up (user 11-10)
        public FallState Fall;
        public double FallAt, GetUpT;
        public double3 GetUpOrigin, GetUpFwd;        // Ccf: where its feet end up, the way it ends up facing
        public ThrusterMapFlags GetUpMove;           // the body (already upright under the drawn robot) steps to where the feet end up
        public bool GetUpBack;
        public double PushUntil;                     // TRIP: tipped over on purpose (to see it get up)
        // jumping by hand (user 11-10: possible, never by itself): crouch first, then the push
        public int Jump;                             // 0 none, 1 crouching, 2 pushing off
        public double JumpAt;
        public bool JumpLatch;                       // the key still held after a jump: no second one until it is let go
        // walking smarter (user 11-10): stuck -> a detour to one side; blocked for good -> gives up
        public double Speed, SlowFor, GoodFor, DetourUntil, UnstickWall, GhostUntil;
        public int Detours, DetourSide = 1;
        // the base (user 11-10, Game/Base): the tool in its hand, the part it carries, how it works, where it faces while working
        public Base.Tool Tool;
        public Base.Item Carry;
        public Base.Work WorkKind;
        public bool WorkHigh;
        public double3? FaceCcf;
        public double WalkScale = 1, YawOff;
        public int AssignedSite;
        public bool Hold;
        public bool HasJack;                         // pulling a pallet jack (user 11-10): folded in the crate, unfolded outside
        public double JackOutAt;                     // when it came out with it (it unfolds it first)
        public int LastSite;                         // the site of its last job (it stands clear of it while waiting for the next)
        public double3 SteerDir;
        public bool NavReplan;
        public double AirlockWait;
        public double NearGoalFor, ApproachScale = 1;     // slowing down at the goal (not overshooting it)                   // since when it waits at a habitat's airlock (wall clock; 0: not waiting)                            // under the player's orders (RTS): the base's AI leaves it alone until AUTO WORK or a site is clicked                     // RTS (user 11-10): right click on a site with robots selected - they work there until it is done
        public Base.Tool? ToolWant;                  // on its way into its crate for this tool (Base.Tool.None: putting its tool back)
        public double RackUntil;
        public double YieldAt;                       // when it last stepped aside (not again for 3 s)
        // walking under a big warp (user 11-12): on rails, put on the ground where its own walk takes it (as the mining machines)
        public bool RailOn;
        /// <summary>Parked on rails even if KSA does not call it Grounded (UpdateFrozen).</summary>
        public volatile bool ForcePark;
        /// <summary>11-20 (user: LOX and water "tan irregular"): where its rail steps took it is still good - kept when KSA takes it off rails for a
        /// moment under warp (x86400 -> x120: all fourteen re-read KSA's stale body, the T2's crew sent back 350 m to the colony and the refinery
        /// left with no crew). Dropped when it goes in, and once back in physics.</summary>
        public bool RailHas;
        /// <summary>11-20 warp fps: the terrain under it, kept for the frame while it stands where it stood (the same answer, asked once a frame
        /// instead of up to 240 times).</summary>
        public double3 GroundIn, GroundOut;
        public long GroundFrame = -1;
        public double3 RailPos, RailFwd;             // Ccf: where its body is (as KSA gives it), the way it faces
        public double RailHover;                     // its body over the terrain, measured when KSA parked it
        public double AirSince = double.NaN;         // off the ground without a jump since (game time)
        public int Fetched;                          // how often it was set back on it

        // a lunar robot (Farm/OptimusLunar.cs, 12-25): its factory; the crate whose racks it uses is its CrateId
        public bool Lunar;
        public int HomeSite, PortK = -1;
        /// <summary>The charging station it is going to or standing at, and its place there (RobotChargers); 0: its own port.</summary>
        public int ChargeSite, ChargeK;
        public int DockK = -1;                       // a lunar robot's dock at its factory while it charges there (Optimus.DockOf)
        public long ChargeRetry;
        public double NoPowerS;                      // plugged in and getting nothing since (game seconds)
        public long SpawnAsked, CrateLookAt;
        /// <summary>Its place in the rows by a crate or a site: behind the crate's own 14.</summary>
        public int Place => Lunar ? Seat + 14 : Seat;

        public Bot(int seed) { Anim = new OptimusAnim(seed); }
        public string VehicleId => $"Optimus {Name}";
    }

    /// <summary>Kept back for the walk to its port (over the 2 % where it stops).</summary>
    public const double ReserveFrac = 0.025;
    public const double WalkMps = 0.75, TurnRadS = 2.2, ChargeW = 2500, StepGapS = 2.5;
    public static double DrainW => 180 * Base.Research.M(Base.Stat.RobotDrain);
    public static double IdleW => 40 * Base.Research.M(Base.Stat.RobotDrain);
    public static double CapJ => 2.3 * 3.6e6 * Base.Research.M(Base.Stat.RobotBattery);
    private const string Character = "HunterKitten";

    // ------------------------------------------------------------------ its own locomotion (user 11-10: slower, "lo brusco en la luna conlleva mucha inercia")
    /// <summary>Marks an Optimus' tuning in KSA's servo (KittenServoPrecomp.Compute has no vehicle): a value no kitten uses. Pushed: tipping over.</summary>
    private const float Marker = 44.375f, MarkerPush = 44.625f;
    public const float WalkSpeed = 1.1f, RunSpeed = 2.0f, JumpDv = 1.2f;
    public const double CrouchS = 0.32;
    private const float TumbleSpinDamp = 8f, TumbleSlideDamp = 2.5f, AirUprightHalfLife = 0.35f, AirAngular = 6f;

    /// <summary>KSA's kitten tuning with the robot's: slower walk (kitten 2 m/s), gentler start and stop (traction 1.5 g instead of 2 g),
    /// a small hop (1.2 m/s, 0.45 m on the Moon; kitten 3 m/s, 2.8 m).</summary>
    public static KittenLocomotionTuning TuningFor(Bot b)
    {
        KittenLocomotionTuning t = KittenLocomotionTuning.Current;
        t.WalkSpeed = WalkSpeed * (float)(Pace(b) * Math.Clamp(b.WalkScale * b.ApproachScale, 0.2, 1.5));
        t.RunSpeed = RunSpeed;
        t.TractionFrictionCoeff = 1.5f;
        t.JumpDeltaV = JumpDv;
        t.LadderEyePitchDeg = Clock < b.PushUntil ? MarkerPush : Marker;
        return t;
    }

    /// <summary>KSA's kitten servo for an Optimus: in the air it keeps itself upright (it lands on its feet; user 11-10: "si salto se caen");
    /// tumbling, its spin and slide are damped instead of left free (it bounced "como loco" on the Moon) and nothing rights it: it gets up by itself (UpdateFall);
    /// pushed (TRIP), it is tipped over the way it faces.</summary>
    private static void ServoPostfix(ref KittenServoPrecomp __result, in LocomotionCommand command, in KittenLocomotionTuning tuning, in LocomotionState state, float dt, int solverSubstepCount)
    {
        bool push = tuning.LadderEyePitchDeg == MarkerPush;
        if (tuning.LadderEyePitchDeg != Marker && !push) return;
        float h = dt / Math.Max(1, solverSubstepCount);
        if (!(h > 0) || __result.UpPhys == System.Numerics.Vector3.Zero || __result.LadderActive) return;
        if (push && state.Mode is LocomotionMode.Grounded or LocomotionMode.Airborne or LocomotionMode.Mmu && !command.FacingDirPhys.IsExactlyZero())
        {
            System.Numerics.Vector3 f = command.FacingDirPhys.ToBepu();
            f -= __result.UpPhys * System.Numerics.Vector3.Dot(f, __result.UpPhys);
            if (f.LengthSquared() > 0.01f)
            {
                __result.ServoOwnsAngularRate = true;
                __result.UprightTargetPhys = System.Numerics.Vector3.Normalize(f);
                __result.UprightRateGain = 3f;
                __result.FacingRateGain = 0;
                __result.ProjectedTargetForwardPhys = System.Numerics.Vector3.Zero;
                __result.UprightDeadbandRad = 0;
                __result.MaxAngularDeltaOmega = 10f * h;
                return;
            }
        }
        if (state.Mode == LocomotionMode.Tumbling)
        {
            __result.ServoOwnsAngularRate = true;
            __result.UprightTargetPhys = __result.UpPhys;            // no gain toward it: only the spin is taken off
            __result.UprightRateGain = 0;
            __result.FacingRateGain = 0;
            __result.ProjectedTargetForwardPhys = System.Numerics.Vector3.Zero;
            __result.UprightDeadbandRad = __result.FacingDeadbandRad = 0;
            __result.MaxAngularDeltaOmega = TumbleSpinDamp * h;
            __result.TargetTangentVelocityPhys = System.Numerics.Vector3.Zero;
            __result.TractionGain = 1f - MathF.Exp(-h / 0.25f);
            __result.MaxTractionDeltaV = TumbleSlideDamp * h;
        }
        else if (state.Mode is LocomotionMode.Airborne or LocomotionMode.Mmu)
        {
            __result.ServoOwnsAngularRate = true;
            __result.UprightTargetPhys = __result.UpPhys;
            __result.UprightRateGain = (1f - MathF.Exp(-0.6931f * h / AirUprightHalfLife)) / h;
            __result.FacingRateGain = 0;
            __result.ProjectedTargetForwardPhys = System.Numerics.Vector3.Zero;
            __result.UprightDeadbandRad = 2f * MathF.PI / 180f;
            __result.MaxAngularDeltaOmega = AirAngular * h;
        }
    }

    private static readonly Dictionary<string, Bot[]> Crates = new();
    private static readonly Dictionary<string, Bot> ByVehicle = new();
    private static readonly Dictionary<KittenRenderable, Bot> ByRenderable = new(ReferenceEqualityComparer.Instance);
    private static readonly List<(Bot bot, Vehicle crate)> Spawns = new();
    private static bool _modelsFailed;
    private static double _lastT = double.NaN;

    // ------------------------------------------------------------------ frozen (user 11-11): in a big warp, or by the button, every robot stops where it is, holding its pose
    // and what it carries, and is parked on rails (fixed to the ground in the Moon's own frame: it turns with it, never slides); its job waits. Back to physics and on
    // from the same spot when the warp comes down to x10, or the button is pressed again. The one under the player's control is never frozen.
    public const double FreezeWarp = 10;
    /// <summary>All robots held by the button (BaseUi).</summary>
    public static bool HoldAll;
    /// <summary>On rails now (the button, or a warp over FreezeWarp).</summary>
    public static bool Frozen { get; private set; }
    /// <summary>On rails by the warp, not by the button: they keep working, walked by their own steps over the ground (user 11-12, as the mining machines:
    /// steps of 0.25 s, up to 60 s of game time a frame). Held by the button they stand still.</summary>
    public static bool Working => Frozen && !HoldAll;
    /// <summary>The robots' clock (their waits, timeouts and watchdogs): real seconds, as before; while Working, game seconds, step by step
    /// (one frame of x100 is many seconds of their work).</summary>
    public static double Clock { get; private set; }
    private static double _clockWall = double.NaN;
    public const double RailStepS = 0.25, RailMaxFrameS = 60;

    private static void UpdateFrozen()
    {
        double speed = Universe.GetSimulationSpeed();
        double wall = Environment.TickCount64 / 1000.0;
        bool want = HoldAll || speed > FreezeWarp + 0.5;
        // back to work only after 2 s at x10 or less (11-11 log: the warp went x30 / x10 / x30 within seconds - they woke and froze each time)
        if (want) _lowSince = double.NaN;
        else if (Frozen) { if (double.IsNaN(_lowSince)) _lowSince = wall; if (wall - _lowSince < 2) return; }
        if (want == Frozen)
        {
            // 12-23: one that KSA's feet do not call Grounded (fallen, or put back a little high) was never parked: the whole colony waited for it in full
            // physics (10 s and more). After a second it is parked as it is, on its feet
            if (Frozen && wall - _frozenAt > 1)
                foreach (Bot fb in AllBots())
                    if (!fb.ForcePark && fb.At == Where.Out && fb.Body is KittenEva fk && !fk.IsDisposed && FrozenNow(fk) && !fk.Situation.IsOnRails())
                    {
                        Log.Info($"Optimus {fb.Name}: not on rails by itself ({fk.LocomotionState.Mode}, {fb.Fall}, {fk.Situation}) - parked on its feet");
                        fb.Fall = FallState.None;
                        fb.ForcePark = true;
                    }
            return;
        }
        Frozen = want;
        _frozenAt = wall;
        if (!want) HlsPark.ReleaseShips();
        // back to physics (user 11-14: "al bajar el warp los robots se hacen tp hacia atrás, como un rollback"): KSA's own body may not be where our
        // rail steps took it (KSA 5707 steps landed vehicles on rails in their bubble and commits its states over a write from the main thread, as the
        // vent showed) - measured here, and the body put where the robot really is through KSA's own teleport queue before it takes it again
        if (!want)
            foreach (Bot rb in AllBots())
                if ((rb.RailOn || rb.RailHas) && rb.Body is KittenEva rk && !rk.IsDisposed && rb.At == Where.Out)
                {
                    try
                    {
                        PhysicsStates st = rk.GetPhysicsStatesMutable();
                        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 kp, out double3 _, out doubleQuat _);
                        double drift = (kp - rb.RailPos).Length();
                        if (drift > 0.3) { PutBodyAt(rb, rk); Log.Info($"Optimus {rb.Name}: KSA's body was {drift:0.0} m from where it walked on rails - put back where it is"); }
                        else Log.Debug($"Optimus {rb.Name}: off rails, KSA's body {drift:0.00} m from its rail place");
                    }
                    catch (Exception ex) { Log.Debug($"Optimus {rb.Name}: rail drift check failed ({ex.Message})"); }
                }
        foreach (Bot rb in AllBots()) { rb.RailOn = false; rb.RailHas = false; rb.ForcePark = false; }
        int n = 0;
        foreach (Bot b in AllBots())
        {
            if (b.Body is not KittenEva k || k.IsDisposed || b.At != Where.Out) continue;
            n++;
            if (!want)
            {
                // off the rails where it stands; the stuck watch starts again (its clock ran while it stood)
                // (the crates: below)
                HlsPark.ReleaseUnit(k);
                if (k.Situation.IsOnRails()) k.TakeOffRails();
                b.UnstickWall = Environment.TickCount64 / 1000.0;
                b.SlowFor = 0; b.NearGoalFor = 0;
                b.Since = Clock;
            }
        }
        if (!want)
            foreach (Vehicle c in CratesHere)
                if (!c.IsDisposed) { HlsPark.ReleaseUnit(c); if (c.Situation.IsOnRails()) c.TakeOffRails(); }
        Log.Info($"Optimus: {(want ? (HoldAll ? "frozen in place" : "on rails, working under warp") : "back to physics")} ({n} out, warp x{speed:0}{(HoldAll ? ", held by the button" : "")})");
    }

    private static double _frozenLogAt, _frozenAt;
    private static double _lowSince = double.NaN;

    /// <summary>Frozen: every 5 s in the log how many are on rails, and whether KSA steps the bubble the cheap way (measuring the warp, 11-11).</summary>
    private static void LogFrozen()
    {
        if (!Frozen) return;
        double w = Environment.TickCount64 / 1000.0;
        if (w - _frozenLogAt < 5) return;
        _frozenLogAt = w;
        int outN = 0, rails = 0;
        foreach (Bot b in AllBots())
            if (b.Body is KittenEva k && !k.IsDisposed && b.At == Where.Out) { outN++; if (k.Situation.IsOnRails()) rails++; }
        Log.Info($"Optimus {(Working ? "working on rails" : "frozen")}: {rails}/{outN} on rails, warp x{Universe.GetSimulationSpeed():0}, cheap step {(HlsPark.CheapRecently(2) ? "yes" : "no")}, last full: {HlsPark.LastFullReason}");
    }

    /// <summary>This one is frozen (not the one the player drives).</summary>
    public static bool FrozenNow(KittenEva k) => Frozen && Program.ControlledVehicle != k;
    private static AccessTools.FieldRef<Vehicle, ManualControlInputs>? _manual;
    private static AccessTools.FieldRef<KittenEva, CharacterControlInputs>? _chars;
    private static System.Reflection.MethodInfo? _prepChar;
    public static string Message = "";
    private static double _diagAt;

    /// <summary>A real Optimus: a KSA character body with our part.</summary>
    public static bool Is(Vehicle v)
    {
        if (v is not KittenEva) return false;
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id == O.Part) return true;
        return false;
    }

    public static Bot? Of(Vehicle v) => ByVehicle.TryGetValue(v.Id, out Bot? b) ? b : null;

    /// <summary>The 14 robots of a crate (made the first time it is seen: all aboard, charged).</summary>
    public static Bot[] BotsOf(Vehicle crate)
    {
        if (Crates.TryGetValue(crate.Id, out Bot[]? bots)) return bots;
        int n = OptimusCrate.Of(crate).Number;
        bots = new Bot[OptimusCrate.Seats];
        for (int k = 0; k < bots.Length; k++)
        {
            bots[k] = new Bot(n * 100 + k) { Name = $"{n}-{k + 1}", CrateId = crate.Id, CrateNumber = n, Seat = k };
            (bots[k].KinPos, bots[k].KinYaw) = SeatPose(k);
        }
        Crates[crate.Id] = bots;
        return bots;
    }

    // ------------------------------------------------------------------ the crate's geometry (Blender frame: X across, Y along, Z up)
    private static double Hw => C.W / 2 - C.Wall;
    private static double Hl => C.L / 2 - C.Wall;
    private const double FeetUp = 0.25, Pitch = 0.60, AisleX = 0.16;

    /// <summary>Place k: places 1-7 on the -X wall, 8-14 on the +X wall (as the numbers on the plates); the robot's back on the wall, facing the aisle.</summary>
    public static (double3 at, double yaw) SeatPose(int k)
    {
        double sx = k < 7 ? -1 : 1;
        double y = (k % 7 - 3) * Pitch;
        // facing the aisle: -sx along X; yaw turns +Y (forward) toward it
        return (new double3(sx * (Hw - 0.056 + O.Port.Y - 0.002), y, C.ZF + FeetUp - 0.008), sx < 0 ? -Math.PI / 2 : Math.PI / 2);
    }

    /// <summary>Out of place k down the ramp of its end (the nearer end), to the foot of the ramp and a little beyond.</summary>
    private static List<double3> OutPath(int k)
    {
        var (at, _) = SeatPose(k);
        double sx = Math.Sign(at.X), sy = at.Y >= 0 ? 1 : -1;
        double ax = sx * AisleX;
        double rampRun = Math.Sqrt(C.RampL * C.RampL - C.RampZ * C.RampZ);
        return new List<double3>
        {
            at,
            new(sx * (Hw - 0.40), at.Y, C.ZF),                  // down off its foot rest
            new(ax, at.Y, C.ZF),                                 // to the aisle
            new(ax, sy * (Hl - 0.05), C.ZF),                     // along it to the door
            new(ax, sy * (C.L / 2 + 0.12), C.ZF - 0.03),         // over the sill, onto the ramp
            new(ax, sy * (C.L / 2 + rampRun), 0.0),              // the foot of the ramp
            new(ax, sy * (C.L / 2 + rampRun + 0.8), 0.0),        // off it: here it becomes real (and here it comes back to)
        };
    }

    /// <summary>Where a robot stands after coming out: two blocks either side of the ramp's way out, never on it (11-12: the row stood across the way -
    /// the next one out walked into it and stuck). Places 1-7 in the front row, 8-14 behind; within a row alternately left and right, outward.</summary>
    private static double3 Muster(Bot b, int sy)
    {
        double rampRun = Math.Sqrt(C.RampL * C.RampL - C.RampZ * C.RampZ);
        int i = b.Place % 7, row = b.Place / 7;
        int side = i % 2 == 0 ? -1 : 1, col = i / 2;
        return new double3(AisleX + side * (WayHalf + 0.5 + col * 0.75), sy * (C.L / 2 + rampRun + 1.0 + row * 0.9), 0);
    }

    /// <summary>Standing with nothing to do and one walks straight at it (its goal beyond it, within 1.4 m): it steps 1.3 m aside, to the side away from
    /// the other's line - not pushed, not walked into (user 11-12: "no se mueven en consecuencia de lo que tienen alrededor, especialmente otros Optimus").</summary>
    private static void Yield(Bot b)
    {
        if (b.Goal != null || b.Body is not KittenEva k || k.IsDisposed || b.Fall != FallState.None || Program.ControlledVehicle == k) return;
        if (b.WorkKind != Base.Work.None || b.Task.StartsWith("CHARGING") || b.Task == "DOCKING" || b.Battery <= 0.02 || Clock - b.YieldAt < 3) return;
        double3 me = CcfOf(k), up = double3.Normalize(me);
        foreach (var (o, op, osp) in Others)
        {
            if (o == b || o.Goal is not double3 og || osp < 0.25) continue;
            double3 r = me - op; r -= up * double3.Dot(r, up);
            double d = r.Length();
            if (d > 1.4 || d < 1e-3) continue;
            double3 way = og - op; way -= up * double3.Dot(way, up);
            double wl = way.Length();
            if (wl < d) continue;                                   // its goal is short of me: it stops before
            way /= wl;
            if (double3.Dot(r / d, way) < 0.6) continue;            // not coming at me
            double3 side = double3.Cross(way, up);
            double s = double3.Dot(r, side) >= 0 ? 1 : -1;          // away from its line
            GoTo(b, me + side * (s * 1.3) + way * 0.3, "MAKING WAY");
            b.Since = Clock;
            b.YieldAt = Clock;
            return;
        }
    }

    /// <summary>The way out of a ramp: this far either side of the aisle's line is kept clear (robots standing there are asked to step aside).</summary>
    private const double WayHalf = 1.2;

    /// <summary>One waits at the foot of the ramp: whoever stands in its way with nothing to do steps aside - to its own place beside the way, or off the
    /// way sideways - instead of the one coming out waiting for ever (user 11-12: "tendrían que ir apartándose y colocándose bien conforme van saliendo").</summary>
    private static void MakeWay(Bot b, Vehicle crate, double3 here)
    {
        double3 up = double3.Normalize(here);
        foreach (Bot[] list in Crates.Values)
            foreach (Bot o in list)
            {
                if (o == b || o.Body is not KittenEva ok || ok.IsDisposed || o.At != Where.Out) continue;
                double3 op = CcfOf(ok);
                if ((op - here).Length() > 2.2) continue;
                if (o.Goal != null || o.Fall != FallState.None || Program.ControlledVehicle == ok || o.Task.StartsWith("CHARGING") || o.Battery <= 0.02) continue;
                if (BaseJobs.Of(o) is not null && o.WorkKind != Base.Work.None) continue;          // working right there: it finishes first
                // its own place beside the way if that is clear of here; else 2.6 m sideways, on the side it already stands
                double3 c = CcfToCrate(crate, op);
                int sy = c.Y >= 0 ? 1 : -1;
                double3 mine = CrateToCcf(crate, Muster(o, sy));
                double3 to;
                if ((mine - here).Length() > 1.8) to = mine;
                else
                {
                    double side = c.X - AisleX >= 0 ? 1 : -1;
                    to = CrateToCcf(crate, new double3(AisleX + side * (WayHalf + 1.4), c.Y, 0));
                }
                GoTo(o, to, "MAKING WAY");
                o.Since = Clock;
                Log.Info($"Optimus {o.Name}: steps aside for {b.Name} coming out");
            }
    }

    // ------------------------------------------------------------------ orders
    public static string DeployOne(Vehicle crate, int k)
    {
        Bot b = BotsOf(crate)[k];
        if (b.At != Where.Seat) return $"{b.Name} is not aboard";
        if (OptimusCrate.Of(crate).DoorsGoal < 0.5) { string d = OptimusCrate.SetDoors(crate, true); if (d.Length > 0) return d; }
        if (b.Battery < 0.15) return $"{b.Name}: battery too low";
        double wall = Clock;
        double busy = Crates[crate.Id].Where(o => o.At == Where.Inside && o.Outward).Select(o => o.WaitUntil).DefaultIfEmpty(wall - StepGapS).Max();
        b.At = Where.Inside;
        b.Outward = true;
        b.Path = OutPath(k);
        b.PathAt = 0;
        b.WaitUntil = Math.Max(wall, busy + StepGapS);           // one behind the other, not all at once
        b.Task = "LEAVING";
        Log.Info($"Optimus {b.Name}: out of its place");
        return "";
    }

    /// <summary>The next robot in its place (RTS: OPTIMUS OUT).</summary>
    public static string DeployNext(Vehicle crate)
    {
        foreach (Bot b in BotsOf(crate))
            if (b.At == Where.Seat && b.Battery >= 0.15) return DeployOne(crate, b.Seat);
        return "no robot left aboard";
    }

    public static string DeployAll(Vehicle crate)
    {
        string msg = "";
        foreach (Bot b in BotsOf(crate))
            if (b.At == Where.Seat) { string m = DeployOne(crate, b.Seat); if (m.Length > 0) msg = m; }
        return msg;
    }

    /// <summary>Back to its place: to the foot of its ramp, then in.</summary>
    public static string Recall(Bot b)
    {
        if (b.At != Where.Out || b.Body == null) return "";
        if (b.Lunar) return GoCharge(b);
        Vehicle? crate = CrateOf(b);
        if (crate == null) return "its crate is not here";
        BaseJobs.Release(b, "called back");
        b.Returning = true;
        b.ToPort = b.Backing = false;
        b.Goal = CrateToCcf(crate, OutPath(b.Seat)[^1]);
        b.Task = "RETURNING";
        return "";
    }

    public static string RecallAll(Vehicle crate)
    {
        foreach (Bot b in BotsOf(crate)) Recall(b);
        return "";
    }

    /// <summary>RTS (StarAntRts.Send): walk there.</summary>
    public static void Order(Vehicle v, double3 ccf)
    {
        if (Of(v) is not Bot b) return;
        BaseJobs.Release(b, "RTS order");
        b.Hold = true;                               // sent somewhere by hand: it stays there (user 11-10: the AI took them straight back to work)
        b.AssignedSite = 0;
        b.Goal = ccf;
        b.Returning = b.ToPort = b.Backing = false;
        b.Task = "WALKING";
    }

    /// <summary>Every robot of every crate seen.</summary>
    public static IEnumerable<Bot> AllBots() { foreach (Bot[] list in Crates.Values) foreach (Bot b in list) yield return b; }

    /// <summary>The base's jobs (BaseJobs): walk there.</summary>
    public static void GoTo(Bot b, double3 ccf, string task)
    {
        b.Goal = ccf;
        b.Returning = b.ToPort = b.Backing = false;
        b.Task = task;
        b.Detours = 0;
    }

    /// <summary>Into its crate for a tool (user 11-10: from the rack over the places, not out of thin air): it walks up the ramp and in, to the front of
    /// its own place, reaches up to the rack, swaps tools (BaseJobs.SwapTool) and walks back out - the crate's own drawn walk, as going in to charge.</summary>
    public static void FetchTool(Bot b, Base.Tool want)
    {
        if (b.At != Where.Out || b.Body == null || b.ToolWant != null || CrateOf(b) is not Vehicle crate) return;
        if (OptimusCrate.Of(crate).DoorsGoal < 0.5) OptimusCrate.SetDoors(crate, true);
        b.ToolWant = want;
        b.RackUntil = 0;
        b.Returning = true;
        b.ToPort = b.Backing = false;
        b.Goal = CrateToCcf(crate, OutPath(b.Seat)[^1]);
        b.Task = "TO THE RACK";
    }

    public static Vehicle? CrateOf(Bot b)
    {
        foreach (Vehicle v in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (!v.IsDisposed && v.Id == b.CrateId) return v;
        return null;
    }

    // ------------------------------------------------------------------ frames
    private static readonly double3 Xa = new(1, 0, 0), Ya = new(0, 1, 0), Za = new(0, 0, 1);

    /// <summary>The crate's Blender frame to its part frame (X up, Y along, Z across).</summary>
    private static double3 Mb(double3 b) => new(b.Z, b.Y, -b.X);

    /// <summary>The robot frame (X right, Y forward, Z up) to the KittenEva body (X forward, Y right, Z down).</summary>
    private static readonly doubleQuat RobotToBody = KittenJeb.Modules.DockJets.FromAxes(Ya, Xa, -Za);
    private static readonly doubleQuat CrateBToAsmb = KittenJeb.Modules.DockJets.FromAxes(Mb(Xa), Mb(Ya), Mb(Za));

    internal static double3 CrateToCcf(Vehicle crate, double3 b)
    {
        PhysicsStates st = crate.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        return pos + (Mb(b) - crate.CenterOfMassAsmb).Transform(body2Ccf);
    }

    private static double3 CcfToCrate(Vehicle crate, double3 ccf)
    {
        PhysicsStates st = crate.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat body2Ccf);
        double3 a = (ccf - pos).Transform(body2Ccf.Inverse()) + crate.CenterOfMassAsmb;
        return new double3(-a.Z, a.Y, a.X);
    }

    public static double3 CcfOf(Vehicle v)
    {
        // walking on rails: where its own steps have it now (the vehicle is put there once a frame)
        if (Frozen && v is KittenEva && ByVehicle.TryGetValue(v.Id, out Bot? rb) && rb.RailOn && rb.Body == v) return rb.RailPos;
        PhysicsStates st = v.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 _, out doubleQuat _);
        return pos;
    }

    // ------------------------------------------------------------------ every frame
    public static void FrameUpdate()
    {
        if (Universe.CurrentSystem == null) return;
        UpdateFrozen();
        LogFrozen();
        double now = KsaBridge.Now;
        double dt = double.IsNaN(_lastT) ? 0 : Math.Clamp(now - _lastT, 0, Working ? RailMaxFrameS : 5);
        _lastT = now;
        double wallNow = Environment.TickCount64 / 1000.0;
        if (!double.IsNaN(_clockWall) && !Working) Clock += Math.Clamp(wallNow - _clockWall, 0, 1);
        _clockWall = wallNow;
        // the crates and the real robots here
        var crates = new Dictionary<string, Vehicle>();
        var bodies = new Dictionary<string, KittenEva>();
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v.IsDisposed) continue;
            if (OptimusCrate.Is(v)) { crates[v.Id] = v; BotsOf(v); }
            else if (v is KittenEva k && Is(k)) bodies[k.Id] = k;
        }
        // a real robot belongs to its crate's place by its name (a loaded game: the robots out are vehicles of the save)
        ByRenderable.Clear();
        foreach (var (id, k) in bodies)
        {
            if (!ByVehicle.TryGetValue(id, out Bot? b))
            {
                b = FindByName(id, crates);
                if (b == null) continue;
                ByVehicle[id] = b;
            }
            if (b.At != Where.Out) { b.At = Where.Out; b.Task = b.Goal != null ? "WALKING" : "IDLE"; }
            b.Body = k;
            ByRenderable[k.Renderable] = b;
        }
        CratesHere.Clear();
        CratesHere.AddRange(crates.Values);
        foreach (Bot[] bots in Crates.Values)
            foreach (Bot b in bots)
                if (b.At == Where.Out && b.Body != null && !bodies.ContainsKey(b.VehicleId))
                { b.Body = null; b.At = Where.Seat; (b.KinPos, b.KinYaw) = SeatPose(b.Seat); b.Task = "LOST"; }
        UpdateLunar(crates);
        // under warp (Working): in steps of 0.25 s, up to 60 s a frame, the jobs stepped with them (BaseJobs, not from BaseWorld then); else one step a frame
        bool working = Working;
        int n = working ? Math.Clamp((int)Math.Ceiling(dt / RailStepS), 1, (int)(RailMaxFrameS / RailStepS)) : 1;
        _railFrame++;
        double h = dt / n;
        for (int s = 0; s < n; s++)
        {
            if (working) Clock += h;
            // where every robot outside is, for the others to keep clear of it
            Others.Clear();
            foreach (Bot[] bots in Crates.Values)
                foreach (Bot b in bots)
                    if (b.At == Where.Out && b.Body is KittenEva kb && !kb.IsDisposed) Others.Add((b, CcfOf(kb), b.Speed));
            using (Perf.T("o.bots"))
                foreach (Bot[] bots in Crates.Values)
                    foreach (Bot b in bots)
                    {
                        try { using (Perf.T(b.At == Where.Out ? (b.RailOn ? "ob.rail" : "ob.out") : b.At == Where.Seat ? "ob.seat" : "ob.inside")) Step(b, crates.GetValueOrDefault(b.CrateId), h, Clock); }
                        catch (Exception ex) { Log.Debug($"Optimus {b.Name}: {ex.Message}"); }
                    }
            if (working) { try { using (Perf.T("ob.jobs")) BaseJobs.Update(h); } catch (Exception ex) { Log.Debug($"Optimus rail jobs: {ex.Message}"); } }
        }
        // the bodies on rails: put once a frame where their steps took them
        if (working)
            foreach (Bot b in AllBots())
                if (b.RailOn && b.Body is KittenEva rk && !rk.IsDisposed) PlaceOnRails(b, rk);
    }

    private static Bot? FindByName(string id, Dictionary<string, Vehicle> crates)
    {
        // "Optimus 1-3"
        if (!id.StartsWith("Optimus ", StringComparison.Ordinal)) return null;
        string[] p = id[8..].Split('-');
        if (p.Length == 2 && p[0].StartsWith('L') && int.TryParse(p[0][1..], out int site) && int.TryParse(p[1], out int dock) && dock is >= 1 and <= MaxLunar) return LunarAt(site, dock - 1);
        if (p.Length != 2 || !int.TryParse(p[0], out int n) || !int.TryParse(p[1], out int k)) return null;
        foreach (Vehicle c in crates.Values)
            if (OptimusCrate.Of(c).Number == n && k >= 1 && k <= OptimusCrate.Seats) return BotsOf(c)[k - 1];
        return null;
    }

    private static void Step(Bot b, Vehicle? crate, double dt, double wall)
    {
        if (b.At != Where.Out) b.RailHas = false;
        switch (b.At)
        {
            case Where.Seat:
            {
                if (b.Lunar) { b.Task = "AT THE FACTORY"; break; }
                b.Task = b.Battery < 0.999 ? "CHARGING" : "STANDBY";
                if (crate != null && dt > 0)
                {
                    OptimusCrate.State s = OptimusCrate.Of(crate);
                    double want = Math.Min(ChargeW * dt, (1 - b.Battery) * CapJ);
                    double take = Math.Min(want, s.BankJ);
                    s.BankJ -= take;
                    b.Battery = Math.Min(1, b.Battery + take / CapJ);
                    b.TempC += ((s.PressureKpa > 50 ? 21 : 8) - b.TempC) * Math.Min(1, dt / 600);
                }
                (b.KinPos, b.KinYaw) = SeatPose(b.Seat);
                b.Anim.Update(dt, double3.Zero, b.KinYaw, true, OptimusAnim.Pose.Hang);
                break;
            }
            case Where.Inside:
                if (Frozen && !Working) break;
                // in steps of 0.1 s at most (a big step would cut the corners of its path)
                for (double left = dt; left > 1e-9 && b.At == Where.Inside && !Spawns.Any(x => x.bot == b);)
                {
                    double hh = Math.Min(left, 0.1);
                    left -= hh;
                    StepInside(b, crate, hh, wall);
                }
                break;
            case Where.Out:
                Yield(b);
                if (b.Body is KittenEva fk && FrozenNow(fk)) { if (Working) StepRail(b, crate, fk, dt); break; }
                StepOut(b, crate, dt);
                break;
        }
    }

    /// <summary>Drawn, walking along its path in the crate's frame: turns on the spot toward the next point, then walks to it.</summary>
    private static void StepInside(Bot b, Vehicle? crate, double dt, double wall)
    {
        if (crate == null) return;
        double3 vel = double3.Zero;
        if (wall >= b.WaitUntil && b.PathAt < b.Path.Count - 1)
        {
            if (b.Outward && OptimusCrate.Of(crate).Doors < 0.999 && b.PathAt >= 2) { b.Task = "WAITING (DOORS)"; }
            else
            {
                double3 to = b.Path[b.PathAt + 1];
                double3 d = to - b.KinPos;
                double flat = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                if (flat > 1e-4)
                {
                    double want = Math.Atan2(-d.X, d.Y);
                    // stepping down from or up onto its foot rest it does not turn: it steps forward or back (its back to the wall)
                    bool rest = b.PathAt == 0 || b.PathAt == b.Path.Count - 2 && !b.Outward;
                    if (rest && b.Outward) want = b.KinYaw;
                    if (rest && !b.Outward) want = b.KinYaw;
                    double dy = want - b.KinYaw;
                    while (dy > Math.PI) dy -= 2 * Math.PI;
                    while (dy < -Math.PI) dy += 2 * Math.PI;
                    if (Math.Abs(dy) > 0.02) b.KinYaw += Math.Sign(dy) * Math.Min(Math.Abs(dy), TurnRadS * dt);
                    else
                    {
                        double sp = rest ? 0.35 : WalkMps * Pace(b);
                        double stepLen = Math.Min(sp * dt, d.Length());
                        double3 move = double3.Normalize(d) * stepLen;
                        b.KinPos += move;
                        vel = dt > 0 ? move / dt : double3.Zero;
                        if ((to - b.KinPos).Length() < 1e-3) { b.KinPos = to; b.PathAt++; }
                    }
                }
                else { b.KinPos = to; b.PathAt++; }
            }
        }
        // its velocity in its own frame, for the gait
        double3 vr = new(vel.X * Math.Cos(-b.KinYaw) - vel.Y * Math.Sin(-b.KinYaw), vel.X * Math.Sin(-b.KinYaw) + vel.Y * Math.Cos(-b.KinYaw), 0);
        b.Anim.Work = b.WorkKind;
        b.Anim.CarryKind = b.HasJack ? 1 : 0;                                // the folded jack in both hands
        b.Anim.Update(dt, vr, b.KinYaw, true, OptimusAnim.Pose.Stand);
        if (b.PathAt >= b.Path.Count - 1)
        {
            if (b.Outward)
            {
                // at the foot of the ramp: real from the next physics step - but never inside another one (11-06: all made real on the same spot
                // bounced each other away, "rebotaban a lo loco"): it waits there until the one before has walked off
                double3 here = CrateToCcf(crate, b.KinPos);
                bool clear = true;
                foreach (Bot[] list in Crates.Values)
                    foreach (Bot o in list)
                        if (o != b && o.Body is KittenEva ok && !ok.IsDisposed && (CcfOf(ok) - here).Length() < 1.6) clear = false;
                // nor two made real on the same spot in one go
                if (Spawns.Any(x => x.bot != b && x.crate == crate)) clear = false;
                if (!clear) { b.Task = "WAITING (RAMP)"; MakeWay(b, crate, here); }
                else if (!Spawns.Any(s => s.bot == b)) Spawns.Add((b, crate));
            }
            else if (b.ToolWant is Base.Tool want)
            {
                // at the rack: reach up, swap, back out
                if (b.RackUntil <= 0) { b.RackUntil = wall + 2.2; b.WorkKind = want == Base.Tool.PalletJack ? Base.Work.Place : Base.Work.Rack; b.Task = want == Base.Tool.PalletJack ? "AT THE PALLET JACKS" : "AT THE RACK"; }
                else if (wall >= b.RackUntil)
                {
                    BaseJobs.SwapTool(b, crate, want);
                    b.ToolWant = null;
                    b.RackUntil = 0;
                    b.WorkKind = Base.Work.None;
                    b.Path = OutPath(b.Seat).Skip(1).ToList();
                    b.Path[0] = b.KinPos;
                    b.PathAt = 0;
                    b.Outward = true;
                    b.WaitUntil = 0;
                    b.Task = "LEAVING";
                }
            }
            else
            {
                b.At = Where.Seat;
                b.Task = "CHARGING";
                Log.Info($"Optimus {b.Name}: back in its place, charging");
            }
        }
    }

    private static void StepOut(Bot b, Vehicle? crate, double dt)
    {
        KittenEva? k = b.Body;
        if (k == null || k.IsDisposed) return;
        PhysicsStates st = k.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 pos, out double3 velCcf, out doubleQuat body2Ccf);
        // the gait from the real motion: its velocity over the ground in its own frame
        double3 vb = velCcf.Transform(body2Ccf.Inverse()).Transform(RobotToBody.Inverse());
        double3 fwdCcf = Ya.Transform(RobotToBody).Transform(body2Ccf), upCcf = double3.Normalize(pos);
        double3 eastish = double3.Normalize(double3.Cross(new double3(0, 0, 1), upCcf));
        double3 north = double3.Cross(upCcf, eastish);
        double yaw = Math.Atan2(double3.Dot(fwdCcf, eastish), double3.Dot(fwdCcf, north));
        bool grounded = k.LocomotionState.Mode is LocomotionMode.Grounded or LocomotionMode.Rightening;
        UpdateFall(b, k, pos, body2Ccf, upCcf, fwdCcf, dt);
        BackToGround(b, k, pos, upCcf, fwdCcf);
        // no jetpack: a robot is not a kitten in a suit (11-10: after a jump it went into KSA's MMU mode for 10 s)
        if (k.FlightComputer.RCSMode == FlightComputerRCSMode.Enabled) k.FlightComputer.RCSMode = FlightComputerRCSMode.Disabled;
        // the jump, for the drawn body: crouching (0..1), in the air, its vertical speed
        b.Anim.JumpCrouch = b.Jump == 1 ? Math.Clamp((KsaBridge.Now - b.JumpAt) / CrouchS, 0, 1) : 0;
        b.Anim.Air = k.LocomotionState.Mode is LocomotionMode.Airborne or LocomotionMode.Mmu;
        b.Anim.Vz = vb.Z;
        Common(b, crate, k, pos, vb, yaw, grounded, upCcf, fwdCcf, dt, rail: false);
    }

    /// <summary>A robot off the ground without having jumped, for 2 s of game time, is set back on it. (12-16: the "base" save opened for the first
    /// time with KSA 6067: the 14 robots had no ground under them, their walk order pushed them along in the air and they were off at 30 m/s.)</summary>
    private static void BackToGround(Bot b, KittenEva k, double3 pos, double3 up, double3 fwd)
    {
        double now = KsaBridge.Now;
        if (k.LocomotionState.Mode is not (LocomotionMode.Airborne or LocomotionMode.Mmu) || b.Jump != 0 || k.Parent is not Celestial body) { b.AirSince = double.NaN; return; }
        if (double.IsNaN(b.AirSince) || now < b.AirSince) { b.AirSince = now; return; }
        if (now - b.AirSince < 2) return;
        double3 ground = MiningWorld.Ground(body, pos);
        double h = pos.Length() - ground.Length(), natural = body.MeanRadius + body.GetTerrainHeightFromDirCcf(up, true);
        b.AirSince = now + 3;
        if (h > 0.4 && h < 0.9) return;                                    // standing height: KSA only has not noticed the ground yet
        b.RailPos = ground + up * 0.69;
        b.RailFwd = Flat(fwd, up, double3.Normalize(double3.Cross(new double3(0, 0, 1), up)));
        PutBodyAt(b, k);
        if (b.Fetched++ < 6) Log.Warn($"Optimus {b.Name}: in the air without a jump, {h:0.0} m over the ground (the ground here {ground.Length() - natural:0.00} m over the natural terrain): set back on it");
    }

    /// <summary>One step of an Optimus outside, after its motion (physics, or its own steps on rails): its work's look, battery, arriving, charging.</summary>
    private static void Common(Bot b, Vehicle? crate, KittenEva k, double3 pos, double3 vb, double yaw, bool grounded, double3 upCcf, double3 fwdCcf, double dt, bool rail)
    {
        // the base: its work's motion, what it carries; facing its work (the drawn body turns on the round capsule)
        if (b.WorkKind is not (Base.Work.Compact or Base.Work.Cable)) b.WalkScale = 1;
        // the last metre and a bit at half speed: it stops on its spot instead of running past it
        if (b.Goal is double3 ag)
        {
            double3 dg = ag - pos;
            dg -= upCcf * double3.Dot(dg, upCcf);
            b.ApproachScale = dg.Length() < 1.2 ? 0.5 : 1;
        }
        else b.ApproachScale = 1;          // the compactor's slow walk never sticks (11-10: one crawled at 0.4 m/s to its panel)
        b.Anim.Work = b.WorkKind;
        b.Anim.High = b.WorkHigh;
        b.Anim.CarryKind = b.HasJack ? 3 : b.Carry == Item.None ? 0 : BaseCatalog.Of(b.Carry).Shoulder ? 2 : 1;
        double yawGoal = 0;
        if (b.FaceCcf is double3 face && b.Goal == null)
        {
            double3 dir = face - pos;
            dir -= upCcf * double3.Dot(dir, upCcf);
            double3 f = fwdCcf - upCcf * double3.Dot(fwdCcf, upCcf);
            if (dir.LengthSquared() > 1e-4 && f.LengthSquared() > 1e-4)
            {
                dir = double3.Normalize(dir); f = double3.Normalize(f);
                yawGoal = Math.Atan2(double3.Dot(double3.Cross(f, dir), upCcf), double3.Dot(f, dir));
            }
        }
        double dyaw = yawGoal - b.YawOff;
        while (dyaw > Math.PI) dyaw -= 2 * Math.PI;
        while (dyaw < -Math.PI) dyaw += 2 * Math.PI;
        b.YawOff += dyaw * Math.Min(1, dt * 3);
        bool charging = b.Task == "CHARGING (PORT)";
        b.Anim.HideHead = HlsCrew.FirstPersonKitten == k;
        b.Anim.Update(dt, vb, yaw, grounded, charging ? OptimusAnim.Pose.Charge : OptimusAnim.Pose.Stand);
        // battery: drains as it works; on a port of its crate it charges from the crate's bank
        double sp = new double3(vb.X, vb.Y, 0).Length();
        b.Speed = sp;
        if (!rail) Unstick(b, pos, upCcf, sp, dt);
        // never under its reserve while its crate is there (12-23: at 2 % it stopped for good, even plugged in to its port, and no charge ever woke it)
        b.Battery = Math.Max(crate != null || b.Lunar || b.ChargeSite != 0 ? ReserveFrac : 0, b.Battery - (IdleW + DrainW * Math.Min(1, sp / 1.2)) * dt / Cap(b));
        if (crate != null) b.TempC += ((rail ? SunlitThisFrame(crate) : CrateSunlit(crate) ? 45 : -40) - b.TempC) * Math.Min(1, dt / 3600);
        if (charging && (crate != null || b.Lunar || b.ChargeSite != 0) && dt > 0)
        {
            double take = PlugJ(b, crate, Math.Min(ChargeW * dt, (1 - b.Battery) * Cap(b)), dt);
            b.Battery = Math.Min(1, b.Battery + take / Cap(b));
            // plugged in and nothing comes (its crate's bank empty, the grid down): after two minutes to another place that has power, if there is one
            b.NoPowerS = take > 0 || b.Battery >= 0.999 ? 0 : b.NoPowerS + dt;
            if (b.NoPowerS > 120) { b.NoPowerS = 0; if (RobotChargers.Nearest(b, pos, k.Parent?.Id ?? "", 5000).s != null) GoCharge(b); }
            if (b.Battery >= 0.999)
            {
                // full: unplugs and steps forward, away from the wall
                b.Goal = PortCcf(b, crate, true);
                b.Task = "WALKING";
                b.PortK = b.DockK = -1;
                b.ChargeSite = 0;
                Log.Info($"Optimus {b.Name}: charged, unplugged");
            }
        }
        if (b.Goal != null && Environment.TickCount64 / 1000.0 - _diagAt > 2)
        {
            _diagAt = Environment.TickCount64 / 1000.0;
            Log.Info($"Optimus {b.Name}: {b.Task} speed {sp:0.00} m/s, {(rail ? "on rails, warp x" + Universe.GetSimulationSpeed().ToString("0") : k.LocomotionState.Mode.ToString())}, situation {k.Situation}, flags {(_manual != null ? _manual(k).ThrusterCommandFlags.ToString() : "?")}");
        }
        // arrived?
        if (b.Goal is double3 g && Clock - b.Since > 2.0)
        {
            double3 d = g - pos;
            d -= upCcf * double3.Dot(d, upCcf);
            double reach = b.Backing ? 0.06 : b.Returning ? 0.30 : 0.45;
            // circling it (in reach of 1.5 m for 6 s without arriving): it is there
            if (!b.Backing && d.Length() < 1.5) { b.NearGoalFor += dt; if (b.NearGoalFor > 6) reach = 10; } else b.NearGoalFor = 0;
            // its spot taken by one standing there: it stops beside it instead of pushing (11-10: 1-8 pushed against the others for a minute)
            if (!b.Returning && !b.ToPort && !b.Backing && d.Length() < 1.2)
                foreach (var (o, op, osp) in Others)
                    if (o != b && osp < 0.2 && (op - g).Length() < 0.6) { reach = 10; break; }
            if (d.Length() < reach)
            {
                b.Goal = null;
                b.Task = "IDLE";
                if (b.Returning && crate != null) StepIn(b, crate, k);
                else if (b.ToPort && PortCcf(b, crate, false) is double3 dock)
                {
                    // at the port's front: turns its back to the wall and walks backwards onto the connector (user 11-06)
                    b.ToPort = false;
                    b.Backing = true;
                    b.Goal = dock;
                    b.Task = "DOCKING";
                }
                else if (b.Backing)
                {
                    b.Backing = false;
                    b.Task = "CHARGING (PORT)";
                    Log.Info($"Optimus {b.Name}: plugged in to its port outside");
                }
            }
        }
        // low: to its port by itself
        // (user 11-11: "lo que baje del 20 % que se vaya a cargar solo"): any robot standing with nothing to do - idle, standing by, waiting - not only "IDLE"
        // (12-24: 0.30 for the free hands, 0.22 for a crew: what BaseJobs asks of them to give them work - between 20 and 30 % they neither worked nor charged)
        if (b.Battery < (Crews.IsCrew(b) ? 0.22 : 0.30) && b.Goal == null && !b.Task.StartsWith("CHARGING") && b.Task != "BATTERY FLAT" && Base.BaseJobs.Of(b) == null
            && Environment.TickCount64 >= b.ChargeRetry && GoCharge(b).Length > 0) b.ChargeRetry = Environment.TickCount64 + 500;       // every place taken: it asks again
        if (b.Task == "BATTERY FLAT" && b.Battery > 0.02) b.Task = "IDLE";
        if (b.Battery <= 0.02 && b.Goal == null && b.Task != "BATTERY FLAT") { b.Task = "BATTERY FLAT"; Log.Warn($"Optimus {b.Name}: battery flat"); }
    }

    // ------------------------------------------------------------------ under warp (user 11-12): on rails, walked by its own steps (as the mining machines)
    /// <summary>One step on rails: toward its goal along its planned way (Steer: Nav, the others, the step back), turning first as a kitten does, at its walk speed,
    /// its body kept the measured height over the terrain; the same work, battery, arriving and charging as in physics (Common). Not moved until KSA has it on rails
    /// (KSA parks it on its feet: NoRailsPrefix), nor while fallen.</summary>
    private static long _railFrame;
    private static readonly Dictionary<string, (long frame, bool lit)> _sunlit = new();

    private static void StepRail(Bot b, Vehicle? crate, KittenEva k, double dt)
    {
        // (its speed with it: left at a walk, the jobs' watchdog took it for walking and never let its job go, 12-23)
        if (k.Parent is not Celestial body || !k.Situation.IsOnRails()) { b.RailOn = false; b.Speed = 0; return; }
        if (!b.RailOn)
        {
            PhysicsStates st0 = k.GetPhysicsStatesMutable();
            PhysicsStates.GetStatesCcf(in st0.Origin, in st0.Kinematic, out double3 p0, out double3 _, out doubleQuat q0);
            if (b.RailHas && (p0 - b.RailPos).Length() > 0.3)
            {
                // back on rails after KSA had it off for a moment: it is where it walked, not where KSA's old body says
                double back = (p0 - b.RailPos).Length();
                b.RailOn = true;
                PutBodyAt(b, k);
                Log.Info($"Optimus {b.Name}: on rails again - kept where it walked (KSA's body {back:0.0} m behind)");
                return;
            }
            double3 u0 = double3.Normalize(p0);
            b.RailPos = p0;
            double3 g0 = MiningWorld.Ground(body, p0);
            b.RailHover = Math.Clamp(p0.Length() - g0.Length() - Base.Solids.FloorOver(g0), 0, 3);
            if (b.ForcePark) { b.ForcePark = false; if (b.RailHover is < 0.55 or > 0.8) b.RailHover = 0.69; }      // lying or in the air: at its standing height
            b.RailFwd = Flat(Ya.Transform(RobotToBody).Transform(q0), u0, double3.Normalize(double3.Cross(new double3(0, 0, 1), u0)));
            b.RailOn = true;
            b.RailHas = true;
            Log.Info($"Optimus {b.Name}: on rails, working (body {b.RailHover:0.00} m over the terrain)");
        }
        if (!(dt > 0)) return;
        double3 pos = b.RailPos, up = double3.Normalize(pos);
        double3 fwd = Flat(b.RailFwd, up, b.RailFwd);
        double3 vel = double3.Zero;
        if (b.Fall == FallState.None && b.Goal is double3 g && b.Battery > 0.02)
        {
            double3 d = g - pos;
            d -= up * double3.Dot(d, up);
            double dist = d.Length();
            double3 dir;
            using (Perf.T("or.steer")) dir = Steer(b, pos, up, g);
            if (dir.LengthSquared() > 0.5 && dist > 1e-3)
            {
                b.ApproachScale = dist < 1.2 ? 0.5 : 1;
                double v = WalkSpeed * Pace(b) * Math.Clamp(b.WalkScale * b.ApproachScale, 0.2, 1.5);
                double3 want = b.Backing ? -dir : dir;
                double ang = Math.Atan2(double3.Dot(double3.Cross(fwd, want), up), double3.Dot(fwd, want));
                double turn = Math.Clamp(ang, -TurnRadS * dt, TurnRadS * dt);
                fwd = Flat(fwd * Math.Cos(turn) + double3.Cross(up, fwd) * Math.Sin(turn), up, fwd);
                // walks while turning a little; a sharp turn on the spot first
                double left = Math.Abs(ang - turn);
                if (left < 1.0)
                {
                    double step = Math.Min(v * dt * Math.Cos(left), dist);
                    pos += dir * step;
                    vel = dir * (step / dt);
                }
            }
        }
        // on the ground: the terrain under it, its body the measured height over it (11-20: standing where it stood, the same ground this frame)
        double3 gp;
        if (b.GroundFrame == _railFrame && pos == b.GroundIn) gp = b.GroundOut;
        else
        {
            using (Perf.T("or.ground")) { gp = MiningWorld.Ground(body, pos); gp += double3.Normalize(gp) * Base.Solids.FloorOver(gp); }
            double3 stand = gp + double3.Normalize(gp) * b.RailHover;
            b.GroundIn = stand; b.GroundOut = gp; b.GroundFrame = _railFrame;
        }
        up = double3.Normalize(gp);
        pos = gp + up * b.RailHover;
        b.RailPos = pos;
        b.RailFwd = fwd = Flat(fwd, up, fwd);
        // its motion in its own frame (X right, Y forward), for the gait; its heading as StepOut has it
        double3 right = double3.Cross(fwd, up);
        double3 vb = new(double3.Dot(vel, right), double3.Dot(vel, fwd), 0);
        double3 eastish = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        double3 north = double3.Cross(up, eastish);
        double yaw = Math.Atan2(double3.Dot(fwd, eastish), double3.Dot(fwd, north));
        b.Anim.JumpCrouch = 0;
        b.Anim.Air = false;
        b.Anim.Vz = 0;
        using (Perf.T("or.common")) Common(b, crate, k, pos, vb, yaw, true, up, fwd, dt, rail: true);
    }

    /// <summary>KSA's body set where the robot stands (its rail place, facing its way, at rest on the ground) through KSA's teleport queue, applied at
    /// KSA's own safe point (a write from the mod loop can be overwritten by the physics step).</summary>
    private static void PutBodyAt(Bot b, KittenEva k)
    {
        if (k.Parent is not Celestial body) return;
        double3 up = double3.Normalize(b.RailPos);
        double3 f = Flat(b.RailFwd, up, b.RailFwd);
        doubleQuat body2Ccf = KittenJeb.Modules.DockJets.FromAxes(f, double3.Cross(f, up), -up);
        UniverseTime now = Universe.GetElapsedTime();
        doubleQuat ccf2Cci = VehicleReferenceFrameEx.CcfStatesToCci(body, now, b.RailPos, double3.Zero, out double3 posCci, out double3 velCci);
        doubleQuat body2Cce = doubleQuat.Concatenate(body2Ccf.Concatenate(ccf2Cci), body.GetCci2Cce());
        Orbit orbit = Orbit.CreateFromStateCci(body, now, posCci, velCci, k.OrbitColor);
        InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = k, Orbit = orbit, Body2Cce = body2Cce, BodyRates = double3.Zero });
    }

    /// <summary>A crate is about to stand there (its CoM, up and long axis): the robots outside within its walls go to its nearer side.</summary>
    internal static int StepAside(double3 at, double3 up, double3 along)
    {
        double3 across = double3.Normalize(double3.Cross(along, up));
        int n = 0;
        foreach (Bot b in AllBots())
        {
            if (b.At != Where.Out || b.Body is not KittenEva k || k.IsDisposed || k.Parent is not Celestial body) continue;
            double3 p = CcfOf(k), d = p - at;
            double x = double3.Dot(d, across), y = double3.Dot(d, along), hx = OptimusCrateGeo.W / 2 + 0.3, hy = OptimusCrateGeo.L / 2 + 0.3;
            if (Math.Abs(x) > hx || Math.Abs(y) > hy || Math.Abs(double3.Dot(d, up)) > 4) continue;
            double3 to = p + across * ((x >= 0 ? hx + 0.4 : -hx - 0.4) - x), u = double3.Normalize(to);
            b.RailPos = MiningWorld.Ground(body, to) + u * 0.69;
            b.RailFwd = Flat(across, u, across);
            PutBodyAt(b, k);
            n++;
        }
        return n;
    }

    /// <summary>The body on rails put where its steps took it (KSA's surface path takes the new place, as StarAnt.RailStep does).</summary>
    private static void PlaceOnRails(Bot b, KittenEva k)
    {
        if (k.Parent is not Celestial body || !k.Situation.IsOnRails()) return;
        double3 up = double3.Normalize(b.RailPos);
        double3 f = Flat(b.RailFwd, up, b.RailFwd);
        doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(f, double3.Cross(f, up), -up);       // the body: X forward, Y right, Z down
        PhysicsStates st = k.GetPhysicsStatesMutable();
        st.UpdateFromSurface(Universe.GetElapsedTime(), body, b.RailPos, q, st.Props.Situation);
    }

    /// <summary>Fallen (KSA: Tumbling): the drawn robot braces and follows the body; once the body lies still it gets up, drawn, in its own time,
    /// from the way it lies (face down: push-up, hands and knees, crouch; face up: sits up, knees up, crouch), while the body under it (righted by KSA
    /// in a moment, never drawn) steps to where its feet end up and waits.</summary>
    private static void UpdateFall(Bot b, KittenEva k, double3 pos, doubleQuat body2Ccf, double3 upCcf, double3 fwdCcf, double dt)
    {
        LocomotionMode mode = k.LocomotionState.Mode;
        double now = KsaBridge.Now;
        switch (b.Fall)
        {
            case FallState.None:
                if (mode == LocomotionMode.Tumbling) { b.Fall = FallState.Down; b.FallAt = now; b.PushUntil = 0; Log.Info($"Optimus {b.Name}: fell"); }
                break;
            case FallState.Down:
                if (mode is LocomotionMode.Rightening or LocomotionMode.Grounded && now - b.FallAt > 0.2)
                {
                    double3 robotUp = Za.Transform(RobotToBody).Transform(body2Ccf);
                    if (double3.Dot(robotUp, upCcf) > Math.Cos(35 * Math.PI / 180)) { b.Fall = FallState.None; Log.Info($"Optimus {b.Name}: landed on its feet"); break; }
                    bool prone = double3.Dot(fwdCcf, upCcf) < 0;
                    double3 head = robotUp - upCcf * double3.Dot(robotUp, upCcf);
                    if (head.LengthSquared() < 1e-6) head = fwdCcf - upCcf * double3.Dot(fwdCcf, upCcf);
                    head = double3.Normalize(head);
                    b.GetUpFwd = prone ? head : -head;
                    b.Anim.GetUpProne = prone;
                    double3 ground = pos - upCcf * O.CapsuleR;          // under its pelvis (the body's centre of mass), lying
                    b.GetUpOrigin = ground - b.GetUpFwd * b.Anim.GetUpPelvisY;
                    b.GetUpT = 0;
                    b.Fall = FallState.GettingUp;
                    Log.Info($"Optimus {b.Name}: getting up ({(prone ? "face down" : "face up")})");
                }
                break;
            case FallState.GettingUp:
                if (mode == LocomotionMode.Tumbling && b.GetUpT > 0.6) { b.Fall = FallState.Down; b.FallAt = now; break; }
                b.GetUpT += Math.Min(dt, 0.1);
                b.GetUpMove = ThrusterMapFlags.None;
                if (mode == LocomotionMode.Grounded)
                {
                    double3 feet = pos - k.CenterOfMassAsmb.Transform(body2Ccf);
                    double along = double3.Dot(b.GetUpOrigin - feet, b.GetUpFwd);
                    if (Math.Abs(along) > 0.06) { b.GetUpMove = along > 0 ? ThrusterMapFlags.TranslateForward : ThrusterMapFlags.TranslateBackward; b.GetUpBack = along < 0; }
                }
                if (b.GetUpT >= b.Anim.GetUpLength) { b.Fall = FallState.None; Log.Info($"Optimus {b.Name}: up again"); }
                break;
        }
        b.Anim.Falling = b.Fall == FallState.Down;
        b.Anim.GetUpT = b.Fall == FallState.GettingUp ? b.GetUpT : -1;
    }

    // ------------------------------------------------------------------ walking smarter (user 11-10: "que sea algo más lista")
    private static readonly List<(Bot b, double3 pos, double speed)> Others = new();
    private static readonly List<Vehicle> CratesHere = new();
    private const double KeepClearM = 1.0;

    /// <summary>Stuck (trying to walk, hardly moving for 1.5 s): a detour to one side for 1.2 s, the other side the next time; near its goal after 3 tries it stops there;
    /// after 8 it gives up (BLOCKED). Never while backing onto a charger.</summary>
    private static void Unstick(Bot b, double3 pos, double3 up, double sp, double gameDt)
    {
        // real seconds, not game time (11-10: under warp every frame looked like 1.5 s stuck: detours every frame, they gave up)
        double wallNow = Environment.TickCount64 / 1000.0, dt = Math.Clamp(wallNow - b.UnstickWall, 0, 0.5);
        b.UnstickWall = wallNow;
        if (gameDt <= 0) return;                 // the game paused (saving, the menu): nobody is stuck (12-25: every robot "stuck" at each save)
        if (b.Goal is not double3 g || b.Fall != FallState.None || b.Backing || b.Battery <= 0.02 || Clock - b.Since < 2) { b.SlowFor = 0; return; }
        if (sp < 0.12) b.SlowFor += dt;
        else
        {
            b.SlowFor = 0;
            if (sp > 0.6) { b.GoodFor += dt; if (b.GoodFor > 3) b.Detours = 0; }
        }
        if (b.SlowFor < 1.5 || Clock < b.DetourUntil) return;
        b.SlowFor = 0;
        b.GoodFor = 0;
        b.Detours++;
        double3 d = g - pos;
        d -= up * double3.Dot(d, up);
        if (b.Detours >= 3 && d.Length() < 1.5 && !b.Returning && !b.ToPort)
        {
            b.Goal = null; b.Task = "IDLE"; b.Detours = 0;
            Log.Info($"Optimus {b.Name}: its spot is blocked, stopped {d.Length():0.0} m short");
        }
        else if (b.Detours >= 8)
        {
            b.Goal = null; b.Task = "BLOCKED"; b.Returning = b.ToPort = false; b.Detours = 0;
            Log.Warn($"Optimus {b.Name}: blocked, gave up {d.Length():0.0} m from its goal");
        }
        else if (b.Detours <= 3)
        {
            // stuck: plan again, the robots standing in the way now part of the map (no turning about at random, user 11-10)
            b.NavReplan = true;
            if (b.Detours >= 2 && Base.Nav.InWall(pos)) b.GhostUntil = Clock + 6;       // left standing inside a building (off rails): out of it at once, not after five tries
            Log.Info($"Optimus {b.Name}: stuck, planning round what is in the way (try {b.Detours}){WhereLog(b, pos, g)}");
        }
        else
        {
            // still stuck: a step back, then plan again
            b.DetourSide = 0;
            b.DetourUntil = Clock + 0.7;
            if (b.Detours >= 5) b.GhostUntil = Clock + 6;       // no way round a building's wall (Solids): through it, better than a job never done
            b.NavReplan = true;
            Log.Info($"Optimus {b.Name}: stuck, a step back (try {b.Detours})");
        }
    }

    /// <summary>For the log: where a stuck robot is and where it goes, in the nearest site's frame.</summary>
    private static string WhereLog(Bot b, double3 pos, double3 g)
    {
        Base.BaseWorld.Site? s = Base.BaseWorld.Sites.OrderBy(x => (x.Origin - pos).Length()).FirstOrDefault();
        if (s == null || (s.Origin - pos).Length() > 60) return "";
        double3 a = s.ToLocal(pos), t = s.ToLocal(g);
        return $" at {a.X:0.0},{a.Y:0.0} of {s.Name} going to {t.X:0.0},{t.Y:0.0}, task {b.Task}";
    }

    /// <summary>The way to walk toward its goal: round any crate in the way (to the best corner), clear of the others (pushed off those near, passing on the right
    /// of one coming at it), or on its detour. Straight while backing onto a charger.</summary>
    private static double3 Steer(Bot b, double3 pos, double3 up, double3 g)
    {
        double3 d = g - pos;
        d -= up * double3.Dot(d, up);
        double dist = d.Length();
        if (dist < 1e-4) return double3.Zero;
        double3 dir = d / dist;
        if (b.Backing) return dir;
        // the way there: planned round every obstacle (Base.Nav, A* on the base's ground), not guessed corner by corner
        if (Base.Nav.Next(b, pos, g) is double3 wp)
        {
            double3 wd = wp - pos;
            wd -= up * double3.Dot(wd, up);
            if (wd.LengthSquared() > 1e-4) dir = double3.Normalize(wd);
        }
        double3 right = double3.Cross(dir, up);
        if (Clock < b.DetourUntil) return Flat(-dir, up, dir);          // the step back
        double3 push = double3.Zero;
        foreach (var (o, op, _) in Others)
        {
            if (o == b) continue;
            double3 r = pos - op;
            r -= up * double3.Dot(r, up);
            double dd = r.Length();
            if (dd > KeepClearM || dd < 1e-3) continue;
            double w = (KeepClearM - dd) / KeepClearM;
            // one walking ahead of me the same way: I follow it, no pushing (11-10: four with plates pushed each other and crawled)
            if (o.Speed >= 0.2 && double3.Dot(-r / dd, dir) > 0.3) { push += right * (0.25 * w); continue; }
            push += r / dd * (w * (o.Speed < 0.2 ? 0.5 : 0.9));              // one standing still: passed close by, not given a wide berth
            if (double3.Dot(-r / dd, dir) > 0.6) push += right * (0.5 * w);       // one in front: round it on the right
        }
        double near = Math.Clamp(dist, 0.2, 1.0);                                   // close to its goal the others count less
        return Flat(dir + push * near, up, dir);
    }

    private static double3 Flat(double3 v, double3 up, double3 fallback)
    {
        v -= up * double3.Dot(v, up);
        return v.LengthSquared() > 1e-8 ? double3.Normalize(v) : fallback;
    }

    /// <summary>A crate between it and its goal: the way to the corner (0.7 m off the walls) that makes the shorter way round; null if the way is clear.</summary>
    private static double3? AroundCrates(double3 pos, double3 g, double3 up)
    {
        double hx = C.W / 2 + 0.35, hy = C.L / 2 + 0.35, cx = C.W / 2 + 0.7, cy = C.L / 2 + 0.7;
        foreach (Vehicle crate in CratesHere)
        {
            if (crate.IsDisposed || (CcfOf(crate) - pos).Length() > 20) continue;
            double3 p = CcfToCrate(crate, pos), q = CcfToCrate(crate, g);
            if (Math.Abs(p.X) < hx && Math.Abs(p.Y) < hy) continue;              // beside a wall (a charger): straight on
            double lx = q.X - p.X, ly = q.Y - p.Y, len = Math.Sqrt(lx * lx + ly * ly);
            if (len < 1e-3) continue;
            double back = Math.Min(0.6, len);                                    // a goal against the wall (a charger) is not "through" it
            double qx = q.X - lx / len * back, qy = q.Y - ly / len * back;
            if (!SegHitsBox(p.X, p.Y, qx, qy, hx, hy)) continue;
            double best = double.MaxValue;
            double3 bestC = default;
            bool found = false;
            foreach (double sx in new[] { -1.0, 1.0 })
                foreach (double sy in new[] { -1.0, 1.0 })
                {
                    double ux = sx * cx, uy = sy * cy;
                    if (SegHitsBox(p.X, p.Y, ux, uy, hx - 0.05, hy - 0.05)) continue;     // that corner is behind the crate from here
                    double cost = Math.Sqrt((ux - p.X) * (ux - p.X) + (uy - p.Y) * (uy - p.Y)) + Math.Sqrt((q.X - ux) * (q.X - ux) + (q.Y - uy) * (q.Y - uy));
                    if (cost < best) { best = cost; bestC = new double3(ux, uy, 0); found = true; }
                }
            if (!found) continue;
            double3 w = CrateToCcf(crate, bestC) - pos;
            w -= up * double3.Dot(w, up);
            if (w.LengthSquared() > 1e-6) return double3.Normalize(w);
        }
        return null;
    }

    /// <summary>A building in the way (BaseWorld.Obstacles): round it by the best corner; straight in when its goal is inside (its work there).</summary>
    private static double3? AroundBuildings(double3 pos, double3 g, double3 up)
    {
        foreach (var (s, hx, hy0, hy1) in BaseWorld.Obstacles())
        {
            if ((s.Origin - pos).Length() > 40) continue;
            double3 p = s.ToLocal(pos), q = s.ToLocal(g);
            double cy = (hy0 + hy1) / 2, hy = (hy1 - hy0) / 2;
            p.Y -= cy; q.Y -= cy;
            if (Math.Abs(p.X) < hx && Math.Abs(p.Y) < hy || Math.Abs(q.X) < hx && Math.Abs(q.Y) < hy) continue;
            if (!SegHitsBox(p.X, p.Y, q.X, q.Y, hx, hy)) continue;
            double best = double.MaxValue;
            double3? bc = null;
            foreach (double sx in new[] { -1.0, 1.0 })
                foreach (double sy in new[] { -1.0, 1.0 })
                {
                    double ux = sx * (hx + 0.5), uy = sy * (hy + 0.5);
                    if (SegHitsBox(p.X, p.Y, ux, uy, hx - 0.05, hy - 0.05)) continue;
                    double cost = Math.Sqrt((ux - p.X) * (ux - p.X) + (uy - p.Y) * (uy - p.Y)) + Math.Sqrt((q.X - ux) * (q.X - ux) + (q.Y - uy) * (q.Y - uy));
                    if (cost < best) { best = cost; bc = new double3(ux, uy + cy, 0); }
                }
            if (bc is not double3 corner) continue;
            double3 w = s.ToCcf(corner) - pos;
            w -= up * double3.Dot(w, up);
            if (w.LengthSquared() > 1e-6) return double3.Normalize(w);
        }
        return null;
    }

    /// <summary>Does the segment cross the box |x| &lt; hx, |y| &lt; hy (Liang-Barsky)?</summary>
    private static bool SegHitsBox(double px, double py, double qx, double qy, double hx, double hy)
    {
        double t0 = 0, t1 = 1, dx = qx - px, dy = qy - py;
        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
        return Clip(-dx, px + hx) && Clip(dx, hx - px) && Clip(-dy, py + hy) && Clip(dy, hy - py) && t0 < t1;
    }

    /// <summary>TRIP (crate controls): tips it over the way it faces, to see it get up.</summary>
    public static void Trip(Bot b)
    {
        if (b.At != Where.Out || b.Body == null || b.Fall != FallState.None) return;
        b.PushUntil = Clock + 1.0;
    }

    private static bool CrateSunlit(Vehicle crate) => !OptimusCrate.IsDark(crate);

    /// <summary>On rails (11-20 warp fps): the crate's sunlight worked out once a frame, not in each of the frame's steps.</summary>
    private static double SunlitThisFrame(Vehicle crate)
    {
        if (!_sunlit.TryGetValue(crate.Id, out var c) || c.frame != _railFrame) _sunlit[crate.Id] = c = (_railFrame, CrateSunlit(crate));
        return c.lit ? 45 : -40;
    }

    // ------------------------------------------------------------------ the chargers outside (tools/hls/blender/optimus_crate.py charger(): 7 a flank, behind the places, 0.92 m up)
    /// <summary>The robot's feet plugged in to the charger behind place k: its back port on the connector (Blender crate frame).</summary>
    private static double3 PortDock(int k)
    {
        double sx = k < 7 ? -1 : 1;
        double back = -O.Port.Y;                                   // its back port behind its origin
        return new double3(sx * (C.W / 2 + 0.055 + back + 0.004), (k % 7 - 3) * Pitch, 0);
    }

    /// <summary>In front of that charger, a stride out: from here it walks backwards onto it.</summary>
    private static double3 PortApproach(int k)
    {
        double3 d = PortDock(k);
        return new double3(d.X + Math.Sign(d.X) * 0.75, d.Y, 0);
    }

    /// <summary>To the charger behind its place, outside: there, its back to the wall, it walks backwards onto the connector.</summary>
    public static string GoCharge(Bot b)
    {
        if (b.At != Where.Out || b.Body == null) return "";
        Vehicle? crate = CrateOf(b);
        // its own port or a place at a charging station, whichever is nearer (one that gives nothing now counts as far away)
        b.ChargeSite = 0;
        b.DockK = -1;
        double3 at = CcfOf((KittenEva)b.Body);
        double3? own = PortCcf(b, crate, true);
        double far = own is double3 o ? (o - at).Length() + (PortDry(b, crate) ? 5000 : 0) : 5000;
        var (st, place) = RobotChargers.Nearest(b, at, b.Body.Parent?.Id ?? "", far);
        if (st != null) { b.ChargeSite = st.Id; b.ChargeK = place; b.PortK = b.DockK = -1; own = st.ToCcf(RobotChargers.Place(place, true)); }
        if (own is not double3 port) return b.Lunar ? "no charging dock for it" : "its crate is not here";
        b.NoPowerS = 0;
        BaseJobs.Release(b, "charging");
        b.Returning = false;
        b.Backing = false;
        b.ToPort = true;
        b.Goal = port;
        b.Task = "TO PORT";
        return "";
    }

    /// <summary>At the foot of its ramp: the body goes, the drawn robot walks on from the same place and heading, in and up to its place.</summary>
    private static void StepIn(Bot b, Vehicle crate, KittenEva k)
    {
        if (OptimusCrate.Of(crate).Doors < 0.999) { b.Task = "WAITING (DOORS)"; b.Goal = CrateToCcf(crate, OutPath(b.Seat)[^1]); return; }
        double3 at = CcfToCrate(crate, CcfOf(k));
        var path = OutPath(b.Seat);
        path.Reverse();
        path[0] = new double3(at.X, at.Y, 0);
        if (b.ToolWant != null) path = path.Take(path.Count - 1).ToList();          // to the front of its place, under the rack (not up onto its foot rest)
        // its heading now, in the crate's frame
        PhysicsStates st = k.GetPhysicsStatesMutable();
        PhysicsStates.GetStatesCcf(in st.Origin, in st.Kinematic, out double3 _, out double3 _, out doubleQuat body2Ccf);
        double3 fwdCcf = Ya.Transform(RobotToBody).Transform(body2Ccf);
        double3 c0 = CcfToCrate(crate, CcfOf(k)), c1 = CcfToCrate(crate, CcfOf(k) + fwdCcf);
        b.KinYaw = Math.Atan2(-(c1.X - c0.X), c1.Y - c0.Y);
        b.KinPos = path[0];
        b.Path = path;
        b.PathAt = 0;
        b.Outward = false;
        b.WaitUntil = 0;
        b.At = Where.Inside;
        b.Returning = false;
        b.Task = b.ToolWant != null ? "TO THE RACK" : "BOARDING";
        if (Program.ControlledVehicle == k) Program.ControlledVehicle = crate;
        ByVehicle.Remove(k.Id);
        b.Body = null;
        VirtualConstellation.DestroySilently(k);
        Log.Info($"Optimus {b.Name}: at the ramp, walking in");
    }

    // ------------------------------------------------------------------ becoming real (in KSA's input events, where KSA makes its EVA kittens)
    private static void SpawnPostfix()
    {
        SpawnLunar();
        if (Spawns.Count == 0) return;
        var list = Spawns.ToList();
        Spawns.Clear();
        foreach (var (b, crate) in list)
        {
            try { Spawn(b, crate); }
            catch (Exception ex) { Log.Error($"Optimus {b.Name}: could not become real", ex); }
        }
    }

    private static void Spawn(Bot b, Vehicle crate)
    {
        if (crate.IsDisposed || crate.Parent == null) return;
        PartTemplate? tpl = ModLibrary.Get<PartTemplate>(O.Part);
        if (tpl == null) { Message = "the Optimus part is not installed"; return; }
        var root = new Part(tpl.Id, tpl);
        PartTree tree = root.CreateOwnTree();
        tree.ResetCachedPosMatrixValues();
        tree.ReinitializeDerivedValues();
        var mp = tree.ComputeInertMassPropertiesAsmb() + tree.ComputePropellantMassPropertiesAsmb();
        double3 com = double3.Unpack(in mp.Offset);
        doubleQuat a2cci = crate.GetAsmb2Cci();
        StateVectors sv = crate.Orbit.StateVectors;
        double3 feetCci = sv.PositionCci + (Mb(b.KinPos) - crate.CenterOfMassAsmb).Transform(a2cci);
        double3 upCci = Mb(Za).Transform(a2cci);
        double3 fwdB = new(-Math.Sin(b.KinYaw), Math.Cos(b.KinYaw), 0);
        double3 fwdCci = Mb(fwdB).Transform(a2cci);
        double3 rightCci = double3.Cross(fwdCci, upCci);
        doubleQuat body2Cci = KittenJeb.Modules.DockJets.FromAxes(fwdCci, rightCci, -upCci);
        double3 comCci = feetCci + upCci * 0.02 + com.Transform(body2Cci);
        if (crate.Parent is not Celestial cel) return;
        doubleQuat body2Cce = doubleQuat.Concatenate(body2Cci, cel.GetCci2Cce());
        var k = new KittenEva(Universe.CurrentSystem!, Character, body2Cce, crate.BodyRates, crate.Parent, b.VehicleId, root, crate.Orbit);
        Orbit orbit = Orbit.CreateFromStateCci(crate.Parent, sv.StateTime, comCci, sv.VelocityCci, crate.OrbitColor);
        k.Teleport(orbit, body2Cce, crate.BodyRates);
        crate.Parent.Children.Add(k);
        k.UpdatePerFrameData();
        k.UpdateAfterPartTreeModification();
        b.Body = k;
        b.At = Where.Out;
        ByVehicle[k.Id] = b;
        ByRenderable[k.Renderable] = b;
        int sy = b.KinPos.Y >= 0 ? 1 : -1;
        if (BaseJobs.Of(b) != null) { b.Goal = null; b.Task = "IDLE"; }       // back out with its tool: on with its job
        if (b.HasJack) b.JackOutAt = Clock;
        else { b.Goal = CrateToCcf(crate, Muster(b, sy)); b.Task = "WALKING"; }
        b.Since = Clock;
        // made under warp (Frozen): straight on rails where it stands (a body in physics at x100 would bounce); its own steps walk it from there
        if (Frozen)
        {
            try
            {
                PhysicsStates rs = k.GetPhysicsStatesMutable();
                rs.Props.Situation = Situation.Landed;
                rs.Kinematic.VelocityPhys = double3.Zero;
                rs.Kinematic.AngularVelocityPhys = double3.Zero;
                PhysicsStates.GetStatesCcf(in rs.Origin, in rs.Kinematic, out double3 rp, out double3 _, out doubleQuat rq);
                rs.UpdateFromSurface(Universe.GetElapsedTime(), cel, rp, rq, rs.Props.Situation);
                HlsPark.LookNow();
                Log.Info($"Optimus {b.Name}: made on rails (warp x{Universe.GetSimulationSpeed():0}), situation {k.Situation}");
            }
            catch (Exception ex) { Log.Warn($"Optimus {b.Name}: could not be put on rails at once: {ex.Message}"); }
        }
        Log.Info($"Optimus {b.Name}: real at the foot of the ramp");
    }

    // ------------------------------------------------------------------ walking: the KittenEva's inputs as if a player held W toward the goal
    private static void PrepareWorkerPrefix(KittenEva __instance)
    {
        try
        {
            if (_manual == null || Of(__instance) is not Bot b) return;
            ref ManualControlInputs m = ref _manual(__instance);
            if (FrozenNow(__instance)) { m.ThrusterCommandFlags = ThrusterMapFlags.None; m.Sprint = false; return; }
            if (b.Fall == FallState.Down) { m.ThrusterCommandFlags = ThrusterMapFlags.None; m.Sprint = false; }
            else if (b.Fall == FallState.GettingUp) { m.ThrusterCommandFlags = b.GetUpMove; m.Sprint = false; }
            else if (b.Goal != null && b.Battery > 0.02 && __instance.LocomotionState.Mode is not (LocomotionMode.Mmu or LocomotionMode.Airborne)) { m.ThrusterCommandFlags = ThrusterMapFlags.TranslateForward; m.Sprint = false; }
            else if (Program.ControlledVehicle != __instance) m.ThrusterCommandFlags = ThrusterMapFlags.None;
            else if (b.Battery <= 0.02) m.ThrusterCommandFlags = ThrusterMapFlags.None;
            // jumping (by hand only): KSA jumps the moment the key is down; the robot crouches first and pushes off after CrouchS (user 11-10: realistic, Moon)
            bool want = (m.ThrusterCommandFlags & ThrusterMapFlags.TranslateUp) != 0;
            m.ThrusterCommandFlags &= ~ThrusterMapFlags.TranslateUp;
            double now = KsaBridge.Now;
            LocomotionMode mode = __instance.LocomotionState.Mode;
            if (!want && b.Jump == 0) b.JumpLatch = false;
            switch (b.Jump)
            {
                case 0:
                    if (want && !b.JumpLatch && mode == LocomotionMode.Grounded && b.Fall == FallState.None && b.Battery > 0.05) { b.Jump = 1; b.JumpAt = now; }
                    break;
                case 1:
                    if (mode != LocomotionMode.Grounded || b.Fall != FallState.None) { b.Jump = 0; b.JumpLatch = true; }
                    else if (now - b.JumpAt >= CrouchS) b.Jump = 2;
                    break;
                case 2:
                    m.ThrusterCommandFlags |= ThrusterMapFlags.TranslateUp;
                    if (mode != LocomotionMode.Grounded || now - b.JumpAt > CrouchS + 0.3) { b.Jump = 0; b.JumpLatch = true; }
                    break;
            }
        }
        catch { }
    }

    private static void PrepareWorkerPostfix(KittenEva __instance)
    {
        try
        {
            if (_chars == null || _prepChar == null || Of(__instance) is not Bot b) return;
            ref CharacterControlInputs ci = ref _chars(__instance);
            if (__instance.Parent is Celestial c)
            {
                double3 pos = CcfOf(__instance);
                double3 up = double3.Normalize(pos);
                double3? face = null;
                bool back = false;
                if (FrozenNow(__instance)) { }
                else if (b.Fall == FallState.GettingUp) { face = b.GetUpFwd; back = b.GetUpBack; }
                else if (b.Fall == FallState.None && b.Goal is double3 g)
                {
                    double3 s = Steer(b, pos, up, g);
                    if (s.LengthSquared() > 0.5)
                    {
                        // smoothed: no flicking from side to side (a flicking target velocity kept them nearly still)
                        // (not near the goal: smoothed there it circled round it, 11-10 "dan vueltas sobre sí mismos")
                        double toGoal = (b.Goal!.Value - pos).Length();
                        if (toGoal > 2.0 && b.SteerDir.LengthSquared() > 0.5 && double3.Dot(b.SteerDir, s) > -0.3) s = double3.Normalize(b.SteerDir * 0.8 + s * 0.2);
                        b.SteerDir = s;
                        face = s; back = b.Backing;
                    }
                }
                if (face is double3 f0)
                {
                    doubleQuat ccf2Cce = c.GetCcf2Cce();
                    double3 f = f0.Transform(ccf2Cce), u = up.Transform(ccf2Cce);
                    double3 r = double3.Cross(f, u);
                    ci.CameraForwardCce = float3.Pack(in f);
                    ci.CameraRightCce = float3.Pack(in r);
                    // walking backwards (onto a charger, or under itself getting up): the up vector doubled tells StepGroundedPostfix to face away from the way it goes
                    double3 u2 = back ? u * 2 : u;
                    ci.CameraUpCce = float3.Pack(in u2);
                    ci.DirectControl = true;
                }
            }
            // always with the robot's own tuning (slower, small hop); KSA passed the kitten's
            _prepChar.Invoke(__instance, new object[] { ci, TuningFor(b) });
        }
        catch (Exception ex) { Log.Debug($"Optimus walk: {ex.Message}"); }
    }

    /// <summary>KSA's kitten always faces the way it walks; an Optimus backing onto a charger faces away from it (user 11-06: "caminaran de espaldas").
    /// The flag: CameraUpCce longer than 1 (only StepMmu reads it, as a direction).</summary>
    private static void StepGroundedPostfix(in CharacterControlInputs inputs, in LocomotionFacts facts, ref LocomotionState state, ref LocomotionCommand __result)
    {
        if (inputs.CameraUpCce.LengthSquared() < 2.25f) return;
        // three times as long: in first person it faces where its eyes look, standing too, and goes sideways and backwards without turning (12-25)
        if (inputs.CameraUpCce.LengthSquared() > 6.25f)
        {
            float3 f = inputs.CameraForwardCce.Transform(facts.Cce2Phys);
            f -= facts.UpDirPhys * float3.Dot(f, facts.UpDirPhys);
            if (f.LengthSquared() < 1e-4f) return;
            f /= f.Length();
            __result.FacingDirPhys = f;
            state.FacingDirPhys = f;
            return;
        }
        float3 v = __result.TargetVelocityPhys;
        if (v.LengthSquared() < 1e-4f) return;
        float3 back = -v / v.Length();
        __result.FacingDirPhys = back;
        state.FacingDirPhys = back;
    }

    /// <summary>A robot with somewhere to go is never parked on rails by KSA (parked, it took no steps: 11-06 "le digo de ir a un sitio y no camina").</summary>
    private static bool NoRailsPrefix(VehicleUpdateState vehicleState, ref bool __result)
    {
        // the robots' crates too, while they are frozen (11-11 log: 14/14 robots on rails, the bubble still full physics: "'KJ_CRATE_LEGTEST' not parked")
        if (Frozen && vehicleState.ReadOnlyVehicle is Vehicle cv && OptimusCrate.Is(cv) && Program.ControlledVehicle != cv)
        {
            vehicleState.GetNewStates().Props.MotionlessTime = 2f;
            __result = false;
            return false;
        }
        if (vehicleState.ReadOnlyVehicle is Vehicle rv && HlsPark.Rests(rv))                       // a kitten standing still under warp (12-25)
        {
            vehicleState.GetNewStates().Props.MotionlessTime = 2f;
            __result = false;
            return false;
        }
        if (vehicleState.ReadOnlyVehicle is not KittenEva k || Of(k) is not Bot b) return true;      // out of its crate: never parked (parked, an order took ~10 s to wake it, 11-06)
        // frozen (11-11): parked where it stands, on its feet - Landed on rails, fixed to the ground
        bool park = FrozenNow(k) && (b.ForcePark || b.Fall == FallState.None && k.LocomotionState.Mode == LocomotionMode.Grounded);
        vehicleState.GetNewStates().Props.MotionlessTime = park ? 2f : 0f;
        __result = false;
        return false;
    }

    /// <summary>12-23 (user: "el warp no sube, como si algo lo parase"): two robots stood 0.6 m apart when the warp began. With a body that near KSA runs its
    /// contact simulation for the whole bubble, and reading it back takes every body still awake there off the rails again (ConstraintSim: WakeFromSim), each step:
    /// parked, woken, parked... for ever. One robot of 14 like that kept the ship and the whole colony in full physics, and the lift waiting for its load. A
    /// frozen robot (or its crate) that is on rails stays there: what the simulation did with its body is not read back. Only in the ground's own frame.</summary>
    private static bool StayParkedPrefix(VehicleUpdateState vehicleState)
    {
        if (!vehicleState.GetReadOnlyProps().Situation.IsOnRails() || !vehicleState.Origin.BubFrame.IsCcf()) return true;
        if (vehicleState.ReadOnlyVehicle is Vehicle rv && HlsPark.Rests(rv)) return false;
        if (!Frozen || vehicleState.ReadOnlyVehicle is not Vehicle v || Program.ControlledVehicle == v) return true;
        return !(OptimusCrate.Is(v) || v is KittenEva k && Of(k) != null);
    }

    /// <summary>An Optimus does not board seats as a kitten does.</summary>
    private static bool BoardPrefix(KittenEva __instance) => Of(__instance) == null;

    /// <summary>This kitten is one of our robots: drawn by us, not by KSA.</summary>
    public static bool Draws(KittenRenderable r) => ByRenderable.ContainsKey(r);

    // ------------------------------------------------------------------ drawing
    private static bool KittenDrawPrefix(KittenRenderable __instance, IViewport viewport, int inFrameIndex, float4x4 transform)
    {
        return !ByRenderable.ContainsKey(__instance);
    }

    /// <summary>The robots in the crates (in their places and walking in or out): in the crate's frame.</summary>
    private static void DrawCratesPostfix(IViewport viewport, int frameIndex) { using (Perf.T("draw.optimus")) DrawCratesInner(viewport, frameIndex); }

    private static void DrawCratesInner(IViewport viewport, int frameIndex)
    {
        if (Crates.Count == 0 || Universe.CurrentSystem == null) return;
        try
        {
            Camera cam = viewport.GetCamera();
            double4x4 r2bD = double4x4.CreateFromQuaternion(RobotToBody);
            float4x4 r2b = float4x4.Pack(in r2bD);
            foreach (Bot[] list in Crates.Values)
                foreach (Bot b in list)
                {
                    if (b.At != Where.Out || b.Body is not KittenEva k || k.IsDisposed) continue;
                    double3 ego = cam.GetPositionEgo(k);
                    if (ego.Length() > BaseDraw.Reach(cam, CullM)) continue;
                    float4x4 m = float4x4.CreateFromQuaternion(floatQuat.Pack(k.Body2Cce)) * float4x4.CreateTranslation(float3.Pack(in ego));
                    m.Translation -= float3.Transform(k.CenterOfMassAsmbF, m) - m.Translation;      // the body's assembly origin: its feet
                    if (b.Fall == FallState.GettingUp && k.Parent is Celestial cel)
                    {
                        // getting up: drawn on the ground where it lay, not on the body (righted at once by KSA); from and back to the body at the ends
                        doubleQuat ccf2Cce = cel.GetCcf2Cce();
                        double3 egoAt = ego + (b.GetUpOrigin - CcfOf(k)).Transform(ccf2Cce);
                        double3 up = double3.Normalize(b.GetUpOrigin).Transform(ccf2Cce), fwd = b.GetUpFwd.Transform(ccf2Cce);
                        doubleQuat qAt = KittenJeb.Modules.DockJets.FromAxes(double3.Cross(fwd, up), fwd, up);
                        doubleQuat qBody = doubleQuat.Concatenate(RobotToBody, k.Body2Cce);
                        double3 feetEgo = new(m.Translation.X, m.Translation.Y, m.Translation.Z);
                        double t = b.GetUpT, len = b.Anim.GetUpLength;
                        double w = Math.Min(Math.Clamp(t / 0.35, 0, 1), Math.Clamp((len - t) / 0.6, 0, 1));
                        w = w * w * (3 - 2 * w);
                        doubleQuat q = ORt.Nlerp(qBody, qAt, w);
                        double3 tr = double3.Lerp(feetEgo, egoAt, w);
                        double4x4 md = double4x4.CreateFromQuaternion(q) * double4x4.CreateTranslation(tr);
                        Draw(b, float4x4.Pack(in md), viewport, frameIndex, k.Parent?.Id == "Mars");
                        continue;
                    }
                    double4x4 yo = double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(Za, b.YawOff));
                    float4x4 r2e = float4x4.Pack(in yo) * r2b * m;
                    Draw(b, r2e, viewport, frameIndex, k.Parent?.Id == "Mars");
                    BaseDraw.Held(b, r2e, viewport, frameIndex);
                }
            foreach (Vehicle crate in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (crate.IsDisposed || !Crates.TryGetValue(crate.Id, out Bot[]? bots)) continue;
                if (cam.GetPositionEgo(crate).Length() > 400) continue;
                float4x4? wm = crate.GetWorldMatrix(cam);
                if (wm == null) continue;
                float4x4 a2e = wm.Value;
                a2e.Translation -= float3.Transform(crate.CenterOfMassAsmbF, a2e) - a2e.Translation;
                double4x4 cb = double4x4.CreateFromQuaternion(CrateBToAsmb);
                float4x4 cb2e = float4x4.Pack(in cb) * a2e;
                foreach (Bot b in bots.Concat(AllBots().Where(x => x.Lunar && x.At == Where.Inside && x.CrateId == crate.Id)))
                {
                    if (b.At == Where.Out) continue;
                    double4x4 rob = ORt.Tr(b.KinPos).Then(ORt.Rot(Za, b.KinYaw)).Matrix();
                    float4x4 r2eIn = float4x4.Pack(in rob) * cb2e;
                    Draw(b, r2eIn, viewport, frameIndex, crate.Parent?.Id == "Mars");
                    BaseDraw.Held(b, r2eIn, viewport, frameIndex);
                }
            }
        }
        catch (Exception ex) { Log.Debug($"Optimus crate draw: {ex.Message}"); }
    }

    /// <summary>Near, middle and far (user 11-06: ~100 Optimus at work): ~51k, ~8k, ~2k triangles; past the last one not drawn.</summary>
    private const float Lod1M = 12, Lod2M = 45, CullM = 700;

    private static void Draw(Bot b, float4x4 robot2Ego, IViewport viewport, int frameIndex, bool mars)
    {
        OptimusAnim a = b.Anim;
        if (b.Lunar) { DrawLunar(a, robot2Ego, viewport, frameIndex); return; }
        float dist = robot2Ego.Translation.Length() / (float)BaseDraw.Lens(viewport.GetCamera());
        if (dist > (BaseDraw.Lens(viewport.GetCamera()) > 2 ? CullM * 4 : CullM)) return;
        PartModelDynamic[]? models = Models(dist < Lod1M ? 0 : dist < Lod2M ? 1 : 2, mars);
        if (models == null) return;
        for (int i = 0; i < OptimusAnim.Count; i++)
        {
            if (i == OptimusAnim.Head && a.HideHead) continue;
            double4x4 m = a.Seg[i].Matrix();
            models[i].AddInstance(new PartModelDynamic.PerInstanceData { ModelMatrix = float4x4.Pack(in m) * robot2Ego, Temperature = 250f }, viewport, frameIndex);
        }
    }

    private static PartModelDynamic[]?[]? _lods, _lodsMars; private static bool _marsFailed;

    /// <summary>The 15 segment models of a level of detail, from a part tree of KJ_OPTVIS made once (never a vehicle).</summary>
    private static PartModelDynamic[]? Models(int lod, bool mars = false)
    {
        // Mars' own: the same robot with its dust on it (KJ_OPTMARS, tools/mars/packsite.py); the clean one without that pack
        if (mars && !_marsFailed)
        {
            if (_lodsMars == null)
                try
                {
                    PartTemplate? tpl = ModLibrary.Get<PartTemplate>(MarsBase.MarsSite.Optimus);
                    if (tpl == null) _marsFailed = true;
                    else
                    {
                        PartTree tree = new Part(tpl.Id, tpl).CreateOwnTree();
                        tree.ReinitializeDerivedValues();
                        var byId = new Dictionary<string, PartModelDynamic>();
                        foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
                        var got = new PartModelDynamic[]?[3];
                        foreach (var (l, names) in new[] { (0, O.Segments), (1, O.SegmentsL1), (2, O.SegmentsL2) })
                        {
                            var f = names.Take(OptimusAnim.Count).Select(n => n.Replace(O.Vis, MarsBase.MarsSite.Optimus)).Select(n => byId.TryGetValue(n, out var pm) || byId.TryGetValue(n[..^1], out pm) ? pm : null).ToArray();
                            got[l] = f.All(x => x != null) ? f! : null;
                        }
                        if (got[0] == null) { _marsFailed = true; Log.Warn("Optimus: the dusty robot's segments are not all there"); }
                        else { _lodsMars = got; Log.Info("Optimus: Mars' dusty robot ready"); }
                    }
                }
                catch (Exception ex) { _marsFailed = true; Log.Error("Optimus: Mars' robot", ex); }
            if (_lodsMars != null) for (int l = lod; l >= 0; l--) if (_lodsMars[l] != null) return _lodsMars[l];
        }
        if (_lods == null && !_modelsFailed)
        {
            try
            {
                PartTemplate? tpl = ModLibrary.Get<PartTemplate>(O.Vis);
                if (tpl == null) { _modelsFailed = true; Log.Warn("Optimus: KJ_OPTVIS not installed"); return null; }
                var root = new Part(tpl.Id, tpl);
                PartTree tree = root.CreateOwnTree();
                tree.ReinitializeDerivedValues();
                var byId = new Dictionary<string, PartModelDynamic>();
                foreach (ref PartModelDynamicModule m in tree.Modules.Get<PartModelDynamicModule>()) byId.TryAdd(m.Parent.Id ?? "", m.PartModelDynamic);
                var lists = new[] { O.Segments, O.SegmentsL1, O.SegmentsL2 };
                _lods = new PartModelDynamic[]?[3];
                for (int l = 0; l < 3; l++)
                {
                    var f = new PartModelDynamic[OptimusAnim.Count];
                    bool all = true;
                    for (int i = 0; i < OptimusAnim.Count; i++)
                    {
                        string inst = lists[l][i], tplId = inst[..^1];
                        if (byId.TryGetValue(inst, out var pm) || byId.TryGetValue(tplId, out pm)) f[i] = pm;
                        else all = false;
                    }
                    _lods[l] = all ? f : null;
                }
                if (_lods[0] == null) { _modelsFailed = true; Log.Warn($"Optimus: segment models not found ({string.Join(", ", byId.Keys.Take(6))}...)"); return null; }
                Log.Info($"Optimus: segment models ready (levels of detail: {_lods.Count(x => x != null)})");
            }
            catch (Exception ex) { _modelsFailed = true; Log.Error("Optimus: models", ex); return null; }
        }
        if (_lods == null) return null;
        for (int l = lod; l >= 0; l--) if (_lods[l] != null) return _lods[l];
        return null;
    }

    // ------------------------------------------------------------------ first person: the eyes in its visor
    /// <summary>The eyes over the body's centre of mass and forward of it, if this is an Optimus.</summary>
    public static (double up, double fwd)? Eyes(KittenEva k)
    {
        if (Of(k) == null) return null;
        double comUp = -k.CenterOfMassAsmb.Z;                   // the body's up is -Z, its feet at 0
        return (O.Neck.Z + 0.10 - comUp, 0.10);
    }

    // ------------------------------------------------------------------ hooks
    public static void Apply(Harmony h)
    {
        try
        {
            _manual = AccessTools.FieldRefAccess<Vehicle, ManualControlInputs>("_manualControlInputs");
            _chars = AccessTools.FieldRefAccess<KittenEva, CharacterControlInputs>("_characterControlInputs");
            _prepChar = AccessTools.Method(typeof(Vehicle), "PrepareCharacterWorkerState");
            h.Patch(AccessTools.Method(typeof(KittenEva), nameof(KittenEva.PrepareWorker)), prefix: new HarmonyMethod(typeof(Optimus), nameof(PrepareWorkerPrefix)),
                postfix: new HarmonyMethod(typeof(Optimus), nameof(PrepareWorkerPostfix)));
            h.Patch(AccessTools.Method(typeof(KittenEva), "TryBoardNearest"), prefix: new HarmonyMethod(typeof(Optimus), nameof(BoardPrefix)));
            h.Patch(AccessTools.Method(typeof(KittenRenderable), nameof(KittenRenderable.UpdateRenderData)), prefix: new HarmonyMethod(typeof(Optimus), nameof(KittenDrawPrefix)));
            h.Patch(AccessTools.Method(typeof(CelestialSystem), nameof(CelestialSystem.UpdateRenderData), new[] { typeof(IViewport), typeof(int) }), postfix: new HarmonyMethod(typeof(Optimus), nameof(DrawCratesPostfix)));
            h.Patch(AccessTools.Method(typeof(InputEvents), nameof(InputEvents.ApplyInputEvents)), postfix: new HarmonyMethod(typeof(Optimus), nameof(SpawnPostfix)));
            h.Patch(AccessTools.Method(typeof(KittenLocomotion), nameof(KittenLocomotion.StepGrounded)), postfix: new HarmonyMethod(typeof(Optimus), nameof(StepGroundedPostfix)));
            h.Patch(AccessTools.Method(typeof(PhysicsBubble), "TryToPutCoastingOnRails"), prefix: new HarmonyMethod(typeof(Optimus), nameof(NoRailsPrefix)));
            h.Patch(AccessTools.Method(typeof(KittenServoPrecomp), nameof(KittenServoPrecomp.Compute)), postfix: new HarmonyMethod(typeof(Optimus), nameof(ServoPostfix)));
        }
        catch (Exception ex) { Log.Error("Optimus: hooks failed", ex); }
        try
        {
            foreach (string n in new[] { nameof(ConstraintSim.UpdateVehicleFromSim), nameof(ConstraintSim.ReadBackFromSim) })
                h.Patch(AccessTools.Method(typeof(ConstraintSim), n), prefix: new HarmonyMethod(typeof(Optimus), nameof(StayParkedPrefix)));
        }
        catch (Exception ex) { Log.Error("Optimus: hook on the contact simulation failed", ex); }
    }

    // ------------------------------------------------------------------ the crate's controls (OptimusCrate.DrawControls)
    public static void DrawControls(Vehicle crate)
    {
        Bot[] bots = BotsOf(crate);
        int aboard = bots.Count(b => b.At == Where.Seat), outside = bots.Count(b => b.At == Where.Out), moving = bots.Count(b => b.At == Where.Inside);
        ImGui.Text($"Robots: {aboard} aboard, {outside} outside{(moving > 0 ? $", {moving} going in or out" : "")}");
        if (ImGui.Button("Deploy all##opt")) Message = DeployAll(crate);
        ImGui.SameLine();
        if (ImGui.Button("Recall all##opt")) Message = RecallAll(crate);
        if (Message.Length > 0) ImGui.TextColored(new float4(1f, 0.6f, 0.2f, 1f), Message);
        foreach (Bot b in bots)
        {
            ImGui.Text($"{b.Name,-5} {b.Battery * 100,3:0}%  {b.TempC,4:0} C  {b.Task}");
            ImGui.SameLine();
            if (b.At == Where.Seat) { if (ImGui.SmallButton($"Out##o{b.Name}")) Message = DeployOne(crate, b.Seat); }
            else if (b.At == Where.Out && b.Body != null)
            {
                if (ImGui.SmallButton($"Control##c{b.Name}")) TakeControl(b.Body);
                ImGui.SameLine();
                if (ImGui.SmallButton($"Back##b{b.Name}")) Message = Recall(b);
                ImGui.SameLine();
                if (ImGui.SmallButton($"Charge##p{b.Name}")) Message = GoCharge(b);
                ImGui.SameLine();
                if (ImGui.SmallButton($"Trip##t{b.Name}")) Trip(b);
            }
        }
    }

    public static void TakeControl(KittenEva k)
    {
        try
        {
            AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { k.Id });
            k.SetControlMode(KittenControlMode.Direct);
            if (Of(k) is Bot b) { b.Goal = null; b.ToPort = b.Backing = b.Returning = false; b.Task = "PLAYER"; }
        }
        catch (Exception ex) { Log.Debug($"Optimus control: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ saved with the game (StarAntSave; user 11-10: batteries). The robots outside are KSA vehicles ("Optimus 1-3").
    public sealed class Saved
    {
        public string Crate { get; set; } = "";
        public int Seat { get; set; }
        public double Battery { get; set; } = 1;
        public double TempC { get; set; } = 15;
        public double[]? Goal { get; set; }
        public bool Returning { get; set; }
        public bool ToPort { get; set; }
        public bool Backing { get; set; }
        public bool Charging { get; set; }
        public int ChargeSite { get; set; }
        public int ChargeK { get; set; }
        public int DockK { get; set; } = -1;
    }

    public static List<Saved> SaveAll()
    {
        var list = new List<Saved>();
        foreach (var (crate, bots) in Crates)
            foreach (Bot b in bots)
            {
                bool outside = b.At == Where.Out;
                list.Add(new Saved
                {
                    Crate = crate, Seat = b.Seat, Battery = b.Battery, TempC = b.TempC,
                    Goal = outside && b.Goal is double3 g ? new[] { g.X, g.Y, g.Z } : null,
                    Returning = outside && b.Returning, ToPort = outside && b.ToPort, Backing = outside && b.Backing,
                    Charging = outside && b.Task == "CHARGING (PORT)", ChargeSite = outside ? b.ChargeSite : 0, ChargeK = b.ChargeK, DockK = outside ? DockOf(b) : -1,
                });
            }
        return list;
    }

    public static void LoadAll(List<Saved> rows, Func<string, Vehicle?> byId)
    {
        int n = 0;
        foreach (Saved r in rows)
        {
            Bot b;
            if (r.Crate.StartsWith('F') && int.TryParse(r.Crate[1..], out int home) && r.Seat is >= 0 and < MaxLunar) b = LunarAt(home, r.Seat);
            else
            {
                if (byId(r.Crate) is not Vehicle crate || !OptimusCrate.Is(crate)) continue;
                Bot[] bots = BotsOf(crate);
                if (r.Seat < 0 || r.Seat >= bots.Length) continue;
                b = bots[r.Seat];
            }
            b.Battery = Math.Clamp(r.Battery, 0, 1);
            b.TempC = r.TempC;
            b.Goal = r.Goal is { Length: 3 } g ? new double3(g[0], g[1], g[2]) : null;
            b.Returning = r.Returning; b.ToPort = r.ToPort; b.Backing = r.Backing;
            b.ChargeSite = r.ChargeSite; b.ChargeK = r.ChargeK;
            b.DockK = r.DockK is >= 0 and < FactoryLayout.Docks ? r.DockK : -1;
            if (r.Charging) b.Task = "CHARGING (PORT)";
            else if (b.Goal != null) b.Task = b.Returning ? "RETURNING" : b.ToPort ? "TO PORT" : b.Backing ? "DOCKING" : "WALKING";
            n++;
        }
        Log.Info($"Optimus: {n} robot(s) back as saved (batteries)");
    }

    public static void ResetForLoad()
    {
        Crates.Clear(); ByVehicle.Clear(); ByRenderable.Clear(); Spawns.Clear(); LunarSpawns.Clear();
        _lastT = double.NaN;
    }

    /// <summary>One robot's line on the crate's screens.</summary>
    public static OptimusCrate.RobotLine Line(Vehicle crate, int k)
    {
        Bot b = BotsOf(crate)[k];
        string where = b.At switch { Where.Seat => $"aboard, place {k + 1}", Where.Inside => "in the crate", _ => "outside" };
        return new OptimusCrate.RobotLine(where, b.Battery, b.TempC, b.Task);
    }
}
