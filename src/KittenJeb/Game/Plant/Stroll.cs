using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace KittenJeb.Game.Starfactory;

/// <summary>
/// A walk about the Starfactory (user 12-27: "paseando por la zona de producción ... sin yo tocar nada"): from one place worth a look to the next, round machines,
/// columns and carts, a while standing at each. Only sums, no KSA: tested outside the game (StoreCheck, STROLL=1).
/// </summary>
internal sealed class Stroll
{
    /// <summary>The floor he walks on: the hall and the ground before its open side, in the site's own frame; a square a metre.</summary>
    public const int F0 = 40, L0 = -160, W = 326, H = 222;
    public const double Pace = 0.80, Body = 0.45;
    private const double Clear = 1.2, CartR = 7.0;
    /// <summary>A place to stand at, and what is looked at from there.</summary>
    public readonly record struct Stop(FL At, FL Look, string Name);

    private readonly float[] _free = new float[W * H];
    private readonly bool[] _reach = new bool[W * H];
    private readonly double[] _lanes;
    public readonly List<Stop> Stops = new();
    private readonly Random _r;
    private readonly Queue<int> _last = new();

    public FL At;
    /// <summary>Which way he faces, rad, from f towards l.</summary>
    public double Yaw;
    public double Speed;
    public string Doing = "";
    /// <summary>Seconds he still stands here.</summary>
    public double Rest;
    public int Next { get; private set; } = -1;
    private List<FL>? _path;
    private int _i;
    private double _held;
    /// <summary>The way is looked for beside the game (some ms); tests want it at once.</summary>
    public bool AtOnce;
    private Task<List<FL>?>? _seek;
    private int _to;

    /// <summary>free: how much room there is round a point (m). things: the stations worth a look. lanes: the l of each row, where the carts go along.</summary>
    public Stroll(Func<FL, double> free, IEnumerable<(FL at, string name)> things, IEnumerable<double> lanes, int seed)
    {
        _r = new Random(seed);
        _lanes = lanes.ToArray();
        for (int j = 0; j < H; j++) for (int i = 0; i < W; i++) _free[j * W + i] = (float)free(Mid(i, j));
        // the ground that hangs together with the hall's wide aisle
        int start = Near(new FL(90, -10), k => _free[k] >= 3);
        if (start < 0) return;
        var q = new Queue<int>(); q.Enqueue(start); _reach[start] = true;
        while (q.Count > 0)
        {
            int k = q.Dequeue();
            foreach (var (n, _) in Around(k)) if (!_reach[n] && _free[n] >= Clear) { _reach[n] = true; q.Enqueue(n); }
        }
        foreach (var (at, name) in things)
        {
            // from where one sees it well: some metres off, out of the carts' way
            int best = -1; double least = double.PositiveInfinity;
            for (int a = 0; a < 24; a++)
                for (double d = 8; d <= 15; d += 1)
                {
                    int k = Cell(new FL(at.F + d * Math.Cos(a * Math.PI / 12), at.L + d * Math.Sin(a * Math.PI / 12)));
                    if (k < 0 || !_reach[k] || _free[k] < 1.8 || InLane(MidOf(k)) > 0) continue;
                    double c = Math.Abs(d - 10) + _r.NextDouble() * 1.5;
                    if (c < least) { least = c; best = k; }
                }
            if (best >= 0) Stops.Add(new Stop(MidOf(best), at, name));
        }
        if (Stops.Count == 0) return;
        Next = _r.Next(Stops.Count);
        Arrive();
        Yaw = Towards(Stops[Next].Look);
    }

    public bool Able => Stops.Count > 1;
    public double Free(FL p) => Cell(p) is >= 0 and int k ? _free[k] : 0;

