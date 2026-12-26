using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// Constellation phase 2 (docs/STARLINK_CONSTELLATION.md): a launch group is sent to its service shell and kept as a
/// train, or deorbited, from wherever the pilot is. Satellites are named (Starlink3-N-k) and each is, at any moment,
/// either a real KSA vehicle or virtual (VirtualConstellation): the commands work on both. A real one switches its Hall
/// thrusters (prograde / retrograde, SatelliteControl: physics thrust near the pilot, the analytic spiral away from him);
/// a virtual one has its orbit changed by the same spiral (VirtualConstellation.Thrust).
///
/// Guidance per satellite, every frame, once it is open (Ready):
/// - raise: semi-major axis to the shell's; tangential thrust over whole orbits keeps it near circular;
/// - train: once within 20 km of the shell, the slot k satellite should trail the leader by k x spacing along the
///   track. A phase error is closed by a small sma offset (lower = faster): Δa = -(2/3) a err / (2π x 4 orbits),
///   clamped to ±10 km, so a slot is reached in a few orbits (~15-50 km per orbit) and the orbit stays near circular;
/// - deorbit: retrograde until the periapsis is under 80 km (on rails KSA applies no drag: the periapsis itself must
///   reach the burn-up height); below 100 km it burns up (removed, as the real ones).
/// A folded satellite is opened first (its thrusters need the wings' power).
/// Session only: after a reload the pilot presses the command again (the satellites keep their orbits).
/// </summary>
internal static class ConstellationControl
{
    public enum Mode { None, Service, Deorbit }

    public sealed class Group
    {
        public Mode Mode;
        public Constellation.Shell Shell;
        /// <summary>Satellites (names) in slot order (slot 0 leads), fixed when the command is given.</summary>
        public List<string> Slots = new();
        public double LastLog = double.NegativeInfinity;
        public long LogWall = long.MinValue / 2;
        /// <summary>The lowest semi-major axis of the group's open satellites this frame (m).</summary>
        public double LowestSma = double.PositiveInfinity;
        /// <summary>Spread first: until this game time each slot holds its own small height offset around SpreadSma.</summary>
        public double SpreadUntil = double.NaN, SpreadSma;
        /// <summary>Continuing a plane: the satellite the group's train joins behind (another launch's tail), and whether
        /// the group has left its insertion orbit (it waits there until the climb will end right behind the anchor).</summary>
        public string? Anchor;
        public bool Climbing = true;
        public double ParkLogAt = double.NegativeInfinity;
        /// <summary>When the climb from the insertion orbit started (game s) and what it was expected to take.</summary>
        public double ClimbStart = double.NaN, ClimbExpect;
        public bool ArrivedLogged;
    }

    private static readonly Dictionary<int, Group> Groups = new();
    private static readonly List<(double err, string line)> Diag = new();
    private static double _diagAt;
    /// <summary>Single satellites sent down on their own.</summary>
    private static readonly HashSet<string> DeorbitOne = new();

    /// <summary>Climbing together: none more than this above the lowest (km). 2 km held the climb to a quarter of what the
    /// thrusters give (each satellite edited once per 2 s): the planner's timing then overshot by 5,000 km (10-14).</summary>
    public const double RaiseTogetherKm = 10;
    /// <summary>Spreading: height step between neighbouring slots (km): ~3 km of drift between them in an orbit.</summary>
    public const double SpreadStepKm = 0.35;
    public const double DeorbitPeKm = 80, BurnUpKm = 100, PhaseBandKm = 20, MaxPhaseDaKm = 10, DeadbandKm = 0.1, PhaseOrbits = 4;

    public static Mode ModeOf(int group) => Groups.TryGetValue(group, out var g) ? g.Mode : Mode.None;
    public static Constellation.Shell? ShellOf(int group) => Groups.TryGetValue(group, out var g) && g.Mode == Mode.Service ? g.Shell : null;
    public static bool Deorbiting(string id) => DeorbitOne.Contains(id);

    /// <summary>Under command (a group in service or deorbiting, or alone going down): kept as it is by the virtualizer
    /// only while it fires near the pilot - otherwise a commanded satellite may be virtual too.</summary>
    public static bool Commanded(string id) => DeorbitOne.Contains(id) || Groups.Values.Any(g => g.Slots.Contains(id));

    // ---- one satellite, real or virtual

    private static bool Gone(string id) =>
        Constellation.Real(id) == null && VirtualConstellation.Find(id) == null && !VirtualConstellation.Materializing.Contains(id);

    private static Orbit? OrbitOf(string id) => Constellation.OrbitOf(id);

