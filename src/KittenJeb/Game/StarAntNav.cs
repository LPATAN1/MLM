using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// How a StarAnt finds its way (user 11-05: "no piensan, no calculan"): before moving it plans, on a grid of the ground around it: crates, platforms with their ramps, the ship's feet and the units
/// standing still are walls, grown by its own size; A*, then the path pulled straight. What moves is left to the traffic rule in StarAnt.FollowOrder: it gives way, it does not dodge.
/// Runs on the main thread. A team with its crate plans the same way, as a wider vehicle.
/// </summary>
internal static class StarAntNav
{
    public const double UnitRadius = 1.0, TeamRadius = 3.1;
    internal const double MarsFoot = 0.9;
    private const double Cell = 0.5, Margin = 18, FootR = 9.5, FootSize = 1.3, StrutStep = 1.5, CrateHalfY = 2.5, CrateHalfZ = 1.25, BodyR = 0.86;
    private const int MaxCells = 280;

    private readonly struct Wall
    {
        public readonly double3 C, Y, Z;
        public readonly double HalfY, HalfZ, Round;
        public Wall(double3 c, double3 y, double3 z, double hy, double hz) { C = c; Y = y; Z = z; HalfY = hy; HalfZ = hz; Round = 0; }
        public Wall(double3 c, double r) { C = c; Y = Z = default; HalfY = HalfZ = 0; Round = r; }

        public bool Hits(double3 p, double grow)
        {
            double3 d = p - C;
            if (Round > 0)
            {
                double3 up = double3.Normalize(C);
                d -= up * double3.Dot(d, up);
                return d.Length() < Round + grow;
            }
            double y = Math.Max(Math.Abs(double3.Dot(d, Y)) - HalfY, 0), z = Math.Max(Math.Abs(double3.Dot(d, Z)) - HalfZ, 0);
            return Math.Sqrt(y * y + z * z) < grow;
        }
    }