    private static FL Mid(int i, int j) => new(F0 + i + 0.5, L0 + j + 0.5);
    private static FL MidOf(int k) => Mid(k % W, k / W);
    private static int Cell(FL p)
    {
        int i = (int)Math.Floor(p.F - F0), j = (int)Math.Floor(p.L - L0);
        return i < 0 || j < 0 || i >= W || j >= H ? -1 : j * W + i;
    }
    private static double Dist(FL a, FL b) => Math.Sqrt((a.F - b.F) * (a.F - b.F) + (a.L - b.L) * (a.L - b.L));
    private double Towards(FL p) => Math.Atan2(p.L - At.L, p.F - At.F);
    private static double Wrap(double a) => Math.IEEERemainder(a, 2 * Math.PI);

    /// <summary>1 on the middle of a row, where the carts go, 0 out of their way.</summary>
    private double InLane(FL p)
    {
        double d = double.PositiveInfinity;
        foreach (double l in _lanes) d = Math.Min(d, Math.Abs(p.L - l));
        return Math.Clamp((CartR - d) / 2, 0, 1);
    }

    private int Near(FL p, Func<int, bool> ok)
    {
        int best = -1; double least = 900;
        for (int k = 0; k < W * H; k++) if (ok(k) && Dist(MidOf(k), p) is var d && d < least) { least = d; best = k; }
        return best;
    }

    private static IEnumerable<(int, double)> Around(int k)
    {
        int i = k % W, j = k / W;
        for (int dj = -1; dj <= 1; dj++)
            for (int di = -1; di <= 1; di++)
                if ((di != 0 || dj != 0) && i + di >= 0 && i + di < W && j + dj >= 0 && j + dj < H) yield return ((j + dj) * W + i + di, di != 0 && dj != 0 ? Math.Sqrt(2) : 1);
    }

    /// <summary>The way there, or null. carts: what stands or goes about now.</summary>
    public List<FL>? Way(FL from, FL to, IReadOnlyList<FL> carts)
    {
        int a = Near(from, k => _reach[k]), b = Cell(to);
        if (a < 0 || b < 0 || !_reach[b]) return null;
        var g = new double[W * H]; Array.Fill(g, double.PositiveInfinity); g[a] = 0;
        var back = new int[W * H]; Array.Fill(back, -1);
        var open = new PriorityQueue<int, double>(); open.Enqueue(a, 0);
        var done = new bool[W * H];
        var by = new bool[W * H];                                        // where a cart is, but for one he stands beside
        foreach (FL c in carts)
        {
            if (Dist(c, from) < CartR) continue;
            for (int j = (int)-CartR - 1; j <= CartR + 1; j++) for (int i = (int)-CartR - 1; i <= CartR + 1; i++) if (Cell(new FL(c.F + i, c.L + j)) is >= 0 and int k && Dist(MidOf(k), c) < CartR) by[k] = true;
        }
        while (open.TryDequeue(out int k, out _))
        {
            if (done[k]) continue;
            done[k] = true;
            if (k == b) break;
            foreach (var (n, d) in Around(k))
            {
                if (!_reach[n] || done[n] || by[n]) continue;
                FL p = MidOf(n);
                double c = g[k] + d * (1 + Math.Max(0, 2.5 - _free[n]) + 3 * InLane(p));          // rather with some room, and straight over the carts' way
                if (g[n] <= c) continue;
                g[n] = c; back[n] = k; open.Enqueue(n, c + Dist(p, to));
            }
        }
        if (!done[b]) return null;
        var cells = new List<FL> { MidOf(b) };
        for (int k = back[b]; k >= 0; k = back[k]) cells.Add(MidOf(k));
        cells.Reverse();
        // corners only where they are needed
        var way = new List<FL> { from };
        int at = 0;
        while (at < cells.Count - 1)
        {
            int far = at + 1;
            for (int t = Math.Min(cells.Count - 1, at + 40); t > at + 1; t--) if (Straight(cells[at], cells[t], carts)) { far = t; break; }
            way.Add(cells[at = far]);
        }
        return way;
    }

