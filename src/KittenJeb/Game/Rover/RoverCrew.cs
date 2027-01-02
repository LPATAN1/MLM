using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// Who is in the rover. Y from a seat: its steps come down, its door opens and the kitten is standing on the ground behind it. Y beside its door: the same the other way round. Inside, the
/// CABIN page moves a kitten from one seat to another, or to bed.
/// </summary>
internal static class RoverCrew
{
    public static readonly string[] Order = { "drive", "navigate", "table", "bench", "bedL1", "bedR1", "bedL2", "bedR2" };
    public static string NameOf(string key) => key switch { "drive" => "Driver", "navigate" => "Navigator", "table" => "Table", "bench" => "Science bench", "bedL1" => "Left bunk, low", "bedL2" => "Left bunk, high", "bedR1" => "Right bunk, low", "bedR2" => "Right bunk, high", _ => key };
    public static string KeyOf(IVASeat s) { string id = s.TemplateId ?? ""; int k = id.IndexOf("Seat_", StringComparison.Ordinal); return k < 0 ? id : id[(k + 5)..]; }

    public static List<IVASeat> Seats(Vehicle v)
    {
        var l = new List<IVASeat>();
        foreach (IVASeat s in v.Parts.Modules.Get<IVASeat>()) if ((s.TemplateId ?? "").StartsWith("KJ_ROVER_Seat_", StringComparison.Ordinal)) l.Add(s);
        return l.OrderBy(s => Array.IndexOf(Order, KeyOf(s))).ToList();
    }
    public static string Who(IVASeat s) => s.AssignedKittenHash == KeyHash.Zero ? "" : Universe.KittenRoster.Find(s.AssignedKittenHash)?.Name ?? "?";
    public static IVASeat? Seat(Vehicle v, string key) => Seats(v).FirstOrDefault(s => KeyOf(s) == key);

    public static void Apply(Harmony h)
    {
        var spawn = AccessTools.Method(typeof(EVADoor), nameof(EVADoor.SpawnEva));
        if (spawn != null) h.Patch(spawn, postfix: new HarmonyMethod(typeof(RoverCrew), nameof(SpawnPostfix)));
        else Log.Warn("rover: EVADoor.SpawnEva not found: kittens come out on its roof");
        RoverLamps.Apply(h); RoverWalk.Apply(h); RoverHouse.Apply(h);
    }