    /// <summary>The walls as they are now, for one that goes from here to there. Those in the list are not walls to it (itself, its team, its crate). With moving true, what moves is one too: it was blocked.</summary>
    private static List<Wall> Walls(double3 start, double3 goal, HashSet<Vehicle> not, bool moving)
    {
        var walls = new List<Wall>();
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (k.IsDisposed || not.Contains(k)) continue;
            if (k is KittenEva robot)
            {
                // a robot standing there: they gave way to it, and it was not going anywhere (428)
                if (Optimus.Of(robot) is { Goal: null } && (StarAnt.CcfOf(k) - start).Length() < 400) walls.Add(new Wall(StarAnt.CcfOf(k), 0.45));
                continue;
            }
            double3 at = StarAnt.CcfOf(k);
            if (CargoLift.IsCrate(k))
            {
                doubleQuat q = StarAnt.Body2Ccf(k);
                walls.Add(new Wall(at, new double3(0, 1, 0).Transform(q), new double3(0, 0, 1).Transform(q), CrateHalfY, CrateHalfZ));
            }
            else if (CargoLift.Has(k))
            {
                doubleQuat q = StarAnt.Body2Ccf(k);
                double3 y = new double3(0, 1, 0).Transform(q), z = new double3(0, 0, 1).Transform(q);
                double3 com = k.CenterOfMassAsmb;
                foreach (Part p in k.Parts.Parts)
                {
                    if (!(p.Template?.Id ?? "").StartsWith("KJHLS_LEG", StringComparison.Ordinal)) continue;
                    double3 m = p.PositionVehicleAsmb - com;
                    double flat = Math.Sqrt(m.Y * m.Y + m.Z * m.Z);
                    if (flat < 0.1) continue;
                    double3 outward = y * (m.Y / flat) + z * (m.Z / flat);
                    walls.Add(new Wall(at + outward * FootR, FootSize));
                    walls.Add(new Wall(at + outward * (FootR - StrutStep), FootSize));
                }
                // the Martian ship's six feet, where its springs have them
                if (MarsBase.MarsLegs.Has(k) && LegSuspension.Get(k)?.Physics is { } legs)
                    foreach (var f in legs.Feet) walls.Add(new Wall(at + y * f.PosBody.Y + z * f.PosBody.Z, MarsFoot));
                // the platform and its ramps, down there: unless it is where it starts or goes
                if (CargoLift.PlatformFootprint(k, out double3 c, out double3 py, out double3 pz, out double hy, out double hz))
                {
                    var plat = new Wall(c, py, pz, hy, hz);
                    if (!plat.Hits(start, 0.1) && !plat.Hits(goal, 0.1)) walls.Add(plat);
                }
            }
            else if (StarAnt.Is(k) && (moving || !StarAnt.IsMoving(k))) walls.Add(new Wall(at, BodyR));
        }
        return walls;
    }

    /// <summary>The way: points on the ground to go through, the last one the goal. If nothing better can be found, straight there.</summary>
    public static double3[] Plan(double3 start, double3 goal, double radius, HashSet<Vehicle> not, bool moving = false)
    {
        try
        {
            double3 up = double3.Normalize(start), flat = goal - start;
            flat -= up * double3.Dot(flat, up);
            double length = flat.Length();
            if (length < 0.3) return new[] { goal };
            double3 e1 = flat / length, e2 = double3.Cross(up, e1);
            List<Wall> walls = Walls(start, goal, not, moving);
            double x0 = -Margin, y0 = -Margin;
            int nx = Math.Min((int)((length + 2 * Margin) / Cell) + 1, MaxCells), ny = Math.Min((int)(2 * Margin / Cell) + 1, MaxCells);
            double3 At(int i, int j) => start + e1 * (x0 + i * Cell) + e2 * (y0 + j * Cell);
            int Idx(int i, int j) => i + j * nx;
            var blocked = new bool[nx * ny];
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    double3 p = At(i, j);
                    foreach (Wall w in walls)
                        if (w.Hits(p, radius)) { blocked[Idx(i, j)] = true; break; }
                }
            int si = Clamp((int)Math.Round(-x0 / Cell), nx), sj = Clamp((int)Math.Round(-y0 / Cell), ny);
            int gi = Clamp((int)Math.Round((length - x0) / Cell), nx), gj = sj;
            (si, sj) = NearestFree(blocked, nx, ny, si, sj);
            (gi, gj) = NearestFree(blocked, nx, ny, gi, gj);
            var cost = new double[nx * ny];
            Array.Fill(cost, double.MaxValue);
            var from = new int[nx * ny];
            Array.Fill(from, -1);
            var open = new PriorityQueue<int, double>();
            int s0 = Idx(si, sj), g0 = Idx(gi, gj);
            cost[s0] = 0;
            open.Enqueue(s0, 0);
            bool found = false;
            while (open.Count > 0)
            {
                int cur = open.Dequeue();
                if (cur == g0) { found = true; break; }
                int ci = cur % nx, cj = cur / nx;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        if (di == 0 && dj == 0) continue;
                        int ni = ci + di, nj = cj + dj;
                        if (ni < 0 || nj < 0 || ni >= nx || nj >= ny) continue;
                        int n = Idx(ni, nj);
                        // no corners cut
                        if (blocked[n] || (di != 0 && dj != 0 && (blocked[Idx(ci + di, cj)] || blocked[Idx(ci, cj + dj)]))) continue;
                        double c = cost[cur] + (di != 0 && dj != 0 ? 1.414 : 1);
                        if (c >= cost[n]) continue;
                        cost[n] = c;
                        from[n] = cur;
                        double ddx = Math.Abs(ni - gi), ddy = Math.Abs(nj - gj);
                        open.Enqueue(n, c + Math.Max(ddx, ddy) + 0.414 * Math.Min(ddx, ddy));
                    }
            }
            if (!found) { Log.Debug("StarAnt nav: no way found, going straight"); return new[] { goal }; }
            var cells = new List<int>();
            for (int c = g0; c >= 0; c = from[c]) cells.Add(c);
            cells.Reverse();
            // pulled straight: from each point, the farthest it can see
            var points = new List<double3>();
            int a = 0;
            while (a < cells.Count - 1)
            {
                int b = cells.Count - 1;
                while (b > a + 1 && !Clear(blocked, nx, cells[a], cells[b])) b--;
                points.Add(At(cells[b] % nx, cells[b] / nx));
                a = b;
            }
            if (points.Count == 0) return new[] { goal };
            points[^1] = goal;
            return points.ToArray();
        }
        catch (Exception ex)
        {
            Log.Debug($"StarAnt nav: {ex.Message}");
            return new[] { goal };
        }
    }

    private static int Clamp(int v, int n) => Math.Clamp(v, 0, n - 1);

    private static (int, int) NearestFree(bool[] blocked, int nx, int ny, int i, int j)
    {
        if (!blocked[i + j * nx]) return (i, j);
        for (int r = 1; r < Math.Max(nx, ny); r++)
            for (int dj = -r; dj <= r; dj++)
                for (int di = -r; di <= r; di++)
                {
                    if (Math.Max(Math.Abs(di), Math.Abs(dj)) != r) continue;
                    int a = i + di, b = j + dj;
                    if (a >= 0 && b >= 0 && a < nx && b < ny && !blocked[a + b * nx]) return (a, b);
                }
        return (i, j);
    }

    private static bool Clear(bool[] blocked, int nx, int from, int to)
    {
        int x0 = from % nx, y0 = from / nx, x1 = to % nx, y1 = to / nx, steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) * 2;
        for (int k = 1; k < steps; k++)
        {
            int x = (int)Math.Round(x0 + (x1 - x0) * (double)k / steps), y = (int)Math.Round(y0 + (y1 - y0) * (double)k / steps);
            if (blocked[x + y * nx]) return false;
        }
        return true;
    }
}