    private bool Straight(FL a, FL b, IReadOnlyList<FL> carts)
    {
        double d = Dist(a, b);
        for (double s = 0; s <= d; s += 0.4)
        {
            FL p = new(a.F + (b.F - a.F) * s / d, a.L + (b.L - a.L) * s / d);
            if (Cell(p) is var k && (k < 0 || !_reach[k])) return false;
            if (InLane(p) > 0 && Math.Abs(b.F - a.F) > Math.Abs(b.L - a.L)) return false;
            foreach (FL c in carts) if (Dist(c, p) < CartR && Dist(c, a) >= CartR) return false;
        }
        return true;
    }

    private void Arrive()
    {
        At = Next >= 0 && _path == null ? Stops[Next].At : At;
        _path = null; Speed = 0;
        Rest = 14 + 22 * _r.NextDouble();
        Doing = "looking at " + Stops[Next].Name;
        _last.Enqueue(Next);
        while (_last.Count > Math.Min(6, Stops.Count - 1)) _last.Dequeue();
    }

    /// <summary>dt seconds later. eye: who looks at him from near by, null nobody: standing, he turns to them.</summary>
    public void Step(double dt, IReadOnlyList<FL> carts, FL? eye)
    {
        if (!Able || !(dt > 0)) return;
        dt = Math.Min(dt, 0.25);
        if (_path == null)
        {
            Speed = Math.Max(0, Speed - 2 * dt);
            Turn(Towards(eye ?? Stops[Next].Look), 1.6, dt);
            if ((Rest -= dt) > 0) return;
            if (_seek != null)
            {
                if (!_seek.IsCompleted) return;
                List<FL>? w = _seek.IsCompletedSuccessfully ? _seek.Result : null;
                _seek = null;
                if (w is { Count: > 1 }) { Next = _to; _path = w; _i = 1; _held = 0; Doing = "on the way to " + Stops[_to].Name; }
                else Rest = 5;
                return;
            }
            // the next place: rather not the farthest ones, none of the last
            int to = Enumerable.Range(0, Stops.Count).Where(i => !_last.Contains(i)).OrderBy(i => Dist(Stops[i].At, At) * (0.4 + _r.NextDouble())).FirstOrDefault(-1);
            if (to < 0) { Rest = 5; return; }
            _to = to;
            FL from = At; var there = new List<FL>(carts);
            _seek = AtOnce ? Task.FromResult(Way(from, Stops[to].At, there)) : Task.Run(() => Way(from, Stops[to].At, there));
            return;
        }
        FL goal = _path[_i];
        while (Dist(At, goal) < (_i == _path.Count - 1 ? 0.15 : 0.5))
        {
            if (++_i >= _path.Count) { Arrive(); return; }
            goal = _path[_i];
        }
        double off = Math.Abs(Wrap(Towards(goal) - Yaw));
        Turn(Towards(goal), 2.4, dt);
        // a cart that comes along goes first, he waits beside its way; already on its way he makes haste
        bool wait = false, on = InLane(At) > 0.5, haste = false;
        foreach (FL c in carts)
        {
            double d = Dist(c, At);
            if (d > CartR + 8) continue;
            if (on) haste = true;
            else if (Math.Abs(c.L - At.L) > 3 && Math.Abs(Wrap(Towards(c) - Yaw)) < 1.4) wait = true;
        }
        _held = wait ? _held + dt : 0;
        if (_held > 45) { _path = null; Rest = 0; Speed = 0; _held = 0; return; }
        double want = wait || off > 1.0 ? 0 : (haste ? 1.7 : 1) * Pace * Math.Clamp(1.2 - off, 0.35, 1);
        Speed += Math.Clamp(want - Speed, -2.5 * dt, 1.2 * dt);
        double left = Dist(At, goal), go = Math.Min(Speed * dt, left);
        if (left > 1e-6) At = new FL(At.F + (goal.F - At.F) * go / left, At.L + (goal.L - At.L) * go / left);
    }

    private void Turn(double to, double rate, double dt) => Yaw = Wrap(Yaw + Math.Clamp(Wrap(to - Yaw), -rate * dt, rate * dt));
}
