using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The base's window (BASE button in the RTS view) and placing things on the ground in the RTS view:
/// a stockpile zone is dragged out on the ground; a building's blueprint follows the mouse (Q/E turn it), green where it fits, left click to place.
/// The window: what to build, every site with its stage, priority (1 first .. 5 last), pause, remove; the habitats' air, power and airlock;
/// the robots' jobs; the stockpiles and the tool racks; and the DEBUG switches (user 11-10: build without materials, at once, fill the stockpiles).
/// </summary>
internal static partial class BaseUi
{
    public static bool Visible;
    private static readonly Dictionary<int, ImInputString> NameBufs = new();
    public static bool Placing => _placing.Length > 0;
    private static string _placing = "";          // "", "zone:Raw", "habitat", "solar"
    private static bool _dragging;
    private static double3 _dragA;
    private static double _yaw;                   // the blueprint's turn from the view's ahead
    private static string _msg = "";
    private static double _msgUntil;
    private static int _spawnItem = 1, _spawnCount = 10;

    internal static string Message => _msg.Length > 0 && Environment.TickCount64 / 1000.0 < _msgUntil ? _msg : "";
    internal static string PlacingWhat => _placing;
    internal static void Place(string id, string say) { _placing = id; _yaw = 0; Say(say); }
    internal static void CancelPlacing() => _placing = "";
    internal static void Say(string m)
    {
        double now = Environment.TickCount64 / 1000.0;
        _msg = m; _msgUntil = now + 5; Log.Info("Base: " + m);
        // the feed (11-19, the game HUD's notifications): the same message again counts up instead of stacking
        if (Feed.Count > 0 && Feed[^1].Text == m) Feed[^1] = (m, now, Feed[^1].N + 1);
        else { Feed.Add((m, now, 1)); if (Feed.Count > 8) Feed.RemoveAt(0); }
    }

    /// <summary>The latest messages (GameHud shows the young ones as notifications): text, when, how many times in a row.</summary>
    internal static readonly List<(string Text, double At, int N)> Feed = new();

