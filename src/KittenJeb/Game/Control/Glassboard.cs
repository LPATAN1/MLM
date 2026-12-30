using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Col = Brutal.ImGuiApi.ImColor8;

namespace KittenJeb.Game.Control;

/// <summary>Drawing on a pane of glass that stands in the world: units of its own, laid on the screen in perspective, and the mouse the other way (as Base/HabScreens.cs).</summary>
internal static class Glassboard
{
    public static readonly Col Bg = new(5, 8, 12, 255), Card = new(15, 20, 27, 255), CardHi = new(30, 40, 54, 255), Rule = new(46, 56, 68, 255), White = new(238, 243, 247, 255), Grey = new(152, 164, 178, 255),
        Dim = new(104, 116, 130, 255), Blue = new(78, 160, 255, 255), Go = new(96, 222, 128, 255), Mind = new(250, 192, 64, 255), No = new(244, 86, 72, 255), Veil = new(4, 7, 11, 178);
    public static Col Of(int level) => level switch { 1 => Go, 2 => Mind, 3 => No, 4 => new Col(255, 150, 40, 255), 0 => Blue, _ => Dim };

    private static ImDrawListPtr _dl;
    private static ImFontPtr _font;
    private static ImTextureRef _tex;
    private static readonly double[] H = new double[9], Hi = new double[9];
    private static readonly float[] Bakes = { 10, 13, 16, 20, 26, 34, 44, 60 };
    private static float _px, _mx = -1, _my = -1;
    private static bool _click;
    /// <summary>Screen pixels to a unit, about.</summary>
    public static float Px => _px;
    public static bool Over => _mx >= 0;
    /// <summary>The left button is held; where the mouse is on this pane, also outside it (what is dragged goes on).</summary>
    public static bool Down;
    public static float MouseX { get; private set; }
    public static float MouseY { get; private set; }

    public static void Begin(ImDrawListPtr dl, ImFontPtr font) { Spill = 0; _dl = dl; _font = font; _tex = font.ContainerAtlas.TexRef; }

    /// <summary>The next pane: its four corners on the screen, from the upper left round by the right. False: too small or edge on.</summary>
    public static bool Pane(float vw, float vh, ReadOnlySpan<float2> at, float2 mouse, bool click)
    {
        Span<double> s = stackalloc double[] { 0, 0, vw, 0, vw, vh, 0, vh }, d = stackalloc double[8];
        for (int i = 0; i < 4; i++) { if (!float.IsFinite(at[i].X) || !float.IsFinite(at[i].Y)) return false; d[2 * i] = at[i].X; d[2 * i + 1] = at[i].Y; }
        double area = 0;
        for (int i = 0; i < 4; i++) { int j = (i + 1) % 4; area += d[2 * i] * d[2 * j + 1] - d[2 * j] * d[2 * i + 1]; }
        if (area < 60) return false;
        if (!Solve(s, d, H) || !Solve(d, s, Hi)) return false;
        _px = (float)(Math.Sqrt((d[2] - d[0]) * (d[2] - d[0]) + (d[3] - d[1]) * (d[3] - d[1])) / vw);
        double w = Hi[6] * mouse.X + Hi[7] * mouse.Y + 1, mx = (Hi[0] * mouse.X + Hi[1] * mouse.Y + Hi[2]) / w, my = (Hi[3] * mouse.X + Hi[4] * mouse.Y + Hi[5]) / w;
        if (double.IsFinite(mx) && double.IsFinite(my)) (MouseX, MouseY) = ((float)mx, (float)my);
        bool on = mx >= 0 && my >= 0 && mx <= vw && my <= vh;
        _mx = on ? (float)mx : -1; _my = on ? (float)my : -1;
        _click = on && click;
        (_vw, _vh) = (vw, vh);
        Area();
        return true;
    }

    public static float2 P(double x, double y)
    {
        double w = H[6] * x + H[7] * y + 1;
        return new float2((float)((H[0] * x + H[1] * y + H[2]) / w), (float)((H[3] * x + H[4] * y + H[5]) / w));
    }

    public static bool In(float x, float y, float w, float h) => _mx >= x && _mx <= x + w && _my >= y && _my <= y + h;
    public static bool Hit(float x, float y, float w, float h) => _click && In(x, y, w, h);

