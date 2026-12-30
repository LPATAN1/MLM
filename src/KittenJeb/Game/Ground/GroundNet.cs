using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace KittenJeb.Game.GroundCrew;

/// <summary>A point of the launch site and the way to the factory: metres east and north of Pad 2's mount.</summary>
internal readonly record struct Pt(double E, double N)
{
    public static Pt operator +(Pt a, Pt b) => new(a.E + b.E, a.N + b.N);
    public static Pt operator -(Pt a, Pt b) => new(a.E - b.E, a.N - b.N);
    public static Pt operator *(Pt a, double k) => new(a.E * k, a.N * k);
    public double Len => Math.Sqrt(E * E + N * N);
    /// <summary>One metre towards this heading (rad, east towards north).</summary>
    public static Pt Dir(double h) => new(Math.Cos(h), Math.Sin(h));
    public double Head => Math.Atan2(N, E);
}

/// <summary>A place for a stand: beside a tower (slot), in the yard, or at the factory. Driven into along its heading.</summary>
internal sealed record Spot(string Id, string Kind, Pt At, double Head, string Node);

/// <summary>
/// The ways the transporters know (tools/starfactory/net.py -> net.json, yard.bin): a graph of measured lanes, and how much free ground there is round
/// every metre of the launch site. No KSA in here: it is tested outside the game (tools/starfactory/GroundBench).
/// </summary>
internal sealed class GroundNet
{
    /// <summary>The straight a transporter needs to get out from under a stand, and in.</summary>
    public const double Lane = 26;
    private sealed record Edge(string A, string B, Pt[] P, double Len);

    public readonly Dictionary<string, Pt> Nodes = new();
    public readonly List<Spot> Spots = new();
    private readonly List<Edge> _edges = new();
    /// <summary>The lanes, to be drawn.</summary>
    public IEnumerable<Pt[]> Ways { get { foreach (Edge e in _edges) yield return e.P; } }
    private int _x0, _y0, _w, _h;
    private byte[] _free = Array.Empty<byte>();
    /// <summary>The production site's own map (tools/starfactory/sitemap.py): walls, columns, fixed stands and machines, in its own frame (f, l), half a metre a cell.</summary>
    private int _sf, _sl, _sw, _sh;
    private double _sg = 0.5;
    private byte[] _site = Array.Empty<byte>();
    private static readonly double Cs = Math.Cos(46.3 * Math.PI / 180), Ss = Math.Sin(46.3 * Math.PI / 180);

    /// <summary>Massey's own map (tools/masseys/net2.py), a metre a cell, from its south-west corner.</summary>
    private double _me, _mn;
    private int _mw, _mh;
    private byte[] _massey = Array.Empty<byte>();

