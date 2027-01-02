using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The habitat's touch screens (user 11-10): by the outer door (outside), in the airlock, by the inner door in the cabin, and the computer on the desk.
/// The panels run the airlock and the cabin's systems; the computer (sit on its chair: SIT, then the view is yours, STAND UP or Esc to leave) has pages
/// for life support (with its history), power (the grid, the batteries, the cables), the airlock, the Optimus (battery, temperature, task, orders),
/// science (radiation, seismometer, ground temperature, experiments) and documentation. Drawn as the crate's are: a canvas mapped onto the glass
/// in perspective, clicked where the mouse touches it; only from the side it faces, from the same room.
/// </summary>
internal static partial class HabScreens
{
    private sealed class Glass
    {
        public string Kind = "";      // outer, lock, cabin, desk
        public double3 C, R, U, N;    // site frame
        public double Wm, Hm;
        public float VW, VH;
        public int Room;              // 0 outside, 1 airlock, 2 cabin
    }

    // kitten height (user 11-10: "todo está muy alto"): the panels' middles at 0.95 m; the desk's screens from tools/hls/blender/base_props.py hab_desk
    private static readonly Glass[] Glasses =
    {
        new() { Kind = "outer", C = new(BaseCatalog.AlW / 2 + 0.064, BaseCatalog.AlY + BaseCatalog.AlL / 2 - 0.30, 0.95), R = new(0, 1, 0), U = new(0, 0, 1), N = new(1, 0, 0),
                Wm = 0.25, Hm = 0.33, VW = 300, VH = 400, Room = 0 },
        new() { Kind = "lock", C = new(BaseCatalog.AlW / 2 - 0.045, BaseCatalog.AlY + 0.35, 0.95), R = new(0, -1, 0), U = new(0, 0, 1), N = new(-1, 0, 0),
                Wm = 0.30, Hm = 0.36, VW = 300, VH = 360, Room = 1 },
        new() { Kind = "cabin", C = new(0.95, BaseCatalog.HalfLen - 0.05, 0.95), R = new(1, 0, 0), U = new(0, 0, 1), N = new(0, -1, 0),
                Wm = 0.40, Hm = 0.30, VW = 400, VH = 300, Room = 2 },
        new() { Kind = "desk", C = new(-1.95 - 0.147, -0.3, 0.05 + 0.80), R = new(0, 1, 0), U = new(0, 0, 1), N = new(1, 0, 0),
                Wm = 0.48, Hm = 0.28, VW = 1120, VH = 640, Room = 2 },
        // the laptop at the desk's left corner, turned 30 degrees toward the chair (tools/hls/blender/base_props.py hab_desk: LB, LY)
        new() { Kind = "laptop", C = new(-1.9505, -0.7165, 0.637), R = new(-0.5, 0.866, 0), U = new(-0.180, -0.104, 0.978), N = new(0.847, 0.489, 0.208),
                Wm = 0.25, Hm = 0.155, VW = 540, VH = 335, Room = 2 },
    };

    private static readonly double3 ChairLocal = new(-1.95 + 0.42, -0.3, 0.05), EyeLocal = new(-1.40, -0.3, 0.72);

    // ------------------------------------------------------------------ drawing (as CrateScreens: homography onto the glass)
    private static ImDrawListPtr _dl;
    private static ImFontPtr _font;
    private static ImTextureRef _tex;
    private static readonly double[] _h = new double[9], _hi = new double[9];
    private static float _pxPerV;
    private static readonly float[] Bakes = { 10, 13, 16, 20, 26, 34, 44 };
    private static float _mx = -1, _my = -1;
    private static bool _click;

    private static readonly ImColor8 Bg = new(6, 8, 11, 255), Card = new(16, 19, 24, 255), Rule = new(44, 50, 58, 255), White = new(238, 242, 246, 255),
        Grey = new(138, 146, 158, 255), Blue = new(64, 162, 255, 255), Green = new(70, 214, 124, 255), Amber = new(255, 186, 52, 255), Red = new(255, 76, 64, 255),
        Hover = new(38, 46, 58, 255), Bezel = new(20, 22, 26, 255);

    private static float2 P(double x, double y)
    {
        double w = _h[6] * x + _h[7] * y + 1;
        return new float2((float)((_h[0] * x + _h[1] * y + _h[2]) / w), (float)((_h[3] * x + _h[4] * y + _h[5]) / w));
    }

    private static void Fill(float x, float y, float w, float h, ImColor8 c) => _dl.AddQuadFilled(P(x, y), P(x + w, y), P(x + w, y + h), P(x, y + h), c);
    private static void Line(float x0, float y0, float x1, float y1, ImColor8 c, float t = 1.5f) => _dl.AddLine(P(x0, y0), P(x1, y1), c, t);

    private static float TextW(float size, string s)
    {
        float px = size * _pxPerV, bake = Bakes[^1];
        foreach (float b in Bakes) if (b >= px) { bake = b; break; }
        ImFontBakedPtr fb = _font.GetFontBaked(bake);
        float w = 0;
        foreach (char ch in s) w += fb.GetCharAdvance(ch);
        return w * size / bake;
    }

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

    private static bool Button(float x, float y, float w, float h, string label, bool enabled = true, bool lit = false, float size = 17)
    {
        bool hover = enabled && _mx >= x && _mx <= x + w && _my >= y && _my <= y + h;
        Fill(x, y, w, h, hover ? Hover : lit ? new ImColor8(22, 52, 34, 255) : Card);
        Fill(x, y + h - 3, w, 3, !enabled ? Rule : lit ? Green : Blue);
        Text(x + w / 2, y + h / 2 - size * 0.55f, size, label, enabled ? White : Grey, 0);
        return hover && _click;
    }