    // ---- all of it is laid out on the glass and only then seen in perspective, and nothing goes over the edge of its area (user 12-29: "la redonda sobresale la pantalla, algunos son ovalados")
    private static float _x0, _y0, _x1, _y1;
    /// <summary>How far over the edge anything was asked to go since Begin (units): the bench wants none.</summary>
    internal static float Spill;
    /// <summary>What is drawn from now on stays in here; Area() alone: in the whole pane.</summary>
    public static void Area(float x, float y, float w, float h) => (_x0, _y0, _x1, _y1) = (Math.Max(0, x), Math.Max(0, y), Math.Min(_vw, x + w), Math.Min(_vh, y + h));
    public static void Area() => (_x0, _y0, _x1, _y1) = (0, 0, _vw, _vh);
    private static float _vw, _vh;
    /// <summary>A picture made to be cut by its frame.</summary>
    internal static bool Loose;
    /// <summary>A scene larger than its frame, meant to be cut by it: the globe with its glow and its orbits.</summary>
    internal static bool Cropped;

    private struct Pt { public float X, Y, U, V; }
    private static readonly Pt[] _a = new Pt[64], _b = new Pt[64];
    private static readonly float2[] _p = new float2[600];

    /// <summary>The first n of _a, a convex shape, cut to the area; the result in _a too. Gives how many are left.</summary>
    private static int Cut(int n)
    {
        float over = 0;
        for (int i = 0; i < n; i++) over = Math.Max(over, Math.Max(Math.Max(_x0 - _a[i].X, _a[i].X - _x1), Math.Max(_y0 - _a[i].Y, _a[i].Y - _y1)));
        if (over <= 0) return n;
        if (Loose) { over = 0; for (int i = 0; i < n; i++) over = Math.Max(over, Math.Max(Math.Max(-_a[i].X, _a[i].X - _vw), Math.Max(-_a[i].Y, _a[i].Y - _vh))); }          // a big picture may run on behind its frame, never off the glass
        if (over > .6f && !Cropped) Spill = Math.Max(Spill, over);
        for (int side = 0; side < 4 && n > 0; side++)
        {
            int m = 0;
            float D(in Pt q) => side switch { 0 => q.X - _x0, 1 => _x1 - q.X, 2 => q.Y - _y0, _ => _y1 - q.Y };
            for (int i = 0; i < n && m < _b.Length - 2; i++)
            {
                Pt q = _a[i], r = _a[(i + 1) % n];
                float dq = D(q), dr = D(r);
                if (dq >= 0) _b[m++] = q;
                if (dq >= 0 != dr >= 0) { float k = dq / (dq - dr); _b[m++] = new Pt { X = q.X + (r.X - q.X) * k, Y = q.Y + (r.Y - q.Y) * k, U = q.U + (r.U - q.U) * k, V = q.V + (r.V - q.V) * k }; }
            }
            Array.Copy(_b, _a, m); n = m;
        }
        return n;
    }

    private static void Shape(int n, Col c)
    {
        n = Cut(n);
        if (n < 3) return;
        for (int i = 0; i < n; i++) _p[i] = P(_a[i].X, _a[i].Y);
        // clockwise on the screen, or its soft edge goes inwards
        float area = 0;
        for (int i = 0; i < n; i++) { float2 q = _p[i], r = _p[(i + 1) % n]; area += q.X * r.Y - r.X * q.Y; }
        if (Math.Abs(area) < .02f) return;
        if (area < 0) Array.Reverse(_p, 0, n);
        _dl.AddConvexPolyFilled(_p.AsSpan(0, n), c);
    }

