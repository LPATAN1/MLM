using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// A pane to draw on and to touch: a screen of some machine, in perspective on its glass, or the same page flat on the player's screen. All in the page's own units; the corners say where it
/// falls (a homography both ways, as the HLS's, the crate's and the habitat's screens).
/// </summary>
internal sealed partial class TouchPane
{
    private ImDrawListPtr _dl; private ImFontPtr _font; private ImTextureRef _tex;
    private readonly double[] _h = new double[9], _hi = new double[9];
    private static readonly float[] Bakes = { 10, 13, 16, 20, 26, 34, 44 };
    public float PxPerUnit, MouseX = -1, MouseY = -1, W, H; public bool Click, Held, Over;

    public static readonly ImColor8 Bg = new(7, 10, 15, 255), Card = new(17, 22, 30, 255), CardHi = new(30, 40, 54, 255), Rule = new(46, 56, 70, 255), White = new(238, 242, 246, 255), Grey = new(150, 160, 174, 255),
        Blue = new(74, 160, 255, 255), Green = new(74, 214, 128, 255), Amber = new(255, 186, 60, 255), Red = new(255, 84, 72, 255), Sand = new(214, 190, 150, 255);

    /// <summary>corners: the screen's points of its upper left, upper right, lower right, lower left. False: too small or behind.</summary>
    public bool Begin(ImDrawListPtr dl, ImFontPtr font, ImTextureRef tex, ReadOnlySpan<float2> corners, float w, float h, float2 mouse, bool click, bool held, bool within)
    {
        _dl = dl; _font = font; _tex = tex; W = w; H = h;
        Span<double> src = stackalloc double[] { 0, 0, w, 0, w, h, 0, h }, dst = stackalloc double[8];
        for (int i = 0; i < 4; i++) { if (float.IsNaN(corners[i].X)) return false; dst[2 * i] = corners[i].X; dst[2 * i + 1] = corners[i].Y; }
        if (!Homography(src, dst, _h) || !Homography(dst, src, _hi)) return false;
        PxPerUnit = (float)(Math.Sqrt((dst[2] - dst[0]) * (dst[2] - dst[0]) + (dst[3] - dst[1]) * (dst[3] - dst[1])) / w);
        if (PxPerUnit < 0.05f) return false;
        double k = _hi[6] * mouse.X + _hi[7] * mouse.Y + 1; float mx = (float)((_hi[0] * mouse.X + _hi[1] * mouse.Y + _hi[2]) / k), my = (float)((_hi[3] * mouse.X + _hi[4] * mouse.Y + _hi[5]) / k);
        Over = within && mx >= 0 && my >= 0 && mx <= w && my <= h; MouseX = Over ? mx : -1; MouseY = Over ? my : -1; Click = Over && click; Held = Over && held;
        return true;
    }

    public float2 P(double x, double y)
    {
        double w = _h[6] * x + _h[7] * y + 1;
        return new float2((float)((_h[0] * x + _h[1] * y + _h[2]) / w), (float)((_h[3] * x + _h[4] * y + _h[5]) / w));
    }
    public void Fill(float x, float y, float w, float h, ImColor8 c) => _dl.AddQuadFilled(P(x, y), P(x + w, y), P(x + w, y + h), P(x, y + h), c);
    public void Line(float x0, float y0, float x1, float y1, ImColor8 c, float t = 1.5f) => _dl.AddLine(P(x0, y0), P(x1, y1), c, Math.Max(1, t * PxPerUnit));
    public void Frame(float x, float y, float w, float h, ImColor8 c, float t = 1.5f) { Line(x, y, x + w, y, c, t); Line(x + w, y, x + w, y + h, c, t); Line(x + w, y + h, x, y + h, c, t); Line(x, y + h, x, y, c, t); }
    public void Quad(float2 a, float2 b, float2 c, float2 d, ImColor8 col) => _dl.AddQuadFilled(P(a.X, a.Y), P(b.X, b.Y), P(c.X, c.Y), P(d.X, d.Y), col);
    public void Dot(float x, float y, float r, ImColor8 c) => _dl.AddCircleFilled(P(x, y), Math.Max(1, r * PxPerUnit), c, r * PxPerUnit > 30 ? 64 : 24);
    public void Ring(float x, float y, float r, ImColor8 c, float t = 2) { const int N = 40; for (int i = 0; i < N; i++) { double a = i * 2 * Math.PI / N, b = (i + 1) * 2 * Math.PI / N; Line(x + r * (float)Math.Cos(a), y + r * (float)Math.Sin(a), x + r * (float)Math.Cos(b), y + r * (float)Math.Sin(b), c, t); } }