    private static void Bar(float x, float y, float w, float h, double f, ImColor8 c)
    {
        Fill(x, y, w, h, Rule);
        Fill(x, y, (float)(w * Math.Clamp(f, 0, 1)), h, c);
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

    // ------------------------------------------------------------------ history (life support graph)
    private sealed class History { public readonly List<float> Co2 = new(), Kpa = new(), Temp = new(), Power = new(); public double At; }
    private static readonly Dictionary<int, History> Hist = new();

    private static void Sample(Site s)
    {
        if (s.Hab is not Hab h) return;
        if (!Hist.TryGetValue(s.Id, out History? hs)) Hist[s.Id] = hs = new History();
        double now = KsaBridge.Now;
        if (now - hs.At < 10) return;
        hs.At = now;
        void Push(List<float> l, double v) { l.Add((float)v); if (l.Count > 90) l.RemoveAt(0); }
        Push(hs.Co2, h.Co2Ppm); Push(hs.Kpa, h.Kpa); Push(hs.Temp, h.TempC); Push(hs.Power, h.PowerIn / 1000);
    }

    // ------------------------------------------------------------------ every frame
    private static string _page = "HOME";
    private static int _docPage;
    private static string _toast = "";
    private static double _toastAt;

    public static void Update()
    {
        if (Universe.CurrentSystem == null || Sites.Count == 0) return;
        try
        {
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            _dl = ImGuiHelper.GetOverlayDrawList(vp);
            float2 origin = vp.Position, mouse = HlsCrew.Pointer();
            bool clickRaw = ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.GetIO().WantCaptureMouse;
            bool fontReady = false;
            foreach (Site s in Sites)
            {
                if (s.Hab is null || !s.Bp.Habitat) continue;
                Sample(s);
                if (BodyOf(s) is not Celestial body) continue;
                if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
                if (!double4x4.Invert(w, out double4x4 inv)) continue;
                double3 camL = double3.Transform(double3.Zero, inv);
                if (camL.Length() > 25) continue;
                int camRoom = Zone(camL);
                int airlockStage = s.StageIndex(st => st.Name.StartsWith("Airlock")), systems = s.StageIndex(st => st.Name == "Systems"), interior = s.StageIndex(st => st.Name == "Interior");
                foreach (Glass g in Glasses)
                {
                    // the glass exists once its part is built
                    if (g.Kind is "outer" or "lock" && s.Stage <= airlockStage) continue;
                    if (g.Kind == "cabin" && s.Stage <= systems) continue;
                    if (g.Kind is "desk" or "laptop" && s.Stage <= interior) continue;
                    if (g.Kind == "desk" && Seated && _seatSite == s) continue;              // seated: the terminal is drawn big, below
                    if (g.Room != camRoom && !(Seated && g.Kind == "desk" && _seatSite == s)) continue;
                    if (double3.Dot(camL - g.C, g.N) < 0.05 || (camL - g.C).Length() > (g.Kind == "desk" ? 6 : 5)) continue;
                    if (!fontReady) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; fontReady = true; }
                    Span<double> src = stackalloc double[] { 0, 0, g.VW, 0, g.VW, g.VH, 0, g.VH };
                    Span<double> dst = stackalloc double[8];
                    (double u, double v)[] cs = { (-0.5, 0.5), (0.5, 0.5), (0.5, -0.5), (-0.5, -0.5) };
                    bool ok = true;
                    for (int i = 0; i < 4; i++)
                    {
                        double3 local = g.C + g.R * (cs[i].u * g.Wm) + g.U * (cs[i].v * g.Hm);
                        float2 sp = cam.EgoToScreen(double3.Transform(local, w));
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
                    _mx = on ? mx : -1; _my = on ? my : -1;
                    _click = on && clickRaw && (camL - g.C).Length() < 2.6;         // touched from within reach
                    // the bezel round the glass
                    Fill(-10, -10, g.VW + 20, g.VH + 20, Bezel);
                    switch (g.Kind)
                    {
                        case "outer": Outer(s, g); break;
                        case "lock": Lock(s, g); break;
                        case "cabin": Cabin(s, g); break;
                        case "laptop": Laptop(s, g); break;
                        default: Desk(s, g, camL); break;
                    }
                }
            }
            PrinterConsoles(cam, origin, mouse, clickRaw, ref fontReady);
            LabScreens(cam, origin, mouse, clickRaw, ref fontReady);
            FarmScreens(cam, origin, mouse, clickRaw, ref fontReady);
            SuitRings(cam, vp, origin, mouse, clickRaw);
            if (Seated && _seatSite is Site ss && BodyOf(ss) != null) Terminal(ss, vp, mouse, clickRaw);
            if (Seated && ImGui.IsKeyPressed(ImGuiKey.Escape)) Stand("Esc");
            else if (Seated && (_seatKitten == null || _seatKitten.IsDisposed)) Stand("kitten gone");
            else if (Seated && Program.ControlledVehicle != _seatKitten) Stand("control switched");
        }
        catch (Exception ex) { Log.Debug($"hab screens: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ the 3D printer's console (user 11-12: "hazla para Kittens, bájala, que las pantallas
    // sean funcionales para controlar los crafteos"): two touch screens at kitten height - the left the part being printed and the queue, the right the
    // recipes with +1 / +5. The glasses as tools/hls/blender/works_props.py printer_console builds them (centres 0.80 m, 0.48 x 0.30, tilted back 12 deg).
    private static readonly double ConsoleTilt = 12 * Math.PI / 180;

    private static readonly Glass[] PrinterGlasses =
    {
        PrinterGlass(0), PrinterGlass(1),
    };

    private static Glass PrinterGlass(int k)
    {
        double c = Math.Cos(ConsoleTilt), sn = Math.Sin(ConsoleTilt);
        var n = new double3(0, -c, sn);
        return new Glass
        {
            Kind = k == 0 ? "pnow" : "precipes",
            C = new double3(PrinterLayout.Console.X - 0.27 + k * 0.54, PrinterLayout.Console.Y + 0.136, 0.80) + n * 0.004,
            R = new(1, 0, 0), U = new(0, sn, c), N = n, Wm = 0.48, Hm = 0.30, VW = 480, VH = 300, Room = 0,
        };
    }

    private static void PrinterConsoles(Camera cam, float2 origin, float2 mouse, bool clickRaw, ref bool fontReady)
    {
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != "printer" || MiningWorld.PrinterOf(s) is not Printer pr) continue;
            int sys = s.StageIndex(st => st.Name == "Systems");
            if (sys < 0 || s.Stage < sys) continue;
            int ci = Array.FindIndex(s.Bp.Stages[sys].Elements.ToArray(), e => e.Name == "control console");
            if (s.Stage == sys && (ci < 0 || !s.Elements[sys][ci].Done)) continue;
            if (BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            if (!double4x4.Invert(w, out double4x4 inv)) continue;
            double3 camL = double3.Transform(double3.Zero, inv);
            if ((camL - new double3(PrinterLayout.Console.X, PrinterLayout.Console.Y, 0.8)).Length() > 8) continue;
            foreach (Glass g in PrinterGlasses)
            {
                if (double3.Dot(camL - g.C, g.N) < 0.05) continue;
                if (!fontReady) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; fontReady = true; }
                if (!MapGlass(g, w, cam, origin, mouse, clickRaw, camL)) continue;
                Fill(-8, -8, g.VW + 16, g.VH + 16, Bezel);
                if (g.Kind == "pnow") PrinterNow(s, pr, g); else PrinterRecipes(pr, g);
            }
        }
    }

    /// <summary>The glass onto the screen in perspective (the homography both ways) and the mouse on it; false when it is too small to draw.</summary>
    private static bool MapGlass(Glass g, double4x4 w, Camera cam, float2 origin, float2 mouse, bool clickRaw, double3 camL)
    {
        Span<double> src = stackalloc double[] { 0, 0, g.VW, 0, g.VW, g.VH, 0, g.VH };
        Span<double> dst = stackalloc double[8];
        (double u, double v)[] cs = { (-0.5, 0.5), (0.5, 0.5), (0.5, -0.5), (-0.5, -0.5) };
        for (int i = 0; i < 4; i++)
        {
            double3 local = g.C + g.R * (cs[i].u * g.Wm) + g.U * (cs[i].v * g.Hm);
            float2 sp = cam.EgoToScreen(double3.Transform(local, w));
            if (float.IsNaN(sp.X)) return false;
            dst[2 * i] = origin.X + sp.X;
            dst[2 * i + 1] = origin.Y + sp.Y;
        }
        if (!Homography(src, dst, _h) || !Homography(dst, src, _hi)) return false;
        _pxPerV = (float)(Math.Sqrt((dst[2] - dst[0]) * (dst[2] - dst[0]) + (dst[3] - dst[1]) * (dst[3] - dst[1])) / g.VW);
        if (_pxPerV < 0.05f) return false;
        double mw = _hi[6] * mouse.X + _hi[7] * mouse.Y + 1;
        float mx = (float)((_hi[0] * mouse.X + _hi[1] * mouse.Y + _hi[2]) / mw), my = (float)((_hi[3] * mouse.X + _hi[4] * mouse.Y + _hi[5]) / mw);
        bool on = mx >= 0 && my >= 0 && mx <= g.VW && my <= g.VH;
        _mx = on ? mx : -1; _my = on ? my : -1;
        _click = on && clickRaw && (camL - g.C).Length() < 2.6;         // touched from within reach
        return true;
    }

    private static string Sym(Item it) => it switch
    {
        Item.IngotFe => "Fe", Item.IngotAl => "Al", Item.IngotTi => "Ti", Item.IngotSi => "Si", Item.IngotAlSi => "AlSi", Item.IngotCu => "Cu", Item.FeedCrate => "feed", _ => HudKit.Short(BaseCatalog.Of(it).Name),
    };

    private static string PartName(Item it) => HudKit.Short(BaseCatalog.Of(it).Name).ToUpperInvariant();

    /// <summary>The left screen: what is being printed, how far, the queue (a part taken out with its X), AUTO and CLEAR, the crew.</summary>
    private static void PrinterNow(Site s, Printer pr, Glass g)
    {
        Fill(0, 0, g.VW, g.VH, Bg);
        Fill(0, 0, g.VW, 40, Card);
        Text(14, 10, 19, s.Name.ToUpperInvariant(), White);
        (string st, ImColor8 sc) = pr.Phase == 2 ? ("PRINTING", Green) : pr.Current != null ? ("PREPARING", Amber) : ("IDLE", Grey);
        Text(g.VW - 14, 11, 16, st, sc, 1);
        if (pr.Current is Recipe cur)
        {
            Text(14, 50, 13, "NOW", Grey);
            Text(14, 66, 21, PartName(cur.Out), White);
            string ph = pr.Phase switch { 0 => "gathering and loading the materials", 1 => "start asked at the console", 2 => $"printing  {pr.Progress * 100:0} %", _ => "the part waits on the plate" };
            Text(14, 92, 14, ph, Grey);
            Bar(14, 114, g.VW - 28, 9, pr.Phase >= 2 ? pr.Progress : 0, Blue);
        }
        else Text(14, 66, 16, pr.Auto ? "WAITING FOR WHAT THE SITES NEED" : "NOTHING TO PRINT: ADD PARTS ->", Grey);
        Line(14, 134, g.VW - 14, 134, Rule, 1);
        Text(14, 142, 13, $"QUEUE  ({pr.Queue.Count})", Grey);
        int remove = -1;
        var runs = pr.Runs();
        for (int i = 0; i < runs.Count && i < 4; i++)
        {
            float y = 162 + i * 23;
            Fill(14, y, g.VW - 28, 20, Card);
            bool can = pr.Of(runs[i].item) is Recipe qr && MiningWorld.Missing(pr, qr).Count == 0;
            Text(22, y + 2, 14, $"{runs[i].n} x  {PartName(runs[i].item)}", can ? White : Amber);
            if (Button(g.VW - 52, y, 38, 20, "X", true, false, 13)) remove = runs[i].last;
        }
        if (runs.Count > 4) Text(22, 162 + 4 * 23, 13, $"+ {runs.Skip(4).Sum(x => x.n)} more", Grey);
        if (pr.Queue.Count == 0) Text(22, 166, 13, pr.Auto ? "empty - on AUTO it prints what the building sites are short of" : "empty", Grey);
        if (remove >= 0) { Toast($"{PartName(pr.Queue[remove])} taken out of the queue"); pr.Queue.RemoveAt(remove); }
        if (Button(14, g.VH - 40, 130, 30, "AUTO", true, pr.Auto, 16)) pr.Auto = !pr.Auto;
        if (Button(152, g.VH - 40, 130, 30, "CLEAR", pr.Queue.Count > 0, false, 16)) { pr.Queue.Clear(); Toast("queue cleared"); }
        Text(g.VW - 14, g.VH - 32, 13, $"CREW {pr.Present}/2", pr.Present >= 2 ? Green : pr.Present == 1 ? Amber : Red, 1);
        if (Fresh) Text(g.VW / 2, 46, 13, _toast, Amber, 0);
    }

    /// <summary>The right screen: the recipes, seven a page (12-23: made for eight, the rest fell off the glass) - the part, what it takes (green: in the stockpiles, red: short), its time, +1 / +5.</summary>
    private const int RecipesPerPage = 7;
    private static int _recipePage;

    private static void PrinterRecipes(Printer pr, Glass g)
    {
        Fill(0, 0, g.VW, g.VH, Bg);
        var rs = pr.List;
        const float cw = 114, ch = 144, gap = 6;
        int pages = (rs.Length + RecipesPerPage - 1) / RecipesPerPage;
        _recipePage = Math.Clamp(_recipePage, 0, pages - 1);
        {
            const float nx = 3 + 3 * (cw + gap), ny = 4 + ch + gap;
            Fill(nx, ny, cw, ch, Card);
            Text(nx + 7, ny + 10, 14, $"PAGE {_recipePage + 1} / {pages}", White);
            if (Button(nx + 6, ny + ch - 40, 48, 32, "<", true, false, 16)) { _recipePage = (_recipePage + pages - 1) % pages; return; }
            if (Button(nx + 60, ny + ch - 40, 48, 32, ">", true, false, 16)) { _recipePage = (_recipePage + 1) % pages; return; }
        }
        for (int k0 = 0; k0 < RecipesPerPage && _recipePage * RecipesPerPage + k0 < rs.Length; k0++)
        {
            Recipe r = rs[_recipePage * RecipesPerPage + k0];
            int i = k0;
            float x = 3 + (i % 4) * (cw + gap), y = 4 + (i / 4) * (ch + gap);
            bool can = r.In.All(t => CountItem(t.item) >= t.n);
            bool hov = _mx >= x && _mx <= x + cw && _my >= y && _my <= y + ch;
            Fill(x, y, cw, ch, hov ? Hover : Card);
            Fill(x, y, cw, 3, can ? Green : Amber);
            string nm = PartName(r.Out);
            Text(x + 7, y + 10, nm.Length > 12 ? 12 : 14, nm.Length > 16 ? nm[..16] : nm, White);
            float ty = y + 34;
            foreach (var (it, n) in r.In)
            {
                int have = CountItem(it);
                Text(x + 7, ty, 13, $"{n} {Sym(it)}", have >= n ? Green : Red);
                Text(x + cw - 7, ty, 12, $"have {have}", Grey, 1);
                ty += 17;
            }
            Text(x + 7, y + 87, 12, $"{r.Minutes:0} min  {r.PowerW / 1000:0} kW", Grey);
            int queued = pr.Queue.Count(q => q == r.Out) + (pr.Order == r.Out ? 1 : 0);
            if (queued > 0) Text(x + cw - 7, y + 10, 13, $"x{queued}", Blue, 1);
            if (Button(x + 6, y + ch - 40, 48, 32, "+1", true, false, 16)) { pr.Queue.Add(r.Out); Toast($"{nm} added"); }
            if (Button(x + 60, y + ch - 40, 48, 32, "+5", true, false, 16)) { for (int k = 0; k < 5; k++) pr.Queue.Add(r.Out); Toast($"5 x {nm} added"); }
        }
    }

    private static void Toast(string m) { _toast = m.ToUpperInvariant(); _toastAt = Environment.TickCount64 / 1000.0; }
    private static bool Fresh => Environment.TickCount64 / 1000.0 - _toastAt < 4 && _toast.Length > 0;

    private static double ChamberKpa(Hab h) => h.Airlock switch { 0 => 0, 2 => h.Kpa, 1 => h.Kpa * Math.Min(1, h.CycleT / 12), _ => h.Kpa * (1 - Math.Min(1, h.CycleT / 12)) };

    private static string LockText(Hab h) => h.Airlock switch { 0 => "OPEN TO THE SURFACE", 1 => $"PRESSURISING  {h.CycleT:0}/12 s", 2 => "OPEN TO THE CABIN", _ => $"DEPRESSURISING  {h.CycleT:0}/12 s" };

    // ------------------------------------------------------------------ the panels
    private static void Outer(Site s, Glass g)
    {
        Hab h = s.Hab!;
        Fill(0, 0, g.VW, g.VH, Bg);
        Text(14, 10, 20, "AIRLOCK", White);
        Text(g.VW - 14, 14, 13, s.Name.ToUpperInvariant(), Grey, 1);
        Fill(14, 40, g.VW - 28, 1, Rule);
        Text(14, 52, 14, "CHAMBER", Grey);
        Text(14, 70, 30, $"{ChamberKpa(h):0} kPa", ChamberKpa(h) > 5 ? Green : Amber);
        Text(14, 112, 14, LockText(h), h.Airlock is 1 or 3 ? Amber : White);
        Text(14, 140, 14, $"OUTER {(h.OuterOpen > 0.9 ? "OPEN" : h.OuterOpen < 0.1 ? "SHUT" : "MOVING")}   INNER {(h.InnerOpen > 0.9 ? "OPEN" : h.InnerOpen < 0.1 ? "SHUT" : "MOVING")}", Grey);
        if (Button(14, 176, g.VW - 28, 54, h.Airlock == 2 ? "CYCLE OUT" : h.Airlock == 0 ? "OPEN / CYCLE IN" : "CYCLING...", h.Airlock is 0 or 2)) { Cycle(s); Toast("cycling"); }
        Fill(14, 248, g.VW - 28, 1, Rule);
        Text(14, 260, 14, "CABIN", Grey);
        Text(14, 278, 18, $"{h.Kpa:0} kPa  {h.TempC:0} C  crew {h.Crew}", White);
        Text(14, 306, 14, h.Status, h.Status == "NOMINAL" ? Green : Red);
        Text(14, g.VH - 26, 13, Fresh ? _toast : h.Powered ? "POWER OK" : "NO POWER", Fresh ? Amber : h.Powered ? Green : Red);
    }

    private static void Lock(Site s, Glass g)
    {
        Hab h = s.Hab!;
        Fill(0, 0, g.VW, g.VH, Bg);
        Text(14, 10, 20, "AIRLOCK CONTROL", White);
        Fill(14, 40, g.VW - 28, 1, Rule);
        Text(14, 52, 34, $"{ChamberKpa(h):0} kPa", ChamberKpa(h) > 5 ? Green : Amber);
        Bar(14, 98, g.VW - 28, 10, ChamberKpa(h) / 70, ChamberKpa(h) > 5 ? Green : Amber);
        Text(14, 118, 14, LockText(h), h.Airlock is 1 or 3 ? Amber : White);
        if (Button(14, 150, (g.VW - 36) / 2, 60, "TO CABIN", h.Airlock == 0)) { Cycle(s); Toast("pressurising"); }
        bool bare = MyKitten(s) is KittenEva bk && !HlsHelmet.HasHelmet(bk);
        if (Button(22 + (g.VW - 36) / 2, 150, (g.VW - 36) / 2, 60, bare ? "HELMET FIRST" : "TO SURFACE", h.Airlock == 2 && !bare)) { Cycle(s); Toast("depressurising"); }
        if (MyKitten(s) is KittenEva lk && Button(14, 280, g.VW - 28, 36, HlsHelmet.HasHelmet(lk) ? "HELMET OFF" : "HELMET ON", true, !HlsHelmet.HasHelmet(lk), 14)) HlsHelmet.Toggle(lk);
        Text(14, 230, 14, "Suits on before depressurising.", Grey);
        Text(14, 252, 14, $"cabin {h.Kpa:0} kPa, O2 {h.O2Kg:0.0} kg, CO2 {h.Co2Ppm:0} ppm", Grey);
        Text(14, g.VH - 26, 13, Fresh ? _toast : h.Status, Fresh ? Amber : h.Status == "NOMINAL" ? Green : Red);
    }

    private static void Cabin(Site s, Glass g)
    {
        Hab h = s.Hab!;
        Fill(0, 0, g.VW, g.VH, Bg);
        Text(14, 10, 20, s.Name.ToUpperInvariant(), White);
        Text(g.VW - 14, 14, 15, h.Status, h.Status == "NOMINAL" ? Green : Red, 1);
        Fill(14, 40, g.VW - 28, 1, Rule);
        Text(14, 50, 16, $"{h.Kpa:0} kPa   {h.TempC:0} C   CO2 {h.Co2Ppm:0}", White);
        float bw = (g.VW - 42) / 3;
        if (Button(14, 84, bw, 50, h.Lights ? "LIGHTS ON" : "LIGHTS OFF", true, h.Lights)) h.Lights = !h.Lights;
        if (Button(21 + bw, 84, bw, 50, h.HeaterOn ? "HEAT ON" : "HEAT OFF", true, h.HeaterOn)) h.HeaterOn = !h.HeaterOn;
        if (Button(28 + 2 * bw, 84, bw, 50, h.ScrubberOn ? "SCRUB ON" : "SCRUB OFF", true, h.ScrubberOn)) h.ScrubberOn = !h.ScrubberOn;
        Text(14, 150, 14, "AIRLOCK", Grey);
        Text(14, 168, 15, LockText(h), h.Airlock is 1 or 3 ? Amber : White);
        if (Button(14, 196, g.VW - 28, 50, h.Airlock == 0 ? "CYCLE IN" : h.Airlock == 2 ? "OPEN INNER / CYCLE OUT" : "CYCLING...", h.Airlock is 0 or 2)) { Cycle(s); Toast("cycling"); }
        if (MyKitten(s) is KittenEva mk)
        {
            bool helm = HlsHelmet.HasHelmet(mk);
            if (Button(g.VW - 150, 146, 136, 40, helm ? "HELMET OFF" : "HELMET ON", true, !helm, 14)) { HlsHelmet.Toggle(mk); Toast(helm ? "helmet off" : "helmet on"); }
        }
        Text(14, g.VH - 26, 13, Fresh ? _toast : $"battery {h.GridStoredJ / 3.6e6:0.0} kWh   {(h.Powered ? "power ok" : "NO POWER")}", Fresh ? Amber : h.Powered ? Grey : Red);
    }

    /// <summary>Seated: the base computer's canvas drawn in a rectangle in the middle of the view (a homography onto the screen's own rectangle),
    /// worked with the mouse as the glass is.</summary>
    private static void Terminal(Site s, IGameViewport vp, float2 mouse, bool clickRaw)
    {
        Glass g = Glasses.First(x => x.Kind == "desk");
        float vw = vp.Size.X * 0.66f, vh = vw * g.VH / g.VW;
        if (vh > vp.Size.Y * 0.8f) { vh = vp.Size.Y * 0.8f; vw = vh * g.VW / g.VH; }
        float x0 = vp.Position.X + (vp.Size.X - vw) / 2, y0 = vp.Position.Y + (vp.Size.Y - vh) / 2;
        Span<double> src = stackalloc double[] { 0, 0, g.VW, 0, g.VW, g.VH, 0, g.VH };
        Span<double> dst = stackalloc double[] { x0, y0, x0 + vw, y0, x0 + vw, y0 + vh, x0, y0 + vh };
        if (!Homography(src, dst, _h) || !Homography(dst, src, _hi)) return;
        if (!_fontReadyOnce) { _font = HlsScreens.UiFont(); _tex = _font.ContainerAtlas.TexRef; _fontReadyOnce = true; }
        _pxPerV = vw / g.VW;
        double mw = _hi[6] * mouse.X + _hi[7] * mouse.Y + 1;
        float mx = (float)((_hi[0] * mouse.X + _hi[1] * mouse.Y + _hi[2]) / mw), my = (float)((_hi[3] * mouse.X + _hi[4] * mouse.Y + _hi[5]) / mw);
        bool on = mx >= 0 && my >= 0 && mx <= g.VW && my <= g.VH;
        _mx = on ? mx : -1; _my = on ? my : -1;
        _click = on && clickRaw;
        Fill(-14, -14, g.VW + 28, g.VH + 28, Bezel);
        Desk(s, g, ChairLocal);
    }

    private static bool _fontReadyOnce;

    /// <summary>The laptop by the keyboard: the robots, always there (user 11-10: "no veo útil un portátil que no hace nada").</summary>
    private static void Laptop(Site s, Glass g)
    {
        Fill(0, 0, g.VW, g.VH, Bg);
        Text(12, 8, 18, "OPTIMUS", White);
        int outN = Optimus.AllBots().Count(b => b.At != Optimus.Where.Seat);
        Text(g.VW - 12, 12, 13, $"{outN} out, {BaseJobs.Jobs.Count} at work", Grey, 1);
        Fill(12, 34, g.VW - 24, 1, Rule);
        float y = 42;
        foreach (Optimus.Bot b in Optimus.AllBots().Take(14))
        {
            Text(12, y, 14, b.Name, White);
            Bar(70, y + 4, 90, 9, b.Battery, b.Battery > 0.3 ? Green : b.Battery > 0.15 ? Amber : Red);
            BaseJobs.Job? j = BaseJobs.Of(b);
            string doing = b.At == Optimus.Where.Seat ? (b.Lunar ? "in its dock" : "in its crate") : j?.What ?? b.Task.ToLowerInvariant();
            Text(170, y, 13, doing.Length > 44 ? doing[..44] + "..." : doing, Grey);
            y += 20;
        }
    }

    /// <summary>The controlled kitten, if it is in this habitat (cabin or airlock).</summary>
    private static KittenEva? MyKitten(Site s) => Program.ControlledVehicle is KittenEva k && !Optimus.Is(k) && Zone(s.ToLocal(Optimus.CcfOf(k))) >= 1 ? k : null;

    // ------------------------------------------------------------------ the computer
    private static readonly string[] Pages = { "HOME", "LIFE", "POWER", "AIRLOCK", "OPTIMUS", "SCIENCE", "DOCS" };

    private static void Desk(Site s, Glass g, double3 camL)
    {
        Hab h = s.Hab!;
        Fill(0, 0, g.VW, g.VH, Bg);
        // the bar: the habitat, the time, the pages, sit / stand
        Text(18, 12, 22, $"{s.Name.ToUpperInvariant()}  -  BASE COMPUTER", White);
        Text(g.VW - 18, 16, 16, h.Status, h.Status == "NOMINAL" ? Green : Red, 1);
        float tx = 18;
        foreach (string p in Pages)
        {
            float tw = TextW(15, p) + 26;
            if (Button(tx, 46, tw, 34, p, true, _page == p, 15)) _page = p;
            tx += tw + 6;
        }
        // from the kitten, not the camera (11-10: in the third-person view the camera was never "at the chair")
        double toChair = Program.ControlledVehicle is KittenEva kc ? ToChair(s, kc) : 99;
        if (Seated) { if (Button(g.VW - 150, 46, 132, 34, "STAND UP", true, false, 15)) Stand(); }
        else if (Program.ControlledVehicle is KittenEva kv && !Optimus.Is(kv) && toChair < 1.6) { if (Button(g.VW - 110, 46, 92, 34, "SIT", true, false, 15)) Sit(s, kv); }
        Fill(18, 88, g.VW - 36, 1, Rule);
        float y0 = 100;
        switch (_page)
        {
            case "HOME": Home(s, h, g, y0); break;
            case "LIFE": Life(s, h, g, y0); break;
            case "POWER": PowerPage(s, h, g, y0); break;
            case "AIRLOCK": AirlockPage(s, h, g, y0); break;
            case "OPTIMUS": OptimusPage(s, g, y0); break;
            case "SCIENCE": Science(s, h, g, y0); break;
            default: Docs(g, y0); break;
        }
        Text(18, g.VH - 26, 14, Fresh ? _toast : Seated ? "seated at the base computer - Esc to stand up" : "walk to the chair and press SIT to work here", Fresh ? Amber : Grey);
    }

    private static void Tile(float x, float y, float w, float hgt, string label, string value, ImColor8 c, string sub = "")
    {
        Fill(x, y, w, hgt, Card);
        Text(x + 14, y + 10, 14, label, Grey);
        Text(x + 14, y + 32, 30, value, c);
        if (sub.Length > 0) Text(x + 14, y + hgt - 26, 13, sub, Grey);
    }

    private static void Home(Site s, Hab h, Glass g, float y)
    {
        float w = (g.VW - 36 - 30) / 4, th = 120;
        Tile(18, y, w, th, "CABIN PRESSURE", $"{h.Kpa:0} kPa", h.Kpa > 60 ? Green : Red, "target 70 kPa, 30 % O2");
        Tile(28 + w, y, w, th, "OXYGEN", $"{h.O2Kg:0.0} kg", h.O2Kg > 15 ? Green : Amber, $"bottles {h.O2StoreKg:0} kg");
        Tile(38 + 2 * w, y, w, th, "CO2", $"{h.Co2Ppm:0} ppm", h.Co2Ppm < 2500 ? Green : h.Co2Ppm < 5000 ? Amber : Red, h.ScrubberOn ? "scrubber on" : "scrubber OFF");
        Tile(48 + 3 * w, y, w, th, "TEMPERATURE", $"{h.TempC:0} C", h.TempC > 15 && h.TempC < 27 ? Green : Amber, h.HeaterOn ? "heater on" : "heater OFF");
        y += th + 10;
        Tile(18, y, w, th, "CREW INSIDE", $"{h.Crew}", White, "beds for four");
        Tile(28 + w, y, w, th, "POWER IN", $"{h.PowerIn / 1000:0.0} kW", h.PowerIn > 0 ? Green : Amber, $"use {h.PowerUse / 1000:0.0} kW");
        Tile(38 + 2 * w, y, w, th, "STORED", $"{h.GridStoredJ / 3.6e6:0} kWh", h.GridStoredJ > 0 ? Green : Red, $"of {h.GridCapJ / 3.6e6:0} kWh");
        Tile(48 + 3 * w, y, w, th, "AIRLOCK", h.Airlock switch { 0 => "OUT", 2 => "IN", _ => "CYCLE" }, h.Airlock is 1 or 3 ? Amber : White, LockText(h).ToLowerInvariant());
        y += th + 14;
        var alerts = new List<string>();
        if (!h.Powered) alerts.Add("NO POWER: lay the cables to a solar array / battery bank");
        if (h.Co2Ppm > 5000) alerts.Add("CO2 HIGH: check the scrubber and the power");
        if (h.O2StoreKg < 10) alerts.Add("OXYGEN BOTTLES LOW");
        if (h.TempC < 10) alerts.Add("CABIN COLD");
        int robotsOut = Optimus.AllBots().Count(b => b.At == Optimus.Where.Out);
        Text(18, y, 16, alerts.Count == 0 ? "ALL SYSTEMS NOMINAL" : "ALERTS", alerts.Count == 0 ? Green : Red);
        y += 24;
        foreach (string a in alerts.Take(4)) { Text(18, y, 15, "- " + a, Amber); y += 22; }
        Text(18, y + 6, 14, $"{Sites.Count(x => x.Complete && x.Kind != "zone")} buildings done, {Sites.Count(x => !x.Complete)} being built, {robotsOut} Optimus outside, {BaseJobs.Jobs.Count} at work", Grey);
    }

    private static void Graph(float x, float y, float w, float hgt, List<float> v, float lo, float hi, ImColor8 c, string label)
    {
        Fill(x, y, w, hgt, Card);
        Text(x + 10, y + 6, 13, label, Grey);
        if (v.Count < 2) return;
        for (int i = 1; i < v.Count; i++)
        {
            float x0 = x + (i - 1) * w / 89, x1 = x + i * w / 89;
            float y0 = y + hgt - 6 - (hgt - 26) * Math.Clamp((v[i - 1] - lo) / (hi - lo), 0, 1), y1 = y + hgt - 6 - (hgt - 26) * Math.Clamp((v[i] - lo) / (hi - lo), 0, 1);
            Line(x0, y0, x1, y1, c, 2f);
        }
        Text(x + w - 10, y + 6, 13, $"{v[^1]:0}", c, 1);
    }

    private static void Life(Site s, Hab h, Glass g, float y)
    {
        Hist.TryGetValue(s.Id, out History? hs);
        hs ??= new History();
        float half = (g.VW - 46) / 2;
        Graph(18, y, half, 150, hs.Kpa, 0, 80, Green, "PRESSURE kPa (15 min)");
        Graph(28 + half, y, half, 150, hs.Co2, 0, 6000, Amber, "CO2 ppm");
        Graph(18, y + 160, half, 150, hs.Temp, -40, 40, Blue, "TEMPERATURE C");
        Fill(28 + half, y + 160, half, 150, Card);
        float bx = 40 + half, by = y + 172;
        Text(bx, by, 15, $"O2 {h.O2Kg:0.0} kg in the cabin, {h.O2StoreKg:0} kg in the bottles", White);
        Text(bx, by + 24, 15, $"crew breathing: {h.Crew}  ({h.Crew * 0.84:0.0} kg O2 a day)", Grey);
        if (Button(bx, by + 56, 150, 44, h.ScrubberOn ? "SCRUBBER ON" : "SCRUBBER OFF", true, h.ScrubberOn, 14)) h.ScrubberOn = !h.ScrubberOn;
        if (Button(bx + 160, by + 56, 140, 44, h.HeaterOn ? "HEATER ON" : "HEATER OFF", true, h.HeaterOn, 14)) h.HeaterOn = !h.HeaterOn;
        if (Button(bx + 310, by + 56, 140, 44, h.Lights ? "LIGHTS ON" : "LIGHTS OFF", true, h.Lights, 14)) h.Lights = !h.Lights;
        if (Button(bx, by + 108, 300, 30, "RUN A LEAK TEST (60 s)", h.Kpa > 50, false, 14)) { _leakUntil = KsaBridge.Now + 60; _leakStart = h.Kpa; Toast("leak test running"); }
        if (_leakUntil > 0) Text(bx + 310, by + 114, 14, KsaBridge.Now < _leakUntil ? $"testing {(_leakUntil - KsaBridge.Now):0} s" : $"leak {Math.Abs(_leakStart - h.Kpa) * 60:0.00} kPa/h - PASS", KsaBridge.Now < _leakUntil ? Amber : Green);
    }

    private static double _leakUntil, _leakStart;

    private static void PowerPage(Site s, Hab h, Glass g, float y)
    {
        BasePower.Net? n = BasePower.NetOf(s);
        Tile(18, y, 260, 110, "GENERATING", $"{(n?.Gen ?? 0) / 1000:0.0} kW", (n?.Gen ?? 0) > 0 ? Green : Amber, "solar arrays on this network");
        Tile(288, y, 260, 110, "USING", $"{(n?.Load ?? 0) / 1000:0.0} kW", White, "habitats on this network");
        Tile(558, y, 260, 110, "STORED", $"{(n?.StoredJ ?? 0) / 3.6e6:0.0} kWh", Green, $"of {(n?.CapJ ?? 0) / 3.6e6:0} kWh");
        double hrs = n != null && n.Load > n.Gen && n.Load > 0 ? n.StoredJ / (n.Load - n.Gen) / 3600 : double.PositiveInfinity;
        Tile(828, y, 274, 110, "AUTONOMY", double.IsInfinity(hrs) ? "CHARGING" : $"{hrs:0} h", double.IsInfinity(hrs) || hrs > 24 ? Green : Amber, "at the present load");
        y += 124;
        Text(18, y, 15, "ON THIS NETWORK", Grey);
        y += 24;
        foreach (Site o in n?.Sites ?? new List<Site> { s })
        {
            string what = o.Bp.Power > 0 ? $"solar {o.Bp.Power * SunFactor(o) / 1000:0.0} kW" : o.Bp.StorageJ > 0 ? $"battery {o.StoredJ / 3.6e6:0} / {o.Bp.StorageJ / 3.6e6:0} kWh" : o.Hab != null ? $"habitat, uses {o.Hab.PowerUse / 1000:0.0} kW" : "";
            Text(30, y, 16, $"{o.Name}", White);
            Text(330, y, 16, o.Complete ? what : "being built", o.Complete ? Grey : Amber);
            if (o.Bp.StorageJ > 0) Bar(700, y + 4, 300, 10, o.StoredJ / o.Bp.StorageJ, Green);
            y += 24;
        }
        y += 8;
        Text(18, y, 15, $"CABLES: {BasePower.Cables.Count(c => c.Done)} connected, {BasePower.Cables.Count(c => !c.Done)} being laid", Grey);
        y += 24;
        foreach (BasePower.Cable c in BasePower.Cables.Take(6))
        {
            Text(30, y, 14, $"cable {c.Id}: {Sites.FirstOrDefault(x => x.Id == c.A)?.Name} - {Sites.FirstOrDefault(x => x.Id == c.B)?.Name}", White);
            Bar(520, y + 4, 300, 9, c.Laid / Math.Max(1, c.Length), c.Done ? Green : Amber);
            Text(830, y, 14, $"{c.Laid:0}/{c.Length:0} m", Grey);
            y += 22;
        }
    }

    private static void AirlockPage(Site s, Hab h, Glass g, float y)
    {
        Tile(18, y, 340, 130, "CHAMBER", $"{ChamberKpa(h):0} kPa", ChamberKpa(h) > 5 ? Green : Amber, LockText(h).ToLowerInvariant());
        Tile(368, y, 340, 130, "OUTER DOOR", h.OuterOpen > 0.9 ? "OPEN" : h.OuterOpen < 0.1 ? "SHUT" : "MOVING", White, "to the surface");
        Tile(718, y, 384, 130, "INNER DOOR", h.InnerOpen > 0.9 ? "OPEN" : h.InnerOpen < 0.1 ? "SHUT" : "MOVING", White, "to the cabin");
        y += 150;
        if (Button(18, y, 420, 70, "CYCLE TO THE CABIN", h.Airlock == 0)) { Cycle(s); Toast("pressurising the airlock"); }
        if (Button(458, y, 420, 70, "CYCLE TO THE SURFACE", h.Airlock == 2)) { Cycle(s); Toast("depressurising the airlock"); }
        y += 90;
        Text(18, y, 15, "One door open at a time. A cycle takes 12 s and pumps 90 % of the air back into the cabin.", Grey);
        Text(18, y + 24, 15, "The Optimus cycle it by themselves when they need to go through.", Grey);
    }

    private static void OptimusPage(Site s, Glass g, float y)
    {
        Text(18, y, 14, "UNIT", Grey); Text(130, y, 14, "BATTERY", Grey); Text(330, y, 14, "TEMP", Grey); Text(420, y, 14, "DOING", Grey);
        y += 22;
        foreach (Optimus.Bot b in Optimus.AllBots().Take(16))
        {
            BaseJobs.Job? j = BaseJobs.Of(b);
            Text(18, y, 16, $"{b.Name}", White);
            Bar(130, y + 4, 140, 11, b.Battery, b.Battery > 0.3 ? Green : b.Battery > 0.15 ? Amber : Red);
            Text(278, y, 14, $"{b.Battery * 100:0}%", Grey);
            Text(330, y, 15, $"{b.TempC:0} C", b.TempC > -30 && b.TempC < 60 ? White : Amber);
            string doing = b.At == Optimus.Where.Seat ? (b.Lunar ? "in its dock, charging" : "in its crate, charging") : j?.What ?? b.Task.ToLowerInvariant();
            if (b.Hold) doing = "[hold] " + doing;
            Text(420, y, 14, doing.Length > 44 ? doing[..44] + "..." : doing, Grey);
            if (b.At == Optimus.Where.Out)
            {
                if (Button(g.VW - 260, y - 3, 76, 24, b.Hold ? "AUTO" : "HOLD", true, false, 12)) { if (b.Hold) BaseJobs.Auto(new[] { b }); else BaseJobs.Stop(new[] { b }); }
                if (Button(g.VW - 178, y - 3, 76, 24, "CHARGE", true, false, 12)) Toast(Optimus.GoCharge(b));
                if (Button(g.VW - 96, y - 3, 76, 24, "RECALL", true, false, 12)) Toast(Optimus.Recall(b));
            }
            y += 28;
        }
    }

    // science: what the base measures by itself, and experiments to run
    private static readonly (string Name, double Seconds, string Result)[] Experiments =
    {
        ("Regolith sintering test (solar furnace)", 120, "Sintered at 1120 C: compressive strength 28 MPa - good enough for footings and blocks."),
        ("Oxygen yield of local regolith", 180, "Molten electrolysis sample: 41 % O2 by mass, 13 % Fe, 4 % Ti - a fine smelter feedstock."),
        ("Habitat shell thermal cycling", 90, "Day/night cycle -170 C to +110 C outside, cabin held 21 C at 0.6 kW heating."),
        ("Dust adhesion on solar wings", 60, "1.8 % output loss a month from electrostatic dust: clean the wings monthly."),
    };
    private static int _expRunning = -1;
    private static double _expEnd;
    private static readonly bool[] ExpDone = new bool[4];

    private static void Science(Site s, Hab h, Glass g, float y)
    {
        // radiation: the open surface (GCR + solar), behind the shell, and what the crew has taken in
        double outside = 57, inside = 57 * 0.55;
        Tile(18, y, 260, 110, "RADIATION OUTSIDE", $"{outside:0} uSv/h", Amber, "galactic cosmic rays");
        Tile(288, y, 260, 110, "INSIDE THE SHELL", $"{inside:0} uSv/h", Green, "regolith cover: much less");
        double ground = 120 * SunFactor(s) - 140 * (1 - SunFactor(s));
        Tile(558, y, 260, 110, "GROUND SURFACE", $"{ground:0} C", White, $"at 30 cm: -20 C");
        Tile(828, y, 274, 110, "SEISMOMETER", "QUIET", Green, "moonquakes logged: 0");
        y += 122;
        // the seismometer trace
        Fill(18, y, g.VW - 36, 70, Card);
        double t = Environment.TickCount64 / 1000.0;
        for (int i = 1; i < 200; i++)
        {
            float x0 = 18 + (i - 1) * (g.VW - 36) / 199f, x1 = 18 + i * (g.VW - 36) / 199f;
            double a0 = Math.Sin((t * 3 + i - 1) * 0.9) * Math.Sin((t + i - 1) * 0.13) * 6, a1 = Math.Sin((t * 3 + i) * 0.9) * Math.Sin((t + i) * 0.13) * 6;
            Line(x0, y + 35 + (float)a0, x1, y + 35 + (float)a1, Blue, 1.4f);
        }
        y += 82;
        Text(18, y, 15, "EXPERIMENTS", Grey);
        if (Econ.Money.On && Button(g.VW - 400, y - 8, 380, 28, Econ.Findings.Label, Econ.Findings.Waiting >= 1, false, 14)) Toast($"results sent: +{Econ.Money.Str(Econ.Findings.Send("habitat"))}");
        y += 24;
        for (int i = 0; i < Experiments.Length; i++)
        {
            var (name, secs, result) = Experiments[i];
            Text(18, y, 16, name, White);
            if (_expRunning == i)
            {
                double left = _expEnd - KsaBridge.Now;
                if (left <= 0) { ExpDone[i] = true; _expRunning = -1; if (Econ.Money.On) Econ.Findings.TestDone(name); Toast("experiment done"); }
                else Bar(560, y + 4, 300, 12, 1 - left / secs, Amber);
            }
            else if (Econ.Money.On && Econ.Findings.TestReadyIn(name) is > 0 and var wait) Text(g.VW - 20, y, 14, $"again in {KittenJeb.Util.Dur.Of(wait)}", Grey, 1);
            else if ((Econ.Money.On || !ExpDone[i]) && Button(g.VW - 160, y - 4, 140, 28, "RUN", _expRunning < 0, false, 13)) { _expRunning = i; _expEnd = KsaBridge.Now + secs; }
            y += 24;
            if (ExpDone[i]) { Text(30, y, 14, result, Green); y += 22; }
            y += 6;
        }
    }

    private static readonly string[][] DocPages =
    {
        new[] { "THE BASE", "Each habitat is a rigid vault on a compacted pad: 5.5 x 9 m, 70 kPa, 30 % oxygen.", "Power comes only through the cables: solar arrays charge the battery banks,",
                "the banks feed the habitats at night. The Optimus build, haul and lay the cables;", "the base computer shows everything and runs the habitat." },
        new[] { "AIRLOCK", "One door open at a time. CYCLE TO THE SURFACE pumps the chamber down in 12 s;", "suits on before. CYCLE TO THE CABIN fills it again.",
                "The panels outside, in the chamber and in the cabin do the same.", "The Optimus cycle it themselves when they need to go through." },
        new[] { "LIFE SUPPORT", "Each crew member breathes 0.84 kg of O2 a day and gives off 1 kg of CO2.", "The scrubber (0.3 kW) holds CO2 near 400 ppm; above 5000 ppm: alarm.",
                "The bottles top the cabin's oxygen up. The heater holds 21 C (0.6 kW).", "Without power: no scrubbing, no heat - the cabin cools fast in the lunar night." },
        new[] { "POWER", "A solar array of 4 trackers gives about 5 kW in sunlight.", "A battery bank (sodium-ion, lunar sodium and iron) stores 400 kWh.",
                "A habitat uses 0.4 to 1.5 kW: one bank carries it through the 14-day night", "only with more banks - plan two for each habitat." },
        new[] { "OPTIMUS", "14 robots in each crate, a rack of tools over their places, two pallet jacks.", "They take the work by priority and distance: the workers fit, the haulers bring.",
                "RTS: select robots, right click a site to send them there; STOP WORK / AUTO WORK.", "They charge in their crate or at its flank ports when low." },
    };

    private static void Docs(Glass g, float y)
    {
        string[] page = DocPages[_docPage % DocPages.Length];
        Text(18, y, 26, page[0], White);
        y += 44;
        for (int i = 1; i < page.Length; i++) { Text(18, y, 18, page[i], Grey); y += 30; }
        if (Button(18, g.VH - 80, 140, 36, "< PREVIOUS")) _docPage = (_docPage + DocPages.Length - 1) % DocPages.Length;
        if (Button(170, g.VH - 80, 140, 36, "NEXT >")) _docPage = (_docPage + 1) % DocPages.Length;
        Text(330, g.VH - 72, 15, $"page {_docPage % DocPages.Length + 1} of {DocPages.Length}", Grey);
    }

    // ------------------------------------------------------------------ sitting at the desk: the view from the chair, the kitten hidden in it
    public static bool Seated { get; private set; }
    private static Site? _seatSite;
    private static KittenEva? _seatKitten;
    private static CameraMode _prevMode = CameraMode.Orbit;

    private static readonly double[] SuitX = BaseCatalog.SuitX;

    private static readonly ImColor8 RingC = new(140, 220, 255, 200), RingLit = new(255, 230, 120, 255), RingBack = new(10, 14, 20, 190);

    /// <summary>The suit stations as in the ship (user 11-11, HlsInteract): a kitten within reach sees a ring on each; under the mouse it lights and
    /// says what it does; a click puts the helmet on or takes it off (off only in the pressurised cabin).</summary>
    private static void SuitRings(Camera cam, IGameViewport vp, float2 origin, float2 mouse, bool click)
    {
        if (Program.ControlledVehicle is not KittenEva k || Optimus.Is(k) || Seated) return;
        foreach (Site s in Sites)
        {
            if (s.Hab is null || !s.Bp.Habitat || s.Stage <= s.StageIndex(st => st.Name == "Interior")) continue;
            if (BodyOf(s) is not Celestial body || BaseDraw.SiteToEgo(cam, s, body) is not double4x4 w) continue;
            double3 kl = s.ToLocal(Optimus.CcfOf(k));
            if (Zone(kl) < 1) continue;
            (double3 at, float2 sp)? hot = null;
            float best = 26 * 26;
            int station = 0;
            for (int i = 0; i < SuitX.Length; i++)
            {
                double sx = SuitX[i];
                double3 at = new(sx, BaseCatalog.HalfLen - 0.60, 0.85);        // on the hanging suit's chest
                if ((new double3(kl.X, kl.Y, 0.85) - at).Length() > 1.5) continue;
                double3 ego = double3.Transform(at, w);
                if (!cam.IsPointWithinFov(ego)) continue;
                float2 sp = origin + cam.EgoToScreen(ego);
                if (float.IsNaN(sp.X)) continue;
                _dl.AddCircle(sp, 9, RingC, 20, 2);
                float2 dm = sp - mouse;
                float d2 = dm.X * dm.X + dm.Y * dm.Y;
                if (d2 < best) { best = d2; hot = (at, sp); station = i; }
            }
            if (hot is not var (_, hs)) continue;
            bool helm = HlsHelmet.HasHelmet(k);
            bool canOff = Zone(kl) == 2 && s.Hab.Kpa >= 50;
            _dl.AddCircle(hs, 13, RingLit, 24, 3);
            string label = (helm && !canOff ? "Helmet on (cabin without pressure)" : HlsHelmet.StationLabel(k, station)) + "  [click]";
            float2 lt = hs + new float2(18, -9);
            _dl.AddRectFilled(lt - new float2(5, 3), lt + new float2(7.2f * label.Length + 5, 19), RingBack);
            _dl.AddText(lt, RingLit, label);
            if (click && (!helm || canOff))
            {
                HlsHelmet.Station(k, station);
                Log.Info($"Base: {k.Id} at suit station {station} of {s.Name}: helmet {HlsHelmet.HasHelmet(k)}, cabin suit {HlsHelmet.InCabinSuit(k)}");
            }
            return;
        }
    }          // BaseCatalog's two suit stations, by the inner door

    private static double ToChair(Site s, KittenEva k)
    {
        double3 l = s.ToLocal(Optimus.CcfOf(k));
        return Math.Abs(l.Z) > 1.5 ? 99 : new double2(l.X - ChairLocal.X, l.Y - ChairLocal.Y).Length();
    }

    /// <summary>Y (HlsCrew's key, user 11-10 "le doy a Y al escritorio y no me siento"): stands up if seated; sits the kitten at a habitat's computer
    /// when it is by the chair (1.6 m) and the desk is built. True: handled here.</summary>
    public static bool YKey(KittenEva k)
    {
        if (Seated) { Stand("Y"); return true; }
        if (Optimus.Is(k)) return false;
        foreach (Site s in Sites)
        {
            if (s.Hab is null || !s.Bp.Habitat) continue;
            int interior = s.StageIndex(st => st.Name == "Interior");
            if (s.Stage <= interior) continue;
            // a suit station (user 11-11: the helmet only on the panels): Y by it puts the helmet on or takes it off - only in the pressurised cabin
            double3 l = s.ToLocal(Optimus.CcfOf(k));
            foreach (double sx in SuitX)
                if (Math.Abs(l.Z) < 1.5 && new double2(l.X - sx, l.Y - (BaseCatalog.HalfLen - 0.08)).Length() < 1.1)
                {
                    bool helm = HlsHelmet.HasHelmet(k);
                    if (helm && (Zone(l) != 2 || s.Hab!.Kpa < 50)) { Toast("cabin not pressurised - helmet stays on"); return true; }
                    HlsHelmet.Toggle(k);
                    Toast(helm ? "helmet off - stowed at the suit station" : "helmet on");
                    Log.Info($"Base: {k.Id} {(helm ? "took off" : "put on")} the helmet at the suit station of {s.Name}");
                    return true;
                }
            if (ToChair(s, k) > 1.6) continue;
            Sit(s, k);
            return true;
        }
        return false;
    }

    private static void Sit(Site s, KittenEva k)
    {
        // seated (user 11-10: the SIT button did nothing - KSA keeps the kitten's own camera): the base computer opens big in the middle of the view
        _seatSite = s; _seatKitten = k; Seated = true;
        Toast("seated at the base computer");
        Log.Info($"Base: {k.Id} sat at the computer of {s.Name}");
    }

    public static void Stand(string why = "stand up")
    {
        if (!Seated) return;
        Log.Info($"Base: {_seatKitten?.Id} stood up from the computer ({why})");
        Seated = false;
        _seatSite = null; _seatKitten = null;
    }

    /// <summary>The view from the chair (FixedController prefix).</summary>
    private static bool CameraPrefix(FixedController __instance)
    {
        if (true || !Seated || _seatSite is not Site s || BodyOf(s) is not Celestial body) return true;
        try
        {
            doubleQuat ccf2Cce = body.GetCcf2Cce();
            double3 eye = s.ToCcf(EyeLocal), look = s.ToCcf(new double3(-2.17, -0.3, 1.20));
            double3 up = s.Up;
            double3 dir = double3.Normalize(look - eye);
            double3 right = double3.Normalize(double3.Cross(dir, up));
            __instance.Camera.PositionEcl = body.GetPositionEcl() + eye.Transform(ccf2Cce);
            __instance.Camera.LocalRotation = Camera.LookAtRotation(dir.Transform(ccf2Cce), double3.Cross(right, dir).Transform(ccf2Cce));
            return false;
        }
        catch { return true; }
    }

    private static int _camFixes;

    private static Exception? CameraFinalizer(FixedController __instance, Exception? __exception)
    {
        if (__exception is not DivideByZeroException) return __exception;
        try
        {
            double3 d = __instance.CameraRotation;
            __instance.CameraRotation = d.LengthSquared() < 1e-12 ? new double3(0.6, 0.0, -0.8) : double3.Normalize(d + new double3(0.013, 0.021, 0.0));
        }
        catch { }
        if (_camFixes++ < 5) Log.Warn($"camera: KSA's fixed camera divided by zero (degenerate direction) - tipped it and carried on ({_camFixes})");
        return null;
    }

    /// <summary>The seated kitten is not drawn (the camera is in its head); it stays put in the chair's place.</summary>
    private static bool KittenDrawPrefix(KittenRenderable __instance) => true;

    public static void Apply(Harmony h)
    {
        try
        {
            h.Patch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }), prefix: new HarmonyMethod(typeof(HabScreens), nameof(CameraPrefix)));
            // KSA's own fixed camera throws DivideByZero when its direction is zero or straight along the frame's up (the RTS view looks
            // straight down; a save loaded from it crashed the game 11-18 19:50): caught, the direction tipped a little, the game goes on
            h.Patch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }), finalizer: new HarmonyMethod(typeof(HabScreens), nameof(CameraFinalizer)));
            h.Patch(AccessTools.Method(typeof(KittenRenderable), nameof(KittenRenderable.UpdateRenderData)), prefix: new HarmonyMethod(typeof(HabScreens), nameof(KittenDrawPrefix)));
        }
        catch (Exception ex) { Log.Error("Base screens: hooks failed", ex); }
    }
}
