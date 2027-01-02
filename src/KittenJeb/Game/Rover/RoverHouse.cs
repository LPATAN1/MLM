using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The rover as a house on wheels (user 01-01-2027: "que funcione como una casa, no que tenga tipo un dentro y fuera, sino como los habitats"). A kitten on foot goes up its steps, through the
/// open door, the lock and the hatch, and stands in the cabin as itself: with what it carries in its hands, its own eyes, its own keys. The floor, the walls and the steps are held here (as in
/// the HLS's decks, HlsDecks): the game's own boxes of the bodywork are solid all through. When the rover is to drive off, who stands sits down; who is played keeps its feet (RoverWalk), and
/// is itself again when it stops. Where one can stand comes out of the model (RoverGeo.Walk).
/// </summary>
internal static class RoverHouse
{
    public const double HalfDoor = 0.17, Sill = -2.415, StairEnd = -2.97, Ceiling = 1.78, StairPace = 0.42, InTop = 0.36;

    // ------------------------------------------------------------------ its shape (pure: bench ROVER=1)
    /// <summary>The height a kitten's feet stand at, at this place along it: the floor, the landing, then its steps down.</summary>
    public static double Ground(double y) => y >= Sill ? RoverGeo.Floor : y <= StairEnd ? 0 : RoverGeo.Floor * (y - StairEnd) / (Sill - StairEnd);

    /// <summary>door, hatch, steps: 0 shut .. 1 open.</summary>
    public static bool Free(double y, double z, double hatch, double door, double steps)
    {
        if (y >= RoverWalk.BackY) return RoverWalk.Free(y, z, hatch);
        return Math.Abs(z) <= HalfDoor && (y < Sill ? steps >= 0.98 : door > 0.9);
    }

    /// <summary>From one place towards another: as far as nothing is in the way, along it if it can. left: it has gone down its steps.</summary>
    public static (double y, double z, bool left) Go(double y, double z, double ty, double tz, double hatch, double door, double steps, double dt)
    {
        double dy = ty - y, dz = tz - z;
        if (y < Sill || y + dy < Sill && y < RoverWalk.BackY) { double lim = StairPace * Math.Max(dt, 1e-3) * 1.6; dy = Math.Clamp(dy, -lim, lim); }        // steep: a step at a time
        double len = Math.Sqrt(dy * dy + dz * dz); if (len < 1e-7) return (y, z, false);
        int n = Math.Max(1, (int)Math.Ceiling(len / 0.02)); dy /= n; dz /= n;
        for (int i = 0; i < n; i++)
        {
            if (y + dy <= StairEnd) return (StairEnd, z, true);
            if (Free(y + dy, z + dz, hatch, door, steps)) { y += dy; z += dz; continue; }
            bool a = Free(y + dy, z, hatch, door, steps) && Math.Abs(dy) > 1e-6, b = Free(y, z + dz, hatch, door, steps) && Math.Abs(dz) > 1e-6;
            if (a && (!b || Math.Abs(dy) >= Math.Abs(dz))) { y += dy; continue; }
            // straight at a door's edge a hand's width off its middle: it slips round it
            double best = 0; if (Math.Abs(dy) >= Math.Abs(dz) * 0.8) for (double k = 0.02; k <= 0.26 && best == 0; k += 0.02) foreach (double s in new[] { k, -k }) if (Free(y + Math.Sign(dy) * 0.03, z + s, hatch, door, steps) && Free(y, z + Math.Sign(s) * 0.012, hatch, door, steps)) { best = s; break; }
            if (best != 0) { z += Math.Sign(best) * Math.Min(0.012, Math.Abs(dy) * 0.8); continue; }
            if (b) { z += dz; continue; }
            break;
        }
        return (y, z, false);
    }

    /// <summary>Walking up to its steps (towards them, not past them): it is on them.</summary>
    public static bool Mounts(double feet, double y, double z, double vy, double vz, double steps) =>
        steps >= 0.98 && y > StairEnd - 0.12 && y < StairEnd + 0.22 && Math.Abs(z) < 0.40 && vy > 0.08 && vy > Math.Abs(vz) && Math.Abs(feet - Ground(y)) < 0.55;

