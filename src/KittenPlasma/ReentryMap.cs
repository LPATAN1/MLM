using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Brutal.Numerics;
using KSA;

namespace KittenPlasma;

/// <summary>
/// The outside of a vehicle as the re-entry gas needs it (ReentryShaders): its outer skin once (points on what a flood from outside can touch,
/// worked out off the main thread), and from it, some ten times a second, a map seen along the flow - where the air meets it first, where it ends,
/// how far each cell is from the silhouette's edge. Tanks, COPVs and stringers inside are not in it. The flaps move with their own parts.
/// </summary>
internal sealed class ReentryMap
{
    public const int NU = 128, NV = 64, Header = 4, Anchors = Header + NU * NV / 4;

    // ---- the skin
    private sealed class Skin { public Part[] Owners = Array.Empty<Part>(); public int[] Owner = Array.Empty<int>(); public float3[] Local = Array.Empty<float3>(); public float Size; }
    private volatile Skin? _skin;
    private Task? _task;
    private int _parts = -1;

    // ---- the map (assembly frame)
    public bool Ready { get; private set; }
    public double3 Center, U, V, F;
    public double HalfU, HalfV, ZMin, ZMax, Inner = 4.5;
    public readonly uint[] Cells = new uint[NU * NV * 2];
    private long _at;
    public static double LastMs;
    public string Status = "";