    // ------------------------------------------------------------------ from seat to seat
    /// <summary>To a free seat, or changing places with who sits there. The view goes with the kitten it looks through.</summary>
    public static void Swap(IVASeat from, IVASeat to)
    {
        if (from == to || from.AssignedKittenHash == KeyHash.Zero) return;
        RoverWalk.End(from); RoverWalk.End(to);
        (from.AssignedKittenHash, to.AssignedKittenHash) = (to.AssignedKittenHash, from.AssignedKittenHash);
        try { if (Program.MainViewport is { Mode: CameraMode.IVA } vp && vp.IvaController.Seat == from) vp.IvaController.Seat = to; } catch (Exception ex) { Log.Debug($"rover seat view: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ out
    /// <summary>Y in the rover: the kitten whose eyes are used, else the first one.</summary>
    public static void GetOut(Vehicle v, IVASeat? seat = null)
    {
        RoverOps.State s = RoverOps.Of(v);
        if (!RoverOps.Grounded(v) || s.Drive.Busy) { UI.MainWindow.Notify("Stop the rover first"); return; }
        try { if (seat == null && Program.MainViewport is { Mode: CameraMode.IVA } vp && vp.IvaController.Seat is IVASeat now && now.AssignedKittenHash != KeyHash.Zero) seat = now; } catch { }
        seat ??= Seats(v).FirstOrDefault(x => x.AssignedKittenHash != KeyHash.Zero);
        if (seat == null) { UI.MainWindow.Notify("Nobody aboard"); return; }
        s.Exit = Who(seat); s.AskedAt = Environment.TickCount64 / 1000.0;
        Open(s);
    }

    public static void Open(RoverOps.State s) { s.Clips["hatch"].Out = false; s.Clips["steps"].Out = s.Clips["door"].Out = true; }
    public static void Close(RoverOps.State s) { s.Clips["door"].Out = s.Clips["steps"].Out = false; }
    public static bool IsOpen(RoverOps.State s) => s.Clips["door"].T >= 1;

    public static void Step(Vehicle v, RoverOps.State s)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (s.Exit is string who)
        {
            if (!s.Clips["door"].Out || wall - s.AskedAt > 60) { s.Exit = null; return; }
            if (!IsOpen(s)) return;
            s.Exit = null;
            IVASeat? seat = Seats(v).FirstOrDefault(x => Who(x) == who);
            if (seat == null) return;
            EvaRequest r = EVADoor.PerformEvaForSeat(v, seat);
            if (r != EvaRequest.Queued) UI.MainWindow.Notify($"{who} cannot go out now ({r})");
            Log.Info($"rover '{v.Id}': {who} goes out: {r}");
        }
    }

    /// <summary>Where a kitten stands behind it: past the steps.</summary>
    public static readonly double3 Foot = new(0, -3.75, 0), DoorStep = new(0.9, -2.7, 0);

    /// <summary>KSA leaves who comes out by the middle of the rover: on the ground behind its steps instead, on its feet, looking away from it.</summary>
    private static void SpawnPostfix(Vehicle vehicle)
    {
        try
        {
            if (!RoverOps.Is(vehicle) || Program.ControlledVehicle is not KittenEva k || vehicle.Parent is not Celestial body || !RoverOps.Grounded(vehicle)) return;
            if (RoverHouse.Risen(k, vehicle) is var (iy, iz, iyaw)) { Put(vehicle, body, k, RoverOps.PointCcf(vehicle, new double3(RoverGeo.Floor + Config.Current.Starship.HlsElevatorKittenHeight, iy, iz)), new double3(0, Math.Cos(iyaw), Math.Sin(iyaw))); return; }
            int others = 0; double3 p = RoverOps.PointCcf(vehicle, Foot);
            foreach (Vehicle o in Program.VehiclesInFrame) if (o is KittenEva && o != k && !o.IsDisposed && o.Parent == body && (StarAnt.CcfOf(o) - p).Length() < 0.8) others++;
            if (others > 0) p = RoverOps.PointCcf(vehicle, Foot + new double3(0, -0.5 * ((others + 1) / 2), others % 2 == 0 ? 0.9 : -0.9));
            double3 up = double3.Normalize(p); Put(vehicle, body, k, up * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(up, true) + Config.Current.Starship.HlsElevatorKittenHeight + 0.04), new double3(0, -1, 0));
            Log.Info($"rover '{vehicle.Id}': '{k.Id}' stands behind its steps");
        }
        catch (Exception ex) { Log.Error("rover: placing who came out failed", ex); }
    }

    /// <summary>A kitten's body at this point of the world, upright, looking that way of the rover.</summary>
    private static void Put(Vehicle vehicle, Celestial body, KittenEva k, double3 at, double3 look)
    {
        double3 up = double3.Normalize(at), fwd = look.Transform(RoverOps.Body2Ccf(vehicle)); fwd = double3.Normalize(fwd - up * double3.Dot(fwd, up));
        doubleQuat toCci = doubleQuat.Concatenate(body.GetCcf2Cce(), body.GetCci2Cce().Inverse());
        double3 cci = at.Transform(toCci), vel = double3.Cross(((IParentBody)body).GetAngularVelocityCci(), cci);
        // a kitten's body: x where it looks, z to its feet
        doubleQuat ccf = KittenJeb.Modules.DockJets.FromAxes(fwd, double3.Cross(-up, fwd), -up);
        k.Teleport(Orbit.CreateFromStateCci(vehicle.Parent, vehicle.Orbit.StateVectors.StateTime, cci, vel, vehicle.OrbitColor), doubleQuat.Concatenate(ccf, body.GetCcf2Cce()), double3.Zero);
        k.UpdatePerFrameData();
    }

    // ------------------------------------------------------------------ in
    private static Vehicle? _near; private static double _askedIn;
    public static Vehicle? Near(KittenEva k)
    {
        if (k.Parent is not Celestial) return null;
        double3 me = StarAnt.CcfOf(k); Vehicle? best = null; double bd = 2.4;
        foreach (Vehicle v in Program.VehiclesInFrame)
        {
            if (v.IsDisposed || v.Parent != k.Parent || !RoverOps.Is(v)) continue;
            double d = Math.Min((RoverOps.PointCcf(v, DoorStep) - me).Length(), (RoverOps.PointCcf(v, Foot) - me).Length());
            if (d < bd) { bd = d; best = v; }
        }
        return best;
    }

    /// <summary>The rover whose crew is seen through its windows by a kitten outside (KSA draws only the controlled craft's).</summary>
    public static Vehicle? Seen(KittenEva k)
    {
        Vehicle? best = null; double bd = 45; double3 me = k.GetPositionEcl();
        foreach (Vehicle v in Program.VehiclesInFrame) { if (v.IsDisposed || v == k || !RoverOps.Is(v)) continue; double d = (v.GetPositionEcl() - me).Length(); if (d < bd) { bd = d; best = v; } }
        return best;
    }

    /// <summary>Y of a kitten on foot: true if it was for the rover.</summary>
    public static bool YKey(KittenEva k)
    {
        if (Optimus.Is(k)) return false;
        if (RoverHouse.YKey(k)) return true;
        if (Near(k) is not Vehicle v) return false;
        RoverOps.State s = RoverOps.Of(v);
        if (!s.Clips["door"].Out) { Open(s); return true; }                                                     // it opens; going in is walking up its steps
        if (Seats(v).All(x => x.AssignedKittenHash != KeyHash.Zero)) { UI.MainWindow.Notify("The rover is full"); return true; }
        if (Sci.SciWorld.Held(k.Id) is Sci.Thing t) { UI.MainWindow.Notify($"Put the {Sci.SciCatalog.Of(t.K).Name.ToLowerInvariant()} in one of its lockers first"); return true; }
        s.Enter = k.Id; s.AskedAt = Environment.TickCount64 / 1000.0; Open(s);
        return true;
    }

    /// <summary>The line of keys for a kitten beside it, and who waits for its door.</summary>
    public static void Kitten()
    {
        if (Program.ControlledVehicle is not KittenEva k) { _near = null; return; }
        if (RoverHouse.Keys(k)) return;
        _near = Near(k);
        if (_near is not Vehicle v) return;
        RoverOps.State s = RoverOps.Of(v); double wall = Environment.TickCount64 / 1000.0;
        if (s.Enter == k.Id)
        {
            if (!s.Clips["door"].Out || wall - s.AskedAt > 60) s.Enter = null;
            else if (IsOpen(s) && Seats(v).FirstOrDefault(x => x.AssignedKittenHash == KeyHash.Zero) is IVASeat free) { s.Enter = null; HlsCrew.SitNext(k, v, free); _askedIn = wall; }
        }
        if (wall - _askedIn < 2) return;
        bool coming = s.Clips["door"].Out && !IsOpen(s);
        if (!ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F, false)) { if (s.Clips["door"].Out) Close(s); else Open(s); }
        Line(coming ? s.Air.DoorSafe ? "The door is opening ..." : $"Emptying the airlock: {RoverLock.Kpa(s.Air.Lock)}" : IsOpen(s) ? "Walk up the steps to go in     Y  straight to a seat     F  close the door" : "F  open the door");
    }

    /// <summary>A line of keys at the foot of the picture.</summary>
    public static void Line(string line)
    {
        if (line == "" || UI.Gui.Hidden) return;
        try
        {
            IGameViewport vp = Program.MainViewport; ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            float w = ImGui.CalcTextSize(line).X + 28; float2 a = vp.Position + new float2(vp.Size.X / 2 - w / 2, vp.Size.Y * 0.80f);
            dl.AddRectFilled(a, a + new float2(w, 30), new ImColor8(10, 15, 24, 215), 6); dl.AddText(a + new float2(14, 7), new ImColor8(235, 240, 246, 255), line);
        }
        catch { }
    }
}
