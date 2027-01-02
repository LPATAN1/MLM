using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Four StarAnts under a crate (user 11-05, docs/LUNAR_MOVER.md 3, 4, 10). They line up off its long side, go in sideways, low, between its legs (these are at its short ends), raise their
/// wheels and it comes up on them; the crate then goes where they are sent, and is set down. As one: one pose for the crate, each unit follows its place under it (v = V + k * error).
///
/// The crate is held by setting its speeds: 3 cm clear of their decks, on its way with them. Simplification: its weight does not load their springs, as a spring tuned for 600 kg carrying
/// 2.8 t on the Moon would bottom out. What the weight does cost: they go slower.
/// </summary>
internal static class StarAntCarry
{
    /// <summary>Rider: on a lift's platform, locked to it, going up or down with it as a load does.</summary>
    public enum Stage { Approach, Enter, Lift, Carry, Lower, Exit, Rider }

    public sealed class Job
    {
        /// <summary>Null: a group of units locked together, with no load (user 11-05: groups of 2, of 4...).</summary>
        public Vehicle? Crate;
        public double[] SY = Array.Empty<double>(), SZ = Array.Empty<double>();
        public Vehicle[] Ants = Array.Empty<Vehicle>();
        public Stage Stage;
        public double3 Pose, Goal, Y, Z, Vel;
        public double Side, Line, Speed, Spin, Started;
        /// <summary>How much wider the line is than their places, while they get into it: 0.2 m apart they got in each other's way (11-05, the fourth never arrived). It closes as they go in.</summary>
        public double Spread = 1, Line0;
        public bool Queue, UnitMoving, Backing;
        public double3[]? Path;
        public int PathAt;
        public int Next, Phase;
        public double UnitLine, TurnAt, LineSpeed, CheckAt, LogAt;
        public bool HasGoal, Holding, HasWay, KeepUp, Straight, Boarding;
        public Vehicle? Ship;
        public double3 Final, Up, Yt, Zt;
        /// <summary>The player's blueprint (user 11-06, RTS style): where the crate goes and which way its long side lies. They take it there, turn it on the spot and set it down by
        /// themselves. Given before the lift: kept till the crate is up.</summary>
        public bool HasPlace, Aligning;
        public double3 PlaceAt, PlaceY;
    }

    private const double NearM = 1.6;
    private const double NextPointM = 1.0, WayM = 1.5, WaitForM = 1.0;
    private const double AsideM = 6, BoardLine = 6.4, LineSpread = 2, TogetherM = 1.2, ExitGiveUpS = 40, GateM = 0.8, FacingRad = 0.2, TurnGiveUpS = 75;
    private const double AlignSpin = 0.25, AlignDoneRad = 0.004;
    /// <summary>Straight off the lift, the crate's middle this far past the ramps' end before it turns: its half-diagonal (2.5 x 1.25 m: 2.8 m), what it sweeps turning on the spot,
    /// and a margin (user 11-06: it turned with its end still over the ramp - the old 1.25 + 1 m was its half-width, not what it sweeps).</summary>
    private const double TurnClearM = 2.8 + 0.7;
    /// <summary>The waiting area for the units going aboard: this far out in front of the platform's middle (its gates are ~7 m out); those already nearer than WaitNearM stay.</summary>
    private const double WaitAreaM = 14, WaitNearM = 6;
    /// <summary>The most time warp with StarAnts moving (teams and free units): full physics still.</summary>
    public const double MaxWarp = 10;

    /// <summary>The most time warp the teams at work allow now: x10 only while every team drives on open ground to where it was sent.</summary>
    /// Measured 11-06 (cargotest ctwarp=10): at x10 KSA steps the physics 0.33 s at a time and a locked team came apart (units 1-3 m off their places, one 0.95 m up). Above x1 it is
    /// StarAntRail's: on rails, x100.
    public static double WarpCap => StarAntRail.Cap;
    private const double GroupY = 1.6, GroupZ = 0.6, TeamTurn = 0.4, TurnStopRad = 0.6;
    private const double CornerY = 1.9, CornerZ = 0.9, TiltRate = 3;
    private const double BodyH = 0.25, CrateFloor = 0.40, Clear = 0.03, RadialMs = 0.6, HandTurn = 0.35;
    private const double SlotY = 1.25, SlotZ = 0.6, CrateHalfZ = 1.25, ClearZ = 1.0, LinedUpM = 1.0, EnterSpeed = 2.5, EnterAccel = 1.0, CarrySpeed = 2.0, CarryAccel = 0.8, InPlaceM = 0.25, LiftClear = 0.07, GiveUpS = 90;

    public static readonly List<Job> Jobs = new();

    public static Job? OfAnt(Vehicle v) => Jobs.FirstOrDefault(j => j.Ants.Contains(v));
    public static Job? OfCrate(Vehicle v) => Jobs.FirstOrDefault(j => j.Crate == v);

    /// <summary>Is this crate being held: not to be left to KSA's rails.</summary>
    public static bool Holds(Vehicle v) => CargoLift.IsCrate(v) && (OfCrate(v)?.Holding == true || CargoLift.FloorAt(StarAnt.CcfOf(v), out double _));

    /// <summary>How many a load needs (user 11-05: "si necesita 2, 2; si necesita 4, 4"). So far there is only the 2.8 t crate, 5 x 2.5 m. A new kind of cargo says its number here.</summary>
    public static int Need(Vehicle cargo) => 4;

