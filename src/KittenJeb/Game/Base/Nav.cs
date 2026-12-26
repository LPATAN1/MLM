using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using C = KittenJeb.Game.OptimusCrateGeo;

namespace KittenJeb.Game.Base;

/// <summary>
/// The robots' way-finding (user 11-10: "pathings con la IA super bien finiquitada"): a grid of 0.25 m cells on the ground's tangent plane round the start
/// and the goal, every obstacle drawn into it (the Optimus crates, the stacks in the stockpiles, the footings and rib feet of buildings, and - once a habitat's
/// shell is closed - its walls, with gaps only at doors that are open); A* (8 neighbours) to the goal, the path pulled tight by line of sight, followed by
/// looking ahead to the farthest point still in sight. Planned again when the goal moves, when the base changes (a stage, a stack, a door) or when stuck.
/// The robots keep clear of each other locally (Optimus.Steer).
/// </summary>
internal static class Nav
{
    public const double Cell = 0.25, RobotR = 0.30, WallR = 0.22;
    /// <summary>Goals farther than the grid holds are walked to in stretches of this length (12-25: over 136 m there was no plan at all, straight on
    /// into whatever stood in the way - the base had grown past it).</summary>
    private const double StepM = 60, MaxSpan = 160, Margin = 12;
    /// <summary>Grown by this much more while planning for a machine (MiningMachines: a rover is ~0.7 m wider than an Optimus).</summary>
    [ThreadStatic] public static double ExtraR;
    /// <summary>More obstacles for this plan (CCF centre, X axis, half sizes): the mining machines standing or working, while planning for one of them.</summary>
    [ThreadStatic] public static List<(double3 c, double3 ax, double hx, double hy)>? ExtraBoxes;

    public sealed class Path
    {
        public double3 O, E1, E2;             // the plane: origin (CCF), its axes
        public int Nx, Ny;
        public double X0, Y0;
        public bool[] Blocked = Array.Empty<bool>();
        public List<double3> Points = new();
        public double3 Goal;
        public int Version, At;
        public double Made;
        /// <summary>A far goal: the way is only planned to <see cref="StepM"/> on, and again once this near its end.</summary>
        public double AgainAt;
        public bool Failed;                   // no plan: straight on, tried again in 3 s (not every frame: 11-10 "no way found" 60 times a second)

        public (double x, double y) P(double3 c) { double3 d = c - O; return (double3.Dot(d, E1), double3.Dot(d, E2)); }
        public double3 C(double x, double y) => O + E1 * x + E2 * y;
        public bool InGrid(int i, int j) => i >= 0 && j >= 0 && i < Nx && j < Ny;
        public bool Free(int i, int j) => InGrid(i, j) && !Blocked[j * Nx + i];
        public (int, int) Cell(double x, double y) => ((int)Math.Floor((x - X0) / Nav.Cell), (int)Math.Floor((y - Y0) / Nav.Cell));
        public (double, double) Centre(int i, int j) => (X0 + (i + 0.5) * Nav.Cell, Y0 + (j + 0.5) * Nav.Cell);

        /// <summary>Clear walking from a to b (plane coordinates)?</summary>
        public bool Sight(double ax, double ay, double bx, double by)
        {
            double len = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
            int n = Math.Max(1, (int)(len / (Nav.Cell * 0.5)));
            for (int k = 0; k <= n; k++)
            {
                double t = k / (double)n;
                var (i, j) = Cell(ax + (bx - ax) * t, ay + (by - ay) * t);
                if (!InGrid(i, j)) continue;
                if (Blocked[j * Nx + i]) return false;
            }
            return true;
        }
    }

    private static readonly Dictionary<Optimus.Bot, Path> Paths = new();
    public static int Version;
    private static long _sig;
    private static double _sigAt;

    public static void Forget(Optimus.Bot b) => Paths.Remove(b);

