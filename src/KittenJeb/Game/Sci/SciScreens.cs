using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The kit's own screens, drawn on their glass when a kitten stands near (user 12-14: "con sus menús sus pantallas"): the central station's
/// (pages STATUS / POWER / EXPERIMENTS / ANTENNA, touched with the mouse), the plant chamber's, the heat flow's, the dielectric unit's, the
/// battery's gauge, the locker's list. Each glass is a quad of its model (tools/hls/blender/sci_props.py screen_bezel, facing -Y).
/// </summary>
internal static class SciScreens
{
    private sealed record Glass(double3 C, double W, double H, double Back = 0);      // Back: leant back by (rad)

    private static Glass? GlassOf(Kind k) => k switch
    {
        Kind.Station => new(new double3(-0.06, -0.1926, 0.19), 0.16, 0.09),
        Kind.Leaf => new(new double3(0, -0.2106, 0.10), 0.16, 0.08),
        Kind.HeatFlow => new(new double3(0, -0.1106, 0.09), 0.10, 0.05),
        Kind.LdaBox => new(new double3(0, -0.0806, 0.07), 0.08, 0.045),
        Kind.Battery => new(new double3(0, -0.1035, 0.13), 0.16, 0.03),
        Kind.Lamp => new(new double3(-0.034, -0.1300, 0.282), 0.096, 0.048),
        Kind.Air => new(new double3(0, -0.1375, 0.3828), 0.190, 0.098, 14 * Math.PI / 180),
        _ => null,
    };

    private static readonly Dictionary<int, int> Page = new();
    private static readonly string[] Pages = { "STATUS", "POWER", "EXPER.", "ANTENNA" };
    private static readonly ImColor8 Glow = new(120, 230, 255, 255), Dim = new(90, 140, 160, 255), Ok = new(110, 240, 140, 255), Bad = new(255, 100, 80, 255), Amber = new(255, 200, 80, 255);

    private static ImDrawListPtr _dl;
    private static float2 _a, _b, _c, _d;            // the glass's corners on the view: top left, top right, bottom right, bottom left

    private static float2 P(double u, double v) => _a * (float)((1 - u) * (1 - v)) + _b * (float)(u * (1 - v)) + _c * (float)(u * v) + _d * (float)((1 - u) * v);

    private static double _aspect = 2;               // the glass's width / height (m / m)
    private static readonly float[] BakeSizes = { 10, 13, 16, 20, 26, 34, 44 };

    /// <summary>A line of text ON the glass (user 12-14: "los paneles táctiles salen torcidos ... el texto": it was flat screen text over a
    /// glass seen at an angle, and dropped when small): every glyph a textured quad mapped onto the glass like the HLS's screens, the
    /// line shrunk to fit its width rather than cut.</summary>
    private static void Line(int row, int rows, string s, ImColor8 c, double u0 = 0.04)
    {
        double vH = 0.78 / rows;
        GlassText(u0, (row + 0.12) / rows, vH, s, c, 1 - 2 * u0);
    }

    private static void GlassText(double u0, double v0, double vH, string s, ImColor8 c, double maxU, int align = -1)
    {
        if (string.IsNullOrEmpty(s)) return;
        float hpx = (Math.Abs(P(0, 0).Y - P(0, 1).Y) + Math.Abs(P(1, 0).Y - P(1, 1).Y)) / 2;
        double px = hpx * vH;
        if (px < 2.5) return;
        ImFontPtr font = HlsScreens.UiFont();
        float bake = BakeSizes[^1];
        foreach (float b in BakeSizes) if (b >= px) { bake = b; break; }
        ImFontBakedPtr fb = font.GetFontBaked(bake);
        double w = 0;
        foreach (char ch in s) w += fb.GetCharAdvance(ch);
        double k = vH / bake, uk = k / _aspect;                     // v and u per baked pixel
        if (w * uk > maxU) { double sh = maxU / (w * uk); k *= sh; uk *= sh; }
        double pen = align < 0 ? u0 : align == 0 ? u0 - w * uk / 2 : u0 - w * uk;
        ImTextureRef tex = font.ContainerAtlas.TexRef;
        foreach (char ch in s)
        {
            ImFontGlyphPtr g = fb.FindGlyph(ch);
            if (g.IsNull()) { pen += fb.GetCharAdvance(ch) * uk; continue; }
            if (g.Visible != 0)
            {
                double x0 = pen + g.X0 * uk, x1 = pen + g.X1 * uk, y0 = v0 + g.Y0 * k, y1 = v0 + g.Y1 * k;
                _dl.AddImageQuad(tex, P(x0, y0), P(x1, y0), P(x1, y1), P(x0, y1),
                                 new float2(g.U0, g.V0), new float2(g.U1, g.V0), new float2(g.U1, g.V1), new float2(g.U0, g.V1), c);
            }
            pen += g.AdvanceX * uk;
        }
    }

