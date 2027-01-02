using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;

namespace KittenJeb.Game;

/// <summary>The finer drawing of a touch pane: round corners, gradients, arcs, pictures and small signs, all in perspective like the rest of it.</summary>
internal sealed partial class TouchPane
{
    public static ImColor8 A(ImColor8 c, double a) { uint v = c; return new((byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)Math.Clamp((int)(a * 255), 0, 255)); }
    public static ImColor8 Mix(ImColor8 a, ImColor8 b, double k) { uint x = a, y = b; k = Math.Clamp(k, 0, 1); byte M(int s) { int p = (int)(x >> s & 255), q = (int)(y >> s & 255); return (byte)(p + (q - p) * k); } return new(M(0), M(8), M(16), M(24)); }

    /// <summary>A convex shape in page units.</summary>
    public void Shape(ReadOnlySpan<float2> pts, ImColor8 c)
    {
        Span<float2> q = stackalloc float2[pts.Length]; for (int i = 0; i < q.Length; i++) q[i] = P(pts[i].X, pts[i].Y);
        _dl.AddConvexPolyFilled(q, c);
    }
    public void Path(ReadOnlySpan<float2> pts, ImColor8 c, float t = 2, bool closed = false)
    {
        if (pts.Length < 2) return;
        Span<float2> q = stackalloc float2[pts.Length]; for (int i = 0; i < q.Length; i++) q[i] = P(pts[i].X, pts[i].Y);
        _dl.AddPolyline(q, c, closed ? ImDrawFlags.Closed : ImDrawFlags.None, Math.Max(1, t * PxPerUnit));
    }
    private static int Corners(Span<float2> p, float x, float y, float w, float h, float r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2); int n = 0; const int S = 5;
        for (int k = 0; k < 4; k++)
        {
            float cx = k is 0 or 3 ? x + r : x + w - r, cy = k < 2 ? y + r : y + h - r;
            for (int i = 0; i <= S; i++) { double a = Math.PI + k * Math.PI / 2 + i * Math.PI / 2 / S; p[n++] = new(cx + r * (float)Math.Cos(a), cy + r * (float)Math.Sin(a)); }
        }
        return n;
    }
    public void Round(float x, float y, float w, float h, float r, ImColor8 c) { if (w <= 0 || h <= 0) return; Span<float2> p = stackalloc float2[24]; Shape(p[..Corners(p, x, y, w, h, r)], c); }
    public void RoundFrame(float x, float y, float w, float h, float r, ImColor8 c, float t = 1.5f) { Span<float2> p = stackalloc float2[24]; Path(p[..Corners(p, x, y, w, h, r)], c, t, true); }
    /// <summary>A panel of the page: a little lighter above, a thin edge.</summary>
    public void Panel(float x, float y, float w, float h, ImColor8? edge = null)
    {
        Round(x, y, w, h, 9, new(15, 21, 30, 255)); Round(x + 1, y + 1, w - 2, Math.Min(h - 2, 26), 8, new(22, 30, 42, 255)); Grad(x + 1, y + 14, w - 2, Math.Min(h - 18, 40), new(22, 30, 42, 255), new(15, 21, 30, 255)); RoundFrame(x, y, w, h, 9, edge ?? new(42, 54, 70, 255), 1.2f);
    }
    public void Grad(float x, float y, float w, float h, ImColor8 top, ImColor8 low, int n = 10) { if (h <= 0) return; for (int i = 0; i < n; i++) Fill(x, y + h * i / n, w, h / n + 0.12f, Mix(top, low, (i + 0.5) / n)); }
    public void GradX(float x, float y, float w, float h, ImColor8 left, ImColor8 right, int n = 10) { if (w <= 0) return; for (int i = 0; i < n; i++) Fill(x + w * i / n, y, w / n + 0.12f, h, Mix(left, right, (i + 0.5) / n)); }

    /// <summary>A band along a circle; angles in radians, 0 to the right, clockwise (y goes down).</summary>
    public void Arc(float x, float y, float r, double a0, double a1, ImColor8 c, float t)
    {
        int n = Math.Clamp((int)(Math.Abs(a1 - a0) * r * PxPerUnit / 7) + 2, 2, 60); float ro = r + t / 2, ri = r - t / 2;
        for (int i = 0; i < n; i++)
        {
            double a = a0 + (a1 - a0) * i / n, b = a0 + (a1 - a0) * (i + 1) / n + 0.004 * Math.Sign(a1 - a0); float ca = (float)Math.Cos(a), sa = (float)Math.Sin(a), cb = (float)Math.Cos(b), sb = (float)Math.Sin(b);
            _dl.AddQuadFilled(P(x + ri * ca, y + ri * sa), P(x + ro * ca, y + ro * sa), P(x + ro * cb, y + ro * sb), P(x + ri * cb, y + ri * sb), c);
        }
    }
    /// <summary>A beam of light from a point, fading out.</summary>
    public void Cone(float x, float y, double dir, double half, float len, ImColor8 c, double a)
    {
        const int N = 7;
        for (int i = 0; i < N; i++) { float r0 = len * i / N, r1 = len * (i + 1) / N; double k = a * (1 - (i + 0.5) / N); float2 Q(double d, float r) => new(x + r * (float)Math.Cos(dir + d), y + r * (float)Math.Sin(dir + d)); Quad(Q(-half, r0), Q(-half, r1), Q(half, r1), Q(half, r0), A(c, k)); }
    }

    /// <summary>One of our pictures, turned about its middle; cut into pieces so that it lies right in perspective.</summary>
    public bool Image(string name, float cx, float cy, float w, float h, double turn = 0, double alpha = 1, int n = 3)
    {
        if (Base.GameHud.Pic(name) is not ImTextureRef t) return false;
        float c = (float)Math.Cos(turn), s = (float)Math.Sin(turn); var col = new ImColor8(255, 255, 255, (byte)(alpha * 255));
        float2 Q(float u, float v) { float a = (u - 0.5f) * w, b = (v - 0.5f) * h; return P(cx + a * c - b * s, cy + a * s + b * c); }
        for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
        {
            float u0 = (float)i / n, u1 = (float)(i + 1) / n, v0 = (float)j / n, v1 = (float)(j + 1) / n;
            _dl.AddImageQuad(t, Q(u0, v0), Q(u1, v0), Q(u1, v1), Q(u0, v1), new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1), col);
        }
        return true;
    }

    /// <summary>A button with round corners and, if it has one, its sign.</summary>
    public bool Key(float x, float y, float w, float h, string label, bool on = true, bool lit = false, string sign = "", ImColor8? mark = null, float size = 16)
    {
        bool over = on && In(x, y, w, h); ImColor8 m = mark ?? Blue;
        Round(x, y, w, h, 8, lit ? Mix(new(16, 24, 36, 255), m, over ? 0.42 : 0.30) : over ? CardHi : new(20, 28, 39, 255)); RoundFrame(x, y, w, h, 8, !on ? new(34, 42, 54, 255) : lit ? m : over ? Grey : new(56, 70, 90, 255), lit ? 2 : 1.3f);
        ImColor8 ink = on ? White : new(98, 108, 122, 255); float sw = sign.Length > 0 ? 24 : 0; while (size > 13 && TextW(size, label) > w - 12 - sw) size -= 0.5f;
        float tw = TextW(size, label), x0 = x + (w - tw - sw) / 2; if (sw > 0) Sign(sign, x0 + (label.Length > 0 ? 9 : 12), y + h / 2, 9, lit ? m : ink); Text(x0 + sw, y + h / 2 - size * 0.58f, size, label, ink);
        return over && Click;
    }
    /// <summary>A few choices side by side; the one touched, or -1.</summary>
    public int Pick(float x, float y, float w, float h, int now, params string[] names)
    {
        Round(x, y, w, h, 8, new(12, 18, 26, 255)); RoundFrame(x, y, w, h, 8, new(56, 70, 90, 255), 1.3f); float k = w / names.Length; int hit = -1;
        for (int i = 0; i < names.Length; i++)
        {
            float a = x + i * k; bool over = In(a, y, k, h), me = i == now; if (me) { Round(a + 3, y + 3, k - 6, h - 6, 6, new(32, 84, 140, 255)); RoundFrame(a + 3, y + 3, k - 6, h - 6, 6, Blue, 1.3f); } else if (over) Round(a + 3, y + 3, k - 6, h - 6, 6, CardHi);
            float s = 15; while (s > 13 && TextW(s, names[i]) > k - 8) s -= 0.5f; Text(a + k / 2, y + h / 2 - s * 0.58f, s, names[i], me ? White : Grey, 0); if (over && Click && !me) hit = i;
        }
        return hit;
    }

    /// <summary>A small sign drawn with lines: r, half its size.</summary>
    public void Sign(string what, float x, float y, float r, ImColor8 c)
    {
        float t = Math.Max(1.4f, r * 0.19f);
        switch (what)
        {
            case "sun": Dot(x, y, r * 0.42f, c); for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4; float q = (float)Math.Cos(a), s = (float)Math.Sin(a); Line(x + q * r * 0.66f, y + s * r * 0.66f, x + q * r, y + s * r, c, t); } break;
            case "bolt": Shape(new float2[] { new(x + r * 0.25f, y - r), new(x - r * 0.55f, y + r * 0.15f), new(x + r * 0.02f, y + r * 0.15f) }, c); Shape(new float2[] { new(x - r * 0.25f, y + r), new(x + r * 0.55f, y - r * 0.15f), new(x - r * 0.02f, y - r * 0.15f) }, c); break;
            case "drop": { Span<float2> p = stackalloc float2[18]; p[0] = new(x, y - r); for (int i = 0; i < 17; i++) { double a = -0.35 + i * (Math.PI + 0.7) / 16; p[i + 1] = new(x + r * 0.66f * (float)Math.Cos(a), y + r * 0.32f + r * 0.66f * (float)Math.Sin(a)); } Shape(p, c); break; }
            case "air": for (int i = -1; i <= 1; i++) { Span<float2> p = stackalloc float2[9]; for (int k = 0; k < 9; k++) p[k] = new(x - r + k * r / 4, y + i * r * 0.55f + r * 0.18f * (float)Math.Sin(k * 1.3)); Path(p, c, t); } break;
            case "food": Arc(x, y, r * 0.62f, 0, 2 * Math.PI, c, t); Dot(x, y, r * 0.26f, c); Line(x - r, y - r * 0.8f, x - r, y + r * 0.8f, c, t); Line(x + r, y - r * 0.8f, x + r, y + r * 0.8f, c, t); break;
            case "low": case "high": { Span<float2> p = stackalloc float2[12]; for (int i = 0; i < 12; i++) { double a = Math.PI / 2 + i * Math.PI / 11; p[i] = new(x + r * 0.30f - r * 0.62f * (float)Math.Cos(a) * -1, y + r * 0.66f * (float)Math.Sin(a)); } Shape(p, c); for (int i = -1; i <= 1; i++) Line(x + r * 0.46f, y + i * r * 0.46f, x + r, y + i * r * 0.46f + (what == "low" ? r * 0.30f : 0), c, t); break; }
            case "work": Shape(new float2[] { new(x - r * 0.7f, y - r * 0.9f), new(x + r * 0.7f, y - r * 0.9f), new(x + r * 0.45f, y - r * 0.2f), new(x - r * 0.45f, y - r * 0.2f) }, c); for (int i = -1; i <= 1; i++) Line(x + i * r * 0.35f, y + r * 0.05f, x + i * r * 0.85f, y + r * 0.9f, c, t); break;
            case "hazard": Path(new float2[] { new(x, y - r * 0.85f), new(x + r, y + r * 0.8f), new(x - r, y + r * 0.8f) }, c, t, true); Line(x, y - r * 0.25f, x, y + r * 0.25f, c, t); Dot(x, y + r * 0.52f, t * 0.6f, c); break;
            case "mast": Line(x, y + r, x, y - r * 0.1f, c, t); Line(x - r * 0.5f, y + r, x + r * 0.5f, y + r, c, t); Arc(x + r * 0.1f, y - r * 0.55f, r * 0.55f, 0.5, 3.0, c, t); Dot(x + r * 0.1f, y - r * 0.55f, t * 0.8f, c); break;
            case "door": RoundFrame(x - r * 0.6f, y - r, r * 1.2f, r * 2, r * 0.3f, c, t); Dot(x + r * 0.28f, y, t * 0.8f, c); break;
            case "out": RoundFrame(x - r, y - r * 0.9f, r * 1.1f, r * 1.8f, r * 0.25f, c, t); Line(x - r * 0.2f, y, x + r, y, c, t); Line(x + r * 0.55f, y - r * 0.42f, x + r, y, c, t); Line(x + r * 0.55f, y + r * 0.42f, x + r, y, c, t); break;
            case "walk": Dot(x, y - r * 0.72f, r * 0.26f, c); Line(x, y - r * 0.4f, x - r * 0.05f, y + r * 0.2f, c, t * 1.3f); Line(x - r * 0.05f, y + r * 0.2f, x + r * 0.45f, y + r, c, t * 1.2f); Line(x - r * 0.05f, y + r * 0.2f, x - r * 0.5f, y + r, c, t * 1.2f); Line(x, y - r * 0.25f, x + r * 0.55f, y + r * 0.1f, c, t); Line(x, y - r * 0.25f, x - r * 0.5f, y + r * 0.12f, c, t); break;
            case "wing": for (int i = 0; i < 3; i++) Path(new float2[] { new(x - r + i * r * 0.68f, y - r * 0.6f), new(x - r + (i + 1) * r * 0.68f, y - r * 0.6f), new(x - r * 1.1f + (i + 1) * r * 0.68f, y + r * 0.6f), new(x - r * 1.1f + i * r * 0.68f, y + r * 0.6f) }, c, t, true); break;
            case "bulb": Arc(x, y - r * 0.2f, r * 0.62f, 2.3, 2.3 + 4.97, c, t); Line(x - r * 0.3f, y + r * 0.55f, x + r * 0.3f, y + r * 0.55f, c, t); Line(x - r * 0.2f, y + r * 0.85f, x + r * 0.2f, y + r * 0.85f, c, t); break;
            case "wheel": Arc(x, y, r * 0.82f, 0, 2 * Math.PI, c, t * 1.6f); Dot(x, y, r * 0.2f, c); for (int i = 0; i < 6; i++) { double a = i * Math.PI / 3; Line(x, y, x + r * 0.75f * (float)Math.Cos(a), y + r * 0.75f * (float)Math.Sin(a), c, t * 0.8f); } break;
            case "cell": RoundFrame(x - r, y - r * 0.6f, r * 1.8f, r * 1.2f, r * 0.2f, c, t); Fill(x + r * 0.85f, y - r * 0.25f, r * 0.2f, r * 0.5f, c); break;
            case "plug": Line(x - r, y, x - r * 0.3f, y, c, t); RoundFrame(x - r * 0.3f, y - r * 0.5f, r * 0.7f, r, r * 0.2f, c, t); Line(x + r * 0.4f, y - r * 0.25f, x + r, y - r * 0.25f, c, t); Line(x + r * 0.4f, y + r * 0.25f, x + r, y + r * 0.25f, c, t); break;
            case "stop": Round(x - r * 0.65f, y - r * 0.65f, r * 1.3f, r * 1.3f, r * 0.25f, c); break;
            case "eye": Path(new float2[] { new(x - r, y), new(x - r * 0.4f, y - r * 0.5f), new(x + r * 0.4f, y - r * 0.5f), new(x + r, y), new(x + r * 0.4f, y + r * 0.5f), new(x - r * 0.4f, y + r * 0.5f) }, c, t, true); Dot(x, y, r * 0.26f, c); break;
            // a kitten's head
            case "kitten": Shape(new float2[] { new(x - r * 0.82f, y - r * 0.9f), new(x - r * 0.05f, y - r * 0.5f), new(x - r * 0.75f, y + r * 0.1f) }, c); Shape(new float2[] { new(x + r * 0.82f, y - r * 0.9f), new(x + r * 0.05f, y - r * 0.5f), new(x + r * 0.75f, y + r * 0.1f) }, c); Dot(x, y + r * 0.12f, r * 0.80f, c); break;
        }
    }
}