    /// <summary>Main thread, every frame there is plasma. u: the way the vehicle moves through the air (assembly frame).</summary>
    public void Update(Vehicle v, double3 u, double3 center, double3 size)
    {
        if (_parts != v.Parts.Count && (_task == null || _task.IsCompleted)) StartSkin(v);
        var skin = _skin;
        if (skin == null || skin.Local.Length == 0) return;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Ready && (now - _at) / (double)System.Diagnostics.Stopwatch.Frequency < 0.08 && double3.Dot(u, F) > 0.99995) { Ease(now); return; }
        _at = now;
        var mats = new float4x4[skin.Owners.Length];
        for (int i = 0; i < mats.Length; i++) mats[i] = float4x4.Pack(skin.Owners[i].MatrixAsmb2VehicleAsmb);
        Build(skin, mats, u, center, size);
        Ease(now);
        LastMs = (System.Diagnostics.Stopwatch.GetTimestamp() - now) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }

    private void StartSkin(Vehicle v)
    {
        _parts = v.Parts.Count;
        var tris = new List<(Part owner, float3 a, float3 b, float3 c, float area)>();
        foreach (Part p in v.Parts.Parts)
        {
            if (VehicleShape.Folded(p)) continue;
            VehicleShape.AddMeshes(p, tris);
            foreach (Part sp in p.SubParts) VehicleShape.AddMeshes(sp, tris);
        }
        var index = new Dictionary<Part, int>();
        var owners = new List<Part>();
        var mats = new List<float4x4>();
        foreach (var t in tris)
            if (index.TryAdd(t.owner, owners.Count)) { owners.Add(t.owner); mats.Add(float4x4.Pack(t.owner.MatrixAsmb2VehicleAsmb)); }
        string id = v.Id;
        _task = Task.Run(() =>
        {
            try
            {
                var s = MakeSkin(tris, index, owners.ToArray(), mats.ToArray());
                _skin = s;
                Log.Info($"re-entry skin of '{id}': {s.Local.Length} outside points from {tris.Count} triangles, {s.Size:0.00} m apart");
            }
            catch (Exception ex) { Log.Error("re-entry skin", ex); }
        });
    }

    private static Skin MakeSkin(List<(Part owner, float3 a, float3 b, float3 c, float area)> tris, Dictionary<Part, int> index, Part[] owners, float4x4[] mats)
    {
        var skin = new Skin { Owners = owners };
        if (tris.Count == 0) return skin;
        float3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var t in tris)
        {
            float4x4 m = mats[index[t.owner]];
            foreach (float3 q in new ReadOnlySpan<float3>(new[] { t.a, t.b, t.c }))
            {
                float3 p = q.Transform(m);
                if (!float.IsFinite(p.X + p.Y + p.Z)) continue;
                lo = new float3(Math.Min(lo.X, p.X), Math.Min(lo.Y, p.Y), Math.Min(lo.Z, p.Z));
                hi = new float3(Math.Max(hi.X, p.X), Math.Max(hi.Y, p.Y), Math.Max(hi.Z, p.Z));
            }
        }
        float3 ext = hi - lo;
        float h = Math.Clamp(Math.Max(ext.X, Math.Max(ext.Y, ext.Z)) / 120f, 0.08f, 1.5f);
        int nx = (int)(ext.X / h) + 4, ny = (int)(ext.Y / h) + 4, nz = (int)(ext.Z / h) + 4;
        var own = new int[nx * ny * nz];                 // 0 empty, owner + 1 a wall, -1 the open air
        var loc = new float3[own.Length];
        foreach (var t in tris)
        {
            int o = index[t.owner];
            float4x4 m = mats[o];
            float3 a = t.a.Transform(m), b = t.b.Transform(m), c = t.c.Transform(m);
            float edge = Math.Max((b - a).Length(), Math.Max((c - a).Length(), (c - b).Length()));
            if (!float.IsFinite(edge)) continue;
            int n = Math.Clamp((int)MathF.Ceiling(edge / (0.7f * h)), 1, 400);
            for (int i = 0; i <= n; i++)
                for (int j = 0; j <= n - i; j++)
                {
                    float r = (float)i / n, s = (float)j / n;
                    float3 p = (a + (b - a) * r + (c - a) * s - lo) / h;
                    int k = (((int)p.Z + 1) * ny + (int)p.Y + 1) * nx + (int)p.X + 1;
                    if ((uint)k >= (uint)own.Length || own[k] != 0) continue;
                    own[k] = o + 1;
                    loc[k] = t.a + (t.b - t.a) * r + (t.c - t.a) * s;
                }
        }
        // the open air, from a corner
        var q2 = new Queue<int>();
        own[0] = -1; q2.Enqueue(0);
        var idx = new List<int>();
        var pts = new List<float3>();
        var taken = new bool[own.Length];
        while (q2.Count > 0)
        {
            int k = q2.Dequeue(), x = k % nx, y = k / nx % ny, z = k / (nx * ny);
            for (int d = 0; d < 6; d++)
            {
                int X = x + (d == 0 ? 1 : d == 1 ? -1 : 0), Y = y + (d == 2 ? 1 : d == 3 ? -1 : 0), Z = z + (d == 4 ? 1 : d == 5 ? -1 : 0);
                if (X < 0 || Y < 0 || Z < 0 || X >= nx || Y >= ny || Z >= nz) continue;
                int e = (Z * ny + Y) * nx + X;
                if (own[e] == 0) { own[e] = -1; q2.Enqueue(e); }
                else if (own[e] > 0 && !taken[e]) { taken[e] = true; idx.Add(own[e] - 1); pts.Add(loc[e]); }
            }
        }
        skin.Owner = idx.ToArray(); skin.Local = pts.ToArray(); skin.Size = h;
        return skin;
    }

    // ---- the map's work space
    private readonly float[] _zf = new float[NU * NV], _zb = new float[NU * NV], _t1 = new float[NU * NV], _cos = new float[NU * NV];
    private readonly bool[] _in = new bool[NU * NV];
    private readonly float[] _do = new float[NU * NV], _di = new float[NU * NV];
    private readonly int[] _io = new int[NU * NV], _ii = new int[NU * NV];
    // how far the body reaches inside each cell (cells from its centre, -0.5 to 0.5): the edge is known finer than the cells
    private readonly float[] _l = new float[NU * NV], _r = new float[NU * NV], _d0 = new float[NU * NV], _d1 = new float[NU * NV];
    // what the shader gets, eased from one map to the next
    private readonly float[] _soft = new float[NU * NV * 4], _goal = new float[NU * NV * 4];
    private long _easedAt;
    private double3 _softU;
    private float[] _a = Array.Empty<float>(), _b = Array.Empty<float>(), _z = Array.Empty<float>();

    private void Build(Skin skin, float4x4[] mats, double3 u, double3 center, double3 size)
    {
        // across the flow: the vehicle's longest side as seen by it, and the other
        double3 ax = Longest(size, u);
        double3 U1 = double3.Normalize(ax - u * double3.Dot(ax, u)), V1 = double3.Cross(u, U1);
        int n = skin.Local.Length;
        if (_a.Length < n) { _a = new float[n]; _b = new float[n]; _z = new float[n]; }
        float3 c = float3.Pack(center), fu = float3.Pack(U1), fv = float3.Pack(V1), ff = float3.Pack(u);
        float mu = 0, mv = 0, z0 = float.MaxValue, z1 = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            float3 p = skin.Local[i].Transform(mats[skin.Owner[i]]) - c;
            float a = float3.Dot(p, fu), b = float3.Dot(p, fv), z = float3.Dot(p, ff);
            _a[i] = a; _b[i] = b; _z[i] = z;
            mu = Math.Max(mu, Math.Abs(a)); mv = Math.Max(mv, Math.Abs(b)); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z);
        }
        if (!float.IsFinite(mu + mv + z0 + z1) || mu <= 0) return;
        float inner = Ready ? (float)Inner : 0.55f * Math.Min(mu, mv), margin = 2.6f * inner + 2 * skin.Size;
        float eu = mu + margin, ev = mv + margin;
        // (the same cells as long as the vehicle fits them: a map a little wider each time makes every edge jump)
        bool turned = !Ready || double3.Dot(U1, _softU) < 0.98, same = !turned && eu <= HalfU && ev <= HalfV && eu > 0.85 * HalfU && ev > 0.85 * HalfV;
        if (same) { eu = (float)HalfU; ev = (float)HalfV; } else { eu *= 1.04f; ev *= 1.04f; if (!turned) Refit(eu / (float)HalfU, ev / (float)HalfV); }
        _softU = U1;
        float du = 2 * eu / NU, dv = 2 * ev / NV;
        Array.Fill(_zf, float.MinValue); Array.Fill(_zb, float.MaxValue);
        Array.Fill(_l, 0.5f); Array.Fill(_r, -0.5f); Array.Fill(_d0, 0.5f); Array.Fill(_d1, -0.5f);
        float ru = 0.55f * skin.Size / du, rv = 0.55f * skin.Size / dv;
        for (int i = 0; i < n; i++)
        {
            float x = (_a[i] + eu) / du, y = (_b[i] + ev) / dv, z = _z[i];
            int x0 = Math.Max((int)(x - ru), 0), x1 = Math.Min((int)(x + ru), NU - 1), y0 = Math.Max((int)(y - rv), 0), y1 = Math.Min((int)(y + rv), NV - 1);
            for (int j = y0; j <= y1; j++)
            {
                float v0 = Math.Max(y - rv - j - 0.5f, -0.5f), v1 = Math.Min(y + rv - j - 0.5f, 0.5f);
                for (int c0 = x0; c0 <= x1; c0++)
                {
                    int k = j * NU + c0;
                    if (z > _zf[k]) _zf[k] = z;
                    if (z < _zb[k]) _zb[k] = z;
                    float h0 = Math.Max(x - ru - c0 - 0.5f, -0.5f), h1 = Math.Min(x + ru - c0 - 0.5f, 0.5f);
                    if (h0 < _l[k]) _l[k] = h0;
                    if (h1 > _r[k]) _r[k] = h1;
                    if (v0 < _d0[k]) _d0[k] = v0;
                    if (v1 > _d1[k]) _d1[k] = v1;
                }
            }
        }
        for (int k = 0; k < _in.Length; k++) { _in[k] = _zf[k] > float.MinValue; if (!_in[k]) _zf[k] = _zb[k] = 0; }
        Distance(true, du, dv, _do, _io);
        Distance(false, du, dv, _di, _ii);
        Blur(_zf, true, 2);
        float deepest = 0;
        int inside = 0;
        for (int j = 0; j < NV; j++)
            for (int i = 0; i < NU; i++)
            {
                int k = j * NU + i;
                if (!_in[k]) { _cos[k] = 0; continue; }
                float gx = Slope(k, i > 0 ? k - 1 : k, i < NU - 1 ? k + 1 : k, du), gy = Slope(k, j > 0 ? k - NU : k, j < NV - 1 ? k + NU : k, dv);
                _cos[k] = 1 / MathF.Sqrt(1 + gx * gx + gy * gy);
                deepest += _di[k]; inside++;
            }
        // outside the silhouette: the heights of the nearest edge, without seams
        for (int k = 0; k < _in.Length; k++) if (!_in[k]) { _zf[k] = _zf[_io[k]]; _zb[k] = _zb[_io[k]]; }
        Spread(_zf); Spread(_zb);
        for (int k = 0; k < _in.Length; k++)
        {
            float d = _in[k] ? Reach(_ii[k], du, dv) - _di[k] : Reach(k, du, dv);
            _goal[4 * k] = _zf[k]; _goal[4 * k + 1] = _zb[k]; _goal[4 * k + 2] = d; _goal[4 * k + 3] = _cos[k];
        }
        if (turned) _easedAt = 0;                     // seen from another side: nothing to ease from
        Center = center; U = U1; V = V1; F = u; HalfU = eu; HalfV = ev; ZMin = z0; ZMax = z1;
        // (twice the mean depth: half the width of a long body, whatever its flaps. Eased: the gas is sized by it)
        deepest = 2 * deepest / Math.Max(inside, 1);
        Inner = Ready ? Inner + (deepest - Inner) * 0.2 : deepest;
        Ready = true;
        Status = $"skin {n}, map {2 * eu:0}x{2 * ev:0} m, body half-width {Inner:0.0} m";
    }

    /// <summary>The eased map moved onto cells of another size (a flap swung out).</summary>
    private void Refit(float ku, float kv)
    {
        var old = (float[])_soft.Clone();
        for (int j = 0; j < NV; j++)
            for (int i = 0; i < NU; i++)
            {
                float x = Math.Clamp(((i + 0.5f) / NU - 0.5f) * ku * NU + 0.5f * NU - 0.5f, 0, NU - 1.001f), y = Math.Clamp(((j + 0.5f) / NV - 0.5f) * kv * NV + 0.5f * NV - 0.5f, 0, NV - 1.001f);
                int a = (int)x, b = (int)y, k = 4 * (b * NU + a), at = 4 * (j * NU + i);
                x -= a; y -= b;
                for (int c = 0; c < 4; c++)
                    _soft[at + c] = (old[k + c] * (1 - x) + old[k + 4 + c] * x) * (1 - y) + (old[k + 4 * NU + c] * (1 - x) + old[k + 4 * NU + 4 + c] * x) * y;
            }
    }

    /// <summary>Every frame, a little nearer to the last map: the skin is points half a metre apart, and a whole straight side stepping from one
    /// row of cells to the next at once was a side that blinked (user 12-23).</summary>
    private void Ease(long now)
    {
        double dt = _easedAt == 0 ? 1e9 : (now - _easedAt) / (double)System.Diagnostics.Stopwatch.Frequency;
        _easedAt = now;
        float k = (float)(1 - Math.Exp(-dt / 0.2));
        for (int i = 0; i < _soft.Length; i++) _soft[i] += (_goal[i] - _soft[i]) * k;
        for (int c = 0; c < Cells.Length; c++) Cells[c] = Half2(_soft[2 * c], _soft[2 * c + 1]);
    }

    /// <summary>From an empty cell's centre to the body: to the part of the closest full cell the body really fills.</summary>
    private float Reach(int k, float du, float dv)
    {
        int s = _io[k];
        if (_in[k] || !_in[s]) return _in[k] ? 0 : _do[k];
        float x = k % NU - s % NU, y = k / NU - s / NU;
        float gx = Math.Max(Math.Max(_l[s] - x, x - _r[s]), 0) * du, gy = Math.Max(Math.Max(_d0[s] - y, y - _d1[s]), 0) * dv;
        return MathF.Sqrt(gx * gx + gy * gy);
    }

    private static uint Half2(float a, float b) => BitConverter.HalfToUInt16Bits((Half)a) | (uint)BitConverter.HalfToUInt16Bits((Half)b) << 16;

    private double3 Longest(double3 size, double3 u)
    {
        // (the same one as before while it still lies well across the flow: the map must not turn in a step)
        Span<double3> e = stackalloc double3[3] { new double3(1, 0, 0), new double3(0, 1, 0), new double3(0, 0, 1) };
        double best = -1; double3 r = e[0];
        for (int i = 0; i < 3; i++)
        {
            double s = i == 0 ? size.X : i == 1 ? size.Y : size.Z, k = double3.Dot(e[i], u);
            double seen = s * Math.Sqrt(Math.Max(1 - k * k, 0));
            if (Ready && Math.Abs(double3.Dot(e[i], U)) > 0.8) seen *= 1.5;
            if (k * k < 0.95 && seen > best) { best = seen; r = e[i]; }
        }
        return r;
    }

    private float Slope(int k, int a, int b, float d)
    {
        float za = _in[a] ? _zf[a] : _zf[k], zb = _in[b] ? _zf[b] : _zf[k];
        int span = (_in[a] && a != k ? 1 : 0) + (_in[b] && b != k ? 1 : 0);
        return span == 0 ? 0 : (zb - za) / (span * d);
    }

    /// <summary>3 x 3 means: of the inside cells among themselves, or of the outside ones with all their neighbours.</summary>
    private void Blur(float[] z, bool inside, int times)
    {
        for (int t = 0; t < times; t++)
        {
            Array.Copy(z, _t1, z.Length);
            for (int j = 0; j < NV; j++)
                for (int i = 0; i < NU; i++)
                {
                    int k = j * NU + i;
                    if (_in[k] != inside) continue;
                    float s = 0; int w = 0;
                    for (int b = Math.Max(j - 1, 0); b <= Math.Min(j + 1, NV - 1); b++)
                        for (int a = Math.Max(i - 1, 0); a <= Math.Min(i + 1, NU - 1); a++)
                        {
                            int e = b * NU + a;
                            if (inside && !_in[e]) continue;
                            s += _t1[e]; w++;
                        }
                    z[k] = s / w;
                }
        }
    }

    /// <summary>The outside cells softened with all their neighbours: three 5 x 5 means, a row and a column at a time (as wide as nine 3 x 3
    /// ones, for a fraction of the time).</summary>
    private void Spread(float[] z)
    {
        for (int t = 0; t < 3; t++)
        {
            for (int j = 0; j < NV; j++)
            {
                int row = j * NU;
                for (int i = 0; i < NU; i++)
                    _t1[row + i] = 0.2f * (z[row + Math.Max(i - 2, 0)] + z[row + Math.Max(i - 1, 0)] + z[row + i] + z[row + Math.Min(i + 1, NU - 1)] + z[row + Math.Min(i + 2, NU - 1)]);
            }
            for (int j = 0; j < NV; j++)
            {
                int row = j * NU, a = Math.Max(j - 2, 0) * NU, b = Math.Max(j - 1, 0) * NU, c = Math.Min(j + 1, NV - 1) * NU, d = Math.Min(j + 2, NV - 1) * NU;
                for (int i = 0; i < NU; i++)
                    if (!_in[row + i]) z[row + i] = 0.2f * (_t1[a + i] + _t1[b + i] + _t1[row + i] + _t1[c + i] + _t1[d + i]);
            }
        }
    }

    private readonly float[] _g = new float[NU * NV], _hz = new float[NV + 1];
    private readonly int[] _gi = new int[NU * NV], _hv = new int[NV];

    /// <summary>How far each cell is from the closest one that is (or is not) inside, and which that is: exact, two sweeps and lower envelopes.</summary>
    private void Distance(bool of, float du, float dv, float[] dist, int[] near)
    {
        const float Far = 1e12f;
        for (int j = 0; j < NV; j++)
        {
            int last = -1, row = j * NU;
            for (int i = 0; i < NU; i++) { if (_in[row + i] == of) last = i; _gi[row + i] = last; }
            last = -1;
            for (int i = NU - 1; i >= 0; i--)
            {
                if (_in[row + i] == of) last = i;
                int a = _gi[row + i];
                if (a < 0 || last >= 0 && last - i < i - a) a = last;
                _gi[row + i] = a < 0 ? -1 : row + a;
                float d = a < 0 ? 0 : (i - a) * du;
                _g[row + i] = a < 0 ? Far : d * d;
            }
        }
        float v2 = dv * dv;
        for (int i = 0; i < NU; i++)
        {
            int m = -1;
            for (int j = 0; j < NV; j++)
            {
                float f = _g[j * NU + i];
                if (f >= Far) continue;
                float s = float.NegativeInfinity;
                while (m >= 0)
                {
                    int p = _hv[m];
                    s = (f + v2 * j * j - (_g[p * NU + i] + v2 * p * p)) / (2 * v2 * (j - p));
                    if (s > _hz[m]) break;
                    m--;
                }
                if (m < 0) s = float.NegativeInfinity;
                m++; _hv[m] = j; _hz[m] = s; _hz[m + 1] = float.PositiveInfinity;
            }
            int q = 0;
            for (int j = 0; j < NV; j++)
            {
                int k = j * NU + i;
                if (m < 0) { dist[k] = 1e6f; near[k] = k; continue; }
                while (q < m && _hz[q + 1] < j) q++;
                int p = _hv[q];
                dist[k] = MathF.Sqrt(_g[p * NU + i] + v2 * (j - p) * (j - p));
                near[k] = _gi[p * NU + i];
            }
        }
    }
}