    public static string Start(Vehicle crate, IEnumerable<Vehicle> units)
    {
        if (OfCrate(crate) != null) return "this crate already has its team";
        if (OptimusCrate.Is(crate) && Base.CrateLink.LinkOf(crate) != null) return $"{OptimusCrate.Name(crate)}: {Base.CrateLink.Unplug(crate)}";
        if (OptimusCrate.Is(crate) && !OptimusCrate.Stowed(crate)) return $"{OptimusCrate.Name(crate)}: close its doors and bring its tower down first";
        SetDownAt.Remove(crate);
        double3 at = StarAnt.CcfOf(crate);
        int need = Need(crate);
        var candidates = units.Where(u => OfAnt(u) == null && !u.IsDisposed).OrderBy(u => (StarAnt.CcfOf(u) - at).Length()).ToArray();
        var free = candidates.Take(need).ToArray();
        if (free.Length < need) return $"this load needs {need} StarAnts: select more";
        // the others out of the way, if they stand by the crate
        foreach (Vehicle extra in candidates.Skip(need))
        {
            double3 from = StarAnt.CcfOf(extra);
            double off = Flat(from - at, at);
            if (off < AsideM) { double3 up0 = double3.Normalize(at), away = from - at; away -= up0 * double3.Dot(away, up0); StarAnt.Order(extra, at + (off > 0.1 ? away / off : new double3(1, 0, 0)) * AsideM); }
        }
        doubleQuat q = StarAnt.Body2Ccf(crate);
        double3 up = new double3(1, 0, 0).Transform(q);
        var j = new Job
        {
            Crate = crate, Ants = free, Y = new double3(0, 1, 0).Transform(q), Z = new double3(0, 0, 1).Transform(q), Pose = at - up * crate.CenterOfMassAsmb.X,
            Goal = at, Stage = Stage.Approach, Started = Now,
        };
        double3 mid = free.Aggregate(double3.Zero, (a, u) => a + StarAnt.CcfOf(u)) / free.Length;
        j.Side = double3.Dot(mid - j.Pose, j.Z) >= 0 ? 1 : -1;
        // from a platform they leave on the side away from the ship
        if (CargoLift.OutwardZ(j.Pose) is double3 outward) j.Side = double3.Dot(outward, j.Z) >= 0 ? 1 : -1;
        // each to the place nearest it under the crate
        j.SY = need == 2 ? new[] { -SlotY, SlotY } : new[] { -SlotY, -SlotY, SlotY, SlotY };
        j.SZ = need == 2 ? new[] { 0.0, 0.0 } : new[] { SlotZ * j.Side, -SlotZ * j.Side, SlotZ * j.Side, -SlotZ * j.Side };
        j.Up = up;
        j.Yt = j.Y;
        j.Zt = j.Z;
        var left = free.ToList();
        var order = new Vehicle[need];
        j.Line = 0;
        for (int i = 0; i < need; i++)
        {
            double3 place = PlaceOf(j, i);
            Vehicle nearest = left.OrderBy(u => (StarAnt.CcfOf(u) - place).Length()).First();
            left.Remove(nearest);
            order[i] = nearest;
        }
        j.Ants = order;
        Jobs.Add(j);
        j.Line = 0;
        bool under = Enumerable.Range(0, need).All(i => Flat(StarAnt.CcfOf(order[i]) - PlaceOf(j, i), j.Pose) < 0.8);
        Log.Info(FormattableString.Invariant($"carry: off their places under the crate by {string.Join(" ", Enumerable.Range(0, need).Select(i => Flat(StarAnt.CcfOf(order[i]) - PlaceOf(j, i), j.Pose).ToString("0.00")))} m"));
        if (under)
        {
            BeginLift(j);
            Log.Info($"carry: {need} units already under '{crate.Id}'");
            return "";
        }
        // under it and not quite in their places (1 m off on Mars): sideways into them from where they are. Driving out from under it and back in, one by one, was the whole way round for a metre
        if (Enumerable.Range(0, need).All(i => Flat(StarAnt.CcfOf(order[i]) - PlaceOf(j, i), j.Pose) < NearM))
        {
            j.Stage = Stage.Enter;
            foreach (Vehicle a in order) { StarAnt.ClearOrder(a); StarAnt.SetRide(a, StarAntGeo.RideCruise); }
            Log.Info($"carry: {need} units under '{crate.Id}', into their places");
            return "";
        }
        // on a lift they line up past the end of its ramp, as to go aboard: nearer, their gate was on the ramp itself, and the Martian one has nothing at its sides to get on it by (428)
        j.Line = j.Line0 = LineFor(CargoLift.OutwardZ(j.Pose) != null);
        j.Queue = true;
        j.TurnAt = Now;
        SortFarFirst(j);
        Log.Info($"carry: {need} units go for '{crate.Id}', one by one, from its {(j.Side > 0 ? "+" : "-")}Z side");
        return "";
    }

    internal static double LineFor(bool onLift) => onLift ? BoardLine : Standoff;

    /// <summary>Back on a lift's platform: in a line off the ramp on the side away from the ship, then straight in, as under a crate: never over the side, never from under it. There they lock to it.</summary>
    public static string Board(Vehicle ship, IEnumerable<Vehicle> units)
    {
        if (!CargoLift.PlatformPose(ship, out double3 centre, out double3 y, out double3 z, out double3 up)) return "the lift's platform is not out";
        var free = units.Where(u => OfAnt(u) == null && !u.IsDisposed).Take(4).ToArray();
        if (free.Length == 0) return "select the free units to take back";
        int n = free.Length;
        var j = new Job
        {
            Ship = ship, Boarding = true, Pose = centre, Y = y, Z = z, Yt = y, Zt = z, Up = up, Side = 1, Line = BoardLine, Line0 = BoardLine, Stage = Stage.Approach, Started = Now, TurnAt = Now,
            SY = new double[n], SZ = new double[n],
        };
        for (int i = 0; i < n; i++)
        {
            j.SY[i] = i < 2 ? -SlotY : SlotY;
            j.SZ[i] = (i % 2 == 0 ? 1 : -1) * SlotZ;
        }
        // the nearest goes first, to the place at the far end
        j.Ants = free.OrderBy(u => Flat(StarAnt.CcfOf(u) - centre, centre)).ToArray();
        j.Queue = true;
        SortFarFirst(j);
        Jobs.Add(j);
        // (user 11-06: they waited by a crate far away and came one by one, each the whole way): all together first, to a waiting area in front of the ramp, in a block, giving way
        // to each other; from there one at a time onto the platform
        double3 upC = double3.Normalize(centre);
        double3 wait = centre + z * WaitAreaM;
        wait = upC * double3.Dot(centre, upC) + (wait - upC * double3.Dot(wait, upC));
        var far = j.Ants.Skip(1).Where(u => Flat(StarAnt.CcfOf(u) - wait, wait) > WaitNearM).ToList();
        if (far.Count > 0) StarAntRts.Send(wait, far);
        Log.Info($"carry: {n} units going aboard");
        return "";
    }

    public static Job? BoardingOf(Vehicle ship) => Jobs.FirstOrDefault(j => j.Boarding && j.Ship == ship);

    /// <summary>The boarding is over: they are data again, aboard. Called with them about to go.</summary>
    public static void EndBoarding(Job j)
    {
        int at = Jobs.IndexOf(j);
        if (at >= 0) End(at, "aboard");
    }

