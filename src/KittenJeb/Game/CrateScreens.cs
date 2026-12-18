using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using G = KittenJeb.Game.OptimusCrateGeo;

namespace KittenJeb.Game;

/// <summary>
/// The Optimus crate's screens (user 11-06: "pantallas funcionales"): outside, the touch screen by each door (the crate's state and its buttons, they work with a click
/// on the glass); inside, the big screen over each door (the 14 Optimus: name, battery, temperature, what each does; pressure, gas, power). Drawn as the HLS's are: a
/// virtual canvas mapped onto the glass in perspective (homography), DIN glyphs as textured quads. Only from the side they face, within reach.
/// </summary>
internal static class CrateScreens
{
    private const double SeeM = 30;

    private sealed class Glass
    {
        public bool Inside, IsPanel;
        public int Sy;
        public double3 C, R, U;      // centre, right, up (crate frame, Blender's: X across, Y along, Z up)
        public double Wm, Hm;
        public float VW, VH;
    }

    private static readonly Glass[] Glasses = Make();

    private static Glass[] Make()
    {
        double hl = G.L / 2, zf = G.ZF;
        var list = new Glass[4];
        int i = 0;
        foreach (int sy in new[] { 1, -1 })
        {
            // outside, by the door on the free side: tools/hls/blender/optimus_crate.py outside() (screen 0.44 x 0.30, its face 0.028 out)
            list[i++] = new Glass { Inside = false, Sy = sy, C = new double3(sy * 0.84, sy * (hl + 0.031), zf + 1.55), R = new double3(-sy, 0, 0), U = new double3(0, 0, 1), Wm = 0.44, Hm = 0.30, VW = 440, VH = 300 };
            // inside, over the door: inside() (1.12 x 0.40)
            double hin = hl - G.Wall;
            list[i++] = new Glass { Inside = true, Sy = sy, C = new double3(0, sy * (hin - 0.045), zf + 1.8 + 0.38), R = new double3(sy, 0, 0), U = new double3(0, 0, 1), Wm = 1.12, Hm = 0.40, VW = 1120, VH = 400 };
        }
        // the four control panels (tools/hls/blender/optimus_crate.py panel(): 0.36 x 0.52 m, 1 virtual px = 1 mm): their little display, LEDs and buttons
        var all = new System.Collections.Generic.List<Glass>(list);
        for (int k = 0; k < G.CPanels.Length; k++)
        {
            var (c, sg) = G.CPanels[k];
            all.Add(new Glass { IsPanel = true, Inside = k % 2 == 1, Sy = sg, C = c + new double3(0, sg * (G.CPanelFace + 0.0125), 0), R = new double3(-sg, 0, 0), U = new double3(0, 0, 1),
                                Wm = G.CPanelW, Hm = G.CPanelH, VW = (float)(G.CPanelW * 1000), VH = (float)(G.CPanelH * 1000) });
        }
        return all.ToArray();
    }

    // ------------------------------------------------------------------ drawing state (one glass at a time)
    private static ImDrawListPtr _dl;
    private static ImFontPtr _font;
    private static ImTextureRef _tex;
    private static readonly double[] _h = new double[9], _hi = new double[9];
    private static float _pxPerV;
    private static readonly float[] Bakes = { 10, 13, 16, 20, 26, 34, 44 };

    private static readonly ImColor8 BgC = new(6, 7, 9, 255), CardC = new(17, 19, 23, 255), RuleC = new(46, 50, 57, 255), WhiteC = new(240, 242, 245, 255),
        GreyC = new(140, 146, 156, 255), BlueC = new(61, 160, 255, 255), GreenC = new(64, 214, 120, 255), AmberC = new(255, 184, 48, 255), RedC = new(255, 72, 62, 255),
        HoverC = new(40, 46, 56, 255);

    private static float2 P(double x, double y)
    {
        double w = _h[6] * x + _h[7] * y + 1;
        return new float2((float)((_h[0] * x + _h[1] * y + _h[2]) / w), (float)((_h[3] * x + _h[4] * y + _h[5]) / w));
    }

    private static void Fill(float x, float y, float w, float h, ImColor8 c) => _dl.AddQuadFilled(P(x, y), P(x + w, y), P(x + w, y + h), P(x, y + h), c);