    private static bool IsReady(string id)
    {
        var v = Constellation.Real(id);
        if (v != null) return SatelliteControl.IsReady(v);
        return VirtualConstellation.Find(id) != null;
    }

    /// <summary>+1 prograde, -1 retrograde, 0 off. A real one away from the pilot pushes analytically; a virtual one changes its orbit.</summary>
    private static void Burn(string id, int dir)
    {
        var v = Constellation.Real(id);
        if (v != null)
        {
            SatelliteControl.SetAnalytic(v, !SatelliteControl.TracksDishes(v));
            if (dir == 0) { if (SatelliteControl.HallOn(v)) SatelliteControl.SetHall(v, false); return; }
            SatelliteControl.SetDirection(v, dir > 0 ? SatelliteControl.BurnDir.Prograde : SatelliteControl.BurnDir.Retrograde);
            SatelliteControl.SetHallThrottle(v, 1f);
            SatelliteControl.SetHall(v, true);
            return;
        }
        var vs = VirtualConstellation.Find(id);
        if (vs != null) vs.Burn = dir;
    }

    private static bool Firing(string id)
    {
        var v = Constellation.Real(id);
        if (v != null) return SatelliteControl.HallOn(v);
        return VirtualConstellation.Find(id)?.Burn != 0 && VirtualConstellation.Find(id) != null;
    }

    private static void SetTarget(string id, double sma)
    {
        var v = Constellation.Real(id);
        if (v != null) { SatelliteControl.SetTargetSma(v, sma); return; }
        var vs = VirtualConstellation.Find(id);
        if (vs != null) vs.TargetSma = sma;
    }

    private static double MassOf(string id) => Constellation.Real(id)?.TotalMass ?? 2000;

    /// <summary>Along-track order now (most ahead first), in the plane of the group's first satellite.</summary>
    private static List<string> AlongTrack(List<string> sats)
    {
        var have = sats.Where(s => OrbitOf(s) != null).ToList();
        if (have.Count == 0) return sats;
        var now = Universe.GetElapsedTime();
        var sv0 = OrbitOf(have[0])!.GetStateVectorsAt(now);
        double3 hN = double3.Normalize(double3.Cross(sv0.PositionCci, sv0.VelocityCci));
        double3 p = double3.Normalize(sv0.PositionCci);
        double3 q = double3.Cross(hN, p);
        double U(string id) { var r = OrbitOf(id)!.GetStateVectorsAt(now).PositionCci; return Math.Atan2(double3.Dot(r, q), double3.Dot(r, p)); }
        return have.OrderByDescending(U).ToList();
    }

    public static void ToService(int group, IEnumerable<string> sats, Constellation.Shell shell, string? anchor = null)
    {
        var list = AlongTrack(sats.Where(s => !Gone(s)).ToList());
        var grp = new Group { Mode = Mode.Service, Shell = shell, Slots = list };
        // bunched within ~2 km the satellites share one KSA physics bubble, stepped numerically even on rails (KPROF
        // 10-14: 33,000 vehicle steps and 950,000 contact checks a second at x1000, 6 fps); a few km apart each has its
        // own bubble and costs nothing. So one orbit spreading first (slot k offset in height: neighbours drift ~3 km
        // apart in an orbit), then the climb together
        var orbits = list.Select(OrbitOf).Where(o => o != null).ToList();
        if (orbits.Count > 1)
        {
            double mean = orbits.Average(o => o!.SemiMajorAxis);
            if (Math.Abs(mean - (orbits[0]!.Parent.MeanRadius + shell.AltKm * 1000)) > PhaseBandKm * 1000)
            {
                grp.SpreadSma = mean;
                grp.SpreadUntil = KsaBridge.Now + orbits[0]!.Period;
            }
        }
        if (anchor != null && !Gone(anchor))
        {
            grp.Anchor = anchor;
            grp.Climbing = false;
            Log.Info($"CONSTELLATION: {Constellation.Prefix}{group} continues the plane behind '{anchor}': waits at its insertion orbit for the phase, then climbs");
        }
        Groups[group] = grp;
        foreach (var s in list) DeorbitOne.Remove(s);
        Log.Info($"CONSTELLATION: {Constellation.Prefix}{group} -> service shell {shell.Name}, {list.Count} satellites, train spacing {Config.Current.Starship.StarlinkTrainSpacingKm:0} km");
    }

    public static void DeorbitGroup(int group, IEnumerable<string> sats)
    {
        Groups[group] = new Group { Mode = Mode.Deorbit, Slots = sats.Where(s => !Gone(s)).ToList() };
        Log.Info($"CONSTELLATION: {Constellation.Prefix}{group} -> deorbit ({Groups[group].Slots.Count} satellites)");
    }

