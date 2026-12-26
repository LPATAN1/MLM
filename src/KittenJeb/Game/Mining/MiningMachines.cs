using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.MiningWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The mining machines (docs/MINING.md 3-4): prospector rovers and drum excavators, our own (drawn by the mod, driven on the real ground's height: no KSA
/// physics, so no bouncing, no tipping, no warp cost). Each one decides for itself from the areas and the plant, as the Optimus do:
/// - a prospector sweeps its area in lanes 4 m apart at walking pace (neutron spectrometer, radar, LIBS/XRF: a cell is mapped as it passes), then
///   drills cores at the most interesting cells (exact values);
/// - an excavator takes a lane of its mine zone (the least dug), digs along it with both drums down until they hold 90 kg, drives to the plant's
///   hopper, raises its front drum over it and turns it backwards to empty it, and goes back to where it stopped;
/// - both go to the plant's charging pad when their battery runs low (one at a time).
/// They keep clear of each other (the lower number has the way) and stop for the Optimus. They run through any warp, in steps of 0.25 s, up to 60 s
/// of game time a frame (above that they fall behind the clock: docs/MINING.md 7).
/// </summary>
internal static partial class MiningMachines
{
    public sealed class Machine
    {
        public int Id;
        public string Kind = "";            // "prospector" / "excavator"
        public string Body = "";
        public double3 Pos, Fwd;            // CCF: the ground under its middle, its heading
        public doubleQuat Rot = doubleQuat.Identity;   // its body's frame on the ground (tilted with it)
        public double Speed, BatteryJ, CapJ;
        public string Task = "IDLE", State = "idle";
        public int AreaId, PlantId;
        public bool Hold, Charging;
        public bool Topup;                  // on the pad only to top up (waiting for work): gives it up to a machine that needs it (user 11-13)
        // driving
        public List<double3> Path = new();
        public int PathAt;
        public double3? Goal;
        public double GoalSpeed = 0.6;
        public bool Arrived;
        public double WaitFor, StuckFor;
        /// <summary>Who it waits for (0 none, -1 an Optimus) and how long it backs off to break a face-to-face deadlock (11-14).</summary>
        public int BlockedBy;
        public double BackT;
        /// <summary>Blocked by the same machine for this long (s, not reset by a new plan); next plan allowed at (game s); giving way to a
        /// machine (its id) for YieldT s more, the blocker then ignored while it steps aside.</summary>
        public double StuckT, ReplanAt, LastYieldAt = double.NegativeInfinity;
        public double BotIgnoreT;            // 11-19: an Optimus that would not move is driven past for a while
        public double ThinkAcc;              // 11-20 warp fps: sim s since a resting machine last thought (it thinks every 2 s then)
        public double StillT;                // 11-19 watchdog: s standing still on the way somewhere (a "to..." state with a goal)
        public int YieldFor;
        public double YieldT;
        /// <summary>Asked by another to leave the place it stands on (12-25): for AsideT s more it goes to AsideTo.</summary>
        public double AsideT;
        public double3 AsideTo;
        public string AsideFor = "";
        // the excavator's load (kg of each species)
        public double LoadKg, LFeO, LTiO2, LAl, LFe, LH2O, LRocks;
        public int Lane = -1, AreaId2;      // the lane it digs, in this zone
        public double LaneAt;               // m along the lane where it stopped (to go back to)
        // the prospector
        public int ScanLane = -1;
        public double ScanFrom, DrillT;
        public double3? DrillAt;
        public double3 LastScanAt;
        // animation
        public double WheelAng, DrumF, DrumR, ArmF, ArmR, DrillOut, Pan, T;
        // the bucket-wheel excavator and the haul truck (11-15): superstructure slew, boom pitch, discharge boom slew (relative), the truck's bed tip,
        // the excavator's working spot in its zone (zone frame) and sweep direction, the truck it loads / the loader a truck waits at
        public double BwSlew, BwPitch = -0.18, BwDis = Math.PI * 0.9, BedTip;
        public double BwX = double.NaN, BwY, BwDir = 1, BwFloor = 3;
        public int LoadingId;
        /// <summary>A truck bound for the refinery T2's run-of-mine stockpile (its bunker full) rather than its dump.</summary>
        public bool Rom;
        /// <summary>The mini hauler's bed raised on its scissor lift (m); in line with a drill's chute, on the last straight metres; its load came from a drill.</summary>
        public double BedLift;
        public bool Lined, Drilled;
        public string Name => Kind switch { "prospector" => $"Prospector {Id}", "bwe" => $"Bucket-wheel excavator {Id}", "truck" => $"Haul truck {Id}", "hauler" => $"Mini hauler {Id}", _ => $"Excavator {Id}" };
    }

    public static readonly List<Machine> All = new();
    public static int NextId = 1;

    public const double ProspectorCapJ = 6 * 3.6e6, ExcavatorCapJ = 8 * 3.6e6, BigCapJ = 400 * 3.6e6;
    public static double CapOf(string kind) => kind switch { "prospector" => ProspectorCapJ, "bwe" or "truck" => BigCapJ, "hauler" => HaulerCapJ, _ => ExcavatorCapJ };
    public const double DrumW = 0.9, PassM = 0.03;
    public static double DrumCapKg => 90 * Research.M(Stat.DrumLoad);          // RASSOR 2.0: ~90 kg a trip; drums 0.9 m wide; 3 cm a pass
    public const double WheelR = 0.25;

    public static Celestial? BodyOf(Machine m) => Universe.CurrentSystem != null && Universe.CurrentSystem.All.TryGet(m.Body, out Astronomical? a) ? a as Celestial : null;

    // ------------------------------------------------------------------ delivered (the cargo ship's: beside the Optimus crate, docs/MINING.md 7)
    public static string Deliver(string kind, (Celestial body, double3 at)? beside = null)
    {
        Vehicle? crate = BaseWorld.Vehicles().FirstOrDefault(v => !v.IsDisposed && OptimusCrate.Is(v) && v.Parent is Celestial);
        // (12-25) a ship that brought only supplies: beside its own container; also when the robots' crate is far from it
        if (beside is var (bb, bat) && (crate == null || crate.Parent != bb || (Optimus.CcfOf(crate) - bat).Length() > 200)) crate = null; else beside = null;
        if (crate == null && beside == null) return "no Optimus crate on the ground: the machines are unloaded beside it";
        Celestial body = crate != null ? (Celestial)crate.Parent! : beside!.Value.body;
        double3 c = crate != null ? Optimus.CcfOf(crate) : beside!.Value.at;
        double3 up = double3.Normalize(c);
        double3 e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        double3 n = double3.Cross(up, e);
        int k = All.Count;
        if (kind == "hauler") return Drills.DeployHauler();
        double3 at = kind is "bwe" or "truck" ? c + e * (22 + (k % 4) * 9) + n * (6 + (k / 4) * 10) : c + e * (7 + (k % 4) * 2.4) + n * (-4 - (k / 4) * 2.6);
        Machine m = New(kind, body, Ground(body, at), n);
        Log.Info($"Mining: {m.Name} unloaded beside {crate?.Id ?? "its container"}");
        return $"{m.Name} unloaded beside the Optimus crate";
    }

    private static Machine New(string kind, Celestial body, double3 at, double3 fwd)
    {
        var m = new Machine { Id = NextId++, Kind = kind, Body = body.Id, Pos = at, Fwd = fwd, CapJ = CapOf(kind) };
        m.BatteryJ = m.CapJ;
        m.ArmF = m.ArmR = 0.17;
        UpdateRot(m, body);
        All.Add(m);
        return m;
    }

    // ------------------------------------------------------------------ every frame: in steps of 0.25 s
    public static void Update(double dt)
    {
        if (All.Count == 0 || dt <= 0) return;
        // every 10 s (wall clock): each machine's state, for the log (11-11: "no está escaneando")
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _diagAt > 10)
        {
            _diagAt = wall;
            foreach (Machine dm in All)
            {
                double toGoal = dm.Goal is double3 dg ? Flat(dg - dm.Pos, dm.Pos).Length() : -1;
                double3 tgt = dm.Path.Count > 0 ? dm.Path[Math.Min(dm.PathAt, dm.Path.Count - 1)] : dm.Pos;
                double err = dm.Goal != null ? Angle(dm.Fwd, double3.Normalize(Flat(tgt - dm.Pos, dm.Pos) + dm.Fwd * 1e-9), double3.Normalize(dm.Pos)) * 180 / Math.PI : 0;
                Log.Info(FormattableString.Invariant($"MINEDIAG {dm.Name}: {dm.State} '{dm.Task}' speed {dm.Speed:0.00} m/s, goal {toGoal:0.0} m (path {dm.PathAt + 1}/{dm.Path.Count}, heading off {err:0} deg), waiting {dm.WaitFor:0.0} s{(dm.BlockedBy > 0 ? " for #" + dm.BlockedBy : dm.BlockedBy < 0 ? " for an Optimus" : "")}, replans {dm.StuckFor:0}, battery {dm.BatteryJ / dm.CapJ * 100:0} %"));
            }
        }
        int n = Math.Min(240, (int)Math.Ceiling(dt / 0.25));
        double h = Math.Min(dt, 60) / n;
        // the watchdog (11-19, user: "se quedan atascados"): a machine standing still on its way somewhere for 2 min plans its way again; for
        // 5 min it gives that errand up and thinks again from idle (its load kept) - never again 33 hours waiting
        foreach (Machine wm in All)
        {
            bool travelling = wm.State.StartsWith("to") && wm.Goal != null && !wm.Hold && !wm.Charging;
            if (!travelling || Math.Abs(wm.Speed) > 0.05) { wm.StillT = 0; continue; }
            double before = wm.StillT;
            wm.StillT += Math.Min(dt, 60);
            if (before < 120 && wm.StillT >= 120 && wm.Goal is double3 wg)
            {
                Log.Info($"Mining: {wm.Name} has stood still 2 min on its way ({wm.Task}) - planning again");
                GoTo(wm, wg, wm.GoalSpeed, force: true);
            }
            else if (wm.StillT >= 300)
            {
                Log.Info($"Mining: {wm.Name} stuck 5 min ({wm.Task}) - gives it up and starts over");
                wm.Goal = null; wm.Path.Clear(); wm.PathAt = 0; wm.State = "idle"; wm.Task = "IDLE"; wm.StillT = 0; wm.WaitFor = 0; wm.StuckT = 0; wm.BlockedBy = 0;
            }
        }
        for (int s = 0; s < n; s++)
            foreach (Machine m in All)
            {
                if (BodyOf(m) is not Celestial body) continue;
                // 11-20 (x3600: 10 machines x 240 steps = 160-340 ms a frame, 3-6 fps): a machine at rest - no goal, not moving, not working
                // in place - thinks every 2 s of sim time with the time gathered (charging and tipping are linear in it); under warp only
                m.ThinkAcc += h;
                bool resting = h >= 0.1 && m.Goal == null && Math.Abs(m.Speed) < 0.01 && !(m.State is "dig" or "drill" or "scan" or "loading");
                if (resting && m.ThinkAcc < 2.0) { try { using (Perf.T("m.drive")) Drive(m, body, h, s == n - 1); } catch (Exception ex) { Log.Debug($"Mining {m.Name}: {ex.Message}"); } continue; }
                double th = m.ThinkAcc; m.ThinkAcc = 0;
                try { using (Perf.T("m.think")) Think(m, body, th); using (Perf.T("m.drive")) Drive(m, body, h, s == n - 1); Animate(m, h); }
                catch (Exception ex) { Log.Debug($"Mining {m.Name}: {ex.Message}"); }
            }
    }

    // ------------------------------------------------------------------ driving on the ground
    private static void GoTo(Machine m, double3 goal, double speed, bool force = false)
    {
        if (!force && m.Goal is double3 g && (g - goal).Length() < 0.3) { m.GoalSpeed = speed; return; }
        // already there (it arrived a moment ago): it stays arrived, no new plan (else it never saw itself arrive)
        // (horizontal distance: a lane's ends lie on the zone's flat plane, metres over or under the real ground - 11-11 it never saw itself arrive)
        if (!force && m.Goal == null && Flat(goal - m.Pos, m.Pos).Length() < 0.45) { m.Arrived = true; return; }
        m.Goal = goal;
        m.GoalSpeed = speed;
        m.Arrived = false;
        m.Path.Clear();
        m.PathAt = 0;
        // the other machines standing or at work are obstacles (11-14: two excavators stuck nose to nose and against the prospectors' lanes);
        // planning round a blockage: every machine near it
        var boxes = new List<(double3, double3, double, double)>();
        foreach (Machine o in All)
        {
            if (o == m || o.Body != m.Body) continue;
            bool still = Math.Abs(o.Speed) < 0.08 || o.State is "dig" or "scan" or "drill";
            if (still || force && (o.Pos - m.Pos).Length() < 25) boxes.Add((o.Pos, o.Fwd, HalfL(o), HalfW(o)));
        }
        // far goals (the planner's grid is 160 m at most): round what is near, toward a point 40 m on, then straight
        double3 aim = goal;
        double far = Flat(goal - m.Pos, m.Pos).Length();
        if (far > 120 && BodyOf(m) is Celestial body) aim = Ground(body, m.Pos + double3.Normalize(Flat(goal - m.Pos, m.Pos)) * 40);
        Nav.ExtraR = 0.75;
        Nav.ExtraBoxes = boxes;
        try { if (Nav.PlanPoints(m.Pos, aim) is List<double3> pts) m.Path.AddRange(Simplify(m.Pos, pts)); }
        finally { Nav.ExtraR = 0; Nav.ExtraBoxes = null; }
        if (far > 120 || m.Path.Count == 0) m.Path.Add(goal);
    }

    private static double HalfL(Machine m) => m.Kind switch { "prospector" => 0.70, "bwe" => 3.8, "truck" => 3.9, "hauler" => 0.80, _ => 0.50 };
    private static double HalfW(Machine m) => m.Kind switch { "prospector" => 0.75, "bwe" => 3.3, "truck" => 1.6, "hauler" => 0.56, _ => 0.50 };
    private static double Rad(Machine m) => m.Kind switch { "prospector" => 0.95, "bwe" => 4.6, "truck" => 3.2, "hauler" => 0.90, _ => 0.65 };

    private static bool Big(Machine m) => m.Kind is "bwe" or "truck";

    /// <summary>How deep p is inside o's outline grown by grow (m; negative: outside).</summary>
    private static double Inside(Machine o, double3 p, double grow)
    {
        double3 up = double3.Normalize(o.Pos), r = Flat(p - o.Pos, o.Pos), f = double3.Normalize(Flat(o.Fwd, o.Pos));
        return Math.Min(HalfL(o) + grow - Math.Abs(double3.Dot(r, f)), HalfW(o) + grow - Math.Abs(double3.Dot(r, double3.Cross(f, up))));
    }

    /// <summary>Straight on, as far as its next point (far m), it would drive into o (deeper into its outline than it is now: out of it is always free).</summary>
    private static bool IntoBox(Machine m, Machine o, double far)
    {
        double grow = Math.Min(HalfW(m) + 0.1, 0.7), now = Inside(o, m.Pos, grow);
        for (double s = 0.3; s < Math.Min(1.6, far + 0.1); s += 0.3)
            if (Inside(o, m.Pos + m.Fwd * s, grow) is > 0 and var d && d > now + 0.02) return true;
        return false;
    }

    /// <summary>The far side of the big machine standing on a lane at 'along' metres (or within 'look' m ahead); 'along' itself when the lane is clear there.</summary>
    private static double PastStanding(Machine m, double3 s0, double3 dir, double along, double len, double look)
    {
        double to = along;
        for (double t = along; t <= Math.Min(len, to + look) + 1e-6; t += 0.25)
        {
            double3 p = s0 + dir * t;
            if (All.Any(o => o != m && Big(o) && o.Body == m.Body && Math.Abs(o.Speed) < 0.05 && (o.Goal == null || o.StillT > 60) && Inside(o, p, StandClear) > 0)) to = t + 0.25;
        }
        return Math.Min(to, len);
    }
    private const double StandClear = 1.25;          // a little more than the planner's own margin (Nav: 0.30 + ExtraR 0.75)

    /// <summary>Who has the way: at work in a lane (digging, scanning, drilling) > carrying a load to the hopper > the rest; then the lower number.</summary>
    private static int Prio(Machine m) => m.State is "dig" or "scan" or "drill" ? 3 : m.State == "todump" ? 2 : 1;

    private static void Stop(Machine m) { m.Goal = null; m.Path.Clear(); }

    /// <summary>A planned way thinned to its real corners (11-11: a plan through a cluttered plant came back as 1741 points 0.25 m apart - the machine
    /// turned at each): a point is kept where the way bends more than 12 deg, or every 6 m; the last one always.</summary>
    private static List<double3> Simplify(double3 from, List<double3> pts)
    {
        var o = new List<double3>();
        if (pts.Count == 0) return o;
        double3 last = from;
        for (int i = 0; i < pts.Count - 1; i++)
        {
            double3 a = pts[i] - last, b = pts[i + 1] - pts[i];
            if (a.Length() < 1.0) continue;
            double bend = a.LengthSquared() > 1e-9 && b.LengthSquared() > 1e-9 ? Math.Acos(Math.Clamp(double3.Dot(double3.Normalize(a), double3.Normalize(b)), -1, 1)) : 0;
            if (bend > 0.21 || a.Length() > 6) { o.Add(pts[i]); last = pts[i]; }
        }
        o.Add(pts[^1]);
        return o;
    }

    /// <summary>The one standing where this one has to go, with nothing in hand there: 5 m off to the side with more room, for half a minute.</summary>
    private static bool AskAside(Machine m, Machine o, double3 goal)
    {
        if (o.Hold || o.Charging || o.AsideT > 0 || o.Goal != null || o.Kind is "bwe" or "truck" || o.State is "dig" or "scan" or "drill" or "dump" or "loading") return false;
        double3 up = double3.Normalize(goal);
        double3 way = Flat(goal - m.Pos, goal);
        way = way.Length() > 0.1 ? double3.Normalize(way) : m.Fwd;
        double3 side = double3.Normalize(double3.Cross(way, up));
        double Room(double3 p) => All.Where(x => x != o && x.Body == o.Body).Select(x => (x.Pos - p).Length()).DefaultIfEmpty(99).Min();
        double3 a = goal + side * 5 + way * 1.5, b = goal - side * 5 + way * 1.5, c = goal + way * 5;
        double3 best = new[] { a, b, c }.OrderByDescending(p => Math.Min(Room(p), 6)).ThenBy(p => (p - o.Pos).Length()).First();
        o.AsideTo = BodyOf(o) is Celestial body ? Ground(body, best) : best;
        o.AsideT = 30;
        o.AsideFor = m.Name;
        Log.Info($"Mining: {m.Name} asks {o.Name} to leave the place it has to go to ({o.State})");
        return true;
    }

    private static double _diagAt;
    private static double3 Flat(double3 v, double3 at) { double3 u = double3.Normalize(at); return v - u * double3.Dot(v, u); }

    /// <summary>v turned by a (rad) about the unit axis k, anticlockwise seen from the tip of k (Rodrigues).</summary>
    public static double3 Turn(double3 v, double3 k, double a)
    {
        double c = Math.Cos(a), s = Math.Sin(a);
        return double3.Normalize(v * c + double3.Cross(k, v) * s + k * (double3.Dot(k, v) * (1 - c)));
    }

    /// <summary>The signed angle from a to b about the vertical up (+: b is anticlockwise of a).</summary>
    public static double Angle(double3 a, double3 b, double3 up) => Math.Atan2(double3.Dot(double3.Cross(a, b), up), double3.Dot(a, b));

    /// <summary>Turning on the spot toward a heading; true once facing it (within 1.5 deg).</summary>
    private static bool Face(Machine m, double3 dir, double dt)
    {
        double3 up = double3.Normalize(m.Pos);
        dir -= up * double3.Dot(dir, up);
        if (dir.LengthSquared() < 1e-9) return true;
        dir = double3.Normalize(dir);
        double err = Angle(m.Fwd, dir, up);
        if (Math.Abs(err) < 0.026) return true;
        m.Speed = 0;
        m.Fwd = Turn(m.Fwd, up, Math.Clamp(err, -0.6 * dt, 0.6 * dt));
        m.WheelAng += 0.6 * dt * 0.5 / WheelR;
        return false;
    }

    private static void Drive(Machine m, Celestial body, double dt, bool last)
    {
        double3 up = double3.Normalize(m.Pos);
        double want = 0;
        double turn = 0;
        if (m.BackT > 0)
        {
            // backing off straight, then a new way round
            m.BackT -= dt;
            want = -0.2;
            if (m.BackT <= 0 && m.Goal is double3 bg) GoTo(m, bg, m.GoalSpeed, force: true);
        }
        else if (m.Goal != null && m.Path.Count > 0 && !m.Hold)
        {
            double3 tgt = m.Path[Math.Min(m.PathAt, m.Path.Count - 1)];
            double3 d = tgt - m.Pos; d -= up * double3.Dot(d, up);
            bool final = m.PathAt >= m.Path.Count - 1;
            double dist = d.Length();
            if (!final && dist < 0.8) { m.PathAt++; }
            else if (final && dist < 0.30) { m.Arrived = true; m.Goal = null; }
            else if (dist > 1e-6)
            {
                d /= dist;
                double err = Angle(m.Fwd, d, up);
                turn = Math.Clamp(err * 2, -0.6, 0.6);                 // rad/s (skid steer)
                // straight lines and square turns (user 11-11): it turns on the spot until it faces the way, then drives straight
                want = Math.Abs(err) > 0.12 ? 0 : m.GoalSpeed;
                if (final) want = Math.Min(want, Math.Max(0.08, dist * 0.6));
            }
            // the way (11-14 rewrite): a machine in the corridor ahead is waited for when it stands still, has the way (Prio, then the lower number)
            // or is too close; one going the same way ahead is followed at its speed. Waiting: plan round it (at once round one that stands, after
            // 6 s round one that moves); face to face, both waiting: the one without the way backs off 2.5 s and plans again.
            Machine? blocker = null;
            double3 right = double3.Normalize(double3.Cross(m.Fwd, up));
            foreach (Machine o in All)
            {
                if (o == m || o.Body != m.Body || m.YieldT > 0 && o.Id == m.YieldFor) continue;
                if (m.Kind == "truck" && m.State is "toloader" or "loading" && o.Id == m.LoadingId && m.Goal is double3 lg && Flat(lg - m.Pos, m.Pos).Length() < 12) continue;
                double3 r = Flat(o.Pos - m.Pos, m.Pos);
                double dl = r.Length(), clear = Rad(m) + Rad(o) + 0.4;
                if (dl > clear + 2.0 || dl < 1e-3) continue;
                double ahead = double3.Dot(r, m.Fwd), lat = Math.Abs(double3.Dot(r, right));
                if (ahead <= 0 || lat > Rad(m) + Rad(o) + 0.2) continue;
                bool oStill = Math.Abs(o.Speed) < 0.05;
                // a big machine standing: its real outline, as the way was planned (12-25, base5: the way went past its side, this circle of 5.6 m
                // stopped the excavator short of it: 10 000 plans in 45 min, and no mining)
                if (oStill && Big(o) && !Big(m)) { if (want > 0 && IntoBox(m, o, dist)) { blocker = o; break; } continue; }
                if (!oStill && double3.Dot(o.Fwd, m.Fwd) > 0.7 && dl > clear) { want = Math.Min(want, Math.Max(0, o.Speed)); continue; }
                bool theyFirst = Prio(o) > Prio(m) || Prio(o) == Prio(m) && o.Id < m.Id;
                if (oStill || theyFirst || dl < clear) { blocker = o; break; }
            }
            bool blocked = blocker != null;
            // an Optimus in the way (11-19: both bucket-wheel excavators waited 33 game hours for a robot parked in front of them, the trucks
            // empty, the T2 unfed): asked to step aside after 3 s when it is free; one that does not move (busy, or held) is driven past after 20 s
            if (m.BotIgnoreT > 0) m.BotIgnoreT -= dt;
            Optimus.Bot? botBlock = null;
            if (!blocked && m.BotIgnoreT <= 0)
                foreach (Optimus.Bot b in Optimus.AllBots())
                    if (b.At == Optimus.Where.Out && b.Body is KittenEva k && !k.IsDisposed)
                    {
                        double3 r = Optimus.CcfOf(k) - m.Pos;
                        double dl = r.Length();
                        if (dl < 1.9 && dl > 1e-3 && double3.Dot(r / dl, m.Fwd) > 0.3) { blocked = true; botBlock = b; break; }
                    }
            if (botBlock != null && m.StuckT > 3 && BaseJobs.Of(botBlock) == null && botBlock.Goal == null && botBlock.Body is KittenEva bk)
            {
                double3 rb = Flat(Optimus.CcfOf(bk) - m.Pos, m.Pos);
                double side = double3.Dot(rb, right) >= 0 ? 1 : -1;
                double3 aside = m.Pos + right * (side * (Rad(m) + 2.5)) + m.Fwd * 1.0;
                if (BodyOf(m) is Celestial ab) aside = Ground(ab, aside);
                Optimus.GoTo(botBlock, aside, "OUT OF THE WAY OF " + m.Name.ToUpperInvariant());
                Log.Info($"Mining: {m.Name} asks Optimus {botBlock.Name} to step aside");
            }
            if (botBlock != null && m.StuckT > 20)
            {
                m.BotIgnoreT = 15;
                Log.Info($"Mining: {m.Name}: Optimus {botBlock.Name} does not move - driving past it");
            }
            if (m.YieldT > 0) m.YieldT -= dt;
            if (blocked)
            {
                want = 0;
                m.WaitFor += dt;
                int by = blocker?.Id ?? -1;
                m.StuckT = by == m.BlockedBy ? m.StuckT + dt : dt;
                m.BlockedBy = by;
                double nowG = KsaBridge.Now;
                if (blocker != null && m.Goal is double3 g)
                {
                    bool still = Math.Abs(blocker.Speed) < 0.05 && (blocker.Goal == null || blocker.StuckT > 1);
                    bool mutual = blocker.BlockedBy == m.Id && blocker.StuckT > 1.5 && m.StuckT > 1.5;
                    bool iGive = Prio(m) < Prio(blocker) || Prio(m) == Prio(blocker) && m.Id > blocker.Id;
                    // a machine standing at its goal (two parked side by side, 11-14 test 3: a prospector stepped aside and back 10 times): it is there
                    // (12-25: only at a place where it just waits. Bound for a charging pad with a charged excavator left standing on it, four machines
                    // "arrived" 2.5 m short, asked for the pad again and arrived again, ten times a second for good: no mining, and no watchdog)
                    bool near = still && Flat(g - m.Pos, m.Pos).Length() < Rad(m) + Rad(blocker) + 1.5;
                    bool waits = m.State == "park" || m.AsideT > 0 || m.Task.StartsWith("WAITING")
                                 || m.State == "todump" && All.Any(o => o != m && o.State == "dump" && o.PlantId == m.PlantId);
                    if (near && !waits && m.StuckT > 3 && AskAside(m, blocker, g)) { m.StuckT = 0; m.WaitFor = 0; }
                    if (near && waits)
                    {
                        m.Arrived = true;
                        m.Goal = null;
                        m.StuckT = 0;
                        m.WaitFor = 0;
                    }
                    else if (mutual && iGive || still && m.StuckT > 8 && nowG - m.LastYieldAt > 30)
                    {
                        // give way: 3 m to the side away from it (and a little back), the blocker ignored meanwhile, then on along the way
                        double3 rb = Flat(blocker.Pos - m.Pos, m.Pos);
                        double side = double3.Dot(rb, right) > 0 ? -1 : 1;
                        double3 aside = m.Pos + right * (3.0 * side) - m.Fwd * 1.0;
                        if (BodyOf(m) is Celestial cb) aside = Ground(cb, aside);
                        m.Path.Insert(Math.Min(m.PathAt, m.Path.Count), aside);
                        m.YieldFor = blocker.Id;
                        m.YieldT = 10;
                        m.LastYieldAt = nowG;
                        m.StuckT = 0;
                        m.WaitFor = 0;
                        m.ReplanAt = nowG + 6;
                        Log.Info($"Mining: {m.Name} gives way to {blocker.Name} (steps aside)");
                    }
                    else if ((still && m.StuckT > 1.5 || m.StuckT > 6) && nowG >= m.ReplanAt)
                    {
                        m.ReplanAt = nowG + 3;
                        m.StuckFor += 1;
                        GoTo(m, g, m.GoalSpeed, force: true);
                        Log.Debug($"Mining: {m.Name} plans round {blocker.Name} ({m.Path.Count} points)");
                    }
                }
            }
            else { m.WaitFor = 0; m.BlockedBy = 0; m.StuckT = 0; }
        }
        double acc = 0.35;
        m.Speed += Math.Clamp(want - m.Speed, -acc * dt, acc * dt);
        if (Math.Abs(turn) > 1e-6) m.Fwd = Turn(m.Fwd, up, turn * dt);
        if (Math.Abs(m.Speed) > 1e-5)
        {
            m.Pos = Ground(body, m.Pos + m.Fwd * (m.Speed * dt));
            double3 u2 = double3.Normalize(m.Pos);
            m.Fwd = double3.Normalize(m.Fwd - u2 * double3.Dot(m.Fwd, u2));
            m.WheelAng += m.Speed * dt / WheelR;
        }
        m.WheelAng += Math.Abs(turn) * dt * 0.5 / WheelR;
        // energy: driving and working, the prospector's panels in the sun
        double w = m.Kind == "hauler" ? 35 + Math.Abs(m.Speed) * (380 + m.LoadKg * 0.6) : 60 + Math.Abs(m.Speed) * 900;
        if (m.State == "dig") w += 1200;
        if (m.State == "drill") w += 800;
        if (m.Kind == "prospector") { w += 150; if (SunUp(body, m.Pos)) w -= 420; }
        if (m.Kind is "bwe" or "truck") m.BatteryJ = m.CapJ;
        else if (!m.Charging) m.BatteryJ = Math.Clamp(m.BatteryJ - w * dt, m.State == "tocharge" || m.Hold ? 0.02 * m.CapJ : 0, m.CapJ);
        if (last) UpdateRot(m, body);
    }

    /// <summary>Its body on the ground: the plane through its four wheels' contacts.</summary>
    public static void UpdateRot(Machine m, Celestial body)
    {
        double3 up0 = double3.Normalize(m.Pos);
        double3 right0 = double3.Normalize(double3.Cross(m.Fwd, up0));
        double a = m.Kind switch { "prospector" => 0.60, "bwe" => 3.0, "truck" => 2.55, "hauler" => 0.50, _ => 0.38 }, b = m.Kind switch { "prospector" => 0.62, "bwe" => 2.6, "truck" => 1.27, "hauler" => 0.44, _ => 0.42 };
        double3 f = Ground(body, m.Pos + m.Fwd * a), bk = Ground(body, m.Pos - m.Fwd * a), r = Ground(body, m.Pos + right0 * b), l = Ground(body, m.Pos - right0 * b);
        double3 fwd = double3.Normalize(f - bk);
        double3 side = double3.Normalize(r - l);
        double3 up = double3.Normalize(double3.Cross(side, fwd));
        if (double3.Dot(up, up0) < 0.5) up = up0;
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        fwd = double3.Cross(up, right);
        m.Rot = KittenJeb.Modules.DockJets.FromAxes(right, fwd, up);
    }

    public static bool SunUp(Celestial body, double3 ccf)
    {
        try
        {
            if (!Universe.CurrentSystem!.All.TryGet("Sol", out Astronomical? sol) || sol == null) return true;
            double3 sunCcf = body.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(body.GetCcf2Cce().Inverse()) - ccf;
            return double3.Dot(double3.Normalize(sunCcf), double3.Normalize(ccf)) > 0.005;
        }
        catch { return true; }
    }

    private static void Animate(Machine m, double dt)
    {
        m.T += dt;
        double k = Math.Min(1, dt * 1.5);
        if (m.Kind == "excavator")
        {
            // arm angles (rad, + up): travelling 0.17, digging -0.44 (drums on the ground), front over the hopper 1.13
            double wf = m.State switch { "dig" => -0.44, "dump" => 1.13, _ => 0.17 };
            double wr = m.State == "dig" ? -0.44 : 0.17;
            m.ArmF += (wf - m.ArmF) * k;
            m.ArmR += (wr - m.ArmR) * k;
            if (m.State == "dig") { m.DrumF += 4.0 * dt; m.DrumR -= 4.0 * dt; }
            else if (m.State == "dump" && m.ArmF > 0.9) m.DrumF -= 3.0 * dt;
        }
        else
        {
            double want = m.State == "drill" ? Math.Clamp(m.DrillT < 40 ? m.DrillT / 40 : m.DrillT < 60 ? 1 : 1 - (m.DrillT - 60) / 30, 0, 1) : 0;
            m.DrillOut += (want - m.DrillOut) * Math.Min(1, dt * 3);
            if (m.State == "scan") m.Pan = 0.6 * Math.Sin(m.T * 0.8);
            else m.Pan += (0 - m.Pan) * k;
        }
    }

    // ------------------------------------------------------------------ deciding
    private static Site? NearestPlant(Machine m, string stage)
    {
        Site? best = null;
        double bd = double.MaxValue;
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != "plant" || s.Body != m.Body || !StageBuilt(s, stage)) continue;
            double d = (s.Origin - m.Pos).Length();
            if (d < bd) { bd = d; best = s; }
        }
        return best;
    }

    /// <summary>The charging pads: the plant's (once its receiving stage is built) and every universal charger built, with where a machine stops on it.</summary>
    private static IEnumerable<(Site s, double3 at)> Pads(Machine m)
    {
        foreach (Site s in Sites)
        {
            if (s.Body != m.Body) continue;
            if (s.Bp.Id == "plant" && StageBuilt(s, "Receiving")) yield return (s, ChargePoint(s));
            else if (s.Bp.Id == "charger" && s.Complete) yield return (s, s.ToCcf(double3.Zero));
        }
    }

    /// <summary>Low battery: to the nearest charging pad with power (one machine a pad; the rest wait in a row beside it), charged to 95 %. Its last
    /// 2 % is a reserve that only takes it to a pad (11-11: one ran flat on its way and stood there for ever).</summary>
    private static bool Charge(Machine m)
    {
        double frac = m.BatteryJ / m.CapJ;
        if (m.Kind == "hauler" && (m.Lined || m.State is "dump" or "loading" or "toexit") && frac > 0.05) return false;        // it finishes the load it is at first (12-23)
        if (m.State != "charge" && m.State != "tocharge" && frac > 0.20) return false;          // under 20 %: to charge by itself (user 11-11)
        if (m.State != "charge" && m.State != "tocharge") m.Topup = false;                     // a real need
        // on its way or waiting for the pad (12-25): full by now (the panels), or only topping up and one that needs the pad wants it
        if (m.State == "tocharge" && (frac >= (m.Topup ? 0.93 : 0.95) || m.Topup && All.Any(o => o != m && !o.Topup && o.PlantId == m.PlantId && (o.State == "tocharge" || o.Charging))))
        { m.State = "idle"; m.Topup = false; Stop(m); return false; }
        var pads = Pads(m).ToList();
        if (pads.Count == 0) { m.Task = "LOW BATTERY: no charging pad (build a charging pad, or the plant's receiving stage)"; Stop(m); m.State = "idle"; return true; }
        // the one it is on; else the nearest with power, free first (else the nearest at all)
        (Site s, double3 at) pick = pads.FirstOrDefault(x => x.s.Id == m.PlantId && m.State == "charge");
        if (pick.s == null)
        {
            bool Free((Site s, double3 at) x) => !All.Any(o => o != m && o.Charging && o.PlantId == x.s.Id);
            var powered = pads.Where(x => SupplyOf(x.s) > 0.05).ToList();
            var from = powered.Count > 0 ? powered : pads;
            pick = from.OrderBy(x => (Free(x) ? 0 : 60) + (x.at - m.Pos).Length()).First();
        }
        Site pad = pick.s;
        m.PlantId = pad.Id;
        double supply = SupplyOf(pad);
        bool taken = All.Any(o => o != m && o.Charging && o.PlantId == pad.Id);
        if (m.State != "charge")
        {
            m.State = "tocharge";
            // waiting its turn: in a row 4 m off the pad, clear of it
            double3 wait = pad.Bp.Id == "plant" ? pad.ToCcf(new double3(PlantLayout.Charge.X + (m.Id % 4) * 2.6, -(pad.Bp.PadHalf.Y + Berm(pad) + 2.5), 0))
                                               : pad.ToCcf(new double3(-1.3 + (m.Id % 3) * 2.6, -4.2, 0));
            m.Task = taken ? $"WAITING FOR {pad.Name.ToUpperInvariant()}" : $"TO {(pad.Bp.Id == "plant" ? "THE PLANT'S CHARGING PAD" : pad.Name.ToUpperInvariant())}";
            GoTo(m, taken ? wait : pick.at, 0.8);
            if (m.Arrived && !taken) { m.State = "charge"; m.Charging = true; Log.Info($"Mining: {m.Name} charging on {pad.Name} ({frac * 100:0} %, power {supply * 100:0} %)"); }
            return true;
        }
        // only topping up while waiting for work (user 11-13: "si alguien necesita la carga que se aparten"): the pad to a machine that needs it
        if (m.Topup && All.FirstOrDefault(o => o != m && !o.Topup && o.State == "tocharge" && o.PlantId == pad.Id) is Machine needy)
        {
            m.Charging = false; m.Topup = false; m.State = "idle"; m.Task = $"GAVE {pad.Name.ToUpperInvariant()} UP TO {needy.Name.ToUpperInvariant()}";
            Log.Info($"Mining: {m.Name} leaves {pad.Name} at {frac * 100:0} % for {needy.Name} ({needy.BatteryJ / needy.CapJ * 100:0} %)");
            return false;
        }
        m.Task = supply < 0.05 ? $"ON {pad.Name.ToUpperInvariant()}, NO POWER ({frac * 100:0} %): cable it to the solar arrays / a battery bank"
                               : $"CHARGING {frac * 100:0} %{(supply < 0.99 ? $" (power {supply * 100:0} %)" : "")}";
        m.BatteryJ = Math.Min(m.CapJ, m.BatteryJ + ChargeW * supply * _h);
        if (frac >= 0.95) { m.Charging = false; m.Topup = false; m.State = "idle"; m.Task = "CHARGED"; }
        return true;
    }

    private static double _h;

    // ------------------------------------------------------------------ nothing to do: out of the way (user 11-12: "cuando acaba un trabajo una maquina no se aparta ni nada ... molesta")
    /// <summary>Its work done: topped up on a charging pad if under 90 %, then to its own parking place - a row beside the Optimus crate (where machines are
    /// unloaded), clear of every work area - and it waits there for the next job. Never left standing in a mine zone or on the robots' way.</summary>
    private static void Park(Machine m, string why, bool topUp = true)
    {
        if (topUp && m.BatteryJ / m.CapJ < 0.90 && FreePad(m)) { m.State = "tocharge"; m.Topup = true; m.Task = "TOPPING UP"; return; }      // Charge() takes it from here
        double3? spot = ParkSpot(m);
        if (spot is not double3 at) { m.State = "idle"; m.Task = "IDLE: " + why; if (m.Goal == null) m.Speed = 0; return; }
        if (m.State != "park") { m.State = "park"; m.Arrived = false; Log.Info($"Mining: {m.Name} done ({why}): to its parking place"); }
        GoTo(m, at, 0.8);
        m.Task = m.Arrived ? "PARKED: " + why.ToUpperInvariant() : "TO ITS PARKING PLACE";
        if (m.Arrived) { double3 face = ParkFace(m); if (!Face(m, face, _h)) return; }
    }

    /// <summary>A charging pad with nobody on it and nobody on the way to it (a machine waiting for work does not queue for one).</summary>
    private static bool FreePad(Machine m) => Pads(m).Any(x => SupplyOf(x.s) > 0.05 && !All.Any(o => o != m && (o.Charging || o.State == "tocharge") && o.PlantId == x.s.Id));

    /// <summary>The refinery's hopper too full to keep digging (user 11-13: "cuando la refinería esté a tope que se pongan a cargar"): from 85 % of it,
    /// back to work under 40 % (so they do not start and stop on every load).</summary>
    private static bool HopperFull(Site plant)
    {
        if (PlantOf(plant) is not Plant p) return false;
        double f = p.RawKg / Plant.HopperCapKg;
        if (!p.Saturated && f >= 0.85) { p.Saturated = true; Log.Info($"Mining: {plant.Name}'s hopper {f * 100:0} % full: the excavators stop and charge"); }
        else if (p.Saturated && f <= 0.40) { p.Saturated = false; Log.Info($"Mining: {plant.Name}'s hopper down to {f * 100:0} %: the excavators go back to digging"); }
        return p.Saturated;
    }

    private static double3 ParkFace(Machine m) => _parkFwd;
    private static double3 _parkFwd;

    /// <summary>Its parking place: by its number in a row of 4 a column (2.6 m apart) beyond the delivery spots, 9 m from the crate; moved further out if it falls in a work area.</summary>
    private static double3? ParkSpot(Machine m)
    {
        Vehicle? crate = BaseWorld.Vehicles().FirstOrDefault(v => !v.IsDisposed && OptimusCrate.Is(v));
        if (crate == null) return null;
        double3 c = Optimus.CcfOf(crate);
        double3 up = double3.Normalize(c);
        double3 e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        double3 n = double3.Cross(up, e);
        _parkFwd = n;
        int k = All.IndexOf(m);
        for (double push = 0; push < 200; push += 6)
        {
            double3 at = c - e * (9 + push + (k / 4) * 3.4) + n * (-3 + (k % 4) * 2.6);
            bool inArea = Areas.Any(a => a.Body == m.Body && InArea(a, at, 2.5));
            bool inSite = BaseWorld.Sites.Any(s => (s.Origin - at).Length() < Math.Max(s.Bp.PadHalf.X, s.Bp.PadHalf.Y) + 3);
            if (!inArea && !inSite) return Ground(BodyOf(m)!, at);
        }
        return Ground(BodyOf(m)!, c - e * 9);
    }

    private static bool InArea(Area a, double3 p, double margin)
    {
        double3 l = p - a.Origin;
        double3 up = double3.Normalize(a.Origin);
        double3 right = double3.Normalize(double3.Cross(a.Fwd, up));
        return Math.Abs(double3.Dot(l, right)) < a.Hx + margin && Math.Abs(double3.Dot(l, a.Fwd)) < a.Hy + margin;
    }

    private static void Think(Machine m, Celestial body, double dt)
    {
        _h = dt;
        if (m.Hold) { m.Task = "STOPPED (player)"; m.Speed = 0; return; }
        if (m.AsideT > 0)
        {
            m.AsideT -= dt;
            m.Task = "OUT OF THE WAY OF " + m.AsideFor.ToUpperInvariant();
            GoTo(m, m.AsideTo, 0.6);
            if (m.AsideT <= 0) Stop(m);
            return;
        }
        if (m.Kind is "truck" or "hauler" && !(m.State is "toloader" or "loading" or "todump")) m.Lined = false;
        if (m.Kind == "hauler" && m.State != "dump") { m.BedTip = Math.Max(0, m.BedTip - 0.5 * dt); if (m.BedTip <= 0) m.BedLift = Math.Max(0, m.BedLift - 0.3 * dt); }
        if (Charge(m)) return;
        if (m.Kind == "prospector") Prospect(m, body, dt);
        else if (m.Kind == "bwe") BucketWheel(m, body, dt);
        else if (m.Kind is "truck" or "hauler") Haul(m, body, dt);
        else Excavate(m, body, dt);
    }

    // ------------------------------------------------------------------ the bucket-wheel excavator and the haul trucks (11-15)
    // The excavator stands before its zone and sweeps the wheel on an arc (+-35 deg) at BwReach in front, cutting a 10 cm slice from each cell it
    // passes (down to the cell's limit, MiningWorld.Caps; its make-up as at that depth), into its 6 t surge bin; after each sweep it walks 1.5 m on.
    // A column done, the next one 17 m over; the zone done, again from the first (deeper). Its discharge boom is kept pointing to the same place
    // (behind it) while the superstructure slews, so a truck waits under it: loaded at 80 kg/s. ~100 t/h at full power (the refinery's network).
    // 11-17 (user: "las grandes de T2 tendrían que dar algo más"): an 18 cm cut at 0.17 m/s across the arc: ~240 t/h at full power (was 10 cm,
    // 0.11 m/s: ~90 t/h); a 12 t surge bin, the chute fills a truck at 150 kg/s; its drives take ~350 kW from the grid while it digs
    public const double BwReach = 13.77, BwSlice = 0.18, BwWheelW = 1.4, BwSweep = 0.61, BwBinKg = 12000, BweW = 350000;
    public static double BwOmega => 0.012 * Research.M(Stat.BweRate);
    public static double BwLoadKgS => 150 * Research.M(Stat.BweRate);
    public static double TruckCapKg => 20000 * Research.M(Stat.TruckCap);
    public static double TruckSpeed => 2.2 * Research.M(Stat.TruckSpeed);
    public static readonly double3 BwDisLocal = new(0, -1.6, 1.2);          // the discharge boom's foot (superstructure frame), DIS_L 9 m long
    private const double BwDisL = 9.0, BwDisWorld = Math.PI * 0.9;          // the chute held ~160 deg round from the crawlers' heading

    /// <summary>Where the excavator's chute is (CCF on the ground): what a truck drives under.</summary>
    public static double3 ChutePoint(Machine m, Celestial body)
    {
        double3 up = double3.Normalize(m.Pos);
        double3 right = double3.Normalize(double3.Cross(m.Fwd, up));
        double a = BwDisWorld;
        // the foot (turning with the superstructure) and 9 m out along the held direction
        double3 foot = m.Pos + Turn(m.Fwd, up, m.BwSlew) * BwDisLocal.Y + double3.Normalize(double3.Cross(Turn(m.Fwd, up, m.BwSlew), up)) * BwDisLocal.X;
        double3 dir = Turn(m.Fwd, up, a);
        return Ground(body, foot + dir * (BwDisL * Math.Cos(0.17)));
    }

    // ------------------------------------------------------------------ the receivers (11-17): the T1 refinery's hopper and the T2's truck dump
    /// <summary>Where the regolith goes: the refineries with their receiving stage built - the T2's 200 t bunker first (its dump), then the T1
    /// hoppers - the nearest with room (else the nearest at all).</summary>
    public static Site? Receiver(Machine m)
    {
        Site? best = null;
        double bd = double.MaxValue;
        foreach (Site s in Sites)
        {
            if (s.Body != m.Body || !(s.Bp.Id is "plant" or "refinery_t2") || !StageBuilt(s, "Receiving")) continue;
            double d = (s.Origin - m.Pos).Length() + (s.Bp.Id == "refinery_t2" ? 0 : 300) + (RoomOf(s) < 1000 ? 5000 : 0);
            if (d < bd) { bd = d; best = s; }
        }
        return best;
    }

    public static double RoomOf(Site s) => PlantOf(s) is Plant p ? Plant.HopperCapKg - p.RawKg : T2Of(s) is RefineryT2 t ? t.BunkerRoom : 0;
    public static (double3 at, double3 face) DumpOf(Site s) => s.Bp.Id == "refinery_t2" ? (s.ToCcf(new double3(RefineryT2Layout.Dump.X - 3.5, RefineryT2Layout.Dump.Y, 0)), s.Right) : DumpPoint(s);
    /// <summary>The T2's run-of-mine stockpile: beside the truck road, off the pad's -X end (the pile up to ~14 m round at 2000 t).</summary>
    public static (double3 at, double3 face) RomOf(Site s)
    {
        // tipped at the pile's toe (it grows: the toe moves out with it)
        double k = T2Of(s) is RefineryT2 t ? Math.Clamp(Math.Cbrt(t.RomKg / 2500), 0.4, 9.5) : 0.4;
        return (s.ToCcf(new double3(RefineryT2Layout.Rom.X, RefineryT2Layout.Rom.Y - Math.Max(4.5, 1.5 * k), 0)), s.Fwd);
    }

    private static void DeliverTo(Site s, double kg, double feo, double tio2, double al, double fe, double h2o, double rocks)
    {
        if (T2Of(s) is RefineryT2 t) t.Deliver(kg, feo, tio2, al, fe, h2o, rocks); else MiningWorld.Deliver(s, kg, feo, tio2, al, fe, h2o, rocks);
    }

    /// <summary>The power the bucket-wheel excavators digging for this refinery take from its network (W).</summary>
    public static double BweLoadW(Site s) => All.Count(b => b.Kind == "bwe" && b.State == "dig" && b.PlantId == s.Id) * BweW;

    private static void BucketWheel(Machine m, Celestial body, double dt)
    {
        // the discharge boom held on its world direction while the superstructure slews
        m.BwDis = BwDisWorld - m.BwSlew;
        // a truck under the chute: load it
        Machine? truck = All.FirstOrDefault(t => t.Kind == "truck" && t.State == "loading" && t.LoadingId == m.Id);
        if (truck != null && m.LoadKg > 1)
        {
            double kg = Math.Min(Math.Min(m.LoadKg, BwLoadKgS * dt), TruckCapKg - truck.LoadKg);
            if (kg > 0) MoveLoad(m, truck, kg);
        }
        // its column (11-17, user: "no se hablan entre si"): each excavator holds its own column of a zone, apart from the others' when it can
        // (before, both went to the first column of the zone and spent the shift giving way to each other)
        Area? a = double.IsNaN(m.BwX) ? null : Areas.FirstOrDefault(z => z.Id == m.AreaId2 && z.Kind == "mine" && !z.Paused);
        if (a != null && ColumnDugOut(a, BwColOf(a, m.BwX))) { a = null; m.BwX = double.NaN; }
        if (a == null)
        {
            m.BwX = double.NaN;
            foreach (Area z in Areas.Where(z => z.Kind == "mine" && z.Body == m.Body && !z.Paused && !CellsDugOut(z)).OrderBy(z => z.Priority).ThenBy(z => (z.Origin - m.Pos).Length()))
            {
                int c = BwTakeColumn(z, m, 0);
                if (c < 0) continue;
                a = z;
                BwStartColumn(m, z, c);
                Log.Info($"Mining: {m.Name} takes column {c + 1}/{BwCols(z)} of {z.Name}");
                break;
            }
        }
        if (a == null)
        {
            bool left = Areas.Any(z => z.Kind == "mine" && z.Body == m.Body && !z.Paused && !CellsDugOut(z));
            m.Task = left ? "WAITING: every column with regolith is taken by another excavator"
                   : m.LoadKg > 1 ? $"NO ZONE LEFT - {m.LoadKg / 1000:0.0} t in the bin for the trucks" : "PARKED: no mine zone with regolith left";
            m.State = "idle"; Stop(m); return;
        }
        if (m.LoadKg >= BwBinKg - 1) { m.Task = $"BIN FULL ({m.LoadKg / 1000:0.0} t): " + (All.Any(t => t.Kind == "truck" && t.Body == m.Body) ? "WAITING FOR A TRUCK" : "NO HAUL TRUCK IN THE BASE, ASSEMBLE ONE"); m.State = "wait"; m.Speed = 0; return; }
        double colW = BwColW;
        double3 spot = Ground(body, a.ToCcf(new double3(m.BwX, m.BwY, 0)));
        if (m.State != "dig")
        {
            m.State = "tobench";
            m.Task = $"TO {a.Name.ToUpperInvariant()} (column at {m.BwX + a.Hx:0} m, {m.BwY + a.Hy:0} m in)";
            GoTo(m, spot, 0.25);
            if (!m.Arrived) return;
            if (!Face(m, a.Fwd, dt)) return;
            m.State = "dig";
            m.BwFloor = BwRingFloor(m, a);
            if (BwRingDone(m, a)) { BwAdvance(m, a); return; }
        }
        // the sweep: slew across the arc, the wheel turning; each cell under it gives its slice
        m.Task = $"EXCAVATING {a.Name}, COLUMN {BwColOf(a, m.BwX) + 1}/{BwCols(a)}, BENCH TO {m.BwFloor:0.0} m ({m.LoadKg / 1000:0.0} / {BwBinKg / 1000:0} t in the bin)";
        Site? plant = Receiver(m);
        if (plant != null) m.PlantId = plant.Id;
        double power = plant != null ? MiningWorld.SupplyOf(plant) : 1.0;
        double omega = BwOmega * power;
        double before = m.BwSlew;
        m.BwSlew = Math.Clamp(m.BwSlew + m.BwDir * omega * dt, -BwSweep, BwSweep);
        m.WheelAng += 0.5 * dt * power;
        double arc = Math.Abs(m.BwSlew - before) * BwReach;
        double3 up = double3.Normalize(m.Pos);
        double3 wdir = Turn(m.Fwd, up, m.BwSlew);            // as drawn: the superstructure turned RotZ(+slew)
        double3 wheel = m.Pos + wdir * (2.2 + BwReach);        // the boom's foot pin 2.2 m ahead, 14 m at -0.18 rad: 13.77 m out
        double3 l = a.ToLocal(wheel);
        int i = (int)Math.Floor((l.X + a.Hx) / CellM), j = (int)Math.Floor((l.Y + a.Hy) / CellM);
        if (i >= 0 && j >= 0 && i < a.Nx && j < a.Ny && arc > 0)
        {
            int idx = j * a.Nx + i;
            double capM = Math.Min(MiningWorld.Caps(a)[idx], m.BwFloor), m0 = a.Mined[idx];
            if (m0 < capM - 1e-4)
            {
                var key = (a.Id, i, j);
                if (!Truth.TryGetValue(key, out Comp c0)) Truth[key] = c0 = Geology.At(body, double3.Normalize(a.ToCcf(a.CellLocal(i, j))));
                Comp c = Geology.AtDepth(c0, m0);
                double kg = Math.Min(BwSlice * BwWheelW * arc * DensityKgM3, (capM - m0) * CellM * CellM * DensityKgM3);
                kg = Math.Min(kg, BwBinKg - m.LoadKg);
                double take = kg * (1 - c.Rocks * 0.3);                   // the wheel takes stones too; the biggest fall back
                double iceShare = Math.Clamp((m0 + BwSlice - c.IceTop) / BwSlice, 0, 1);
                m.LoadKg += take;
                m.LFeO += take * c.FeO / 100; m.LTiO2 += take * c.TiO2 / 100; m.LAl += take * c.Al2O3 / 100;
                m.LFe += take * c.FeMetal / 100; m.LH2O += take * c.H2O / 100 * iceShare; m.LRocks += take * c.Rocks * 0.7;
                a.Mined[idx] = Math.Min(capM, m0 + kg / (CellM * CellM * DensityKgM3));
            }
        }
        // the boom down with the cut (the wheel in the bench face)
        m.BwPitch = -0.18 - Math.Asin(Math.Clamp(BwRingDepth(m, a) / 14.0, 0, 0.5));
        // the end of a sweep: again at this spot until the ring under the wheel is down to the bench's floor, then 1.5 m on
        if (Math.Abs(m.BwSlew - m.BwDir * BwSweep) < 1e-6)
        {
            m.BwDir = -m.BwDir;
            if (BwRingDone(m, a)) BwAdvance(m, a);
        }
    }

    /// <summary>A bench cut at each spot (11-17, user: "minan una capa y ya"): a real bucket wheel cuts a face metres high, the boom lowered slice
    /// by slice; ours digs the ring under its wheel down BwBenchM below the ring's shallowest cell (its limit at most), then walks on.</summary>
    public const double BwBenchM = 3.0;

    private static IEnumerable<int> BwRing(Machine m, Area a)
    {
        double3 up = double3.Normalize(m.Pos);
        var seen = new HashSet<int>();
        for (int k = 0; k <= 24; k++)
        {
            double slew = -BwSweep + 2 * BwSweep * k / 24;
            double3 wheel = m.Pos + Turn(m.Fwd, up, slew) * (2.2 + BwReach);
            double3 l = a.ToLocal(wheel);
            int i = (int)Math.Floor((l.X + a.Hx) / CellM), j = (int)Math.Floor((l.Y + a.Hy) / CellM);
            if (i >= 0 && j >= 0 && i < a.Nx && j < a.Ny && seen.Add(j * a.Nx + i)) yield return j * a.Nx + i;
        }
    }

    private static double BwRingFloor(Machine m, Area a)
    {
        double[] caps = MiningWorld.Caps(a);
        double top = double.PositiveInfinity;
        foreach (int idx in BwRing(m, a)) if (a.Mined[idx] < caps[idx] - 0.01) top = Math.Min(top, a.Mined[idx]);
        return double.IsInfinity(top) ? MiningWorld.MaxDigM : top + BwBenchM;
    }

    private static bool BwRingDone(Machine m, Area a)
    {
        double[] caps = MiningWorld.Caps(a);
        foreach (int idx in BwRing(m, a)) if (a.Mined[idx] < Math.Min(caps[idx], m.BwFloor) - 0.01) return false;
        return true;
    }

    private static double BwRingDepth(Machine m, Area a)
    {
        double d = 0; int n = 0;
        foreach (int idx in BwRing(m, a)) { d += a.Mined[idx]; n++; }
        return n > 0 ? d / n : 0;
    }

    private static void BwAdvance(Machine m, Area a)
    {
        m.BwY += 1.5;
        m.State = "tobench";
        if (m.BwY + 2.2 + BwReach * Math.Cos(BwSweep) > a.Hy + 1)
        {
            // the column's end: the next free column (in order, wrapping round: the next bench down), apart from the others'
            int cur = BwColOf(a, m.BwX), c = BwTakeColumn(a, m, cur + 1);
            if (c < 0) { m.BwX = double.NaN; Log.Info($"Mining: {m.Name} finished its column of {a.Name}; no free one left there"); }
            else { BwStartColumn(m, a, c); Log.Info($"Mining: {m.Name} moves to column {c + 1}/{BwCols(a)} of {a.Name}"); }
        }
    }

    private static double BwColW => 2 * BwReach * Math.Sin(BwSweep);
    private static int BwCols(Area a) => Math.Max(1, (int)Math.Ceiling(2 * a.Hx / BwColW - 1e-6));
    private static int BwColOf(Area a, double x) => Math.Clamp((int)Math.Round((x + a.Hx - BwColW / 2) / BwColW), 0, BwCols(a) - 1);

    private static void BwStartColumn(Machine m, Area a, int c)
    {
        m.AreaId2 = a.Id;
        m.BwX = -a.Hx + BwColW / 2 + c * BwColW;
        m.BwY = -a.Hy - BwReach * Math.Cos(BwSweep) + 1;
        m.BwSlew = -BwSweep; m.BwDir = 1;
        m.State = "tobench";
    }

    /// <summary>A column with regolith left that no other excavator holds, from `from` on in order (wrapping round); one with a free column between
    /// it and the others' first (their wheels sweep to the column's edge).</summary>
    private static int BwTakeColumn(Area a, Machine m, int from)
    {
        int n = BwCols(a);
        var held = All.Where(o => o != m && o.Kind == "bwe" && o.AreaId2 == a.Id && !double.IsNaN(o.BwX)).Select(o => BwColOf(a, o.BwX)).ToList();
        int best = -1;
        double bestScore = double.NegativeInfinity;
        for (int k = 0; k < n; k++)
        {
            int c = ((from + k) % n + n) % n;
            if (held.Contains(c) || ColumnDugOut(a, c)) continue;
            int gap = held.Count == 0 ? 99 : held.Min(h => Math.Abs(h - c));
            double score = Math.Min(gap, 2) * 1000 - k;
            if (score > bestScore) { bestScore = score; best = c; }
        }
        return best;
    }

    private static bool ColumnDugOut(Area a, int c)
    {
        double[] caps = MiningWorld.Caps(a);
        double x0 = -a.Hx + c * BwColW, x1 = x0 + BwColW;
        int i0 = Math.Clamp((int)Math.Floor((x0 + a.Hx) / CellM), 0, a.Nx - 1), i1 = Math.Clamp((int)Math.Floor((x1 - 1e-6 + a.Hx) / CellM), 0, a.Nx - 1);
        for (int i = i0; i <= i1; i++) for (int j = 0; j < a.Ny; j++) if (a.Mined[j * a.Nx + i] < caps[j * a.Nx + i] - 0.01) return false;
        return true;
    }

    private static bool CellsDugOut(Area a)
    {
        double[] caps = MiningWorld.Caps(a);
        for (int i = 0; i < a.Mined.Length; i++) if (a.Mined[i] < caps[i] - 0.01) return false;
        return true;
    }

    private static void MoveLoad(Machine from, Machine to, double kg)
    {
        double f = from.LoadKg > 0 ? Math.Min(1, kg / from.LoadKg) : 0;
        double feo = from.LFeO * f, ti = from.LTiO2 * f, al = from.LAl * f, fe = from.LFe * f, w = from.LH2O * f, r = from.LRocks * f, k = from.LoadKg * f;
        from.LoadKg -= k; from.LFeO -= feo; from.LTiO2 -= ti; from.LAl -= al; from.LFe -= fe; from.LH2O -= w; from.LRocks -= r;
        to.LoadKg += k; to.LFeO += feo; to.LTiO2 += ti; to.LAl += al; to.LFe += fe; to.LH2O += w; to.LRocks += r;
    }

    /// <summary>A haul truck: under an excavator's chute until full (or the excavator has nothing more), to the refinery's hopper, tips its body
    /// (as much as the hopper takes), back. The hopper takes one truck at a time; the others wait 12 m off.</summary>
    private static void Haul(Machine m, Celestial body, double dt)
    {
        Site? plant = m.State is "todump" or "dump" && Sites.FirstOrDefault(x => x.Id == m.PlantId) is Site cur ? cur : Receiver(m);
        // its excavator: kept while it goes to it / loads; else the one with the fewest trucks on their way or loading (and work), then the nearest
        // and the fullest bin (11-17: every truck went to the nearest)
        Machine? bwe = m.State is "toloader" or "loading" ? All.FirstOrDefault(b => b.Id == m.LoadingId && b.Kind == "bwe") : null;
        bwe ??= All.Where(b => b.Kind == "bwe" && b.Body == m.Body)
                   .OrderBy(b => (b.State == "idle" && b.LoadKg < 1 ? 1e6 : 0)
                               + All.Count(t => t != m && t.Kind == "truck" && t.LoadingId == b.Id && t.State is "toloader" or "loading") * 300
                               + (b.Pos - m.Pos).Length() - b.LoadKg / 100).FirstOrDefault();
        bool mini = m.Kind == "hauler";
        double capKg = CapKgOf(m), speed = mini ? HaulerSpeed : TruckSpeed;
        if (mini) bwe = null;                                                  // it is far too small for a bucket wheel's chute
        // a drill of its size (12-23): the one it is at, else the better of the two by the same measure
        Site? rig = RigFor(m, out double rigScore);
        if (rig != null && bwe != null && !(m.LoadingId < 0 && m.State is "toloader" or "loading"))
        {
            double bs = (bwe.State == "idle" && bwe.LoadKg < 1 ? 1e6 : 0) + All.Count(t => t != m && t.Kind == "truck" && t.LoadingId == bwe.Id && t.State is "toloader" or "loading") * 300 + (bwe.Pos - m.Pos).Length() - bwe.LoadKg / 100;
            if (m.State is "toloader" or "loading" || bs <= rigScore) rig = null;
        }
        if (m.State == "toexit") { Exit(m); return; }
        // under a chute: filled there and driven straight out, whatever it holds (never turning under the drill)
        if (rig != null && m.State == "loading" && m.LoadingId == -rig.Id) { LoadAtRig(m, rig, body, dt); return; }
        bool bweDone = rig != null ? Drills.Dry(rig) : bwe == null || bwe.State is "idle" && bwe.LoadKg < 1;
        if (m.State is "todump" or "dump" || m.LoadKg >= capKg - (mini ? 3 : 20) || m.LoadKg > (mini ? 20 : 500) && bweDone)
        {
            if (plant == null) { m.Task = $"LOADED ({m.LoadKg / 1000:0.0} t): no receiving hopper built"; m.State = "full"; Stop(m); return; }
            RefineryT2? t2 = T2Of(plant);
            // the bunker full (the cells not taking it): onto the run-of-mine stockpile beside the plant, as a real mine does (11-17 test: the
            // trucks waited at the dump with full bodies and the excavators stopped with full bins); its reclaim feeder takes it back later
            if (m.State != "dump" && m.State != "todump") m.Rom = t2 != null && t2.BunkerRoom < m.LoadKg && t2.RomKg < RefineryT2.RomCapKg - m.LoadKg;
            if (t2 == null) m.Rom = false;
            var (at, face) = m.Rom ? RomOf(plant) : DumpOf(plant);
            double3 bay = at - face * (mini ? t2 != null ? 0.9 : 0.7 : 4.0);          // its rear to the hopper: a truck stands 4 m off, a mini hauler close to it, facing away
            string where = m.Rom ? "THE STOCKPILE" : "THE HOPPER";
            if (m.State != "dump")
            {
                if (m.State != "todump") m.Lined = false;
                m.State = "todump";
                // the mini hauler turned round a little way off: it backs up to the hopper, straight
                if (mini && m.Lined)
                {
                    m.Task = $"BACKING UP TO {where}";
                    if (double3.Dot(Flat(bay - m.Pos, m.Pos), face) > 0.03 && Flat(bay - m.Pos, m.Pos).Length() < 2.5) { m.BackT = 2 * dt; return; }
                    m.BackT = 0; m.State = "dump"; m.T = 0;
                    return;
                }
                bool busy = All.Any(o => o != m && (mini || o.Kind is "truck" or "hauler") && o.State == "dump" && o.PlantId == plant.Id && o.Rom == m.Rom) || mini && !m.Rom && RoomOf(plant) < m.LoadKg;
                m.PlantId = plant.Id;
                m.Task = busy ? $"WAITING FOR {where}" : $"TO {where} ({m.LoadKg / 1000:0.0} t)";
                GoTo(m, busy ? bay - face * (mini ? 4 : 12) : mini ? bay - face * 0.9 : bay, speed);
                if (m.Arrived && !busy)
                {
                    if (!Face(m, -face, dt)) return;
                    if (mini) { m.Lined = true; return; }
                    m.State = "dump"; m.T = 0;
                }
                return;
            }
            // tipping: up, emptied as the hopper takes it, down
            m.Speed = 0;
            if (m.LoadKg > 1)
            {
                // the mini hauler lifts its bed over the T1 hopper's rim first (the T2's dump is at ground level)
                if (mini && t2 == null && m.BedLift < HaulerLift) { m.BedLift = Math.Min(HaulerLift, m.BedLift + 0.3 * dt); m.Task = "RAISING THE BED"; return; }
                m.BedTip = Math.Min(0.85, m.BedTip + (mini ? 0.4 : 0.12) * dt);
                m.Task = m.Rom ? $"TIPPING ONTO {plant.Name.ToUpperInvariant()}'S STOCKPILE ({m.LoadKg / 1000:0.0} t left)" : $"TIPPING INTO {plant.Name.ToUpperInvariant()}'S HOPPER ({m.LoadKg / 1000:0.0} t left)";
                if (m.BedTip > 0.6)
                {
                    double room = m.Rom && t2 != null ? RefineryT2.RomCapKg - t2.RomKg : RoomOf(plant);
                    double kg = Math.Min(Math.Min(m.LoadKg, (mini ? 45 : 600) * dt), room);
                    if (kg <= 0)
                    {
                        // the bunker filled while it tipped: the rest onto the stockpile
                        if (!m.Rom && t2 != null && t2.RomKg < RefineryT2.RomCapKg - m.LoadKg) { m.Rom = true; m.State = "todump"; m.BedTip = 0; return; }
                        m.Task = m.Rom ? "STOCKPILE FULL: WAITING" : "HOPPER FULL: WAITING TO TIP THE REST";
                        return;
                    }
                    double f = kg / m.LoadKg;
                    if (m.Rom && t2 != null) t2.DeliverRom(kg, m.LFeO * f, m.LTiO2 * f, m.LAl * f, m.LFe * f, m.LH2O * f, m.LRocks * f);
                    else DeliverTo(plant, kg, m.LFeO * f, m.LTiO2 * f, m.LAl * f, m.LFe * f, m.LH2O * f, m.LRocks * f);
                    if (m.Drilled && !(m.Rom && t2 != null)) CatchUp.NotDug(plant.Id, kg);
                    m.LoadKg -= kg; m.LFeO -= m.LFeO * f; m.LTiO2 -= m.LTiO2 * f; m.LAl -= m.LAl * f; m.LFe -= m.LFe * f; m.LH2O -= m.LH2O * f; m.LRocks -= m.LRocks * f;
                    if (m.LoadKg <= 1) Log.Info($"Mining: {m.Name} tipped its load {(m.Rom ? "onto" : "into")} {plant.Name}'s {(m.Rom ? "stockpile" : "hopper")}");
                }
                return;
            }
            m.BedTip = Math.Max(0, m.BedTip - (mini ? 0.5 : 0.15) * dt);
            if (m.BedTip <= 0) m.BedLift = Math.Max(0, m.BedLift - 0.3 * dt);
            m.Task = "LOWERING THE BODY";
            if (m.BedTip <= 0 && m.BedLift <= 0) { m.Drilled = false; m.LoadKg = m.LFeO = m.LTiO2 = m.LAl = m.LFe = m.LH2O = m.LRocks = 0; m.State = "idle"; }
            return;
        }
        if (rig != null) { LoadAtRig(m, rig, body, dt); return; }
        if (mini) { Park(m, Sites.Any(s => s.Bp.Id == "drill_t1" && s.Complete && s.Body == m.Body) ? "the drills are stopped" : "no T1 drill to load from"); return; }
        if (bwe == null) { m.Task = "NO BUCKET-WHEEL EXCAVATOR OR T2 DRILL TO LOAD FROM"; m.State = "idle"; Stop(m); return; }
        // to the excavator's chute; one truck under it at a time, the next waits 15 m off
        double3 chute = ChutePoint(bwe, body);
        bool taken = All.Any(o => o != m && o.Kind == "truck" && o.LoadingId == bwe.Id && o.State == "loading");
        if (m.State != "loading" || m.LoadingId != bwe.Id)
        {
            m.State = "toloader";
            m.LoadingId = bwe.Id;
            m.Task = taken ? $"WAITING FOR {bwe.Name.ToUpperInvariant()}" : $"TO {bwe.Name.ToUpperInvariant()}";
            double3 away = double3.Normalize(chute - bwe.Pos);
            GoTo(m, taken ? chute + away * 15 : chute, TruckSpeed);
            if (m.Arrived && !taken)
            {
                double3 upT = double3.Normalize(m.Pos);
                double3 side = double3.Normalize(double3.Cross(away, upT));
                if (double3.Dot(side, m.Fwd) < 0) side = -side;
                if (!Face(m, side, dt)) return;
                m.State = "loading"; m.LoadingId = bwe.Id;
                Log.Info($"Mining: {m.Name} under {bwe.Name}'s chute");
            }
            return;
        }
        // loading: the chute moves with the excavator's walk - follow it if it has gone more than 3 m
        if ((Flat(chute - m.Pos, m.Pos)).Length() > 3.0) { m.State = "toloader"; return; }
        m.Speed = 0;
        m.Task = $"LOADING UNDER {bwe.Name.ToUpperInvariant()} ({m.LoadKg / 1000:0.0} / {TruckCapKg / 1000:0} t)";
    }

    // ------------------------------------------------------------------ the prospector
    private static readonly Dictionary<int, int> NextLane = new();          // area -> the next lane to sweep
    private static readonly HashSet<int> Swept = new();                     // areas swept (drilling now or done)
    private static readonly Dictionary<int, List<double3>> DrillList = new();
    private const double LaneGap = 4.0, Swath = 2.2;
    private static double ScanSpeed => 0.3 * Research.M(Stat.ScanSpeed);

    private static Area? ProspectArea(Machine m)
    {
        if (m.AreaId != 0) return Areas.FirstOrDefault(a => a.Id == m.AreaId && a.Kind == "prospect");
        return Areas.Where(a => a.Kind == "prospect" && a.Body == m.Body && !a.Paused && !(Swept.Contains(a.Id) && DrillList.TryGetValue(a.Id, out var dl) && dl.Count == 0))
                    .OrderBy(a => a.Priority).ThenBy(a => (a.Origin - m.Pos).Length()).FirstOrDefault();
    }

    private static void Prospect(Machine m, Celestial body, double dt)
    {
        Area? a = ProspectArea(m);
        if (a == null) { Park(m, "no area to prospect"); return; }
        int lanes = Math.Max(1, (int)Math.Ceiling(2 * a.Hx / LaneGap));
        if (!Swept.Contains(a.Id))
        {
            if (m.ScanLane >= 0 && m.State is not ("tolane" or "scan")) m.State = "tolane";      // back from charging: the lane again from its start
            if (m.ScanLane < 0)
            {
                int next = NextLane.GetValueOrDefault(a.Id);
                // a lane already mapped (a saved game): skipped
                while (next < lanes && LaneMapped(a, next)) next++;
                if (next >= lanes) { Swept.Add(a.Id); m.ScanLane = -1; return; }
                NextLane[a.Id] = next + 1;
                m.ScanLane = next;
                m.State = "tolane";
                Log.Info($"Mining: {m.Name} takes lane {next + 1}/{lanes} of {a.Name} ({Coverage(a) * 100:0} % mapped, battery {m.BatteryJ / m.CapJ * 100:0} %)");
            }
            // lanes along the area's Y (as the excavators dig), 4 m apart, each the other way to the last
            double x = -a.Hx + LaneGap / 2 + m.ScanLane * LaneGap;
            bool rev = m.ScanLane % 2 == 1;
            double3 s0 = a.ToCcf(new double3(x, rev ? a.Hy : -a.Hy, 0)), s1 = a.ToCcf(new double3(x, rev ? -a.Hy : a.Hy, 0));
            if (m.State == "tolane")
            {
                m.Task = $"TO LANE {m.ScanLane + 1}/{lanes} OF {a.Name.ToUpperInvariant()}";
                GoTo(m, s0, 0.8);
                if (m.Arrived && !Face(m, s1 - s0, dt)) return;
                if (m.Arrived) { m.State = "scan"; m.LastScanAt = m.Pos; Scan(m, body, a); Log.Info($"Mining: {m.Name} scanning lane {m.ScanLane + 1} of {a.Name}"); }
                return;
            }
            if (m.State == "scan")
            {
                m.Task = $"SCANNING LANE {m.ScanLane + 1}/{lanes} ({a.Name})";
                GoTo(m, s1, ScanSpeed);
                if ((m.Pos - m.LastScanAt).Length() > 0.5) { m.LastScanAt = m.Pos; Scan(m, body, a); }
                if (m.Arrived) { Scan(m, body, a); m.ScanLane = -1; }
                return;
            }
            m.ScanLane = -1;
            return;
        }
        // swept: drill cores at the most interesting cells (1 per 400 m2, at least 3)
        if (!DrillList.TryGetValue(a.Id, out List<double3>? list)) DrillList[a.Id] = list = PickDrills(a);
        if (m.DrillAt == null)
        {
            if (list.Count == 0) { Park(m, $"{a.Name} mapped"); return; }
            m.DrillAt = list[0];
            list.RemoveAt(0);
            m.State = "todrill";
        }
        if (m.State == "todrill")
        {
            m.Task = $"TO A CORE SITE ({list.Count} more after it)";
            // the drill is at the front: stop with it over the spot
            GoTo(m, m.DrillAt.Value, 0.6);
            if (m.Arrived) { m.State = "drill"; m.DrillT = 0; }
            return;
        }
        if (m.State == "drill")
        {
            m.DrillT += dt;
            m.Task = m.DrillT < 40 ? $"DRILLING {m.DrillT / 40 * 100:0} %" : m.DrillT < 60 ? "CORE: ANALYSING" : "PULLING THE DRILL UP";
            if (m.DrillT >= 60 && m.DrillT - dt < 60)
            {
                // the core: its cell of the area's lattice and the four beside it, exact
                double3 lc = a.ToLocal(m.Pos + m.Fwd * 0.46);
                int ci = (int)Math.Floor((lc.X + a.Hx) / CellM), cj = (int)Math.Floor((lc.Y + a.Hy) / CellM);
                foreach (var (di, dj) in new[] { (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (ci + di >= 0 && cj + dj >= 0 && ci + di < a.Nx && cj + dj < a.Ny) Record(body, Ground(body, a.ToCcf(a.CellLocal(ci + di, cj + dj))), 2);
                Log.Info($"Mining: {m.Name} drilled a core in {a.Name}");
            }
            if (m.DrillT >= 90) { m.DrillAt = null; m.State = "idle"; }
        }
    }

    private static bool LaneMapped(Area a, int lane)
    {
        double x = -a.Hx + LaneGap / 2 + lane * LaneGap;
        for (double y = -a.Hy + 1; y < a.Hy; y += CellM * 2)
            if (KnownAt(a.ToCcf(new double3(x, y, 0))) == null) return false;
        return true;
    }

    /// <summary>The instruments: every cell of the area's lattice within the swath (2.2 m) of the rover.</summary>
    private static void Scan(Machine m, Celestial body, Area a)
    {
        double3 l = a.ToLocal(m.Pos);
        int i0 = (int)Math.Floor((l.X - Swath + a.Hx) / CellM), i1 = (int)Math.Floor((l.X + Swath + a.Hx) / CellM);
        int j0 = (int)Math.Floor((l.Y - Swath + a.Hy) / CellM), j1 = (int)Math.Floor((l.Y + Swath + a.Hy) / CellM);
        for (int i = Math.Max(0, i0); i <= Math.Min(a.Nx - 1, i1); i++)
            for (int j = Math.Max(0, j0); j <= Math.Min(a.Ny - 1, j1); j++)
            {
                double3 c = a.CellLocal(i, j);
                if ((c.X - l.X) * (c.X - l.X) + (c.Y - l.Y) * (c.Y - l.Y) > Swath * Swath) continue;
                Record(body, Ground(body, a.ToCcf(c)), 1);
            }
    }

    private static List<double3> PickDrills(Area a)
    {
        // a sample of ~6000 cells (a 1 km area has 250 000), and at most 40 cores, spread out
        var cells = new List<(Known k, double score)>();
        int st = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(a.Nx * (double)a.Ny / 6000)));
        for (int i = st / 2; i < a.Nx; i += st)
            for (int j = st / 2; j < a.Ny; j += st)
                if (KnownAt(a.ToCcf(a.CellLocal(i, j))) is Known k && k.Level == 1)
                    cells.Add((k, k.H2O * 4 + k.TiO2 + k.FeMetal * 3 + Geology.Value(k.At, 3, 99)));
        int n = Math.Clamp((int)(4 * a.Hx * a.Hy / 400), 3, 40);
        var pick = new List<double3>();
        foreach (var (k, _) in cells.OrderByDescending(c => c.score))
        {
            if (pick.Count >= n) break;
            if (pick.Any(p => (p - k.At).Length() < Math.Max(8, Math.Sqrt(4 * a.Hx * a.Hy / n) * 0.5))) continue;          // spread out
            pick.Add(k.At);
        }
        return pick;
    }

    // ------------------------------------------------------------------ the excavator
    // (11-11, user: "de abajo a arriba, rectos, giran rectos, cubriendo todo, capa a capa hasta que paren"): the zone in lanes along its Y, one drum
    // width (0.9 m) apart from its -X edge to its +X edge, dug in order, each the other way to the last (a lawnmower); a layer (3 cm) when every lane is
    // done, then the next one, down to MaxDigM. Several machines take the next lanes in order; the next layer waits for the last lane of this one.
    private static readonly Dictionary<(int, int, int), Comp> Truth = new();       // the ground's true make-up per cell (computed once)

    private static int Lanes(Area a) => Math.Max(1, (int)Math.Floor(2 * a.Hx / DrumW));
    // 11-15 deep mining (user: "ir quitando capas hasta que sea lo suficiente profundo para que no sea viable"): the zone in panels of PanelLanes lanes
    // (~10 m); a panel is dug layer by layer down to its cells' own limits (MiningWorld.Caps: their loose regolith, the walls' slope), then the next
    public const int PanelLanes = 11;
    private static int Panels(Area a) => (Lanes(a) + PanelLanes - 1) / PanelLanes;
    private static (int l0, int l1) PanelRange(Area a, int panel) => (panel * PanelLanes, Math.Min(Lanes(a), (panel + 1) * PanelLanes));
    private static bool DugOut(Area a) => a.Panel >= Panels(a);

    /// <summary>Layers the panel needs: its deepest cell's limit / the pass.</summary>
    private static int PanelLayers(Area a, int panel)
    {
        var (l0, l1) = PanelRange(a, panel);
        double[] caps = MiningWorld.Caps(a);
        double x0 = -a.Hx + l0 * DrumW, x1 = -a.Hx + l1 * DrumW;
        int i0 = Math.Clamp((int)Math.Floor((x0 + a.Hx) / CellM), 0, a.Nx - 1), i1 = Math.Clamp((int)Math.Floor((x1 - 1e-6 + a.Hx) / CellM), 0, a.Nx - 1);
        double deepest = 0;
        for (int i = i0; i <= i1; i++) for (int j = 0; j < a.Ny; j++) deepest = Math.Max(deepest, caps[j * a.Nx + i]);
        return Math.Max(1, (int)Math.Ceiling(deepest / PassM - 1e-6));
    }

    private static Area? MineArea(Machine m)
    {
        if (m.AreaId != 0) return Areas.FirstOrDefault(a => a.Id == m.AreaId && a.Kind == "mine");
        // the zone it holds a lane in, until that lane is done (else a helper sent to another zone was pulled back the next frame)
        if (m.Lane >= 0 && Areas.FirstOrDefault(a => a.Id == m.AreaId2 && a.Kind == "mine" && !a.Paused && !DugOut(a)) is Area held) return held;
        return Areas.Where(a => a.Kind == "mine" && a.Body == m.Body && !a.Paused && !DugOut(a))
                    .OrderBy(a => a.Priority).ThenBy(a => (a.Origin - m.Pos).Length()).FirstOrDefault();
    }

    /// <summary>Lanes kept between two excavators digging the same panel (11-17, user: "no se hablan entre si"): lanes are 0.9 m apart and the
    /// next one runs the other way, so neighbours met face to face; at least 2 lanes (1.8 m, 0.8 m clear), 4 or more when there is the choice.</summary>
    private const int MinLaneGap = 2;

    /// <summary>The lane of the zone's layer for this machine (-1: none free now): well clear of the lanes the others hold first, then the one whose
    /// start is nearest (alone, that is the next lane of the lawnmower: it starts at the end the last one finished).</summary>
    private static int TakeLane(Area a, Machine m)
    {
        while (!DugOut(a))
        {
            var (l0, l1) = PanelRange(a, a.Panel);
            var held = All.Where(o => o != m && o.Kind == "excavator" && o.AreaId2 == a.Id && o.Lane >= 0).Select(o => o.Lane).ToList();
            int best = -1;
            double bestScore = double.NegativeInfinity;
            for (int lane = l0; lane < l1; lane++)
            {
                if (a.LanesDone.Contains(lane) || held.Contains(lane)) continue;
                int gap = held.Count == 0 ? 99 : held.Min(h => Math.Abs(h - lane));
                if (gap < MinLaneGap) continue;
                var (s0, _) = LaneEnds(a, lane);
                double score = Math.Min(gap, 4) * 50 - (s0 - m.Pos).Length();
                if (score > bestScore) { bestScore = score; best = lane; }
            }
            if (best >= 0) { a.NextLane = best + 1; return best; }
            if (Enumerable.Range(l0, l1 - l0).Any(l => !a.LanesDone.Contains(l))) return -1;   // the rest are being dug (or too close to them)
            a.Layer++;
            a.LanesDone.Clear();
            a.NextLane = l0;
            if (a.Layer >= PanelLayers(a, a.Panel))
            {
                a.Panel++;
                a.Layer = 0;
                a.NextLane = PanelRange(a, Math.Min(a.Panel, Panels(a) - 1)).l0;
                Log.Info($"Mining: {a.Name} panel {a.Panel}/{Panels(a)} dug to its limits{(DugOut(a) ? " - the zone is dug out" : ", the next begins")}");
            }
            else if (a.Layer % 10 == 0) Log.Info($"Mining: {a.Name} panel {a.Panel + 1}/{Panels(a)}, layer {a.Layer + 1}/{PanelLayers(a, a.Panel)} ({a.Layer * PassM:0.00} m down)");
        }
        return -1;
    }

    /// <summary>A lane's two ends (CCF): along the zone's Y, -Y to +Y on even lanes and +Y to -Y on odd ones (and so on every layer).</summary>
    private static (double3 a, double3 b) LaneEnds(Area a, int lane)
    {
        double x = -a.Hx + DrumW / 2 + lane * DrumW;
        double y0 = -a.Hy + 0.7, y1 = a.Hy - 0.7;
        bool down = (lane + a.Layer) % 2 == 1;
        return down ? (a.ToCcf(new double3(x, y1, 0)), a.ToCcf(new double3(x, y0, 0))) : (a.ToCcf(new double3(x, y0, 0)), a.ToCcf(new double3(x, y1, 0)));
    }

    private static void Excavate(Machine m, Celestial body, double dt)
    {
        Site? plant = NearestPlant(m, "Receiving");
        // full (or nothing left with something in the drums): to the hopper
        if (m.State is "todump" or "dump" || m.LoadKg >= DrumCapKg - 0.5)
        {
            if (plant == null) { m.Task = $"DRUMS FULL ({m.LoadKg:0} kg): no receiving hopper built"; m.State = "full"; Stop(m); return; }
            m.PlantId = plant.Id;
            var (at, face) = DumpPoint(plant);
            if (m.State != "dump")
            {
                m.State = "todump";
                m.Task = $"TO THE HOPPER ({m.LoadKg:0} kg)";
                bool busy = All.Any(o => o != m && o.State == "dump" && o.PlantId == plant.Id);
                GoTo(m, busy ? at - face * 4 + plant.Fwd * ((m.Id % 3) - 1) * 2.4 : at, 0.8);
                if (m.Arrived && !busy)
                {
                    if (!Face(m, face, dt)) return;
                    m.State = "dump"; m.T = 0;
                }
                return;
            }
            m.Task = "EMPTYING THE DRUMS INTO THE HOPPER";
            if (m.ArmF < 1.0 || m.T < 12) return;
            if (!MiningWorld.Deliver(plant, m.LoadKg, m.LFeO, m.LTiO2, m.LAl, m.LFe, m.LH2O, m.LRocks)) { m.Task = "HOPPER FULL: WAITING"; return; }
            Log.Info($"Mining: {m.Name} emptied {m.LoadKg:0} kg into {plant.Name}'s hopper");
            m.LoadKg = m.LFeO = m.LTiO2 = m.LAl = m.LFe = m.LH2O = m.LRocks = 0;
            m.State = m.Lane >= 0 ? "tolane" : "idle";
            return;
        }
        // the refinery full: charge on a free pad (and give it up to anyone who needs it), else wait at the parking place; the lane is kept to go back to
        if (plant != null && HopperFull(plant))
        {
            Park(m, $"{plant.Name}'s hopper full", m.BatteryJ / m.CapJ < 0.93);
            return;
        }
        Area? a = MineArea(m);
        if (a == null)
        {
            if (m.LoadKg > 1 && plant != null) { m.State = "todump"; return; }
            m.Lane = -1;
            Park(m, "no mine zone with regolith left");
            return;
        }
        if (m.State == "park" && m.Lane >= 0) m.State = "tolane";             // back to work (its lane kept)
        if (m.AreaId2 != a.Id) { m.AreaId2 = a.Id; m.Lane = -1; }
        if (m.Lane < 0)
        {
            int lane = TakeLane(a, m);
            // nothing free here (the others hold the last lanes of the layer): help in another zone rather than stand idle
            if (lane < 0 && m.AreaId == 0)
                foreach (Area z in Areas.Where(z => z != a && z.Kind == "mine" && z.Body == m.Body && !z.Paused && !DugOut(z))
                                        .OrderBy(z => z.Priority).ThenBy(z => (z.Origin - m.Pos).Length()))
                {
                    int l2 = TakeLane(z, m);
                    if (l2 < 0) continue;
                    Log.Info($"Mining: {m.Name} - nothing free in {a.Name}, helps in {z.Name}");
                    a = z; m.AreaId2 = z.Id; lane = l2;
                    break;
                }
            if (lane < 0)
            {
                // (12-25: it stood still wherever it was, on the charging pad the others needed)
                Park(m, DugOut(a) ? $"{a.Name} dug out (down to its limits)" : $"the others finish layer {a.Layer + 1} of panel {a.Panel + 1} of {a.Name}");
                return;
            }
            m.Lane = lane;
            m.LaneAt = 0;
            m.State = "tolane";
            Log.Info($"Mining: {m.Name} takes lane {lane + 1}/{Lanes(a)} of {a.Name}, panel {a.Panel + 1}/{Panels(a)}, layer {a.Layer + 1}/{PanelLayers(a, a.Panel)}");
        }
        var (s0, s1) = LaneEnds(a, m.Lane);
        double3 up = double3.Normalize(m.Pos);
        double3 dir = s1 - s0; dir -= up * double3.Dot(dir, up);
        double len = dir.Length();
        dir /= Math.Max(1e-6, len);
        if (m.State is "tolane" or "idle" or "full")
        {
            m.State = "tolane";
            // a big machine standing on the lane there: from its far side on; nothing left of the lane: done for this layer
            double past = PastStanding(m, s0, dir, m.LaneAt, len, 0.5);
            if (past > m.LaneAt + 0.01)
            {
                Log.Info($"Mining: {m.Name} leaves out {past - m.LaneAt:0} m of lane {m.Lane + 1} of {a.Name}: a machine stands on it");
                m.LaneAt = past + 0.2;
            }
            if (m.LaneAt >= len - 0.35) { a.LanesDone.Add(m.Lane); m.Lane = -1; m.State = "idle"; Stop(m); return; }
            m.Task = $"TO {a.Name.ToUpperInvariant()}, PANEL {a.Panel + 1}, LANE {m.Lane + 1}, LAYER {a.Layer + 1}";
            double3 start = s0 + dir * Math.Max(0, m.LaneAt - 0.2);
            GoTo(m, start, 0.8);
            if (m.Arrived)
            {
                if (!Face(m, dir, dt)) return;                     // square to the lane, then down with the drums
                m.State = "dig";
            }
            return;
        }
        if (m.State == "dig")
        {
            m.Task = $"DIGGING {a.Name}, PANEL {a.Panel + 1}/{Panels(a)}, LANE {m.Lane + 1}, LAYER {a.Layer + 1}/{PanelLayers(a, a.Panel)} ({m.LoadKg:0}/{DrumCapKg:0} kg)";
            if (m.ArmF > -0.35) { m.Speed = 0; return; }            // drums down first
            // straight along the lane, at digging speed: it heads for a point 1.5 m ahead ON the lane's line, so it drives on and settles onto the line
            // (11-11: its heading was forced to the line while the driving aimed at the lane's end - 7 deg apart, it never moved)
            double along = double3.Dot(m.Pos - s0, dir);
            if (PastStanding(m, s0, dir, Math.Max(0, along), len, 0.8) > Math.Max(0, along) + 0.01) { m.LaneAt = Math.Clamp(along + 0.8, 0, len); m.State = "tolane"; Stop(m); return; }     // one stands ahead: round it
            double3 aim = along + 1.5 >= len ? s1 : s0 + dir * (along + 1.5);
            m.Goal = s1; m.Path.Clear(); m.Path.Add(aim); m.PathAt = 0; m.GoalSpeed = 0.15; m.Arrived = false;
            if (along + 1.5 < len) m.Path.Add(s1);
            double3 drum = m.Pos + m.Fwd * 0.30;
            double3 l = a.ToLocal(drum);
            int i = (int)Math.Floor((l.X + a.Hx) / CellM), j = (int)Math.Floor((l.Y + a.Hy) / CellM);
            double ds = Math.Max(0, m.Speed * dt);
            if (i >= 0 && j >= 0 && i < a.Nx && j < a.Ny && ds > 0)
            {
                int idx = j * a.Nx + i;
                double m0 = a.Mined[idx];
                double capM = MiningWorld.Caps(a)[idx];
                if (m0 < capM - 1e-4)
                {
                    var key = (a.Id, i, j);
                    if (!Truth.TryGetValue(key, out Comp c0)) Truth[key] = c0 = Geology.At(body, double3.Normalize(a.ToCcf(a.CellLocal(i, j))));
                    Comp c = Geology.AtDepth(c0, m0);
                    double pass = Math.Min(PassM, capM - m0);
                    double kg = ds * DrumW * pass * DensityKgM3;
                    double rocks = kg * c.Rocks;
                    double take = kg - rocks * 0.85;                    // the drums take the small stones, not the big ones
                    double room = DrumCapKg - m.LoadKg;
                    double f = take > room ? room / take : 1;
                    take *= f;
                    double iceShare = Math.Clamp((m0 + pass - c.IceTop) / pass, 0, 1);
                    m.LoadKg += take;
                    m.LFeO += take * c.FeO / 100; m.LTiO2 += take * c.TiO2 / 100; m.LAl += take * c.Al2O3 / 100;
                    m.LFe += take * c.FeMetal / 100; m.LH2O += take * c.H2O / 100 * iceShare; m.LRocks += rocks * 0.15 * f;
                    // the cell dug down: this pass over DrumW of its CellM width
                    a.Mined[idx] = Math.Min(capM, m0 + pass * ds * f * DrumW / (CellM * CellM));
                }
            }
            m.LaneAt = Math.Clamp(along, 0, len);
            if (m.LaneAt >= len - 0.35)                             // (it stops 0.30 short, Drive: with 0.25 here one could stand at the end for good)
            {
                // the lane's end: done for this layer; the next lane (turned square at its start)
                a.LanesDone.Add(m.Lane);
                m.Lane = -1;
                m.State = "idle";
                Stop(m);
            }
            else if (m.LoadKg >= DrumCapKg - 0.5) { Stop(m); m.State = "todump"; }
        }
    }

    // ------------------------------------------------------------------ saved
    public sealed class SavedMachine
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public string Body { get; set; } = "";
        public double[] Pos { get; set; } = new double[3];
        public double[] Fwd { get; set; } = new double[3];
        public double BatteryJ { get; set; }
        public int AreaId { get; set; }
        public bool Hold { get; set; }
        public double[] Load { get; set; } = Array.Empty<double>();
    }

    public static List<SavedMachine> Save() => All.Select(m => new SavedMachine
    {
        Id = m.Id, Kind = m.Kind, Body = m.Body, Pos = new[] { m.Pos.X, m.Pos.Y, m.Pos.Z }, Fwd = new[] { m.Fwd.X, m.Fwd.Y, m.Fwd.Z }, BatteryJ = m.BatteryJ, AreaId = m.AreaId, Hold = m.Hold,
        Load = new[] { m.LoadKg, m.LFeO, m.LTiO2, m.LAl, m.LFe, m.LH2O, m.LRocks },
    }).ToList();

    public static void Load(List<SavedMachine>? rows, int next)
    {
        All.Clear(); NextLane.Clear(); Swept.Clear(); DrillList.Clear(); Truth.Clear();
        NextId = Math.Max(1, next);
        if (rows == null) return;
        foreach (SavedMachine r in rows)
        {
            var m = new Machine { Id = r.Id, Kind = r.Kind, Body = r.Body, Pos = new double3(r.Pos[0], r.Pos[1], r.Pos[2]), Fwd = new double3(r.Fwd[0], r.Fwd[1], r.Fwd[2]),
                CapJ = CapOf(r.Kind), BatteryJ = r.BatteryJ, AreaId = r.AreaId, Hold = r.Hold, ArmF = 0.17, ArmR = 0.17 };
            if (r.Load.Length >= 7) { m.LoadKg = r.Load[0]; m.LFeO = r.Load[1]; m.LTiO2 = r.Load[2]; m.LAl = r.Load[3]; m.LFe = r.Load[4]; m.LH2O = r.Load[5]; m.LRocks = r.Load[6]; }
            if (BodyOf(m) is Celestial b) UpdateRot(m, b);
            All.Add(m);
            NextId = Math.Max(NextId, m.Id + 1);
        }
    }
}