    /// <summary>In its rooms, on its floor (after loading, or put there).</summary>
    public static bool Within(double feet, double y, double z) => y > -2.1 && y < 2.0 && Math.Abs(z) < 1.25 && feet > RoverGeo.Floor - 0.45 && feet < RoverGeo.Floor + 1.2;

    // ------------------------------------------------------------------ who is in
    internal sealed class Guest { public required Vehicle Host; public double Y, Z, Feet; public bool Auto, Helmet, Seen; public double Since; }
    private static readonly ConcurrentDictionary<string, Guest> In = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, (Vehicle host, double y, double z, double yaw, double until)> ToPlace = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string rover, double y, double z, double yaw)> Saved = new(StringComparer.Ordinal);
    private static double Wall => Environment.TickCount64 / 1000.0;
    private static double KH => Config.Current.Starship.HlsElevatorKittenHeight;

    private static KittenEva? Kitten(string id) { foreach (Vehicle v in Program.VehiclesInFrame) if (v is KittenEva k && k.Id == id) return k; return null; }

    public static Guest? Of(Vehicle? k) => k is KittenEva && In.TryGetValue(k.Id, out Guest? g) && !g.Host.IsDisposed ? g : null;
    public static Vehicle? HostOf(Vehicle? k) => Of(k)?.Host;
    /// <summary>With air round it and no helmet: the cabin, or the lock with its air in.</summary>
    public static bool Indoors(KittenEva k) => Of(k) is { Helmet: false };
    public static int Count(Vehicle v) => In.Values.Count(g => g.Host == v);
    public static IEnumerable<(string who, double y, double z)> On(Vehicle v) => In.Where(p => p.Value.Host == v).Select(p => (p.Key, p.Value.Y, p.Value.Z));
    public static bool InHatch(Vehicle v) => In.Values.Any(g => g.Host == v && RoverWalk.InDoorway(g.Y));
    public static bool OnPorch(Vehicle v) => In.Values.Any(g => g.Host == v && g.Y < RoverWalk.BackY - 0.02);

    /// <summary>This kitten, standing there (the rover's frame; yaw 0 ahead, + to its left), as soon as the physics has it.</summary>
    public static void Stand(string who, Vehicle host, double y, double z, double yaw)
    {
        ToPlace[who] = (host, y, z, yaw, Wall + 8);
        In[who] = new Guest { Host = host, Y = y, Z = z, Feet = RoverGeo.Floor, Since = Wall };
    }
    public static void Forget() { In.Clear(); ToPlace.Clear(); Saved.Clear(); _up = null; }

    // ------------------------------------------------------------------ the physics: every step, before and after
    private static bool _failed, _failedAfter;
    public static void Apply(Harmony h)
    {
        var m = AccessTools.Method(typeof(ConstraintSim), "Simulate");
        if (m == null) { Log.Warn("rover: the physics step was not found: one gets in with Y only"); return; }
        h.Patch(m, prefix: new HarmonyMethod(typeof(RoverHouse), nameof(Before)), postfix: new HarmonyMethod(typeof(RoverHouse), nameof(After)));
    }

    private static System.Numerics.Vector3 F(double3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static double3 D(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>Where a rover is in the physics' own frame: its body there, or (parked, not simulated) the ground it stands on.</summary>
    private readonly record struct Frame(Vehicle V, VehicleUpdateState? S, double3 P, doubleQuat Q, double3 Vel, double3 Spin)
    {
        public double3 ToLocal(double3 abs) => (abs - P).Transform(Q.Inverse()) + V.CenterOfMassAsmb;
        public double3 ToAbs(double3 l) => P + (l - V.CenterOfMassAsmb).Transform(Q);
        public double3 VelAt(double3 abs) => Vel + double3.Cross(Spin, abs - P);
    }
    private static List<Frame>? Frames(ConstraintSim cs)
    {
        List<Frame>? l = null;
        foreach (var kv in cs.HandleToState)
        {
            if (kv.Value.ReadOnlyVehicle is not Vehicle v || v is KittenEva || v.IsDisposed || !RoverOps.Is(v)) continue;
            var b = cs.Simulation.Bodies[kv.Key]; if (!b.Exists) continue;
            var q = b.Pose.Orientation;
            (l ??= new()).Add(new Frame(v, kv.Value, kv.Value.Origin.PositionBub + D(b.Pose.Position), new doubleQuat(q.X, q.Y, q.Z, q.W), D(b.Velocity.Linear), D(b.Velocity.Angular)));
        }
        return l;
    }

    private static void Before(ConstraintSim __instance)
    {
        if (_failed) return;
        try
        {
            var sim = __instance.Simulation; if (sim == null || Frames(__instance) is not { } rovers) return;
            double dt = __instance.SimStep.DeltaTime;
            foreach (var kv in __instance.HandleToState)
            {
                if (kv.Value.ReadOnlyVehicle is not KittenEva k || k.IsDisposed) continue;
                var kb = sim.Bodies[kv.Key]; if (!kb.Exists) continue;
                double3 abs = kv.Value.Origin.PositionBub + D(kb.Pose.Position);
                foreach (Frame r in rovers)
                {
                    if ((abs - r.P).LengthSquared() > 400 && !ToPlace.ContainsKey(k.Id)) continue;
                    RoverOps.State s = RoverOps.Of(r.V); double hatch = s.Clips["hatch"].T, door = s.Clips["door"].T, steps = s.Clips["steps"].T;
                    if (ToPlace.TryGetValue(k.Id, out var put))
                    {
                        if (put.host != r.V) { if (Wall > put.until) ToPlace.TryRemove(k.Id, out _); continue; }
                        ToPlace.TryRemove(k.Id, out _); Upright(kb, kv.Value, r, put.y, put.z, put.yaw);
                        In[k.Id] = new Guest { Host = r.V, Y = put.y, Z = put.z, Feet = RoverGeo.Floor, Since = Wall, Seen = true };
                        if (r.S != null) HlsDecks.SuppressHullContacts(kv.Value, r.S);
                        break;
                    }
                    double3 l = r.ToLocal(abs); double feet = l.X - KH;
                    double3 v = (D(kb.Velocity.Linear) - r.VelAt(abs)).Transform(r.Q.Inverse());
                    if (!In.TryGetValue(k.Id, out Guest? g) || g.Host != r.V)
                    {
                        bool up = Mounts(feet, l.Y, l.Z, v.Y, v.Z, steps);
                        if (!up && !Within(feet, l.Y, l.Z)) continue;
                        var (gy, gz) = up ? (Math.Max(l.Y, StairEnd + 0.01), Math.Clamp(l.Z, -HalfDoor, HalfDoor)) : (l.Y, l.Z);
                        if (!Free(gy, gz, hatch, door, steps)) { if (up) continue; (gy, gz) = RoverWalk.Nearest(gy, gz, hatch); }
                        In[k.Id] = g = new Guest { Host = r.V, Y = gy, Z = gz, Feet = Ground(gy), Since = Wall };
                        Log.Info(FormattableString.Invariant($"rover '{r.V.Id}': '{k.Id}' {(up ? "goes up its steps" : "is in it")} (y {gy:0.00} z {gz:0.00})"));
                    }
                    if (r.S != null) HlsDecks.SuppressHullContacts(kv.Value, r.S);
                    // ---- where it wants to be, and where it may
                    double ty = l.Y, tz = l.Z, jump = Math.Sqrt((ty - g.Y) * (ty - g.Y) + (tz - g.Z) * (tz - g.Z));
                    if (jump > 1.2) { ty = g.Y; tz = g.Z; }                                          // thrown (a long step, a shove): it stays where it was
                    double ny, nz; bool left = false;
                    if (!Free(g.Y, g.Z, hatch, door, steps) && g.Y >= RoverWalk.BackY)
                    {
                        // the hatch swings over where it stands: it steps aside
                        var (ay, az) = RoverWalk.Nearest(g.Y, g.Z, hatch); double ey = ay - g.Y, ez = az - g.Z, e = Math.Sqrt(ey * ey + ez * ez), q = Math.Min(1, 1.4 * dt / Math.Max(e, 1e-6)); ny = g.Y + ey * q; nz = g.Z + ez * q;
                    }
                    else (ny, nz, left) = Go(g.Y, g.Z, ty, tz, hatch, door, steps, dt);
                    if (left || ny < Sill && feet < Ground(ny) - 0.02 && __instance.BodyHasFreshTerrainContact.Contains(kv.Key.Value) && ny < StairEnd + 0.25 && v.Y < 0)
                    {
                        In.TryRemove(k.Id, out _); Log.Info($"rover '{r.V.Id}': '{k.Id}' goes down its steps");
                        break;
                    }
                    double floor = Ground(ny), nf = feet; bool stands = false;
                    if (nf < floor + (ny < Sill ? 0.06 : 0) ) { nf = floor; stands = true; }
                    if (nf > floor + Ceiling - 1.05 && ny > -2.1) nf = floor + Ceiling - 1.05;
                    g.Y = ny; g.Z = nz; g.Feet = nf; g.Seen = true;
                    if (Math.Abs(nf - feet) < 1e-5 && Math.Abs(ny - l.Y) < 1e-5 && Math.Abs(nz - l.Z) < 1e-5) break;
                    double3 at = r.ToAbs(new double3(nf + KH, ny, nz)); kb.Pose.Position = F(at - kv.Value.Origin.PositionBub);
                    // no speed on into what held it
                    double oy = ny - l.Y, oz = nz - l.Z, o = oy * oy + oz * oz, into = v.Y * oy + v.Z * oz; if (o > 1e-10 && into < 0) { v.Y -= into * oy / o; v.Z -= into * oz / o; }
                    if (stands && v.X < 0 || nf < feet && v.X > 0) v.X = 0;
                    kb.Velocity.Linear = F(r.VelAt(at) + v.Transform(r.Q)); kb.Awake = true;
                    break;
                }
            }
        }
        catch (Exception ex) { _failed = true; Log.Error("rover: walking in and out stopped", ex); }
    }

    /// <summary>On its feet at a place of its floor, facing that way, moving with it.</summary>
    private static void Upright(BepuPhysics.BodyReference kb, VehicleUpdateState ks, Frame r, double y, double z, double yaw)
    {
        double3 at = r.ToAbs(new double3(RoverGeo.Floor + KH, y, z)), up = new double3(1, 0, 0).Transform(r.Q), fwd = new double3(0, Math.Cos(yaw), Math.Sin(yaw)).Transform(r.Q);
        doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(fwd, double3.Cross(-up, fwd), -up);                   // a kitten's body: x where it looks, z to its feet
        kb.Pose.Position = F(at - ks.Origin.PositionBub); kb.Pose.Orientation = System.Numerics.Quaternion.Normalize(new System.Numerics.Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
        kb.Velocity.Linear = F(r.VelAt(at)); kb.Velocity.Angular = F(r.Spin); kb.Awake = true;
    }

    /// <summary>Who stands on its floor or its steps stands on ground as far as KSA's walking knows (as on the HLS's: HlsElevator).</summary>
    private static void After(ConstraintSim __instance)
    {
        if (_failed || _failedAfter || In.IsEmpty) return;
        try
        {
            var sim = __instance.Simulation; if (sim == null || Frames(__instance) is not { } rovers) return;
            foreach (var kv in __instance.HandleToState)
            {
                if (kv.Value.ReadOnlyVehicle is not KittenEva k || Of(k) is not Guest g || g.Feet > Ground(g.Y) + 0.30) continue;
                int i = rovers.FindIndex(x => x.V == g.Host); if (i < 0) continue;
                var mode = k.LocomotionState.Mode; double3 up = new double3(1, 0, 0).Transform(rovers[i].Q);
                if (mode is LocomotionMode.Tumbling or LocomotionMode.Rightening && !ToPlace.ContainsKey(k.Id))
                {
                    double3 f = new double3(1, 0, 0).Transform(k.Body2Cce).Transform(g.Host.Asmb2Cce.Inverse());
                    ToPlace[k.Id] = (g.Host, g.Y, g.Z, Math.Abs(f.Y) + Math.Abs(f.Z) < 0.1 ? 0 : Math.Atan2(f.Z, f.Y), Wall + 2);
                }
                if (g.Y < RoverWalk.BackY && ToPlace.ContainsKey(k.Id)) ToPlace.TryRemove(k.Id, out _);           // (on the steps KSA rights it itself)
                if (__instance.BodyHasFreshTerrainContact.Contains(kv.Key.Value)) continue;
                __instance.BodyHasFreshTerrainContact.Add(kv.Key.Value, __instance.BufferPool);
                kv.Value.TerrainContactNormalSumPhys = new float3((float)up.X, (float)up.Y, (float)up.Z); kv.Value.TerrainContactNormalCount = 1;
                ref readonly VehicleProperties props = ref kv.Value.GetReadOnlyProps();
                __instance.BodyTerrainAccumulatedImpulse[kv.Key] = props.TotalMass * (float)kv.Value.Disturbances[0].GravitationMagnitude * (float)__instance.SimStep.DeltaTime;
            }
        }
        catch (Exception ex) { _failedAfter = true; Log.Error("rover: standing on its floor failed", ex); }
    }

    // ------------------------------------------------------------------ every frame
    private static (string who, Vehicle v, double y, double z, double yaw, double until)? _up;
    private static string _auto = "";

    /// <summary>The way it looks, in the rover's frame.</summary>
    public static double Yaw(KittenEva k, Vehicle v)
    {
        double3 f = (HlsCrew.Looking && Program.ControlledVehicle == k ? Program.MainViewport.GetCamera().GetForwardEcl() : new double3(1, 0, 0).Transform(k.Body2Cce)).Transform(v.Asmb2Cce.Inverse());
        return Math.Abs(f.Y) + Math.Abs(f.Z) < 1e-3 ? 0 : Math.Atan2(f.Z, f.Y);
    }

    /// <summary>A seated kitten has got up and the rover stands: from here on it is itself on foot. False: KSA does not let it, it goes on as it was.</summary>
    public static bool Rises(Vehicle v, IVASeat seat, double y, double z, double yaw)
    {
        if (_failed || !RoverOps.Grounded(v) || _up != null) return false;
        string who = RoverCrew.Who(seat); _up = (who, v, y, z, yaw, Wall + 3);
        EvaRequest r = EVADoor.PerformEvaForSeat(v, seat);
        if (r == EvaRequest.Queued) return true;
        _up = null; Log.Info($"rover '{v.Id}': {who} stays as it is ({r})"); return false;
    }
    /// <summary>KSA has just made the kitten that got up (RoverCrew.SpawnPostfix): where it stands, or null when it was for the outside.</summary>
    public static (double y, double z, double yaw)? Risen(KittenEva k, Vehicle v)
    {
        if (_up is not var (who, host, y, z, yaw, until)) return null;
        _up = null; if (host != v || Wall > until) return null;
        Stand(k.Id, v, y, z, yaw); HlsCrew.Eyes(k, true); _auto = k.Id;
        return (y, z, yaw);
    }

    public static void Update()
    {
        double wall = Wall;
        if (_up is { } u && wall > u.until) _up = null;
        foreach (var (who, g) in In.ToArray())
        {
            if (g.Host.IsDisposed || !RoverOps.Grounded(g.Host)) { In.TryRemove(who, out _); continue; }
            if (Kitten(who) is not KittenEva k || k.IsDisposed) { if (wall - g.Since > 3) In.TryRemove(who, out _); continue; }
            if (Optimus.Is(k)) continue;
            RoverOps.State s = RoverOps.Of(g.Host);
            // its helmet: on while there is no air where it stands
            bool air = !RoverWalk.InLock(g.Y) || g.Y > RoverWalk.BackY - 0.05 && s.Air.Lock > 30 && s.Clips["door"].T <= 0; if (RoverOps.BatteryFraction(g.Host) <= 0 && s.Air.Lock < 30 && RoverWalk.InLock(g.Y)) air = false;
            if (g.Helmet == air || !HlsHelmet.HasHelmet(k) != air) { g.Helmet = !air; HlsHelmet.Wear(k, !air); }
        }
        // the view: in its rooms one looks through its eyes (from behind there is only the bodywork); out again, as it was
        if (Program.ControlledVehicle is KittenEva me)
        {
            bool inside = Of(me) is { } h && h.Y > -2.2;
            if (inside && _auto != me.Id) { _auto = me.Id; if (!HlsCrew.FirstPerson) { HlsCrew.Eyes(me, true); _turned = true; } }
            else if (Of(me) == null && _auto == me.Id) { _auto = ""; if (_turned && HlsCrew.FirstPerson) HlsCrew.Eyes(me, false); _turned = false; HlsHelmet.Wear(me, true); }
        }
        foreach (string gone in _were.Where(w => !In.ContainsKey(w)).ToList()) { _were.Remove(gone); if (Kitten(gone) is KittenEva k) HlsHelmet.Wear(k, true); }
        foreach (string w in In.Keys) _were.Add(w);
        if (Saved.Count > 0) Back();
    }
    private static bool _turned; private static readonly HashSet<string> _were = new(StringComparer.Ordinal);

    /// <summary>It is asked to drive: everybody who stands in it sits down first. What it waits for, or null.</summary>
    public static string? SitAll(Vehicle v)
    {
        var l = In.Where(p => p.Value.Host == v).ToList(); if (l.Count == 0) return null;
        if (HlsCrew.Sitting) return "its crew sits down";
        var (who, g) = l[0];
        if (Kitten(who) is not KittenEva k) return "its crew sits down";
        if (Optimus.Is(k)) return $"{who} stands in it";
        if (g.Y < RoverWalk.BackY) return $"{who} is on its steps";
        if (RoverWalk.InLock(g.Y) && RoverOps.Of(v).Air.Lock < 30) return $"{who} is in the airlock, without air";
        if (Sci.SciWorld.Held(k.Id) is { } t && !RoverStow.Stow(v, t)) return $"{who} has its hands full";
        var free = RoverCrew.Seats(v).Where(x => x.AssignedKittenHash == KeyHash.Zero).ToList(); if (free.Count == 0) return $"no seat for {who}";
        bool mine = Program.ControlledVehicle == k; IVASeat seat = free.OrderBy(x => (x.PositionAsmb - new double3(x.PositionAsmb.X, g.Y, g.Z)).Length()).First();
        if (mine) RoverWalk.Goes(k.Id, v, g.Y, g.Z, Yaw(k, v), null);                       // it stays on its feet, as somebody of the crew that walks about
        HlsCrew.SitNext(k, v, seat); return "its crew sits down";
    }

    // ------------------------------------------------------------------ keys
    /// <summary>Y of a kitten in it: to the seat it looks at.</summary>
    public static bool YKey(KittenEva k)
    {
        if (Of(k) is not Guest g || Optimus.Is(k)) return false;
        if (Seat(k, g) is not IVASeat seat) { if (g.Y > RoverGeo.Bulk) UI.MainWindow.Notify("Look at a free seat or a bed close by, and press Y"); return true; }
        if (Sci.SciWorld.Held(k.Id) is { } t) { UI.MainWindow.Notify($"Put the {Sci.SciCatalog.Of(t.K).Name.ToLowerInvariant()} down in the airlock first"); return true; }
        RoverWalk.Goes(k.Id, g.Host, g.Y, g.Z, Yaw(k, g.Host), seat); HlsCrew.SitNext(k, g.Host, seat);
        return true;
    }
    private static IVASeat? Seat(KittenEva k, Guest g)
    {
        if (RoverWalk.InLock(g.Y)) return null;
        var free = RoverCrew.Seats(g.Host).Where(x => x.AssignedKittenHash == KeyHash.Zero).ToList(); int i = RoverWalk.Pick(g.Y, g.Z, Yaw(k, g.Host), free.Select(x => x.PositionAsmb).ToList()); return i < 0 ? null : free[i];
    }

    /// <summary>Which door F is for, from there and looking that way: the hatch, the one outside, or none.</summary>
    public static string DoorFor(double y, double yaw) => RoverWalk.InLock(y) ? Math.Cos(yaw) >= 0 ? "hatch" : "door" : y < RoverGeo.Bulk + 1.3 ? "hatch" : "";

    /// <summary>The player's kitten in it: F, and the line of keys. True when there was something to say.</summary>
    public static bool Keys(KittenEva k)
    {
        if (Of(k) is not Guest g || Optimus.Is(k)) return false;
        RoverOps.State s = RoverOps.Of(g.Host); double yaw = Yaw(k, g.Host); string door = DoorFor(g.Y, yaw), line = "";
        if (door != "" && !ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F, false)) { if (door == "hatch") RoverWalk.Hatch(g.Host, !s.Clips["hatch"].Out); else if (s.Clips["door"].Out) RoverCrew.Close(s); else RoverCrew.Open(s); }
        var c = s.Clips[door == "" ? "hatch" : door]; bool working = c.Out && c.T <= 0;
        if (door == "hatch") line = working ? $"Filling the airlock: {RoverLock.Kpa(s.Air.Lock)}" : c.Out ? "F  close the inner hatch" : RoverWalk.InLock(g.Y) ? "F  fill the lock and open the inner hatch" : "F  open the inner hatch";
        if (door == "door") line = working ? s.Air.DoorSafe ? "The steps are coming down" : $"Emptying the airlock: {RoverLock.Kpa(s.Air.Lock)}" : c.Out ? "F  close the door" : "F  empty the lock and open the door";
        if (Seat(k, g) is IVASeat to) line += (line == "" ? "" : "     ") + $"Y  {(RoverCrew.KeyOf(to).StartsWith("bed", StringComparison.Ordinal) ? "lie down" : "sit")}: {RoverCrew.NameOf(RoverCrew.KeyOf(to))}";
        RoverCrew.Line(line);
        return true;
    }

    // ------------------------------------------------------------------ saved with the game
    public static List<string> Save(Vehicle v) => In.Where(p => p.Value.Host == v && p.Value.Y > RoverWalk.BackY).Select(p => FormattableString.Invariant($"{p.Value.Y:0.000};{p.Value.Z:0.000};{p.Key}")).ToList();
    public static void Load(Vehicle v, List<string>? l)
    {
        foreach (string row in l ?? new())
        {
            string[] q = row.Split(';', 3); if (q.Length == 3 && double.TryParse(q[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double y) && double.TryParse(q[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double z)) Saved[q[2]] = (v.Id, y, z, 0);
        }
        _backBy = Wall + 20;
    }
    private static double _backBy;
    private static void Back()
    {
        foreach (var (who, at) in Saved.ToList())
            if (RoverOps.All().FirstOrDefault(r => r.Id == at.rover) is Vehicle v && Kitten(who) != null) { Saved.Remove(who); double hatch = RoverOps.Of(v).Clips["hatch"].T; var (y, z) = RoverWalk.Free(at.y, at.z, hatch) ? (at.y, at.z) : RoverWalk.Nearest(at.y, at.z, hatch); Stand(who, v, y, z, at.yaw); Log.Info($"rover '{v.Id}': '{who}' stands in it, as saved"); }
        if (Wall > _backBy) Saved.Clear();
    }
}