    /// <summary>For the test: the farthest any rider is from the middle of the platform really there, flat, not from where this code thinks its place is.</summary>
    public static double RiderFromPlatform(Job j)
    {
        if (j.Ship == null || !CargoLift.PlatformPose(j.Ship, out double3 c, out double3 _, out double3 _, out double3 _)) return 0;
        return j.Ants.Max(a => Flat(StarAnt.CcfOf(a) - c, c));
    }

    /// <summary>For the test: the farthest any of a team is from where it must be, in metres. Height too when it is locked.</summary>
    public static double MaxOff(Job j)
    {
        double most = 0;
        for (int i = 0; i < j.Ants.Length; i++)
        {
            double3 want = PlaceOf(j, i);
            bool locked = j.Stage is Stage.Lift or Stage.Carry or Stage.Lower or Stage.Rider;
            double off = locked ? (StarAnt.CcfOf(j.Ants[i]) - (want + j.Up * (StarAnt.RideOf(j.Ants[i]) - StarAnt.SagM + j.Ants[i].CenterOfMassAsmb.X))).Length() : Flat(StarAnt.CcfOf(j.Ants[i]) - want, j.Pose);
            most = Math.Max(most, off);
        }
        return most;
    }

    private static void BeginLift(Job j)
    {
        j.Line = 0;
        j.Spread = 1;
        j.Stage = Stage.Lift;
        j.Holding = true;
        foreach (Vehicle a in j.Ants) StarAnt.SetRide(a, StarAntGeo.RideHigh);
    }

    internal static readonly Dictionary<Vehicle, (double3 at, double3 up, double3 y)> SetDownAt = new();

    /// <summary>A crate set down: KSA parks it where it stands, it does not drop and bounce on its feet; if anything wakes it, CratePhysics holds it there. 2.8 t on its legs: it does not move
    /// because a StarAnt brushes past (user 11-05: it moved by itself as they left).</summary>
    public static bool ParksNow(Vehicle v) => SetDownAt.ContainsKey(v);

    /// <summary>For the test: how far a crate that has been set down is from where it was left.</summary>
    public static double MovedSince(Vehicle v) => SetDownAt.TryGetValue(v, out var d) ? (StarAnt.CcfOf(v) - d.at).Length() : 0;

    /// <summary>The way out of an order, and its comparison with the ground: all measured flat.</summary>
    private static double3 FlatTo(Job j)
    {
        double3 up = double3.Normalize(j.Pose), d = j.Goal - j.Pose;
        return d - up * double3.Dot(d, up);
    }

    /// <summary>Gently, straight off the platform by the ramp, on the side away from the ship: and they wait there, locked and up, for the player.</summary>
    public static void MoveOut(Job j)
    {
        if (CargoLift.OutwardZ(j.Pose) is not double3 outward) return;
        double3 up = double3.Normalize(j.Pose);
        double3 way = CargoLift.RampOut(j.Pose, outward, TurnClearM);
        j.Goal = j.Final = up * double3.Dot(j.Pose, up) + (way - up * double3.Dot(way, up));
        j.HasWay = false;
        j.HasGoal = true;
        j.KeepUp = true;
        j.Straight = true;
    }

    /// <summary>A new order for those on their way to a crate or to the lift: they drop what they were going to do. Not once a crate is on them or being set down: that is finished first; locked to the lift they stay.</summary>
    public static void Cancel(Job j)
    {
        if (j.Stage is Stage.Lift or Stage.Lower or Stage.Rider) return;
        if (j.Stage == Stage.Exit) return;   // on its way out from under a crate: a moment, and it is free
        int at = Jobs.IndexOf(j);
        if (at < 0) return;
        foreach (Vehicle a in j.Ants) if (!a.IsDisposed) { StarAnt.ClearOrder(a); StarAnt.SetRide(a, StarAntGeo.RideCruise); }
        End(at, "cancelled by a new order");
    }

    public static void SetDown(Job j)
    {
        if (j.Stage != Stage.Carry) return;
        if (j.Crate == null)
        {
            // a group has nothing to set down: it just comes apart
            int at = Jobs.IndexOf(j);
            if (at >= 0) End(at, "group split");
            return;
        }
        j.HasGoal = false;
        j.KeepUp = false;
        j.Vel = double3.Zero;
        j.Speed = 0;
        j.Spin = 0;
        j.Stage = Stage.Lower;
        foreach (Vehicle a in j.Ants) StarAnt.SetRide(a, StarAntGeo.RideCruise);
        Log.Info($"carry: '{j.Crate?.Id}' being set down");
    }

    /// <summary>For the test's log.</summary>
    public static string Text(Job j) => FormattableString.Invariant($"off places {string.Join(" ", j.Ants.Select((a, i) => Flat(StarAnt.CcfOf(a) - PlaceOf(j, i), j.Pose).ToString("0.00")))}, orders {j.Ants.Count(a => StarAnt.OrderOf(a) != null)}, to go {(j.HasGoal ? FlatTo(j).Length() : 0):0.0}, heading off {Math.Atan2(double3.Dot(FlatTo(j), j.Z), double3.Dot(FlatTo(j), j.Y)):0.00}");

    private static void PlanFor(Job j)
    {
        var not = new HashSet<Vehicle>(j.Ants);
        if (j.Crate != null) not.Add(j.Crate);
        double radius = j.Crate != null ? StarAntNav.TeamRadius : Math.Max(StarAntNav.UnitRadius, Math.Abs(j.SY.Max()) + 1.2);
        j.Path = StarAntNav.Plan(j.Pose, j.Final, radius, not);
        j.PathAt = 0;
        j.Goal = j.Path[0];
    }

    /// <summary>Take it there and wait: it is the player who sets it down (user 11-05: "a mano"). From a platform, first straight out by the ramp on the side away from the ship.</summary>
    public static void Send(Job j, double3 target)
    {
        if (j.Stage > Stage.Carry) return;
        j.HasPlace = false;
        j.Aligning = false;
        SendTo(j, target);
    }

    /// <summary>To the blueprint: there, turned so its long side lies along 'y', set down by themselves (user 11-06). Before the crate is up it waits for the lift.</summary>
    public static void SendPlace(Job j, double3 target, double3 y)
    {
        if (j.Stage > Stage.Carry || j.Crate == null) return;
        j.HasPlace = true;
        j.Aligning = false;
        j.PlaceAt = target;
        j.PlaceY = y;
        Log.Info($"carry: '{j.Crate.Id}' to its blueprint");
        if (j.Stage == Stage.Carry) SendTo(j, target);
    }

