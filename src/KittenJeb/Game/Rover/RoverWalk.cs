using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.GlfwApi;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Rover;

/// <summary>
/// On foot inside the rover (user 01-01-2027: "lo que quiero es moverme por dentro del rover"). Y from a seat: the kitten gets up and walks where the mouse looks, with the rover standing or on
/// the move; Y by a free seat sits it there; at the back is the airlock, with its two doors and their touch panels. For the game it is still in its seat (its air, its save, its weight): only the
/// seat's place is moved with it, and a standing kitten is drawn instead of the seated one. Where it can go comes out of the model itself (RoverGeo.Walk, tools/rover/walk.py).
/// </summary>
internal static class RoverWalk
{
    public const double EyeUp = 0.76, BodyUp = 0.41, Pace = 1.15, Stroll = 0.95, HalfWidth = 0.165, BackY = -1.84, LeafZ = 0.37, RiseS = 0.55, Reach = 1.05;

    internal sealed class Walker
    {
        public required IVASeat Seat; public KeyHash Who; public double3 At0, F0, U0;      // the seat as it is for who sits in it
        public double Y, Z, Yaw, Speed, Bob, Rise;                                           // Yaw: 0 ahead, + to its left
        public List<(double y, double z)>? Path; public IVASeat? To; public bool Sitting; public double Stuck; public long AskAgain;
        public KittenRenderable? Body; public bool Helmet;
    }
    private static readonly Dictionary<IVASeat, Walker> All = new(ReferenceEqualityComparer.Instance);
    public static Walker? Of(IVASeat s) => All.GetValueOrDefault(s);
    public static bool Any => All.Count > 0;
    private static (string who, Vehicle host, double at, double y, double z, double yaw, IVASeat? to)? _goes;
    private static bool _failed;

    // ------------------------------------------------------------------ where one can stand (pure: bench ROVER=1)
    private static bool Cell(int iy, int iz) => iy >= 0 && iy < RoverGeo.Walk.Length && iz >= 0 && iz < RoverGeo.Walk[iy].Length && RoverGeo.Walk[iy][iz] == '.';
    private static (int iy, int iz) CellOf(double y, double z) => ((int)Math.Floor((y - RoverGeo.WalkY0) / RoverGeo.WalkCell), (int)Math.Floor((z - RoverGeo.WalkZ0) / RoverGeo.WalkCell));
    public static bool InLock(double y) => y < RoverGeo.Bulk;
    public static bool InDoorway(double y) => Math.Abs(y - RoverGeo.Bulk) < 0.05 + HalfWidth;

    /// <summary>hatch: 0 shut .. 1 open (it swings into the lock and stands along its left side).</summary>
    public static bool Free(double y, double z, double hatch)
    {
        var (iy, iz) = CellOf(y, z);
        if (y < BackY || !Cell(iy, iz)) return false;
        if (InDoorway(y) && hatch < 0.9) return false;
        return !(y < RoverGeo.Bulk && hatch > 0.02 && z > LeafZ - 0.06 - HalfWidth);
    }

    /// <summary>A step: straight if it can, else along what is in the way, else round its corner.</summary>
    public static (double y, double z) Go(double y, double z, double dy, double dz, double hatch)
    {
        double len = Math.Sqrt(dy * dy + dz * dz); int n = Math.Max(1, (int)Math.Ceiling(len / 0.02)); dy /= n; dz /= n; double one = len / n;
        for (int i = 0; i < n; i++)
        {
            if (Free(y + dy, z + dz, hatch)) { y += dy; z += dz; continue; }
            bool a = Math.Abs(dy) > one * 0.25 && Free(y + dy, z, hatch), b = Math.Abs(dz) > one * 0.25 && Free(y, z + dz, hatch);
            if (a && (!b || Math.Abs(dy) >= Math.Abs(dz))) { y += dy; continue; }
            if (b) { z += dz; continue; }
            // a door's edge or a seat's corner a hand's width off its way: it slips round it
            bool along = Math.Abs(dy) >= Math.Abs(dz); double best = 0;
            for (double k = 0.02; k <= 0.20 && best == 0; k += 0.02) foreach (double s in new[] { k, -k }) if (along ? Free(y + Math.Sign(dy) * 0.03, z + s, hatch) && Free(y, z + Math.Sign(s) * one, hatch) : Free(y + s, z + Math.Sign(dz) * 0.03, hatch) && Free(y + Math.Sign(s) * one, z, hatch)) { best = s; break; }
            if (best == 0) break;
            if (along) z += Math.Sign(best) * one * 0.7; else y += Math.Sign(best) * one * 0.7;
        }
        return (y, z);
    }