    // ------------------------------------------------------------------ the RTS view: its BASE button and the placing
    /// <summary>Called by StarAntRts every frame while its view is on; true while placing (the mouse is ours, not the units').</summary>
    public static bool RtsFrame(Camera cam, IGameViewport vp, ImDrawListPtr dl, float2 mouse, bool overButton)
    {
        float2 p = vp.Position;
        // a column of its own right of everything StarAntRts draws (LIFT / SET DOWN beside RTS, RAISE under it end at centre + 248):
        // at +90 the button, its note and STOP / AUTO WORK sat on SET DOWN and RAISE (user 12-22)
        float bx = p.X + vp.Size.X * 0.5f + 260, by = p.Y + 78;
        bool over = mouse.X >= bx && mouse.X <= bx + 90 && mouse.Y >= by && mouse.Y <= by + 34;
        dl.AddQuadFilled(new float2(bx, by), new float2(bx + 90, by), new float2(bx + 90, by + 34), new float2(bx, by + 34),
            Visible ? new ImColor8(60, 140, 230, 240) : new ImColor8(26, 30, 34, over ? (byte)245 : (byte)205));
        dl.AddText(new float2(bx + 18, by + 9), new ImColor8(255, 255, 255, 255), "BASE *");
        dl.AddText(new float2(bx, by + 38), new ImColor8(255, 190, 90, 230), "* EXPERIMENTAL, IN DEVELOPMENT");
        if (over && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { Visible = !Visible; return true; }
        using (Perf.T("hud.tankpick")) GameHud.HoverTank = _placing.Length == 0 && !overButton && !ImGui.GetIO().WantCaptureMouse && StarAntRts.Body is Celestial hb ? TankUnder(cam, hb, mouse) : 0;
        // what every robot and machine is doing, over its head (11-19)
        using (Perf.T("hud.tags")) if (StarAntRts.Body is Celestial tagBody) WorkTags.Draw(cam, dl, mouse, tagBody);
        bool hud;
        using (Perf.T("hud.game")) hud = GameHud.Draw(vp, dl, mouse);       // the game HUD: resources, the build bar, the colony panel (user 11-12)
        // robots selected: take them off the work, or give them back to it (user 11-10)
        var sel = StarAntRts.SelectedOptimus();
        if (sel.Count > 0)
        {
            int held = sel.Count(b => b.Hold), sent = sel.Count(b => b.AssignedSite != 0);
            if (SmallBtn(dl, mouse, bx, by + 58, 110, "STOP WORK")) { Say($"{BaseJobs.Stop(sel)} robot(s) stopped: they stand by (AUTO WORK to give them back)"); return true; }
            if (SmallBtn(dl, mouse, bx + 116, by + 58, 110, "AUTO WORK")) { Say($"{BaseJobs.Auto(sel)} robot(s) back to work, wherever needed"); return true; }
            dl.AddText(new float2(bx, by + 90), new ImColor8(255, 255, 255, 220),
                $"{sel.Count} Optimus: {sel.Count - held - sent} on auto, {sent} sent to a site, {held} on hold   (right click a site: work there)");
            if (Hovering(mouse, bx, by + 58, 226, 28)) return true;
        }
        DrawOutlines(cam, vp, dl);
        if ((Visible || _placing == "pipe") && StarAntRts.Body is Celestial ob && _placing != "pipe") BaseFluids.Overlay(ob, dl, c => Screen(cam, ob, c), false);
        if (StarAntRts.Body is Celestial coreBody) CoreMarks(cam, coreBody, dl, mouse);
        MiningUi.DrawMap(cam, vp, dl, mouse);
        if (_placing.Length == 0 || _placing.StartsWith("zone:") || _placing.StartsWith("area:") || _placing.StartsWith("spawn:")) BaseDraw.Ghost = null;
        if (_placing.Length == 0) return over || hud;
        if (_placing == "pipe" && BaseFluids.Drawing && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) { BaseFluids.CancelTool(); Say("route dropped: click a port to start another"); return true; }
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsMouseClicked(ImGuiMouseButton.Right)) { _placing = ""; _dragging = false; BaseFluids.CancelTool(); return true; }
        if (overButton || ImGui.GetIO().WantCaptureMouse || hud && !_dragging) return true;
        if (!StarAntRts.GroundAt(cam, vp.Position, mouse, out double3 at) || StarAntRts.Body is not Celestial body) return true;
        double3 up = double3.Normalize(at);
        double3 ahead = StarAntRts.AheadCcf;
        double3 fwd = double3.Normalize(ahead * Math.Cos(_yaw) + double3.Cross(up, ahead) * Math.Sin(_yaw));
        if (!ImGui.GetIO().WantCaptureKeyboard)
        {
            if (ImGui.IsKeyDown(ImGuiKey.Q)) _yaw += 0.03;
            if (ImGui.IsKeyDown(ImGuiKey.E)) _yaw -= 0.03;
        }
        if (_placing == "demolish") return Demolish(cam, dl, mouse, at, body);
        if (_placing == "area:convert")
        {
            MiningWorld.Area? pa = MiningWorld.Areas.FirstOrDefault(a => a.Kind == "prospect" && a.Body == body.Id && a.Contains(at));
            if (pa != null)
            {
                double3 rx = pa.Right * pa.Hx, fy = pa.Fwd * pa.Hy;
                Poly(cam, body, dl, new[] { pa.Origin - rx - fy, pa.Origin + rx - fy, pa.Origin + rx + fy, pa.Origin - rx + fy }, new ImColor8(255, 160, 60, 255));
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { Say(MiningWorld.TurnIntoMine(pa)); _placing = ""; return true; }
            }
            dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), pa != null ? $"click: turn {pa.Name} into a mine zone ({MiningWorld.Coverage(pa) * 100:0} % mapped)" : "click a prospecting area (right click: cancel)");
            return true;
        }
        if (_placing == Crew.SpawnKitten.Id)
        {
            dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), Crew.SpawnKitten.Hint(body, at));
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Say(Crew.SpawnKitten.Click(body, at, fwd));
            return true;
        }
        if (_placing == "area:core")                              // debug: a core hole without the kitten's work
        {
            string? no = RoomFor("drill_t1", body, at);
            dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), no ?? "click: DEBUG core hole, already studied (right click: cancel)");
            if (no == null && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { Drills.Study(Drills.Cored(body, at, 1).Id); _placing = ""; }
            return true;
        }
        if (_placing.StartsWith("area:"))
        {
            // a prospecting area or a mine zone (MiningWorld), dragged out as a stockpile is
            string kind = _placing[5..];
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _dragging = true; _dragA = at; }
            if (_dragging)
            {
                double3 right = double3.Normalize(double3.Cross(fwd, up));
                double3 d = at - _dragA;
                double w = double3.Dot(d, right), l = double3.Dot(d, fwd);
                var corners = new[] { _dragA, _dragA + right * w, _dragA + right * w + fwd * l, _dragA + fwd * l };
                Poly(cam, body, dl, corners, kind == "mine" ? new ImColor8(255, 160, 60, 255) : new ImColor8(90, 200, 255, 255));
                dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), $"{(kind == "mine" ? "mine zone" : "prospecting area")} {Math.Abs(w):0} x {Math.Abs(l):0} m");
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                {
                    _dragging = false;
                    if (Math.Abs(w) < 4 || Math.Abs(l) < 4) { Say("an area needs at least 4 x 4 m"); return true; }
                    MiningWorld.Area ar = MiningWorld.NewArea(kind, body, _dragA, at, fwd);
                    Say($"{ar.Name} marked");
                    _placing = "";
                }
            }
            else dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), $"drag out the {(kind == "mine" ? "mine zone" : "prospecting area")} (right click: cancel, Q/E: turn)");
            return true;
        }
        if (_placing.StartsWith("zone:"))
        {
            ZoneKind kind = Enum.Parse<ZoneKind>(_placing[5..]);
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _dragging = true; _dragA = at; }
            if (_dragging)
            {
                double3 right = double3.Normalize(double3.Cross(fwd, up));
                double3 d = at - _dragA;
                double w = double3.Dot(d, right), l = double3.Dot(d, fwd);
                var corners = new[] { _dragA, _dragA + right * w, _dragA + right * w + fwd * l, _dragA + fwd * l };
                Poly(cam, body, dl, corners, new ImColor8(90, 225, 140, 255));
                dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), $"{kind} stockpile {Math.Abs(w):0.0} x {Math.Abs(l):0.0} m");
                if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
                {
                    _dragging = false;
                    if (Math.Abs(w) < 1.5 || Math.Abs(l) < 1.5) { Say("a stockpile needs at least 1.5 x 1.5 m"); return true; }
                    Site z = NewZone(kind, body, _dragA, at, fwd);
                    Say($"{z.Name}: the robots will survey and stake it out");
                    _placing = "";
                }
            }
            else dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), $"drag out the {kind} stockpile (right click: cancel, Q/E: turn)");
            return true;
        }
        if (_placing == "pipe")
        {
            // the PIPES tool (user 11-17: "como un videojuego... muy importante que sea fácil"): click a port, the corners, the other end
            string pm = BaseFluids.ToolFrame(cam, body, dl, mouse, at, c => Screen(cam, body, c));
            dl.AddText(mouse + new float2(16, 16), new ImColor8(255, 255, 255, 235), pm);
            return true;
        }
        Blueprint bp = BaseCatalog.Blueprints[_placing];
        // a drill stands on a core hole and nowhere else: it jumps to the free one near the mouse (12-23)
        Drills.Spot? hole = Drills.IsDrill(bp.Id) ? Drills.FreeSpot(body, at) : null;
        if (hole != null) at = hole.At;
        // the finished building where it would go, every piece, tinted green (fits) or red (not) by KSA's own highlight (user 11-11: "enteramente verde
        // tipo el shape"). It follows the mouse every frame (moved as a whole, 11-11: rebuilt 8 times a second it looked like 3 fps); its pad is fitted
        // to the ground again once the mouse rests 0.15 s
        double nowW = Environment.TickCount64 / 1000.0;
        if ((at - _ghostLastAt).Length() > 0.05 || double3.Dot(fwd, _ghostLastFwd) < 0.99999) { _ghostMovedAt = nowW; _ghostLastAt = at; _ghostLastFwd = fwd; }
        bool refit = BaseDraw.Ghost is not Site gs || gs.Kind != bp.Id
            || nowW - _ghostMovedAt > 0.15 && ((_ghostFitAt - at).Length() > 0.2 || double3.Dot(_ghostFitFwd, fwd) < 0.9999);
        if (refit)
        {
            if (BaseDraw.Ghost is Site old) BaseDraw.ForgetMesh(old.Id);
            Site ng = PreviewSite(bp, body, at, fwd, _ghostId--);
            BaseDraw.Ghost = ng;
            _ghostFitAt = at; _ghostFitFwd = fwd;
            _ghostLift = (ng.Origin.Length() - body.MeanRadius) - body.GetTerrainHeightFromDirCcf(double3.Normalize(at), true);
        }
        else if (BaseDraw.Ghost is Site mg)
        {
            double3 dirAt = double3.Normalize(at);
            mg.Origin = dirAt * (body.MeanRadius + body.GetTerrainHeightFromDirCcf(dirAt, true) + _ghostLift);
            mg.Fwd = double3.Normalize(fwd - dirAt * double3.Dot(fwd, dirAt));
        }
        string? why = Drills.IsDrill(bp.Id) && hole == null ? Drills.WhyNot(body) : Fits(bp, body, at, fwd);
        BaseDraw.GhostFits = why == null;
        dl.AddText(mouse + new float2(14, 14), new ImColor8(255, 255, 255, 230), why ?? $"{bp.Name}: left click to place (Q/E turn, right click cancel)");
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && why == null)
        {
            if (BaseDraw.Ghost is Site og) BaseDraw.ForgetMesh(og.Id);
            BaseDraw.Ghost = null;
            Site s = NewSite(bp, body, at, fwd);
            if (bp.Id == "plant") MiningWorld.OnPlantPlaced(s);
            if (bp.Id == "printer") MiningWorld.OnPrinterPlaced(s);
            if (bp.Id == "refinery_t2") MiningWorld.MakeSlotsFor(s);
            if (hole != null) Drills.OnPlaced(s, hole);
            if (bp.Id == "splitter") MiningWorld.MakeSlotsFor(s);
            BaseDraw.ForgetGround();
            Say($"{s.Name} placed: {bp.Stages.Count} stages, starting with {(bp.Stages[0].Name == "Survey" ? "the survey" : "the " + bp.Stages[0].Name.ToLowerInvariant())}");
            _placing = "";
        }
        return true;
    }

    private static bool Hovering(float2 m, float x, float y, float w, float h) => m.X >= x && m.X <= x + w && m.Y >= y && m.Y <= y + h;

    private static bool SmallBtn(ImDrawListPtr dl, float2 mouse, float x, float y, float w, string text)
    {
        bool over = Hovering(mouse, x, y, w, 28);
        dl.AddQuadFilled(new float2(x, y), new float2(x + w, y), new float2(x + w, y + 28), new float2(x, y + 28), new ImColor8(26, 30, 34, over ? (byte)250 : (byte)210));
        dl.AddText(new float2(x + 10, y + 7), new ImColor8(255, 255, 255, 255), text);
        return over && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
    }

    /// <summary>Why it cannot go there (null: it can): over another site, or a slope the pad could not fill.</summary>
    private const double MaxFill = 10.0;
    private static int _ghostId = -1;
    private static double _ghostMovedAt, _ghostLift;
    private static double3 _ghostLastAt, _ghostLastFwd, _ghostFitAt, _ghostFitFwd;

    /// <summary>Why a building could not stand here (null: it can), facing north.</summary>
    internal static string? RoomFor(string id, Celestial body, double3 at)
    {
        double3 up = double3.Normalize(at), e = double3.Normalize(double3.Cross(new double3(0, 0, 1), up));
        return Fits(BaseCatalog.Blueprints[id], body, at, double3.Normalize(double3.Cross(up, e)));
    }

    private static string? Fits(Blueprint bp, Celestial body, double3 at, double3 fwd)
    {
        double3 up = double3.Normalize(at);
        double3 right = double3.Normalize(double3.Cross(fwd, up));
        double hi = double.MinValue, lo = double.MaxValue;
        if (BaseCatalog.WrongWorld(bp.Id, body.Id) is { } wrong) return wrong;
        foreach (double2 q in BaseWorld.PadSamples(bp, Math.Max(1.0, bp.PadHalf.X / 6)))
        {
            double3 p = at + right * q.X + fwd * q.Y;
            double hgt = body.GetTerrainHeightFromDirCcf(double3.Normalize(p), true);
            hi = Math.Max(hi, hgt); lo = Math.Min(lo, hgt);
        }
        // up to 10 m of fill (11-11: 4 m stopped a 33 m pad on most lunar ground), its banks as gentle as it needs
        if (hi - lo > MaxFill) return $"too steep here: {hi - lo:0.0} m of fill to level it ({MaxFill:0} m at most)";
        // a machine is put together on the bare ground, as it will stand on its wheels (12-23)
        if (BaseCatalog.IsAsm(bp.Id) && hi - lo > Math.Max(0.35, bp.PadHalf.Y * 0.16)) return $"not flat enough to put a machine together: {hi - lo:0.0} m of difference";
        // each footprint as a circle round its corners, its sloped sides (berm) included (11-10: two pads' slopes ran through each other)
        double bermNew = bp.HasPad ? BaseWorld.BermFor(bp, hi - lo + bp.PadRaise + 0.35) : 0;
        double rad = Math.Sqrt(bp.PadHalf.X * bp.PadHalf.X + bp.PadHalf.Y * bp.PadHalf.Y) * 0.85 + Math.Abs(bp.PadCentre.Y) + (Drills.IsDrill(bp.Id) ? Math.Abs(bp.PadCentre.X) : 0) + bermNew;
        foreach (Site s in Sites)
        {
            if (s.Kind == "pipe") continue;                  // a buried line: buildings may stand over it
            double r2 = s.Kind == "zone" ? Math.Sqrt(s.ZoneHx * s.ZoneHx + s.ZoneHy * s.ZoneHy) * 0.85
                : Math.Sqrt(s.Bp.PadHalf.X * s.Bp.PadHalf.X + s.Bp.PadHalf.Y * s.Bp.PadHalf.Y) * 0.85 + Math.Abs(s.Bp.PadCentre.Y) + (Drills.IsDrill(s.Bp.Id) ? Math.Abs(s.Bp.PadCentre.X) : 0) + (s.Bp.HasPad ? Berm(s) : 0);
            if ((s.Origin - at).Length() < rad + r2 + 0.5) return $"too close to {s.Name}";
        }
        return null;
    }

    private static List<(double3[] pts, bool closed, bool thick)> _ghostLines = new();

    private static void Line(Camera cam, Celestial body, ImDrawListPtr dl, double3[] ccf, bool closed, ImColor8 col, float t)
    {
        float2? prev = null, first = null;
        for (int i = 0; i < ccf.Length; i++)
        {
            float2? p = Screen(cam, body, ccf[i]);
            if (i == 0) first = p;
            if (prev is float2 a && p is float2 b) dl.AddLine(a, b, col, t);
            prev = p;
        }
        if (closed && prev is float2 l && first is float2 f) dl.AddLine(l, f, col, t);
    }

    /// <summary>The preview's outlines in CCF, each point on the ground it will stand on (the natural ground, or the pad's fill and banks over it).</summary>
    private static List<(double3[] pts, bool closed, bool thick)> GhostLines(Site g, Celestial body)
    {
        var lines = new List<(double3[] pts, bool closed, bool thick)>();
        double3 P(double x, double y)
        {
            BaseWorld.RawTerrain = true;
            double3 dir = double3.Normalize(g.ToCcf(new double3(x, y, 0)));
            double raw;
            try { raw = body.GetTerrainHeightFromDirCcf(dir, true); } finally { BaseWorld.RawTerrain = false; }
            double hgt = g.Bp.HasPad ? Math.Max(raw, BaseWorld.PadSurface(g, x, y)) : raw;
            return dir * (body.MeanRadius + hgt + 0.06);
        }
        double3[] Circle(double cx, double cy, double r, int n, double a0 = 0, double a1 = 2 * Math.PI)
        {
            bool full = a1 - a0 >= 2 * Math.PI - 1e-6;
            var pts = new double3[full ? n : n + 1];
            for (int i = 0; i < pts.Length; i++) { double a = a0 + (a1 - a0) * i / n; pts[i] = P(cx + r * Math.Cos(a), cy + r * Math.Sin(a)); }
            return pts;
        }
        double3[] Rect(double x0, double y0, double x1, double y1, double step = 1.0)
        {
            var pts = new List<double3>();
            void Edge(double ax, double ay, double bx, double by)
            {
                int n = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)) / step));
                for (int i = 0; i < n; i++) pts.Add(P(ax + (bx - ax) * i / n, ay + (by - ay) * i / n));
            }
            Edge(x0, y0, x1, y0); Edge(x1, y0, x1, y1); Edge(x1, y1, x0, y1); Edge(x0, y1, x0, y0);
            return pts.ToArray();
        }
        Blueprint bp = g.Bp;
        double2 c = bp.PadCentre, h = bp.PadHalf;
        if (bp.HasPad)
        {
            double depth = BaseWorld.PadTopNow(g) - g.PadLow + 0.3, berm = BaseWorld.Berm(g);
            if (bp.PadRound)
            {
                lines.Add((Circle(c.X, c.Y, h.X, 96), true, true));                             // the platform's edge
                lines.Add((Circle(c.X, c.Y, h.X + berm, 96), true, false));                      // the bank's foot
            }
            else
            {
                lines.Add((Rect(c.X - h.X, c.Y - h.Y, c.X + h.X, c.Y + h.Y), true, true));
                lines.Add((Rect(c.X - h.X - berm, c.Y - h.Y - berm, c.X + h.X + berm, c.Y + h.Y + berm), true, false));
            }
            if (bp.LandingPad)
            {
                double K = BaseCatalog.PadK, run = BaseWorld.RampRunFor(depth, berm), hw = Blueprint.RampHalfW;
                double y0 = -Math.Sqrt(Math.Max(0, h.X * h.X - hw * hw));
                // the cargo ramp, the deck, the barriers (round the edge, open on -Y), the beacons, the X and the circle
                var ramp = new List<double3>();
                for (double t = 0; t <= run + 1e-6; t += 1.0) ramp.Add(P(-hw, y0 - t));
                for (double x = -hw; x <= hw + 1e-6; x += 1.0) ramp.Add(P(x, y0 - run));
                for (double t = run; t >= -1e-6; t -= 1.0) ramp.Add(P(hw, y0 - t));
                lines.Add((ramp.ToArray(), false, true));
                lines.Add((Circle(0, 0, 11.0 * K, 96), true, false));
                for (int k = 0; k < 12; k++)
                {
                    if (k is 8 or 9) continue;
                    double a0 = k * Math.PI / 6 + 0.005, a1 = (k + 1) * Math.PI / 6 - 0.005;
                    lines.Add((Circle(0, 0, 11.05 * K, 8, a0, a1), false, true));
                    lines.Add((Circle(0, 0, 11.45 * K, 8, a0, a1), false, true));
                }
                for (int k = 0; k < 8; k++)
                {
                    double a = k * Math.PI / 4 + Math.PI / 8, rr = 10.4 * K;
                    lines.Add((Circle(rr * Math.Cos(a), rr * Math.Sin(a), 0.35, 10), true, false));
                }
                double xl = 2.2 * K;
                lines.Add((new[] { P(-xl, -xl), P(0, 0), P(xl, xl) }, false, false));
                lines.Add((new[] { P(-xl, xl), P(0, 0), P(xl, -xl) }, false, false));
                lines.Add((Circle(0, 0, 9.2 * K, 64), true, false));
                return lines;
            }
        }
        if (bp.Habitat)
        {
            double r = BaseCatalog.ROut, hl = BaseCatalog.HalfLen, ay = BaseCatalog.AlY, aw = BaseCatalog.AlW / 2, al = BaseCatalog.AlL / 2;
            lines.Add((Rect(-r, -hl, r, hl, 0.5), true, true));
            lines.Add((Rect(-aw, ay - al, aw, ay + al, 0.5), true, true));
            for (int k = 0; k <= 6; k++) { double y = -hl + k * BaseCatalog.Bay; lines.Add((new[] { P(-r, y), P(0, y), P(r, y) }, false, false)); }
        }
        // every piece: a small square where it stands (the survey's stakes and tripod and the compaction lanes left out)
        foreach (StageDef st in bp.Stages)
        {
            if (st.Ground || st.Name == "Survey") continue;
            foreach (ElementDef e in st.Elements)
            {
                if (e.Model < 0 || e.Temporary) continue;
                double s = 0.18;
                lines.Add((new[] { P(e.At.X - s, e.At.Y - s), P(e.At.X + s, e.At.Y - s), P(e.At.X + s, e.At.Y + s), P(e.At.X - s, e.At.Y + s) }, true, false));
            }
        }
        return lines;
    }

    private static void Poly(Camera cam, Celestial body, ImDrawListPtr dl, double3[] ccf, ImColor8 col)
    {
        var pts = ccf.Select(c => Screen(cam, body, c)).ToArray();
        for (int i = 0; i < pts.Length; i++)
        {
            float2? a = pts[i], b = pts[(i + 1) % pts.Length];
            if (a is float2 pa && b is float2 pb) dl.AddLine(pa, pb, col, 2.5f);
        }
    }

    internal static float2? Screen(Camera cam, Celestial body, double3 ccf)
    {
        Vehicle? rv = Program.ControlledVehicle;
        if (rv == null || rv.Parent != body) return null;
        double3 ego = cam.GetPositionEgo(rv) + (ccf - Optimus.CcfOf(rv)).Transform(body.GetCcf2Cce());
        float2 s = cam.EgoToScreen(ego);
        if (float.IsNaN(s.X)) return null;
        return Program.MainViewport.Position + s;
    }

    /// <summary>The sphere under the mouse on the screen (0 none): its ball's outline, the nearest one.</summary>
    private static int TankUnder(Camera cam, Celestial body, float2 mouse)
    {
        int best = 0;
        float bestD = float.MaxValue;
        foreach (Site s in Sites)
        {
            if (s.Bp.Id != "tank_sphere") continue;
            if (Screen(cam, body, s.ToCcf(new double3(0, 0, BaseCatalog.TankCz))) is not float2 c) continue;
            float r = 0;
            if (Screen(cam, body, s.ToCcf(new double3(BaseCatalog.TankROut, 0, BaseCatalog.TankCz))) is float2 e1) r = Math.Max(r, (e1 - c).Length());
            if (Screen(cam, body, s.ToCcf(new double3(0, 0, BaseCatalog.TankCz + BaseCatalog.TankROut))) is float2 e2) r = Math.Max(r, (e2 - c).Length());
            float d = (mouse - c).Length();
            if (d < r && d < bestD) { bestD = d; best = s.Id; }
        }
        return best;
    }

    // ------------------------------------------------------------------ the demolish tool (11-20, user: "como puedo destruir algo?")
    private static int _demolishArmed;
    private static double _demolishAt;

    /// <summary>Any building or stockpile whose footprint holds this point (pipes excepted: a line, not an area): the one whose middle is nearest.</summary>
    private static Site? AnySiteUnder(double3 ccf)
    {
        Site? best = null;
        double bd = double.MaxValue;
        foreach (Site s in Sites)
        {
            if (s.Kind == "pipe") continue;
            double hx = s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X, hy = s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y;
            double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
            double3 l = s.ToLocal(ccf);
            if (Math.Abs(l.X - c.X) > hx + 0.5 || Math.Abs(l.Y - c.Y) > hy + 0.5 || Math.Abs(l.Z) > 8) continue;
            double d = (l.X - c.X) * (l.X - c.X) + (l.Y - c.Y) * (l.Y - c.Y);
            if (d < bd) { bd = d; best = s; }
        }
        return best;
    }

    /// <summary>The demolish tool: the building under the mouse outlined in red; a click arms it, a second click on it (within 4 s) takes it down.
    /// Not a habitat with kittens inside, nor a landing pad with a ship coming down.</summary>
    private static bool Demolish(Camera cam, ImDrawListPtr dl, float2 mouse, double3 at, Celestial body)
    {
        double now = Environment.TickCount64 / 1000.0;
        Site? s = AnySiteUnder(at);
        if (s == null)
        {
            dl.AddText(mouse + new float2(16, 14), new ImColor8(255, 200, 190, 230), "REMOVE: point at a building");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _demolishArmed = 0;
            return true;
        }
        double hx = s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X, hy = s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y;
        double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
        double3 P(double x, double y) => s.ToCcf(new double3(c.X + x, c.Y + y, 0.1));
        bool armed = _demolishArmed == s.Id && now - _demolishAt < 4;
        byte pulse = (byte)(armed ? 160 + 95 * Math.Abs(Math.Sin(now * 6)) : 255);
        Poly(cam, body, dl, new[] { P(-hx, -hy), P(hx, -hy), P(hx, hy), P(-hx, hy) }, new ImColor8(255, 70, 50, pulse));
        string why = s.Hab != null && KittensInside(s, out _) > 0 ? "kittens inside: get them out first"
                   : Dismantle.Blocked(s);
        string label = why.Length > 0 ? $"{s.Name}: {why}" : s.Demolish ? (armed ? $"CLICK AGAIN TO KEEP {s.Name.ToUpperInvariant()}" : $"{s.Name} is being taken apart: keep it?  (click)")
                     : armed ? $"CLICK AGAIN TO TAKE {s.Name.ToUpperInvariant()} APART" : $"take {s.Name} apart?  (click)";
        dl.AddText(mouse + new float2(16, 14), why.Length > 0 ? new ImColor8(255, 200, 80, 240) : new ImColor8(255, 120, 100, 245), label);
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left) || why.Length > 0) return true;
        if (!armed) { _demolishArmed = s.Id; _demolishAt = now; return true; }
        _demolishArmed = 0;
        Say(s.Demolish ? Dismantle.Cancel(s) : Dismantle.Begin(s));
        return true;
    }

    /// <summary>The unfinished site whose area holds this point (RTS right click).</summary>
    public static Site? SiteUnder(double3 ccf)
    {
        foreach (Site s in Sites)
        {
            if (s.Complete) continue;
            double hx = s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X, hy = s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y;
            double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
            double3 l = s.ToLocal(ccf);
            if (Math.Abs(l.X - c.X) < hx + 1.5 && Math.Abs(l.Y - c.Y) < hy + 1.5 && Math.Abs(l.Z) < 6) return s;
        }
        return null;
    }

    /// <summary>All of a site's elements done, over all its stages (0..1).</summary>
    public static double Progress(Site s)
    {
        if (s.Complete) return 1;
        int all = s.Elements.Sum(e => e.Length), done = s.Elements.Sum(e => e.Count(x => x.Done));
        return all == 0 ? 1 : done / (double)all;
    }

    public static double StageProgress(Site s) => s.Complete ? 1 : s.Elements[s.Stage].Count(x => x.Done) / (double)Math.Max(1, s.Elements[s.Stage].Length);

    /// <summary>Over each site being built (any view, within 250 m): its name, stage, a bar for the stage and a thin one for the whole, robots on it, why it waits.</summary>
    public static void Overlay()
    {
        if (Sites.Count == 0 || Program.ControlledVehicle == null || UI.Gui.Hidden) return;
        try
        {
            IGameViewport vp = Program.MainViewport;
            Camera cam = vp.GetCamera();
            ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
            foreach (Site s in Sites)
            {
                if (s.Complete && s.Kind == "zone") continue;
                if (BodyOf(s) is not Celestial body) continue;
                double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
                double3 top = s.ToCcf(new double3(c.X, c.Y, s.Bp.Habitat ? 4.2 : 2.5));
                if (Screen(cam, body, top) is not float2 p) continue;
                Vehicle rv = Program.ControlledVehicle;
                double dist = (top - Optimus.CcfOf(rv)).Length();
                if (dist > 250 && !StarAntRts.On) continue;
                if (s.Complete)
                {
                    if (s.Hab is Hab h && StarAntRts.On)
                        dl.AddText(p + new float2(-60, -8), h.Status == "NOMINAL" ? new ImColor8(120, 230, 140, 230) : new ImColor8(255, 90, 70, 255), $"{s.Name}  {h.Status}  {h.Kpa:0} kPa  crew {h.Crew}");
                    continue;
                }
                float w = 170, x0 = p.X - w / 2, y0 = p.Y - 22;
                dl.AddQuadFilled(new float2(x0 - 6, y0 - 4), new float2(x0 + w + 6, y0 - 4), new float2(x0 + w + 6, y0 + 46), new float2(x0 - 6, y0 + 46), new ImColor8(14, 16, 20, 190));
                dl.AddText(new float2(x0, y0), new ImColor8(255, 255, 255, 240), $"{s.Name}");
                dl.AddText(new float2(x0, y0 + 14), new ImColor8(255, 190, 90, 240), (s.Demolish ? "TAKING APART " : "") + $"{s.Stage + 1}/{s.Bp.Stages.Count} {s.Current!.Name}");
                Bar(dl, x0, y0 + 30, w, 7, StageProgress(s), new ImColor8(255, 150, 40, 255));
                Bar(dl, x0, y0 + 39, w, 3, Progress(s), new ImColor8(110, 200, 255, 255));
                string wait = BaseJobs.Waiting(s);
                int on = BaseJobs.WorkingOn(s);
                string sub = wait.Length > 0 ? wait : on > 0 ? $"{on} robot{(on == 1 ? "" : "s")} at work" : "waiting for robots";
                dl.AddText(new float2(x0, y0 + 48), wait.Length > 0 ? new ImColor8(255, 110, 80, 240) : new ImColor8(200, 210, 220, 220), sub);
            }
        }
        catch (Exception ex) { Log.Debug($"base overlay: {ex.Message}"); }
    }

    private static void Bar(ImDrawListPtr dl, float x, float y, float w, float h, double f, ImColor8 col)
    {
        f = Math.Clamp(f, 0, 1);
        dl.AddQuadFilled(new float2(x, y), new float2(x + w, y), new float2(x + w, y + h), new float2(x, y + h), new ImColor8(60, 64, 70, 220));
        float fx = x + (float)(w * f);
        if (f > 0) dl.AddQuadFilled(new float2(x, y), new float2(fx, y), new float2(fx, y + h), new float2(x, y + h), col);
    }

    /// <summary>A progress bar inside the window.</summary>
    private static void WinBar(double f, string label, ImColor8 col, float w = 300)
    {
        float2 p = ImGui.GetCursorScreenPos();
        ImDrawListPtr dl = ImGui.GetWindowDrawList();
        Bar(dl, p.X, p.Y + 2, w, 14, f, col);
        dl.AddText(new float2(p.X + 6, p.Y + 1), new ImColor8(255, 255, 255, 255), label);
        ImGui.Dummy(new float2(w, 18));
    }

    /// <summary>In the RTS view: every unfinished site outlined (orange), the zones in their colour, with their name and stage.</summary>
    private static void DrawOutlines(Camera cam, IGameViewport vp, ImDrawListPtr dl)
    {
        foreach (Site s in Sites)
        {
            if (BodyOf(s) is not Celestial body) continue;
            double hx = s.Kind == "zone" ? s.ZoneHx : s.Bp.PadHalf.X, hy = s.Kind == "zone" ? s.ZoneHy : s.Bp.PadHalf.Y;
            double2 c = s.Kind == "zone" ? new double2(0, 0) : s.Bp.PadCentre;
            double3 L(double x, double y) => s.ToCcf(new double3(x, y, 0.1));
            ImColor8 col = s.Kind != "zone" ? (s.Complete ? new ImColor8(120, 200, 255, 120) : new ImColor8(255, 150, 40, 220))
                : s.Zone switch { ZoneKind.Raw => new ImColor8(170, 120, 70, 200), ZoneKind.Processed => new ImColor8(60, 190, 90, 200), _ => new ImColor8(70, 130, 240, 200) };
            Poly(cam, body, dl, new[] { L(c.X - hx, c.Y - hy), L(c.X + hx, c.Y - hy), L(c.X + hx, c.Y + hy), L(c.X - hx, c.Y + hy) }, col);
            if (s.Kind == "zone" && s.Complete && Screen(cam, body, L(c.X, c.Y)) is float2 sp)
                dl.AddText(sp + new float2(-40, -8), new ImColor8(255, 255, 255, 200), s.Name);
        }
    }

    // ------------------------------------------------------------------ the window
    public static void DrawWindow()
    {
        if (!Visible) return;
        ImGui.SetNextWindowSize(new float2(520, 680), ImGuiCond.FirstUseEver);
        bool open = true;
        if (ImGui.Begin("BASE *  (experimental, in development)###BASE", ref open))
        {
            try { Body(); }
            catch (Exception ex) { Gui.TextColored(in Gui.Red, "error: " + ex.Message); Log.Debug("Base UI: " + ex); }
        }
        ImGui.End();
        if (!open) Visible = false;
    }

    private static void Body()
    {
        Gui.TextColored(in Gui.Orange, "* The colony is EXPERIMENTAL and still in development: expect bugs and changes.");
        if (_msg.Length > 0 && Environment.TickCount64 / 1000.0 < _msgUntil) Gui.TextColored(in Gui.Orange, _msg);
        var bots = Optimus.AllBots().ToList();
        int outN = bots.Count(b => b.At != Optimus.Where.Seat), busy = BaseJobs.Jobs.Count, charging = bots.Count(b => b.Task.StartsWith("CHARGING") && b.At != Optimus.Where.Seat);
        ImGui.Text($"Robots: {outN} out of {bots.Count}, {busy} at work, {charging} charging    Sites: {Sites.Count(s => !s.Complete)} being built, {Sites.Count(s => s.Complete && s.Kind != "zone")} done");
        if (DebugFree || DebugInstant) Gui.TextColored(in Gui.Orange, $"DEBUG: {(DebugFree ? "free materials " : "")}{(DebugInstant ? "instant" : "")}");
        if (!StarAntRts.On) Gui.TextColored(in Gui.Muted, "Placing works in the RTS view (RTS button, top of the screen).");
        else Gui.TextColored(in Gui.Muted, "RTS: select robots and right click a site to send them to help there.");
        bool tut = !Config.Current.TutorialOff;
        if (ImGui.Checkbox("Tutorial of the first base", ref tut)) { if (tut) Tutorial.Restart(); else Tutorial.Finish(); }
        if (ImGui.BeginTabBar("basetabs"))
        {
            if (ImGui.BeginTabItem("BUILD")) { Build(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("SITES")) { SitesTab(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("ROBOTS")) { Robots(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("POWER")) { Power(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("STOCK")) { Stock(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("MINING")) { MiningUi.Tab(p => _placing = p); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("DEBUG")) { Debug(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }
    }

    private static void Build()
    {
        ImGui.Text("Stockpile zones (drag them out on the ground):");
        foreach (ZoneKind k in Enum.GetValues<ZoneKind>())
        {
            if (ImGui.Button($"{k}##z{k}")) { _placing = "zone:" + k; Say($"drag out the {k} stockpile in the RTS view"); }
            ImGui.SameLine();
        }
        ImGui.NewLine();
        Gui.TextColored(in Gui.Muted, "Raw: ore and regolith as dug. Processed: ingots, powders, glass. Parts: beams, plates, kits - what buildings take.");
        ImGui.Separator();
        ImGui.Text("Buildings:");
        foreach (Blueprint bp in BaseCatalog.Blueprints.Values)
        {
            if (ImGui.Button($"{bp.Name}##b{bp.Id}")) { _placing = bp.Id; _yaw = 0; Say($"{bp.Name}: place it in the RTS view"); }
            Gui.TextWrapped(bp.Info);
            var need = new Dictionary<Item, int>();
            foreach (StageDef st in bp.Stages) foreach (ElementDef e in st.Elements) if (e.Needs != Item.None) need[e.Needs] = need.GetValueOrDefault(e.Needs) + 1;
            Gui.TextColored(in Gui.Muted, "needs: " + string.Join(", ", need.Select(kv => $"{kv.Value} {BaseCatalog.Of(kv.Key).Name} (have {CountItem(kv.Key)})")));
            Gui.TextColored(in Gui.Muted, "stages: " + string.Join(" > ", bp.Stages.Select(st => st.Name)));
            ImGui.Spacing();
        }
        ImGui.Separator();
        ImGui.Text("Ships:");
        if (ImGui.Button("Deploy HLS to lunar orbit (50 % propellant)")) Say(BasePads.DeployHls());
        if (BasePads.DeployMsg.Length > 0) Gui.TextColored(in Gui.Muted, BasePads.DeployMsg);
        Gui.TextColored(in Gui.Muted, "An HLS with legs and crew in a 20 km polar orbit over the base. Pick a pad in its STARSHIP tab: LANDING PADS.");
        if (_placing.Length > 0)
        {
            Gui.TextColored(in Gui.Orange, $"placing {_placing} - right click in the view to cancel");
            if (ImGui.Button("Cancel placing")) _placing = "";
        }
    }

    private static void SitesTab()
    {
        if (Sites.Count == 0) { ImGui.Text("Nothing yet: BUILD tab."); return; }
        float lamps = (float)KittenJeb.Util.Config.Current.Starship.BaseLight;
        if (ImGui.SliderFloat("Base lights brightness", ref lamps, 0.2f, 3f, "%.1f")) KittenJeb.Util.Config.Current.Starship.BaseLight = lamps;
        if (ImGui.IsItemDeactivatedAfterEdit()) KittenJeb.Util.Config.Save();
        foreach (Site s in Sites.ToList())
        {
            ImGui.PushID(s.Id);
            Gui.TextColored(in Gui.Cyan, s.Name);
            bool gone = !SiteDetails(s);
            ImGui.Separator();
            ImGui.PopID();
            if (gone) break;
        }
    }

    /// <summary>A site's controls (its stage, priority, pause, robots, the habitat's air, the pad's name, remove): false once removed.</summary>
    internal static bool SiteDetails(Site s)
    {
        {
            int done = s.Complete ? 0 : s.Elements[s.Stage].Count(e => e.Done), all = s.Complete ? 0 : s.Elements[s.Stage].Length;
            if (s.Complete) Gui.TextColored(in Gui.Green, "COMPLETE");
            if (!s.Complete)
            {
                WinBar(StageProgress(s), $"{s.Stage + 1}/{s.Bp.Stages.Count} {s.Current!.Name}  {done}/{all}", new ImColor8(220, 120, 30, 255));
                WinBar(Progress(s), $"whole: {Progress(s) * 100:0} %", new ImColor8(60, 140, 220, 255));
                int on = BaseJobs.WorkingOn(s), sent = Optimus.AllBots().Count(b => b.AssignedSite == s.Id);
                string wait = BaseJobs.Waiting(s);
                ImGui.Text($"{on} robot(s) at work{(sent > 0 ? $", {sent} sent here" : "")}");
                if (wait.Length > 0) { ImGui.SameLine(); Gui.TextColored(in Gui.Red, wait); }
                Gui.TextColored(in Gui.Muted, s.Current!.Info);
                ImGui.Text($"priority {s.Priority}");
                ImGui.SameLine(); if (ImGui.SmallButton("up")) s.Priority = Math.Max(1, s.Priority - 1);
                ImGui.SameLine(); if (ImGui.SmallButton("down")) s.Priority = Math.Min(5, s.Priority + 1);
                ImGui.SameLine(); if (ImGui.SmallButton(s.Paused ? "resume" : "pause")) { s.Paused = !s.Paused; if (s.Paused) BaseJobs.ReleaseSite(s); }
                ImGui.SameLine(); if (ImGui.SmallButton("all free robots here")) { int n = BaseJobs.AssignTo(s, Optimus.AllBots().Where(b => b.At == Optimus.Where.Out && b.AssignedSite == 0)); Say($"{n} robots sent to {s.Name}"); }
            }
            if (s.Hab is Hab h && s.Complete) Habitat(s, h);
            if (s.Bp.LandingPad && s.Complete)
            {
                if (!NameBufs.TryGetValue(s.Id, out ImInputString? buf)) NameBufs[s.Id] = buf = new ImInputString(24, s.PadName);
                ImGui.SetNextItemWidth(160);
                if (ImGui.InputText($"name##pn{s.Id}", buf))
                {
                    string nm = buf.ToString().Trim().ToUpperInvariant();
                    if (nm.Length > 0 && Sites.All(o => o == s || o.PadName != nm)) s.PadName = nm;
                }
                ImGui.SameLine();
                string st = BasePads.State(s);
                if (st == "FREE") Gui.TextColored(in Gui.Green, st); else Gui.TextColored(in Gui.Orange, st);
                var (la, lo) = BasePads.LatLon(s);
                Gui.TextColored(in Gui.Muted, FormattableString.Invariant($"landing site {la:0.00000}, {lo:0.00000}"));
            }
            if (ImGui.SmallButton(s.Demolish ? "keep it" : "take apart"))
            {
                Say(s.Demolish ? Dismantle.Cancel(s) : s.Hab != null && KittensInside(s, out _) > 0 ? "kittens inside: get them out first" : Dismantle.Begin(s));
                if (!Sites.Contains(s)) return false;
            }
            if (s.Demolish) { ImGui.SameLine(); if (ImGui.SmallButton("remove at once (parts to the store)")) { Dismantle.Now(s); return false; } }
        }
        return true;
    }

    internal static void Habitat(Site s, Hab h)
    {
        var c = h.Status == "NOMINAL" ? Gui.Green : Gui.Red;
        Gui.TextColored(in c, $"HABITAT {h.Status}");
        ImGui.Text($"pressure {h.Kpa:0} kPa   O2 {h.O2Kg:0.0} kg (bottles {h.O2StoreKg:0} kg)   CO2 {h.Co2Ppm:0} ppm   {h.TempC:0} C   crew inside {h.Crew}");
        ImGui.Text($"power in {h.PowerIn / 1000:0.0} kW, use {h.PowerUse / 1000:0.0} kW, battery {h.BatteryJ / h.BatteryCapJ * 100:0} %");
        string al = h.Airlock switch { 0 => "open to the OUTSIDE", 1 => $"cycling in {h.CycleT:0} s", 2 => "open to the CABIN", _ => $"cycling out {h.CycleT:0} s" };
        ImGui.Text($"airlock: {al}");
        ImGui.SameLine();
        if (ImGui.SmallButton("CYCLE")) Cycle(s);
        bool l = h.Lights, sc = h.ScrubberOn, he = h.HeaterOn;
        if (ImGui.Checkbox("lights", ref l)) h.Lights = l;
        ImGui.SameLine(); if (ImGui.Checkbox("CO2 scrubber", ref sc)) h.ScrubberOn = sc;
        ImGui.SameLine(); if (ImGui.Checkbox("heater", ref he)) h.HeaterOn = he;
        if (h.PowerIn <= 0) Gui.TextColored(in Gui.Muted, "no solar array within 60 m: running on its battery");
    }

    private static void Robots()
    {
        bool ad = AutoDeploy;
        if (ImGui.Checkbox("Robots come out of their crates when there is work", ref ad)) AutoDeploy = ad;
        bool hold = Optimus.HoldAll;
        if (ImGui.Checkbox("HOLD ALL ROBOTS (frozen in place, parked on the ground)", ref hold)) Optimus.HoldAll = hold;
        Gui.TextColored(in Gui.Muted, Optimus.Frozen ? (Optimus.HoldAll ? "All robots frozen in place by the button." : $"Warp over x{Optimus.FreezeWarp:0}: the robots are on rails and keep working, walked step by step over the ground.")
            : $"Above x{Optimus.FreezeWarp:0} warp the robots go on rails and keep working (their own steps, up to 60 s of game time a frame); at x{Optimus.FreezeWarp:0} or less, real physics.");
        ImGui.Separator();
        foreach (Optimus.Bot b in Optimus.AllBots())
        {
            if (b.At == Optimus.Where.Seat && BaseJobs.Of(b) == null && b.Tool == Tool.None) continue;
            BaseJobs.Job? j = BaseJobs.Of(b);
            string tool = b.Tool == Tool.None ? "" : $" [{BaseCatalog.Of(b.Tool).Name}]";
            string carry = b.Carry == Item.None ? "" : $" carrying {BaseCatalog.Of(b.Carry).Name}";
            string mode = b.Hold ? "[HOLD] " : b.AssignedSite != 0 ? $"[site {b.AssignedSite}] " : "";
            ImGui.Text($"Optimus {b.Name,-5} {b.Battery * 100,3:0}%  {mode}{(j != null ? j.What : b.Task)}{tool}{carry}");
            if (b.Hold) { ImGui.SameLine(); if (ImGui.SmallButton($"auto##a{b.Name}")) b.Hold = false; }
        }
        ImGui.Separator();
        ImGui.Text("Tool racks:");
        foreach (Vehicle crate in BaseWorld.Vehicles().Where(v => !v.IsDisposed && OptimusCrate.Is(v)))
        {
            int[] r = BaseJobs.RackOf(crate);
            ImGui.Text($"{OptimusCrate.Name(crate)}: " + string.Join(", ", BaseCatalog.Tools.Skip(1).Select(t => $"{t.Name} {r[(int)t.Id]}/{t.PerCrate}")));
        }
    }

    private static void Power()
    {
        Gui.TextColored(in Gui.Muted, "Power flows only through cables. The robots plan and lay them by themselves: the shortest network joining every junction.");
        int k = 1;
        foreach (BasePower.Net n in BasePower.Nets)
        {
            if (n.Sites.Count == 0) continue;
            Gui.TextColored(in Gui.Cyan, $"Network {k++}: " + string.Join(", ", n.Sites.Select(s => s.Name)));
            ImGui.Text($"generating {n.Gen / 1000:0.0} kW   using {n.Load / 1000:0.0} kW   {(n.Gen >= n.Load ? "charging" : "on batteries")}");
            if (n.CapJ > 0) WinBar(n.StoredJ / n.CapJ, $"stored {n.StoredJ / 3.6e6:0.0} / {n.CapJ / 3.6e6:0} kWh", new ImColor8(70, 190, 100, 255));
            ImGui.Spacing();
        }
        ImGui.Separator();
        ImGui.Text($"Cables: {BasePower.Cables.Count(c => c.Done)} connected, {BasePower.Cables.Count(c => !c.Done)} to lay   (reels in stock: {CountItem(Item.Cable)})");
        foreach (BasePower.Cable c in BasePower.Cables)
        {
            string a = Sites.FirstOrDefault(s => s.Id == c.A)?.Name ?? "?", b = Sites.FirstOrDefault(s => s.Id == c.B)?.Name ?? "?";
            WinBar(c.Laid / Math.Max(1, c.Length), $"cable {c.Id}: {a} - {b}  {c.Laid:0}/{c.Length:0} m{(c.By != null ? $"  (Optimus {c.By.Name})" : "")}", c.Done ? new ImColor8(70, 190, 100, 255) : new ImColor8(220, 120, 30, 255), 420);
        }
        if (ImGui.Button("Plan the cables again")) { BasePower.Replan(); Say("cables planned again"); }
        if (DebugFree || DebugInstant) { ImGui.SameLine(); if (ImGui.Button("Lay every cable now (debug)")) foreach (BasePower.Cable c in BasePower.Cables) c.Laid = c.Length; }
    }

    private static void Stock()
    {
        foreach (ItemDef d in BaseCatalog.Items.Skip(1))
        {
            int n = CountItem(d.Id);
            ImGui.Text($"{d.Name,-22} {n,4}   ({d.Zone}; {d.MassKg:0} kg each; {d.Made})");
        }
        ImGui.Separator();
        foreach (Site z in Sites.Where(s => s.Kind == "zone"))
        {
            int used = z.Slots.Count(s => s.Count > 0);
            ImGui.Text($"{z.Name}: {(z.Complete ? "ready" : "being staked out")}, {used}/{z.Slots.Count} slots in use");
        }
    }

    internal static void Debug()
    {
        Gui.TextColored(in Gui.Orange, "DEBUG MODE: to try everything without the materials.");
        bool f = DebugFree, i = DebugInstant;
        if (ImGui.Checkbox("Free materials (robots build without fetching parts; tools unlimited)", ref f)) DebugFree = f;
        if (ImGui.Checkbox("Instant (every site finishes at once)", ref i)) DebugInstant = i;
        bool fp = MiningWorld.FastProduction;
        if (ImGui.Checkbox("Fast production x20 (refinery, furnace, cells, printer; to try the chain)", ref fp)) MiningWorld.FastProduction = fp;
        // set down by hand (437, user 02-01-2027: the rover and the kitten "en el debugmode")
        ImGui.Separator(); ImGui.Text("Set down here (EXPERIMENTAL):");
        double rover = Econ.Orders.Price("deliver:rover"); if (ImGui.Button($"Nomad rover{(rover > 0 ? ", " + Econ.Money.Str(rover) : "")}###dbgrover")) Say(Econ.Orders.Order("deliver:rover"));
        ImGui.SameLine(); if (ImGui.Button("Kitten where you click, or into a rover")) Place(Crew.SpawnKitten.Id, "KITTEN: click the ground, or a rover to seat it there   -   right click: done");
        ImGui.Text("Mining machines and a studied core hole:"); MiningUi.Debug(p => _placing = p);
        // research (docs/PROGRESION.md): unlock the tiers, labs fast
        ImGui.Separator();
        ImGui.Text($"Research: tier {Research.Tier}, {Research.Finished.Count}/{ResearchTree.List.Count} done");
        for (int t = 2; t <= 5; t++) { if (ImGui.Button($"Unlock to tier {t}")) Research.DebugUnlockTier(t); ImGui.SameLine(); }
        if (ImGui.Button("Unlock everything")) Research.DebugUnlockTier(99);
        ImGui.SameLine();
        if (ImGui.Button("Reset research")) Research.DebugReset();
        bool rf = Research.DebugFast;
        if (ImGui.Checkbox("Labs x100 (research in minutes)", ref rf)) Research.DebugFast = rf;
        ImGui.Separator();
        ImGui.Text("Put parts into the stockpiles (a stockpile of the right kind must be staked out):");
        string[] names = BaseCatalog.Items.Skip(1).Select(x => x.Name).ToArray();
        int sel = _spawnItem - 1;
        if (ImGui.Combo("item", ref sel, names, names.Length)) _spawnItem = sel + 1;
        ImGui.InputInt("count", ref _spawnCount);
        _spawnCount = Math.Clamp(_spawnCount, 1, 200);
        if (ImGui.Button("Spawn"))
        {
            double3 near = Program.ControlledVehicle is Vehicle v ? Optimus.CcfOf(v) : double3.Zero;
            int put = Spawn((Item)_spawnItem, _spawnCount, near);
            Say(put == 0 ? $"no room: stake out a {BaseCatalog.Of((Item)_spawnItem).Zone} stockpile first" : $"{put} {BaseCatalog.Of((Item)_spawnItem).Name} put in the stockpiles");
        }
        ImGui.SameLine();
        if (ImGui.Button("Everything for habitat + solar + battery + pad + cables"))
        {
            double3 near = Program.ControlledVehicle is Vehicle v ? Optimus.CcfOf(v) : double3.Zero;
            var need = new Dictionary<Item, int>();
            foreach (string id in new[] { "habitat", "solar", "battery", "pad" })
                foreach (StageDef st in BaseCatalog.Blueprints[id].Stages) foreach (ElementDef e in st.Elements) if (e.Needs != Item.None) need[e.Needs] = need.GetValueOrDefault(e.Needs) + 1;
            need[Item.Cable] = need.GetValueOrDefault(Item.Cable) + 8;
            int put = need.Sum(kv => Spawn(kv.Key, kv.Value, near));
            Say($"{put} parts put in the stockpiles");
        }
        if (ImGui.Button("Everything for the refinery + printer + a cell bank"))
        {
            double3 near = Program.ControlledVehicle is Vehicle v ? Optimus.CcfOf(v) : double3.Zero;
            var need = new Dictionary<Item, int>();
            foreach (string id in new[] { "plant", "printer", "cells" })
                foreach (StageDef st in BaseCatalog.Blueprints[id].Stages) foreach (ElementDef e in st.Elements) if (e.Needs != Item.None) need[e.Needs] = need.GetValueOrDefault(e.Needs) + 1;
            Say($"{need.Sum(kv => Spawn(kv.Key, kv.Value, near))} parts put in the stockpiles");
        }
        ImGui.SameLine();
        if (ImGui.Button("Materials to try the printer (ingots, feedstock)"))
        {
            double3 near = Program.ControlledVehicle is Vehicle v ? Optimus.CcfOf(v) : double3.Zero;
            int put = Spawn(Item.IngotAl, 12, near) + Spawn(Item.IngotFe, 6, near) + Spawn(Item.IngotTi, 3, near) + Spawn(Item.IngotSi, 4, near) + Spawn(Item.FeedCrate, 6, near);
            Say(put == 0 ? "no room: stake out a Processed stockpile first" : $"{put} ingots and feedstock crates put in the Processed stockpiles");
        }
        ImGui.Separator();
        ImGui.Text("Sites:");
        foreach (Site s in Sites.Where(x => x.Building).ToList())
        {
            ImGui.PushID(s.Id + 10000);
            ImGui.Text($"{s.Name}: {s.Current!.Name}");
            ImGui.SameLine(); if (ImGui.SmallButton("finish stage")) { BaseJobs.ReleaseSite(s); NextStage(s); }
            ImGui.SameLine(); if (ImGui.SmallButton("finish all")) CompleteNow(s);
            ImGui.PopID();
        }
        if (ImGui.Button("Refill every tool rack")) foreach (string k in Racks.Keys.ToList()) Racks[k] = BaseCatalog.Tools.Select(t => t.PerCrate).ToArray();
    }
}