    public static void Deorbit(string sat)
    {
        DeorbitOne.Add(sat);
        Log.Info($"CONSTELLATION: '{sat}' -> deorbit");
    }

    public static void Stop(int group, IEnumerable<string> sats)
    {
        Groups.Remove(group);
        foreach (var s in sats)
        {
            DeorbitOne.Remove(s);
            Burn(s, 0);
            SetTarget(s, double.NaN);
            var v = Constellation.Real(s);
            if (v != null) SatelliteControl.SetAnalytic(v, false);
        }
        Log.Info($"CONSTELLATION: {Constellation.Prefix}{group} -> stop (thrusters off)");
    }

    private static double _autoAt;

    /// <summary>A launch flown for a mission goes to service by itself once its satellites are all out.</summary>
    private static void AutoService()
    {
        if (ConstellationPlanner.ByGroup.Count == 0 || KsaBridge.Now - _autoAt < 2) return;
        _autoAt = KsaBridge.Now;
        foreach (var (gid, m) in ConstellationPlanner.ByGroup.ToList())
        {
            if (Groups.ContainsKey(gid)) continue;
            if (Starlink.RunningShips().Count > 0) continue;
            if (!Constellation.Groups().TryGetValue(gid, out var sats) || sats.Count == 0) continue;
            ToService(gid, sats.Select(x => x.Id), m.Shell, m.Anchor);
            ConstellationPlanner.ByGroup.Remove(gid);
            Log.Info($"CONSTELLATION: {Constellation.Prefix}{gid} released: to service for '{m.Label}'");
        }
    }

    /// <summary>Every frame from the mod loop.</summary>
    public static void Update()
    {
        AutoService();
        if (Groups.Count == 0 && DeorbitOne.Count == 0) return;
        double spacing = Math.Max(0.1, Config.Current.Starship.StarlinkTrainSpacingKm) * 1000;
        foreach (var (gid, g) in Groups.ToList())
        {
            g.Slots.RemoveAll(Gone);
            if (g.Slots.Count == 0) { Groups.Remove(gid); continue; }
            if (g.Mode == Mode.Deorbit) { foreach (var s in g.Slots) DeorbitStep(s); continue; }
            // the group climbs together: none more than RaiseTogetherKm above the lowest (a satellite 50 km lower for one
            // orbit gets ~440 km ahead: raised each at its own pace they reached the shell spread over 15,000 km, 10-14)
            g.LowestSma = double.PositiveInfinity;
            foreach (var s in g.Slots)
                if (!DeorbitOne.Contains(s) && IsReady(s) && !Empty(s) && OrbitOf(s) is { } so) g.LowestSma = Math.Min(g.LowestSma, so.SemiMajorAxis);
            if (g.Anchor != null && Gone(g.Anchor)) { g.Anchor = null; g.Climbing = true; }
            if (!g.Climbing && KsaBridge.Now >= g.SpreadUntil) g.Climbing = TimeToClimb(gid, g, spacing);
            string? lead = g.Anchor;
            int slot = 0;
            foreach (var s in g.Slots)
            {
                if (DeorbitOne.Contains(s)) continue;
                if (lead == null) { lead = s; ServiceStep(s, g, null, 0, spacing); }
                else ServiceStep(s, g, lead, ++slot, spacing);
            }
            if (Environment.TickCount64 / 1000.0 - _diagAt > 10 && Diag.Count > 0)
            {
                _diagAt = Environment.TickCount64 / 1000.0;
                foreach (var d in Diag.OrderByDescending(x => x.err).Take(4)) Log.Info($"CONSTELLATION phase: {d.line}");
            }
            Diag.Clear();
            var o0 = OrbitOf(g.Slots[0]);
            if (o0 != null && !double.IsNaN(g.ClimbStart) && !g.ArrivedLogged
                && Math.Abs(o0.SemiMajorAxis - (o0.Parent.MeanRadius + g.Shell.AltKm * 1000)) < PhaseBandKm * 1000)
            {
                g.ArrivedLogged = true;
                Log.Info($"CONSTELLATION: {Constellation.Prefix}{gid} at the shell after {KittenJeb.Util.Dur.Of((KsaBridge.Now - g.ClimbStart))} of climb (expected {KittenJeb.Util.Dur.Of(g.ClimbExpect)})");
            }
            if (o0 != null && KsaBridge.Now - g.LastLog > 60 && Environment.TickCount64 - g.LogWall > 10000)
            {
                g.LastLog = KsaBridge.Now;
                g.LogWall = Environment.TickCount64;
                int up = g.Slots.Count(Firing), virt = g.Slots.Count(s => VirtualConstellation.Find(s) != null);
                Log.Info($"CONSTELLATION: {Constellation.Prefix}{gid} service: {up}/{g.Slots.Count} firing ({virt} virtual), leader {o0.PeriapsisAltitude / 1000:0.0} x {o0.ApoapsisAltitude / 1000:0.0} km, warp x{Universe.GetSimulationSpeed():0}");
            }
        }
        foreach (var s in DeorbitOne.ToList())
        {
            if (Gone(s)) { DeorbitOne.Remove(s); continue; }
            DeorbitStep(s);
        }
    }