    public static void Fill(float x, float y, float w, float h, Col c) => Quad(x, y, x + w, y, x + w, y + h, x, y + h, c);
    public static void Frame(float x, float y, float w, float h, Col c, float t = 3) { Fill(x, y, w, t, c); Fill(x, y + h - t, w, t, c); Fill(x, y, t, h, c); Fill(x + w - t, y, t, h, c); }
    /// <summary>t: how thick, in units; never under a pixel.</summary>
    public static void Line(float x0, float y0, float x1, float y1, Col c, float t = 2)
    {
        float dx = x1 - x0, dy = y1 - y0, l = MathF.Sqrt(dx * dx + dy * dy);
        if (l < 1e-4f) return;
        t = Math.Max(t, 1.1f / Math.Max(_px, 1e-3f)) / 2 / l;
        Quad(x0 + dy * t, y0 - dx * t, x1 + dy * t, y1 - dx * t, x1 - dy * t, y1 + dx * t, x0 - dy * t, y0 + dx * t, c);
    }
    private static int Steps(float r) => Math.Clamp((int)(r * _px * .9f) + 10, 12, 60);
    public static void Disc(float x, float y, float r, Col c)
    {
        r = Math.Max(r, 1.2f / Math.Max(_px, 1e-3f));
        int n = Steps(r);
        for (int i = 0; i < n; i++) { float a = i * MathF.Tau / n; _a[i] = new Pt { X = x + r * MathF.Cos(a), Y = y + r * MathF.Sin(a) }; }
        Shape(n, c);
    }
    /// <summary>A circle's line, its middle on r.</summary>
    public static void Ring(float x, float y, float r, Col c, float t = 2)
    {
        t = Math.Max(t, 1.1f / Math.Max(_px, 1e-3f));
        Arc(x, y, r - t / 2, r + t / 2, 0, MathF.Tau, c);
    }
    public static void Quad(float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, Col c)
    {
        _a[0] = new Pt { X = x0, Y = y0 }; _a[1] = new Pt { X = x1, Y = y1 }; _a[2] = new Pt { X = x2, Y = y2 }; _a[3] = new Pt { X = x3, Y = y3 };
        Shape(4, c);
    }
    /// <summary>Between two circles, from one angle to another (0 to the right, on round by the foot). One shape, so no seams.</summary>
    public static void Arc(float x, float y, float r0, float r1, float a0, float a1, Col c)
    {
        float all = Math.Abs(a1 - a0);
        if (all < 1e-3f) return;
        int n = Math.Max(2, (int)MathF.Ceiling(Steps(r1) * 1.5f * all / MathF.Tau));
        bool whole = x - r1 >= _x0 && x + r1 <= _x1 && y - r1 >= _y0 && y + r1 <= _y1;
        // round about, or cut by the edge: in halves or in pieces, each a shape that can be filled
        if (!whole)
        {
            for (int i = 0; i < n; i++)
            {
                float b0 = a0 + (a1 - a0) * i / n, b1 = a0 + (a1 - a0) * (i + 1) / n;
                Quad(x + r1 * MathF.Cos(b0), y + r1 * MathF.Sin(b0), x + r1 * MathF.Cos(b1), y + r1 * MathF.Sin(b1), x + r0 * MathF.Cos(b1), y + r0 * MathF.Sin(b1), x + r0 * MathF.Cos(b0), y + r0 * MathF.Sin(b0), c);
            }
            return;
        }
        int parts = all > 5.5f ? 2 : 1;
        for (int q = 0; q < parts; q++)
        {
            float f = a0 + (a1 - a0) * q / parts, t = a0 + (a1 - a0) * (q + 1) / parts;
            if (parts > 1) t += Math.Sign(a1 - a0) * .4f / Math.Max(r1 * _px, 1);
            int m = Math.Max(2, n / parts);
            for (int i = 0; i <= m; i++) { float a = f + (t - f) * i / m; _p[i] = P(x + r1 * MathF.Cos(a), y + r1 * MathF.Sin(a)); _p[2 * m + 1 - i] = P(x + r0 * MathF.Cos(a), y + r0 * MathF.Sin(a)); }
            if (a1 < a0) Array.Reverse(_p, 0, 2 * m + 2);
            if (r0 <= .01f) { _p[m + 1] = P(x, y); _dl.AddConcavePolyFilled(_p.AsSpan(0, m + 2), c); }
            else _dl.AddConcavePolyFilled(_p.AsSpan(0, 2 * m + 2), c);
        }
    }
    public static void Tri(float x0, float y0, float x1, float y1, float x2, float y2, Col c) { _a[0] = new Pt { X = x0, Y = y0 }; _a[1] = new Pt { X = x1, Y = y1 }; _a[2] = new Pt { X = x2, Y = y2 }; Shape(3, c); }
    public static void Bar(float x, float y, float w, float h, double f, Col c) { Fill(x, y, w, h, Rule); if (f > 0) Fill(x, y, (float)(w * Math.Min(f, 1)), h, c); }

    private static ImFontBakedPtr Baked(float size, out float k)
    {
        float px = size * _px, bake = Bakes[^1];
        foreach (float b in Bakes) if (b >= px) { bake = b; break; }
        k = size / bake;
        return _font.GetFontBaked(bake);
    }