    private (ImFontBakedPtr f, float k) Bake(float size)
    {
        float px = size * PxPerUnit, bake = Bakes[^1];
        foreach (float b in Bakes) if (b >= px) { bake = b; break; }
        return (_font.GetFontBaked(bake), size / bake);
    }
    public float TextW(float size, string s) { var (f, k) = Bake(size); float w = 0; foreach (char c in s) w += f.GetCharAdvance(c); return w * k; }
    /// <summary>align: -1 from x, 0 centred on it, 1 ending at it.</summary>
    public void Text(float x, float y, float size, string s, ImColor8 c, int align = -1)
    {
        if (string.IsNullOrEmpty(s) || size * PxPerUnit < 3.5f) return;
        var (f, k) = Bake(size); float w = 0;
        if (align >= 0) foreach (char ch in s) w += f.GetCharAdvance(ch);
        float pen = align < 0 ? x : align == 0 ? x - w * k / 2 : x - w * k;
        foreach (char ch in s)
        {
            ImFontGlyphPtr g = f.FindGlyph(ch);
            if (g.IsNull()) { pen += f.GetCharAdvance(ch) * k; continue; }
            if (g.Visible != 0)
            {
                float x0 = pen + g.X0 * k, x1 = pen + g.X1 * k, y0 = y + g.Y0 * k, y1 = y + g.Y1 * k;
                _dl.AddImageQuad(_tex, P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1), new float2(g.U0, g.V0), new float2(g.U1, g.V0), new float2(g.U1, g.V1), new float2(g.U0, g.V1), c);
            }
            pen += g.AdvanceX * k;
        }
    }
    /// <summary>The same, cut short to fit.</summary>
    public void TextFit(float x, float y, float size, string s, ImColor8 c, float most) { if (TextW(size, s) > most) { while (s.Length > 1 && TextW(size, s + "...") > most) s = s[..^1]; s += "..."; } Text(x, y, size, s, c); }

    public bool In(float x, float y, float w, float h) => MouseX >= x && MouseX <= x + w && MouseY >= y && MouseY <= y + h;
    public bool Button(float x, float y, float w, float h, string label, bool on = true, bool lit = false, float size = 17, ImColor8? mark = null)
    {
        bool over = on && In(x, y, w, h);
        Fill(x, y, w, h, over ? CardHi : lit ? new ImColor8(20, 48, 78, 255) : Card); Fill(x, y + h - 3, w, 3, !on ? Rule : mark ?? (lit ? Blue : Rule));
        while (size > 12 && TextW(size, label) > w - 10) size--;
        Text(x + w / 2, y + h / 2 - size * 0.58f, size, label, on ? White : Grey, 0);
        return over && Click;
    }
    public void Bar(float x, float y, float w, float h, double f, ImColor8 c) { Fill(x, y, w, h, Rule); Fill(x, y, (float)(w * Math.Clamp(f, 0, 1)), h, c); }

    internal static bool Homography(ReadOnlySpan<double> s, ReadOnlySpan<double> d, double[] h)
    {
        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double x = s[2 * i], y = s[2 * i + 1], u = d[2 * i], v = d[2 * i + 1];
            a[2 * i, 0] = x; a[2 * i, 1] = y; a[2 * i, 2] = 1; a[2 * i, 6] = -u * x; a[2 * i, 7] = -u * y; a[2 * i, 8] = u;
            a[2 * i + 1, 3] = x; a[2 * i + 1, 4] = y; a[2 * i + 1, 5] = 1; a[2 * i + 1, 6] = -v * x; a[2 * i + 1, 7] = -v * y; a[2 * i + 1, 8] = v;
        }
        for (int c = 0; c < 8; c++)
        {
            int p = c;
            for (int r = c + 1; r < 8; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (Math.Abs(a[p, c]) < 1e-12) return false;
            if (p != c) for (int j = 0; j < 9; j++) (a[c, j], a[p, j]) = (a[p, j], a[c, j]);
            for (int r = 0; r < 8; r++) { if (r == c) continue; double f = a[r, c] / a[c, c]; for (int j = c; j < 9; j++) a[r, j] -= f * a[c, j]; }
        }
        for (int i = 0; i < 8; i++) h[i] = a[i, 8] / a[i, i];
        h[8] = 1;
        return true;
    }
}