    /// <summary>
    /// Parked at the insertion orbit (lower, so faster than the shell), the group gains on its slot behind the anchor by
    /// dn = n_park - n_shell. The climb takes about Tc = (v_park - v_shell) / a (the Hall push) and gains about dn Tc / 2
    /// more. So it climbs once the slot is that far ahead of the group's front (as SpaceX phases a batch at its insertion
    /// orbit before the raise).
    /// </summary>
    private static bool TimeToClimb(int gid, Group g, double spacing)
    {
        var front = g.Slots.FirstOrDefault(s => !Gone(s) && !DeorbitOne.Contains(s) && OrbitOf(s) != null);
        var ao = g.Anchor != null ? OrbitOf(g.Anchor) : null;
        if (front == null || ao == null) return true;
        var o = OrbitOf(front)!;
        double mu = o.Parent.Mu;
        double aP = g.SpreadSma, aS = o.Parent.MeanRadius + g.Shell.AltKm * 1000;
        double nP = Math.Sqrt(mu / (aP * aP * aP)), nS = Math.Sqrt(mu / (aS * aS * aS));
        double acc = SatelliteControl.ThrustN * SatelliteControl.Thrusters / Math.Max(1, MassOf(front));
        double tc = Math.Abs(Math.Sqrt(mu / aP) - Math.Sqrt(mu / aS)) / acc;
        double gainClimb = (nP - nS) * tc / 2;
        var now = Universe.GetElapsedTime();
        var sa = ao.GetStateVectorsAt(now);
        double3 hN = double3.Normalize(double3.Cross(sa.PositionCci, sa.VelocityCci));
        double3 p = double3.Normalize(sa.PositionCci), q = double3.Cross(hN, p);
        var r = o.GetStateVectorsAt(now).PositionCci;
        double front2anchor = Math.Atan2(double3.Dot(r, q), double3.Dot(r, p));     // < 0: the front is behind the anchor
        // the slot (the gap behind the anchor) ahead of the front, 0..2pi
        double ahead = -front2anchor - Config.Current.Starship.StarlinkTrainGapKm * 1000 / aS;
        ahead = ((ahead % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI);
        bool go = ahead <= gainClimb;
        if (go) { g.ClimbStart = KsaBridge.Now; g.ClimbExpect = tc; }
        if (go || KsaBridge.Now - g.ParkLogAt > 600)
        {
            g.ParkLogAt = KsaBridge.Now;
            double wait = (ahead - gainClimb) / Math.Max(1e-9, nP - nS);
            Log.Info($"CONSTELLATION: {Constellation.Prefix}{gid} parked: slot {ahead * aS / 1000:0} km ahead, the climb (~{KittenJeb.Util.Dur.Of(tc)}) gains {gainClimb * aS / 1000:0} km -> {(go ? "climbing now" : $"climb in ~{KittenJeb.Util.Dur.Of(wait)}")}");
        }
        return go;
    }

    /// <summary>No argon left: it cannot climb, and the others do not wait for it.</summary>
    private static bool Empty(string id) => Constellation.Real(id) is { } v ? SatelliteControl.ArgonUsedKg(v) >= SatelliteControl.ArgonCapacityKg - 0.01
        : VirtualConstellation.Find(id) is { } s && s.ArgonUsedKg >= SatelliteControl.ArgonCapacityKg - 0.01;

    /// <summary>A whole service life takes some 60 of the 150 kg: empty while climbing to its shell means the fault of before 12-25 took it.</summary>
    private static void Refill(string id)
    {
        if (!Empty(id)) return;
        if (Constellation.Real(id) is { } v) SatelliteControl.Refill(v);
        else if (VirtualConstellation.Find(id) is { } s) s.ArgonUsedKg = SatelliteControl.RefilledUsedKg;
        Log.Info($"CONSTELLATION: '{id}' had lost its argon to the time warp: filled again");
    }

    /// <summary>Not open yet (a real one): open it (once) and wait. Being made real by KSA: wait.</summary>
    private static bool Unready(string id)
    {
        var v = Constellation.Real(id);
        if (v == null) return VirtualConstellation.Find(id) == null;
        if (SatelliteControl.IsReady(v)) return false;
        if (!SatelliteControl.IsDeployed(v) && !SatelliteControl.IsOrienting(v)) SatelliteControl.DeployNow(v);
        Burn(id, 0);
        return true;
    }

    private static void ServiceStep(string id, Group g, string? lead, int slot, double spacing)
    {
        if (Unready(id)) return;
        Orbit? o = OrbitOf(id);
        if (o == null) return;
        double R = o.Parent.MeanRadius;
        double aT = R + g.Shell.AltKm * 1000;
        double a = o.SemiMajorAxis;
        if (a < aT - PhaseBandKm * 1000) Refill(id);
        double aCmd = aT;
        Orbit? lo = lead != null ? OrbitOf(lead) : null;
        if (!g.Climbing && KsaBridge.Now >= g.SpreadUntil)
            aCmd = g.SpreadSma;     // parked: all at one height, so the spread they got stays as it is
        else if (KsaBridge.Now < g.SpreadUntil)
            aCmd = g.SpreadSma + Math.Clamp((slot - (g.Slots.Count - 1) / 2.0) * SpreadStepKm * 1000, -MaxPhaseDaKm * 1000, MaxPhaseDaKm * 1000);
        else if (Math.Abs(a - aT) >= PhaseBandKm * 1000 && a < aT && double.IsFinite(g.LowestSma))
            aCmd = Math.Min(aT, g.LowestSma + RaiseTogetherKm * 1000);     // climbing: with the group
        else if (lo != null && Math.Abs(a - aT) < PhaseBandKm * 1000)
        {
            // phase behind the leader (rad, + = this one trails), against its slot; both at the same instant (each
            // vehicle's cached StateVectors has its own time, hundreds of km apart under warp, 10-14)
            var now = Universe.GetElapsedTime();
            var sl = lo.GetStateVectorsAt(now);
            double3 hN = double3.Normalize(double3.Cross(sl.PositionCci, sl.VelocityCci));
            double3 p = double3.Normalize(sl.PositionCci), q = double3.Cross(hN, p);
            var r = o.GetStateVectorsAt(now).PositionCci;
            double behind = -Math.Atan2(double3.Dot(r, q), double3.Dot(r, p));
            // behind its own leader: slot x spacing; behind another launch's tail: the gap between trains first
            double want = lead == g.Anchor ? Config.Current.Starship.StarlinkTrainGapKm * 1000 + (slot - 1) * spacing : slot * spacing;
            double err = behind - want / aT;                          // + = too far back: go lower (faster)
            err = Math.IEEERemainder(err, 2 * Math.PI);
            double da = -(2.0 / 3.0) * aT * err / (2 * Math.PI * PhaseOrbits);
            aCmd = aT + Math.Clamp(da, -MaxPhaseDaKm * 1000, MaxPhaseDaKm * 1000);
            Diag.Add((Math.Abs(err), $"{id} slot {slot}: behind {behind * aT / 1000:0} km (slot {want / 1000:0}), err {err * aT / 1000:+0;-0} km, a {(a - aT) / 1000:+0.0;-0.0} km, cmd {(aCmd - aT) / 1000:+0.0;-0.0} km, firing {Firing(id)}"));
        }
        SetTarget(id, aCmd);
        bool on = Firing(id);
        double band = (on ? 0.03 : DeadbandKm) * 1000;     // hysteresis: fire until close, restart when off by 100 m (~4 km of phase)
        Burn(id, a < aCmd - band ? 1 : a > aCmd + band ? -1 : 0);
    }

    private static void DeorbitStep(string id)
    {
        Orbit? o = OrbitOf(id);
        if (o == null) return;
        double alt = (o.GetStateVectorsAt(Universe.GetElapsedTime()).PositionCci.Length() - o.Parent.MeanRadius) / 1000;
        if (alt < BurnUpKm)
        {
            Log.Info($"CONSTELLATION: '{id}' burned up on reentry ({alt:0} km)");
            DeorbitOne.Remove(id);
            var v = Constellation.Real(id);
            if (v != null) InputEvents.VehicleDestroyBuffer.Add(new InputEvents.VehicleDestroyData { Vehicle = v, Recovered = false });
            else if (VirtualConstellation.Find(id) is { } vs) VirtualConstellation.Remove(vs);
            return;
        }
        if (Unready(id)) return;
        SetTarget(id, double.NaN);
        Burn(id, o.PeriapsisAltitude / 1000 > DeorbitPeKm ? -1 : 0);
    }
}