    public static float W(string s, float size)
    {
        ImFontBakedPtr fb = Baked(size, out float k);
        float w = 0;
        foreach (char ch in s) w += fb.GetCharAdvance(ch);
        return w * k;
    }

    public static string Fit(string s, float w, float size)
    {
        if (W(s, size) <= w) return s;
        Cuts?.Add(s);
        while (s.Length > 1 && W(s + "..", size) > w) s = s[..^1];
        return s.TrimEnd() + "..";
    }

    /// <summary>Bench: every text that was cut with "..".</summary>
    internal static System.Collections.Generic.HashSet<string>? Cuts;
    /// <summary>The least a text is made smaller to: seven tenths, and never under 15 (the desks' screens have 960 units).</summary>
    private static float Least(float size) => Math.Min(size, Math.Max(size * .7f, 15));

    /// <summary>A text whole in a width (user 12-29: "se ven textos cortados"): as it is, else smaller, else on more lines about the same middle, and only then cut. Gives the lines it took.</summary>
    public static int Say(float x, float y, float w, float size, string s, Col c, int align = -1, int rows = 1)
    {
        float has = W(s, size), mid = y + size * .56f, z = has <= w ? size : size * w / has * .995f;
        if (z >= Least(size)) { Text(x, mid - z * .56f, z, s, c, align); return 1; }
        z = Least(size);
        if (rows > 1)
            for (float q = size * .85f; ; q = Math.Max(z, q * .94f))
            {
                var l = Wrap(s, w, q);
                if (l.Count <= rows || q <= z)
                {
                    if (l.Count > rows) { l[rows - 1] = Fit(string.Join(" ", l.GetRange(rows - 1, l.Count - rows + 1)), w, q); l.RemoveRange(rows, l.Count - rows); }
                    for (int i = 0; i < l.Count; i++) Text(x, mid + (i - (l.Count - 1) / 2f) * q * 1.12f - q * .56f, q, l[i], c, align);
                    return l.Count;
                }
            }
        Text(x, mid - z * .56f, z, Fit(s, w, z), c, align);
        return 1;
    }
    private static System.Collections.Generic.List<string> Wrap(string s, float w, float size)
    {
        var l = new System.Collections.Generic.List<string>(); string at = "";
        foreach (string word in s.Split(' ')) { string more = at.Length == 0 ? word : at + " " + word; if (at.Length > 0 && W(more, size) > w) { l.Add(at); at = word; } else at = more; }
        l.Add(at); return l;
    }
    /// <summary>For a label with little room: what stands before its last ":", ",", "(" that fits, else before a little word; the whole is told elsewhere.</summary>
    private static readonly string[][] Breaks = { new[] { ": ", ", ", " (", " round " }, new[] { " on ", " to ", " for ", " of ", " at " } };          // these first, the little words only if it still does not fit
    public static string Short(string s, float w, float size)
    {
        size = Least(size);
        foreach (string[] at in Breaks) while (W(s, size) > w) { int k = -1; foreach (string b in at) k = Math.Max(k, s.LastIndexOf(b, StringComparison.Ordinal)); if (k <= 0) break; s = s[..k]; }
        return s;
    }

    /// <summary>align -1 from x on, 0 about it, 1 up to it.</summary>
    public static void Text(float x, float y, float size, string s, Col c, int align = -1)
    {
        if (string.IsNullOrEmpty(s) || size * _px < 3.5f) return;
        ImFontBakedPtr fb = Baked(size, out float k);
        float pen = align < 0 ? x : x - W(s, size) * (align == 0 ? 0.5f : 1);
        foreach (char ch in s)
        {
            ImFontGlyphPtr g = fb.FindGlyph(ch);
            if (g.IsNull()) { pen += fb.GetCharAdvance(ch) * k; continue; }
            if (g.Visible != 0)
            {
                float x0 = pen + g.X0 * k, x1 = pen + g.X1 * k, y0 = y + g.Y0 * k, y1 = y + g.Y1 * k;
                Patch(_tex, x0, y0, x1, y0, x1, y1, x0, y1, g.U0, g.V0, g.U1, g.V1, c);
            }
            pen += g.AdvanceX * k;
        }
    }

