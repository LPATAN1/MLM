using System;
using System.Collections.Generic;
using System.IO;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The HLS flight deck's seven touch screens (user 10-30, the SpaceX cockpit photo: "tengo que poder interactuar
/// realísticamente con el ratón en esa pantalla, como si fuera una pantalla táctil real"; then "textos descuadrados,
/// más grandes, ver muchísimas cosas más pero visualmente"; then "un poco más SpaceX y no tan IA, que todo tenga
/// sentido"). The glass is modelled (tools/hls/blender props console_screen, seven placed by iva.py; HlsScreensGeo from
/// tools/hls/screens.py). Each glass is flat, so its picture on the monitor is exactly a homography of its four
/// projected corners: the interface - every line, fill and glyph - is mapped through it onto the glass in perspective,
/// and the mouse is read back through its inverse, so a touch lands where it is on the screen.
/// <para>Style after Crew Dragon's displays: black glass, a DIN face (Windows' Bahnschrift), white values with grey
/// labels and units, one blue accent, green / amber / red only for states, a caution and warning summary in the header
/// from real checks, critical commands armed by a first touch and sent by a second. Every number on them is the
/// vehicle's or the sky's (Sun and Earth elevation, Earth range and light time); none is made up. Text is laid out by
/// measuring the glyphs, so labels, values and units line up.</para>
/// </summary>
internal static partial class HlsScreens
{
    private const float VW = 1000, VH = 540;             // the interface's virtual pixels (1351 per metre of glass)
    private const double NoseX0 = -37.9233;
    private const double ViewRange = 4.0, Reach = 1.5;
    private const float NavH = 50, HeadH = 46;           // the navigation bar (foot) and the header
    private const double TiltLimit = 6.0;                // deg: the landing zone's safe slope, the touchdown limit
    private const double ConfirmS = 4.0;                 // s a critical command stays armed for its second touch

    private static readonly string[] Tabs = { "FLIGHT", "NAV", "ENGINES", "PROP", "ELEVATOR", "SYSTEMS", "CREW", "TRENDS", "POWER", "MISSION", "MEET", "DOCK", "REFUEL", "MAP", "LIFE", "SCIENCE" };
    private static readonly int[] PageOf = { 1, 2, 0, 5, 7, 4, 3, 13, 9, 3, 5 };   // left to right; the seats' own: 0, 2, 4, 6; 7-10: over the windows, one per seat

    // Dragon-like palette: black glass, grey structure, white values, one blue accent
    private static readonly ImColor8 BgC = new(6, 7, 9, 255);
    private static readonly ImColor8 CardC = new(17, 19, 23, 255);
    private static readonly ImColor8 Card2C = new(26, 29, 34, 255);
    private static readonly ImColor8 RuleC = new(46, 50, 57, 255);
    private static readonly ImColor8 LineC = new(92, 98, 108, 255);
    private static readonly ImColor8 WhiteC = new(240, 242, 245, 255);
    private static readonly ImColor8 GreyC = new(140, 146, 156, 255);
    private static readonly ImColor8 DarkGreyC = new(84, 89, 98, 255);
    private static readonly ImColor8 BlueC = new(61, 160, 255, 255);
    private static readonly ImColor8 GreenC = new(64, 214, 120, 255);
    private static readonly ImColor8 AmberC = new(255, 184, 48, 255);
    private static readonly ImColor8 AmberDC = new(70, 50, 12, 255);
    private static readonly ImColor8 RedC = new(255, 72, 62, 255);
    private static readonly ImColor8 LoxC = new(110, 170, 235, 255);
    private static readonly ImColor8 LoxDC = new(30, 50, 72, 255);
    private static readonly ImColor8 Ch4C = new(170, 180, 190, 255);
    private static readonly ImColor8 Ch4DC = new(44, 47, 52, 255);
    private static readonly ImColor8 GroundC = new(58, 54, 48, 255);

    // ------------------------------------------------------------------ the frame's projection of one screen

    private static ImDrawListPtr _dl;
    private static Camera _cam = null!;
    private static float2 _origin;
    private static double3 _centerEgo, _hostCci, _npPos, _com;
    private static doubleQuat _cci2cce, _asmb2cci, _np2asmb;
    private static double3 _c, _rt, _up;                 // this glass: centre, right, up (nose frame)
    private static readonly double[] _hm = new double[9];   // virtual px -> monitor px
    private static readonly double[] _hi = new double[9];   // monitor px -> virtual px
    private static float _pxPerV;                        // monitor pixels per virtual pixel (here, about)
    private static float2 _mouseV;                       // the mouse on this screen (virtual px), NaN off it
    private static bool _touch;                          // a click this frame that lands on this screen
    private static int _screen;
    private static Vehicle _host = null!;
    private static string _toast = "";
    private static double _toastAt;
    private static string _armed = "";                   // the critical command waiting for its confirming touch
    private static double _armedAt;
    private static ImFontPtr _font, _din;
    private static bool _dinTried;
    private static ImTextureRef _tex;

    // this glass's size (m) and its virtual height: the consoles' 0.74 x 0.40 m are VW x VH; the airlock panels' little
    // status screens (0.31 x 0.12 m) VW wide and as high as their shape gives (PanelVH)
    private static double _gw = HlsScreensGeo.W, _gh = HlsScreensGeo.H;
    private static float _vh = VH;
    private static readonly float PanelVH = (float)(VW * HlsAirlockGeo.PanelH / HlsAirlockGeo.PanelW);

    private static double3 Nose(double vx, double vy)
    {
        double u = (vx / VW - 0.5) * _gw, v = (0.5 - vy / _vh) * _gh;
        return _c + _rt * u + _up * v;
    }

    private static double3 Ego(double3 nose)
    {
        double3 asmb = _npPos + new double3(nose.X + NoseX0, nose.Y, nose.Z).Transform(_np2asmb);
        // exactly how KSA draws the parts (Vehicle.GetMatrixAsmb2Ego): through the orbit's state the screens came loose from
        // the 3D once docked to another vehicle (user 11-04)
        return _hostEgo + (asmb - _com).Transform(_asmb2ego);
    }

    private static float2 Project(double vx, double vy) => _origin + _cam.EgoToScreen(Ego(Nose(vx, vy)));

    private static float2 P(double x, double y)
    {
        double w = _hm[6] * x + _hm[7] * y + 1;
        return new float2((float)((_hm[0] * x + _hm[1] * y + _hm[2]) / w), (float)((_hm[3] * x + _hm[4] * y + _hm[5]) / w));
    }

    /// <summary>The homography taking s[i] to d[i] (four point pairs) into h; false if degenerate.</summary>
    private static bool Homography(ReadOnlySpan<double> s, ReadOnlySpan<double> d, double[] h)
    {
        Span<double> A = stackalloc double[72];
        for (int i = 0; i < 4; i++)
        {
            double x = s[2 * i], y = s[2 * i + 1], u = d[2 * i], v = d[2 * i + 1];
            int r1 = 18 * i, r2 = r1 + 9;
            A[r1] = x; A[r1 + 1] = y; A[r1 + 2] = 1; A[r1 + 3] = 0; A[r1 + 4] = 0; A[r1 + 5] = 0; A[r1 + 6] = -u * x; A[r1 + 7] = -u * y; A[r1 + 8] = u;
            A[r2] = 0; A[r2 + 1] = 0; A[r2 + 2] = 0; A[r2 + 3] = x; A[r2 + 4] = y; A[r2 + 5] = 1; A[r2 + 6] = -v * x; A[r2 + 7] = -v * y; A[r2 + 8] = v;
        }
        for (int c = 0; c < 8; c++)
        {
            int p = c;
            for (int r = c + 1; r < 8; r++) if (Math.Abs(A[9 * r + c]) > Math.Abs(A[9 * p + c])) p = r;
            if (Math.Abs(A[9 * p + c]) < 1e-12) return false;
            if (p != c) for (int j = 0; j < 9; j++) (A[9 * c + j], A[9 * p + j]) = (A[9 * p + j], A[9 * c + j]);
            for (int r = 0; r < 8; r++)
            {
                if (r == c) continue;
                double f = A[9 * r + c] / A[9 * c + c];
                for (int j = c; j < 9; j++) A[9 * r + j] -= f * A[9 * c + j];
            }
        }
        for (int i = 0; i < 8; i++) h[i] = A[9 * i + 8] / A[9 * i + i];
        h[8] = 1;
        return true;
    }

    // ------------------------------------------------------------------ drawing in virtual pixels

    private static float T(float t) => Math.Max(1f, t * _pxPerV);

    // Everything is drawn through a clip in virtual px: the screen, narrowed to the card being filled (Card sets it).
    // Nothing can leave its card or the glass (10-31: the elevator diagram in orbit, 18 km "to the ground", and the
    // profile's arcs on the way up ran out across the cabin).
    private static float _cx0, _cy0, _cx1 = VW, _cy1 = VH;

    // the part of the glass this pass shows (all of it, or one unhidden piece when seats or kittens hide the rest)
    private static Rect _shown = new(0, 0, VW, VH);

    private static void SetShown(Rect r) { _shown = r; ClipAll(); }

    private static readonly Rect FullV = new(0, 0, VW, VH);

    /// <summary>A glyph cut by a shown piece's edge only (not by its card's): inside the card's clip widened to the
    /// shown piece.</summary>
    private static bool GlyphIn(float x0, float y0, float x1, float y1) => x0 >= _cx0 - 30 && x1 <= _cx1 + 30 && y0 >= _cy0 - 30 && y1 <= _cy1 + 30;

    private static void ClipTo(float x0, float y0, float x1, float y1)
    {
        _cx0 = Math.Max(_shown.X0, x0); _cy0 = Math.Max(_shown.Y0, y0); _cx1 = Math.Min(_shown.X1, x1); _cy1 = Math.Min(_shown.Y1, y1);
    }

    private static void ClipAll() => ClipTo(0, 0, VW, VH);

    private static bool InClip(float x, float y) => x >= _cx0 - 0.01f && x <= _cx1 + 0.01f && y >= _cy0 - 0.01f && y <= _cy1 + 0.01f;

    // The card's clip holds what is drawn IN the card; something wholly outside it (the engine buttons under the last
    // card, 10-31: "me has quitado lo de encender y apagar motores") is not the card's, and is held by the screen only.
    private static float _sx0, _sy0, _sx1, _sy1;
    private static bool _widened;

    private static void Enter(float x0, float y0, float x1, float y1)
    {
        _widened = false;
        if (x1 < _cx0 || x0 > _cx1 || y1 < _cy0 || y0 > _cy1)
        {
            _sx0 = _cx0; _sy0 = _cy0; _sx1 = _cx1; _sy1 = _cy1;
            _cx0 = _shown.X0; _cy0 = _shown.Y0; _cx1 = _shown.X1; _cy1 = _shown.Y1;
            _widened = true;
        }
    }

    private static void Leave()
    {
        if (!_widened) return;
        _cx0 = _sx0; _cy0 = _sy0; _cx1 = _sx1; _cy1 = _sy1;
        _widened = false;
    }

