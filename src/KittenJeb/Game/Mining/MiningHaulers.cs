using System;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;
using static KittenJeb.Game.Base.MiningWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// Loading at the drills (user 12-23): the mini haulers under a T1's chute, the haul trucks under a T2's silo. A drill's place is fixed, so the
/// way in is always the same: to a point in line with the chute, square to it, straight in, filled, and straight out ahead - never turning
/// under the drill. One at a time; the others wait behind the line.
/// The mini hauler (printed, cheap): 300 kg a trip, 1.2 m/s, a 3 kWh battery (about 3 h of driving: it charges on any charging pad).
/// </summary>
internal static partial class MiningMachines
{
    public const double HaulerCapKg = 300, HaulerSpeed = 1.2, HaulerCapJ = 3 * 3.6e6, HaulerLift = 0.80;
    public static double CapKgOf(Machine m) => m.Kind == "hauler" ? HaulerCapKg : TruckCapKg;

    /// <summary>A machine set down on the ground where it is wanted (the mini hauler rolled off its pallet).</summary>
    public static string Place(string kind, Celestial body, double3 at, double3 fwd)
    {
        double3 up = double3.Normalize(at);
        Machine m = New(kind, body, at, double3.Normalize(fwd - up * double3.Dot(fwd, up)));
        Log.Info($"Mining: {m.Name} rolled off its pallet");
        return $"{m.Name} unfolded: it goes to work by itself";
    }

    private static bool RigKind(Machine m, Site s) => s.Bp.Id == (m.Kind == "hauler" ? "drill_t1" : "drill_t2") && s.Body == m.Body && s.Complete;

    /// <summary>The drill this hauler or truck should load at: the one it is on its way to or under; else fewest others there, most ore, nearest.</summary>
    private static Site? RigFor(Machine m, out double score)
    {
        score = double.MaxValue;
        if (m.LoadingId < 0 && m.State is "toloader" or "loading" && Sites.FirstOrDefault(s => s.Id == -m.LoadingId) is Site cur && RigKind(m, cur)) { score = 0; return cur; }
        Site? best = null;
        foreach (Site s in Sites)
        {
            if (!RigKind(m, s) || Drills.Of(s) is not Drills.Drill d || Drills.Dry(s) && m.LoadKg <= 0) continue;
            double sc = All.Count(t => t != m && t.LoadingId == -s.Id && t.State is "toloader" or "loading") * 300 + (s.Origin - m.Pos).Length() - d.BinKg / 100;
            if (sc < score) { score = sc; best = s; }
        }
        return best;
    }

    /// <summary>Straight to a point, no planning (the last metres in line with a chute): true once there.</summary>
    private static bool Straight(Machine m, double3 to, double speed)
    {
        if (m.Goal is double3 g && Flat(g - to, m.Pos).Length() < 0.05) return false;
        if (Flat(to - m.Pos, m.Pos).Length() < 0.35) { m.Arrived = true; m.Goal = null; return true; }
        m.Goal = to; m.GoalSpeed = speed; m.Arrived = false;
        m.Path.Clear(); m.Path.Add(to); m.PathAt = 0;
        return false;
    }

    private static (double3 at, double run) RigSpot(Site s)
    {
        double2 l = Drills.IsT2(s) ? DrillLayout.T2Load : DrillLayout.T1Load;
        return (new double3(l.X, l.Y, 0), Drills.IsT2(s) ? 11.0 : 4.2);
    }

    private static void LoadAtRig(Machine m, Site rig, Celestial body, double dt)
    {
        Drills.Drill d = Drills.Of(rig)!;
        bool t2 = Drills.IsT2(rig);
        double cap = CapKgOf(m), speed = m.Kind == "hauler" ? HaulerSpeed : TruckSpeed;
        var (spot, run) = RigSpot(rig);
        double3 load = Ground(body, rig.ToCcf(spot)), line = Ground(body, rig.ToCcf(spot - new double3(0, run, 0)));
        string name = rig.Name.ToUpperInvariant();
        if (m.State != "loading" || m.LoadingId != -rig.Id)
        {
            m.State = "toloader";
            m.LoadingId = -rig.Id;
            if (!m.Lined)
            {
                // the first one there goes in; the others wait behind, one behind the other
                var others = All.Where(o => o != m && o.LoadingId == m.LoadingId && (o.State == "loading" || o.State == "toexit" || o.State == "toloader" && (o.Lined || o.Id < m.Id && Flat(o.Pos - line, line).Length() < Flat(m.Pos - line, line).Length() + 2))).ToList();
                bool taken = others.Count > 0;
                double3 at = taken ? Ground(body, rig.ToCcf(spot - new double3(0, run + (t2 ? 11 : 2.6) * others.Count, 0))) : line;
                m.Task = taken ? $"WAITING FOR {name}" : $"TO {name}";
                GoTo(m, at, speed);
                if (!m.Arrived || taken) return;
                if (!Face(m, rig.Fwd, dt)) return;
                m.Lined = true;
                m.Arrived = false;
            }
            m.Task = $"IN UNDER {name}'S CHUTE";
            if (!Straight(m, load, speed * 0.5) && !m.Arrived) return;
            m.State = "loading";
            m.Drilled = true;
            Log.Info($"Mining: {m.Name} under {rig.Name}'s chute");
            return;
        }
        m.Speed = 0;
        m.Drilled = true;
        double kg = Math.Min(Math.Min(d.BinKg, Drills.LoadKgS(t2) * dt), cap - m.LoadKg);
        if (kg > 0) Drills.LoadFrom(d, m, kg);
        m.Task = t2 ? $"LOADING UNDER {name} ({m.LoadKg / 1000:0.0} / {cap / 1000:0} t)" : $"LOADING UNDER {name} ({m.LoadKg:0} / {cap:0} kg)";
        bool full = m.LoadKg >= cap - (m.Kind == "hauler" ? 3 : 20);
        if (!full && !Drills.Dry(rig)) return;
        // full (or the drill is stopped and its bin empty): straight out ahead
        m.State = "toexit";
        m.Arrived = false; m.Goal = null;
    }

    /// <summary>Out from under the chute, straight ahead; then it thinks again.</summary>
    private static void Exit(Machine m)
    {
        Site? rig = Sites.FirstOrDefault(s => s.Id == -m.LoadingId);
        if (rig == null || BodyOf(m) is not Celestial body) { m.State = "idle"; m.LoadingId = 0; return; }
        var (spot, run) = RigSpot(rig);
        m.Task = $"OUT OF {rig.Name.ToUpperInvariant()}";
        if (!Straight(m, Ground(body, rig.ToCcf(spot + new double3(0, run, 0))), (m.Kind == "hauler" ? HaulerSpeed : TruckSpeed) * 0.7) && !m.Arrived) return;
        m.State = "idle";
        m.LoadingId = 0;
        m.Arrived = false;
    }
}