    /// <summary>A piece of a picture on four corners, cut to the area.</summary>
    internal static void Patch(ImTextureRef tex, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, float u0, float v0, float u1, float v1, Col c)
    {
        _a[0] = new Pt { X = x0, Y = y0, U = u0, V = v0 }; _a[1] = new Pt { X = x1, Y = y1, U = u1, V = v0 }; _a[2] = new Pt { X = x2, Y = y2, U = u1, V = v1 }; _a[3] = new Pt { X = x3, Y = y3, U = u0, V = v1 };
        int n = Cut(4);
        for (int i = 1; i + 1 < n; i += 2)
        {
            Pt a = _a[0], b = _a[i], q = _a[i + 1], d = _a[i + 2 < n ? i + 2 : i + 1];
            _dl.AddImageQuad(tex, P(a.X, a.Y), P(b.X, b.Y), P(q.X, q.Y), P(d.X, d.Y), new float2(a.U, a.V), new float2(b.U, b.V), new float2(q.U, q.V), new float2(d.U, d.V), c);
        }
    }

    /// <summary>A picture, cut to the box's own shape (it is 16:9).</summary>
    public static void Image(ImTextureRef tex, float x, float y, float w, float h, int nx = 8, int ny = 5)
    {
        float ar = w / h / (16f / 9f), u0 = ar < 1 ? (1 - ar) / 2 : 0, v0 = ar > 1 ? (1 - 1 / ar) / 2 : 0, du = 1 - 2 * u0, dv = 1 - 2 * v0;
        var white = new Col(255, 255, 255, 255);
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                float a0 = (float)i / nx, a1 = (float)(i + 1) / nx, b0 = (float)j / ny, b1 = (float)(j + 1) / ny;
                _dl.AddImageQuad(tex, P(x + w * a0, y + h * b0), P(x + w * a1, y + h * b0), P(x + w * a1, y + h * b1), P(x + w * a0, y + h * b1),
                    new float2(u0 + du * a0, v0 + dv * b0), new float2(u0 + du * a1, v0 + dv * b0), new float2(u0 + du * a1, v0 + dv * b1), new float2(u0 + du * a0, v0 + dv * b1), white);
            }
    }

    /// <summary>style: 0 plain, 1 the one to press, 2 a risk, -1 not to be pressed now.</summary>
    public static bool Button(float x, float y, float w, float h, string label, int style = 0, bool lit = false, float size = 22)
    {
        bool over = style >= 0 && In(x, y, w, h);
        Col edge = style == 1 ? Go : style == 2 ? No : lit ? Blue : Rule;
        Fill(x, y, w, h, over ? CardHi : lit ? new Col(18, 46, 82, 255) : style == 1 ? new Col(14, 44, 26, 255) : style == 2 ? new Col(52, 18, 16, 255) : Card);
        Frame(x, y, w, h, over ? White : edge, 2);
        if (label.Length > 0) Say(x + w / 2, y + h / 2 - size * 0.56f, w - 12, size, label, style < 0 ? Dim : White, 0);
        return over && _click;
    }

    private static bool Solve(ReadOnlySpan<double> s, ReadOnlySpan<double> d, double[] h)
    {
        Span<double> a = stackalloc double[72];
        for (int i = 0; i < 4; i++)
        {
            double x = s[2 * i], y = s[2 * i + 1], u = d[2 * i], v = d[2 * i + 1];
            int p = 18 * i, q = p + 9;
            a[p] = x; a[p + 1] = y; a[p + 2] = 1; a[p + 6] = -u * x; a[p + 7] = -u * y; a[p + 8] = u;
            a[q + 3] = x; a[q + 4] = y; a[q + 5] = 1; a[q + 6] = -v * x; a[q + 7] = -v * y; a[q + 8] = v;
        }
        for (int c = 0; c < 8; c++)
        {
            int p = c;
            for (int r = c + 1; r < 8; r++) if (Math.Abs(a[r * 9 + c]) > Math.Abs(a[p * 9 + c])) p = r;
            if (Math.Abs(a[p * 9 + c]) < 1e-12) return false;
            if (p != c) for (int j = 0; j < 9; j++) (a[c * 9 + j], a[p * 9 + j]) = (a[p * 9 + j], a[c * 9 + j]);
            for (int r = 0; r < 8; r++)
            {
                if (r == c) continue;
                double f = a[r * 9 + c] / a[c * 9 + c];
                for (int j = c; j < 9; j++) a[r * 9 + j] -= f * a[c * 9 + j];
            }
        }
        for (int i = 0; i < 8; i++) h[i] = a[i * 9 + 8] / a[i * 9 + i];
        h[8] = 1;
        return true;
    }
}