    private static void Text(float x, float y, float size, string s, ImColor8 c, int align = -1)
    {
        if (string.IsNullOrEmpty(s) || size * _pxPerV < 3.5f) return;
        float px = size * _pxPerV, bake = Bakes[^1];
        foreach (float b in Bakes) if (b >= px) { bake = b; break; }
        ImFontBakedPtr fb = _font.GetFontBaked(bake);
        float k = size / bake, w = 0;
        foreach (char ch in s) w += fb.GetCharAdvance(ch);
        float pen = align < 0 ? x : align == 0 ? x - w * k / 2 : x - w * k;
        foreach (char ch in s)
        {
            ImFontGlyphPtr g = fb.FindGlyph(ch);
            if (g.IsNull()) { pen += fb.GetCharAdvance(ch) * k; continue; }
            if (g.Visible != 0)
            {
                float x0 = pen + g.X0 * k, x1 = pen + g.X1 * k, y0 = y + g.Y0 * k, y1 = y + g.Y1 * k;
                _dl.AddImageQuad(_tex, P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1), new float2(g.U0, g.V0), new float2(g.U1, g.V0), new float2(g.U1, g.V1), new float2(g.U0, g.V1), c);
            }
            pen += g.AdvanceX * k;
        }
    }

    private static bool Homography(ReadOnlySpan<double> s, ReadOnlySpan<double> d, double[] h)
    {
        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double x = s[2 * i], y = s[2 * i + 1], u = d[2 * i], v = d[2 * i + 1];
            double[] r1 = { x, y, 1, 0, 0, 0, -u * x, -u * y, u }, r2 = { 0, 0, 0, x, y, 1, -v * x, -v * y, v };
            for (int j = 0; j < 9; j++) { a[2 * i, j] = r1[j]; a[2 * i + 1, j] = r2[j]; }
        }
        for (int c = 0; c < 8; c++)
        {
            int p = c;
            for (int r = c + 1; r < 8; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (Math.Abs(a[p, c]) < 1e-12) return false;
            if (p != c) for (int j = 0; j < 9; j++) (a[c, j], a[p, j]) = (a[p, j], a[c, j]);
            for (int r = 0; r < 8; r++)
            {
                if (r == c) continue;
                double f = a[r, c] / a[c, c];
                for (int j = c; j < 9; j++) a[r, j] -= f * a[c, j];
            }
        }
        for (int i = 0; i < 8; i++) h[i] = a[i, 8] / a[i, i];
        h[8] = 1;
        return true;
    }

    // ------------------------------------------------------------------ every frame
    public static void Update()
    {
        if (Universe.CurrentSystem == null) return;
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.GetCamera();
        _dl = ImGuiHelper.GetOverlayDrawList(vp);
        float2 origin = vp.Position, mouse = ImGui.GetMousePos();
        bool click = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse;
        bool fontReady = false;
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed || !OptimusCrate.Is(v)) continue;
            double3 egoV = cam.GetPositionEgo(v);
            if (egoV.Length() > SeeM) continue;
            if (!fontReady) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; fontReady = true; }
            doubleQuat a2e = v.Asmb2Ego;
            double3 com = v.CenterOfMassAsmb;
            // the camera in the crate's (Blender) frame
            double3 camB = Mt(com - egoV.Transform(a2e.Inverse()));
            foreach (Glass g in Glasses)
            {
                double3 n = g.IsPanel ? new double3(0, g.Sy, 0) : g.Inside ? new double3(0, -g.Sy, 0) : new double3(0, g.Sy, 0);
                if (double3.Dot(camB - g.C, n) < 0.05) continue;
                if (g.Inside != InsideCrate(camB)) continue;
                double3 Corner(double u, double w) => g.C + g.R * (u * g.Wm) + g.U * (w * g.Hm);
                Span<double> src = stackalloc double[] { 0, 0, g.VW, 0, g.VW, g.VH, 0, g.VH };
                Span<double> dst = stackalloc double[8];
                bool ok = true;
                (double u, double w)[] cs = { (-0.5, 0.5), (0.5, 0.5), (0.5, -0.5), (-0.5, -0.5) };
                for (int i = 0; i < 4; i++)
                {
                    float2 sp = cam.EgoToScreen(egoV + (Mb(Corner(cs[i].u, cs[i].w)) - com).Transform(a2e));
                    if (float.IsNaN(sp.X)) { ok = false; break; }
                    dst[2 * i] = origin.X + sp.X;
                    dst[2 * i + 1] = origin.Y + sp.Y;
                }
                if (!ok || !Homography(src, dst, _h) || !Homography(dst, src, _hi)) continue;
                _pxPerV = (float)(Math.Sqrt((dst[2] - dst[0]) * (dst[2] - dst[0]) + (dst[3] - dst[1]) * (dst[3] - dst[1])) / g.VW);
                if (_pxPerV < 0.05f) continue;
                double mw = _hi[6] * mouse.X + _hi[7] * mouse.Y + 1;
                float mx = (float)((_hi[0] * mouse.X + _hi[1] * mouse.Y + _hi[2]) / mw), my = (float)((_hi[3] * mouse.X + _hi[4] * mouse.Y + _hi[5]) / mw);
                bool on = mx >= 0 && my >= 0 && mx <= g.VW && my <= g.VH;
                try
                {
                    if (g.IsPanel) DrawPanel(v, g, on ? mx : -1, on ? my : -1, on && click);
                    else if (g.Inside) DrawInside(v, g);
                    else DrawOutside(v, g, on ? mx : -1, on ? my : -1, on && click);
                }
                catch (Exception ex) { Log.Debug($"crate screen: {ex.Message}"); }
            }
        }
    }

    private static bool InsideCrate(double3 b) => Math.Abs(b.X) < G.W / 2 - G.Wall && Math.Abs(b.Y) < G.L / 2 - G.Wall && b.Z > G.ZF && b.Z < G.ZT - 0.45;

    private static double3 Mb(double3 b) => new(b.Z, b.Y, -b.X);
    private static double3 Mt(double3 p) => new(-p.Z, p.Y, p.X);

    // ------------------------------------------------------------------ the pages
    private static string _toast = "";
    private static double _toastAt;

    private static bool Button(float x, float y, float w, float h, string label, float mx, float my, bool click, bool enabled = true)
    {
        bool hover = enabled && mx >= x && mx <= x + w && my >= y && my <= y + h;
        Fill(x, y, w, h, hover ? HoverC : CardC);
        Fill(x, y + h - 3, w, 3, enabled ? BlueC : RuleC);
        Text(x + w / 2, y + h / 2 - 9, 18, label, enabled ? WhiteC : GreyC, 0);
        return hover && click;
    }

    private static void DrawOutside(Vehicle v, Glass g, float mx, float my, bool click)
    {
        var s = OptimusCrate.Of(v);
        Fill(0, 0, g.VW, g.VH, BgC);
        Text(16, 12, 26, OptimusCrate.Name(v).ToUpperInvariant(), WhiteC);
        bool press = s.PressureKpa > OptimusCrate.OpenBelowKpa;
        Text(g.VW - 16, 18, 15, press ? $"PRESSURISED  {s.PressureKpa:0} kPa" : "VACUUM", press ? GreenC : AmberC, 1);
        Fill(16, 48, g.VW - 32, 1, RuleC);
        float y = 58;
        string doors = s.Doors <= 1e-3 ? "SHUT" : s.Doors >= 0.999 ? "OPEN" : (s.DoorsGoal > s.Doors ? "OPENING " : "CLOSING ") + $"{s.Doors * 100:0} %";
        Text(16, y + 6, 16, "DOORS", GreyC); Text(100, y + 6, 18, doors, WhiteC);
        if (Button(300, y, 124, 34, s.DoorsGoal > 0.5 ? "CLOSE" : "OPEN", mx, my, click)) Toast(OptimusCrate.SetDoors(v, s.DoorsGoal < 0.5));
        y += 44;
        string tower = s.Tower <= 1e-3 ? "STOWED" : s.Tower >= 0.999 ? "UP, TRACKING" : (s.TowerGoal > s.Tower ? "RAISING " : "LOWERING ") + $"{s.Tower * 100:0} %";
        Text(16, y + 6, 16, "TOWER", GreyC); Text(100, y + 6, 18, tower, WhiteC);
        if (Button(300, y, 124, 34, s.TowerGoal > 0.5 ? "LOWER" : "RAISE", mx, my, click)) Toast(OptimusCrate.SetTower(v, s.TowerGoal < 0.5));
        y += 44;
        Text(16, y + 6, 16, "CABIN", GreyC); Text(100, y + 6, 18, $"{s.PressureKpa:0} kPa   gas {s.GasKg:0} kg", WhiteC);
        y += 34;
        if (Button(100, y, 150, 34, s.PressureCmd > 0 ? "FILLING..." : "PRESSURISE", mx, my, click, s.PressureCmd == 0)) Toast(OptimusCrate.Pressurize(v, true));
        if (Button(274, y, 150, 34, s.PressureCmd < 0 ? "VENTING..." : "VENT", mx, my, click, s.PressureCmd == 0)) Toast(OptimusCrate.Pressurize(v, false));
        y += 46;
        Text(16, y, 16, "POWER", GreyC);
        Text(100, y, 18, $"panels {OptimusCrate.PanelWatts(v) / 1000:0.0} kW   battery {s.BankJ / OptimusCrate.BankCapJ * 100:0} %", WhiteC);
        Fill(16, g.VH - 34, g.VW - 32, 1, RuleC);
        bool fresh = Environment.TickCount64 / 1000.0 - _toastAt < 4 && _toast.Length > 0;
        Text(16, g.VH - 28, 15, fresh ? _toast : $"{OptimusCrate.Seats} OPTIMUS ABOARD - STANDBY", fresh ? AmberC : GreyC);
    }

    // ------------------------------------------------------------------ the control panel: its display, its LEDs, its buttons (they work)
    private static float PU(double u) => (float)((u + G.CPanelW / 2) * 1000);
    private static float PV(double v) => (float)((G.CPanelH / 2 - v) * 1000);

    private static void Led(float x, float y, ImColor8 c, ImColor8 halo, bool on)
    {
        if (!on) return;
        Fill(x - 29, y - 7, 58, 14, halo);
        Fill(x - 25, y - 3, 50, 6, c);
    }

    private static ImColor8 Halo(ImColor8 c) => c.Equals(GreenC) ? new ImColor8(64, 214, 120, 60) : c.Equals(AmberC) ? new ImColor8(255, 184, 48, 60) : new ImColor8(255, 72, 62, 60);

    private static void DrawPanel(Vehicle v, Glass g, float mx, float my, bool click)
    {
        var s = OptimusCrate.Of(v);
        bool blink = Environment.TickCount64 / 400 % 2 == 0;
        // the display
        var (du, dv, dw, dh) = G.CPanelDisplay;
        float x0 = PU(du - dw / 2), y0 = PV(dv + dh / 2), w = (float)(dw * 1000), h = (float)(dh * 1000);
        Fill(x0, y0, w, h, BgC);
        bool press = s.PressureKpa > OptimusCrate.OpenBelowKpa;
        bool fresh = Environment.TickCount64 / 1000.0 - _panelToastAt < 3 && _panelToast.Length > 0;
        Text(x0 + 10, y0 + 8, 26, $"{s.PressureKpa:0.0} kPa", press ? GreenC : AmberC);
        Text(x0 + w - 10, y0 + 14, 15, OptimusCrate.Name(v).ToUpperInvariant(), GreyC, 1);
        string line = fresh ? _panelToast : s.PressureCmd > 0 ? "FILLING" : s.PressureCmd < 0 ? "VENTING TO BOTTLES" : press ? "PRESSURISED - DOORS LOCKED" : "VACUUM - DOORS FREE";
        Text(x0 + 10, y0 + 46, 17, line, fresh ? AmberC : WhiteC);
        // the LEDs over the buttons, and the buttons
        foreach (var (name, bu, bv) in G.CPanelButtons)
        {
            float bx = PU(bu), by = PV(bv), lx = bx, ly = PV(bv + G.CPanelKeyH / 2 + 0.010);
            bool moving, lit;
            ImColor8 col;
            switch (name)
            {
                case "DOORS": moving = Math.Abs(s.Doors - s.DoorsGoal) > 1e-3; lit = s.Doors > 1e-3; col = GreenC; break;
                case "TOWER": moving = Math.Abs(s.Tower - s.TowerGoal) > 1e-3; lit = s.Tower > 1e-3; col = AmberC; break;
                case "PRESS": moving = s.PressureCmd > 0; lit = press; col = GreenC; break;
                default: moving = s.PressureCmd < 0; lit = !press; col = RedC; break;
            }
            Led(lx, ly, col, Halo(col), moving ? blink : lit);
            float kw = (float)(G.CPanelKeyW * 500), kh = (float)(G.CPanelKeyH * 500);
            bool hover = Math.Abs(mx - bx) < kw && Math.Abs(my - by) < kh;
            if (hover)
            {
                float2 a = P(bx - kw - 3, by - kh - 3), b = P(bx + kw + 3, by - kh - 3), c = P(bx + kw + 3, by + kh + 3), d = P(bx - kw - 3, by + kh + 3);
                _dl.AddLine(a, b, WhiteC, 1.5f); _dl.AddLine(b, c, WhiteC, 1.5f); _dl.AddLine(c, d, WhiteC, 1.5f); _dl.AddLine(d, a, WhiteC, 1.5f);
            }
            if (hover && click)
            {
                string msg = name switch
                {
                    "DOORS" => OptimusCrate.SetDoors(v, s.DoorsGoal < 0.5),
                    "TOWER" => OptimusCrate.SetTower(v, s.TowerGoal < 0.5),
                    "PRESS" => OptimusCrate.Pressurize(v, true),
                    _ => OptimusCrate.Pressurize(v, false),
                };
                if (msg.Length > 0) { _panelToast = msg.ToUpperInvariant(); _panelToastAt = Environment.TickCount64 / 1000.0; }
            }
        }
    }

    private static string _panelToast = "";
    private static double _panelToastAt;

    private static void Toast(string msg)
    {
        if (msg.Length == 0) return;
        _toast = msg.ToUpperInvariant();
        _toastAt = Environment.TickCount64 / 1000.0;
    }

    private static void DrawInside(Vehicle v, Glass g)
    {
        var s = OptimusCrate.Of(v);
        Fill(0, 0, g.VW, g.VH, BgC);
        Text(18, 12, 28, $"{OptimusCrate.Name(v).ToUpperInvariant()}   {OptimusCrate.Seats} UNITS", WhiteC);
        Fill(18, 50, g.VW - 36, 1, RuleC);
        // the 14 places: two rows of 7, as they hang (row A the -X wall, row B the +X wall)
        float cw = 118, ch = 150, x0 = 18, y0 = 62;
        for (int k = 0; k < OptimusCrate.Seats; k++)
        {
            int row = k / 7, col = k % 7;
            float x = x0 + col * (cw + 8), y = y0 + row * (ch + 10);
            var r = OptimusCrate.Robot(v, k);
            Fill(x, y, cw, ch, CardC);
            Text(x + 10, y + 8, 20, $"{s.Number}-{k + 1}", WhiteC);
            Text(x + 10, y + 36, 13, r.Where, GreyC);
            Fill(x + 10, y + 60, cw - 20, 10, RuleC);
            Fill(x + 10, y + 60, (float)((cw - 20) * r.Charge), 10, r.Charge > 0.3 ? GreenC : r.Charge > 0.1 ? AmberC : RedC);
            Text(x + 10, y + 76, 15, $"{r.Charge * 100:0} %", WhiteC);
            Text(x + cw - 10, y + 76, 15, $"{r.TempC:0} C", WhiteC, 1);
            Text(x + 10, y + 104, 15, r.State, r.State == "STANDBY" ? BlueC : GreenC);
        }
        // the crate itself
        float rx = x0 + 7 * (cw + 8) + 4;
        bool press = s.PressureKpa > OptimusCrate.OpenBelowKpa;
        Text(rx, y0, 16, "CABIN", GreyC);
        Text(rx, y0 + 22, 26, $"{s.PressureKpa:0} kPa", press ? GreenC : AmberC);
        Text(rx, y0 + 56, 15, s.PressureCmd > 0 ? "FILLING" : s.PressureCmd < 0 ? "VENTING TO THE BOTTLES" : press ? "PRESSURISED" : "VACUUM - SUITS ON", GreyC);
        Text(rx, y0 + 92, 16, "GAS", GreyC);
        Text(rx, y0 + 112, 20, $"{s.GasKg:0} kg   ({s.GasKg / OptimusCrate.AirKg:0.0} fills)", WhiteC);
        Text(rx, y0 + 148, 16, "POWER", GreyC);
        Text(rx, y0 + 168, 20, $"battery {s.BankJ / OptimusCrate.BankCapJ * 100:0} %", WhiteC);
        Text(rx, y0 + 194, 20, $"panels {OptimusCrate.PanelWatts(v) / 1000:0.0} kW", WhiteC);
        Text(rx, y0 + 230, 16, "TOWER", GreyC);
        Text(rx, y0 + 250, 20, s.Tower <= 1e-3 ? "stowed" : s.Tower >= 0.999 ? "up, after the Sun" : $"{s.Tower * 100:0} %", WhiteC);
    }
}