    /// <summary>The base changed (a stage, a stack, a door, a crate): every robot plans again.</summary>
    private static void CheckVersion()
    {
        double now = Environment.TickCount64 / 1000.0;
        if (now - _sigAt < 0.5) return;
        _sigAt = now;
        long sig = 17;
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            sig = sig * 31 + s.Id * 7 + s.Stage;
            if (s.Hab is BaseWorld.Hab h) sig = sig * 3 + (h.OuterOpen > 0.9 ? 1 : 0) * 2 + (h.InnerOpen > 0.9 ? 1 : 0);
            // 11-19: not the stockpiles' stacks - a stack started anywhere made all 14 robots plan again at once (each plan boxing every stack
            // within 150 m: 85 ms stutters every second or two while the plant fills them); each new plan still sees them
            if (s.Kind != "zone" && s.Bp.Id != "warehouse") foreach (BaseWorld.Slot sl in s.Slots) if (sl.Count > 0) sig = sig * 5 + 1;
            if (s.Bp.Habitat && s.Stage < s.Bp.Stages.Count) sig = sig * 13 + s.Elements[s.Stage].Count(e => e.Done);
        }
        foreach (Vehicle v in BaseWorld.Vehicles()) if (!v.IsDisposed && OptimusCrate.Is(v)) sig = sig * 11 + v.Id.GetHashCode();
        if (sig != _sig) { _sig = sig; Version++; }
    }

    /// <summary>Where to head now on the way from pos to goal (CCF); null: no plan (go straight).</summary>
    public static double3? Next(Optimus.Bot b, double3 pos, double3 goal)
    {
        CheckVersion();
        double wall = Environment.TickCount64 / 1000.0;
        if (!Paths.TryGetValue(b, out Path? p) || (p.Goal - goal).Length() > 0.3 || p.Version != Version && !p.Failed || b.NavReplan || p.Failed && wall - p.Made > 3)
        {
            b.NavReplan = false;
            p = Plan(b, pos, goal) ?? new Path { Goal = goal, Version = Version, Made = wall, Failed = true };
            Paths[b] = p;
        }
        if (p.Failed) return null;
        if (p.Points.Count == 0) return null;
        if (p.AgainAt > 0 && Along(p, pos, p.Points[^1]) < p.AgainAt)
        {
            p = Plan(b, pos, goal) ?? new Path { Goal = goal, Version = Version, Made = wall, Failed = true };
            Paths[b] = p;
            if (p.Failed || p.Points.Count == 0) return null;
        }
        var (px, py) = p.P(pos);
        // the farthest point ahead still in plain sight
        for (int k = p.Points.Count - 1; k > p.At; k--)
        {
            var (qx, qy) = p.P(p.Points[k]);
            if (p.Sight(px, py, qx, qy)) { p.At = k; break; }
        }
        // reached a corner (or the nearest reachable place by a walled-in goal): on to the next point, in sight or not
        while (p.At < p.Points.Count - 1)
        {
            var (ax, ay) = p.P(p.Points[p.At]);
            if ((ax - px) * (ax - px) + (ay - py) * (ay - py) > 0.5 * 0.5) break;
            p.At++;
        }
        double3 w = p.Points[Math.Min(p.At, p.Points.Count - 1)];
        return w;
    }

    /// <summary>The corners of a way from one point to another (for cables): null if none.</summary>
    public static List<double3>? PlanPoints(double3 from, double3 to) => Plan(null, from, to)?.Points;

    // ------------------------------------------------------------------ planning
    private static Path? Plan(Optimus.Bot? self, double3 from, double3 to)
    {
        try
        {
            var p = new Path { Goal = to, Version = Version, Made = Environment.TickCount64 / 1000.0 };
            double3 whole = to - from;
            bool part = self != null && whole.Length() > MaxSpan - 2 * Margin;
            if (part) to = from + whole * (StepM / whole.Length());
            double3 mid = (from + to) / 2;
            p.O = mid;
            double3 up = double3.Normalize(mid);
            double3 ref0 = Math.Abs(up.Z) < 0.9 ? new double3(0, 0, 1) : new double3(1, 0, 0);
            p.E1 = double3.Normalize(double3.Cross(ref0, up));
            p.E2 = double3.Cross(up, p.E1);
            var (fx, fy) = p.P(from);
            var (tx, ty) = p.P(to);
            double minX = Math.Min(fx, tx) - Margin, maxX = Math.Max(fx, tx) + Margin, minY = Math.Min(fy, ty) - Margin, maxY = Math.Max(fy, ty) + Margin;
            if (maxX - minX > MaxSpan || maxY - minY > MaxSpan) return null;    // too far for the grid (a cable, a machine)
            p.X0 = minX; p.Y0 = minY;
            p.Nx = (int)Math.Ceiling((maxX - minX) / Cell);
            p.Ny = (int)Math.Ceiling((maxY - minY) / Cell);
            p.Blocked = new bool[p.Nx * p.Ny];
            Rasterize(p, self);
            if (self != null) DrawSolids(p);
            // the start and the goal are never walled in (a robot by a wall, a spot by its work)
            if (part)
            {
                // the stretch ends on open ground: the first free place from there on, else back towards the robot
                double ux = (tx - fx) / StepM, uy = (ty - fy) / StepM;
                for (int k = 0; k <= 40; k++)
                {
                    double at = k <= 10 ? StepM + k : StepM - (k - 10);
                    var (ci, cj) = p.Cell(fx + ux * at, fy + uy * at);
                    if (!p.Free(ci, cj)) continue;
                    (tx, ty) = (fx + ux * at, fy + uy * at);
                    break;
                }
                to = p.C(tx, ty);
            }
            WayOut(p, fx, fy);
            ClearRound(p, fx, fy, 0.45);
            ClearRound(p, tx, ty, 0.55);
            var (si, sj) = p.Cell(fx, fy);
            var (gi, gj) = p.Cell(tx, ty);
            if (!p.InGrid(si, sj) || !p.InGrid(gi, gj)) return null;
            if (p.Sight(fx, fy, tx, ty)) { p.Points.Add(to); if (part) p.AgainAt = 8; return p; }
            List<(int, int)>? cells = AStar(p, si, sj, gi, gj, out bool reached);
            if (cells == null) { Log.Debug("Nav: no way found"); return null; }
            // the goal walled in (a stack's middle, a spot by a wall): to the nearest place that can be reached, then the last step straight
            // pulled tight: keep only the corners that block sight
            var pts = new List<(double, double)>();
            foreach (var (i, j) in cells) pts.Add(p.Centre(i, j));
            var tight = new List<(double x, double y)> { (fx, fy) };
            int a = 0;
            while (a < pts.Count - 1)
            {
                int far = a + 1;
                for (int k = pts.Count - 1; k > a + 1; k--)
                    if (p.Sight(tight[^1].x, tight[^1].y, pts[k].Item1, pts[k].Item2)) { far = k; break; }
                tight.Add(pts[far]);
                a = far;
            }
            for (int k = 1; k < tight.Count - 1; k++) p.Points.Add(p.C(tight[k].x, tight[k].y));
            if (part && !reached)
            {
                // that place is shut in: as near as it can be reached, and on from there; no nearer at all: no plan
                to = p.C(tight[^1].x, tight[^1].y);
                double got = Along(p, from, to);
                if (got < 3) return null;
                p.Points.Add(to);
                p.AgainAt = Math.Min(8, got / 3);
                return p;
            }
            p.Points.Add(to);
            if (part) p.AgainAt = 8;
            return p;
        }
        catch (Exception ex) { Log.Debug($"Nav: {ex.Message}"); return null; }
    }

    /// <summary>Starting inside something solid (left there coming off rails): the shortest way out of it opened on the map, so that the plan has a
    /// beginning; the walls let the robot through (GhostUntil, Optimus.Unstick).</summary>
    private static void WayOut(Path p, double x, double y)
    {
        var (si, sj) = p.Cell(x, y);
        if (!p.InGrid(si, sj) || !p.Blocked[sj * p.Nx + si]) return;
        const int R = 24;                       // 6 m
        int bi = 0, bj = 0, best = int.MaxValue;
        for (int dj = -R; dj <= R; dj++)
            for (int di = -R; di <= R; di++)
                if (di * di + dj * dj < best && p.Free(si + di, sj + dj)) { best = di * di + dj * dj; bi = di; bj = dj; }
        if (best == int.MaxValue) return;
        int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(best) * 2));
        for (int k = 0; k <= n; k++) ClearRound(p, x + bi * Cell * k / n, y + bj * Cell * k / n, 0.3);
    }

    /// <summary>How far on the map, whatever the slope between them.</summary>
    private static double Along(Path p, double3 a, double3 b)
    {
        var (ax, ay) = p.P(a);
        var (bx, by) = p.P(b);
        return Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
    }

    private static void ClearRound(Path p, double x, double y, double r)
    {
        var (i0, j0) = p.Cell(x - r, y - r);
        var (i1, j1) = p.Cell(x + r, y + r);
        for (int j = Math.Max(0, j0); j <= Math.Min(p.Ny - 1, j1); j++)
            for (int i = Math.Max(0, i0); i <= Math.Min(p.Nx - 1, i1); i++)
            {
                var (cx, cy) = p.Centre(i, j);
                if ((cx - x) * (cx - x) + (cy - y) * (cy - y) <= r * r) p.Blocked[j * p.Nx + i] = false;
            }
    }

    private static List<(int, int)>? AStar(Path p, int si, int sj, int gi, int gj, out bool reached)
    {
        reached = false;
        int n = p.Nx * p.Ny;
        var g = new float[n];
        var from = new int[n];
        var closed = new bool[n];
        Array.Fill(g, float.MaxValue);
        int s = sj * p.Nx + si, goal = gj * p.Nx + gi;
        g[s] = 0;
        from[s] = -1;
        var open = new PriorityQueue<int, float>();
        open.Enqueue(s, H(si, sj, gi, gj));
        int expanded = 0, best = s;
        float bestH = H(si, sj, gi, gj);
        while (open.Count > 0)
        {
            int c = open.Dequeue();
            if (closed[c]) continue;
            if (c == goal) { reached = true; break; }
            closed[c] = true;
            int ci = c % p.Nx, cj = c / p.Nx;
            float hc = H(ci, cj, gi, gj);
            if (hc < bestH) { bestH = hc; best = c; }
            if (++expanded > 200000) break;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    if (di == 0 && dj == 0) continue;
                    int ni = ci + di, nj = cj + dj;
                    if (!p.Free(ni, nj)) continue;
                    if (di != 0 && dj != 0 && (!p.Free(ci + di, cj) || !p.Free(ci, cj + dj))) continue;     // no corner cutting
                    int nIdx = nj * p.Nx + ni;
                    float ng = g[c] + (di != 0 && dj != 0 ? 1.4142f : 1f);
                    if (ng < g[nIdx]) { g[nIdx] = ng; from[nIdx] = c; open.Enqueue(nIdx, ng + H(ni, nj, gi, gj)); }
                }
        }
        int end = reached ? goal : best;
        var cells = new List<(int, int)>();
        for (int c = end; c != -1; c = from[c]) cells.Add((c % p.Nx, c / p.Nx));
        cells.Reverse();
        return cells;
    }

    private static float H(int i, int j, int gi, int gj)
    {
        int dx = Math.Abs(i - gi), dy = Math.Abs(j - gj);
        return (dx + dy) + (1.4142f - 2) * Math.Min(dx, dy);
    }

    // ------------------------------------------------------------------ the obstacles
    /// <summary>A box (CCF centre, its X axis in CCF, half sizes) drawn into the grid, grown by r.</summary>
    private static void Box(Path p, double3 centre, double3 axisX, double hx, double hy, double r)
    {
        var (cx, cy) = p.P(centre);
        double ax = double3.Dot(axisX, p.E1), ay = double3.Dot(axisX, p.E2);
        double al = Math.Sqrt(ax * ax + ay * ay);
        if (al < 1e-6) return;
        ax /= al; ay /= al;
        double bx = -ay, by = ax;
        hx += r + ExtraR; hy += r + ExtraR;
        double ext = Math.Sqrt(hx * hx + hy * hy);
        var (i0, j0) = p.Cell(cx - ext, cy - ext);
        var (i1, j1) = p.Cell(cx + ext, cy + ext);
        for (int j = Math.Max(0, j0); j <= Math.Min(p.Ny - 1, j1); j++)
            for (int i = Math.Max(0, i0); i <= Math.Min(p.Nx - 1, i1); i++)
            {
                var (qx, qy) = p.Centre(i, j);
                double dx = qx - cx, dy = qy - cy;
                if (Math.Abs(dx * ax + dy * ay) <= hx && Math.Abs(dx * bx + dy * by) <= hy) p.Blocked[j * p.Nx + i] = true;
            }
    }

    /// <summary>The buildings as they really are (Solids), over the boxes below: what stops a robot's body is on its map.</summary>
    private static void DrawSolids(Path p)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if ((s.Origin - p.O).Length() > 150 || Solids.Of(s) is not Solids.Grid g) continue;
            double3 o = s.ToLocal(p.O);
            double ax = double3.Dot(p.E1, s.Right), ay = double3.Dot(p.E1, s.Fwd), bx = double3.Dot(p.E2, s.Right), by = double3.Dot(p.E2, s.Fwd);
            // only the cells over the building (12-25: every cell for every building, a plan cost it 60 times over)
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (int cx in new[] { 0, g.Nx })
                foreach (int cy in new[] { 0, g.Ny })
                {
                    var (px, py) = p.P(s.ToCcf(new double3(g.X0 + cx * Solids.Cell, g.Y0 + cy * Solids.Cell, 0)));
                    x0 = Math.Min(x0, px); x1 = Math.Max(x1, px); y0 = Math.Min(y0, py); y1 = Math.Max(y1, py);
                }
            var (i0, j0) = p.Cell(x0, y0);
            var (i1, j1) = p.Cell(x1, y1);
            for (int j = Math.Max(0, j0 - 2); j <= Math.Min(p.Ny - 1, j1 + 2); j++)
                for (int i = Math.Max(0, i0 - 2); i <= Math.Min(p.Nx - 1, i1 + 2); i++)
                {
                    var (x, y) = p.Centre(i, j);
                    if (g.WideAt(o.X + ax * x + bx * y, o.Y + ay * x + by * y)) p.Blocked[j * p.Nx + i] = true;
                }
        }
    }

    /// <summary>Is this place inside a building's solid parts, where no robot's middle can be?</summary>
    public static bool InWall(double3 pos)
    {
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if ((s.Origin - pos).Length() > 60 || Solids.Of(s) is not Solids.Grid g) continue;
            double3 l = s.ToLocal(pos);
            if (g.WideAt(l.X, l.Y)) return true;
        }
        return false;
    }

    private static void Rasterize(Path p, Optimus.Bot? self)
    {
        double3 mid = p.O;
        if (ExtraBoxes != null) foreach (var (c, ax, hx, hy) in ExtraBoxes) Box(p, c, ax, hx, hy, RobotR);
        // robots standing still (working, waiting): walked round; the moving ones are dodged locally
        foreach (Optimus.Bot o in Optimus.AllBots())
            if (self != null && o != self && o.At == Optimus.Where.Out && o.Body is KittenEva ok && !ok.IsDisposed && o.Speed < 0.15)
                Box(p, Optimus.CcfOf(ok), p.E1, 0.22, 0.22, RobotR);
        // the Optimus crates (their body; the ramps are for the drawn walk in and out)
        foreach (Vehicle v in BaseWorld.Vehicles())
        {
            if (v.IsDisposed || !OptimusCrate.Is(v)) continue;
            double3 c = Optimus.CcfOf(v);
            if ((c - mid).Length() > 120) continue;
            doubleQuat q = StarAnt.Body2Ccf(v);
            // the crate's part frame: X up, Y along, Z across
            Box(p, c, new double3(0, 0, 1).Transform(q), C.W / 2, C.L / 2, RobotR);
        }
        // ships standing on the ground (an HLS on its pad, a cargo ship): their legs and skirt, walked round (11-10: one robot pushed against a landed HLS's legs)
        foreach (Vehicle v in BaseWorld.Vehicles())
        {
            if (v.IsDisposed || v is KittenEva || OptimusCrate.Is(v) || StarAnt.Is(v) || !KsaBridge.OnGround(v)) continue;
            double3 c = Optimus.CcfOf(v);
            if ((c - mid).Length() > 120) continue;
            double r = StarshipControl.IsHls(v) ? 6.5 : 3.0;        // an HLS on its four legs spans ~13 m; a small lander less
            Box(p, c, p.E1, r, r, RobotR);
        }
        foreach (BaseWorld.Site s in BaseWorld.Sites)
        {
            if ((s.Origin - mid).Length() > 150) continue;
            // stacks in the stockpiles
            if (s.Kind == "zone")
            {
                foreach (BaseWorld.Slot sl in s.Slots)
                    if (sl.Count > 0) Box(p, s.ToCcf(sl.At), s.Right, 0.5, 0.85, RobotR);
                continue;
            }
            if (s.Bp.LandingPad)
            {
                // the barrier blocks, as laid
                foreach (var (st, si) in s.Bp.Stages.Select((st, si) => (st, si)))
                    for (int i = 0; i < st.Elements.Count; i++)
                        if (st.Elements[i].Model == BaseGeo.PadCurbArc && (s.Stage > si || s.Elements[si][i].Done))
                        {
                            // a 30-degree arc at 11.25 m: three short boxes along it
                            double a0 = 2 * Math.Atan2(st.Elements[i].Rot.Z, st.Elements[i].Rot.W);
                            for (int q = 0; q < 3; q++)
                            {
                                double a = a0 + (q + 0.5) * Math.PI / 18;
                                double rr = 11.25 * BaseCatalog.PadK;
                                double3 at = new(rr * Math.Cos(a), rr * Math.Sin(a), 0);
                                Box(p, s.ToCcf(at), s.Right * -Math.Sin(a) + s.Fwd * Math.Cos(a), 1.0 * BaseCatalog.PadK, 0.25 * BaseCatalog.PadK, RobotR);
                            }
                        }
                        else if (st.Elements[i].Model == BaseGeo.PadCurb && (s.Stage > si || s.Elements[si][i].Done))
                            Box(p, s.ToCcf(st.Elements[i].At), st.Elements[i].Rot == doubleQuat.Identity || Math.Abs(st.Elements[i].Rot.W) > 0.9 || Math.Abs(st.Elements[i].Rot.Z) > 0.9 ? s.Right : s.Fwd, 0.25, 2.75, RobotR);
                continue;
            }
            if (s.Kind == "pipe") continue;                                  // buried: walked over
            if (s.Bp.Id == "warehouse")
            {
                // the colony store's headhouse (11-19): its walls (the door side open), the lift's deck and shaft, the hoist house behind
                int hh = s.StageIndex(st => st.Name == "Headhouse");
                if (s.Stage <= hh && !s.Complete) continue;
                const double wx = WarehouseLayout.HouseHx, wy = WarehouseLayout.HouseHy;
                foreach (int sx in new[] { -1, 1 }) Box(p, s.ToCcf(new double3(sx * (wx - 0.1), 0, 0)), s.Right, 0.15, wy, RobotR);
                Box(p, s.ToCcf(new double3(0, wy - 0.1, 0)), s.Right, wx, 0.15, RobotR);
                foreach (int sx in new[] { -1, 1 }) Box(p, s.ToCcf(new double3(sx * (WarehouseLayout.DoorHx + 0.45), -wy + 0.05, 0)), s.Right, 0.4, 0.15, RobotR);
                Box(p, s.ToCcf(new double3(0, 0.35, 0)), s.Right, WarehouseLayout.ShaftHx, 2.0, RobotR);
                Box(p, s.ToCcf(new double3(0, wy + 1.35, 0)), s.Right, 1.35, 1.0, RobotR);
                continue;
            }
            if (s.Bp.Id is "plant" or "printer" or "refinery_t2")
            {
                foreach (BaseWorld.Slot sl in s.Slots)
                    if (sl.Count > 0) Box(p, s.ToCcf(sl.At), s.Right, 0.5, 0.85, RobotR);
                // the plant's modules, as built (their footprints, half sizes)
                foreach (var (st, si) in s.Bp.Stages.Select((st, si) => (st, si)))
                    for (int i = 0; i < st.Elements.Count; i++)
                    {
                        ElementDef e = st.Elements[i];
                        if (!(s.Stage > si || s.Elements[si][i].Done)) continue;
                        (double hx, double hy) = e.Model == BaseGeo.PlantHopper ? (1.15, 1.15) : e.Model == BaseGeo.PlantConveyor ? (1.7, 0.35) : e.Model == BaseGeo.PlantSieve ? (0.8, 0.6)
                            : e.Model == BaseGeo.PlantMagsep ? (0.7, 0.75) : e.Model == BaseGeo.PlantEsep ? (0.85, 0.9) : e.Model == BaseGeo.PlantReactor ? (1.05, 1.05)
                            : e.Model == BaseGeo.PlantElectrolyser ? (1.05, 0.9) : e.Model == BaseGeo.PlantO2tank ? (1.95, 0.65) : e.Model == BaseGeo.PlantSinter ? (1.15, 1.1) : (0, 0);
                        if (e.Foot.X > 0) (hx, hy) = (e.Foot.X, e.Foot.Y);       // the machines' modules with their own footprint (smelting, the printer)
                        if (hx > 0) Box(p, s.ToCcf(e.At + (e.Model == BaseGeo.PlantConveyor ? new double3(1.6, 0, 0) : double3.Zero)), s.Right, hx, hy, RobotR);
                    }
                continue;
            }
            if (!s.Bp.Habitat)
            {
                // the solar posts once up
                if (s.Bp.Id == "solar" && (s.Stage >= 2 || s.Complete))
                    foreach (StageDef st in s.Bp.Stages) foreach (ElementDef e in st.Elements) if (e.Model == BaseGeo.SolarPost) Box(p, s.ToCcf(e.At), s.Right, 0.45, 0.45, RobotR);
                // T2 (11-14): the mast's foundation with its cabinet; the battery container on its plinth
                if (s.Bp.Id == "solar_t2" && (s.Stage >= 2 || s.Complete)) Box(p, s.Origin, s.Right, 1.75, 1.75, RobotR);
                // the mini reactor (11-20): its core once set down, its radiator wings once unfolded
                if (s.Bp.Id == "nuke_mini")
                {
                    int sd = s.StageIndex(st => st.Name == "Set down"), rw = s.StageIndex(st => st.Name == "Radiators");
                    if (s.Stage > sd || s.Complete) Box(p, s.Origin, s.Right, 0.75, 0.75, RobotR);
                    for (int i = 0; i < 4 && rw >= 0; i++)
                        if (s.Stage > rw || s.Complete || (s.Stage == rw && s.Elements[rw][i].Done))
                        {
                            double a = Math.PI / 4 + i * Math.PI / 2;
                            double3 u = s.Right * Math.Cos(a) + s.Fwd * Math.Sin(a);
                            double3 wmid = s.Origin + u * (BaseCatalog.MiniWingRoot + BaseCatalog.MiniWingL / 2);
                            Box(p, wmid, u, BaseCatalog.MiniWingL / 2, 0.5, RobotR);
                        }
                }
                // the starter cargo's container (11-20): its deck in front is walked on
                if (s.Bp.Id == ColonyKit.BpId) Box(p, s.ToCcf(new double3(0, KitLayout.CY, 0)), s.Right, KitLayout.CX + 0.1, KitLayout.CW / 2 + 0.1, RobotR);
                if (s.Bp.Id == "battery_t2" && (s.Stage >= 2 || s.Complete)) Box(p, s.Origin, s.Right, BaseCatalog.BatL / 2 + 0.1, BaseCatalog.BatW / 2 + 0.05, RobotR);
                // the T3 reserve hall (11-20): open while its racks go in (the robots work from the aisle), a box once its shell is up
                if (s.Bp.Id == "battery_t3" && (s.Stage >= 4 || s.Complete)) Box(p, s.Origin, s.Right, BaseCatalog.Bat3L / 2 + 0.1, BaseCatalog.Bat3W / 2 + 0.1, RobotR);
                // T3 (11-17): the tower's foundation and power house; the sphere's piers (columns on them), its cooler skid and stair tower
                if (s.Bp.Id == "solar_t3" && (s.Stage >= 2 || s.Complete)) { Box(p, s.Origin, s.Right, 3.3, 3.3, RobotR); Box(p, s.ToCcf(new double3(0, -3.6, 0)), s.Right, 1.6, 1.0, RobotR); }
                if (s.Bp.Id == "tank_sphere")
                    foreach (var (st, si) in s.Bp.Stages.Select((st, si) => (st, si)))
                        for (int i = 0; i < st.Elements.Count; i++)
                        {
                            ElementDef e = st.Elements[i];
                            if (!(s.Stage > si || s.Elements[si][i].Done)) continue;
                            if (e.Model == BaseGeo.TankPier) Box(p, s.ToCcf(e.At), s.Right, 0.8, 0.8, RobotR);
                            else if (e.Model == BaseGeo.TankCooler) Box(p, s.ToCcf(new double3(BaseCatalog.TankCooler.X, BaseCatalog.TankCooler.Y + 0.6, 0)), s.Right, 1.9, 1.9, RobotR);
                            else if (e.Model == BaseGeo.TankStair) Box(p, s.ToCcf(new double3(BaseCatalog.TankStair.X, BaseCatalog.TankStair.Y, 0)), s.Right, 1.3, 1.7, RobotR);
                        }
                continue;
            }
            int foundations = s.StageIndex(st => st.Name == "Foundations");
            if (s.Stage < foundations) continue;
            double rib = BaseCatalog.RIn + BaseCatalog.RibD / 2;
            if (!s.Closed)
            {
                // open frame: only the footings / rib feet stand in the way (between the ribs it can walk through)
                for (int k = 0; k <= 6; k++)
                    foreach (int sx in new[] { -1, 1 })
                        Box(p, s.ToCcf(new double3(sx * rib, -BaseCatalog.HalfLen + k * BaseCatalog.Bay, 0)), s.Right, 0.28, 0.28, RobotR);
                int airlock = s.StageIndex(st => st.Name.StartsWith("Airlock"));
                if (s.Stage > airlock)
                {
                    // the end walls and the airlock module are up: doors open (nothing pressurised yet)
                    Walls(p, s, true, true);
                }
                continue;
            }
            BaseWorld.Hab? h = s.Hab;
            bool inner = !s.Complete || h == null || h.InnerOpen > 0.9, outer = !s.Complete || h == null || h.OuterOpen > 0.9;
            Walls(p, s, inner, outer);
            // the vault's long sides
            foreach (int sx in new[] { -1, 1 })
                Box(p, s.ToCcf(new double3(sx * BaseCatalog.ROut, 0, 0)), s.Right, 0.1, BaseCatalog.HalfLen, WallR);
        }
    }

    /// <summary>A habitat's end walls and airlock (doors as gaps when open).</summary>
    private static void Walls(Path p, BaseWorld.Site s, bool innerOpen, bool outerOpen)
    {
        double hl = BaseCatalog.HalfLen, r = BaseCatalog.ROut, dw = BaseCatalog.DoorW / 2, aw = BaseCatalog.AlW / 2, al1 = hl + BaseCatalog.AlL + 0.04;
        // back end (window)
        Box(p, s.ToCcf(new double3(0, -hl, 0)), s.Right, r, 0.06, WallR);
        // front end, either side of the inner door (shut: the whole of it)
        if (innerOpen)
            foreach (int sx in new[] { -1, 1 })
            {
                double a = dw + 0.05, w2 = (r - a) / 2;
                Box(p, s.ToCcf(new double3(sx * (a + w2), hl, 0)), s.Right, w2, 0.06, WallR);
            }
        else Box(p, s.ToCcf(new double3(0, hl, 0)), s.Right, r, 0.06, WallR);
        // the airlock's sides and its outer end
        foreach (int sx in new[] { -1, 1 })
            Box(p, s.ToCcf(new double3(sx * aw, hl + BaseCatalog.AlL / 2, 0)), s.Right, 0.06, BaseCatalog.AlL / 2, WallR);
        if (outerOpen)
            foreach (int sx in new[] { -1, 1 })
            {
                double a = dw + 0.05, w2 = (aw - a) / 2;
                Box(p, s.ToCcf(new double3(sx * (a + w2), al1, 0)), s.Right, w2, 0.06, WallR);
            }
        else Box(p, s.ToCcf(new double3(0, al1, 0)), s.Right, aw, 0.06, WallR);
    }
}