    private static void Fill(float x, float y, float w, float h, ImColor8 c)
    {
        Enter(x, y, x + w, y + h);
        float x0 = Math.Max(x, _cx0), y0 = Math.Max(y, _cy0), x1 = Math.Min(x + w, _cx1), y1 = Math.Min(y + h, _cy1);
        Leave();
        if (x1 <= x0 || y1 <= y0) return;
        _dl.AddQuadFilled(P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1), c);
    }

    private static void Frame(float x, float y, float w, float h, ImColor8 c, float t = 1.2f)
    {
        Line(x, y, x + w, y, c, t); Line(x + w, y, x + w, y + h, c, t); Line(x + w, y + h, x, y + h, c, t); Line(x, y + h, x, y, c, t);
    }

    private static void Line(float x1, float y1, float x2, float y2, ImColor8 c, float t = 1.2f)
    {
        // a line is the card's if it starts or ends in it (a graph's line running out is cut at the card's edge)
        bool mine = InClip(x1, y1) || InClip(x2, y2);
        float a0 = _cx0, b0 = _cy0, a1 = _cx1, b1 = _cy1;
        if (!mine) { a0 = _shown.X0; b0 = _shown.Y0; a1 = _shown.X1; b1 = _shown.Y1; }
        if (ClipSeg(ref x1, ref y1, ref x2, ref y2, a0, b0, a1, b1)) _dl.AddLine(P(x1, y1), P(x2, y2), c, T(t));
    }

    private static readonly float2[] VPts = new float2[256], CPts = new float2[300], CPts2 = new float2[300];

    /// <summary>A polyline in virtual px (n points of VPts or the span), cut to the clip.</summary>
    private static void PolyV(ReadOnlySpan<float2> v, ImColor8 c, float t)
    {
        if (v.Length == 0) return;
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        foreach (float2 q in v) { bx0 = Math.Min(bx0, q.X); by0 = Math.Min(by0, q.Y); bx1 = Math.Max(bx1, q.X); by1 = Math.Max(by1, q.Y); }
        Enter(bx0, by0, bx1, by1);
        try { PolyV1(v, c, t); } finally { Leave(); }
    }

    private static void PolyV1(ReadOnlySpan<float2> v, ImColor8 c, float t)
    {
        bool all = true;
        foreach (float2 q in v) if (!InClip(q.X, q.Y)) { all = false; break; }
        if (all)
        {
            Span<float2> sp = v.Length <= 300 ? CPts.AsSpan(0, v.Length) : new float2[v.Length];
            for (int i = 0; i < v.Length; i++) sp[i] = P(v[i].X, v[i].Y);
            _dl.AddPolyline(sp, c, ImDrawFlags.None, T(t));
            return;
        }
        for (int i = 1; i < v.Length; i++) Line(v[i - 1].X, v[i - 1].Y, v[i].X, v[i].Y, c, t);
    }

    /// <summary>A convex polygon in virtual px, cut to the clip (Sutherland-Hodgman), filled.</summary>
    private static void PolyFillV(ReadOnlySpan<float2> v, ImColor8 c)
    {
        if (v.Length == 0) return;
        float bx0 = float.MaxValue, by0 = float.MaxValue, bx1 = float.MinValue, by1 = float.MinValue;
        foreach (float2 q in v) { bx0 = Math.Min(bx0, q.X); by0 = Math.Min(by0, q.Y); bx1 = Math.Max(bx1, q.X); by1 = Math.Max(by1, q.Y); }
        Enter(bx0, by0, bx1, by1);
        try { PolyFillV1(v, c); } finally { Leave(); }
    }

    private static void PolyFillV1(ReadOnlySpan<float2> v, ImColor8 c)
    {
        int n = Math.Min(v.Length, 120);
        for (int i = 0; i < n; i++) CPts[i] = v[i];
        float2[] a = CPts, b = CPts2;
        for (int edge = 0; edge < 4 && n > 0; edge++)
        {
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                float2 p0 = a[i], p1 = a[(i + 1) % n];
                float d0 = Side(edge, p0), d1 = Side(edge, p1);
                if (d0 >= 0) b[m++] = p0;
                if ((d0 >= 0) != (d1 >= 0)) b[m++] = p0 + (p1 - p0) * (d0 / (d0 - d1));
            }
            (a, b) = (b, a);
            n = m;
        }
        if (n < 3) return;
        Span<float2> sp = stackalloc float2[n];
        for (int i = 0; i < n; i++) sp[i] = P(a[i].X, a[i].Y);
        _dl.AddConvexPolyFilled(sp, c);
    }

    private static float Side(int edge, float2 p) => edge switch
    {
        0 => p.X - _cx0,
        1 => _cx1 - p.X,
        2 => p.Y - _cy0,
        _ => _cy1 - p.Y,
    };

    private static void Tri(float x1, float y1, float x2, float y2, float x3, float y3, ImColor8 c)
    {
        Span<float2> v = stackalloc float2[] { new(x1, y1), new(x2, y2), new(x3, y3) };
        PolyFillV(v, c);
    }

    private static readonly float2[] Pts = new float2[129];

    private static void Arc(float cx, float cy, float r, float a0, float a1, ImColor8 c, float t = 1.2f, int n = 48)
    {
        n = Math.Clamp(n, 2, 128);
        for (int i = 0; i <= n; i++)
        {
            double a = (a0 + (a1 - a0) * i / n) * Math.PI / 180;
            VPts[i] = new float2((float)(cx + r * Math.Sin(a)), (float)(cy - r * Math.Cos(a)));     // 0 deg up, clockwise
        }
        PolyV(new ReadOnlySpan<float2>(VPts, 0, n + 1), c, t);
    }

    private static void Circle(float cx, float cy, float r, ImColor8 c, float t = 1.2f) => Arc(cx, cy, r, 0, 360, c, t, r > 60 ? 96 : 40);

    private static void Disc(float cx, float cy, float r, ImColor8 c, int n = 32)
    {
        n = Math.Clamp(n, 3, 120);
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            VPts[i] = new float2((float)(cx + r * Math.Sin(a)), (float)(cy - r * Math.Cos(a)));
        }
        PolyFillV(new ReadOnlySpan<float2>(VPts, 0, n), c);
    }

    /// <summary>A filled ring sector (gauges): angles 0 up, clockwise.</summary>
    private static void Band(float cx, float cy, float r0, float r1, float a0, float a1, ImColor8 c)
    {
        int n = Math.Clamp((int)(Math.Abs(a1 - a0) / 6) + 1, 1, 60);
        for (int i = 0; i < n; i++)
        {
            double b0 = (a0 + (a1 - a0) * i / n) * Math.PI / 180, b1 = (a0 + (a1 - a0) * (i + 1) / n) * Math.PI / 180;
            Span<float2> q = stackalloc float2[]
            {
                new((float)(cx + r0 * Math.Sin(b0)), (float)(cy - r0 * Math.Cos(b0))), new((float)(cx + r1 * Math.Sin(b0)), (float)(cy - r1 * Math.Cos(b0))),
                new((float)(cx + r1 * Math.Sin(b1)), (float)(cy - r1 * Math.Cos(b1))), new((float)(cx + r0 * Math.Sin(b1)), (float)(cy - r0 * Math.Cos(b1))),
            };
            PolyFillV(q, c);
        }
    }

    private static readonly float[] BakeSizes = { 10, 13, 16, 20, 26, 34, 44 };

    /// <summary>The DIN face (Windows' Bahnschrift, the nearest to SpaceX's D-DIN) added to ImGui's atlas once; KSA's
    /// own font if it is missing. KSA clears the atlas when its font settings change: then it is added again.</summary>
    internal static unsafe ImFontPtr UiFont()
    {
        ImFontAtlasPtr atlas = ImGui.GetIO().Fonts;
        if (!_din.IsNull())
        {
            foreach (ImFontPtr f in atlas.Fonts) if (f.Ptr == _din.Ptr) return _din;
            _din = default;
            _dinTried = false;
        }
        if (!_dinTried)
        {
            _dinTried = true;
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "bahnschrift.ttf");
                if (File.Exists(path)) _din = atlas.AddFontFromFileTTF(path, 32f);
                Log.Info($"HLS screens: DIN face {(_din.IsNull() ? "missing - KSA's font" : "loaded")}");
            }
            catch (Exception ex)
            {
                Log.Debug($"HLS screens font: {ex.Message}");
                _din = default;
            }
        }
        return _din.IsNull() ? ImGui.GetFont() : _din;
    }

    private static float BakeFor(float size)
    {
        float px = size * _pxPerV;
        foreach (float b in BakeSizes) if (b >= px) return b;
        return BakeSizes[^1];
    }

    /// <summary>The width of a string at this size (virtual px), from its glyphs' advances.</summary>
    private static float Measure(string s, float size)
    {
        float bake = BakeFor(size);
        ImFontBakedPtr fb = _font.GetFontBaked(bake);
        float w = 0;
        foreach (char ch in s) w += fb.GetCharAdvance(ch);
        return w * size / bake;
    }

    /// <summary>Text on the glass in perspective: each glyph is a textured quad mapped through the screen's homography.
    /// size and (x, y) in virtual px, y the line's top; align -1 left, 0 centre, 1 right.</summary>
    private static void Text(float x, float y, float size, string s, ImColor8 c, int align = -1)
    {
        if (string.IsNullOrEmpty(s) || size * _pxPerV < 3.5f) return;
        float bake = BakeFor(size);
        ImFontBakedPtr fb = _font.GetFontBaked(bake);
        float k = size / bake;
        float pen = x;
        if (align >= 0)
        {
            float w = 0;
            foreach (char ch in s) w += fb.GetCharAdvance(ch);
            pen = align == 0 ? x - w * k / 2 : x - w * k;
        }
        {
            float tw = 0;
            foreach (char ch in s) tw += fb.GetCharAdvance(ch);
            Enter(pen, y, pen + tw * k, y + size);
        }
        foreach (char ch in s)
        {
            ImFontGlyphPtr g = fb.FindGlyph(ch);
            if (g.IsNull()) { pen += fb.GetCharAdvance(ch) * k; continue; }
            if (g.Visible != 0)
            {
                float x0 = pen + g.X0 * k, x1 = pen + g.X1 * k, y0 = y + g.Y0 * k, y1 = y + g.Y1 * k;
                if (InClip(x0, y0) && InClip(x1, y1) || _shown != FullV && InClip((x0 + x1) / 2, (y0 + y1) / 2) && GlyphIn(x0, y0, x1, y1)) _dl.AddImageQuad(_tex, P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1),
                                 new float2(g.U0, g.V0), new float2(g.U1, g.V0), new float2(g.U1, g.V1), new float2(g.U0, g.V1), c);
            }
            pen += g.AdvanceX * k;
        }
        Leave();
    }

    /// <summary>Text centred vertically on y (the line's middle), for keys and chips.</summary>
    private static void TextMid(float x, float y, float size, string s, ImColor8 c, int align = -1)
    {
        // the middle of a capital (its glyph's box in the baked font), not a guess at the face's metrics
        float bake = BakeFor(size);
        ImFontGlyphPtr g = _font.GetFontBaked(bake).FindGlyph('H');
        float mid = g.IsNull() ? size * 0.62f : (g.Y0 + g.Y1) / 2 * size / bake;
        Text(x, y - mid, size, s, c, align);
    }

    // the free labels drawn on this screen so far (cleared per pass of DrawScreen): a label that would land on one is
    // moved down a row with a leader line (user 10-31: "se juntan muchas veces algunas palabras y se solapan")
    private static readonly List<(float x0, float y0, float x1, float y1)> Placed = new();

    /// <summary>A label anchored at (x, y) (TextMid's y, its line's middle; align -1 left, 0 centre, 1 right), kept within
    /// [xmin, xmax] and off every label placed before it on this screen: moved down by rows of its height (a thin leader
    /// from the anchor when it moved); dropped if no row is free. rows: how many rows below it may use.</summary>
    private static void Label(float x, float y, float size, string s, ImColor8 c, int align = -1, float xmin = 6, float xmax = VW - 6,
                              int rows = 3)
    {
        if (string.IsNullOrEmpty(s)) return;
        float w = Measure(s, size), pad = 4;
        float left = align < 0 ? x : align == 0 ? x - w / 2 : x - w;
        left = Math.Clamp(left, xmin, Math.Max(xmin, xmax - w));
        for (int r = 0; r <= rows; r++)
        {
            float yy = y + r * (size + 4);
            var box = (left - pad, yy - size / 2 - 2, left + w + pad, yy + size / 2 + 2);
            bool hit = false;
            foreach (var b in Placed)
                if (box.Item1 < b.x1 && box.Item3 > b.x0 && box.Item2 < b.y1 && box.Item4 > b.y0) { hit = true; break; }
            if (hit) continue;
            Placed.Add(box);
            if (r > 0) Line(x, y - size / 2 + 2, Math.Clamp(x, left, left + w), yy - size / 2 - 1, c, 1);
            TextMid(left, yy, size, s, c);
            return;
        }
    }

    /// <summary>Reserves a box (virtual px) labels must keep off - a value or a bar already drawn there.</summary>
    private static void Reserve(float x, float y, float w, float h) => Placed.Add((x, y, x + w, y + h));

    private static string Fit(string s, float size, float w)
    {
        if (Measure(s, size) <= w) return s;
        while (s.Length > 1 && Measure(s + "..", size) > w) s = s[..^1];
        return s + "..";
    }

    private static bool Hover(float x, float y, float w, float h) =>
        !float.IsNaN(_mouseV.X) && _mouseV.X >= x && _mouseV.X <= x + w && _mouseV.Y >= y && _mouseV.Y <= y + h;

    private static bool Touched(float x, float y, float w, float h)
    {
        if (!_touch || !Hover(x, y, w, h)) return false;
        _touch = false;
        return true;
    }

    /// <summary>A touch key: dark, white label; lit = the state it sets is on (blue edge).</summary>
    private static bool Button(float x, float y, float w, float h, string label, bool enabled = true, bool lit = false)
    {
        bool hov = enabled && Hover(x, y, w, h);
        Fill(x, y, w, h, hov ? Card2C : CardC);
        if (lit) Fill(x, y, 4, h, BlueC);
        Frame(x, y, w, h, hov ? LineC : RuleC, 1);
        TextMid(x + w / 2, y + h / 2, 19, Fit(label, 19, w - 12), enabled ? WhiteC : DarkGreyC, 0);
        return enabled && Touched(x, y, w, h);
    }

    /// <summary>A critical command: the first touch arms it (amber, "CONFIRM"), a second within ConfirmS sends it.</summary>
    private static bool Critical(float x, float y, float w, float h, string label, string key, bool enabled = true)
    {
        double now = KsaBridge.Now;
        bool armed = _armed == key && now - _armedAt < ConfirmS && now >= _armedAt;
        bool hov = enabled && Hover(x, y, w, h);
        Fill(x, y, w, h, armed ? AmberDC : hov ? Card2C : CardC);
        Frame(x, y, w, h, armed ? AmberC : hov ? LineC : RuleC, armed ? 2 : 1);
        if (armed)
        {
            TextMid(x + w / 2, y + h / 2, 17, Fit("CONFIRM " + label, 17, w - 12), AmberC, 0);
            Fill(x, y + h - 3, w * (float)(1 - (now - _armedAt) / ConfirmS), 3, AmberC);
        }
        else TextMid(x + w / 2, y + h / 2, 19, Fit(label, 19, w - 12), enabled ? WhiteC : DarkGreyC, 0);
        if (!enabled || !Touched(x, y, w, h)) return false;
        if (armed) { _armed = ""; return true; }
        _armed = key;
        _armedAt = now;
        return false;
    }

    private static void Toast(string msg)
    {
        if (string.IsNullOrEmpty(msg)) return;
        _toast = msg;
        _toastAt = KsaBridge.Now;
    }

    /// <summary>A card: a dark panel with its title in small grey capitals and a rule under it.</summary>
    private static void Card(float x, float y, float w, float h, string title)
    {
        ClipAll();
        Fill(x, y, w, h, CardC);
        ClipTo(x, y, x + w, y + h);
        if (title == "") return;
        Text(x + 14, y + 9, 15, title, GreyC);
        Line(x + 14, y + 33, x + w - 14, y + 33, RuleC, 1);
    }

    /// <summary>A value: grey label above, the number large and white, its unit small and grey on the same baseline.</summary>
    private static void Value(float x, float y, string label, string val, string unit, ImColor8 c, float size = 30)
    {
        Text(x, y, 14, label, GreyC);
        Text(x, y + 18, size, val, c);
        if (unit != "") Text(x + Measure(val, size) + 5, y + 18 + size * 0.42f, 15, unit, GreyC);
    }

    /// <summary>A row: label left, value right-aligned at x + w with its unit after it.</summary>
    private static void Row(float x, float y, float w, string label, string val, ImColor8 c, string unit = "")
    {
        TextMid(x, y + 13, 16, label, GreyC);
        float uw = unit != "" ? Measure(unit, 15) + 6 : 0;
        TextMid(x + w - uw, y + 13, 20, val, c, 1);
        if (unit != "") TextMid(x + w, y + 14, 15, unit, GreyC, 1);
    }

    private static void Bar(float x, float y, float w, float h, double f, ImColor8 c)
    {
        Fill(x, y, w, h, Card2C);
        Fill(x, y, (float)(w * Math.Clamp(f, 0, 1)), h, c);
    }

    /// <summary>A state chip: a framed label in its state's colour; align -1 starts at x, 1 ends at x.</summary>
    /// <summary>The header's engine state, on every page: OFF / ARMED n / BURN n at the throttle, and the ring's.</summary>
    private static void HeaderStatus()
    {
        try
        {
            ReadEngines(_host);
            int armed = 0, burn = 0, dryN = 0, ringBurn = 0;
            double fr = 0;
            foreach (var e in Engs)
            {
                if (e.Ring) { if (e.Frac > 0.01) ringBurn++; continue; }
                if (e.Active) armed++;
                if (e.Dry) dryN++;
                if (e.Frac > 0.01) { burn++; fr = Math.Max(fr, e.Frac); }
            }
            int bN = 0;
            foreach (var n in BoostNoz) if (n.Frac > 0.01) bN++;
            if (bN > 0) { burn += bN; fr = 1; }
            string es = dryN > 0 ? $"ENG {dryN} NO PROP" : bN > 0 ? $"BOOSTER {bN}" : burn > 0 ? F($"BURN {burn}  {fr * 100:0}%") : armed > 0 ? $"ENG ARMED {armed}" : "ENG OFF";
            ImColor8 ec = dryN > 0 ? RedC : burn > 0 ? GreenC : armed > 0 ? BlueC : DarkGreyC;
            float w = Measure(es, 14) + 20, x = 300, y = 11;
            if (burn > 0) Fill(x, y, w, 24, new ImColor8(18, 64, 38, 255));
            Frame(x, y, w, 24, ec, 1.4f);
            TextMid(x + w / 2, y + 12, 14, es, burn > 0 ? WhiteC : ec, 0);
            if (ringBurn > 0 || HlsRing.IsAllowed(_host))
            {
                string rs = ringBurn > 0 ? "RING FIRING" : "RING ARMED";
                float rw = Measure(rs, 14) + 20, rx = 652;
                if (ringBurn > 0) Fill(rx, y, rw, 24, AmberDC);
                Frame(rx, y, rw, 24, ringBurn > 0 ? AmberC : BlueC, 1.4f);
                TextMid(rx + rw / 2, y + 12, 14, rs, ringBurn > 0 ? WhiteC : BlueC, 0);
            }
        }
        catch { }
    }

    private static void Chip(float x, float y, string s, ImColor8 c, int align = -1)
    {
        float w = Measure(s, 14) + 18;
        float x0 = align < 0 ? x : align == 0 ? x - w / 2 : x - w;
        Frame(x0, y, w, 24, c, 1.2f);
        TextMid(x0 + w / 2, y + 12, 14, s, c, 0);
    }

    // ------------------------------------------------------------------ every frame

    /// <summary>Once a frame (Mod.Frame).</summary>
    private static double _perfAt, _perfMs;
    private static int _perfFrames, _perfDrawn, _perfCut, _perfFeed, _perfIva;

    public static void Update()
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        int drawnBefore = _perfDrawn;
        Update1();
        // every 10 s: what the screens cost and what else ran (live view, IVA lighting), to tell the fps apart
        _perfMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _perfFrames++;
        try { if (Program.MainViewport.Mode == CameraMode.IVA) _perfIva++; } catch { }
        double now = Environment.TickCount64 / 1000.0;
        if (now - _perfAt > 10)
        {
            if (_perfAt > 0 && _perfDrawn > 0)
                Log.Info(F($"HLS screens PERF: {ImGui.GetIO().Framerate:0.0} fps, {_perfMs / _perfFrames:0.00} ms/frame, screens drawn {_perfDrawn / (double)_perfFrames:0.0}/frame, clipped passes {_perfCut}, live view {_perfFeed}/{_perfFrames} frames, IVA {_perfIva}/{_perfFrames}, occluders {Occ.Count}"));
            _perfAt = now; _perfMs = 0; _perfFrames = _perfDrawn = _perfCut = _perfFeed = _perfIva = 0;
        }
    }

    private static long _frameStamp;
    private static double3 _hostEgo;
    private static doubleQuat _asmb2ego;
    private static double _diagAt;

    /// <summary>11-04, screens and 3D apart once docked: every second, the screen's centre by the old way (orbit state) against
    /// KSA's draw matrix, and where the seat is drawn against the camera (0 when the camera sits on it).</summary>
    private static void PoseDiag(Vehicle host, IGameViewport vp)
    {
        double wall = Environment.TickCount64 / 1000.0;
        if (wall - _diagAt < 1) return;
        _diagAt = wall;
        bool docked = false;
        foreach (DockingPort d in host.Parts.DockingPorts.Modules) docked |= d.Docked;
        double3 asmb = _npPos + new double3(NoseX0 + 38.5, 0, 0).Transform(_np2asmb);
        double3 oldE = _centerEgo + (_hostCci + (asmb - _com).Transform(_asmb2cci)).Transform(_cci2cce);
        double3 newE = _hostEgo + (asmb - _com).Transform(_asmb2ego);
        double seatEgo = double.NaN, seatCache = double.NaN;
        if (vp.Mode == CameraMode.IVA && vp.IvaController.Seat is IVASeat s)
        {
            double3 sa = s.Parent.PositionVehicleAsmbOffset(s.PositionAsmb);
            seatEgo = (_hostEgo + (sa - _com).Transform(_asmb2ego)).Length();
            seatCache = (s.PositionAsmb.Transform(s.Parent.ComputeMatrixAsmb2VehicleAsmb()) - sa).Length();
        }
        // the interior part against the nose part it should sit on, and the glass: its corners' spread on the view
        string ivaS = "no iva";
        foreach (Part ip in host.Parts.Parts)
            if (ip.Template.Id == "KJHLS_IVA")
            {
                double3 d = (ip.PositionVehicleAsmb - _npPos).Transform(_np2asmb.Inverse());
                double3 axis = new double3(1, 0, 0).Transform(ip.Asmb2VehicleAsmb), axisN = new double3(1, 0, 0).Transform(_np2asmb);
                double3 side = new double3(0, 1, 0).Transform(ip.Asmb2VehicleAsmb), sideN = new double3(0, 1, 0).Transform(_np2asmb);
                ivaS = F($"iva-nose {d.X:0.0000} {d.Y:0.0000} {d.Z:0.0000} axis {(axis - axisN).Length():0.0000} side {(side - sideN).Length():0.0000}");
                break;
            }
        Log.Info(ivaS + F($" view {vp.Size.X:0}x{vp.Size.Y:0}"));
        Log.Info(F($"POSEDIAG docked {docked} parts {host.Parts.Parts.Length} old-new {(oldE - newE).Length():0.0000} m, seat-cam {seatEgo:0.0000} m, seat cache {seatCache:0.0000} m, com {_com.X:0.000} {_com.Y:0.000} {_com.Z:0.000}, nose {_npPos.X:0.000} {_npPos.Y:0.000} {_npPos.Z:0.000}, rates {host.BodyRates.Length() * 57.2958:0.000} deg/s, follow {(_cam.Following == host ? "host" : "OTHER")}, warp {Universe.GetSimulationSpeed():0} real {WarpPilot.RealRate:0.0}, state-age {(host.GetPositionCci() - host.Orbit.StateVectors.PositionCci).Length():0.000} m"));
    }

    private static void Update1()
    {
        _frameStamp++;
        HlsDockFlow.Update();
        try
        {
            Vehicle? cv = Program.ControlledVehicle;
            if (cv == null) return;
            Vehicle? host = cv is KittenEva ke ? HlsElevator.NearbyHls(ke, 60) : HlsElevator.Has(cv) ? cv : null;
            if (host == null || HlsElevator.NosePart(host) is not Part np) return;
            IGameViewport vp = Program.MainViewport;
            _cam = vp.GetCamera();
            IParentBody body = host.Orbit.Parent;
            if (body is not IPosition bodyPos) return;
            _host = host;
            _dl = ImGuiHelper.GetOverlayDrawList(vp);
            _origin = vp.Position;
            _font = UiFont();
            _tex = _font.ContainerAtlas.TexRef;
            _centerEgo = _cam.EclToEgo(bodyPos.GetPositionEcl());
            _cci2cce = body.GetCci2Cce();
            _hostCci = host.Orbit.StateVectors.PositionCci;
            _asmb2cci = host.GetAsmb2Cci();
            _com = host.CenterOfMassAsmb;
            _npPos = np.PositionVehicleAsmb;
            _np2asmb = np.Asmb2VehicleAsmb;
            _hostEgo = _cam.GetPositionEgo(host);
            _asmb2ego = host.Asmb2Ego;
            PoseDiag(host, vp);
            // the camera in the nose frame
            double3 camAsmb = (-_hostEgo).Transform(_asmb2ego.Inverse()) + _com;
            double3 camN = (camAsmb - _npPos).Transform(_np2asmb.Inverse());
            camN = new double3(camN.X - NoseX0, camN.Y, camN.Z);
            // who may touch: from a seat (IVA, the cursor freed with ALT), or a kitten standing at the console
            bool iva = cv == host && vp.Mode == CameraMode.IVA;
            if (iva && !ImGui.GetIO().KeyAlt)
            {
                const string hint = "Hold ALT to use the cursor and touch the screens";
                float2 at = _origin + new float2(vp.Size.X / 2f - 3.6f * hint.Length, vp.Size.Y - 60);
                _dl.AddRectFilled(at - new float2(8, 5), at + new float2(7.2f * hint.Length + 8, 21), new ImColor8(5, 10, 18, 180));
                _dl.AddText(at, WhiteC, hint);
            }
            (double h, double y, double z)? kitten = cv is KittenEva k2 ? HlsDecks.NoseLocal(host, k2) : null;
            bool click = !ImGui.GetIO().WantCaptureMouse && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            float2 mouse = HlsCrew.Pointer();
            Sample(host);
            Occluders(host);
            _cw = null;
            Span<double> src = stackalloc double[8], dst = stackalloc double[8];
            // where the eye is: inside the hull, on the airlock deck or up on the main level (the screens are drawn over
            // the picture - a floor or the hull between does not hide them by itself)
            bool eyeIn = Math.Sqrt(camN.Y * camN.Y + camN.Z * camN.Z) < HlsDecks.HullR(camN.X) - 0.05;
            bool eyeDeck0 = eyeIn && camN.X > 34.98 && camN.X < HlsAirlockGeo.AirTop;
            bool eyeMain = eyeIn && camN.X > 37.80;
            for (int i = 0; i < HlsScreensGeo.Screens.Length; i++)
            {
                var g = HlsScreensGeo.Screens[i];
                _gw = HlsScreensGeo.W; _gh = HlsScreensGeo.H; _vh = VH;
                _c = new double3(g.Ch, g.Cy, g.Cz);
                _rt = new double3(g.Rh, g.Ry, g.Rz);
                _up = new double3(g.Uh, g.Uy, g.Uz);
                double3 toCam = camN - _c;
                if (toCam.Length() > ViewRange) continue;
                if (!eyeMain) continue;                           // from below the main level's floor or outside the hull
                double3 n = double3.Cross(_up, _rt);              // the glass's normal, out of its face
                if (n.Y * _c.Y + n.Z * _c.Z > 0) n = -n;          // toward the axis (the seats)
                if (double3.Dot(toCam, n) <= 0.02) continue;      // behind it or edge on
                // the homography from its corners (all in front of the camera)
                bool ok = true;
                float2 q;
                q = Project(0, 0); ok &= !float.IsNaN(q.X); src[0] = 0; src[1] = 0; dst[0] = q.X; dst[1] = q.Y;
                q = Project(VW, 0); ok &= !float.IsNaN(q.X); src[2] = VW; src[3] = 0; dst[2] = q.X; dst[3] = q.Y;
                q = Project(VW, VH); ok &= !float.IsNaN(q.X); src[4] = VW; src[5] = VH; dst[4] = q.X; dst[5] = q.Y;
                q = Project(0, VH); ok &= !float.IsNaN(q.X); src[6] = 0; src[7] = VH; dst[6] = q.X; dst[7] = q.Y;
                if (!ok || !Homography(src, dst, _hm) || !Homography(dst, src, _hi)) continue;
                // in view if its outline overlaps the picture at all (the centre or the corners in view were not enough:
                // zoomed in, the screen is bigger than the view and every one of them lies outside it, 10-31)
                {
                    Rect bb = Bounds(dst);
                    if (bb.X1 < _origin.X || bb.Y1 < _origin.Y || bb.X0 > _origin.X + vp.Size.X || bb.Y0 > _origin.Y + vp.Size.Y) continue;
                }
                float2 pc = P(VW / 2, VH / 2), pd = P(VW / 2, VH / 2 + 10);
                _pxPerV = (float)Math.Sqrt((pd.X - pc.X) * (pd.X - pc.X) + (pd.Y - pc.Y) * (pd.Y - pc.Y)) / 10f;
                if (_pxPerV < 0.10f) continue;                    // too small to read
                bool reach = iva || (kitten is var (kh, ky, kz) && Dist(_c, kh, ky, kz) < Reach);
                // what of it the seats and kittens in front hide (user 10-30: the screens showed through the seats): rays
                // from the eye to a grid on the glass, in 3D - the screen-space silhouettes of before went wild when a
                // box's corner passed behind the camera and blanked screens for a frame (10-31)
                var vis = Unblocked(camN, out double seenFrac);
                if (vis.Count == 0) continue;
                bool whole = vis.Count == 1 && vis[0] == new Rect(0, 0, VW, VH);
                if (seenFrac < 0.3 && _lastSeen[i] > 0.9 && Environment.TickCount64 / 1000.0 - _occLogAt > 2)
                {
                    _occLogAt = Environment.TickCount64 / 1000.0;
                    Log.Info(F($"HLS screens: screen {i} {seenFrac * 100:0}% seen (was {_lastSeen[i] * 100:0}%) - eye h {camN.X:0.00} y {camN.Y:0.00} z {camN.Z:0.00}; hit by: {_hitBy}"));
                }
                _lastSeen[i] = seenFrac;
                _perfDrawn++;
                if (!whole) _perfCut++;
                _mouseV = Unproject(mouse);
                bool mouseSeen = false;
                foreach (var r0 in vis) mouseSeen |= _mouseV.X >= r0.X0 && _mouseV.X <= r0.X1 && _mouseV.Y >= r0.Y0 && _mouseV.Y <= r0.Y1;
                _touch = click && reach && !float.IsNaN(_mouseV.X) && mouseSeen;
                _screen = i;
                foreach (var r0 in vis)
                {
                    SetShown(r0);
                    DrawScreen();
                    _touch = false;
                }
                SetShown(new Rect(0, 0, VW, VH));
            }
            // the airlock panels' status screens (user 10-31: the airlock's state on the panel's own black screen)
            for (int j = 0; j < HlsAirlockGeo.PanelScreens.Length && HlsAirlock.Has(host); j++)
            {
                var g = HlsAirlockGeo.PanelScreens[j];
                _gw = HlsAirlockGeo.PanelW; _gh = HlsAirlockGeo.PanelH; _vh = PanelVH;
                _c = new double3(g.Ch, g.Cy, g.Cz);
                _rt = new double3(g.Rh, g.Ry, g.Rz);
                _up = new double3(g.Uh, g.Uy, g.Uz);
                double3 toCam = camN - _c;
                if (toCam.Length() > 6) continue;
                // drawn over the picture, nothing hides it by itself (10-31: seen through the walls): only from the airlock
                // deck, inside the hull, on the panel's own side of the airlock's wall
                if (!eyeDeck0 || (j == 0) != (camN.Z < HlsAirlockGeo.AirZ)) continue;
                if (double3.Dot(toCam, double3.Cross(_rt, _up)) <= 0.02) continue;      // its face (fwd = right x up)
                bool ok = true;
                float2 q;
                q = Project(0, 0); ok &= !float.IsNaN(q.X); src[0] = 0; src[1] = 0; dst[0] = q.X; dst[1] = q.Y;
                q = Project(VW, 0); ok &= !float.IsNaN(q.X); src[2] = VW; src[3] = 0; dst[2] = q.X; dst[3] = q.Y;
                q = Project(VW, _vh); ok &= !float.IsNaN(q.X); src[4] = VW; src[5] = _vh; dst[4] = q.X; dst[5] = q.Y;
                q = Project(0, _vh); ok &= !float.IsNaN(q.X); src[6] = 0; src[7] = _vh; dst[6] = q.X; dst[7] = q.Y;
                if (!ok || !Homography(src, dst, _hm) || !Homography(dst, src, _hi)) continue;
                Rect bb = Bounds(dst);
                if (bb.X1 < _origin.X || bb.Y1 < _origin.Y || bb.X0 > _origin.X + vp.Size.X || bb.Y0 > _origin.Y + vp.Size.Y) continue;
                float2 pc = P(VW / 2, _vh / 2), pd = P(VW / 2, _vh / 2 + 10);
                _pxPerV = (float)Math.Sqrt((pd.X - pc.X) * (pd.X - pc.X) + (pd.Y - pc.Y) * (pd.Y - pc.Y)) / 10f;
                if (_pxPerV < 0.04f) continue;
                _mouseV = new float2(float.NaN, float.NaN);
                _touch = false;
                // what the kittens in front hide of it (10-31: the screen showed through the kitten standing at it)
                var pvis = Unblocked(camN, out _);
                foreach (var r0 in pvis)
                {
                    SetShown(r0);
                    DrawAirlockPanel();
                }
            }
            // the elevator's control panels (11-01): on the chamber's wall by the outer door, and inside the cage
            bool chamber = eyeDeck0 && camN.Z > HlsAirlockGeo.AirZ;
            for (int j = 0; j < 2 && HlsElevator.Has(host); j++)
            {
                bool cagePanel = j == 1;
                _gw = cagePanel ? HlsElevatorPanelGeo.CageScreenW : HlsElevatorPanelGeo.ScreenW;
                _gh = cagePanel ? HlsElevatorPanelGeo.CageScreenH : HlsElevatorPanelGeo.ScreenH;
                _vh = (float)(VW * _gh / _gw);
                if (j == 0)
                {
                    var (wc, wr, wu) = (HlsElevatorPanelGeo.WallC, HlsElevatorPanelGeo.WallR, HlsElevatorPanelGeo.WallU);
                    _c = new double3(wc.H, wc.Y, wc.Z); _rt = new double3(wr.H, wr.Y, wr.Z); _up = new double3(wu.H, wu.Y, wu.Z);
                }
                else
                {
                    var (cc, cr, cu) = (HlsElevatorPanelGeo.CageC, HlsElevatorPanelGeo.CageR, HlsElevatorPanelGeo.CageU);
                    if (HlsElevator.CageToNose(host, new double3(cc.X, cc.Y, cc.Z)) is not double3 c0) continue;
                    if (HlsElevator.CageToNose(host, new double3(cc.X + cr.X, cc.Y + cr.Y, cc.Z + cr.Z)) is not double3 r1) continue;
                    if (HlsElevator.CageToNose(host, new double3(cc.X + cu.X, cc.Y + cu.Y, cc.Z + cu.Z)) is not double3 u1) continue;
                    _c = c0; _rt = r1 - c0; _up = u1 - c0;
                }
                double3 toCam = camN - _c;
                if (toCam.Length() > 6) continue;
                // drawn over the picture: only where nothing solid can stand between - the wall's from inside the chamber;
                // the cage's from the chamber while it is in or at the airlock, else from the chamber or outside the hull
                if (j == 0 && !chamber) continue;
                if (j == 1)
                {
                    bool cageIn = Math.Sqrt(_c.Y * _c.Y + _c.Z * _c.Z) < HlsDecks.HullR(_c.X) - 0.05;
                    if (cageIn ? !chamber : eyeIn && !chamber) continue;
                }
                if (double3.Dot(toCam, double3.Cross(_rt, _up)) <= 0.02) continue;      // its face (fwd = right x up)
                bool ok = true;
                float2 q;
                q = Project(0, 0); ok &= !float.IsNaN(q.X); src[0] = 0; src[1] = 0; dst[0] = q.X; dst[1] = q.Y;
                q = Project(VW, 0); ok &= !float.IsNaN(q.X); src[2] = VW; src[3] = 0; dst[2] = q.X; dst[3] = q.Y;
                q = Project(VW, _vh); ok &= !float.IsNaN(q.X); src[4] = VW; src[5] = _vh; dst[4] = q.X; dst[5] = q.Y;
                q = Project(0, _vh); ok &= !float.IsNaN(q.X); src[6] = 0; src[7] = _vh; dst[6] = q.X; dst[7] = q.Y;
                if (!ok || !Homography(src, dst, _hm) || !Homography(dst, src, _hi)) continue;
                Rect bb = Bounds(dst);
                if (bb.X1 < _origin.X || bb.Y1 < _origin.Y || bb.X0 > _origin.X + vp.Size.X || bb.Y0 > _origin.Y + vp.Size.Y) continue;
                float2 pc = P(VW / 2, _vh / 2), pd = P(VW / 2, _vh / 2 + 10);
                _pxPerV = (float)Math.Sqrt((pd.X - pc.X) * (pd.X - pc.X) + (pd.Y - pc.Y) * (pd.Y - pc.Y)) / 10f;
                if (_pxPerV < 0.04f) continue;
                _mouseV = new float2(float.NaN, float.NaN);
                _touch = false;
                var evis = Unblocked(camN, out _);
                foreach (var r0 in evis)
                {
                    SetShown(r0);
                    DrawElevatorPanel(j == 1);
                }
            }
            // the life-support station on the CO2 scrubber cabinet (12-13): its own screen, touch, from the airlock deck
            if (eyeDeck0 && camN.Z < HlsAirlockGeo.AirZ)
            {
                _gw = HlsLifePanelGeo.ScreenW; _gh = HlsLifePanelGeo.ScreenH;
                _vh = (float)(VW * _gh / _gw);
                var (lc, lr, lu) = (HlsLifePanelGeo.C, HlsLifePanelGeo.R, HlsLifePanelGeo.U);
                _c = new double3(lc.H, lc.Y, lc.Z); _rt = new double3(lr.H, lr.Y, lr.Z); _up = new double3(lu.H, lu.Y, lu.Z);
                double3 toCam = camN - _c;
                if (toCam.Length() <= 6 && double3.Dot(toCam, double3.Cross(_rt, _up)) > 0.02)
                {
                    bool ok = true;
                    float2 q;
                    q = Project(0, 0); ok &= !float.IsNaN(q.X); src[0] = 0; src[1] = 0; dst[0] = q.X; dst[1] = q.Y;
                    q = Project(VW, 0); ok &= !float.IsNaN(q.X); src[2] = VW; src[3] = 0; dst[2] = q.X; dst[3] = q.Y;
                    q = Project(VW, _vh); ok &= !float.IsNaN(q.X); src[4] = VW; src[5] = _vh; dst[4] = q.X; dst[5] = q.Y;
                    q = Project(0, _vh); ok &= !float.IsNaN(q.X); src[6] = 0; src[7] = _vh; dst[6] = q.X; dst[7] = q.Y;
                    if (ok && Homography(src, dst, _hm) && Homography(dst, src, _hi))
                    {
                        Rect bb = Bounds(dst);
                        bool inView = !(bb.X1 < _origin.X || bb.Y1 < _origin.Y || bb.X0 > _origin.X + vp.Size.X || bb.Y0 > _origin.Y + vp.Size.Y);
                        float2 pc = P(VW / 2, _vh / 2), pd = P(VW / 2, _vh / 2 + 10);
                        _pxPerV = (float)Math.Sqrt((pd.X - pc.X) * (pd.X - pc.X) + (pd.Y - pc.Y) * (pd.Y - pc.Y)) / 10f;
                        if (inView && _pxPerV >= 0.04f)
                        {
                            bool reach = iva || (kitten is var (kh2, ky2, kz2) && Dist(_c, kh2, ky2, kz2) < Reach);
                            var lvis = Unblocked(camN, out _);
                            _mouseV = Unproject(mouse);
                            bool mouseSeen = false;
                            foreach (var r0 in lvis) mouseSeen |= _mouseV.X >= r0.X0 && _mouseV.X <= r0.X1 && _mouseV.Y >= r0.Y0 && _mouseV.Y <= r0.Y1;
                            _touch = click && reach && !float.IsNaN(_mouseV.X) && mouseSeen;
                            foreach (var r0 in lvis)
                            {
                                SetShown(r0);
                                DrawLifePanel();
                                _touch = false;
                            }
                        }
                    }
                }
            }
            _gw = HlsScreensGeo.W; _gh = HlsScreensGeo.H; _vh = VH;
            SetShown(new Rect(0, 0, VW, VH));
        }
        catch (Exception ex)
        {
            Log.Debug($"HLS screens: {ex.Message}");
        }
    }

    /// <summary>An airlock panel's status screen (VW x PanelVH virtual px): the airlock's state, the pressure with its bar,
    /// while it cycles the step with dots and a striped bar running along, a blinking light; the doors; the last message.</summary>
    private static void DrawAirlockPanel()
    {
        Placed.Clear();
        float H = PanelVH;
        ClipTo(0, 0, VW, H);
        Fill(0, 0, VW, H, BgC);
        Vehicle v = _host;
        double t = KsaBridge.Now;
        double p = HlsAirlock.Pressure(v), frac = Math.Clamp(p / HlsAirlock.Cabin, 0, 1);
        var (step, prog, cycling) = HlsAirlock.Cycle(v);
        bool vac = p < 1, full = p > HlsAirlock.Cabin - 0.5;
        ImColor8 state = cycling ? AmberC : vac ? RedC : full ? GreenC : AmberC;
        string word = cycling ? "CYCLING" : vac ? "VACUUM" : full ? "PRESSURIZED" : "PARTIAL";
        // header
        Fill(0, 0, VW, 62, Card2C);
        TextMid(28, 31, 34, "AIRLOCK", WhiteC);
        bool on = !cycling || (t * 2.5 % 1.0) < 0.6;
        Disc(VW - 40, 31, 15, on ? state : Card2C, 20);
        TextMid(VW - 72, 31, 34, word, state, 1);
        // pressure: the number and its bar
        Text(28, 80, 84, F($"{p:0.0}"), WhiteC);
        TextMid(28 + Measure(F($"{p:0.0}"), 84) + 14, 140, 30, "KPA", GreyC);
        float bx = 420, bw = VW - bx - 30;
        Fill(bx, 112, bw, 34, Card2C);
        Fill(bx, 112, bw * (float)frac, 34, vac ? RedC : full ? GreenC : AmberC);
        Line(bx + bw, 104, bx + bw, 154, GreyC, 2);
        TextMid(bx, 172, 22, "0", GreyC);
        TextMid(bx + bw, 172, 22, F($"{HlsAirlock.Cabin:0.0}"), GreyC, 1);
        // the step running, or ready
        float sy = 222;
        if (cycling)
        {
            TextMid(28, sy, 34, step + new string('.', (int)(t * 3) % 4), AmberC);
            TextMid(VW - 30, sy, 34, F($"{prog * 100:0}%"), AmberC, 1);
            float py = sy + 30, ph = 30, pw = VW - 56;
            Fill(28, py, pw, ph, Card2C);
            float fill = pw * (float)Math.Clamp(prog, 0, 1);
            Fill(28, py, fill, ph, AmberC);
            float off = (float)(t * 120 % 60);
            ClipTo(28, py, 28 + fill, py + ph);
            for (float x = -60 + off; x < fill; x += 60) Line(28 + x, py + ph, 28 + x + 30, py, BgC, 9);
            ClipTo(0, 0, VW, H);
        }
        else TextMid(28, sy, 32, vac ? "READY - OUTER DOOR MAY OPEN" : full ? "READY - INNER HATCH MAY OPEN" : "EQUALIZE BEFORE OPENING", GreyC);
        // the doors and the last message
        double ho = HlsAirlock.HatchOpeningCached(v);
        bool outerShut = HlsElevator.Stowed(v);
        float dy = H - 70;
        TextMid(28, dy, 28, "INNER HATCH", GreyC);
        TextMid(250, dy, 30, ho > 0.999 ? "OPEN" : ho < 0.001 ? "SHUT" : F($"{ho * 100:0}%"), ho < 0.001 ? WhiteC : AmberC);
        TextMid(520, dy, 28, "OUTER DOOR", GreyC);
        TextMid(730, dy, 30, outerShut ? "SHUT" : "OPEN", outerShut ? WhiteC : AmberC);
        string msg = HlsAirlock.LastMessage(v);
        if (msg != "") TextMid(28, H - 26, 24, Fit(msg.ToUpperInvariant(), 24, VW - 56), AmberC);
    }

    private static readonly string[] ElvWords = { "DEPLOY", "LOWER", "RAISE", "STOP", "STOW" };

    /// <summary>An elevator panel's status screen (VW x ElvVH virtual px, user 11-01: "subir, distancia al suelo,
    /// guardar"): the cage's state with a lamp, its height over the ground in big figures, a shaft gauge (airlock at the
    /// top, the ground at the foot, the cage on it), the status line or the last press's answer, and the five buttons'
    /// labels along its foot right over them (lit when they would do something).</summary>
    private static void DrawElevatorPanel(bool inCage)
    {
        Placed.Clear();
        float H = _vh;
        ClipTo(0, 0, VW, H);
        Fill(0, 0, VW, H, BgC);
        Vehicle v = _host;
        double t = KsaBridge.Now;
        bool stowed = HlsElevator.Stowed(v), moving = HlsElevator.Moving(v), atLock = HlsElevator.AtAirlock(v);
        double hg = HlsElevator.HeightAboveGround(v), down = HlsElevator.Down(v);
        bool onGround = !stowed && !moving && !double.IsNaN(hg) && hg < 0.15 && down > 0.05;
        string word = stowed ? "STOWED" : moving ? "MOVING" : onGround ? "ON GROUND" : atLock ? "AT AIRLOCK"
            : HlsElevator.Pos(v) < HlsElevator.DeployTime - 0.05 ? "BOOMS PART OUT" : "STOPPED";
        ImColor8 state = moving ? AmberC : stowed ? GreyC : onGround || atLock ? GreenC : AmberC;
        // header
        Fill(0, 0, VW, 70, Card2C);
        TextMid(28, 35, 36, inCage ? "ELEVATOR  -  CAGE" : "ELEVATOR", WhiteC);
        bool on = !moving || (t * 2.5 % 1.0) < 0.6;
        Disc(VW - 42, 35, 16, on ? state : Card2C, 20);
        TextMid(VW - 76, 35, 30, word, state, 1);
        // the height over the ground, big
        string big, unit;
        if (stowed) { big = "IN"; unit = "STOWED IN THE AIRLOCK"; }
        else if (double.IsNaN(hg)) { big = "-"; unit = "NO GROUND UNDER THE CAGE"; }
        else { var (hs, hu) = Len(hg); big = hs; unit = hu.ToUpperInvariant() + " ABOVE THE GROUND"; }
        Text(28, 92, 120, big, WhiteC);
        TextMid(32 + Measure(big, 120) + 14, 190, 26, unit, GreyC);
        TextMid(28, 252, 26, F($"CABLE OUT {down:0.0} M"), GreyC);
        // the shaft gauge: the airlock at the top, the ground at the foot, the cage on it
        float gx = VW - 120, gy0 = 96, gy1 = 400;
        Fill(gx, gy0, 18, gy1 - gy0, Card2C);
        Fill(gx - 22, gy0 - 4, 62, 8, LineC);
        Fill(gx - 34, gy1, 86, 10, GroundC);
        TextMid(gx - 30, gy0, 20, "AIRLOCK", GreyC, 1);
        TextMid(gx - 30, gy1 + 4, 20, "GROUND", GreyC, 1);
        double span = down + (double.IsNaN(hg) ? 0 : hg);
        float f = stowed ? 0f : span > 0.05 ? (float)Math.Clamp(down / span, 0, 1) : 0f;
        float cy = gy0 + 12 + (gy1 - gy0 - 30) * f;
        Fill(gx - 16, cy - 12, 50, 28, stowed ? DarkGreyC : state);
        if (moving)
        {
            float ay = cy + ((t * 2) % 1.0 < 0.5 ? 0 : 6);
            Tri(gx + 48, ay - 6, gx + 64, ay - 6, gx + 56, ay + 6, AmberC);
        }
        // the status line, or the last press's answer for a while
        string msg = HlsElevator.Status(v).ToUpperInvariant();
        ImColor8 mc = moving ? AmberC : WhiteC;
        if (t - HlsInteract.ElvMsgAt < 5 && HlsInteract.ElvMsg != "") { msg = HlsInteract.ElvMsg.ToUpperInvariant(); mc = RedC; }
        TextMid(28, 330, 26, Fit(msg, 26, gx - 90), mc);
        // the buttons' labels, each right over its button (75 mm apart under the 0.36 m glass)
        float ly = H - 52;
        Fill(0, ly - 30, VW, H - ly + 30, CardC);
        for (int i = 0; i < ElvWords.Length; i++)
        {
            double pitch = inCage ? HlsElevatorPanelGeo.CagePitch : HlsElevatorPanelGeo.Pitch;
            float x = VW / 2f + (float)((i - 2) * pitch / _gw * VW);
            bool en = HlsElevator.PanelEnabled(v, HlsElevatorPanelGeo.Ids[i]);
            ImColor8 c = !en ? DarkGreyC : i == 3 ? RedC : WhiteC;
            TextMid(x, ly, 28, ElvWords[i], c, 0);
            Tri(x - 9, H - 18, x + 9, H - 18, x, H - 6, c);
        }
    }

    // ------------------------------------------------------------------ occlusion
    // The screens are drawn over the 3D picture (ImGui), so nothing in front hides them by itself: boxes round the
    // seats (back and pan, tools/hls/blender/props.py flight_seat) and the kittens cut their projections out, by clip
    // rectangles (screen bounds minus each occluder's projected bounds; a box's bounds hide a little more than it).

    private readonly record struct Rect(float X0, float Y0, float X1, float Y1);
    private readonly record struct Box(double3 C, double3 A, double3 B, double3 U);   // centre, half axes (nose frame)

    private static readonly List<Box> Occ = new();
    private const double Deck2 = 39.05;

    private static Box SeatPart(double deg, double r0, double r1, double half, double h0, double h1)
    {
        double a = deg * Math.PI / 180;
        double3 er = new(0, Math.Cos(a), Math.Sin(a)), et = new(0, -Math.Sin(a), Math.Cos(a));
        return new Box(new double3((h0 + h1) / 2, 0, 0) + er * ((r0 + r1) / 2), er * ((r1 - r0) / 2), et * half, new double3((h1 - h0) / 2, 0, 0));
    }

    private static void Occluders(Vehicle host)
    {
        Occ.Clear();
        foreach (var o in HlsObstacles.All)
        {
            if (o.What != "seat") continue;
            Occ.Add(SeatPart(o.A, 2.84, 3.12, 0.30, Deck2 + 0.42, Deck2 + 1.34));   // back and head
            Occ.Add(SeatPart(o.A, 2.95, 3.55, 0.29, Deck2 + 0.36, Deck2 + 0.52));   // pan
        }
        try
        {
            // the seated kittens (in their suits, head over the seat back: what hid the screens in the 10-31 test)
            foreach (IVASeat seat in host.Parts.Modules.Get<IVASeat>())
            {
                if (seat.AssignedKittenHash == KeyHash.Zero) continue;
                double3 sn = (seat.PositionAsmb - _npPos).Transform(_np2asmb.Inverse());
                double deg = Math.Atan2(sn.Z, sn.Y) * 180 / Math.PI;
                Occ.Add(SeatPart(deg, 2.92, 3.52, 0.27, Deck2 + 0.45, Deck2 + 1.66));
            }
        }
        catch { }
        try
        {
            double kh = Config.Current.Starship.HlsElevatorKittenHeight;
            foreach (Vehicle k in Program.VehiclesInFrame)
            {
                if (k is not KittenEva || HlsDecks.NoseLocal(host, k) is not var (h, y, z)) continue;
                if (Math.Sqrt(y * y + z * z) > HullR) continue;
                double feet = h - kh;
                Occ.Add(new Box(new double3(feet + 0.53, y, z), new double3(0, 0.24, 0), new double3(0, 0, 0.24), new double3(0.53, 0, 0)));
            }
        }
        catch { }
    }

    private static Rect Bounds(Span<double> d) => new(
        MathF.Floor((float)Math.Min(Math.Min(d[0], d[2]), Math.Min(d[4], d[6]))), MathF.Floor((float)Math.Min(Math.Min(d[1], d[3]), Math.Min(d[5], d[7]))),
        MathF.Ceiling((float)Math.Max(Math.Max(d[0], d[2]), Math.Max(d[4], d[6]))), MathF.Ceiling((float)Math.Max(Math.Max(d[1], d[3]), Math.Max(d[5], d[7]))));

    private static readonly List<Rect> VisA = new(), VisB = new(), Cut = new();
    private const int GX = 20, GY = 11;
    private static readonly bool[,] Blocked = new bool[GX, GY];
    private static string _hitBy = "";

    /// <summary>The parts of the glass (virtual px) the eye sees past the seats and kittens: a ray to each cell's centre
    /// of a 20 x 11 grid, against each box (slabs); the free cells merged into rectangles, row runs first. Its fraction
    /// seen out.</summary>
    private static List<Rect> Unblocked(double3 eye, out double seen)
    {
        VisA.Clear();
        int free = 0;
        var hit = new HashSet<int>();
        for (int gy = 0; gy < GY; gy++)
            for (int gx = 0; gx < GX; gx++)
            {
                double3 p = Nose((gx + 0.5) * VW / GX, (gy + 0.5) * _vh / GY);
                bool blocked = false;
                for (int o = 0; o < Occ.Count && !blocked; o++)
                {
                    Box b = Occ[o];
                    double3 rel = eye - b.C;
                    if (Inside(rel, b.A) && Inside(rel, b.B) && Inside(rel, b.U)) continue;
                    if (Gap(rel, b) < 0.45) continue;
                    if (Math.Sqrt(rel.Y * rel.Y + rel.Z * rel.Z) < 0.6 && rel.X > -0.6) continue;    // the eye's own seat
                    if (RayHits(eye, p, b)) { blocked = true; hit.Add(o); }
                }
                Blocked[gx, gy] = blocked;
                if (!blocked) free++;
            }
        seen = free / (double)(GX * GY);
        if (free == GX * GY) { VisA.Add(new Rect(0, 0, VW, _vh)); _hitBy = ""; return VisA; }
        var sb = new System.Text.StringBuilder();
        foreach (int o in hit) sb.Append(F($"[c {Occ[o].C.X:0.00},{Occ[o].C.Y:0.00},{Occ[o].C.Z:0.00} gap {Gap(eye - Occ[o].C, Occ[o]):0.00}] "));
        _hitBy = sb.ToString();
        if (free == 0) return VisA;
        float cw = VW / (float)GX, ch = _vh / (float)GY;
        // runs of free cells per row, then a run joined to the identical run in the row above
        for (int gy = 0; gy < GY; gy++)
            for (int gx = 0; gx < GX;)
            {
                if (Blocked[gx, gy]) { gx++; continue; }
                int g0 = gx;
                while (gx < GX && !Blocked[gx, gy]) gx++;
                // the outer cells reach the glass's edges exactly
                var r = new Rect(g0 * cw, gy * ch, gx == GX ? VW : gx * cw, gy == GY - 1 ? _vh : (gy + 1) * ch);
                int j = VisA.FindIndex(q => q.X0 == r.X0 && q.X1 == r.X1 && Math.Abs(q.Y1 - r.Y0) < 0.01f);
                if (j >= 0) VisA[j] = new Rect(r.X0, VisA[j].Y0, r.X1, r.Y1);
                else VisA.Add(r);
            }
        return VisA;
    }

    /// <summary>Does the segment from a to p (nose frame) pass through the box (its last 2 % aside: the glass itself)?</summary>
    private static bool RayHits(double3 a, double3 p, Box b)
    {
        double3 d = p - a;
        double t0 = 0, t1 = 0.98;
        foreach (double3 ax in new[] { b.A, b.B, b.U })
        {
            double l = ax.Length();
            if (l < 1e-9) continue;
            double3 u = ax * (1 / l);
            double o = double3.Dot(a - b.C, u), dd = double3.Dot(d, u);
            if (Math.Abs(dd) < 1e-12) { if (Math.Abs(o) > l) return false; continue; }
            double ta = (-l - o) / dd, tb = (l - o) / dd;
            if (ta > tb) (ta, tb) = (tb, ta);
            t0 = Math.Max(t0, ta); t1 = Math.Min(t1, tb);
            if (t0 > t1) return false;
        }
        return true;
    }
    private static readonly double[] _lastSeen = NewLastSeen();

    private static double[] NewLastSeen()
    {
        var a = new double[HlsScreensGeo.Screens.Length];
        Array.Fill(a, 1.0);
        return a;
    }
    private static double _occLogAt;

    private static string OccDiag(double3 camN, double dist)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var b in Occ)
        {
            double3 rel = camN - b.C;
            double depth = double3.Dot(b.C - camN, _occDir);
            if (depth < 0.15 || depth > dist - 0.05) continue;
            sb.Append(F($"[c {b.C.X:0.00},{b.C.Y:0.00},{b.C.Z:0.00} gap {Gap(rel, b):0.00} depth {depth:0.00}] "));
        }
        return sb.Length == 0 ? "none in front" : sb.ToString();
    }

    /// <summary>The distance from a point (relative to the box's centre) to the box (0 inside).</summary>
    private static double Gap(double3 rel, Box b)
    {
        double sq = 0;
        foreach (double3 a in new[] { b.A, b.B, b.U })
        {
            double l = a.Length();
            if (l < 1e-9) continue;
            double d = Math.Abs(double3.Dot(rel, a) / l) - l;
            if (d > 0) sq += d * d;
        }
        return Math.Sqrt(sq);
    }

    /// <summary>Within a box's half axis a, 0.3 m to spare.</summary>
    private static bool Inside(double3 rel, double3 a)
    {
        double l = a.Length();
        return l < 1e-9 || Math.Abs(double3.Dot(rel, a) / l) <= l + 0.3;
    }
    private static double3 _occDir;
    private static float2 _vpMin, _vpMax;

    private static float2 Keep(float2 q) => new(Math.Clamp(q.X, _vpMin.X - 50, _vpMax.X + 50), Math.Clamp(q.Y, _vpMin.Y - 50, _vpMax.Y + 50));
    private static readonly double3[] Corner = new double3[8];
    private static readonly float2[] CornerQ = new float2[8];
    private static readonly (float2 a, float2 b)[] Segs = new (float2, float2)[12];

    /// <summary>Joins pieces that line up into one (fewer clip passes: each piece redraws the screen).</summary>
    private static void Merge(List<Rect> l)
    {
        for (bool any = true; any;)
        {
            any = false;
            for (int i = 0; i < l.Count && !any; i++)
                for (int j = i + 1; j < l.Count; j++)
                {
                    Rect a = l[i], b = l[j];
                    bool vert = Math.Abs(a.X0 - b.X0) < 0.5f && Math.Abs(a.X1 - b.X1) < 0.5f && (Math.Abs(a.Y1 - b.Y0) < 0.5f || Math.Abs(b.Y1 - a.Y0) < 0.5f);
                    bool horz = Math.Abs(a.Y0 - b.Y0) < 0.5f && Math.Abs(a.Y1 - b.Y1) < 0.5f && (Math.Abs(a.X1 - b.X0) < 0.5f || Math.Abs(b.X1 - a.X0) < 0.5f);
                    if (!vert && !horz) continue;
                    l[i] = new Rect(Math.Min(a.X0, b.X0), Math.Min(a.Y0, b.Y0), Math.Max(a.X1, b.X1), Math.Max(a.Y1, b.Y1));
                    l.RemoveAt(j);
                    any = true;
                    break;
                }
        }
    }

    /// <summary>The parts of the screen's bounds (projected corners d) no occluder nearer than dist hides.</summary>
    private static List<Rect> Uncovered(Span<double> d, double3 camN, double dist)
    {
        VisA.Clear();
        VisA.Add(Bounds(d));
        foreach (var b in Occ)
        {
            double3 rel = camN - b.C;
            // the camera inside it (a seated kitten's own seat): it hides nothing
            // (with 0.3 m to spare: the seat camera sits at its own kitten's box edge and, as the head moves, slipped out of
            // it for a frame - that box then blanked half a screen, the 10-31 flicker)
            if (Inside(rel, b.A) && Inside(rel, b.B) && Inside(rel, b.U)) continue;
            // nor anything within 0.45 m of the eye: that is the kitten whose eyes these are (its box slipped past the
            // camera for one frame and blanked a whole screen, video 10-31), and so near it would hide everything
            if (Gap(rel, b) < 0.45) continue;
            // nor the eye's own seat (its pan, back and kitten): straight under or round the eye across the deck (the
            // 10-31 log: the seat's own pan, 0.48 m under the eye, cut screen 5 to 21 % every few seconds as the head moved)
            double hy = rel.Y, hz = rel.Z;
            if (Math.Sqrt(hy * hy + hz * hz) < 0.6 && rel.X > -0.6) continue;
            // only what lies between the eye and the screen: along the eye->screen line, nearer than it (a seat beside or
            // behind the eye counted before, and blanked whole screens as the camera moved, 10-31)
            double depth = double3.Dot(b.C - camN, _occDir);
            if (depth < 0.15 || depth > dist - 0.05) continue;
            // its silhouette: the 12 edges projected (an edge running behind the camera cut where it leaves the view),
            // then as a stack of bands, each as wide as the silhouette there - a staircase, not one big box (10-31: the
            // single bounds cut whole corners of the screens off round a reclined seat back)
            int ns = 0;
            for (int c = 0; c < 8; c++)
            {
                Corner[c] = b.C + b.A * ((c & 1) == 0 ? -1 : 1) + b.B * ((c & 2) == 0 ? -1 : 1) + b.U * ((c & 4) == 0 ? -1 : 1);
                CornerQ[c] = _origin + _cam.EgoToScreen(Ego(Corner[c]));
            }
            for (int c = 0; c < 8; c++)
                for (int bit = 1; bit < 8; bit <<= 1)
                {
                    int e2 = c | bit;
                    if (e2 == c) continue;
                    bool okA = !float.IsNaN(CornerQ[c].X), okB = !float.IsNaN(CornerQ[e2].X);
                    if (!okA && !okB) continue;
                    float2 qa = CornerQ[c], qb = CornerQ[e2];
                    if (!okA || !okB)
                    {
                        // bisect toward the hidden end for the last point the camera still sees
                        double3 good = okA ? Corner[c] : Corner[e2], bad = okA ? Corner[e2] : Corner[c];
                        float2 last = okA ? qa : qb;
                        for (int it = 0; it < 14; it++)
                        {
                            double3 mid = (good + bad) * 0.5;
                            float2 qm = _origin + _cam.EgoToScreen(Ego(mid));
                            if (float.IsNaN(qm.X)) bad = mid; else { good = mid; last = qm; }
                        }
                        if (okA) qb = last; else qa = last;
                    }
                    // kept on the view (a point next to the camera projects thousands of pixels out)
                    Segs[ns++] = (Keep(qa), Keep(qb));
                }
            if (ns == 0) continue;
            float y0 = float.MaxValue, y1 = float.MinValue;
            for (int i = 0; i < ns; i++) { y0 = Math.Min(y0, Math.Min(Segs[i].a.Y, Segs[i].b.Y)); y1 = Math.Max(y1, Math.Max(Segs[i].a.Y, Segs[i].b.Y)); }
            y0 = MathF.Floor(y0); y1 = MathF.Ceiling(y1);
            int bands = Math.Clamp((int)((y1 - y0) / 45), 1, 5);
            VisB.Clear();
            foreach (var r0 in VisA) VisB.Add(r0);
            for (int j = 0; j < bands; j++)
            {
                float ya = MathF.Round(y0 + (y1 - y0) * j / bands), yb = MathF.Round(y0 + (y1 - y0) * (j + 1) / bands);
                float x0 = float.MaxValue, x1 = float.MinValue;
                for (int i = 0; i < ns; i++)
                {
                    var (pa, pb) = Segs[i];
                    float dy = pb.Y - pa.Y;
                    float t0 = 0, t1 = 1;
                    if (Math.Abs(dy) < 1e-4f) { if (pa.Y < ya || pa.Y > yb) continue; }
                    else
                    {
                        float ta = (ya - pa.Y) / dy, tb = (yb - pa.Y) / dy;
                        t0 = Math.Max(0, Math.Min(ta, tb)); t1 = Math.Min(1, Math.Max(ta, tb));
                        if (t0 > t1) continue;
                    }
                    float xa = pa.X + (pb.X - pa.X) * t0, xb = pa.X + (pb.X - pa.X) * t1;
                    x0 = Math.Min(x0, Math.Min(xa, xb)); x1 = Math.Max(x1, Math.Max(xa, xb));
                }
                if (x0 >= x1) continue;
                x0 = MathF.Floor(x0); x1 = MathF.Ceiling(x1);
                Cut.Clear();
                foreach (var r in VisB)
                {
                    if (x1 <= r.X0 || x0 >= r.X1 || yb <= r.Y0 || ya >= r.Y1) { Cut.Add(r); continue; }
                    // the rectangle minus the band: up to four pieces (above, below, left, right)
                    if (ya > r.Y0) Cut.Add(new Rect(r.X0, r.Y0, r.X1, ya));
                    if (yb < r.Y1) Cut.Add(new Rect(r.X0, yb, r.X1, r.Y1));
                    float my0 = Math.Max(r.Y0, ya), my1 = Math.Min(r.Y1, yb);
                    if (x0 > r.X0) Cut.Add(new Rect(r.X0, my0, x0, my1));
                    if (x1 < r.X1) Cut.Add(new Rect(x1, my0, r.X1, my1));
                }
                VisB.Clear();
                foreach (var r in Cut) if (r.X1 - r.X0 > 1 && r.Y1 - r.Y0 > 1) VisB.Add(r);
            }
            Merge(VisB);
            VisA.Clear();
            foreach (var r in VisB) if (r.X1 - r.X0 > 1 && r.Y1 - r.Y0 > 1) VisA.Add(r);
            if (VisA.Count == 0 || VisA.Count > 40) break;
        }
        return VisA;
    }

    private static double Dist(double3 c, double h, double y, double z)
    {
        double dh = c.X - h, dy = c.Y - y, dz = c.Z - z;
        return Math.Sqrt(dh * dh + dy * dy + dz * dz);
    }

    /// <summary>The mouse on the glass (virtual px) through the inverse homography; NaN off it.</summary>
    private static float2 Unproject(float2 m)
    {
        double w = _hi[6] * m.X + _hi[7] * m.Y + 1;
        float vx = (float)((_hi[0] * m.X + _hi[1] * m.Y + _hi[2]) / w), vy = (float)((_hi[3] * m.X + _hi[4] * m.Y + _hi[5]) / w);
        return vx >= 0 && vx <= VW && vy >= 0 && vy <= VH ? new float2(vx, vy) : new float2(float.NaN, float.NaN);
    }

    // ------------------------------------------------------------------ live data

    private const int TraceN = 120;
    private static readonly float[] AltT = new float[TraceN], VsT = new float[TraceN], HsT = new float[TraceN], PropT = new float[TraceN];
    private static readonly double[] LatT = new double[TraceN], LonT = new double[TraceN];
    private static readonly double3[] CcfT = new double3[TraceN];   // the track, body-fixed (the Moon turns under CCI)
    private static int _traceN;
    private static double _traceAt;
    private static Vehicle? _traceOf;

    private static void Push(float[] a, float v) { Array.Copy(a, 1, a, 0, a.Length - 1); a[^1] = v; }

    private static void Sample(Vehicle v)
    {
        double now = KsaBridge.Now;
        if (_traceOf != v) { _traceOf = v; _traceN = 0; }
        if (now - _traceAt < 1.0 && now >= _traceAt) return;
        _traceAt = now;
        var (r, _, _, vv, hs) = Kin(v);
        var (lat, lon) = KsaBridge.LatLonOf(v.Orbit.Parent, r);
        Push(AltT, (float)Agl(v));
        Push(VsT, (float)vv);
        Push(HsT, (float)hs);
        Push(PropT, (float)(OwnPropellant(v) / 1000));
        Array.Copy(LatT, 1, LatT, 0, TraceN - 1); LatT[^1] = lat;
        Array.Copy(LonT, 1, LonT, 0, TraceN - 1); LonT[^1] = lon;
        Array.Copy(CcfT, 1, CcfT, 0, TraceN - 1); CcfT[^1] = v.Orbit.StateVectors.PositionCci.Transform(v.Orbit.Parent.GetCci2Ccf());
        _traceN = Math.Min(_traceN + 1, TraceN);
    }

    private static (Vec3 r, Vec3 up, Vec3 vs, double vv, double hs) Kin(Vehicle v)
    {
        Vec3 r = KsaBridge.V(v.Orbit.StateVectors.PositionCci);
        Vec3 vel = KsaBridge.V(v.Orbit.StateVectors.VelocityCci);
        Vec3 up = r.Normalized();
        Vec3 vs = vel - KsaBridge.Planet(v.Orbit.Parent).SurfaceVelocity(r);
        double vv = Vec3.Dot(vs, up);
        double hs = (vs - up * vv).Length;
        return (r, up, vs, vv, hs);
    }

    /// <summary>The local north and east (horizontal unit vectors, CCI) at up.</summary>
    private static (Vec3 n, Vec3 e) NorthEast(IParentBody body, Vec3 up)
    {
        Vec3 pole = KsaBridge.V(ConstellationPlanner.North(body));
        Vec3 n = pole - up * Vec3.Dot(pole, up);
        n = n.Length > 1e-9 ? n.Normalized() : new Vec3(1, 0, 0);
        return (n, Vec3.Cross(n, up));
    }

    /// <summary>A direction (CCI) in the local sky: (elevation, azimuth from north through east) in degrees.</summary>
    private static (double el, double az) Sky(Vec3 d, Vec3 up, Vec3 n, Vec3 e)
    {
        d = d.Normalized();
        double el = Math.Asin(Math.Clamp(Vec3.Dot(d, up), -1, 1)) * 180 / Math.PI;
        double az = (Math.Atan2(Vec3.Dot(d, e), Vec3.Dot(d, n)) * 180 / Math.PI + 360) % 360;
        return (el, az);
    }

    /// <summary>The Sun (the root of the body tree) or the body this one orbits (Earth for the Moon): its direction from
    /// the ship (CCI) and its range.</summary>
    private static (Vec3 dir, double range)? Toward(Vehicle v, bool sun)
    {
        IParentBody body = v.Orbit.Parent;
        IPosition? target = null;
        if (sun)
        {
            IParentBody b = body;
            for (int i = 0; i < 6 && b is IOrbiter o && o.Orbit?.Parent is IParentBody p; i++) b = p;
            if (b != body) target = b;
        }
        else if (body is IOrbiter o && o.Orbit?.Parent is IParentBody p) target = p;
        if (target == null) return null;
        double3 shipEcl = body.GetPositionEcl() + v.Orbit.StateVectors.PositionCci.Transform(body.GetCci2Cce());
        double3 d = target.GetPositionEcl() - shipEcl;
        return (KsaBridge.V(d.Transform(body.GetCci2Cce().Inverse())), d.Length());
    }

    private static string F(FormattableString s) => FormattableString.Invariant(s);

    private static string Big(double x)
    {
        double a = Math.Abs(x);
        if (!double.IsFinite(x)) return "-";
        return a >= 1e10 ? F($"{x / 1e9:0.0}G") : a >= 1e7 ? F($"{x / 1e6:0.0}M") : a >= 1e4 ? F($"{x / 1000:0.0}k") : a >= 100 ? F($"{x:0}") : F($"{x:0.0}");
    }

    /// <summary>A length as (number, unit) for any scale: m near the ground, km in orbit, millions of km beyond, AU.</summary>
    private static (string val, string unit) Len(double m)
    {
        double a = Math.Abs(m);
        if (!double.IsFinite(m)) return ("-", "");
        if (a < 1e4) return (a < 100 ? F($"{m:0.0}") : F($"{m:0}"), "m");
        if (a < 1e6) return (F($"{m / 1000:0.00}"), "km");
        if (a < 1e9) return (F($"{m / 1000:#,0}").Replace(",", " "), "km");
        if (a < 1.5e11 * 0.1) return (F($"{m / 1e9:0.000}"), "M km");
        return (F($"{m / 1.495978707e11:0.000}"), "AU");
    }

    /// <summary>A speed as (number, unit): m/s, km/s from 10 km/s.</summary>
    private static (string val, string unit) Spd(double v)
    {
        if (!double.IsFinite(v)) return ("-", "");
        return Math.Abs(v) < 1e4 ? (F($"{v:0.0}"), "m/s") : (F($"{v / 1000:0.00}"), "km/s");
    }

    /// <summary>A duration: s, m:ss, h:mm:ss, days.</summary>
    private static string Dur(double t)
    {
        if (!double.IsFinite(t) || t < 0) return "-";
        if (t < 60) return F($"{t:0.0} s");
        if (t < 3600) return F($"{(int)(t / 60)}:{(int)t % 60:00}");
        if (t < 86400 * 3) return F($"{(int)(t / 3600)}:{(int)(t / 60) % 60:00}:{(int)t % 60:00}");
        return F($"{t / 86400:0.0} d");
    }

    /// <summary>A round step (1, 2, 2.5, 5 x 10^n) about x.</summary>
    private static double NiceStep(double x) => NiceUp(Math.Max(x, 1e-9));

    // ------------------------------------------------------------------ caution and warning (real checks)

    private record struct Alert(int Level, string Text);         // 2 warning, 1 caution, 0 advisory

    private static List<Alert>? _cw;

    private static List<Alert> Alerts(Vehicle v)
    {
        if (_cw != null) return _cw;
        _cw = new List<Alert>();
        try
        {
            var (_, dryN) = KsaBridge.EngineStatus(v);
            if (dryN > 0) _cw.Add(new Alert(2, $"ENGINE FEED - {dryN} LIT WITHOUT PROPELLANT"));
            var (_, up, _, vv, _) = Kin(v);
            double tilt = Math.Acos(Math.Clamp(Vec3.Dot(KsaBridge.ThrustAxis(v), up), -1, 1)) * 180 / Math.PI;
            bool landed = KsaBridge.OnGround(v);
            if (tilt > TiltLimit && landed) _cw.Add(new Alert(1, F($"VEHICLE TILT {tilt:0.0} DEG")));
            if (!landed && Agl(v) < 200 && vv < -10) _cw.Add(new Alert(2, F($"DESCENT RATE {-vv:0} M/S LOW")));
            double own = OwnPropellant(v), den = PropTransfer.Sides(v, out Tank[] ownT, out _, out _) ? PropTransfer.Capacity(v, ownT) : v.TotalMass;
            double pf = den > 0 ? own / den : 0;
            if (pf < 0.05) _cw.Add(new Alert(1, F($"PROPELLANT LOW - {own / 1000:0} T")));
            if (!landed && v.FlightComputer.RCSMode != FlightComputerRCSMode.Enabled) _cw.Add(new Alert(1, "RCS DISABLED IN FLIGHT"));
            double p = HlsAirlock.Pressure(v), ho = HlsAirlock.HatchOpeningCached(v);
            if (!HlsElevator.Stowed(v) && p < 1) _cw.Add(new Alert(0, "AIRLOCK AT VACUUM"));
            if (ho > 0.01 && ho < 0.99) _cw.Add(new Alert(0, "INNER HATCH IN MOTION"));
            if (HlsElevator.Moving(v)) _cw.Add(new Alert(0, "ELEVATOR IN MOTION"));
            if (HlsRing.IsAllowed(v)) _cw.Add(new Alert(0, "LANDING RING ARMED"));
            if (landed && HlsSolar.Has(v) && HlsSolar.Stowed(v)) _cw.Add(new Alert(0, "SOLAR ARRAYS STOWED"));
            int outside = 0;
            foreach (Vehicle o in Program.VehiclesInFrame)
                if (o is KittenEva ke && HlsDecks.NoseLocal(v, ke) is var (h, y, z) && !HlsDecks.Inside(h, y, z) && !HlsDecks.InChamberOf(v, ke)
                    && (ke.Orbit.StateVectors.PositionCci - v.Orbit.StateVectors.PositionCci).Length() < 2000) outside++;
            if (outside > 0) _cw.Add(new Alert(0, $"{outside} CREW OUTSIDE"));
        }
        catch { }
        _cw.Sort((a, b) => b.Level.CompareTo(a.Level));
        return _cw;
    }

    // ------------------------------------------------------------------ the screen

    /// <summary>Game time of the last liftoff from the mount (PadLaunch); kept through the staging.</summary>
    internal static double LiftoffAt = double.NaN;

    /// <summary>On the mount T- (or held); after a liftoff T+ from it; a ship that never left a mount here: since it was placed. It
    /// showed the game's clock, which runs from when the ship was put on the pad (user 11-04).</summary>
    private static (string Label, string Clock) MissionClock(Vehicle v)
    {
        static string Long(double s) { s = Math.Max(s, 0); return F($"{(int)(s / 86400)}:{(int)(s / 3600) % 24:00}:{(int)(s / 60) % 60:00}:{(int)s % 60:00}"); }
        if (PadLaunch.Detect(v))
        {
            double tm = PadLaunch.TMinus(v);
            if (!double.IsFinite(tm)) return ("T-", "HOLD");
            if (tm > 0) return ("T-", F($"{(int)(tm / 60):00}:{(int)tm % 60:00}"));
        }
        if (double.IsFinite(LiftoffAt) && KsaBridge.Now >= LiftoffAt) return ("T+", Long(KsaBridge.Now - LiftoffAt));
        return ("MET", Long(KsaBridge.Now - v.LaunchGameTime.Seconds()));
    }

    private static void DrawScreen()
    {
        Placed.Clear();
        ClipAll();
        Fill(0, 0, VW, VH, BgC);
        // header: vehicle and page left, caution and warning centre, mission time right
        float hm = HeadH / 2;
        TextMid(20, hm, 21, "HLS", WhiteC);
        TextMid(66, hm, 16, "STARSHIP", GreyC);
        TextMid(168, hm, 19, Tabs[PageOf[_screen]], WhiteC);
        HeaderStatus();
        var cw = Alerts(_host);
        int warn = 0, caut = 0, adv = 0;
        foreach (var a in cw) { if (a.Level == 2) warn++; else if (a.Level == 1) caut++; else adv++; }
        float cx = 530;
        if (warn + caut > 0)
        {
            Fill(cx - 100, 9, 200, 28, warn > 0 ? RedC : AmberC);
            TextMid(cx, hm, 17, warn > 0 ? $"{warn} WARNING" : $"{caut} CAUTION", BgC, 0);
            if (Touched(cx - 100, 9, 200, 28)) PageOf[_screen] = 5;
        }
        else TextMid(cx, hm, 16, adv > 0 ? $"NO ALARMS   {adv} ADV" : "NO ALARMS", GreyC, 0);
        var (clockLabel, clock) = MissionClock(_host);
        TextMid(VW - 20, hm, 24, clock, WhiteC, 1);
        TextMid(VW - 28 - Measure(clock, 24), hm + 1, 14, clockLabel, GreyC, 1);
        Line(0, HeadH, VW, HeadH, RuleC, 1);
        if (HlsPoll.Open) PollPage();
        else switch (PageOf[_screen])
        {
            case 0: Flight(); break;
            case 1: Nav(); break;
            case 2: Engines(); break;
            case 3: Prop(); break;
            case 4: Elevator(); break;
            case 5: Systems(); break;
            case 6: Crew(); break;
            case 8: Power(); break;
            case 9: Mission(); break;
            case 10: Meet(); break;
            case 11: Dock(); break;
            case 12: Refuel(); break;
            case 13: MapPage(); break;
            case 14: Life(); break;
            case 15: Science(); break;
            default: Trends(); break;
        }
        // navigation along the foot
        ClipAll();
        float ny = VH - NavH, tw = VW / Tabs.Length;
        Fill(0, ny, VW, NavH, BgC);
        Line(0, ny, VW, ny, RuleC, 1);
        for (int k = 0; k < Tabs.Length; k++)
        {
            float x = k * tw;
            bool on = PageOf[_screen] == k, hov = Hover(x, ny, tw, NavH);
            if (on) { Fill(x + 1, ny + 1, tw - 2, NavH - 1, CardC); Fill(x + 1, ny, tw - 2, 3, BlueC); }
            else if (hov) Fill(x + 1, ny + 1, tw - 2, NavH - 1, CardC);
            TextMid(x + tw / 2, ny + NavH / 2, 14, Fit(Tabs[k], 14, tw - 6), on ? WhiteC : GreyC, 0);
            if (Touched(x, ny, tw, NavH)) PageOf[_screen] = k;
        }
        if (_toast != "" && KsaBridge.Now - _toastAt < 4)
        {
            string t = Fit(_toast, 18, VW - 160);
            float w = Measure(t, 18) + 40;
            Fill(VW / 2 - w / 2, ny - 48, w, 36, Card2C);
            Fill(VW / 2 - w / 2, ny - 48, 4, 36, BlueC);
            TextMid(VW / 2, ny - 30, 18, t, WhiteC, 0);
        }
    }

    // ------------------------------------------------------------------ MISSION

    /// <summary>The trip from the screens, as in the flight computer's Starship tab (user 11-03). Two touches: confirm.</summary>
    private static void Mission()
    {
        Vehicle v = _host;
        bool ground = KsaBridge.OnGround(v);
        bool onMoon = v.Orbit.Parent is Celestial c && c.Id == "Luna";
        bool flying = HlsTrip.Active && HlsTrip.Current != HlsTrip.Phase.Surface;
        Card(16, 58, 968, 160, "MISSION STATUS");
        string where = ground ? (onMoon ? "ON THE MOON" : "ON THE GROUND") : onMoon ? "LUNAR ORBIT" : "EARTH ORBIT";
        Text(34, 100, 34, where, WhiteC);
        Text(34, 152, 15, "PHASE", GreyC);
        Text(110, 150, 18, flying ? HlsTrip.Current.ToString().ToUpperInvariant() : "IDLE", flying ? GreenC : GreyC);
        Text(34, 180, 15, Fit(HlsTrip.Status.Length > 0 ? HlsTrip.Status : "No trip running", 15, 920), GreyC);

        Card(16, 228, 968, 250, "COMMANDS");
        float x = 34, y = 274, w = 440, h = 64, x2 = 526;
        if (flying)
        {
            TextMid(x + w / 2, y + h + 22, 14, "THE TRIP ASKS GO / NO-GO HERE BEFORE EACH MAIN BURN", GreyC, 0);
            if (Critical(x, y, w, h, "STOP THE TRIP", "tripstop")) { HlsTrip.Stop("from the screens"); Toast("Trip stopped"); }
        }
        else if (ground && onMoon)
        {
            if (Critical(x, y, w, h, "LIFT OFF AND GO HOME", "tripup"))
            {
                string why = HlsTrip.StartLiftoff(v);
                Toast(why.Length > 0 ? "Not started: " + why : "Solar arrays in, then GO / NO-GO");
            }
            TextMid(x + w / 2, y + h + 22, 14, F($"RING 50 M, 3 SL, 3 VAC, LOW ORBIT, EARTH ORBIT {Util.Config.Current.Starship.HlsHomeKm:0} KM"), GreyC, 0);
        }
        else if (!ground && !onMoon)
        {
            if (System.Linq.Enumerable.Any(Game.Base.BasePads.Pads)) PadPicker(v, x2, y + h + 46, w, false);
            if (Critical(x, y, w, h, "FLY TO THE MOON AND LAND", "tripgo"))
            {
                string why = HlsTrip.Start(v);
                Toast(why.Length > 0 ? "Not started: " + why : "Planning the burn to the Moon");
            }
            TextMid(x + w / 2, y + h + 22, 14, F($"LOW ORBIT {Util.Config.Current.Starship.HlsTripLloKm:0} KM, THEN {SiteLabel()}"), GreyC, 0);
        }
        else if (!ground && onMoon && System.Linq.Enumerable.Any(Game.Base.BasePads.Pads))
        {
            // the base's landing pads (user 11-10): pick one (< >), LAND ON it, never one in use
            PadPicker(v, x, y, w);
        }
        else if (!ground && onMoon)
        {
            // in lunar orbit with no trip (an aborted deorbit stopped it, 12-13): the landing at the site again
            if (Critical(x, y, w, h, "LAND AT THE SITE", "tripland"))
            {
                string why = HlsTrip.StartLanding(v);
                Toast(why.Length > 0 ? "Not started: " + why : "Going for the site: GO / NO-GO before the deorbit");
            }
            TextMid(x + w / 2, y + h + 22, 14, F($"{SiteLabel()}: DEORBIT POLL, 3 VAC + 2 SL, THEN THE RING"), GreyC, 0);
        }
        else TextMid(x + w / 2, y + h / 2, 17, "NOTHING TO START FROM HERE", GreyC, 0);
        if (SatelliteControl.Lights(v) is bool lit && Button(x2, y, w, h, lit ? "OUTSIDE LIGHTS OFF" : "OUTSIDE LIGHTS ON", true, lit)) SatelliteControl.Lights(v, !lit);
        ClipAll();
    }

    /// <summary>The pad selector on the MISSION page: < PAD > (cycles through the pads and the coordinates), its state, and LAND ON it (in orbit round it).</summary>
    private static void PadPicker(Vehicle v, float x, float y, float w, bool land = true)
    {
        var (pads, _, idx) = Game.Base.BasePads.Choices(v);
        if (pads.Count == 0) return;
        Game.Base.BaseWorld.Site? pick = idx >= 0 ? pads[idx] : null;
        float bw = 56;
        if (Button(x, y, bw, 56, "<"))
        {
            int n = idx <= 0 ? pads.Count - 1 : idx - 1;
            Toast(Game.Base.BasePads.Select(pads[n]));
        }
        string label = pick == null ? "SITE: COORDINATES" : $"{pick.PadName}  {Game.Base.BasePads.State(pick, v)}";
        Button(x + bw + 6, y, w - 2 * bw - 12, 56, label, false, pick != null && Game.Base.BasePads.State(pick, v) is "FREE" or "RESERVED FOR YOU");
        if (Button(x + w - bw, y, bw, 56, ">"))
        {
            int n = idx < 0 || idx >= pads.Count - 1 ? 0 : idx + 1;
            Toast(Game.Base.BasePads.Select(pads[n]));
        }
        if (!land || pick == null) return;
        if (Game.Base.BasePads.LandingOn(pick, v)) { Button(x, y + 64, w, 56, $"LANDING ON {pick.PadName}  {Game.Base.BasePads.LandingStatus(v).ToUpperInvariant()}", false, true); return; }
        string st = Game.Base.BasePads.State(pick, v);
        bool free = (st is "FREE" or "RESERVED FOR YOU") && KittenJeb.Modules.Autopilots.For(v).DriverKind != KittenJeb.Modules.DriverKind.Landing;
        if (Critical(x, y + 64, w, 56, free ? $"LAND ON {pick.PadName}" : $"{pick.PadName}: {st}", "padland") && free) Toast(Game.Base.BasePads.LandOn(v, pick));
    }

    /// <summary>The landing site: the pad it is (by name), or its coordinates.</summary>
    private static string SiteLabel()
    {
        var sc = Util.Config.Current.Starship;
        foreach (var pad in Game.Base.BasePads.Pads)
        {
            var (la, lo) = Game.Base.BasePads.LatLon(pad);
            if (Math.Abs(la - sc.HlsSiteLat) < 1e-4 && Math.Abs(lo - sc.HlsSiteLon) < 1e-4) return pad.PadName;
        }
        return F($"THE SITE {sc.HlsSiteLat:0.0} {sc.HlsSiteLon:0.0}");
    }

    // ------------------------------------------------------------------ POWER

    private static string Watts2(double w) => Math.Abs(w) >= 1e6 ? F($"{w / 1e6:0.00} MW") : Math.Abs(w) >= 1e3 ? F($"{w / 1e3:0.0} kW") : F($"{w:0} W");

    private static string Hours(double s)
    {
        if (!double.IsFinite(s) || s > 3600 * 24 * 99) return "-";
        return KittenJeb.Util.Dur.Of(s, caps: true);
    }

    /// <summary>Battery, what the panels give against what the ship takes, and each array (user 11-03).</summary>
    private static bool _lightsPopup;

    private static void Power()
    {
        Vehicle v = _host;
        HlsPower.Read(v);
        if (_lightsPopup) { LightsPopup(); return; }
        double frac = HlsPower.CapacityJ > 0 ? HlsPower.ChargeJ / HlsPower.CapacityJ : 0;
        ImColor8 bc = frac < 0.15 ? RedC : frac < 0.35 ? AmberC : GreenC;
        double net = HlsPower.NetW;

        // battery
        Card(16, 58, 310, 204, "MAIN BUS BATTERY");
        Text(30, 96, 54, F($"{frac * 100:0}"), bc);
        Text(30 + Measure(F($"{frac * 100:0}"), 54) + 6, 126, 20, "%", GreyC);
        Text(312, 104, 15, F($"{HlsPower.ChargeJ / 3.6e6:0.0} KWH"), WhiteC, 1);
        Text(312, 126, 13, F($"OF {HlsPower.CapacityJ / 3.6e6:0} KWH"), GreyC, 1);
        Bar(30, 170, 282, 16, frac, bc);
        string eta = net > 1 ? "FULL IN " + Hours((HlsPower.CapacityJ - HlsPower.ChargeJ) / net)
                   : net < -1 ? "EMPTY IN " + Hours(HlsPower.ChargeJ / -net) : "HOLDING";
        Text(30, 194, 16, eta, net < -1 ? AmberC : net > 1 ? GreenC : GreyC);
        var sel = HlsLights.Selected;
        var eff = HlsLights.Effective;
        string modeText = sel == HlsLights.Mode.Auto ? "AUTO: " + (eff == HlsLights.Mode.Normal ? "NORMAL" : eff == HlsLights.Mode.Saving ? "SAVING" : "EXTREME")
                        : sel == HlsLights.Mode.Normal ? "NORMAL" : sel == HlsLights.Mode.Saving ? "SAVING" : "EXTREME";
        if (Button(26, 220, 164, 34, Fit(modeText, 15, 150), true, eff != HlsLights.Mode.Normal))
        {
            Util.Config.Current.Starship.HlsPowerMode = ((int)sel + 1) % 4;
            UI.Gui.MarkDirty();
            Toast(Util.Config.Current.Starship.HlsPowerMode switch { 0 => "Power mode: automatic", 1 => "Power mode: normal", 2 => "Power mode: saving", _ => "Power mode: extreme saving" });
        }
        if (Button(198, 220, 118, 34, "LIGHTS")) _lightsPopup = true;

        // flow
        Card(336, 58, 310, 204, "POWER FLOW");
        Value(350, 98, "SOLAR", Watts2(HlsPower.ProducedW), "", HlsPower.ProducedW > 1 ? GreenC : GreyC, 26);
        Value(350, 152, "LOADS", Watts2(HlsPower.LoadW), "", WhiteC, 26);
        Value(350, 206, net >= 0 ? "CHARGING" : "DISCHARGING", Watts2(Math.Abs(net)), "", net >= 0 ? GreenC : AmberC, 26);
        double use = HlsPower.RatedW > 0 ? HlsPower.ProducedW / HlsPower.RatedW : 0;
        Text(632, 104, 13, "OF RATED", GreyC, 1);
        Text(632, 122, 18, F($"{use * 100:0}%"), WhiteC, 1);
        Text(632, 158, 13, "SUN", GreyC, 1);
        Text(632, 176, 15, F($"{HlsPower.SunAu:0.00} AU"), WhiteC, 1);
        Text(632, 212, 13, "LIGHTS", GreyC, 1);
        bool? lights = SatelliteControl.Lights(v);
        Text(632, 230, 15, lights == true ? "ON" : "OFF", lights == true ? BlueC : GreyC, 1);

        // the trend: net power, last 10 minutes of game time
        Card(656, 58, 328, 204, "NET POWER TREND");
        float tx = 670, tw = 300, ty0 = 100, th = 146, zero = ty0 + th / 2;
        Line(tx, zero, tx + tw, zero, RuleC, 1);
        var tr = HlsPower.NetTrend;
        double top = 1;
        foreach (double n in tr) top = Math.Max(top, Math.Abs(n));
        for (int i = 1; i < tr.Count; i++)
        {
            float x0 = tx + tw * (i - 1) / 119f, x1 = tx + tw * i / 119f;
            float y0 = zero - (float)(tr[i - 1] / top) * (th / 2 - 4), y1 = zero - (float)(tr[i] / top) * (th / 2 - 4);
            Line(x0, y0, x1, y1, tr[i] >= 0 ? GreenC : AmberC, 2);
        }
        Text(tx + tw, 96, 12, "+" + Watts2(top), GreyC, 1);
        Text(tx + tw, ty0 + th - 12, 12, "-" + Watts2(top), GreyC, 1);

        // the arrays
        Card(16, 272, 968, 206, "SOLAR ARRAYS");
        float[] col = { 34, 150, 410, 510, 620, 750 };
        string[] head = { "ARRAY", "OUTPUT", "SHARE", "SUN", "TEMP EST", "STATUS" };
        for (int k = 0; k < head.Length; k++) Text(col[k], 312, 13, head[k], GreyC);
        var (deployed, moving) = HlsSolar.Has(v) ? HlsSolar.State(v) : (0, false);
        int row = 0;
        foreach (HlsPower.Array a in HlsPower.Arrays)
        {
            float y = 334 + row * 27;
            if (y > 462) break;
            double share = a.RatedW > 0 ? a.ProducedW / a.RatedW : 0;
            double c = a.TempK - 273.15;
            string st = deployed < 0.02 ? "STOWED" : moving ? "MOVING" : a.Occluded ? "IN SHADE" : a.ProducedW > 1 ? "GENERATING" : "NO OUTPUT";
            ImColor8 sc = st == "GENERATING" ? GreenC : st == "IN SHADE" || st == "NO OUTPUT" ? AmberC : GreyC;
            Text(col[0], y, 16, F($"{row + 1}   AT {a.AngleDeg:0} DEG"), WhiteC);
            Text(col[1], y, 16, Watts2(a.ProducedW), a.ProducedW > 1 ? WhiteC : GreyC);
            Bar(col[2], y + 4, 86, 10, share, sc);
            Text(col[3], y, 16, F($"{Math.Clamp(a.Efficiency, 0, 1) * 100:0}%"), WhiteC);
            Text(col[4], y, 16, F($"{c:0} C"), c > 90 ? AmberC : c < -120 ? BlueC : WhiteC);
            Text(col[5], y, 16, st, sc);
            row++;
        }
        if (row == 0) TextMid(500, 380, 18, "NO SOLAR ARRAYS FOUND", GreyC, 0);
        double cageF = HlsLights.CageChargeJ / HlsLights.CageCapacityJ;
        Text(col[0], 462, 14, "ELEVATOR BATTERY", GreyC);
        Bar(col[2] - 90, 465, 176, 10, cageF, cageF < 0.15 ? RedC : cageF < 0.35 ? AmberC : GreenC);
        Text(col[3], 462, 14, F($"{cageF * 100:0}%"), WhiteC);
        Text(col[4], 462, 14, HlsLights.CageOut ? "OUT, ON ITS OWN" : cageF < 0.999 ? "CHARGING FROM THE SHIP" : "STOWED, FULL", HlsLights.CageOut ? AmberC : GreenC);
        ClipAll();
    }

    /// <summary>The cabin's and the outside lights' level, 0 to 200 %. The whole page while it is open, as the poll.</summary>
    private static void LightsPopup()
    {
        var cs = Util.Config.Current.Starship;
        Card(150, 80, 700, 380, "LIGHT LEVELS");
        void Row(float y, string name, double val, Action<double> set)
        {
            Text(180, y, 20, name, WhiteC);
            Text(820, y, 22, F($"{val * 100:0} %"), WhiteC, 1);
            Bar(180, y + 42, 640, 16, val / 2, BlueC);
            if (Button(180, y + 68, 150, 40, "- 10 %")) { set(Math.Max(val - 0.1, 0)); UI.Gui.MarkDirty(); }
            if (Button(670, y + 68, 150, 40, "+ 10 %")) { set(Math.Min(val + 0.1, 2)); UI.Gui.MarkDirty(); }
        }
        Row(122, "INTERIOR", cs.HlsLightInterior, x => cs.HlsLightInterior = x);
        Row(252, "EXTERIOR", cs.HlsLightExterior, x => cs.HlsLightExterior = x);
        var eff = HlsLights.Effective;
        if (eff != HlsLights.Mode.Normal) TextMid(500, 386, 15, eff == HlsLights.Mode.Saving ? "SAVING MODE IS DIMMING THEM NOW" : "EXTREME SAVING: CABIN 15 %, OUTSIDE OFF", AmberC, 0);
        if (Button(410, 402, 180, 44, "CLOSE")) _lightsPopup = false;
        ClipAll();
    }

    // ------------------------------------------------------------------ GO / NO-GO

    /// <summary>The poll takes the whole page on every screen while it is open (HlsPoll).</summary>
    private static void PollPage()
    {
        float x0 = 60, w = VW - 120;
        Card(x0, HeadH + 14, w, 400, "GO / NO-GO");
        TextMid(VW / 2, HeadH + 66, 28, Fit(HlsPoll.Title, 28, w - 40), AmberC, 0);
        TextMid(VW / 2, HeadH + 100, 15, Fit(HlsPoll.Detail, 15, w - 40), GreyC, 0);
        float y = HeadH + 134;
        foreach (var (label, value, go) in HlsPoll.Items)
        {
            Fill(x0 + 20, y - 11, 90, 22, go ? GreenC : RedC);
            TextMid(x0 + 65, y, 15, go ? "GO" : "NO-GO", BgC, 0);
            TextMid(x0 + 124, y, 17, label, WhiteC);
            Text(x0 + w - 20, y - 9, 16, Fit(value, 16, w - 340), go ? GreyC : RedC, 1);
            y += 30;
        }
        ClipAll();
        float by = HeadH + 356, bw = (w - 60) / 2;
        if (Button(x0 + 20, by, bw, 46, "ACCEPT", HlsPoll.AllGo)) HlsPoll.Reply(true);
        if (Button(x0 + 40 + bw, by, bw, 46, "ABORT")) HlsPoll.Reply(false);
        TextMid(VW / 2, HeadH + 428, 15, F($"{Math.Max(HlsPoll.Deadline - KsaBridge.Now, 0):0} S TO ANSWER"), GreyC, 0);
    }

    // ------------------------------------------------------------------ FLIGHT

    private static void Flight()
    {
        Vehicle v = _host;
        var (r, up, vs, vv, hs) = Kin(v);
        IParentBody body = v.Orbit.Parent;
        var (north, east) = NorthEast(body, up);
        double alt = Agl(v);
        double vN = Vec3.Dot(vs, north), vE = Vec3.Dot(vs, east);
        Vec3 axis = KsaBridge.ThrustAxis(v);
        double tilt = Math.Acos(Math.Clamp(Vec3.Dot(axis, up), -1, 1)) * 180 / Math.PI;
        Vec3 hAx = axis - up * Vec3.Dot(axis, up);
        double lN = Vec3.Dot(hAx, north), lE = Vec3.Dot(hAx, east), lL = Math.Sqrt(lN * lN + lE * lE);
        bool landed = KsaBridge.OnGround(v);
        // the landing display: horizontal velocity (cross) and the axis's lean (ring), north up
        Card(16, 58, 412, 420, "LANDING DISPLAY");
        float cx = 222, cy = 266, cr = 150;
        Circle(cx, cy, cr, LineC, 1.2f);
        Circle(cx, cy, cr / 2, RuleC, 1);
        Line(cx - cr, cy, cx + cr, cy, RuleC, 1); Line(cx, cy - cr, cx, cy + cr, RuleC, 1);
        for (int k = 0; k < 12; k++)
        {
            double a = k * 30 * Math.PI / 180;
            Line(cx + (float)((cr - 8) * Math.Sin(a)), cy - (float)((cr - 8) * Math.Cos(a)), cx + (float)(cr * Math.Sin(a)), cy - (float)(cr * Math.Cos(a)), LineC, 1.2f);
        }
        TextMid(cx, cy - cr - 14, 15, "N", WhiteC, 0);
        double vScale = Math.Max(5, NiceStep(hs * 1.25));         // full scale follows the speed: 5 m/s to orbital
        float px = cx + (float)(Math.Clamp(vE / vScale, -1, 1) * cr), py = cy - (float)(Math.Clamp(vN / vScale, -1, 1) * cr);
        Line(cx, cy, px, py, WhiteC, 1.5f);
        Line(px - 10, py, px + 10, py, WhiteC, 2.5f); Line(px, py - 10, px, py + 10, WhiteC, 2.5f);
        double tScale = 2 * TiltLimit;
        float lx = cx + (float)(lL > 1e-9 ? lE / lL * Math.Min(tilt / tScale, 1) * cr : 0);
        float ly = cy - (float)(lL > 1e-9 ? lN / lL * Math.Min(tilt / tScale, 1) * cr : 0);
        Circle(cx, cy, cr * (float)(TiltLimit / tScale), tilt > TiltLimit ? AmberC : DarkGreyC, 1);
        Circle(lx, ly, 9, tilt > TiltLimit ? AmberC : BlueC, 2.5f);
        TextMid(30, 458, 14, $"CROSS  VELOCITY  {Spd(vScale).val.Replace(".0", "")} {Spd(vScale).unit.ToUpperInvariant()} FS", GreyC);
        TextMid(414, 458, 14, F($"RING  TILT  {TiltLimit:0} DEG"), GreyC, 1);
        // altitude tape
        float ax = 446, aw = 104, ay0 = 82, ay1 = 478, mid = (ay0 + ay1) / 2;
        Fill(ax, ay0, aw, ay1 - ay0, CardC);
        // the tape's step follows the altitude (5 m near the ground ... thousands of km out): about 9 marks on it
        double step = Math.Max(5, NiceStep(Math.Max(alt, 10) / 6)), pxPer = 44 / step;
        double tape0 = Math.Floor((alt - (ay1 - ay0) / 2 / pxPer) / step) * step;
        for (double a = tape0; a < alt + (ay1 - ay0) / 2 / pxPer; a += step)
        {
            float yy = (float)(mid - (a - alt) * pxPer);
            if (yy < ay0 + 8 || yy > ay1 - 8 || a < 0) continue;
            Line(ax, yy, ax + 10, yy, LineC, 1.2f);
            TextMid(ax + 16, yy, 15, Big(a), GreyC);
        }
        if (alt < (ay1 - ay0) / 2 / pxPer)
        {
            float gy = (float)(mid + alt * pxPer);
            Fill(ax, gy, aw, ay1 - gy, GroundC);
        }
        Fill(ax - 4, mid - 20, aw + 8, 40, BgC);
        Frame(ax - 4, mid - 20, aw + 8, 40, WhiteC, 1.5f);
        var (altS, altU) = Len(alt);
        TextMid(ax + aw - 6, mid, altS.Length > 7 ? 16 : 22, altS, WhiteC, 1);
        TextMid(ax, 68, 14, "ALT  " + altU.ToUpperInvariant(), GreyC);
        // vertical speed scale: +-20 m/s near the ground, wider as it grows
        double vsFs = Math.Max(20, NiceStep(Math.Abs(vv) * 1.25));
        float vx = 566, vw = 26;
        Fill(vx, ay0, vw, ay1 - ay0, CardC);
        float vh = (float)(Math.Clamp(vv / vsFs, -1, 1) * (ay1 - ay0) / 2);
        TextMid(vx + vw / 2, ay0 + 10, 12, Big(vsFs), GreyC, 0);
        ImColor8 vc = Math.Abs(vv) > 5 && !landed ? AmberC : WhiteC;
        if (vh > 0) Fill(vx + 4, mid - vh, vw - 8, vh, vc); else Fill(vx + 4, mid, vw - 8, -vh, vc);
        Line(vx - 3, mid, vx + vw + 3, mid, LineC, 1.5f);
        TextMid(vx, 68, 14, "V/S", GreyC);
        // readouts
        float rx = 616;
        var (vvS, vvU) = Spd(vv);
        var (hsS, hsU) = Spd(hs);
        Value(rx, 62, "VERTICAL SPEED", (vv >= 0 ? "+" : "") + vvS, vvU, vc);
        Value(rx + 190, 62, "GROUND SPEED", hsS, hsU, WhiteC);
        Value(rx, 130, "TILT", F($"{tilt:0.0}"), "deg", tilt > TiltLimit ? AmberC : WhiteC);
        Value(rx + 190, 130, "MASS", F($"{v.TotalMass / 1000:0.0}"), "t", WhiteC);
        double g = KsaBridge.Planet(body).Gravity(r).Length;
        double thr = KsaBridge.EnginePerformance(v, 1.0, v.PhysicsEnvironment.AtmosphericPressure).thrust;
        Value(rx, 198, "T/W AVAILABLE", g > 0 ? F($"{thr / (v.TotalMass * g):0.00}") : "-", "", WhiteC);
        Value(rx + 190, 198, "GRAVITY", g >= 0.01 ? F($"{g:0.000}") : F($"{g:0.00e0}"), "m/s2", WhiteC);
        // high up: the orbit instead of the touchdown limits
        if (!landed && alt > OrbitAbove)
        {
            Card(rx, 280, 368, 198, "ORBIT  -  " + BodyName(body));
            var o = Conic(v);
            var (apS, apU) = Len(o.ap); var (peS, peU) = Len(o.pe);
            Row(rx + 14, 318, 340, "APOAPSIS", o.e < 1 ? apS : "ESCAPE", o.e < 1 ? WhiteC : AmberC, o.e < 1 ? apU : "");
            Row(rx + 14, 350, 340, "PERIAPSIS", peS, o.pe < 0 ? AmberC : WhiteC, peU);
            Row(rx + 14, 382, 340, "PERIOD", o.e < 1 ? Dur(o.period) : "-", WhiteC);
            Row(rx + 14, 414, 340, "INCLINATION", F($"{o.inc:0.00}"), WhiteC, "deg");
            Row(rx + 14, 446, 340, "ECCENTRICITY", F($"{o.e:0.0000}"), WhiteC);
            return;
        }
        // touchdown limits: each green when inside it
        Card(rx, 280, 368, 198, landed ? "ON SURFACE" : "TOUCHDOWN LIMITS");
        Limit(rx + 14, 334, "VERTICAL SPEED", Math.Abs(vv) <= 2, F($"{Math.Abs(vv):0.0} / 2.0 m/s"));
        Limit(rx + 14, 370, "GROUND SPEED", hs <= 1, F($"{hs:0.0} / 1.0 m/s"));
        Limit(rx + 14, 406, "TILT", tilt <= TiltLimit, F($"{tilt:0.0} / {TiltLimit:0.0} deg"));
        Limit(rx + 14, 442, "LANDING RING", !HlsRing.IsAllowed(v) || landed, HlsRing.IsAllowed(v) ? "ARMED" : "SAFE");
    }

    private static void Limit(float x, float y, string name, bool ok, string val)
    {
        Disc(x + 6, y, 6, ok ? GreenC : AmberC, 12);
        TextMid(x + 22, y, 17, name, WhiteC);
        TextMid(x + 340, y, 17, val, ok ? GreyC : AmberC, 1);
    }

    // ------------------------------------------------------------------ NAV

    // the touchdown cameras (user 10-30: "unas cámaras abajo para ver cómo toca el suelo"): on the skirt beside two
    // legs (legs at 40/140/220/320 deg, tools/hls/legs.py), one over the door's ground, and one high above the site
    private static readonly string[] CamNames = { "LEG 1", "LEG 2", "LEG 3", "LEG 4", "DOOR", "HULL", "ENGINES", "ABOVE" };
    private static readonly double[] CamLeg = { 40, 140, 220, 320 };
    private static readonly int[] NavCam = new int[11];
    private const double CamHz = 15;

    /// <summary>A nose-frame point (h, y, z) in ECL now (fresh from the vehicle: the pose runs after our frame).</summary>
    private static double3? NoseEcl(Vehicle host, double3 p)
    {
        if (HlsElevator.NosePart(host) is not Part np) return null;
        IParentBody body = host.Orbit.Parent;
        double3 asmb = np.PositionVehicleAsmb + new double3(p.X + NoseX0, p.Y, p.Z).Transform(np.Asmb2VehicleAsmb);
        double3 cci = host.Orbit.StateVectors.PositionCci + (asmb - host.CenterOfMassAsmb).Transform(host.GetAsmb2Cci());
        return body.GetPositionEcl() + cci.Transform(body.GetCci2Cce());
    }

    private static double3 Cyl(double h, double deg, double r) => new(h, r * Math.Cos(deg * Math.PI / 180), r * Math.Sin(deg * Math.PI / 180));

    // Each camera: where it sits and what it looks at (nose frame: h over the tank base, angle deg, radius), its
    // vertical field of view. From the real geometry (tools/hls/legs.py): hinge 7.35 m up at r 4.31, the deployed
    // foot 3.2 m BELOW the tank base at r 9.5 (the 10-31 cameras aimed at r 7: the foot sat at the picture's edge).
    private readonly record struct CamDef(double H, double A, double R, double LH, double LA, double LR, double Fov);

    private static CamDef DefOf(int k) => k switch
    {
        // on the hull 1.6 m over the hinge, 12 deg round: the strut from top to bottom, the pad and the ground round it
        <= 3 => new(9.0, CamLeg[k] - 12, HullR + 0.12, -2.6, CamLeg[k], 8.4, 62),
        // 5 m under the airlock, round from the rail: the hull, the cage on its cables and the ground it lands on
        4 => new(30.0, 90 - 13, HullR + 0.15, -3.3, 90, 6.2, 48),
        // high on the far side (between legs 3 and 4) looking down the hull: both feet and the ground between
        5 => new(18.0, 270, HullR + 0.15, -3.3, 270, 7.2, 55),
        // at the skirt between legs 1 and 4 looking in under the ship: the engine bells and the ground they blow on
        6 => new(0.25, 0, HullR - 0.48, -3.0, 180, 1.5, 72),
        _ => new(0, 0, 0, 0, 0, 0, 40),
    };

    // the pilot's trim per camera (ZOOM, and the look's PAN/TILT from the touch buttons): kept in a file beside the logs
    private static readonly double[] CamZoom = { 1, 1, 1, 1, 1, 1, 1, 1 }, CamPan = new double[8], CamTilt = new double[8];
    private static bool _trimLoaded;

    private static string TrimFile => Path.Combine(Path.GetDirectoryName(Log.Folder) ?? ".", "hls_cameras.txt");

    private static void LoadTrim()
    {
        if (_trimLoaded) return;
        _trimLoaded = true;
        try
        {
            if (!File.Exists(TrimFile)) return;
            foreach (string line in File.ReadAllLines(TrimFile))
            {
                string[] f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length < 4 || !int.TryParse(f[0], out int k) || k < 0 || k >= CamZoom.Length) continue;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                CamZoom[k] = Math.Clamp(double.Parse(f[1], ci), 0.5, 6);
                CamPan[k] = Math.Clamp(double.Parse(f[2], ci), -60, 60);
                CamTilt[k] = Math.Clamp(double.Parse(f[3], ci), -60, 60);
            }
        }
        catch (Exception ex) { Log.Debug($"HLS cameras: {ex.Message}"); }
    }

    private static void SaveTrim(int k)
    {
        try
        {
            var lines = new List<string>();
            for (int i = 0; i < CamZoom.Length; i++) lines.Add(F($"{i} {CamZoom[i]:0.###} {CamPan[i]:0.#} {CamTilt[i]:0.#}  {CamNames[i]}"));
            File.WriteAllLines(TrimFile, lines);
            Log.Info(F($"HLS camera {CamNames[k]}: zoom {CamZoom[k]:0.00}, pan {CamPan[k]:+0;-0} deg, tilt {CamTilt[k]:+0;-0} deg (fov {DefOf(k).Fov / CamZoom[k]:0} deg)"));
        }
        catch (Exception ex) { Log.Debug($"HLS cameras: {ex.Message}"); }
    }

    private static double3 Turn(double3 v, double3 axis, double deg)
    {
        double a = deg * Math.PI / 180, c = Math.Cos(a), sn = Math.Sin(a);
        axis = axis.Normalized();
        return v * c + double3.Cross(axis, v) * sn + axis * double3.Dot(axis, v) * (1 - c);
    }

    /// <summary>Camera k's pose: (position, forward, up) in ECL, field of view.</summary>
    private static (double3, double3, double3, double)? CamPose(Vehicle host, int k, double above)
    {
        if (k >= 7)
        {
            if (NoseEcl(host, new double3(0, 0, 0)) is not double3 b0) return null;
            IParentBody body = host.Orbit.Parent;
            double3 upE = (b0 - body.GetPositionEcl()).Normalized();
            var (n, _) = NorthEast(body, KsaBridge.V(host.Orbit.StateVectors.PositionCci).Normalized());
            double3 northE = D3(n).Transform(body.GetCci2Cce());
            return (b0 + upE * above, -upE, northE, 40.0 / CamZoom[k]);
        }
        CamDef d = DefOf(k);
        double3 at = Cyl(d.H, d.A, d.R), axis = new(1, 0, 0);
        double3 fwd = (Cyl(d.LH, d.LA, d.LR) - at).Normalized();
        // the pilot's trim: pan round the ship's axis, tilt about the picture's horizontal
        fwd = Turn(fwd, axis, CamPan[k]);
        double3 right = double3.Cross(fwd, axis);
        if (right.Length() > 1e-6) fwd = Turn(fwd, right, CamTilt[k]);
        if (k <= 5) at += (Cyl(d.LH, d.LA, d.LR) - at).Normalized() * 0.11;   // (12-17: each has a body on the hull, tools/cams: the eye just out of its hood)
        // the picture's up: the ship's axis as seen by the camera (the hull stands upright in it)
        double3 up = axis - fwd * double3.Dot(axis, fwd);
        if (up.Length() < 1e-6) up = Cyl(0, d.A, 1);
        if (NoseEcl(host, at) is not double3 a || NoseEcl(host, at + fwd) is not double3 l || NoseEcl(host, at + up.Normalized()) is not double3 u) return null;
        return (a, (l - a).Normalized(), (u - a).Normalized(), d.Fov / CamZoom[k]);
    }

    private static readonly bool[] NavSplit = new bool[11];
    private static readonly int[] NavCam2 = { 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4 }, NavPane = new int[11];

    /// <summary>One live camera picture in (mx, my, mw, mh): its own view per camera (two screens or two panes showing
    /// different cameras no longer fight over one view, user 10-31), the site overlays on ABOVE, the trim strip when
    /// it is the pane the buttons drive.</summary>
    private static void CamPane(int k, float mx, float my, float mw, float mh, bool active, double above, double doorAz)
    {
        Vehicle v = _host;
        var (r, up, _, _, _) = Kin(v);
        IParentBody body = v.Orbit.Parent;
        var (north, east) = NorthEast(body, up);
        doubleQuat ccf2cci = body.GetCcf2Cci();
        double3 posCci = v.Orbit.StateVectors.PositionCci;
        string key = "hls_cam" + k;
        Vehicle host = v;
        bool on = LiveFeeds.Want(key, v, () => CamPose(host, k, above), 1 / CamHz);
        _perfFeed++;
        ImTextureRef? tex = on ? LiveFeeds.Texture(key) : null;
        // the 16:9 picture cropped to the box's own aspect
        float ar = mw / mh / (16f / 9f);
        float u0 = ar < 1 ? (1 - ar) / 2 : 0, u1 = 1 - u0, v0 = ar > 1 ? (1 - 1 / ar) / 2 : 0, v1 = 1 - v0;
        if (tex is ImTextureRef t) Image(t, mx, my, mw, mh, u0, v0, u1, v1);
        else
        {
            Fill(mx, my, mw, mh, Card2C);
            TextMid(mx + mw / 2, my + mh / 2, 16, !LiveFeeds.Available ? "NO CAMERA FEED (KITTENCAM)" : on ? "ACQUIRING" : "NO FREE VIEW", GreyC, 0);
        }
        if (tex is not null && k == 7)
        {
            // over the site: the track, the 30 m zone, the door's side and a scale from the picture itself
            double3 bodyEcl = body.GetPositionEcl();
            doubleQuat cci2cce = body.GetCci2Cce();
            double3 shipEcl = bodyEcl + posCci.Transform(cci2cce);
            double3 northE = D3(north).Transform(cci2cce), eastE = D3(east).Transform(cci2cce);
            float2? Map(double3 ecl)
            {
                if (LiveFeeds.Uv(key, ecl) is not var (u, w)) return null;
                float x = mx + (u - u0) / (u1 - u0) * mw, y = my + (w - v0) / (v1 - v0) * mh;
                return x < mx || x > mx + mw || y < my || y > my + mh ? null : new float2(x, y);
            }
            float2? prev = null;
            for (int i = TraceN - _traceN; i < TraceN; i++)
            {
                float2? p = Map(bodyEcl + CcfT[i].Transform(ccf2cci).Transform(cci2cce));
                if (p is float2 q && prev is float2 pp) Line(pp.X, pp.Y, q.X, q.Y, BlueC, 2);
                prev = p;
            }
            if (Map(shipEcl) is float2 c)
            {
                if (Map(shipEcl + eastE * 15) is float2 e15) Circle(c.X, c.Y, Math.Abs(e15.X - c.X), new ImColor8(255, 255, 255, 140), 1.2f);
                if (!double.IsNaN(doorAz))
                {
                    double a = doorAz * Math.PI / 180;
                    if (Map(shipEcl + (northE * Math.Cos(a) + eastE * Math.Sin(a)) * 9) is float2 d)
                    {
                        Line(c.X, c.Y, d.X, d.Y, AmberC, 2.5f);
                        TextMid(d.X + (d.X - c.X) * 0.5f, d.Y + (d.Y - c.Y) * 0.5f, 14, "DOOR", AmberC, 0);
                    }
                }
                if (Map(shipEcl + eastE) is float2 e1)
                {
                    double pxm = Math.Abs(e1.X - c.X);
                    double len = 5;
                    foreach (double n0 in new double[] { 5, 10, 20, 50, 100, 200, 500, 1000 }) if (n0 * pxm <= mw * 0.25) len = n0;
                    float L = (float)(len * pxm);
                    Fill(mx + mw - 26 - L, my + mh - 34, L + 14, 26, new ImColor8(0, 0, 0, 150));
                    Line(mx + mw - 19 - L, my + mh - 14, mx + mw - 19, my + mh - 14, WhiteC, 1.5f);
                    TextMid(mx + mw - 19 - L / 2, my + mh - 25, 13, Dist(len), WhiteC, 0);
                }
            }
            Fill(mx + 6, my + 34, 26, 40, new ImColor8(0, 0, 0, 150));
            TextMid(mx + 19, my + 44, 15, "N", WhiteC, 0);
            Line(mx + 19, my + 54, mx + 19, my + 70, WhiteC, 1.5f);
        }
        // the camera's caption; the live dot red while pictures come
        var shade = new ImColor8(0, 0, 0, 150);
        float cw = Measure(CamNames[k], 15) + 46;
        Fill(mx, my, cw, 26, shade);
        Circle(mx + 14, my + 13, 4, tex is not null ? RedC : GreyC, 4);
        TextMid(mx + 26, my + 13, 15, CamNames[k], WhiteC);
        // the trim: zoom, pan, tilt (touch), on a strip at the picture's right edge
        if (active)
        {
            float tx = mx + mw - 40, ty = my + 6;
            string[] lab = { "+", "-", "<", ">", "^", "v", "0" };
            Fill(tx - 4, ty - 2, 40, 7 * 34 + 2, shade);
            for (int i = 0; i < lab.Length; i++)
            {
                float by = ty + i * 34;
                Frame(tx, by, 32, 30, LineC, 1);
                TextMid(tx + 16, by + 15, 17, lab[i], WhiteC, 0);
                if (!Touched(tx, by, 32, 30)) continue;
                switch (i)
                {
                    case 0: CamZoom[k] = Math.Min(6, CamZoom[k] * 1.25); break;
                    case 1: CamZoom[k] = Math.Max(0.5, CamZoom[k] / 1.25); break;
                    case 2: CamPan[k] = Math.Max(-60, CamPan[k] - 4); break;
                    case 3: CamPan[k] = Math.Min(60, CamPan[k] + 4); break;
                    case 4: CamTilt[k] = Math.Min(60, CamTilt[k] + 4); break;
                    case 5: CamTilt[k] = Math.Max(-60, CamTilt[k] - 4); break;
                    default: CamZoom[k] = 1; CamPan[k] = CamTilt[k] = 0; break;
                }
                SaveTrim(k);
            }
            if (CamZoom[k] != 1) TextMid(mx + mw - 48, my + 18, 13, F($"x{CamZoom[k]:0.0}"), WhiteC, 1);
        }
        Frame(mx, my, mw, mh, active ? BlueC : RuleC, active ? 2 : 1);
    }

    private static void Nav()
    {
        Vehicle v = _host;
        var (r, up, vs, vv, hs) = Kin(v);
        IParentBody body = v.Orbit.Parent;
        var (lat, lon) = KsaBridge.LatLonOf(body, r);
        var (north, east) = NorthEast(body, up);
        double alt = Agl(v);
        double doorAz = DoorAzimuth(v, up, north, east);
        doubleQuat ccf2cci = body.GetCcf2Cci();
        double3 posCci = v.Orbit.StateVectors.PositionCci;
        double3 upC = D3(up);

        // ---- the live cameras: one picture, or two side by side (SPLIT); each screen picks its own
        int s0 = _screen;
        bool split = NavSplit[s0];
        Card(16, 58, 560, 424, "TOUCHDOWN CAMERAS  -  LIVE");
        if (Button(470, 62, 98, 26, split ? "SINGLE" : "SPLIT", true, split)) { NavSplit[s0] = split = !split; NavPane[s0] = 0; }
        // the view above: the last two minutes' ground track (horizontal only), 40 m round the ship at least
        double ext = 40;
        for (int i = TraceN - _traceN; i < TraceN; i++)
        {
            double3 d = CcfT[i].Transform(ccf2cci) - posCci;
            ext = Math.Max(ext, (d - upC * double3.Dot(d, upC)).Length() * 1.2);
        }
        ext = Math.Min(ext, 1500);
        double above = Math.Max(ext / Math.Tan(20 * Math.PI / 180), alt + 30) + 10;
        LoadTrim();
        int pane = split ? NavPane[s0] : 0;
        if (Button(364, 62, 98, 26, NavList[s0] ? "LANDING" : "ALL CAMS", true, NavList[s0])) NavList[s0] = !NavList[s0];
        var ship = NavCams(v);
        void Pane(int j, float px0, float w0, bool act)
        {
            string? id = (j == 0 ? NavShip : NavShip2)[s0];
            int q = id == null ? -1 : ship.FindIndex(c => c.id == id);
            if (q >= 0) ShipCamPane(v, ship[q].id, ship[q].name, px0, 96, w0, 262, act);
            else CamPane((j == 0 ? NavCam : NavCam2)[s0], px0, 96, w0, 262, act, above, doorAz);
        }
        if (!split) Pane(0, 28, 536, true);
        else
        {
            for (int j = 0; j < 2; j++)
            {
                float px0 = 28 + j * 272;
                Pane(j, px0, 264, pane == j);
                if (pane != j && Touched(px0, 96, 264, 262)) NavPane[s0] = pane = j;
            }
        }
        // the touchdown numbers over the (first) picture, broadcast style
        {
            float mx = 28, my = 96, mh = 262;
            var shade = new ImColor8(0, 0, 0, 150);
            Fill(mx, my + mh - 34, 236, 34, shade);
            TextMid(mx + 10, my + mh - 17, 13, "ALT", GreyC);
            TextMid(mx + 42, my + mh - 17, 20, Big(alt), WhiteC);
            TextMid(mx + 112, my + mh - 17, 13, "V/S", GreyC);
            TextMid(mx + 144, my + mh - 17, 20, F($"{vv:+0.0;-0.0}"), Math.Abs(vv) > 3 && alt < 30 ? AmberC : WhiteC);
        }
        int[] sel = pane == 0 ? NavCam : NavCam2;
        float bw = (536 - 3 * 8) / 4f;
        string?[] selShip = pane == 0 ? NavShip : NavShip2;
        if (!NavList[s0] || ship.Count == 0)
        {
            for (int i = 0; i < CamNames.Length; i++)
                if (Button(28 + i % 4 * (bw + 8), 368 + i / 4 * 36, bw, 30, CamNames[i], true, i == sel[s0] && selShip[s0] == null)) { sel[s0] = i; selShip[s0] = null; }
        }
        else
        {
            // the ship's own cameras, seven at a time when they do not fit in the eight places
            int per = ship.Count <= 8 ? 8 : 7, first = ship.Count <= 8 ? 0 : NavPage[s0] * per % ((ship.Count + per - 1) / per * per);
            for (int i = 0; i < per && first + i < ship.Count; i++)
            {
                var c = ship[first + i];
                if (Button(28 + i % 4 * (bw + 8), 368 + i / 4 * 36, bw, 30, Fit(c.name.ToUpperInvariant(), 13, bw - 8), true, c.id == selShip[s0])) selShip[s0] = c.id;
            }
            if (per == 7 && Button(28 + 3 * (bw + 8), 404, bw, 30, "MORE")) NavPage[s0] = (NavPage[s0] + 1) % ((ship.Count + per - 1) / per);
        }
        float mxL = 28, mwL = 536;
        string sun = Toward(v, true) is { } sv ? F($"{Sky(sv.dir, up, north, east).el:+0;-0}") : "-";
        TextMid(mxL, 458, 14, F($"{Math.Abs(lat):0.000}{(lat >= 0 ? "N" : "S")}  {Math.Abs(lon):0.000}{(lon >= 0 ? "E" : "W")}"), GreyC);
        TextMid(mxL + mwL, 458, 14, $"DOOR {(double.IsNaN(doorAz) ? "-" : F($"{doorAz:000}"))}   SUN EL {sun}", GreyC, 1);

        // ---- right: the descent profile near the ground, the orbit to scale higher up (auto; the button forces one)
        int pm = NavProf[_screen];
        bool orbitView = pm == 2 || (pm == 0 && alt > OrbitAbove && !KsaBridge.OnGround(v));
        if (orbitView)
        {
            Card(592, 58, 392, 424, "ORBIT  -  " + BodyName(body));
            if (Button(870, 62, 102, 26, pm == 0 ? "AUTO" : "ORBIT", true, pm != 0)) NavProf[_screen] = (pm + 1) % 3;
            OrbitView(v, 604, 96, 368, 266);
            var o = Conic(v);
            var (apS, apU) = Len(o.ap); var (peS, peU) = Len(o.pe); var (spS, spU) = Spd(v.Orbit.StateVectors.VelocityCci.Length());
            Row(608, 372, 168, "AP", o.e < 1 ? apS : "ESC", WhiteC, o.e < 1 ? apU : "");
            Row(796, 372, 168, "PE", peS, o.pe < 0 ? AmberC : WhiteC, peU);
            Row(608, 406, 168, "PERIOD", o.e < 1 ? Dur(o.period) : "-", WhiteC);
            Row(796, 406, 168, "SPEED", spS, WhiteC, spU);
            Row(608, 440, 168, "INC", F($"{o.inc:0.0}"), WhiteC, "deg");
            Row(796, 440, 168, "ECC", F($"{o.e:0.000}"), WhiteC);
            return;
        }
        Card(592, 58, 392, 424, "DESCENT PROFILE");
        if (Button(870, 62, 102, 26, pm == 0 ? "AUTO" : "PROFILE", true, pm != 0)) NavProf[_screen] = (pm + 1) % 3;
        float px = 642, py = 96, pw = 326, ph = 226;
        double g = body.Mu / double3.Dot(posCci, posCci);
        bool down = vv < -0.05 && alt > 0.3;
        double tgo = down ? 2 * alt / -vv : double.NaN;
        double decel = down ? vv * vv / (2 * alt) : double.NaN;      // constant deceleration that stops at the ground
        double xTd = down ? hs * tgo / 2 : 0;                         // the horizontal speed nulled over the same time
        double tImp = (vv + Math.Sqrt(vv * vv + 2 * g * Math.Max(alt, 0))) / g;   // no thrust at all
        // the past: horizontal distance along the track, altitude
        Vec3 dir = hs > 0.2 ? (vs - up * vv).Normalized() : north;
        double3 dirC = D3(dir);
        Span<double> hx = stackalloc double[TraceN];
        int n0i = TraceN - _traceN;
        // scaled to the way still to go (the whole descent from 3 km squashed the last metres into a line, 10-31)
        // and steady: a scale changes only when the picture no longer fits it, or is far too big (10-31: it rescaled
        // every frame near the ground); the ship stays at 30 % across, the way ahead to the right, the flown left
        int si = _screen;
        double yWant = Math.Max(alt * 1.4, 10);
        if (ProfY[si] <= 0 || yWant > ProfY[si] || yWant < ProfY[si] * 0.3) ProfY[si] = NiceUp(Math.Max(alt * 1.8, 10));
        double yMax = ProfY[si];
        double xWant = Math.Max(Math.Max(Math.Abs(xTd) * 1.3, yMax * 0.5), 20);
        if (ProfX[si] <= 0 || xWant > ProfX[si] || xWant < ProfX[si] * 0.3) ProfX[si] = NiceUp(xWant * 1.4);
        double span = ProfX[si];
        for (int i = n0i; i < TraceN; i++) hx[i] = double3.Dot(CcfT[i].Transform(ccf2cci) - posCci, dirC);
        double xMin = -span * 0.3 / 0.7, xMax = span;
        float X(double x) => px + (float)((x - xMin) / (xMax - xMin)) * pw;
        float Y(double y) => py + ph - (float)(Math.Clamp(y, -yMax * 0.05, yMax * 1.05) / yMax) * ph;
        // grid and the altitude scale
        double step = NiceUp(yMax / 4);
        for (double y = 0; y <= yMax + 1e-6; y += step)
        {
            Line(px, Y(y), px + pw, Y(y), y == 0 ? LineC : RuleC, 1);
            TextMid(px - 8, Y(y), 13, Big(y), GreyC, 1);
        }
        // the ground, hatched
        for (float x = px; x < px + pw - 6; x += 12) Line(x, Y(0) + 9, x + 8, Y(0) + 1, DarkGreyC, 1);
        Line(px, Y(0), px + pw, Y(0), GroundC, 2);
        // every line of the chart cut to its box (on the way up the no-thrust arc ran kilometres off it, right across
        // the cabin, 10-31)
        void CL(float x1, float y1, float x2, float y2, ImColor8 c, float t)
        {
            if (ClipSeg(ref x1, ref y1, ref x2, ref y2, px, py - 4, px + pw, py + ph + 2)) Line(x1, y1, x2, y2, c, t);
        }
        // flown
        for (int i = n0i + 1; i < TraceN; i++)
            if (AltT[i - 1] <= yMax * 1.05 && AltT[i] <= yMax * 1.05) CL(X(hx[i - 1]), Y(AltT[i - 1]), X(hx[i]), Y(AltT[i]), GreyC, 1.6f);
        // no thrust (dashed, red if it reaches the ground fast), and the braking path to touchdown (solid)
        double vImp = Math.Sqrt(vv * vv + 2 * g * Math.Max(alt, 0));
        ImColor8 ballC = vImp > 6 ? RedC : DarkGreyC;
        for (int i = 0; i < 24; i += 2)
        {
            double ta = tImp * i / 24, tb = tImp * (i + 1) / 24;
            CL(X(hs * ta), Y(alt + vv * ta - g * ta * ta / 2), X(hs * tb), Y(alt + vv * tb - g * tb * tb / 2), ballC, 1.2f);
        }
        if (down)
        {
            float lx = X(0), ly = Y(alt);
            for (int i = 1; i <= 24; i++)
            {
                double tt = tgo * i / 24;
                double xx = hs * tt - hs / tgo * tt * tt / 2, yy = alt + vv * tt + decel * tt * tt / 2;
                CL(lx, ly, X(xx), Y(yy), BlueC, 2.2f);
                lx = X(xx); ly = Y(yy);
            }
            // touchdown mark
            float tx = Math.Clamp(X(xTd), px, px + pw), ty = Y(0);
            Tri(tx, ty, tx - 7, ty + 12, tx + 7, ty + 12, BlueC);
            TextMid(tx, ty + 24, 13, "TD", BlueC, 0);
        }
        // the ship and its velocity
        float sx = X(0), sy = Y(alt);
        if (sx >= px && sx <= px + pw) Fill(sx - 4, Math.Max(py, sy - 9), 8, 18, WhiteC);
        double vmag = Math.Sqrt(hs * hs + vv * vv);
        if (vmag > 0.1)
        {
            float vl = (float)Math.Min(46, 10 + vmag * 2);
            CL(sx, sy, sx + (float)(hs / vmag) * vl, sy - (float)(vv / vmag) * vl, WhiteC, 1.6f);
        }
        TextMid(px + pw, py + 10, 13, $"ALONG TRACK  {Dist(xMax - xMin)} WIDE", GreyC, 1);
        // numbers under the chart
        float ry = 352, rw = 168;
        Row(608, ry, rw, "T-GO", down ? F($"{tgo:0.0}") : "-", WhiteC, "s");
        Row(796, ry, rw, "TD RANGE", down ? Big(xTd) : "-", WhiteC, "m");
        Row(608, ry + 34, rw, "DECEL", down ? F($"{decel:0.00}") : "-", down && decel > 2.5 * g ? AmberC : WhiteC, "m/s²");
        Row(796, ry + 34, rw, "G", F($"{g:0.00}"), GreyC, "m/s²");
        Row(608, ry + 68, rw, "H SPEED", F($"{hs:0.0}"), hs > 1 && alt < 30 ? AmberC : WhiteC, "m/s");
        Row(796, ry + 68, rw, "NO-THRUST", F($"{vImp:0}"), ballC == RedC ? RedC : GreyC, "m/s");
        TextMid(608, ry + 108, 13, down ? "BLUE: BRAKING TO TOUCHDOWN    DASHED: NO THRUST" : alt <= 0.3 ? "ON THE GROUND" : "NOT DESCENDING", GreyC);
    }

    /// <summary>The feet's height over the ground. KSA's radar altitude is the centre of mass's (about 22 m up when
    /// landed), and the lowest collider becomes the elevator cage once it is out (user 10-31: the profile jumped up
    /// with the elevator): the legs' feet, else the lowest collider.</summary>
    private static double Agl(Vehicle v)
    {
        double radar = v.GetRadarAltitude();
        // high up (or no radar at all): over the mean surface; the terrain does not matter there
        double rc = v.Orbit.StateVectors.PositionCci.Length() - v.Orbit.Parent.MeanRadius;
        if (!double.IsFinite(radar) || rc > 50000) return Math.Max(0, rc);
        double foot = double.NaN;
        try { foot = LegSuspension.LowestFoot(v, double3.Normalize(double3.UnitX.Transform(v.Helm2Body))); } catch { }
        double bottom = double.IsFinite(foot) && foot > 0 ? foot : KsaBridge.BottomOffset(v);
        return Math.Max(0, radar - (double.IsFinite(bottom) ? bottom : 0));
    }

    /// <summary>Liang-Barsky: the segment cut to the rectangle; false if none of it is inside.</summary>
    private static bool ClipSeg(ref float x1, ref float y1, ref float x2, ref float y2, float xa, float ya, float xb, float yb)
    {
        if (!float.IsFinite(x1) || !float.IsFinite(y1) || !float.IsFinite(x2) || !float.IsFinite(y2)) return false;
        float dx = x2 - x1, dy = y2 - y1, t0 = 0, t1 = 1;
        ReadOnlySpan<float> pp = stackalloc float[] { -dx, dx, -dy, dy };
        ReadOnlySpan<float> qq = stackalloc float[] { x1 - xa, xb - x1, y1 - ya, yb - y1 };
        for (int i = 0; i < 4; i++)
        {
            if (pp[i] == 0) { if (qq[i] < 0) return false; continue; }
            float t = qq[i] / pp[i];
            if (pp[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
        }
        float nx1 = x1 + t0 * dx, ny1 = y1 + t0 * dy, nx2 = x1 + t1 * dx, ny2 = y1 + t1 * dy;
        x1 = nx1; y1 = ny1; x2 = nx2; y2 = ny2;
        return true;
    }

    private const double OrbitAbove = 15000;                  // m: above this the orbit is what matters
    private static readonly int[] NavProf = new int[11];       // 0 auto, 1 profile, 2 orbit
    private static readonly double[] ProfX = new double[11], ProfY = new double[11];   // the profile's held scales

    private static string BodyName(IParentBody b) => (b is IObjectId id ? id.Id ?? "" : "").ToUpperInvariant();

    private readonly record struct Orb(double a, double e, double ap, double pe, double period, double inc, double3 P, double3 Q, double p, double nu);

    /// <summary>The ship's conic about its body from its state now (CCI): shape, apsides over the mean surface, period,
    /// inclination to the body's equator, the plane's axes (P to periapsis, Q 90 deg on) and where the ship is on it.</summary>
    private static Orb Conic(Vehicle v)
    {
        IParentBody body = v.Orbit.Parent;
        double mu = body.Mu, R = body.MeanRadius;
        double3 r = v.GetPositionCci(), vel = v.GetVelocityCci();      // now: the orbit's own state lags under warp
        double rl = r.Length(), v2 = double3.Dot(vel, vel);
        double3 h = double3.Cross(r, vel);
        double3 ev = double3.Cross(vel, h) * (1 / mu) - r * (1 / rl);
        double e = ev.Length();
        double energy = v2 / 2 - mu / rl;
        double a = Math.Abs(energy) > 1e-12 ? -mu / (2 * energy) : double.PositiveInfinity;
        double p = double3.Dot(h, h) / mu;
        double rp = p / (1 + e), ra = e < 1 ? p / (1 - e) : double.PositiveInfinity;
        double period = e < 1 ? 2 * Math.PI * Math.Sqrt(a * a * a / mu) : double.NaN;
        double3 hn = h.Length() > 1e-9 ? h.Normalized() : new double3(0, 0, 1);
        double3 pole = D3(KsaBridge.V(ConstellationPlanner.North(body)).Normalized());
        double inc = Math.Acos(Math.Clamp(double3.Dot(hn, pole), -1, 1)) * 180 / Math.PI;
        double3 P = e > 1e-6 ? ev * (1 / e) : r * (1 / rl);
        double3 Q = double3.Cross(hn, P);
        double nu = Math.Atan2(double3.Dot(r, Q), double3.Dot(r, P));
        return new Orb(a, e, ra - R, rp - R, period, inc, P, Q, p, nu);
    }

    /// <summary>The orbit to scale in its own plane, periapsis to the right: the body (its real size, a dot at least),
    /// the conic, the apsides, the ship. Fits a low lunar orbit or a million km alike.</summary>
    private static void OrbitView(Vehicle v, float x, float y, float w, float h)
    {
        IParentBody body = v.Orbit.Parent;
        double R = body.MeanRadius;
        var o = Conic(v);
        double rShip = v.GetPositionCci().Length();
        // on the ground there is no orbit to draw: that state's conic was nonsense on the screen (user 11-04)
        if (KsaBridge.OnGround(v))
        {
            float gx = x + w / 2, gy = y + h / 2, gr = Math.Min(w, h) * 0.36f;
            Disc(gx, gy, gr, new ImColor8(70, 74, 82, 255), 64);
            Circle(gx, gy, gr, LineC, 1);
            TextMid(gx, gy, 18, "LANDED", WhiteC, 0);
            return;
        }
        // the other body (the Moon from the Earth, the Earth from the Moon): in this orbit's plane, projected
        string? otherN = null;
        double oX = 0, oY = 0, oDist = 0;
        try
        {
            double3 rel = default;
            bool have = false;
            if (body is IOrbiter bo && bo.Orbit?.Parent is IParentBody bp && bp is Celestial)
            {
                rel = -bo.GetPositionCci();
                otherN = BodyName(bp);
                have = true;
            }
            else if (Universe.CurrentSystem!.All.TryGet("Luna", out Astronomical? lm) && lm is IOrbiter lo && lo.Parent == body)
            {
                rel = lo.GetPositionCci();
                otherN = "MOON";
                have = true;
            }
            if (have)
            {
                double3 sh = v.GetPositionCci();
                oX = double3.Dot(rel, o.P);
                oY = double3.Dot(rel, o.Q);
                oDist = (rel - sh).Length();
            }
        }
        catch { otherN = null; }
        // what has to fit: the whole ellipse (centre offset by a*e), or round the ship on an escape
        double cxM, half;
        if (o.e < 1)
        {
            double ra = o.p / (1 - o.e), rp = o.p / (1 + o.e);
            cxM = (rp - ra) / 2;                              // the ellipse's centre, from the body (periapsis +x)
            half = Math.Max((ra + rp) / 2, o.a * Math.Sqrt(Math.Max(0, 1 - o.e * o.e)));
            half = Math.Max(half, R) * 1.08;
        }
        else
        {
            cxM = 0;
            half = Math.Max(rShip * 1.3, R * 1.5);
        }
        // reaching for the other body's distance: both in the picture, to scale
        double oR = otherN != null ? Math.Sqrt(oX * oX + oY * oY) : 0;
        double reach = o.e < 1 ? o.p / (1 - o.e) : rShip;
        bool bothFit = otherN != null && (o.e >= 1 || reach > 0.2 * oR);
        if (bothFit) { cxM = 0; half = Math.Max(half, oR * 1.1); }
        double sc = Math.Min(w, h) / 2 / half;
        float ox = x + w / 2 - (float)(cxM * sc), oy = y + h / 2;
        ClipTo(x, y, x + w, y + h);
        // the body: real size, at least a 3 px dot; a faint terminator-free disc
        float br = Math.Max(3, (float)(R * sc));
        Disc(ox, oy, br, new ImColor8(70, 74, 82, 255), 48);
        Circle(ox, oy, br, LineC, 1);
        // the conic
        int n = 0;
        double nuMax = o.e < 1 ? Math.PI : Math.Acos(-1 / o.e) * 0.98;
        for (int i = 0; i <= 160; i++)
        {
            double nu = -nuMax + 2 * nuMax * i / 160;
            double rr = o.p / (1 + o.e * Math.Cos(nu));
            float cvx = ox + (float)(rr * Math.Cos(nu) * sc), cvy = oy - (float)(rr * Math.Sin(nu) * sc);
            // what leaves the picture ends the line: drawn segment by segment it ran over the card (the clip lets through a piece wholly outside)
            if (rr <= 0 || cvx < x || cvx > x + w || cvy < y || cvy > y + h) { if (n > 1) PolyV(new ReadOnlySpan<float2>(VPts, 0, n), BlueC, 1.6f); n = 0; continue; }
            VPts[n++] = new float2(cvx, cvy);
            if (n == VPts.Length) { PolyV(new ReadOnlySpan<float2>(VPts, 0, n), BlueC, 1.6f); VPts[0] = VPts[n - 1]; n = 1; }
        }
        if (n > 1) PolyV(new ReadOnlySpan<float2>(VPts, 0, n), BlueC, 1.6f);
        // apsides
        float pxP = ox + (float)(o.p / (1 + o.e) * sc);
        Disc(pxP, oy, 4, WhiteC, 12);
        Label(pxP + 8, oy - 12, 12, "PE", GreyC);
        if (o.e < 1)
        {
            float pxA = ox - (float)(o.p / (1 - o.e) * sc);
            Disc(pxA, oy, 4, WhiteC, 12);
            Label(pxA - 8, oy - 12, 12, "AP", GreyC, 1);
        }
        // the ship and the way it goes
        float sx = ox + (float)(rShip * Math.Cos(o.nu) * sc), sy = oy - (float)(rShip * Math.Sin(o.nu) * sc);
        Disc(sx, sy, 6, GreenC, 16);
        double nu2 = o.nu + 0.02;
        double r2 = o.p / (1 + o.e * Math.Cos(nu2));
        float tx = ox + (float)(r2 * Math.Cos(nu2) * sc) - sx, ty = oy - (float)(r2 * Math.Sin(nu2) * sc) - sy;
        float tl = MathF.Sqrt(tx * tx + ty * ty);
        if (tl > 1e-3) Line(sx, sy, sx + tx / tl * 18, sy + ty / tl * 18, GreenC, 2);
        // the other body: where it is now, with its orbit's ring in the picture; else an arrow at the edge towards it
        if (otherN != null)
        {
            string dist = Dist(oDist);
            if (bothFit)
            {
                float mx = ox + (float)(oX * sc), my = oy - (float)(oY * sc);
                Circle(ox, oy, (float)(oR * sc), RuleC, 1);
                Disc(mx, my, 5, WhiteC, 16);
                Label(mx + 8, my - 16, 13, otherN, WhiteC);
                Label(mx + 8, my + 2, 12, dist, GreyC);
            }
            else if (oR > 1)
            {
                double ax = oX / oR, ay = oY / oR, m = Math.Min((w / 2 - 22) / Math.Max(Math.Abs(ax), 1e-6), (h / 2 - 22) / Math.Max(Math.Abs(ay), 1e-6));
                float ex = x + w / 2 + (float)(ax * m), ey = y + h / 2 - (float)(ay * m), bx = (float)ax, by = -(float)ay;
                Line(ex - bx * 18, ey - by * 18, ex, ey, WhiteC, 2);
                Tri(ex + bx * 7, ey + by * 7, ex - by * 6, ey + bx * 6, ex + by * 6, ey - bx * 6, WhiteC);
                float lx = Math.Clamp(ex - bx * 34, x + 30, x + w - 90), ly = Math.Clamp(ey - by * 34, y + 8, y + h - 40);
                Text(lx, ly, 13, otherN, WhiteC);
                Text(lx, ly + 16, 12, dist, GreyC);
            }
        }
        // a scale bar
        double bar = NiceStep(half / 2.5);
        float bl = (float)(bar * sc);
        Line(x + 8, y + h - 10, x + 8 + bl, y + h - 10, GreyC, 1.5f);
        TextMid(x + 8 + bl / 2, y + h - 22, 12, Dist(bar), GreyC, 0);
    }

    private static double NiceUp(double x)
    {
        if (x <= 0) return 1;
        double p = Math.Pow(10, Math.Floor(Math.Log10(x)));
        foreach (double m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= x) return m * p;
        return 10 * p;
    }

    private static double3 D3(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>A picture (u0..u1, v0..v1 of it) on the glass in perspective: a grid of textured quads through the
    /// screen's homography (one quad's affine texture mapping would shear it).</summary>
    private static void Image(ImTextureRef tex, float x, float y, float w, float h, float u0, float v0, float u1, float v1, int nx = 8, int ny = 6)
    {
        var white = new ImColor8(255, 255, 255, 255);
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                float a0 = (float)i / nx, a1 = (float)(i + 1) / nx, b0 = (float)j / ny, b1 = (float)(j + 1) / ny;
                float xa = x + w * a0, xb = x + w * a1, ya = y + h * b0, yb = y + h * b1;
                float ua = u0 + (u1 - u0) * a0, ub = u0 + (u1 - u0) * a1, va = v0 + (v1 - v0) * b0, vb = v0 + (v1 - v0) * b1;
                float cxa = Math.Max(xa, _cx0), cxb = Math.Min(xb, _cx1), cya = Math.Max(ya, _cy0), cyb = Math.Min(yb, _cy1);
                if (cxb <= cxa || cyb <= cya) continue;
                float nua = ua + (ub - ua) * (cxa - xa) / (xb - xa), nub = ua + (ub - ua) * (cxb - xa) / (xb - xa);
                float nva = va + (vb - va) * (cya - ya) / (yb - ya), nvb = va + (vb - va) * (cyb - ya) / (yb - ya);
                xa = cxa; xb = cxb; ya = cya; yb = cyb; ua = nua; ub = nub; va = nva; vb = nvb;
                _dl.AddImageQuad(tex, P(xa, ya), P(xb, ya), P(xb, yb), P(xa, yb), new float2(ua, va), new float2(ub, va), new float2(ub, vb), new float2(ua, vb), white);
            }
    }

    /// <summary>KittenCam's live views (its ExternalFeeds, through reflection: KittenJeb runs without it).</summary>
    internal static class LiveFeeds
    {
        private static bool _looked;
        private static Func<string, Vehicle, Func<(double3, double3, double3, double)?>, bool>? _want;
        private static Func<string, object?>? _tex;
        private static Func<string, double3, (float, float)?>? _uv;
        private static Action<string, double>? _every;
        private static Action<string, int, int>? _shape;
        private static Func<Vehicle, List<(string, string, string)>>? _ship, _placed;
        private static Func<Vehicle, string, (double3, double3, double3, double)?>? _shipPose;

        private static void Find()
        {
            if (_looked) return;
            _looked = true;
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var t = asm.GetType("KittenCam.ExternalFeeds");
                    if (t == null) continue;
                    _want = t.GetMethod("Want")?.CreateDelegate<Func<string, Vehicle, Func<(double3, double3, double3, double)?>, bool>>();
                    _tex = t.GetMethod("Texture")?.CreateDelegate<Func<string, object?>>();
                    _uv = t.GetMethod("ProjectUv")?.CreateDelegate<Func<string, double3, (float, float)?>>();
                    _every = t.GetMethod("Every")?.CreateDelegate<Action<string, double>>();
                    _shape = t.GetMethod("Shape")?.CreateDelegate<Action<string, int, int>>();
                    _ship = t.GetMethod("ShipCameras")?.CreateDelegate<Func<Vehicle, List<(string, string, string)>>>();
                    _placed = t.GetMethod("PlacedCameras")?.CreateDelegate<Func<Vehicle, List<(string, string, string)>>>();
                    _shipPose = t.GetMethod("ShipCameraPose")?.CreateDelegate<Func<Vehicle, string, (double3, double3, double3, double)?>>();
                    break;
                }
            }
            catch (Exception ex) { Log.Debug($"HLS screens: KittenCam feeds: {ex.Message}"); }
            Log.Info($"HLS screens: KittenCam live views {(_want != null && _tex != null && _uv != null ? "found" : "not available")}");
        }

        public static bool Available { get { Find(); return _want != null && _tex != null && _uv != null; } }

        public static bool Want(string key, Vehicle v, Func<(double3, double3, double3, double)?> pose, double every = 0)
        {
            if (!Available) return false;
            try
            {
                if (!_want!(key, v, pose)) return false;
                _every?.Invoke(key, every);
                return true;
            }
            catch { return false; }
        }

        private static readonly List<(string id, string name, string host)> None = new();

        /// <summary>The size of a view's picture, instead of KittenCam's setting (before it is wanted, or it is rebuilt).</summary>
        public static void Shape(string key, int w, int h) { if (Available) try { _shape?.Invoke(key, w, h); } catch { } }

        /// <summary>The cameras built into a ship (KittenCam's cameras.json).</summary>
        public static List<(string id, string name, string host)> ShipCameras(Vehicle v)
        {
            if (!Available || _ship == null) return None;
            try { return _ship(v); } catch { return None; }
        }

        /// <summary>The camera parts the player has put on it (KittenCam).</summary>
        public static List<(string id, string name, string host)> PlacedCameras(Vehicle v)
        {
            if (!Available || _placed == null) return None;
            try { return _placed(v); } catch { return None; }
        }

        public static (double3, double3, double3, double)? ShipCameraPose(Vehicle v, string id)
        {
            try { return _shipPose?.Invoke(v, id); } catch { return null; }
        }

        public static ImTextureRef? Texture(string key)
        {
            if (!Available) return null;
            try { return _tex!(key) is ImTextureRef t ? t : null; } catch { return null; }
        }

        public static (float u, float v)? Uv(string key, double3 ecl)
        {
            if (!Available) return null;
            try { return _uv!(key, ecl); } catch { return null; }
        }
    }

    /// <summary>The door side's (nose +z) azimuth on the ground, degrees from north; NaN if the ship lies flat.</summary>
    private static double DoorAzimuth(Vehicle v, Vec3 up, Vec3 north, Vec3 east)
    {
        if (HlsElevator.NosePart(v) is not Part np) return double.NaN;
        double3 dAsmb = new double3(0, 0, 1).Transform(np.Asmb2VehicleAsmb);
        Vec3 d = KsaBridge.V(dAsmb.Transform(v.GetAsmb2Cci()));
        Vec3 hd = d - up * Vec3.Dot(d, up);
        if (hd.Length < 0.2) return double.NaN;
        return (Math.Atan2(Vec3.Dot(hd, east), Vec3.Dot(hd, north)) * 180 / Math.PI + 360) % 360;
    }

    private static string Dist(double m) { var (a, u) = Len(m); return $"{a} {u.ToUpperInvariant()}"; }

    // ------------------------------------------------------------------ ENGINES

    // Active = armed (KSA's "active" engine); Frac = what it is really giving now (its nozzles' thrust fraction, 0..1),
    // ThrustN its thrust now: armed and burning are two things (user 10-31: "no sé si están armados o funcionando")
    private record struct Eng(double Y, double Z, bool Active, bool Dry, bool Ring, bool Vac, string Id, EngineController C, double Frac, double ThrustN);

    private static double _thrNow;
    private static double _engAt = -1;
    private static Vehicle? _engOf;

    private static readonly List<Eng> Engs = new();
    private static readonly List<(double Y, double Z, bool Active, double Frac)> BoostNoz = new();
    private static double _thrBoost;
    private static int _engView;                         // 0 the HLS, 1 the booster
    private static bool? _engStack;

    /// <summary>Every engine controller with its position in the nose frame (y, z: the windows side +z).</summary>
    private static void ReadEngines(Vehicle v)
    {
        // once a frame for every screen and the header
        if (_engOf == v && _engAt == _frameStamp) return;
        _engOf = v; _engAt = _frameStamp;
        Engs.Clear();
        _thrNow = 0;
        BoostNoz.Clear();
        _thrBoost = 0;
        var noz = new List<(Rocket rocket, double frac, double n)>();
        var nozAt = new List<double3>();
        try
        {
            var en = v.Parts.RocketNozzles.ModulesAndAllStates.GetEnumerator();
            while (en.MoveNext())
            {
                RocketNozzleState st = en.Current.State;
                double fr0 = st.ThrustFraction;
                noz.Add((en.Current.Module.Rocket, fr0, st.Performance.TotalThrust * fr0));
                nozAt.Add(en.Current.Module.Parent.PositionVehicleAsmb);
            }
        }
        catch { }
        var dry = new HashSet<EngineController>();
        try
        {
            if (ModuleStateful<EngineController, EngineControllerState, EngineControllerGlobalState, EmptyStruct>.TryGetFrom(v.Parts.States, out var st))
            {
                var e = st.ModulesAndStates.GetEnumerator();
                while (e.MoveNext()) if (e.Current.Module.IsActive && !e.Current.State.IsPropellantAvailable) dry.Add(e.Current.Module);
            }
        }
        catch { }
        Part? np = HlsElevator.NosePart(v);
        doubleQuat inv = np != null ? np.Asmb2VehicleAsmb.Inverse() : doubleQuat.Identity;
        double3 o = np != null ? np.PositionVehicleAsmb : default;
        var ctl = new List<EngineController>(v.Parts.Own<EngineController>().ToArray());
        var frac = new double[ctl.Count];
        var thrust = new double[ctl.Count];
        // each nozzle to the engine that owns its rocket. It went to the engine whose part was nearest: an RCS jet firing painted
        // an armed Raptor green, "BURNING", with the Raptor dark (user 11-03), and counted in THRUST NOW. RCS jets belong to none.
        var owner = new Dictionary<Rocket, int>();
        for (int i = 0; i < ctl.Count; i++)
            foreach (Rocket rk in ctl[i].Rockets)   // KSA 6067: controllers drive Rocket[]
                owner[rk] = i;
        // a Super Heavy's: under the ship in the stack, or all of them on a booster flying alone (no nose aboard)
        bool Boost(EngineController c) => np == null || (c.Parent.PositionVehicleAsmb - o).Transform(inv).X < NoseX0 - 8;
        for (int k = 0; k < noz.Count; k++)
        {
            var (rocket, f, n) = noz[k];
            if (rocket == null || !owner.TryGetValue(rocket, out int best)) continue;
            if (Boost(ctl[best]))
            {
                double3 q = (nozAt[k] - o).Transform(inv);
                BoostNoz.Add((q.Y, q.Z, ctl[best].IsActive, f));
                _thrBoost += n;
                continue;
            }
            frac[best] = Math.Max(frac[best], f);
            thrust[best] += n;
            _thrNow += n;
        }
        for (int i = 0; i < ctl.Count; i++)
        {
            EngineController c = ctl[i];
            if (Boost(c)) continue;
            double3 p = (c.Parent.PositionVehicleAsmb - o).Transform(inv);
            string id = c.TemplateId ?? "";
            bool vac = id.Contains("VAC", StringComparison.OrdinalIgnoreCase);
            Engs.Add(new Eng(p.Y, p.Z, c.IsActive, dry.Contains(c), HlsRing.IsRing(c), vac, id, c, c.IsActive ? frac[i] : 0, c.IsActive ? thrust[i] : 0));
        }
    }

    /// <summary>The Super Heavy: in the stack, or the one that has just separated if it is still near.</summary>
    private static Vehicle? BoosterOf(Vehicle v)
    {
        if (StarshipControl.IsBooster(v)) return v;
        foreach (Vehicle o in Program.VehiclesInFrame)
            if (o != v && !o.IsDisposed && o is not KittenEva && o.Parts != null && StarshipControl.IsBooster(o) && !StarshipControl.IsShipStage(o)) return o;
        return null;
    }

    /// <summary>HLS / BOOSTER over the engine picture. With the stack whole it shows the booster, what is burning; at the staging it
    /// goes to the HLS by itself; both by hand at any time (user 11-04).</summary>
    private static Vehicle? EngineViewKeys(Vehicle v)
    {
        bool stack = StarshipControl.IsBooster(v);
        if (_engStack != stack)
        {
            if (stack) _engView = 1;
            else if (_engStack == true) _engView = 0;
            _engStack = stack;
        }
        Vehicle? vb = BoosterOf(v);
        const float bw = 92, by = 62, bh = 26;
        float x1 = 16 + 470 - 10 - bw, x0 = x1 - bw - 6;
        if (Button(x0, by, bw, bh, "HLS", true, _engView == 0)) _engView = 0;
        if (Button(x1, by, bw, bh, "BOOSTER", vb != null, _engView == 1)) _engView = 1;
        if (vb == null) _engView = 0;
        return vb;
    }

    private static void BoosterEngines(Vehicle v, Vehicle vb)
    {
        ReadEngines(vb);
        Card(16, 58, 470, 420, "SUPER HEAVY  -  VIEW FROM BELOW");
        EngineViewKeys(v);
        float cx = 251, cy = 270, rad = 172;
        double s = rad / 4.60;
        Circle(cx, cy, (float)(4.50 * s), LineC, 1.5f);
        // round their own centre: a booster alone keeps the stack's frame
        double my = 0, mz = 0;
        foreach (var n in BoostNoz) { my += n.Y; mz += n.Z; }
        if (BoostNoz.Count > 0) { my /= BoostNoz.Count; mz /= BoostNoz.Count; }
        Span<int> nRing = stackalloc int[3], onRing = stackalloc int[3];
        foreach (var n in BoostNoz)
        {
            double y = n.Y - my, z = n.Z - mz, r = Math.Sqrt(y * y + z * z);
            int g = r < 1.4 ? 0 : r < 3.0 ? 1 : 2;
            nRing[g]++;
            bool burn = n.Frac > 0.01;
            if (burn) onRing[g]++;
            float ex = cx - (float)(y * s), ey = cy - (float)(z * s), er = (float)(0.50 * s);
            if (burn) Disc(ex, ey, er, new ImColor8(20, (byte)(70 + 120 * Math.Min(1, n.Frac)), 50, 255), 24);
            Circle(ex, ey, er, burn ? GreenC : n.Active ? BlueC : DarkGreyC, burn ? 2.4f : 1.4f);
        }
        TextMid(30, 464, 13, "GREY OFF   BLUE ARMED   GREEN BURNING", GreyC);
        float x0 = 502, w = 482;
        Card(x0, 58, w, 238, vb == v ? "ENGINES  -  STILL ON THE STACK" : "ENGINES  -  SEPARATED");
        string[] names = { "CENTRE", "INNER RING", "OUTER RING" };
        float y0 = 106;
        for (int k = 0; k < 3; k++)
        {
            double f = nRing[k] > 0 ? onRing[k] / (double)nRing[k] : 0;
            TextMid(x0 + 14, y0 + 13, 17, names[k], WhiteC);
            Bar(x0 + 150, y0 + 8, 190, 10, f, GreenC);
            TextMid(x0 + w - 14, y0 + 13, 18, F($"{onRing[k]} OF {nRing[k]}"), onRing[k] > 0 ? GreenC : GreyC, 1);
            y0 += 56;
        }
        Card(x0, 308, w, 170, "");
        Value(x0 + 14, 322, "THRUST NOW", Si2(_thrBoost / 1000), "kN", _thrBoost > 1 ? GreenC : WhiteC, 26);
        if (vb != v)
        {
            Value(x0 + 250, 322, "PROPELLANT", F($"{vb.PropellantMass / 1000:0.0}"), "t", WhiteC, 26);
            double rkm = (vb.GetPositionCci() - v.GetPositionCci()).Length() / 1000;
            Value(x0 + 14, 396, "RANGE", F($"{rkm:0.0}"), "km", WhiteC, 26);
        }
        ReadEngines(v);
    }

    private static void Engines()
    {
        Vehicle v = _host;
        if (_engView == 1 && BoosterOf(v) is Vehicle vb0) { BoosterEngines(v, vb0); return; }
        ReadEngines(v);
        // the aft view (from below, the door side up): x = -y, up = +z
        Card(16, 58, 470, 420, "HLS  -  VIEW FROM BELOW");
        EngineViewKeys(v);
        float cx = 251, cy = 266, rad = 168;
        double s = rad / 4.45;
        Circle(cx, cy, (float)(4.40 * s), LineC, 1.5f);
        TextMid(cx, cy - rad - 6, 13, "DOOR", GreyC, 0);
        int ringOn = 0, rapOn = 0, rapN = 0, idx = 0;
        var ring = new List<Eng>();
        foreach (var e in Engs)
        {
            if (e.Ring) { if (e.Active) ringOn++; ring.Add(e); continue; }
            rapN++;
            if (e.Active) rapOn++;
            float ex = cx - (float)(e.Y * s), ey = cy - (float)(e.Z * s);
            float er = (float)((e.Vac ? 1.15 : 0.65) * s);
            // off: grey; armed, not burning: blue ring; burning: filled, brighter the harder; dry: red
            bool burn = e.Frac > 0.01;
            ImColor8 c = !e.Active ? DarkGreyC : e.Dry ? RedC : burn ? GreenC : BlueC;
            if (burn) Disc(ex, ey, er, new ImColor8(20, (byte)(70 + 120 * Math.Min(1, e.Frac)), 50, 255), 40);
            else if (e.Active) Disc(ex, ey, er, e.Dry ? new ImColor8(80, 22, 18, 255) : new ImColor8(14, 30, 52, 255), 40);
            Circle(ex, ey, er, c, burn ? 3 : 2);
            TextMid(ex, ey - (burn ? 7 : 0), 17, (++idx).ToString(), e.Active ? WhiteC : GreyC, 0);
            if (burn) TextMid(ex, ey + 11, 12, F($"{e.Frac * 100:0}%"), WhiteC, 0);
        }
        // the landing-thruster ring: 18 nozzles in six groups of three round the hull (tools/hls/ring.py)
        var nz = HlsScreensGeo.RingNozzles;
        for (int k = 0; k < nz.Length; k++)
        {
            double a = nz[k] * Math.PI / 180;
            float x = cx - (float)(4.18 * s * Math.Cos(a)), y = cy - (float)(4.18 * s * Math.Sin(a));
            bool armedK = ring.Count == nz.Length ? ring[k].Active : ringOn > 0;
            bool burnK = ring.Count == nz.Length ? ring[k].Frac > 0.01 : ring.Exists(r => r.Frac > 0.01);
            if (burnK) Disc(x, y, 6, AmberC, 12);
            else if (armedK) Circle(x, y, 6, BlueC, 2);
            else Circle(x, y, 6, DarkGreyC, 1.2f);
        }
        TextMid(30, 446, 13, "LARGE RVAC   SMALL RSL   OUTER RING 6 x 3", GreyC);
        TextMid(30, 464, 13, "GREY OFF   BLUE ARMED   GREEN BURNING (%)   RED NO PROP", GreyC);
        // right: the engines one by one, totals, commands
        float x0 = 502, w = 482;
        bool locked = HlsRing.EnginesLocked(v);
        Card(x0, 58, w, 238, locked ? "RAPTORS  -  LOCKED, LANDED" : "RAPTORS  -  TOUCH ONE TO ARM / SAFE IT");
        if (KsaBridge.OnGround(v) && Critical(x0 + w - 150, 62, 140, 26, locked ? "MANUAL" : "LOCK", "englock"))
        {
            HlsRing.SetEnginesUnlocked(v, locked);
            Toast(locked ? "Engines unlocked: arming a Raptor can lift off" : "Engines locked while landed");
        }
        idx = 0;
        foreach (var e in Engs)
        {
            if (e.Ring) continue;
            float yy = 110 + idx * 30;
            if (yy > 280) break;
            TextMid(x0 + 14, yy, 17, $"{idx + 1}", GreyC);
            TextMid(x0 + 44, yy, 17, e.Vac ? "RAPTOR VAC" : "RAPTOR SL", WhiteC);
            bool burn = e.Frac > 0.01;
            // its throttle now, as a bar, and its state
            float tb = x0 + 190, tw = 150;
            Fill(tb, yy - 5, tw, 10, Card2C);
            if (burn) Fill(tb, yy - 5, (float)(tw * Math.Min(1, e.Frac)), 10, GreenC);
            TextMid(tb + tw + 8, yy, 14, burn ? F($"{e.Frac * 100:0}%") : "", WhiteC);
            // its state, and touching it (twice: confirm) arms or safes this one engine
            string st = !e.Active ? "OFF" : e.Dry ? "NO PROP" : burn ? "BURNING" : "ARMED";
            ImColor8 sc = !e.Active ? DarkGreyC : e.Dry ? RedC : burn ? GreenC : BlueC;
            float cbx = x0 + w - 112;
            int n1 = idx + 1;
            if (Critical(cbx, yy - 13, 98, 26, st, "eng" + n1, !locked))
            {
                bool on = !e.C.IsActive;
                try { e.C.SetIsActive(v, on); } catch (Exception ex) { Log.Debug($"HLS screens engine: {ex.Message}"); }
                Toast($"Raptor {n1} {(on ? "armed" : "safed")}");
                Log.Info($"HLS screens: Raptor {n1} ({e.Id}) {(on ? "armed" : "safed")} from the screen");
            }
            Frame(cbx, yy - 13, 98, 26, sc, burn ? 2 : 1.2f);
            idx++;
        }
        var (thr, flow) = KsaBridge.EnginePerformance(v, 1.0, v.PhysicsEnvironment.AtmosphericPressure);
        Card(x0, 308, w, 76, "");
        bool ringBurn = ring.Exists(r => r.Frac > 0.01);
        // with the booster attached 'avail' and Isp would be the stack's, not these engines'
        bool stacked = StarshipControl.IsBooster(v);
        Value(x0 + 14, 318, stacked ? "THRUST NOW" : "THRUST NOW / AVAIL", stacked ? Si2(_thrNow / 1000) : $"{Si2(_thrNow / 1000)} / {Si2(thr / 1000)}", "kN", _thrNow > 1 ? GreenC : WhiteC, 22);
        Value(x0 + 250, 318, "ISP", flow > 0 && !stacked ? F($"{thr / (flow * 9.80665):0}") : "-", "s", WhiteC, 22);
        Value(x0 + 340, 318, "RING", HlsRing.IsAllowed(v) ? (ringBurn ? "FIRING" : "ARMED") : "SAFE", "", ringBurn ? AmberC : HlsRing.IsAllowed(v) ? BlueC : WhiteC, 22);
        float by = 396, bw = (w - 10) / 2;
        if (Critical(x0, by, bw, 38, HlsRing.IsAllowed(v) ? "SAFE RING" : "ARM RING", "ring", !locked))
        {
            HlsRing.SetAllowed(v, !HlsRing.IsAllowed(v));
            Toast(HlsRing.IsAllowed(v) ? "Landing ring armed" : "Landing ring safed");
        }
        if (Critical(x0 + bw + 10, by, bw, 38, "ALL ENGINES OFF", "alloff")) Toast($"{KsaBridge.ShutdownEngines(v)} engines shut down");
        if (Critical(x0, by + 44, bw, 38, "ARM SEA LEVEL", "sl", !locked)) Toast($"{KsaBridge.SetSeaLevelEngines(v, true)} sea-level Raptors armed");
        if (Critical(x0 + bw + 10, by + 44, bw, 38, "ARM VACUUM", "vac", !locked)) Toast($"{KsaBridge.SetVacuumEngines(v, true)} vacuum Raptors armed");
    }

    private static string Si2(double x) => Math.Abs(x) >= 1e4 ? F($"{x / 1000:0.00}k") : F($"{x:0}");

    // ------------------------------------------------------------------ PROP

    /// <summary>This HLS's own tanks: docked, the merged vehicle holds the other ship's too (the page read both, user 11-04).</summary>
    private static Tank[] OwnTanks(Vehicle v) =>
        PropTransfer.Sides(v, out Tank[] active, out _, out _) ? active : v.Parts.Own<Tank>().ToArray();

    private static double OwnPropellant(Vehicle v) =>
        PropTransfer.Sides(v, out Tank[] active, out _, out _) ? PropTransfer.Mass(v, active) : v.PropellantMass;

    private static void Prop()
    {
        Vehicle v = _host;
        var mass = new SortedDictionary<string, (double m, double c)>();
        try
        {
            var st = v.Parts.Moles.States;
            foreach (Tank t in OwnTanks(v))
                foreach (Mole m in t.Moles)
                {
                    if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= st.Length) continue;
                    string k = m.SubstancePhase.Name;
                    mass.TryGetValue(k, out var e);
                    mass[k] = (e.m + st[m.StatesIdx].Mass, e.c + m.GetStoredMass(m.ContainerVolume));
                }
        }
        catch { }
        Card(16, 58, 420, 420, "MAIN TANKS");
        float tx = 50;
        double ox = 0, fu = 0;
        foreach (var (k, e) in mass)
        {
            if (tx > 330) break;
            bool lox = k.Contains("Oxygen");
            if (lox) ox = e.m; else if (k.Contains("Methane")) fu = e.m;
            double f = e.c > 0 ? Math.Clamp(e.m / e.c, 0, 1) : 0;
            float y0 = 128, y1 = 420, w = 130;
            Frame(tx, y0, w, y1 - y0, LineC, 1.2f);
            float lvl = y1 - (float)((y1 - y0) * f);
            Fill(tx + 3, lvl, w - 6, y1 - lvl - 3, lox ? LoxDC : Ch4DC);
            Line(tx + 3, lvl, tx + w - 3, lvl, lox ? LoxC : Ch4C, 2.5f);
            for (int q = 1; q < 4; q++) Line(tx, y1 - (y1 - y0) * q / 4f, tx + 8, y1 - (y1 - y0) * q / 4f, LineC, 1);
            string name = lox ? "LOX" : k.Contains("Methane") ? "CH4" : (k.Length > 8 ? k[..8] : k).ToUpperInvariant();
            TextMid(tx + w / 2, 110, 17, name, WhiteC, 0);
            // the reading clear of the level line: in the middle unless the line runs through it, then above or below it
            float mid = (y0 + y1) / 2;
            if (Math.Abs(lvl - mid) < 40) mid = lvl - y0 > y1 - lvl ? lvl - 42 : lvl + 42;
            TextMid(tx + w / 2, mid - 10, 32, F($"{f * 100:0}"), WhiteC, 0);
            TextMid(tx + w / 2, mid + 18, 14, "PERCENT", GreyC, 0);
            TextMid(tx + w / 2, y1 + 18, 17, F($"{e.m / 1000:0.0} t"), GreyC, 0);
            tx += w + 60;
        }
        var (thr, flow) = KsaBridge.EnginePerformance(v, 1.0, v.PhysicsEnvironment.AtmosphericPressure);
        double ve = flow > 0 ? thr / flow : 0;
        double m0 = v.TotalMass, mp = OwnPropellant(v);
        double dv = ve > 0 && m0 > mp ? ve * Math.Log(m0 / (m0 - mp)) : 0;
        float x0 = 452, w2 = 532;
        Card(x0, 58, w2, 202, "MASS");
        Value(x0 + 14, 102, "TOTAL", F($"{m0 / 1000:0.0}"), "t", WhiteC);
        Value(x0 + 190, 102, "PROPELLANT", F($"{mp / 1000:0.0}"), "t", WhiteC);
        Value(x0 + 366, 102, PropTransfer.Sides(v, out _, out _, out _) ? "REST OF STACK" : "DRY + CARGO", F($"{(m0 - mp) / 1000:0.0}"), "t", WhiteC);
        Value(x0 + 14, 176, "MIXTURE O/F", fu > 0 ? F($"{ox / fu:0.00}") : "-", "", WhiteC);
        Value(x0 + 190, 176, "EXHAUST VEL", ve > 0 ? F($"{ve:0}") : "-", "m/s", WhiteC);
        Value(x0 + 366, 176, "BURN TIME", flow > 0 ? Dur(mp / flow) : "-", "", WhiteC);
        // delta-v against the lunar budget (low lunar orbit to the surface ~1.9 km/s, and back up ~1.9 km/s)
        Card(x0, 272, w2, 206, "DELTA-V  (ENGINES ARMED)");
        var (dvs, dvu) = dv < 1e5 ? (F($"{dv:0}"), "M/S") : (F($"{dv / 1000:0.0}"), "KM/S");
        Text(x0 + w2 - 50, 318, 40, dvs, WhiteC, 1);
        Text(x0 + w2 - 14, 336, 16, dvu, GreyC, 1);
        float bx = x0 + 14, bw = w2 - 28;
        double full = NiceStep(Math.Max(4000, double.IsFinite(dv) ? dv * 1.05 : 4000));
        Bar(bx, 392, bw, 14, dv / full, WhiteC);
        foreach (var (val, lbl) in new[] { (1900.0, "ASCENT TO LLO"), (3800.0, "LANDING + ASCENT") })
        {
            float xx = bx + (float)(bw * val / full);
            Line(xx, 386, xx, 412, dv >= val ? GreenC : AmberC, 2);
            Label(xx, 428, 13, lbl, dv >= val ? GreenC : AmberC, 0, bx, bx + bw, rows: 2);
        }
    }

    // ------------------------------------------------------------------ ELEVATOR & AIRLOCK

    private static void Elevator()
    {
        Vehicle v = _host;
        bool stowed = HlsElevator.Stowed(v), moving = HlsElevator.Moving(v);
        double hg = HlsElevator.HeightAboveGround(v), down = HlsElevator.Down(v);
        double outF = Math.Clamp(HlsElevator.Time(v) / Math.Max(HlsElevator.DeployTime, 1e-3), 0, 1);
        Card(16, 58, 470, 420, "CREW ELEVATOR");
        TextMid(30, 112, 21, Fit(HlsElevator.Status(v).ToUpperInvariant(), 21, 440), moving ? AmberC : WhiteC);
        ElevatorSide(v, stowed, hg, down, outF);
        var (hgS, hgU) = double.IsNaN(hg) ? ("-", "") : Len(hg);
        Value(330, 150, "CAGE ABOVE GROUND", hgS, hgU, WhiteC, 26);
        Value(330, 220, "CABLE PAID OUT", F($"{down:0.0}"), "m", WhiteC, 26);
        Value(330, 290, "BOOM", F($"{outF * 100:0}"), "% OUT", outF > 0.99 ? WhiteC : outF > 0.01 ? AmberC : GreyC, 26);
        Value(330, 360, "CREW ON CAGE", HlsElevator.KittensOnCage(v).ToString(), "", WhiteC, 26);
        // commands
        float x0 = 502, w = 482, bw = (w - 48) / 3, bh = 44;
        Card(x0, 58, w, 168, "ELEVATOR COMMANDS");
        bool atLock = HlsElevator.Time(v) >= HlsElevator.DeployTime - 0.05;
        float c0 = x0 + 14, c1 = c0 + bw + 10, c2 = c1 + bw + 10;
        if (Critical(c0, 102, bw, bh, "DEPLOY", "deploy", stowed && !moving)) Toast(Or(HlsElevator.Deploy(v), "Airlock cycling, then the booms go out"));
        if (Button(c1, 102, bw, bh, "LOWER", atLock && !moving)) Toast(Or(HlsElevator.Lower(v), "Lowering"));
        if (Button(c2, 102, bw, bh, "RAISE", HlsElevator.Down(v) > 0.05 && !moving)) Toast(Or(HlsElevator.Raise(v), "Raising"));
        if (Critical(c0, 158, bw, bh, "STOW", "stow", !stowed)) Toast(Or(HlsElevator.Stow(v), "Stowing"));
        if (Button(c1, 158, bw, bh, "STOP", moving)) { HlsElevator.Stop(v); Toast("Stopped"); }
        bool gin = HlsElevator.Commanded(v, HlsElevator.GateIn), gout = HlsElevator.Commanded(v, HlsElevator.GateOut);
        float gw = (bw - 6) / 2;
        if (Button(c2, 158, gw, bh, "GATE IN", !stowed, gin)) Toast(Or(HlsElevator.SetGate(v, HlsElevator.GateIn, !gin), gin ? "Hull gate closing" : "Hull gate opening"));
        if (Button(c2 + gw + 6, 158, gw, bh, "GATE OUT", !stowed, gout)) Toast(Or(HlsElevator.SetGate(v, HlsElevator.GateOut, !gout), gout ? "Outer gate closing" : "Outer gate opening"));
        // the airlock
        Card(x0, 238, w, 240, "AIRLOCK");
        double p = HlsAirlock.Pressure(v), ho = HlsAirlock.HatchOpeningCached(v);
        float gx = x0 + 88, gy = 370;
        Band(gx, gy, 62, 70, -135, 135, Card2C);
        Band(gx, gy, 62, 70, -135, -135 + 270 * (float)Math.Clamp(p / HlsAirlock.Cabin, 0, 1), p > 100 ? WhiteC : AmberC);
        TextMid(gx, gy - 6, 30, F($"{p:0.0}"), WhiteC, 0);
        TextMid(gx, gy + 24, 14, "KPA", GreyC, 0);
        float rx = x0 + 180, rw = w - 194;
        Row(rx, 280, rw, "INNER HATCH", ho > 0.999 ? "OPEN" : ho < 0.001 ? "CLOSED" : F($"{ho * 100:0}%"), ho > 0.999 || ho < 0.001 ? WhiteC : AmberC);
        Row(rx, 312, rw, "OUTER DOOR", stowed ? "CLOSED" : "OPEN", stowed ? WhiteC : AmberC);
        string last = HlsAirlock.LastMessage(v);
        if (last != "") TextMid(rx, 358, 14, Fit(last, 14, rw), GreyC);
        float cbw = (rw - 10) / 2;
        if (Button(rx, 376, rw, 40, ho > 0.5 ? "CLOSE HATCH" : "OPEN HATCH")) Toast(HlsAirlock.ToggleHatch(v));
        if (Critical(rx, 424, cbw, 40, "CYCLE OUT", "cycout")) Toast(HlsAirlock.CycleOut(v, deployAfter: true));
        if (Button(rx + cbw + 10, 424, cbw, 40, "CYCLE IN")) Toast(HlsAirlock.CycleIn(v));
    }

    private static string Or(string why, string ok) => string.IsNullOrEmpty(why) ? ok : why;

    // the elevator's real geometry (tools/hls/elevator.py): cage, boom, airlock, hull, all in m (h over the base, z out
    // through the door)
    private const double CageW = 1.50, CageH = 1.91, CageZ0 = 2.30, Travel = 2.65, FloorH = 35.07;
    private const double BoomH0 = 37.28, BoomH1 = 37.43, BoomZ0 = 1.38, BoomZ1 = 4.15, SheaveIn = 0.10;
    private const double LockH0 = 34.98, LockH1 = 37.70, HullR = 4.40, GroundDefault = -3.3;

    /// <summary>The elevator side on, to scale (one metre the same both ways): the hull cut above the airlock, its legs on
    /// the ground, the airlock door, the telescopic boom out over the side, the cage hanging centred under its two
    /// sheaves on its cables, and the drop to the ground dimensioned.</summary>
    private static void ElevatorSide(Vehicle v, bool stowed, double hg, double down, double outF)
    {
        // every input checked before it sets the scale: one wild value (a hidden cage's -4960 m, 10-31) turned the scale
        // negative and the ship and the cage went off the picture
        if (!double.IsFinite(down) || down < 0) down = 0;
        down = Math.Min(down, 60);
        double floorH = FloorH - down;
        if (!double.IsFinite(hg) || (hg < -1 && down > 0.05)) hg = double.NaN;      // a cage under the ground: not real
        double groundH = double.IsNaN(hg) ? Math.Min(GroundDefault, floorH) : floorH - hg;
        // in flight or in orbit the ground is far below: the ship stays to scale, the ground drawn off the scale
        double trueDrop = GroundDefault - groundH;
        bool far = trueDrop > 3;
        if (far) groundH = GroundDefault - 3;
        double topH = 39.6, botH = Math.Min(groundH, floorH) - 0.8;
        float y0 = 138, y1 = 470, x0 = 40, x1 = 316;
        double s = (y1 - y0) / (topH - botH);
        double zc = -HullR + (x1 - x0) / s * 0.30;            // hull centre placed so the cage's way out fits
        float X(double z) => x0 + (float)((z - zc + HullR) * s);
        float Y(double h) => y1 - (float)((h - botH) * s);
        // ground
        Fill(x0 - 10, Y(groundH), x1 - x0 + 20, y1 - Y(groundH), GroundC);
        Line(x0 - 10, Y(groundH), x1 + 10, Y(groundH), LineC, 1.2f);
        // hull: barrel from the engine skirt (h 0) to the cut, the legs splayed to the ground
        float hl = X(-HullR), hr = X(HullR);
        float hb = Y(Math.Max(0, botH)), ht = Y(topH);
        Fill(hl, ht, hr - hl, hb - ht, Card2C);
        Line(hl, ht, hl, hb, LineC, 1.5f); Line(hr, ht, hr, hb, LineC, 1.5f);
        Line(hl, hb, hr, hb, LineC, 1.5f);
        for (float xx = hl; xx < hr; xx += 8) Line(xx, ht, xx + 6, ht - 4, RuleC, 1);      // the break line at the cut
        if (botH < 0)
        {
            Line(X(-HullR + 0.6), Y(0), X(-HullR - 1.6), Y(groundH), LineC, 2);
            Line(X(HullR - 0.6), Y(0), X(HullR + 1.6), Y(groundH), LineC, 2);
        }
        if (far)
        {
            // a break across the drop and the real distance
            float yb = Y(GroundDefault - 1.5f);
            for (float xx = x0 - 10; xx < x1 + 10; xx += 10) Line(xx, yb - 3, xx + 5, yb + 3, GreyC, 1.2f);
            TextMid((x0 + x1) / 2, Y(groundH) - 14, 13, $"GROUND {Dist(trueDrop + 3.3)} BELOW", GreyC, 0);
        }
        // the airlock in the hull and its outer door (open when the cage is out)
        Fill(X(HullR - 3.09), Y(LockH1), (float)(3.09 * s), (float)((LockH1 - LockH0) * s), BgC);
        Frame(X(HullR - 3.09), Y(LockH1), (float)(3.09 * s), (float)((LockH1 - LockH0) * s), RuleC, 1);
        Line(hr, Y(LockH1), hr, Y(LockH0), stowed ? LineC : AmberC, 3);
        // the boom: the fixed sleeve, its stages out by the deployment
        double tip = BoomZ1 + Travel * outF;
        Fill(X(BoomZ0), Y(BoomH1), (float)((tip - BoomZ0) * s), Math.Max(2, (float)((BoomH1 - BoomH0) * s)), WhiteC);
        // the cage: out with the boom, down by the cable paid out
        double cz0 = CageZ0 + Travel * outF, cz1 = cz0 + CageW;
        float cl = X(cz0), cr = X(cz1), ctop = Y(floorH + CageH), cbot = Y(floorH);
        // cables from the sheaves at the boom's tip down to the cage's top
        foreach (double cz in new[] { cz0 + SheaveIn, cz1 - SheaveIn })
        {
            Line(X(cz), Y(BoomH0), X(cz), ctop, GreyC, 1);
            Disc(X(cz), Y(BoomH0), Math.Max(2, (float)(0.08 * s)), WhiteC, 10);
        }
        Fill(cl, ctop, cr - cl, cbot - ctop, new ImColor8(30, 60, 92, 255));
        Frame(cl, ctop, cr - cl, cbot - ctop, BlueC, 1.5f);
        Fill(cl, cbot - 2, cr - cl, 2, WhiteC);
        // the drop, dimensioned
        if (!double.IsNaN(hg) && hg > 0.3)
        {
            float dx = cr + 14, a = cbot + 2, b = Y(groundH) - 2;
            Line(dx, a, dx, b, GreyC, 1);
            Line(dx - 5, a, dx + 5, a, GreyC, 1); Line(dx - 5, b, dx + 5, b, GreyC, 1);
            if (b - a > 30) TextMid(dx + 8, (a + b) / 2, 15, Dist(hg), WhiteC);
        }
        TextMid(hl + 6, ht + 16, 13, "HULL", GreyC);
        TextMid(X(HullR - 1.5), Y(LockH0) + 12, 12, "AIRLOCK", GreyC, 0);
        // a scale bar
        float sb = (float)(5 * s);
        Line(x0, y1 - 10, x0 + sb, y1 - 10, WhiteC, 1.5f);
        TextMid(x0 + sb + 6, y1 - 10, 12, "5 M", GreyC);
    }

    // ------------------------------------------------------------------ SYSTEMS

    private static void Systems()
    {
        Vehicle v = _host;
        // caution and warning: every active message, warnings first
        Card(16, 58, 520, 420, "CAUTION & WARNING");
        var cw = Alerts(v);
        float y = 112;
        if (cw.Count == 0) TextMid(30, y, 18, "NO ACTIVE MESSAGES", GreyC);
        foreach (var a in cw)
        {
            if (y > 450) break;
            ImColor8 c = a.Level == 2 ? RedC : a.Level == 1 ? AmberC : GreyC;
            Fill(30, y - 12, 4, 24, c);
            TextMid(44, y, 14, a.Level == 2 ? "WARN" : a.Level == 1 ? "CAUT" : "ADV", c);
            TextMid(104, y, 17, Fit(a.Text, 17, 410), a.Level > 0 ? WhiteC : GreyC);
            y += 36;
        }
        // vehicle configuration with its commands
        float x0 = 552, w = 432, rw = w - 28;
        Card(x0, 58, w, 420, "VEHICLE CONFIGURATION");
        float ry = 98;
        if (HlsSolar.Has(v))
        {
            var (fr, moving) = HlsSolar.State(v);
            Row(x0 + 14, ry, rw, "SOLAR ARRAYS", HlsSolar.Text(v).ToUpperInvariant(), moving ? AmberC : WhiteC);
            Bar(x0 + 14, ry + 30, rw, 4, fr, WhiteC);
            float bw = (rw - 10) / 2;
            bool arraysOut = HlsSolar.GoalOut(v), arraysFlat = HlsSolar.Horizontal(v);
            if (!arraysOut)
            {
                if (Button(x0 + 14, ry + 42, bw, 40, "DEPLOY VERTICAL", true)) Toast(Or(HlsSolar.Deploy(v, false, "screen"), "Arrays deploying"));
                if (Button(x0 + 24 + bw, ry + 42, bw, 40, "DEPLOY HORIZONTAL", true)) Toast(Or(HlsSolar.Deploy(v, true, "screen"), "Arrays deploying"));
            }
            else
            {
                if (Button(x0 + 14, ry + 42, bw, 40, arraysFlat ? "TO VERTICAL" : "TO HORIZONTAL", true)) Toast(Or(HlsSolar.Deploy(v, !arraysFlat, "screen"), "Arrays moving"));
                if (Button(x0 + 24 + bw, ry + 42, bw, 40, "RETRACT", true)) { HlsSolar.Retract(v, "screen"); Toast("Arrays retracting"); }
            }
            ry += 100;
        }
        bool rcs = v.FlightComputer.RCSMode == FlightComputerRCSMode.Enabled;
        Row(x0 + 14, ry, rw, "REACTION CONTROL", rcs ? "ENABLED" : "DISABLED", rcs ? WhiteC : AmberC);
        if (Critical(x0 + 14, ry + 32, rw, 40, rcs ? "DISABLE RCS" : "ENABLE RCS", "rcs"))
        {
            v.FlightComputer.RCSMode = rcs ? FlightComputerRCSMode.Disabled : FlightComputerRCSMode.Enabled;
            Toast(rcs ? "RCS disabled" : "RCS enabled");
        }
        ry += 90;
        Row(x0 + 14, ry, rw, "LANDING RING", HlsRing.IsAllowed(v) ? "ARMED" : "SAFE", HlsRing.IsAllowed(v) ? AmberC : WhiteC);
        string legs = LandingLegs.State(v);
        bool legsOut = legs is "EXTENDED" or "EXTENDING";
        Row(x0 + 14, ry + 32, rw - 122, "LANDING LEGS", legs == "" ? "NONE" : KsaBridge.OnGround(v) && legsOut ? "LOADED" : legs, legs is "EXTENDING" or "RETRACTING" ? AmberC : WhiteC);
        if (legs != "" && Button(x0 + 14 + rw - 112, ry + 30, 112, 30, legsOut ? "RETRACT" : "EXTEND"))
        {
            if (legsOut) Toast(Or(LandingLegs.Retract(v), "Legs coming in"));
            else { LandingLegs.Deploy(v); Toast("Legs going out"); }
        }
        Row(x0 + 14, ry + 64, rw, "INNER HATCH", HlsAirlock.HatchOpeningCached(v) > 0.999 ? "OPEN" : "CLOSED", WhiteC);
        if (Toward(v, false) is var (_, er))
            Row(x0 + 14, ry + 96, rw, "EARTH LIGHT TIME", F($"{er / 299792458.0:0.00}"), WhiteC, "s");
    }

    // ------------------------------------------------------------------ CREW

    private static void Crew()
    {
        Vehicle v = _host;
        // the decks in section (h over the base, across the nose: the door side right)
        Card(16, 58, 470, 420, "CREW LOCATION  -  SECTION");
        float sx = 251, sy0 = 462, sy1 = 108;
        double h0 = 34.6, h1 = 45.0;
        float S(double h) => sy0 - (float)((h - h0) / (h1 - h0) * (sy0 - sy1));
        float k = (sy0 - sy1) / (float)(h1 - h0);
        for (int side = -1; side <= 1; side += 2)
        {
            int n = 0;
            for (double h = h0; h <= h1 + 1e-6; h += 0.4)
            {
                double rr = h < 39.5 ? 4.4 : 4.4 * Math.Sqrt(Math.Max(0, 1 - Math.Pow((h - 39.5) / 13.5, 2)));
                VPts[n++] = new float2((float)(sx + side * rr * k), S(h));
            }
            PolyV(new ReadOnlySpan<float2>(VPts, 0, n), LineC, 1.5f);
        }
        foreach (var (h, name) in new[] { (34.98, "AIRLOCK DECK"), (37.80, "MAIN LEVEL"), (39.05, "FLIGHT DECK") })
        {
            Line(sx - 4.3f * k, S(h), sx + 4.3f * k, S(h), RuleC, 2);
            TextMid(sx - 4.3f * k + 8, S(h) - 12, 13, name, GreyC);
        }
        int seat = 0, seated = 0;
        foreach (IVASeat s in v.Crew)
        {
            if (seat >= 4) break;
            bool sat = s.Renderable != null;
            if (sat) seated++;
            float xx = sx + (2.6f + seat * 0.3f) * k, yy = S(39.05 + 0.45);
            Fill(xx - 5, yy - 7, 10, 14, sat ? WhiteC : DarkGreyC);
            seat++;
        }
        float x0 = 502, w = 482, ly = 112;
        Card(x0, 58, w, 268, "CREW");
        int listed = 0, aboard = seated;
        try
        {
            foreach (Vehicle o in Program.VehiclesInFrame)
            {
                if (o is not KittenEva ke) continue;
                if (HlsDecks.NoseLocal(v, ke) is not var (h, y, z)) continue;
                double d = (ke.Orbit.StateVectors.PositionCci - v.Orbit.StateVectors.PositionCci).Length();
                if (d > 2000) continue;
                bool inside = HlsDecks.Inside(h, y, z) || HlsDecks.InChamberOf(v, ke);
                if (inside)
                {
                    aboard++;
                    float px = sx + (float)(z * k), py = S(h);
                    Disc(px, py, 6, BlueC, 12);
                    Label(px + 10, py - 12, 13, ke.Id.ToUpperInvariant(), WhiteC);
                }
                if (listed < 6)
                {
                    string where = !inside ? F($"OUTSIDE  {d:0} M") : h < 37.7 ? "AIRLOCK DECK" : h < 39.0 ? "MAIN LEVEL" : "FLIGHT DECK";
                    TextMid(x0 + 14, ly, 18, Fit(ke.Id.ToUpperInvariant(), 18, 150), WhiteC);
                    TextMid(x0 + 170, ly, 16, where, GreyC);
                    Chip(x0 + w - 14, ly - 12, HlsHelmet.HasHelmet(ke) ? "HELMET" : "NO HELMET", HlsHelmet.HasHelmet(ke) ? BlueC : DarkGreyC, 1);
                    ly += 34;
                    listed++;
                }
            }
        }
        catch { }
        if (listed == 0) TextMid(x0 + 14, ly, 17, "ALL CREW SEATED", GreyC);
        TextMid(x0 + w - 14, 70, 14, F($"{seated} SEATED   {aboard} ABOARD"), GreyC, 1);
        // pressures the vehicle holds (cabin by the life-support loop, the airlock by its cycle)
        Card(x0, 338, w, 140, "PRESSURE");
        Value(x0 + 14, 382, "CABIN", "101.3", "kPa", WhiteC);
        double p = HlsAirlock.Pressure(v);
        Value(x0 + 180, 382, "AIRLOCK", F($"{p:0.0}"), "kPa", p > 100 ? WhiteC : AmberC);
        Value(x0 + 346, 382, "DELTA P", F($"{101.3 - p:0.0}"), "kPa", WhiteC);
    }

    // ------------------------------------------------------------------ TRENDS

    private static void Trends()
    {
        Chart(16, 58, 476, 204, AltT[^1] > OrbitAbove ? "ALTITUDE" : "RADAR ALTITUDE", "m", AltT, WhiteC, false);
        Chart(508, 58, 476, 204, "VERTICAL SPEED", "m/s", VsT, WhiteC, true);
        Chart(16, 274, 476, 204, "GROUND SPEED", "m/s", HsT, WhiteC, false);
        Chart(508, 274, 476, 204, "PROPELLANT", "t", PropT, LoxC, false);
    }

    private static void Chart(float x, float y, float w, float h, string name, string unit, float[] a, ImColor8 c, bool signed)
    {
        Card(x, y, w, h, name);
        float cx0 = x + 14, cw = w - 76, cy0 = y + 48, ch = h - 78;
        int n0 = TraceN - _traceN;
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = n0; i < TraceN; i++) { lo = Math.Min(lo, a[i]); hi = Math.Max(hi, a[i]); }
        if (_traceN == 0) { lo = 0; hi = 1; }
        // a round scale whatever the size (metres on the ground, thousands of km out): 0 or symmetric, a 1-2-2.5-5 top
        if (signed) { float m = (float)NiceStep(Math.Max(Math.Max(Math.Abs(lo), Math.Abs(hi)), 1)); lo = -m; hi = m; }
        else
        {
            if (lo < 0) lo = -(float)NiceStep(-lo); else lo = 0;
            hi = (float)NiceStep(Math.Max(hi * 1.05, 1));
            if (hi <= lo) hi = lo + 1;
        }
        float Y(float val) => cy0 + ch - ch * (val - lo) / (hi - lo);
        for (int q = 0; q <= 2; q++)
        {
            float val = lo + (hi - lo) * q / 2;
            Line(cx0, Y(val), cx0 + cw, Y(val), Card2C, 1);
            TextMid(cx0 + cw + 8, Y(val), 13, Big(val), GreyC);
        }
        if (_traceN > 1)
        {
            Span<float2> sp = stackalloc float2[_traceN];
            for (int i = 0; i < _traceN; i++)
            {
                int ii = TraceN - _traceN + i;
                sp[i] = new float2(cx0 + cw * ii / (float)(TraceN - 1), Y(a[ii]));
            }
            PolyV(sp, c, 2f);
        }
        string now = _traceN > 0 ? Big(a[^1]) : "-";
        TextMid(x + w - 14, y + 21, 15, unit, GreyC, 1);
        TextMid(x + w - 20 - Measure(unit, 15), y + 20, 20, now, WhiteC, 1);
        TextMid(cx0, y + h - 14, 13, "-120 S", GreyC);
        TextMid(cx0 + cw, y + h - 14, 13, "NOW", GreyC, 1);
    }
}