    private static bool Inside(float2 m, float2 p0, float2 p1, float2 p2, float2 p3)
    {
        float S(float2 a, float2 b, float2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
        float s0 = S(p0, p1, m), s1 = S(p1, p2, m), s2 = S(p2, p3, m), s3 = S(p3, p0, m);
        return s0 >= 0 && s1 >= 0 && s2 >= 0 && s3 >= 0 || s0 <= 0 && s1 <= 0 && s2 <= 0 && s3 <= 0;
    }

    private static readonly List<(double3 at, double r)> Balls = new();

    /// <summary>Is a kitten between the eye and the glass? The glasses are drawn over the picture: a battery's gauge showed on the face of the
    /// kitten standing in front of it (user's photo 12-16). Kittens as two balls, helmet and body; the camera is the ego frame's origin.</summary>
    private static bool BehindKitten(Camera cam, Func<double, double, double3> e, Glass g)
    {
        Balls.Clear();
        foreach (Vehicle v in Program.VehiclesInFrame)
        {
            if (v is not KittenEva o || o.IsDisposed || HlsCrew.FirstPersonKitten == o || cam.GetPositionEgo(o).Length() > 60) continue;
            double4x4 m = SciFrames.KittenToEgo(cam, o);
            Balls.Add((double3.Transform(new double3(0, 0, 0.60), m), 0.23));
            Balls.Add((double3.Transform(new double3(0, 0, 0.24), m), 0.17));
        }
        if (Balls.Count == 0) return false;
        int hidden = 0;
        for (int i = 0; i < 5; i++)
        {
            double3 p = i == 4 ? e(0, 0) : e((i & 1) == 0 ? -g.W / 2 : g.W / 2, (i & 2) == 0 ? -g.H / 2 : g.H / 2);
            double len = p.Length();
            double3 d = p / len;
            foreach (var (at, rad) in Balls)
            {
                double along = double3.Dot(at, d);
                if (along <= 0 || along > len || (at - d * along).Length() > rad) continue;
                hidden++;
                break;
            }
        }
        return hidden >= 3;
    }

    /// <summary>Once a frame, for the kitten in control.</summary>
    public static void Update()
    {
        if (Program.ControlledVehicle is not KittenEva k || k.Parent is not Celestial body) return;
        try
        {
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            _dl = ImGuiHelper.GetOverlayDrawList(vp);
            double3 kc = SciFrames.Ccf(k);
            foreach (Thing t in SciWorld.Things)
            {
                if (t.W != Where.Ground || t.Body != body.Id || (t.At - kc).Length() > 3.5) continue;
                if (GlassOf(t.K) is not Glass g) continue;
                if (t.K == Kind.Station && !t.Deployed) continue;
                double4x4 f = SciFrames.CcfToEgo(cam, body, t.At, SciFrames.GroundRot(t.At, t.Yaw));
                if (!t.Deployed && t.Tip != 0) f = SciPlace.StandM(t) * f;          // laid down by hand: its glass with it
                double cb = Math.Cos(g.Back), sb = Math.Sin(g.Back);
                double3 E(double x, double z) => double3.Transform(g.C + new double3(x, z * sb, z * cb), f);
                double3 ctr = E(0, 0), nrm = double3.Normalize(double3.Transform(g.C + new double3(0, -cb, sb), f) - ctr);
                if (double3.Dot(nrm, -ctr) <= 0) continue;                          // seen from behind
                if (!SciFrames.Project(cam, vp, E(-g.W / 2, g.H / 2), out _a) || !SciFrames.Project(cam, vp, E(g.W / 2, g.H / 2), out _b)
                    || !SciFrames.Project(cam, vp, E(g.W / 2, -g.H / 2), out _c) || !SciFrames.Project(cam, vp, E(-g.W / 2, -g.H / 2), out _d)) continue;
                if (BehindKitten(cam, E, g)) continue;
                _aspect = g.W / g.H;
                _dl.AddQuadFilled(_a, _b, _c, _d, new ImColor8(4, 14, 22, 235));
                _dl.AddQuad(_a, _b, _c, _d, new ImColor8(60, 120, 150, 255), 1.2f);
                switch (t.K)
                {
                    case Kind.Station: Station(t); break;
                    case Kind.Leaf: Leaf(t); break;
                    case Kind.HeatFlow: Heat(t); break;
                    case Kind.LdaBox: Lda(t); break;
                    case Kind.Battery: Gauge(t); break;
                    case Kind.Lamp: LampGlass(t); break;
                    case Kind.Air: AirGlass(t); break;
                }
            }
        }
        catch (Exception ex) { Log.Debug($"science screens: {ex.Message}"); }
    }

    private static void Station(Thing t)
    {
        int page = Page.TryGetValue(t.Id, out int p) ? p : 0;
        SciWorld.Net? net = SciWorld.Nets.FirstOrDefault(n => n.Station == t);
        const int Rows = 7;
        Line(0, Rows, $"ALSEP-K  CENTRAL STATION  ·  {Pages[page]}", Glow);
        switch (page)
        {
            case 0:
                Line(1, Rows, net == null ? "NO NETWORK" : net.Live ? "NETWORK: POWERED" : "NETWORK: NO POWER", net?.Live == true ? Ok : Bad);
                Line(2, Rows, $"Connected: {(net?.Members.Count ?? 1) - 1}  ·  cables: {SciWorld.Cables.Count(c => c.A == t.Id || c.B == t.Id)}/7", Glow);
                Line(3, Rows, $"Data sent: {t.Data:0} pts", Glow);
                Line(4, Rows, double.IsNaN(net?.EarthEl ?? double.NaN) ? "Earth: ?" : $"Earth: {net!.EarthEl * 180 / Math.PI:0.0}° of elevation", (net?.EarthEl ?? -1) > 0 ? Ok : Amber);
                Line(5, Rows, $"Total science: {SciLedger.Points:0} pts", Ok);
                break;
            case 1:
                if (net != null)
                {
                    Line(1, Rows, $"Generation: {net.GenW:0} W", Ok);
                    Line(2, Rows, $"Consumption: {net.LoadW:0} W", net.GenW >= net.LoadW ? Glow : Amber);
                    Line(3, Rows, net.CapJ > 0 ? $"Batteries:  {net.StoreJ / 3.6e6:0.00} / {net.CapJ / 3.6e6:0.0} kWh" : "Batteries:  none", Glow);
                    foreach (var (src, row) in net.Members.Where(m => m.K is Kind.Rtg or Kind.Solar).Take(2).Select((m, i) => (m, 4 + i)))
                        Line(row, Rows, src.K == Kind.Rtg ? $"RTG: {(src.Fuelled ? $"{SciWorld.RtgW * Math.Clamp((KsaBridge.Now - src.FuelledAt) / SciWorld.RtgWarmS, 0, 1):0} W" : "no fuel")}"
                                                          : $"Panel: {SciWorld.SolarW * src.Quality * SciWorld.SunOn(src):0} W", Glow);
                }
                else Line(1, Rows, "No network", Bad);
                break;
            case 2:
            {
                int row = 1;
                foreach (Thing m in net?.Members.Where(x => x != t && x.K is not (Kind.Rtg or Kind.Solar or Kind.Battery)) ?? Enumerable.Empty<Thing>())
                {
                    if (row >= Rows - 1) break;
                    Line(row++, Rows, $"{SciCatalog.Of(m.K).Name}: {(m.Deployed ? $"{m.Data:0} pts" : "not set up")}", m.Deployed ? Ok : Amber);
                }
                if (row == 1) Line(1, Rows, "No experiment connected", Amber);
                break;
            }
            default:
                Line(1, Rows, $"Antenna: {t.Quality * 100:0} % on the Earth", t.Quality > 0.7 ? Ok : Amber);
                Line(2, Rows, $"Azimuth {t.AimYaw * 180 / Math.PI:0}°  elevation {t.AimEl * 180 / Math.PI:0.0}°", Glow);
                Line(3, Rows, "S band · 1 kbit/s", Dim);
                Line(4, Rows, "Aim again: click the station", Dim);
                break;
        }
        // the tabs along the bottom, touched with the mouse
        float2 mouse = ImGui.GetMousePos();
        for (int i = 0; i < 4; i++)
        {
            double u0 = i / 4.0 + 0.01, u1 = (i + 1) / 4.0 - 0.01, v0 = 0.86, v1 = 0.99;
            float2 p0 = P(u0, v0), p1 = P(u1, v0), p2 = P(u1, v1), p3 = P(u0, v1);
            bool over = Inside(mouse, p0, p1, p2, p3);
            _dl.AddQuadFilled(p0, p1, p2, p3, i == page ? new ImColor8(40, 110, 150, 255) : over ? new ImColor8(30, 70, 100, 255) : new ImColor8(14, 34, 50, 255));
            GlassText((u0 + u1) / 2, v0 + 0.015, (v1 - v0) * 0.8, Pages[i], Glow, u1 - u0 - 0.02, 0);
            if (over && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse) Page[t.Id] = i;
        }
    }

    private static void Leaf(Thing t)
    {
        Line(0, 5, "LEAF · PLANT CHAMBER", Glow);
        Line(1, 5, t.Deployed ? $"Growth: {t.Growth * 100:0} %" : "Not sown", t.Deployed ? Ok : Amber);
        Line(2, 5, $"Water: {t.Water * 100:0} %", t.Water > 0.3 ? Glow : Bad);
        Line(3, 5, t.Powered ? "LED and heating: ON" : "NO POWER", t.Powered ? Ok : Bad);
    }

    private static void Heat(Thing t)
    {
        Line(0, 4, "HEAT FLOW", Glow);
        Line(1, 4, $"Probes: {t.Holes.Count}/2", t.Holes.Count == 2 ? Ok : Amber);
        Line(2, 4, t.Holes.Count > 0 && t.Powered ? "≈ 21 mW/m² (Apollo 15: 21)" : "-", Glow);
    }

    private static void Lda(Thing t)
    {
        Line(0, 3, "DIELECTRIC PROBE", Glow);
        Line(1, 3, $"Measurements: {t.Spots.Count}  {(t.Linked ? "LINK OK" : "NO LINK")}", t.Linked ? Ok : Amber);
    }

    private static void Bar(double u0, double v0, double u1, double v1, double f, ImColor8 c)
    {
        _dl.AddQuadFilled(P(u0, v0), P(u1, v0), P(u1, v1), P(u0, v1), new ImColor8(22, 34, 40, 255));
        double um = u0 + (u1 - u0) * Math.Clamp(f, 0, 1);
        if (f > 0.002) _dl.AddQuadFilled(P(u0, v0), P(um, v0), P(um, v1), P(u0, v1), c);
    }

    private static void LampGlass(Thing t)
    {
        double f = t.ChargeJ / SciLamp.Cap(t);
        double w = SciLamp.DrawW(t);
        GlassText(0.05, 0.08, 0.24, t.Lit ? "LIGHT ON" : "LIGHT OFF", t.Lit ? Amber : Dim, 0.6);
        GlassText(0.95, 0.08, 0.24, $"{f * 100:0} %", f > 0.25 ? Ok : Bad, 0.35, 1);
        Bar(0.05, 0.42, 0.95, 0.60, f, f > 0.25 ? Ok : Bad);
        GlassText(0.05, 0.70, 0.22, t.Powered ? "ON THE NETWORK" : w > 0 ? Dur.Of(t.ChargeJ / w, caps: true) + " LEFT" : "STAND-BY", t.Powered ? Ok : Glow, 0.9);
    }

    private static void AirGlass(Thing t)
    {
        var (s, _) = SciAir.Lasts(t);
        GlassText(0.04, 0.04, 0.16, "AIR + WATER", Glow, 0.5);
        GlassText(0.96, 0.03, 0.19, $"{s / 3600:0} H LEFT", s > 24 * 3600 ? Ok : s > 8 * 3600 ? Amber : Bad, 0.5, 1);
        void Tank(int i, string n, double v, double full, string unit, ImColor8 c)
        {
            double y = 0.26 + i * 0.17, f = v / full;
            GlassText(0.04, y, 0.125, n, Glow, 0.16);
            Bar(0.20, y + 0.02, 0.66, y + 0.11, f, f > 0.25 ? c : f > 0.08 ? Amber : Bad);
            GlassText(0.96, y, 0.125, $"{v:0.0} {unit}  {f * 100:0} %", Glow, 0.29, 1);
        }
        Tank(0, "O2", t.O2, SciAir.O2Full, "KG", Ok);
        Tank(1, "H2O", t.H2O, SciAir.H2OFull, "KG", new ImColor8(90, 170, 255, 255));
        Tank(2, "CO2", t.Co2 * 24, SciAir.Co2Full * 24, "H", new ImColor8(200, 180, 255, 255));
        var on = SciAir.On(t).ToList();
        GlassText(0.04, 0.81, 0.145, on.Count == 0 ? "HOSES: READY" : string.Join("   ", on.Select(h => $"{h.Kitten.ToUpperInvariant()} {SciAir.SuitFull(h) * 100:0} %")), on.Count == 0 ? Dim : Ok, 0.92);
    }

    private static void Gauge(Thing t)
    {
        double f = t.ChargeJ / SciWorld.BatteryJ;
        for (int i = 0; i < 10; i++)
        {
            bool lit = f > (i + 0.5) / 10;
            double u0 = 0.05 + i * 0.09, u1 = u0 + 0.075;
            _dl.AddQuadFilled(P(u0, 0.15), P(u1, 0.15), P(u1, 0.85), P(u0, 0.85), lit ? (i < 2 ? Bad : i < 4 ? Amber : Ok) : new ImColor8(20, 30, 30, 255));
        }
    }
}