    private static void SendTo(Job j, double3 target)
    {
        j.KeepUp = true;
        j.Straight = false;
        double3 up = double3.Normalize(j.Pose);
        j.Final = up * double3.Dot(j.Pose, up) + (target - up * double3.Dot(target, up));
        j.HasWay = false;
        j.Goal = j.Final;
        if (CargoLift.OutwardZ(j.Pose) is double3 outward)
        {
            double3 way = CargoLift.RampOut(j.Pose, outward, TurnClearM);
            way = up * double3.Dot(j.Pose, up) + (way - up * double3.Dot(way, up));
            j.Goal = way;
            j.HasWay = true;
        }
        else PlanFor(j);
        j.HasGoal = true;
    }

    private static double _warpLogAt;
    private static double Now => Environment.TickCount64 / 1000.0;
    private const double Standoff = CrateHalfZ + ClearZ + 2 * SlotZ;

    private static double SlotYOf(Job j, int i) => j.SY[i];
    private static double SlotZOf(Job j, int i) => j.SZ[i];

    /// <summary>A group: these units locked as one vehicle where they stand, in two columns, nose all one way. They keep their height and need no crate.</summary>
    public static string Group(IEnumerable<Vehicle> units)
    {
        var free = units.Where(u => OfAnt(u) == null && !u.IsDisposed).ToArray();
        if (free.Length < 2) return "a group needs 2 free units or more";
        double3 mid = free.Aggregate(double3.Zero, (a, u) => a + StarAnt.CcfOf(u)) / free.Length;
        double3 up = double3.Normalize(mid);
        double3 y = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(free[0]));
        y = double3.Normalize(y - up * double3.Dot(y, up));
        double3 z = double3.Cross(up, y);
        var j = new Job { Stage = Stage.Carry, Y = y, Z = z, Yt = y, Zt = z, Up = up, Started = Now, KeepUp = true, Side = 1 };
        if (free[0].Parent is Celestial c) j.Pose = up * (c.MeanRadius + c.GetTerrainHeightFromDirCcf(up, true));
        int n = free.Length, rows = (n + 1) / 2;
        j.SY = new double[n];
        j.SZ = new double[n];
        var left = free.ToList();
        var order = new Vehicle[n];
        for (int i = 0; i < n; i++)
        {
            int row = i / 2;
            j.SY[i] = (row - (rows - 1) * 0.5) * GroupY;
            j.SZ[i] = (i % 2 == 0 ? 1 : -1) * GroupZ * (n == 1 ? 0 : 1);
            double3 place = PlaceOf(j, i);
            Vehicle nearest = left.OrderBy(u => (StarAnt.CcfOf(u) - place).Length()).First();
            left.Remove(nearest);
            order[i] = nearest;
        }
        j.Ants = order;
        Jobs.Add(j);
        Log.Info($"carry: a group of {n}");
        return "";
    }

    /// <summary>Its place under the crate, moved Line metres off the crate's long side.</summary>
    private static double3 PlaceOf(Job j, int i) => j.Pose + j.Yt * SlotYOf(j, i) + j.Zt * (SlotZOf(j, i) * j.Spread + j.Side * j.Line);

    /// <summary>Called once per frame, on the main thread, with the game time since the last: in short steps however long the frame (under warp on rails, StarAntRail, a frame
    /// is seconds of game time).</summary>
    private static double _placeAt;
    private static readonly Dictionary<Vehicle, (int tries, double at)> PutBack = new();

    /// <summary>12-24 (user: "la caja de optimus está volando"): a crate that was set down and is not as it was left - 0.87 m up and 29 degrees over in the
    /// save - goes back to its place. KSA was told to park it wherever it was (ParksNow), and parked it never comes down by itself. Looked at once a second, at
    /// x1, off the rails; who stands where it goes steps aside first.</summary>
    private static void KeepPlace()
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _placeAt < 1) return;
        _placeAt = wall;
        if (Universe.GetSimulationSpeed() > 1.5 || Optimus.Frozen || StarAntRail.Wanted) return;
        foreach (var (v, d) in SetDownAt)
        {
            if (v.IsDisposed || OfCrate(v) != null || v.Parent is not Celestial c || Program.ControlledVehicle == v) continue;
            double3 pos = StarAnt.CcfOf(v), up = new double3(1, 0, 0).Transform(StarAnt.Body2Ccf(v));
            double off = (pos - d.at).Length(), tilt = Math.Acos(Math.Clamp(double3.Dot(up, double3.Normalize(d.up)), -1, 1)) * 180 / Math.PI;
            if (off < 0.15 && tilt < 3) { if (PutBack.Remove(v)) Log.Info(FormattableString.Invariant($"carry: '{v.Id}' is back where it was set down ({off:0.00} m, {tilt:0.0} deg)")); continue; }
            var (tries, at) = PutBack.GetValueOrDefault(v);
            if (tries >= 4 || off > 60 || wall - at < 3) continue;
            PutBack[v] = (tries + 1, wall);
            double3 u = double3.Normalize(d.up), y = double3.Normalize(d.y - u * double3.Dot(d.y, u));
            int moved = Optimus.StepAside(d.at, u, y);
            Log.Warn(FormattableString.Invariant($"carry: '{v.Id}' is {off:0.00} m and {tilt:0.0} deg from how it was set down ({v.Situation}): put back{(moved > 0 ? $", {moved} robot(s) moved out of its way" : "")}{(tries > 0 ? $", try {tries + 1}" : "")}"));
            doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(u, y, double3.Cross(u, y));
            if (tries % 2 == 0)
            {
                // KSA's own teleport, as a robot put back on the ground
                UniverseTime now = Universe.GetElapsedTime();
                doubleQuat ccf2Cci = VehicleReferenceFrameEx.CcfStatesToCci(c, now, d.at, double3.Zero, out double3 posCci, out double3 velCci);
                InputEvents.TeleportInputBuffer.Add(new InputEvents.TeleportInputData { Vehicle = v, Orbit = Orbit.CreateFromStateCci(c, now, posCci, velCci, v.Orbit.OrbitLineColor), Body2Cce = doubleQuat.Concatenate(q.Concatenate(ccf2Cci), c.GetCci2Cce()), BodyRates = double3.Zero });
            }
            else
            {
                PhysicsStates st = v.GetPhysicsStatesMutable();
                st.UpdateFromSurface(Universe.GetElapsedTime(), c, d.at, q, st.Props.Situation);
            }
        }
    }

    public static void Update(double dt)
    {
        KeepPlace();
        foreach (Job w in Jobs)
            if (w.Crate != null) HlsPark.Unpark(w.Crate);
        // warp asked and not on rails yet (StarAntRail parks everything first, at x1): nothing moves in such a frame
        if (StarAntRail.Enabled && Jobs.Count > 0 && Universe.GetSimulationSpeed() > 1.5 && !StarAntRail.Engaged) return;
        for (double left = dt; left > 1e-9;)
        {
            double h = Math.Min(left, StepS);
            left -= h;
            UpdateStep(h);
        }
    }

    private const double StepS = 0.1;

    private static void UpdateStep(double dt)
    {
        for (int n = Jobs.Count - 1; n >= 0; n--)
        {
            Job j = Jobs[n];
            if (j.Crate is { IsDisposed: true } || j.Ants.Any(a => a.IsDisposed)) { End(n, "a unit or the crate is gone"); continue; }
            switch (j.Stage)
            {
                case Stage.Approach when j.Queue:
                    QueueStep(j, n, dt);
                    break;
                case Stage.Approach:
                    double farthest = j.Ants.Select((a, i) => Flat(StarAnt.CcfOf(a) - PlaceOf(j, i), j.Pose)).Max();
                    if (farthest < LinedUpM)
                    {
                        // near enough to be lined up: they are in the way of each other's last metres. Sideways from here, as one
                        foreach (Vehicle a in j.Ants) { StarAnt.ClearOrder(a); StarAnt.SetRide(a, j.Boarding ? StarAntGeo.RideHigh : StarAntGeo.RideCruise); }
                        j.Stage = Stage.Enter;
                    }
                    else if (j.Ants.All(a => StarAnt.OrderOf(a) == null))
                    {
                        if (Now - j.Started > GiveUpS) { End(n, "could not get there"); break; }
                        for (int i = 0; i < j.Ants.Length; i++) StarAnt.Order(j.Ants[i], PlaceOf(j, i));
                    }
                    break;
                case Stage.Enter:
                    if (j.Boarding || j.Ants.All(a => Math.Abs(StarAnt.RideOf(a) - StarAntGeo.RideCruise) <= 0.005)) j.Line = Math.Max(0, j.Line - EnterSpeed * dt);
                    j.Spread = 1 + (LineSpread - 1) * (j.Line0 > 0 ? j.Line / j.Line0 : 0);
                    if (j.Line <= 0 && AllInPlace(j))
                    {
                        if (j.Boarding)
                        {
                            j.Stage = Stage.Rider;
                            foreach (Vehicle a in j.Ants) StarAnt.SetRide(a, StarAntGeo.RideCruise);
                            Log.Info("carry: units on the platform, locked to it");
                        }
                        else
                        {
                            BeginLift(j);
                            Log.Info($"carry: under '{j.Crate!.Id}', lifting");
                        }
                    }
                    else if (Now - j.Started > 2 * GiveUpS) End(n, "could not get into its place");
                    break;
                case Stage.Rider:
                    if (j.Ship is { IsDisposed: false } && CargoLift.PlatformPose(j.Ship, out double3 centre, out double3 py, out double3 pz, out double3 pup))
                    {
                        j.Vel = dt > 1e-4 ? (centre - j.Pose) / dt : double3.Zero;
                        j.Pose = centre;
                        j.Y = j.Yt = py;
                        j.Z = j.Zt = pz;
                        j.Up = pup;
                    }
                    break;
                case Stage.Lift:
                    if (j.Ants.All(a => StarAnt.RideOf(a) >= StarAntGeo.RideHigh - 0.005))
                    {
                        j.Stage = Stage.Carry;
                        Log.Info($"carry: '{j.Crate?.Id}' is up");
                        if (j.HasPlace) SendTo(j, j.PlaceAt);
                    }
                    break;
                case Stage.Carry:
                    Hands(j, dt);
                    if (n >= Jobs.Count || Jobs[n] != j) break;
                    if (j.Aligning && !j.HasGoal)
                    {
                        // on the spot, round the crate's middle, to the blueprint's heading (either end first: the crate is the same both ways)
                        double3 upA = double3.Normalize(j.Pose), want = j.PlaceY - upA * double3.Dot(j.PlaceY, upA);
                        double ang = Math.Atan2(double3.Dot(want, j.Z), double3.Dot(want, j.Y));
                        if (Math.Abs(ang) > Math.PI / 2) ang -= Math.Sign(ang) * Math.PI;
                        j.Vel = double3.Zero;
                        if (Math.Abs(ang) < AlignDoneRad)
                        {
                            j.Spin = 0;
                            j.Aligning = false;
                            j.HasPlace = false;
                            Log.Info(FormattableString.Invariant($"carry: '{j.Crate?.Id}' on its blueprint, {Flat(j.Pose - j.PlaceAt, j.Pose) * 100:0.0} cm off, setting down"));
                            SetDown(j);
                        }
                        else
                        {
                            j.Spin = Math.Clamp(ang * 1.0, -AlignSpin, AlignSpin);
                            if (Math.Abs(j.Spin) < 0.02) j.Spin = 0.02 * Math.Sign(ang);
                            double step = j.Spin * dt;
                            if (Math.Abs(step) > Math.Abs(ang)) { step = ang; j.Spin = dt > 0 ? ang / dt : 0; }
                            Turn(j, step);
                        }
                        break;
                    }
                    if (j.HasGoal)
                    {
                        double3 to = FlatTo(j);
                        double d = to.Length();
                        j.Speed = Math.Min(Math.Min(j.Speed + CarryAccel * dt, CarrySpeed), Math.Sqrt(2 * CarryAccel * Math.Max(d, 0)) + 0.02);
                        if (j.HasWay && d < 0.3)
                        {
                            j.HasWay = false;
                            j.Goal = j.Final;
                            if (!j.Straight) PlanFor(j);
                        }
                        else if (j.Path != null && !j.HasWay && !j.Straight && j.PathAt < j.Path.Length - 1 && d < NextPointM)
                        {
                            j.PathAt++;
                            j.Goal = j.Path[j.PathAt];
                        }
                        else if (d < 0.05)
                        {
                            j.Vel = double3.Zero;
                            j.Speed = 0;
                            j.HasGoal = false;
                            j.Spin = 0;
                            j.Straight = false;
                            if (j.HasPlace) j.Aligning = true;
                            else if (j.KeepUp) Log.Info($"carry: '{j.Crate?.Id ?? "group"}' there, waiting");
                            else SetDown(j);
                        }
                        // off a platform: straight, as they are. Anywhere else as a vehicle: it turns to face the way and drives, not sideways (user 11-05). Backing for a short way behind
                        else if (MaxOff(j) > WaitForM)
                        {
                            j.Vel = double3.Zero;
                            j.Spin = 0;
                            j.Speed = 0;
                            if (Now >= j.LogAt)
                            {
                                j.LogAt = Now + 2;
                                foreach (Vehicle a in j.Ants) Log.Warn(FormattableString.Invariant($"carry: the team waits, '{a.Id}': rails {a.Situation.IsOnRails()}, situation {a.Situation}, {StarAnt.Diag(a)}"));
                            }
                        }
                        else if (j.HasWay || j.Straight)
                        {
                            j.Vel = to / d * j.Speed;
                            j.Pose += j.Vel * dt;
                        }
                        else
                        {
                            double a = Math.Atan2(double3.Dot(to, j.Z), double3.Dot(to, j.Y)), dir = 1;
                            j.Backing = j.Backing ? Math.Abs(a) > 1.2 && d < 7 : Math.Abs(a) > 1.9 && d < 6;
                            if (j.Backing)
                            {
                                dir = -1;
                                a -= Math.Sign(a) * Math.PI;
                            }
                            j.Spin = Math.Clamp(a * 1.2, -TeamTurn, TeamTurn);
                            Turn(j, j.Spin * dt);
                            double c = Math.Abs(a) > TurnStopRad ? 0 : Math.Cos(a);
                            j.Speed = Math.Min(j.Speed, CarrySpeed * c * c + 0.02);
                            j.Vel = j.Yt * (dir * j.Speed * c * c);
                            j.Pose += j.Vel * dt;
                        }
                    }
                    break;
                case Stage.Lower:
                    if (j.Ants.All(a => StarAnt.RideOf(a) <= StarAntGeo.RideCruise + 0.005))
                    {
                        j.Holding = false;
                        j.Started = Now;
                        if (j.Crate != null) SetDownAt[j.Crate] = (StarAnt.CcfOf(j.Crate), j.Up, j.Yt);
                        j.Line = 0;
                        j.Stage = Stage.Exit;
                        Log.Info($"carry: '{j.Crate?.Id}' down");
                    }
                    break;
                case Stage.Exit:
                    bool together = j.Ants.Select((a, i) => Flat(StarAnt.CcfOf(a) - PlaceOf(j, i), j.Pose)).Max() < TogetherM;
                    j.LineSpeed = together ? LineSpeedAt(j.LineSpeed, Standoff - j.Line, dt) : 0;
                    j.Line = Math.Min(Standoff, j.Line + j.LineSpeed * dt);
                    j.Vel = j.Zt * (j.Side * j.LineSpeed);
                    if (j.Line < Standoff && Now - j.Started > ExitGiveUpS)
                    {
                        Log.Warn($"carry: a unit is stuck under '{j.Crate?.Id}'");
                        j.Line = Standoff;
                        together = true;
                    }
                    if (j.Line >= Standoff && together)
                    {
                        j.Vel = double3.Zero;
                        foreach (Vehicle a in j.Ants) StarAnt.SetRide(a, StarAntGeo.RideCruise);
                        End(n, "done");
                    }
                    break;
            }
            if (n >= Jobs.Count || Jobs[n] != j) continue;
            if (j.Stage == Stage.Approach && j.Queue) continue;
            bool locked = j.Stage is Stage.Lift or Stage.Carry or Stage.Lower or Stage.Rider;
            if (locked && j.Stage != Stage.Rider) FollowGround(j, dt);
            for (int i = 0; i < j.Ants.Length; i++)
            {
                if (locked)
                {
                    double3 rel = j.Yt * SlotYOf(j, i) + j.Zt * SlotZOf(j, i);
                    double3 vel = j.Vel + double3.Cross(j.Up * j.Spin, rel);
                    StarAnt.Lock(j.Ants[i], PlaceOf(j, i) + j.Up * (StarAnt.RideOf(j.Ants[i]) - StarAnt.SagM + j.Ants[i].CenterOfMassAsmb.X), vel, j.Yt, j.Up, j.Spin);
                }
                else if (j.Stage != Stage.Approach)
                {
                    StarAnt.Unlock(j.Ants[i]);
                    StarAnt.Follow(j.Ants[i], PlaceOf(j, i), j.Vel, j.Y);
                }
            }
        }
    }

    /// <summary>The speed of a place moving along a line: up by what the grip allows, and down in time to stop at its end.</summary>
    private static double LineSpeedAt(double now, double left, double dt) =>
        Math.Min(Math.Min(now + EnterAccel * dt, EnterSpeed), Math.Sqrt(2 * EnterAccel * Math.Max(left, 0)) + 0.05);

    /// <summary>The far row first: nobody has to go past one already in its place. With its neighbours in the row, in order.</summary>
    private static void SortFarFirst(Job j)
    {
        int[] order = Enumerable.Range(0, j.Ants.Length).OrderBy(i => j.SZ[i] * j.Side).ThenBy(i => j.SY[i]).ToArray();
        // each unit keeps its own place: the places go in the order of the queue
        j.SY = order.Select(i => j.SY[i]).ToArray();
        j.SZ = order.Select(i => j.SZ[i]).ToArray();
    }

    /// <summary>One at a time (user 11-05: "que primero suba 1"): the next one drives, by itself, to the point straight off its place; faces along the load; goes in, straight, at a good speed;
    /// and stays there, locked. The others wait for their turn where they are.</summary>
    private static void QueueStep(Job j, int n, double dt)
    {
        if (j.Next >= j.Ants.Length)
        {
            j.Line = 0;
            j.Spread = 1;
            if (j.Boarding)
            {
                j.Stage = Stage.Rider;
                Log.Info("carry: all on the platform, locked to it");
            }
            else
            {
                BeginLift(j);
                Log.Info($"carry: all under '{j.Crate!.Id}', lifting");
            }
            return;
        }
        Vehicle a = j.Ants[j.Next];
        double3 slot = j.Pose + j.Yt * j.SY[j.Next] + j.Zt * j.SZ[j.Next], gate = slot + j.Zt * (j.Side * j.Line0);
        if (Now >= j.CheckAt)
        {
            j.CheckAt = Now + 1;
            // whoever waits for its turn in the way of this one's last run steps aside: it is told to, it does not have to be bumped into
            for (int i = j.Next + 1; i < j.Ants.Length; i++)
            {
                double3 at = StarAnt.CcfOf(j.Ants[i]);
                double along = double3.Dot(at - slot, j.Zt) * j.Side, across = double3.Dot(at - slot, j.Yt);
                bool inTheWay = along > -WayM && along < j.Line0 + WayM && Math.Abs(across) < WayM;
                if (inTheWay && StarAnt.OrderOf(j.Ants[i]) == null)
                    StarAnt.Order(j.Ants[i], at + j.Zt * (j.Side * (j.Line0 + AsideM - along)) + j.Yt * (across >= 0 ? AsideM : -AsideM));
            }
            if (Now >= j.LogAt)
            {
                j.LogAt = Now + 5;
                Log.Info(FormattableString.Invariant($"carry queue: '{a.Id}' {j.Next + 1} of {j.Ants.Length}, phase {j.Phase}, to its gate {Flat(StarAnt.CcfOf(a) - gate, j.Pose):0.0} m, to its place {Flat(StarAnt.CcfOf(a) - slot, j.Pose):0.0} m, line {j.UnitLine:0.0}, facing off {StarAnt.YawOff(a, j.Yt):0.00} rad, {StarAnt.WheelText(a)}"));
            }
        }
        switch (j.Phase)
        {
            case 0:     // to the point off its place
                if (Now - j.TurnAt > TurnGiveUpS) { End(n, $"'{a.Id}' could not get there"); return; }
                if (Flat(StarAnt.CcfOf(a) - gate, j.Pose) < GateM)
                {
                    StarAnt.ClearOrder(a);
                    StarAnt.SetRide(a, j.Boarding ? StarAntGeo.RideHigh : StarAntGeo.RideCruise);
                    j.Phase = 1;
                    j.UnitLine = j.Line0;
                }
                else if (StarAnt.OrderOf(a) == null) StarAnt.Order(a, gate);
                break;
            default:    // straight in: it first faces along the load, there
                j.UnitMoving = StarAnt.YawOff(a, j.Yt) < FacingRad;
                j.LineSpeed = j.UnitMoving ? LineSpeedAt(j.LineSpeed, j.UnitLine, dt) : 0;
                if (j.UnitMoving) j.UnitLine = Math.Max(0, j.UnitLine - j.LineSpeed * dt);
                StarAnt.Follow(a, slot + j.Zt * (j.Side * j.UnitLine), j.Zt * (j.Side * -j.LineSpeed), j.Yt);
                if (j.UnitLine <= 0 && Flat(StarAnt.CcfOf(a) - slot, j.Pose) < InPlaceM)
                {
                    StarAnt.Unfollow(a);
                    if (j.Boarding) StarAnt.SetRide(a, StarAntGeo.RideCruise);
                    Log.Info($"carry: '{a.Id}' in its place ({j.Next + 1} of {j.Ants.Length})");
                    j.Next++;
                    j.LineSpeed = 0;
                    j.Phase = 0;
                    j.TurnAt = Now;
                }
                else if (Now - j.TurnAt > TurnGiveUpS) { End(n, $"'{a.Id}' could not get in"); return; }
                break;
        }
        // those already in their place stay there, whatever comes past
        for (int i = 0; i < j.Next; i++)
        {
            double3 place = j.Pose + j.Yt * j.SY[i] + j.Zt * j.SZ[i];
            if (j.Boarding) StarAnt.Lock(j.Ants[i], place + j.Up * (StarAnt.RideOf(j.Ants[i]) - StarAnt.SagM + j.Ants[i].CenterOfMassAsmb.X), double3.Zero, j.Yt, j.Up, 0);
            else StarAnt.Follow(j.Ants[i], place, double3.Zero, j.Yt);
        }
    }

    private static bool AllInPlace(Job j) => j.Ants.Select((a, i) => Flat(StarAnt.CcfOf(a) - PlaceOf(j, i), j.Pose)).Max() < InPlaceM;

    private static double Flat(double3 d, double3 at)
    {
        double3 up = double3.Normalize(at);
        return (d - up * double3.Dot(d, up)).Length();
    }

    /// <summary>The one driven with the keys, if it is one of this team: W/S along the crate, A/D steer, Q/E round on the spot, G sets it down. Any key takes it from an order.</summary>
    private static void Hands(Job j, double dt)
    {
        Vehicle? mine = Program.ControlledVehicle;
        double ahead = 0, side = 0, turn = 0;
        if (mine != null && !StarAntRts.On && j.Ants.Contains(mine))
        {
            ThrusterMapFlags f = default;
            try { f = mine.GetThrusterFlags(); } catch { }
            ahead = (f.HasFlag(ThrusterMapFlags.PitchDown) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.PitchUp) ? 1 : 0);
            side = (f.HasFlag(ThrusterMapFlags.YawLeft) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.YawRight) ? 1 : 0);
            turn = (f.HasFlag(ThrusterMapFlags.RollLeft) ? 1 : 0) - (f.HasFlag(ThrusterMapFlags.RollRight) ? 1 : 0);
            if (!ImGuiKeyboardBusy && Brutal.ImGuiApi.ImGui.IsKeyPressed(Brutal.ImGuiApi.ImGuiKey.G)) { SetDown(j); return; }
        }
        if (ahead != 0 || side != 0 || turn != 0) j.HasGoal = false;
        if (j.HasGoal) { j.Spin = 0; return; }
        // along its own line, signed
        double v = double3.Dot(j.Vel, j.Y);
        v += Math.Clamp(ahead * CarrySpeed - v, -CarryAccel * dt, CarryAccel * dt);
        j.Spin = turn * HandTurn + side * HandTurn * Math.Clamp(Math.Abs(v) / CarrySpeed, 0, 1) * Math.Sign(v == 0 ? 1 : v);
        Turn(j, j.Spin * dt);
        j.Vel = j.Y * v;
        j.Pose += j.Vel * dt;
    }

    private static void Turn(Job j, double a)
    {
        double3 up = double3.Normalize(j.Pose);
        j.Y = double3.Normalize(j.Y * Math.Cos(a) + double3.Cross(up, j.Y) * Math.Sin(a));
        j.Z = double3.Normalize(j.Z * Math.Cos(a) + double3.Cross(up, j.Z) * Math.Sin(a));
    }

    private static bool ImGuiKeyboardBusy => Brutal.ImGuiApi.ImGui.GetIO().WantCaptureKeyboard;

    /// <summary>The team on the ground as one vehicle: at the mean height of the ground under its four corners, tilted along it (user 11-05: at the highest point and level, they flew).
    /// Height and tilt at a limited rate: it does not jump at a kerb.</summary>
    private static void FollowGround(Job j, double dt)
    {
        if (j.Ants[0].Parent is not Celestial c) return;
        double3 dir = double3.Normalize(j.Pose);
        double3 y = double3.Normalize(j.Y - dir * double3.Dot(j.Y, dir)), z = double3.Normalize(j.Z - dir * double3.Dot(j.Z, dir));
        double Ground(double a, double b)
        {
            double3 at = j.Pose + y * a + z * b;
            double g = c.GetTerrainHeightFromDirCcf(double3.Normalize(at), true);
            return CargoLift.FloorAt(at, out double floor) ? Math.Max(g, floor) : g;
        }
        double pp = Ground(CornerY, CornerZ), pm = Ground(CornerY, -CornerZ), mp = Ground(-CornerY, CornerZ), mm = Ground(-CornerY, -CornerZ);
        double r = j.Pose.Length(), want = c.MeanRadius + (pp + pm + mp + mm) / 4;
        j.Pose = dir * (r + Math.Clamp(want - r, -RadialMs * dt, RadialMs * dt));
        double slopeY = (pp + pm - mp - mm) / (4 * CornerY), slopeZ = (pp + mp - pm - mm) / (4 * CornerZ);
        double3 normal = double3.Normalize(dir - y * slopeY - z * slopeZ);
        j.Up = double3.Normalize(j.Up + (normal - j.Up) * Math.Min(TiltRate * dt, 1));
        j.Yt = double3.Normalize(j.Y - j.Up * double3.Dot(j.Y, j.Up));
        j.Zt = double3.Normalize(j.Z - j.Up * double3.Dot(j.Z, j.Up));
    }

    private static void End(int n, string why)
    {
        Job j = Jobs[n];
        Jobs.RemoveAt(n);
        foreach (Vehicle a in j.Ants) if (!a.IsDisposed) { StarAnt.Unlock(a); StarAnt.Unfollow(a); }
        Log.Info($"carry: '{(j.Crate == null ? "group" : j.Crate.IsDisposed ? "?" : j.Crate.Id)}': {why}");
    }

    private const double SquareStep = 0.06;
    /// <summary>y turned about up towards that line, by this much at the most (rad).</summary>
    internal static double3 Toward(double3 y, double3 to, double3 up, double most)
    {
        double a = Math.Clamp(Math.Atan2(double3.Dot(double3.Cross(y, to), up), double3.Dot(y, to)), -most, most);
        return y * Math.Cos(a) + double3.Cross(up, y) * Math.Sin(a);
    }

    /// <summary>In the physics step: a crate locked to its team, or standing on a platform (which has no collider), put by its speeds. Otherwise KSA moves it.</summary>
    public static void CratePhysics(Vehicle v, double dt)
    {
        if (!(dt > 0) || !CargoLift.IsCrate(v) || v.Parent is not Celestial c) return;
        try
        {
            Job? j = OfCrate(v);
            double3 pos = StarAnt.CcfOf(v), com = new(v.CenterOfMassAsmb.X, 0, 0);
            // StarAntRail: on rails with its team, where the team will be at the end of this step; otherwise it stays where it is
            if (StarAntRail.Wanted && v.Situation.IsOnRails())
            {
                if (StarAntRail.Engaged && j is { Holding: true })
                {
                    double feet = Math.Max(0, StarAnt.RideOf(j.Ants[0]) - StarAnt.SagM + BodyH - CrateFloor + Clear);
                    double3 up = double3.Normalize(j.Up), y = double3.Normalize(j.Yt - up * double3.Dot(j.Yt, up));
                    PhysicsStates st = v.GetPhysicsStatesMutable();
                    st.UpdateFromSurface(Universe.GetElapsedTime(), c, j.Pose + up * (feet + com.X) + j.Vel * dt, KittenJeb.Modules.DockJets.FromAxes(up, y, double3.Cross(up, y)), st.Props.Situation);
                }
                else if (StarAntRail.Engaged && SetDownAt.TryGetValue(v, out var held))
                {
                    // set down: exactly where it was left
                    double3 up = double3.Normalize(held.up), y = double3.Normalize(held.y - up * double3.Dot(held.y, up));
                    PhysicsStates st = v.GetPhysicsStatesMutable();
                    st.UpdateFromSurface(Universe.GetElapsedTime(), c, held.at, KittenJeb.Modules.DockJets.FromAxes(up, y, double3.Cross(up, y)), st.Props.Situation);
                }
                return;
            }
            if (j is { Holding: true })
            {
                if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
                // on the ground till their decks reach its floor (its legs 0.40 m), then on them
                double feet = Math.Max(0, StarAnt.RideOf(j.Ants[0]) - StarAnt.SagM + BodyH - CrateFloor + Clear);
                StarAnt.DriveTo(v, dt, c, j.Pose + j.Up * (feet + com.X), j.Vel, j.Up, j.Yt, j.Spin);
            }
            else if (SetDownAt.TryGetValue(v, out var rest))
            {
                // parked it costs nothing and goes nowhere; awake, it is held
                if (!v.Situation.IsOnRails()) StarAnt.DriveTo(v, dt, c, rest.at, double3.Zero, rest.up, rest.y, 0);
            }
            else if (CargoLift.FloorAt(pos, out double floor))
            {
                if (v.Situation.IsOnRails() && !StarAntRail.Wanted) v.TakeOffRails();
                double3 up = double3.Normalize(pos);
                doubleQuat q = StarAnt.Body2Ccf(v);
                double3 y = new double3(0, 1, 0).Transform(q);
                // one that lies across its platform (let go by 427 or older on Mars) turns, slowly, till it is along it
                if (j == null && CargoLift.AlongPlatform(pos, y) is double3 along) y = Toward(y, along, up, SquareStep);
                StarAnt.DriveTo(v, dt, c, up * (c.MeanRadius + floor + com.X), double3.Zero, up, y, 0);
            }
        }
        catch (Exception ex) { Log.Debug($"carry physics: {ex.Message}"); }
    }
}