    public static GroundNet Load(string dir)
    {
        var g = new GroundNet();
        using (var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "net.json"))))
        {
            JsonElement r = d.RootElement;
            Pt P(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble());
            foreach (var n in r.GetProperty("nodes").EnumerateObject()) g.Nodes[n.Name] = P(n.Value);
            foreach (var e in r.GetProperty("edges").EnumerateArray())
            {
                var l = new List<Pt>();
                foreach (var p in e.GetProperty("pts").EnumerateArray()) l.Add(P(p));
                g.AddEdge(e.GetProperty("a").GetString()!, e.GetProperty("b").GetString()!, l);
            }
            foreach (var s in r.GetProperty("spots").EnumerateArray())
                g.Spots.Add(new Spot(s.GetProperty("id").GetString()!, s.GetProperty("kind").GetString()!, P(s.GetProperty("at")), s.GetProperty("head").GetDouble() * Math.PI / 180, s.GetProperty("node").GetString()!));
        }
        string f = Path.Combine(dir, "yard.bin");
        if (File.Exists(f))
        {
            using var z = new GZipStream(File.OpenRead(f), CompressionMode.Decompress);
            using var b = new BinaryReader(z);
            g._x0 = b.ReadInt32(); g._y0 = b.ReadInt32(); g._w = b.ReadInt32(); g._h = b.ReadInt32();
            g._free = b.ReadBytes(g._w * g._h);
        }
        f = Path.Combine(dir, "site.bin");
        if (File.Exists(f))
        {
            using var z = new GZipStream(File.OpenRead(f), CompressionMode.Decompress);
            using var b = new BinaryReader(z);
            g._sf = b.ReadInt32(); g._sl = b.ReadInt32(); g._sw = b.ReadInt32(); g._sh = b.ReadInt32(); g._sg = b.ReadDouble();
            g._site = b.ReadBytes(g._sw * g._sh);
        }
        f = Path.Combine(dir, "massey.bin");
        if (File.Exists(f))
        {
            using var z = new GZipStream(File.OpenRead(f), CompressionMode.Decompress);
            using var b = new BinaryReader(z);
            double e = b.ReadDouble(), n = b.ReadDouble();
            g._me = e + b.ReadInt32(); g._mn = n + b.ReadInt32(); g._mw = b.ReadInt32(); g._mh = b.ReadInt32();
            g._massey = b.ReadBytes(g._mw * g._mh);
        }
        return g;
    }

    private void AddEdge(string a, string b, List<Pt> p)
    {
        double len = 0;
        for (int i = 1; i < p.Count; i++) len += (p[i] - p[i - 1]).Len;
        _edges.Add(new Edge(a, b, p.ToArray(), len));
    }

    public Spot? Find(string id) => Spots.Find(s => s.Id == id);

    /// <summary>Free ground round a point (m, up to 25.5). Beyond the launch site and the production site: open country.</summary>
    public double Free(Pt p)
    {
        int i = (int)Math.Floor(p.E) - _x0, j = (int)Math.Floor(p.N) - _y0;
        if (i >= 0 && j >= 0 && i < _w && j < _h && _free.Length > 0) return _free[j * _w + i] / 10.0;
        if (_massey.Length > 0 && p.E < -5000)
        {
            i = (int)Math.Floor(p.E - _me); j = (int)Math.Floor(p.N - _mn);
            return i < 0 || j < 0 || i >= _mw || j >= _mh ? 25.5 : _massey[j * _mw + i] / 10.0;
        }
        if (_site.Length == 0) return 25.5;
        i = (int)Math.Floor((p.E * Cs + p.N * Ss + 2900 - _sf) / _sg); j = (int)Math.Floor((-p.E * Ss + p.N * Cs - 1400 - _sl) / _sg);
        return i < 0 || j < 0 || i >= _sw || j >= _sh ? 25.5 : _site[j * _sw + i] / 10.0;
    }

    // ------------------------------------------------------------------ the way
    /// <summary>
    /// The line a transporter's middle follows, a point every metre: from where it stands to a pose. `under`: it stands under something and must come out
    /// along its own length first. Null: no way.
    /// </summary>
    public List<Pt>? Way(Pt from, double head, bool under, Pt to, double toHead, string? toNode = null, string? fromNode = null)
    {
        // both ends may be left (reached) by either end of a train: the shorter whole way of those with room
        List<Pt>? best = null; double least = double.PositiveInfinity;
        bool atA = fromNode != null && Nodes.TryGetValue(fromNode, out Pt fn) && (fn - from).Len < 0.6, atB = toNode != null && Nodes.TryGetValue(toNode, out Pt tn) && (tn - to).Len < 0.6;
        var ends = new List<(Pt at, List<Edge> tied)>();
        if (!atB) foreach (Pt e in Exits(to, toHead)) { var tied = new List<Edge>(); if (Join(e, "#b", tied)) ends.Add((e, tied)); }
        foreach (Pt o in atA || !under ? new List<Pt> { from } : Exits(from, head))
        {
            var tied = new List<Edge>();
            if (!atA && !Join(o, "#a", tied)) continue;
            foreach (var (e, more) in atB ? new List<(Pt, List<Edge>)> { (to, new()) } : ends)
            {
                var extra = new List<Edge>(tied); extra.AddRange(more);
                var mid = Dijkstra(atA ? fromNode! : "#a", atB ? toNode! : "#b", extra);
                if (mid == null) continue;
                var line = new List<Pt> { from };
                if (!atA && under) line.Add(o);
                line.AddRange(mid);
                if (!atB) line.Add(to);
                line = Even(line);
                double len = line.Count + 25 * Cusps(line).Count;
                if (len < least) { least = len; best = line; }
            }
        }
        return best == null ? null : Roomier(Smooth(best, 5));
    }

    /// <summary>Where a way doubles back on itself: it stops there and goes on with its other end first.</summary>
    public static List<int> Cusps(List<Pt> p)
    {
        var l = new List<int>();
        for (int i = 2; i < p.Count - 2; i++)
        {
            Pt a = p[i] - p[i - 2], b = p[i + 2] - p[i];
            if (a.E * b.E + a.N * b.N < -0.5 * a.Len * b.Len && (l.Count == 0 || i - l[^1] > 6)) l.Add(i);
        }
        return l;
    }

    /// <summary>The line moved a little to the middle of narrow passages. Its ends stay.</summary>
    private List<Pt> Roomier(List<Pt> p)
    {
        int n = p.Count;
        for (int it = 0; it < 40; it++)
        {
            var q = p.ToArray(); bool any = false;
            for (int i = 20; i < n - 20; i++)
            {
                if (Free(p[i]) >= 10.5) continue;
                any = true;
                const double D = 1.5;
                Pt g = new(Free(p[i] + new Pt(D, 0)) - Free(p[i] - new Pt(D, 0)), Free(p[i] + new Pt(0, D)) - Free(p[i] - new Pt(0, D)));
                if (g.Len > 0.05) q[i] = p[i] + g * (0.12 / Math.Max(g.Len, 1));
            }
            if (!any) return p;
            for (int i = 3; i < n - 3; i++) p[i] = (q[i - 2] + q[i - 1] + q[i] + q[i + 1] + q[i + 2]) * 0.2;
        }
        return Even(p);
    }

    /// <summary>
    /// The heading at each metre of a way (user 12-27: "giran en sitios cuando pueden ir marcha atrás"). Every wheel steers: a train goes either end first and
    /// sideways too. The quickest of all: a turn costs its time, going sideways is slower, room has to be left to all that stands there. Along its own length only
    /// where it begins and ends. h0: its heading now; toHead: the place's, either end first unless `exact` is given. others: E, N, heading, transporter?, stand?
    /// </summary>
    public double[] Plan(List<Pt> p, double h0, double standHalf, double toHead, double? exact, IReadOnlyList<double[]> others)
    {
        const int Half = 72, K = 110, W = 2 * K + 1, Most = 4; const double Da = Math.PI / Half, Want = 1.2;
        int n = p.Count;
        double v = standHalf > 0 ? GroundYard.VLoaded : GroundYard.VEmpty, yaw = (standHalf > 0 ? 3.0 : 5.0) * Math.PI / 180;
        var step = new double[Most + 1];
        for (int d = 0; d <= Most; d++) step[d] = Math.Max(1 / v, d * Da / yaw) + d * Da * 14;
        var cost = new double[W]; var next = new double[W]; var via = new sbyte[n, W]; var here = new double[Half];
        Array.Fill(cost, 1e9); cost[K] = 0;
        bool along = Math.Abs(GroundYard.Half(GroundYard.Tangent(p, 4) - h0)) < 0.26, into = Math.Abs(GroundYard.Half(GroundYard.Tangent(p, n - 5) - toHead)) < 0.26;
        for (int i = 1; i < n; i++)
        {
            double h = GroundYard.Tangent(p, i);
            bool near = Free(p[i]) < GroundYard.HalfLength + 4;
            var by = new List<double[]>();
            foreach (double[] o in others) if ((new Pt(o[0], o[1]) - p[i]).Len < 30) by.Add(o);
            for (int m = 0; m < Half; m++)
            {
                double a = h0 + m * Da, c = 1.2 / v * Math.Abs(Math.Sin(a - h));
                if (near)
                {
                    double room = double.PositiveInfinity; Pt fore = Pt.Dir(h) * 0.5;
                    foreach (Pt q in GroundYard.Outline(p[i], a, standHalf)) room = Math.Min(room, Math.Min(Free(q), Math.Min(Free(q + fore), Free(q - fore))));      // and half a metre on either side: a corner must not slip between two points
                    if (room < Want) c += 40 * (Want - room) * (Want - room) + (room < 0.35 ? 400 : 0);
                }
                foreach (double[] o in by) if (GroundYard.Touch(p[i], a, true, standHalf > 0, new Pt(o[0], o[1]), o[2], o[3] > 0, o[4] > 0, 1.2)) c += 400;
                if (into && i >= n - 16) c += 400 * Math.Max(0, Math.Abs(GroundYard.Half(a - toHead)) - Da * 0.51);
                here[m] = c;
            }
            for (int k = 0; k < W; k++)
            {
                double best = double.PositiveInfinity; int bj = k;
                for (int j = Math.Max(0, k - Most); j <= Math.Min(W - 1, k + Most); j++) { double q = cost[j] + step[Math.Abs(j - k)]; if (q < best) { best = q; bj = j; } }
                next[k] = best + here[((k - K) % Half + Half) % Half] + (along && i < 16 ? 400 * Da * Math.Abs(k - K) : 0); via[i, k] = (sbyte)(bj - k);
            }
            (cost, next) = (next, cost);
        }
        int z = K; double low = double.PositiveInfinity;
        for (int k = 0; k < W; k++)
        {
            double a = h0 + (k - K) * Da, off = exact is { } x ? Math.Abs(GroundYard.Wrap(a - x)) : Math.Abs(GroundYard.Half(a - toHead)), c = cost[k] + (off > Da * 0.51 ? (exact != null ? 1e6 : 1e3) * off : 0);
            if (c < low) { low = c; z = k; }
        }
        var o1 = new double[n];
        for (int i = n - 1; i >= 0; i--) { o1[i] = h0 + (z - K) * Da; if (i > 0) z += via[i, z]; }
        // the steps of the search rounded off, the last bit up to the place's own heading
        double rest = GroundYard.Half(toHead - o1[n - 1]); if (Math.Abs(rest) > Da) rest = 0;
        var r = new double[n];
        for (int i = 0; i < n; i++)
        {
            int w = Math.Min(2, Math.Min(i, n - 1 - i)); double s = 0;
            for (int j = i - w; j <= i + w; j++) s += o1[j];
            r[i] = s / (2 * w + 1) + rest * Math.Clamp((i - (n - 24)) / 12.0, 0, 1);
        }
        return r;
    }

    /// <summary>26 m out along its length, by the ends that have room (at least one).</summary>
    private List<Pt> Exits(Pt at, double head)
    {
        var l = new List<(double room, Pt p)>();
        foreach (int s in new[] { 1, -1 })
        {
            Pt u = Pt.Dir(head) * s; double room = double.PositiveInfinity;
            for (double t = 8; t <= Lane + 6; t += 1) room = Math.Min(room, Free(at + u * t));
            l.Add((room, at + u * Lane));
        }
        l.Sort((a, b) => b.room.CompareTo(a.room));
        if (l[1].room < Math.Min(8, l[0].room - 0.01)) l.RemoveAt(1);
        return l.ConvertAll(q => q.p);
    }

    /// <summary>A point tied to the nearest lanes: straight when free, else round the obstacles.</summary>
    private bool Join(Pt p, string name, List<Edge> extra)
    {
        var near = new List<(double d, Edge e, int i)>();
        foreach (Edge e in _edges)
        {
            int k = 0; double d = double.PositiveInfinity;
            for (int i = 0; i < e.P.Length; i++) { double q = (e.P[i] - p).Len; if (q < d) { d = q; k = i; } }
            near.Add((d, e, k));
        }
        near.Sort((x, y) => x.d.CompareTo(y.d));
        bool ok = false;
        foreach (var (d, e, i) in near)
        {
            if (ok && d > 5) break;
            var lead = Line(p, e.P[i]) ?? Around(p, e.P[i]);
            if (lead == null) continue;
            var back = new List<Pt>(lead); for (int k = i; k >= 0; k--) back.Add(e.P[k]);
            var fwd = new List<Pt>(lead); for (int k = i; k < e.P.Length; k++) fwd.Add(e.P[k]);
            extra.Add(Make(name, e.A, back)); extra.Add(Make(name, e.B, fwd));
            ok = true;
        }
        return ok;
    }

    private static Edge Make(string a, string b, List<Pt> p) { double l = 0; for (int i = 1; i < p.Count; i++) l += (p[i] - p[i - 1]).Len; return new Edge(a, b, p.ToArray(), l); }

    private List<Pt>? Line(Pt a, Pt b)
    {
        double l = (b - a).Len;
        for (double t = 0; t < l; t += 1) if (Free(a + (b - a) * (t / l)) < 7.5) return null;
        return new List<Pt> { a, b };
    }

    /// <summary>A* over the free map, two metres a step.</summary>
    private List<Pt>? Around(Pt a, Pt b)
    {
        const double S = 2;
        (int, int) C(Pt p) => ((int)Math.Round(p.E / S), (int)Math.Round(p.N / S));
        Pt Q((int, int) c) => new(c.Item1 * S, c.Item2 * S);
        var s = C(a); var z = C(b);
        if (s == z) return new List<Pt> { a, b };
        var g = new Dictionary<(int, int), double> { [s] = 0 };
        var par = new Dictionary<(int, int), (int, int)>();
        var open = new PriorityQueue<(int, int), double>();
        open.Enqueue(s, 0);
        var done = new HashSet<(int, int)>();
        while (open.TryDequeue(out var c, out _) && done.Count < 60000)
        {
            if (c == z)
            {
                var l = new List<Pt> { b };
                for (var k = c; k != s; k = par[k]) if (k != z) l.Add(Q(k));
                l.Add(a); l.Reverse();
                return Smooth(Even(l), 4);
            }
            if (!done.Add(c)) continue;
            for (int i = -1; i <= 1; i++)
                for (int j = -1; j <= 1; j++)
                {
                    if (i == 0 && j == 0) continue;
                    var n = (c.Item1 + i, c.Item2 + j);
                    double f = Free(Q(n));
                    if (f < 7.5 && (Q(n) - a).Len > 6 && (Q(n) - b).Len > 6) continue;
                    double v = g[c] + S * Math.Sqrt(i * i + j * j) * (1 + 3 / Math.Max(f - 6.5, 1));
                    if (g.TryGetValue(n, out double o) && o <= v) continue;
                    g[n] = v; par[n] = c;
                    open.Enqueue(n, v + (Q(n) - b).Len);
                }
        }
        return null;
    }

    private List<Pt>? Dijkstra(string a, string b, List<Edge> extra)
    {
        if (a == b) return new List<Pt>();
        // both ends on the same lane: the piece between them, not by way of its nodes
        List<Pt>? direct = null; double dl = double.PositiveInfinity;
        if (a == "#a" && b == "#b")
            foreach (Edge x in extra) foreach (Edge y in extra)
                if (x.A == "#a" && y.A == "#b" && x.B == y.B)
                {
                    // the two run to the same node: where the shorter one's lane begins on the longer one
                    int hit = Array.FindIndex(x.P, q => (q - y.P[^1]).Len > 1 && Array.Exists(y.P, w => (w - q).Len < 0.01));
                    if (hit < 0) continue;
                    int j = Array.FindIndex(y.P, w => (w - x.P[hit]).Len < 0.01);
                    var l = new List<Pt>(); for (int i = 0; i <= hit; i++) l.Add(x.P[i]); for (int i = j; i >= 0; i--) l.Add(y.P[i]);
                    double len = 0; for (int i = 1; i < l.Count; i++) len += (l[i] - l[i - 1]).Len;
                    if (len < dl) { dl = len; direct = l; }
                }
        var dist = new Dictionary<string, double> { [a] = 0 };
        var via = new Dictionary<string, (Edge e, string from)>();
        var open = new PriorityQueue<string, double>(); open.Enqueue(a, 0);
        var all = new List<Edge>(_edges); all.AddRange(extra);
        while (open.TryDequeue(out string? c, out double d))
        {
            if (d > dist[c] + 1e-9) continue;
            if (c == b) break;
            foreach (Edge e in all)
            {
                string? o = e.A == c ? e.B : e.B == c ? e.A : null;
                if (o == null) continue;
                double v = d + e.Len;
                if (dist.TryGetValue(o, out double old) && old <= v) continue;
                dist[o] = v; via[o] = (e, c); open.Enqueue(o, v);
            }
        }
        if (!dist.TryGetValue(b, out double total) || total > dl) return direct;
        var back = new List<Pt>();
        for (string k = b; k != a; k = via[k].from)
        {
            Edge e = via[k].e;
            var p = new List<Pt>(e.P);
            if (e.B == k) p.Reverse();
            back.AddRange(p);
        }
        back.Reverse();
        return back;
    }

    public static List<Pt> Even(List<Pt> p, double step = 1)
    {
        var o = new List<Pt> { p[0] };
        double left = step;
        for (int i = 1; i < p.Count; i++)
        {
            Pt a = p[i - 1], d = p[i] - a; double l = d.Len, t = 0;
            if (l < 1e-9) continue;
            while (l - t >= left) { t += left; o.Add(a + d * (t / l)); left = step; }
            left -= l - t;
        }
        if ((o[^1] - p[^1]).Len > 0.3) o.Add(p[^1]); else o[^1] = p[^1];
        return o;
    }

    /// <summary>Corners rounded; the first and last metres stay as they are.</summary>
    private static List<Pt> Smooth(List<Pt> p, double w)
    {
        int n = p.Count, r = (int)(3 * w);
        var o = new List<Pt>(n);
        for (int i = 0; i < n; i++)
        {
            int k = Math.Min(r, Math.Min(i, n - 1 - i));             // symmetric at the ends: they do not move
            double se = 0, sn = 0, ss = 0;
            for (int j = -k; j <= k; j++) { double g = Math.Exp(-0.5 * j * j / (w * w)); se += p[i + j].E * g; sn += p[i + j].N * g; ss += g; }
            o.Add(new Pt(se / ss, sn / ss));
        }
        return Even(o);
    }
}