    /// <summary>The free place nearest to a point.</summary>
    public static (double y, double z) Nearest(double y, double z, double hatch, bool cabin = false)
    {
        double bd = double.MaxValue; (double, double) best = (-0.4, 0);
        for (int i = 0; i < RoverGeo.Walk.Length; i++) for (int j = 0; j < RoverGeo.Walk[i].Length; j++)
        {
            if (!Cell(i, j)) continue;
            double a = RoverGeo.WalkY0 + (i + 0.5) * RoverGeo.WalkCell, b = RoverGeo.WalkZ0 + (j + 0.5) * RoverGeo.WalkCell, d = (a - y) * (a - y) + (b - z) * (b - z);
            if (d < bd && (!cabin || !InLock(a)) && Free(a, b, hatch)) { bd = d; best = (a, b); }
        }
        return best;
    }

    /// <summary>The way from one place to another, the hatch taken as open: a few corners, or null.</summary>
    public static List<(double y, double z)>? Way((double y, double z) from, (double y, double z) to)
    {
        int ny = RoverGeo.Walk.Length, nz = RoverGeo.Walk[0].Length; var (sy, sz) = CellOf(from.y, from.z); var (ty, tz) = CellOf(to.y, to.z);
        if (!Cell(sy, sz) || !Cell(ty, tz)) return null;
        var prev = new int[ny * nz]; Array.Fill(prev, -2); var q = new Queue<int>(); q.Enqueue(ty * nz + tz); prev[ty * nz + tz] = -1;
        double C(int i, int o) => o + (i + 0.5) * RoverGeo.WalkCell;
        while (q.Count > 0 && prev[sy * nz + sz] == -2)
        {
            int c = q.Dequeue(), y = c / nz, z = c % nz;
            foreach (var (a, b) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1) })
            {
                int y2 = y + a, z2 = z + b, k = y2 * nz + z2;
                if (!Cell(y2, z2) || prev[k] != -2 || a != 0 && b != 0 && !(Cell(y, z2) && Cell(y2, z)) || !Free(RoverGeo.WalkY0 + (y2 + 0.5) * RoverGeo.WalkCell, RoverGeo.WalkZ0 + (z2 + 0.5) * RoverGeo.WalkCell, 1)) continue;
                prev[k] = c; q.Enqueue(k);
            }
        }
        if (prev[sy * nz + sz] == -2) return null;
        var all = new List<(double y, double z)>(); for (int c = sy * nz + sz; c >= 0; c = prev[c]) all.Add((RoverGeo.WalkY0 + (c / nz + 0.5) * RoverGeo.WalkCell, RoverGeo.WalkZ0 + (c % nz + 0.5) * RoverGeo.WalkCell));
        // straight on as far as it is free
        var way = new List<(double, double)>(); int at = 0;
        while (at < all.Count - 1) { int k = all.Count - 1; while (k > at + 1 && !Clear(all[at], all[k])) k--; way.Add(all[k]); at = k; }
        if (way.Count == 0) way.Add(all[^1]);
        return way;
    }
    private static bool Clear((double y, double z) a, (double y, double z) b)
    {
        int n = Math.Max(2, (int)(Math.Sqrt((a.y - b.y) * (a.y - b.y) + (a.z - b.z) * (a.z - b.z)) / 0.02));
        for (int i = 0; i <= n; i++) if (!Free(a.y + (b.y - a.y) * i / n, a.z + (b.z - a.z) * i / n, 1)) return false;
        return true;
    }

    /// <summary>Where one stands to sit in a seat.</summary>
    public static (double y, double z) Beside(double3 seat) => Nearest(seat.Y, seat.Z, 0, cabin: true);

    /// <summary>Of these seats, the one that is looked at from here, in reach.</summary>
    internal static int Pick(double y, double z, double yaw, IReadOnlyList<double3> seats)
    {
        int best = -1; double bs = 0.25;
        for (int i = 0; i < seats.Count; i++)
        {
            double dy = seats[i].Y - y, dz = seats[i].Z - z, d = Math.Sqrt(dy * dy + dz * dz); if (d > Reach) continue;
            double c = d < 0.05 ? 1 : (dy * Math.Cos(yaw) + dz * Math.Sin(yaw)) / d, score = c + (1 - d / Reach) * 0.5; if (score > bs) { bs = score; best = i; }
        }
        return best;
    }

    // ------------------------------------------------------------------ up, and down again
    private static double StandX => RoverGeo.Floor + EyeUp;
    public static Walker Start(IVASeat seat, (double y, double z)? at = null, double yaw = 0)
    {
        if (All.TryGetValue(seat, out Walker? was)) return was;
        double3 p = seat.PositionAsmb, f = seat.ForwardAxisAsmb; var (y, z) = at ?? Beside(p);
        var w = new Walker { Seat = seat, Who = seat.AssignedKittenHash, At0 = p, F0 = f, U0 = seat.UpAxisAsmb, Y = y, Z = z, Yaw = at != null ? yaw : Math.Abs(f.X) > 0.7 ? 0 : Math.Atan2(f.Z, f.Y), Rise = at != null ? 1 : 0 };
        All[seat] = w; Place(w);
        return w;
    }

    /// <summary>The seat is a seat again.</summary>
    public static void End(IVASeat seat)
    {
        if (!All.Remove(seat, out Walker? w)) return;
        seat.PositionAsmb = w.At0; seat.ForwardAxisAsmb = w.F0; seat.UpAxisAsmb = w.U0;
        try { w.Body?.Dispose(); } catch (Exception ex) { Log.Debug($"rover walker: {ex.Message}"); }
    }
    public static void EndAll() { foreach (IVASeat s in All.Keys.ToList()) End(s); _goes = null; }

    private static double3 SeatAt(IVASeat s) => All.TryGetValue(s, out Walker? w) ? w.At0 : s.PositionAsmb;

    private static void Place(Walker w)
    {
        double k = Math.Clamp(w.Rise, 0, 1); k = k * k * (3 - 2 * k);
        IVASeat to = w.Sitting && w.To != null ? w.To : w.Seat; double3 sat = SeatAt(to);
        double3 stand = new(StandX + Math.Abs(Math.Sin(w.Bob)) * 0.022 * Math.Min(1, w.Speed), w.Y, w.Z);
        w.Seat.PositionAsmb = sat + (stand - sat) * k; w.Seat.ForwardAxisAsmb = new double3(0, Math.Cos(w.Yaw), Math.Sin(w.Yaw)); w.Seat.UpAxisAsmb = new double3(1, 0, 0);
    }

    private static void Sit(Walker w, IVASeat to) { w.Path = null; w.To = to; w.Sitting = true; w.Speed = 0; }

    private static void Settle(Vehicle v, Walker w)
    {
        IVASeat from = w.Seat, to = w.To ?? w.Seat; bool mine = Player(v) == w; End(from);
        if (to != from && to.AssignedKittenHash == KeyHash.Zero) RoverCrew.Swap(from, to); else to = from;
        if (mine) Face(v, to, to.ForwardAxisAsmb, to.UpAxisAsmb);
        Log.Info($"rover '{v.Id}': {RoverCrew.Who(to)} sits down: {RoverCrew.KeyOf(to)}");
    }

    /// <summary>The seat view, from this kitten, looking that way.</summary>
    private static void Face(Vehicle v, IVASeat seat, double3 ahead, double3 up)
    {
        try
        {
            IGameViewport vp = Program.MainViewport;
            if (vp.Mode != CameraMode.IVA) vp.SetCameraMode(CameraMode.IVA);
            if (vp.Mode != CameraMode.IVA) return;
            vp.IvaController.Seat = seat; doubleQuat q = v.Asmb2Cce;
            vp.IvaController.Camera.LocalRotation = Camera.LookAtRotation(ahead.Transform(q), up.Transform(q)); vp.IvaController.SwitchThisFrame = true;
        }
        catch (Exception ex) { Log.Debug($"rover view: {ex.Message}"); }
    }

    /// <summary>The kitten whose eyes are used and that is on its feet in this rover.</summary>
    public static Walker? Player(Vehicle v)
    {
        if (All.Count == 0) return null;
        try { return Program.ControlledVehicle == v && Program.MainViewport is { Mode: CameraMode.IVA } vp && vp.IvaController.Seat is IVASeat s && All.TryGetValue(s, out Walker? w) && s.Parent?.Tree?.OwningVehicle == v ? w : null; }
        catch { return null; }
    }

    /// <summary>Y with this rover controlled: true when it was for somebody inside.</summary>
    public static bool YKey(Vehicle v)
    {
        try
        {
            if (Program.MainViewport is not { Mode: CameraMode.IVA } vp || vp.IvaController.Seat is not IVASeat seat || seat.AssignedKittenHash == KeyHash.Zero) return false;
            if (Player(v) is not Walker w)
            {
                Start(seat); Log.Info($"rover '{v.Id}': {RoverCrew.Who(seat)} gets up from {RoverCrew.KeyOf(seat)}");
                return true;
            }
            if (w.Sitting) return true;
            if (InLock(w.Y)) { RoverCrew.GetOut(v, seat); return true; }
            if (Offer(v, w) is IVASeat to) Sit(w, to); else UI.MainWindow.Notify("Go to a free seat to sit, or to the airlock at the back to go out");
            return true;
        }
        catch (Exception ex) { Log.Error("rover: getting up failed", ex); return true; }
    }

    private static IVASeat? Offer(Vehicle v, Walker w)
    {
        var free = RoverCrew.Seats(v).Where(s => s == w.Seat || s.AssignedKittenHash == KeyHash.Zero && !All.Values.Any(o => o != w && o.To == s)).ToList();
        int i = InLock(w.Y) ? -1 : Pick(w.Y, w.Z, w.Yaw, free.Select(SeatAt).ToList()); return i < 0 ? null : free[i];
    }

    /// <summary>CABIN page: this one walks over there by itself. False: it cannot (then it just changes places).</summary>
    public static bool Send(Vehicle v, IVASeat from, IVASeat to)
    {
        if (to.AssignedKittenHash != KeyHash.Zero && to != from || from.AssignedKittenHash == KeyHash.Zero || _failed) return false;
        Walker w = Start(from); w.Sitting = false; var (y, z) = Beside(SeatAt(to));
        if (Way((w.Y, w.Z), (y, z)) is not { } way) { End(from); return false; }
        w.To = to; w.Path = way; w.Stuck = 0;
        if (InLock(w.Y)) Hatch(v, true);
        return true;
    }

    /// <summary>A kitten that was in it on foot becomes one of its crew, where it stands: on its way down to a seat, or (null) on its feet while the rover drives.</summary>
    public static void Goes(string who, Vehicle host, double y, double z, double yaw, IVASeat? to) => _goes = (who, host, Environment.TickCount64 / 1000.0, y, z, yaw, to);

    /// <summary>The inner door, by its handle, its panel or a page.</summary>
    public static void Hatch(Vehicle v, bool open)
    {
        RoverOps.State s = RoverOps.Of(v);
        if (!open) { s.Clips["hatch"].Out = false; return; }
        if (s.Clips["door"].Out || s.Clips["door"].T > 0) { s.Clips["door"].Out = false; s.Clips["steps"].Out = false; }
        s.Air.Full = true; s.Clips["hatch"].Out = true;
    }

    // ------------------------------------------------------------------ every frame
    public static void Step(Vehicle v, RoverOps.State s, double dt)
    {
        if (_goes is var (who, host, at, gy, gz, gyaw, seat) && host == v)
        {
            if (Environment.TickCount64 / 1000.0 - at > 5) _goes = null;
            else if (RoverCrew.Seats(v).FirstOrDefault(x => RoverCrew.Who(x) == who) is IVASeat mine)
            {
                _goes = null; Walker w = Start(mine, (gy, gz), gyaw); Face(v, mine, new double3(0, Math.Cos(gyaw), Math.Sin(gyaw)), new double3(1, 0, 0));
                if (seat != null) Sit(w, seat);
            }
        }
        s.InDoorway = RoverHouse.InHatch(v); s.InPorch = RoverHouse.OnPorch(v);
        if (All.Count == 0) return;
        foreach (Walker w in All.Values.ToList())
        {
            if (w.Seat.Parent?.Tree?.OwningVehicle is not Vehicle o || o.IsDisposed) { All.Remove(w.Seat); try { w.Body?.Dispose(); } catch { } continue; }
            if (o != v) continue;
            if (w.Seat.AssignedKittenHash != w.Who) { End(w.Seat); continue; }                  // gone out, or another one has its seat
            One(v, s, w, dt);
            if (All.ContainsKey(w.Seat)) { Place(w); if (InDoorway(w.Y)) s.InDoorway = true; }
            // up, and the rover stands: it is itself on foot (RoverHouse), until it sits again or the rover drives
            if (All.ContainsKey(w.Seat) && !w.Sitting && w.Rise >= 1 && w.Path == null && Player(v) == w && !s.Drive.Busy && s.Order == null && s.Face == null && Math.Abs(s.Drive.V) < 0.02 && Environment.TickCount64 > w.AskAgain)
            {
                w.AskAgain = Environment.TickCount64 + 4000; double wy = w.Y, wz = w.Z, wyaw = w.Yaw; if (RoverHouse.Rises(v, w.Seat, wy, wz, wyaw)) { Log.Info($"rover '{v.Id}': {RoverCrew.Who(w.Seat)} is on its feet"); }
            }
        }
        if (Player(v) is Walker me) Hints(v, s, me);
    }

    private static void One(Vehicle v, RoverOps.State s, Walker w, double dt)
    {
        double hatch = s.Clips["hatch"].T; w.Helmet = InLock(w.Y) && s.Air.Lock < 30;
        if (w.Sitting) { w.Rise -= dt / RiseS; if (w.Rise <= 0) Settle(v, w); return; }
        w.Rise = Math.Min(1, w.Rise + dt / RiseS);
        double vy = 0, vz = 0; bool me = Player(v) == w;
        if (me)
        {
            double3 look = Program.MainViewport.GetCamera().GetForwardEcl().Transform(v.Asmb2Cce.Inverse()); if (look.Y * look.Y + look.Z * look.Z > 0.01) w.Yaw = Math.Atan2(look.Z, look.Y);
            var (ahead, side) = Keys(v); if (ahead != 0 || side != 0) { w.Path = null; w.To = null; double n = Math.Max(1, Math.Sqrt(ahead * ahead + side * side)), c = Math.Cos(w.Yaw), q = Math.Sin(w.Yaw); vy = (ahead * c - side * q) * Pace / n; vz = (ahead * q + side * c) * Pace / n; }
            if (!ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.F, false)) Hatch(v, !s.Clips["hatch"].Out);
        }
        if (w.Path is { Count: > 0 } path)
        {
            var (ty, tz) = path[0]; double dy = ty - w.Y, dz = tz - w.Z, d = Math.Sqrt(dy * dy + dz * dz);
            if (d < 0.03) path.RemoveAt(0);
            else
            {
                double sp = Math.Min(Stroll, d / Math.Max(dt, 1e-3)); vy = dy / d * sp; vz = dz / d * sp;
                if (!me) w.Yaw += Math.Clamp(Math.IEEERemainder(Math.Atan2(dz, dy) - w.Yaw, 2 * Math.PI), -6 * dt, 6 * dt);
                bool needs = (ty > RoverGeo.Bulk) != (w.Y > RoverGeo.Bulk); if (needs && hatch < 0.9) Hatch(v, true); else if (!needs) w.Stuck += dt;
                if (w.Stuck > 12 && w.To is IVASeat t0) { Sit(w, t0); return; }                    // something holds it: it gets there all the same
            }
            if (path.Count == 0 && w.To is IVASeat t) { Sit(w, t); return; }
        }
        // the hatch swings over where it stands: it steps aside
        if (!Free(w.Y, w.Z, hatch)) { var (ny, nz) = Nearest(w.Y, w.Z, hatch); double dy = ny - w.Y, dz = nz - w.Z, d = Math.Sqrt(dy * dy + dz * dz), k = Math.Min(1, 1.4 * dt / Math.Max(d, 1e-6)); w.Y += dy * k; w.Z += dz * k; w.Speed = 0.5; w.Bob += dt * 7; return; }
        double oy = w.Y, oz = w.Z; if (vy != 0 || vz != 0) (w.Y, w.Z) = Go(w.Y, w.Z, vy * dt, vz * dt, hatch);
        double real = dt > 1e-4 ? Math.Sqrt((w.Y - oy) * (w.Y - oy) + (w.Z - oz) * (w.Z - oz)) / dt : 0; w.Speed += (real - w.Speed) * Math.Min(1, dt * 12); w.Bob += w.Speed * dt * 6.2;
        // and it cannot be closed on it, nor the lock emptied with the hatch open (RoverOps.Move)
    }

    private static (double ahead, double side) Keys(Vehicle v)
    {
        if (ImGui.GetIO().WantTextInput) return default;
        ThrusterMapFlags f = default; try { f = v.GetThrusterFlags(); } catch { }
        double K(ThrusterMapFlags a, ThrusterMapFlags b) => (f.HasFlag(a) ? 1 : 0) - (f.HasFlag(b) ? 1 : 0);
        return (K(ThrusterMapFlags.PitchDown, ThrusterMapFlags.PitchUp), K(ThrusterMapFlags.YawLeft, ThrusterMapFlags.YawRight));
    }

    // ------------------------------------------------------------------ the dot and the line of keys
    /// <summary>In the seat view the mouse turns the head: what it touches is what is in the middle. With Alt (or a window open) the cursor is free.</summary>
    public static bool DotPoints { get { try { return Program.MainViewport.Mode == CameraMode.IVA && !ImGui.GetIO().KeyAlt && !Program.IsWindowOpen; } catch { return false; } } }
    public static float2 Pointer { get { if (!DotPoints && !HlsCrew.Captured) return ImGui.GetMousePos(); IGameViewport vp = Program.MainViewport; return vp.Position + new float2(vp.Size.X / 2, vp.Size.Y / 2); } }

    public static void Dot()
    {
        if (!DotPoints || UI.Gui.Hidden) return;
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(Program.MainViewport); float2 m = Pointer; dl.AddCircleFilled(m, 3.5f, new ImColor8(0, 0, 0, 150), 12); dl.AddCircleFilled(m, 2.2f, new ImColor8(255, 255, 255, 230), 12);
    }

    private static void Hints(Vehicle v, RoverOps.State s, Walker w)
    {
        if (UI.Gui.Hidden) return;
        try
        {
            string line = "W A S D  walk";
            if (w.Path != null && w.To != null) line = $"Walking to: {RoverCrew.NameOf(RoverCrew.KeyOf(w.To))}";
            if (InLock(w.Y)) line += s.Exit != null ? "     The air goes out, then the door opens ..." : "     Y  go out";
            else if (Offer(v, w) is IVASeat to) line += $"     Y  sit: {RoverCrew.NameOf(RoverCrew.KeyOf(to))}";
            if (Math.Abs(w.Y - RoverGeo.Bulk) < 1.0) line += s.Clips["hatch"].Out ? s.Clips["hatch"].T <= 0 ? $"     Filling the airlock: {RoverLock.Kpa(s.Air.Lock)}" : "     F  close the inner hatch" : "     F  open the inner hatch";
            line += "     V  outside";
            IGameViewport vp = Program.MainViewport; ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp); float tw = ImGui.CalcTextSize(line).X + 28; float2 a = vp.Position + new float2(vp.Size.X / 2 - tw / 2, vp.Size.Y - 46);
            dl.AddRectFilled(a, a + new float2(tw, 30), new ImColor8(10, 15, 24, 205), 6); dl.AddText(a + new float2(14, 7), new ImColor8(235, 240, 246, 255), line);
        }
        catch { }
    }

    // ------------------------------------------------------------------ its body
    public static void Apply(Harmony h)
    {
        try
        {
            var m = AccessTools.Method(typeof(IVASeat), nameof(IVASeat.UpdateSeatedRenderable));
            if (m != null) h.Patch(m, prefix: new HarmonyMethod(typeof(RoverWalk), nameof(DrawPrefix)));
            else Log.Warn("rover: IVASeat.UpdateSeatedRenderable not found: who walks inside is drawn as sitting");
        }
        catch (Exception ex) { Log.Error("rover: the walkers' hook failed", ex); }
    }

    private static readonly System.Reflection.FieldInfo? AvatarF = AccessTools.Field(typeof(KittenRenderable), "_characterAvatar"), EarF = AccessTools.Field(typeof(KittenRenderable), "_catEarAnim");

    private static bool DrawPrefix(IVASeat __instance, IViewport viewport, int inFrameIndex, double dt, ref double4x4 matrixAsmb2Ego, bool inReceivesReflectionProbe)
    {
        if (All.Count == 0 || _failed || !All.TryGetValue(__instance, out Walker? w)) return true;
        try
        {
            if (w.Body == null)
            {
                if (Universe.KittenRoster.Find(w.Who) is not { } entry) return true;
                w.Body = new KittenRenderable(entry.Character);
            }
            if (AvatarF?.GetValue(w.Body) is CharacterAvatar a) { a.Attachments.Mmu.Enabled = false; a.Attachments.Helmet.Enabled = w.Helmet; }
            if (EarF?.GetValue(w.Body) is CatEarAnim ears) ears.ExpressionWeight = w.Helmet ? 1 : 0;
            double3 up = new(1, 0, 0), f = new(0, Math.Cos(w.Yaw), Math.Sin(w.Yaw)), r = double3.Cross(-up, f), p = w.Seat.PositionAsmb - up * (EyeUp - BodyUp);
            double4x4 m = new double4x4(f.X, f.Y, f.Z, 0, r.X, r.Y, r.Z, 0, -up.X, -up.Y, -up.Z, 0, p.X, p.Y, p.Z, 1) * matrixAsmb2Ego;
            var st = new LocomotionState { Mode = LocomotionMode.Grounded, GroundSpeed = (float)w.Speed, UprightAlignment = 1, SupportRatio = 1, GravityMagnitude = (float)(w.Seat.Parent?.Tree?.OwningVehicle is Vehicle v ? RoverOps.Of(v).G : 3.7), LastContactTrueTime = KsaBridge.Now };
            var keys = new KittenAnimInputs { MoveHeld = w.Speed > 0.15 };
            w.Body.HideHead = viewport.Mode == CameraMode.IVA && viewport is IGameViewport g && g.IvaController.Seat == __instance;
            w.Body.ReceivesReflectionProbe = inReceivesReflectionProbe; w.Body.ConditionRung = KittenRenderable.ReadConditionRung(Universe.KittenRoster.Find(w.Who));
            double warp = Math.Max(1, Universe.GetSimulationSpeed());                                 // at its own pace also under warp
            w.Body.UpdateRenderData(viewport, inFrameIndex, dt / warp, float4x4.Pack(in m), double3.Zero, double3.Zero, in st, in keys);
            return false;
        }
        catch (Exception ex) { _failed = true; Log.Error("rover: drawing who walks inside failed: they sit", ex); EndAll(); return true; }
    }
}
