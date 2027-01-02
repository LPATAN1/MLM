using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;

namespace KittenJeb.Game;

/// <summary>
/// The StarAnts as an RTS (user 11-05, docs/LUNAR_MOVER.md 11): a button on the screen, RTS ON / OFF. ON: the camera goes over the ground, moved like an RTS's (WASD or the screen's
/// edges, wheel to zoom, Q/E to turn), left button selects (click or box, shift adds), right button sends what is selected, in formation. The units are real vehicles driving with
/// their physics: StarAnt.Step follows the order.
/// </summary>
internal static class StarAntRts
{
    public static bool On { get; private set; }

    /// <summary>Where each unit is (body-fixed), for them to keep out of each other's way. Written on the main thread, read by the physics workers: a new array each frame.</summary>
    public static volatile (Vehicle unit, double3 ccf, double keepOut)[] Around = Array.Empty<(Vehicle, double3, double)>();
    public const double KeepUnit = 2.4;

    private const double PanSpeed = 0.9, MinDist = 4, MaxDist = 400, Pitch = 60 * Math.PI / 180, TurnSpeed = 1.2, EdgePx = 6, ClickPx = 7, PickPx = 26, SpaceAcross = 1.9, SpaceAlong = 2.3;
    private const float ButtonW = 118, ButtonH = 34;
    private static string _message = "";
    private static double _messageUntil;

    private static List<Vehicle> Crates()
    {
        var list = new List<Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem!.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && CargoLift.IsCrate(k)) list.Add(k);
        return list;
    }

    private static double Flat(double3 d, double3 at)
    {
        double3 up = double3.Normalize(at);
        return (d - up * double3.Dot(d, up)).Length();
    }

    // ------------------------------------------------------------------ for the tutorial (Base/Tutorial): what the player's hands have done in this view, and where things are on the screen
    internal static bool Moved, Zoomed, Turned;
    internal static Vehicle? Picked => _crate is { IsDisposed: false } c ? c : null;
    internal static Vehicle? CargoShip() => Ship();
    internal static List<Vehicle> AllCrates() => Crates();

    /// <summary>"crate" or "crate 2": the starter ship's one as it is seen (screen pixels).</summary>
    internal static bool CrateMark(string which, out float2 a, out float2 b)
    {
        a = b = default;
        IGameViewport vp = Program.MainViewport;
        return On && Crates().FirstOrDefault(k => (k.Id.StartsWith(CargoLift.StarterId, StringComparison.Ordinal) || Econ.Cargo.Chosen(k.Id)) && k.Id.EndsWith(" " + which, StringComparison.Ordinal)) is Vehicle c
            && CrateRect(vp.GetCamera(), vp.Position, c, out a, out b);
    }

    internal static Vehicle? Ship()
    {
        // of several (12-24): the one flown, else the nearest to what the view looks at, else to the vehicle flown
        // one still on its booster, or on the Earth, is not the base's (12-25: cargo ships launch from the pad)
        var l = CargoLift.Ships().Where(k => k.Orbit?.Parent is not Celestial { Id: "Earth" }).ToList();
        if (l.Count == 0 && Program.ControlledVehicle?.Orbit?.Parent is Celestial { Id: "Earth" }) l = CargoLift.Ships();
        if (l.Count < 2) return l.FirstOrDefault();
        Vehicle? mine = Program.ControlledVehicle;
        if (mine != null && l.Contains(mine)) return mine;
        if (On && _body != null) return l.Where(k => k.Orbit.Parent == _body).OrderBy(k => (StarAnt.CcfOf(k) - _focusCcf).Length()).FirstOrDefault() ?? l[0];
        if (mine != null) return l.Where(k => k.Orbit.Parent == mine.Orbit.Parent).OrderBy(k => (k.Orbit.StateVectors.PositionCci - mine.Orbit.StateVectors.PositionCci).Length()).FirstOrDefault() ?? l[0];
        return l[0];
    }

    /// <summary>One more button under the RTS one. True when pressed.</summary>
    private static bool SmallButton(ImDrawListPtr dl, float2 mouse, float x0, float y0, string text)
    {
        float x1 = x0 + ButtonW, y1 = y0 + 28;
        bool over = mouse.X >= x0 && mouse.X <= x1 && mouse.Y >= y0 && mouse.Y <= y1;
        Quad(dl, new float2(x0, y0), new float2(x1, y1), new ImColor8(26, 30, 34, over ? (byte)245 : (byte)205));
        Outline(dl, new float2(x0, y0), new float2(x1, y1), new ImColor8(255, 122, 28, 255));
        Base.GameHud.RtsMarks[text] = (new float2(x0, y0), new float2(x1, y1));
        dl.AddText(new float2(x0 + 12, y0 + 6), new ImColor8(255, 255, 255, 255), text);
        return over;
    }

    private static readonly HashSet<Vehicle> Selected = new();
    private static readonly List<Vehicle> Units = new();
    private static IParentBody? _body;
    private static double3 _focusCcf, _aheadCcf;
    private static double _dist = 30, _last, _lastCarry, _markUntil;
    private static double3 _markCcf;
    private static CameraMode _prevMode = CameraMode.Orbit;
    private static Vehicle? _prevControlled;
    private static bool _dragging, _hookFailed;
    private static float2 _dragFrom;
    private static Vehicle? _crate;
    // the blueprint (user 11-06): a green crate under the mouse, Q/E turn it, right click puts it there
    private static double3 _ghostY;
    private static bool _overButton;
    private const double KitHalfY = 3.2, KitHalfZ = 2.25;
    private const double CrateHalfY = 2.5, CrateHalfZ = 1.25, CrateH = 3.3, GhostTurn = 1.0, GhostGap = 0.3, ShipClear = 11, MaxStep = 0.6;

    internal const double ShipClearM = ShipClear;

    private static bool Placing => _crate is { IsDisposed: false } c && StarAntCarry.OfCrate(c) is not { Stage: > StarAntCarry.Stage.Carry };

    private static void SelectCrate(Vehicle c)
    {
        _crate = c;
        double3 at = StarAnt.CcfOf(c), up = double3.Normalize(at), y = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(c));
        _ghostY = double3.Normalize(y - up * double3.Dot(y, up));
    }

    /// <summary>Why the crate cannot go there, or null: ground too uneven under it, another crate or its blueprint, the ship or its lift.</summary>
    private static string? Blocked(double3 at, double3 y, Vehicle crate)
    {
        if (_body is not Celestial c) return "no ground";
        double3 up = double3.Normalize(at);
        y = double3.Normalize(y - up * double3.Dot(y, up));
        double3 z = double3.Cross(up, y);
        double lo = double.MaxValue, hi = double.MinValue;
        bool open = CargoLift.IsSupply(crate);              // it opens where it is put: the container's own size
        double CrateHalfY = open ? KitHalfY : StarAntRts.CrateHalfY, CrateHalfZ = open ? KitHalfZ : StarAntRts.CrateHalfZ;
        foreach (double sy in new[] { -1.0, 0, 1 })
            foreach (double sz in new[] { -1.0, 0, 1 })
            {
                double h = c.GetTerrainHeightFromDirCcf(double3.Normalize(at + y * (sy * CrateHalfY) + z * (sz * CrateHalfZ)), true);
                lo = Math.Min(lo, h); hi = Math.Max(hi, h);
            }
        if (hi - lo > MaxStep) return $"ground too uneven ({hi - lo:0.0} m)";
        foreach (Vehicle k in Crates())
        {
            if (k == crate) continue;
            if (StarAntCarry.OfCrate(k) is { } kj && kj.Stage == StarAntCarry.Stage.Carry) continue;   // on its way somewhere else
            double3 ky = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(k));
            if (Overlap(at, y, CrateHalfY + GhostGap, CrateHalfZ + GhostGap, StarAnt.CcfOf(k), ky, CrateHalfY, CrateHalfZ)) return "another crate is there";
        }
        foreach (StarAntCarry.Job j in StarAntCarry.Jobs)
            if (j.HasPlace && j.Crate != crate && Overlap(at, y, CrateHalfY + GhostGap, CrateHalfZ + GhostGap, j.PlaceAt, j.PlaceY, CrateHalfY, CrateHalfZ)) return "another crate goes there";
        foreach (Vehicle ship in CargoLift.Ships())
        {
            if (ship.Orbit.Parent != crate.Orbit.Parent) continue;
            if (Flat(StarAnt.CcfOf(ship) - at, at) < ShipClear) return "too close to the ship";
            if (CargoLift.PlatformFootprint(ship, out double3 pc, out double3 py, out double3 _, out double phy, out double phz) && Overlap(at, y, CrateHalfY, CrateHalfZ, pc, py, phy, phz)) return "on the lift";
        }
        return null;
    }

    /// <summary>Two boxes on the ground, seen from above: do they overlap (separating axes)?</summary>
    private static bool Overlap(double3 a, double3 ay, double ahy, double ahz, double3 b, double3 by, double bhy, double bhz)
    {
        double3 up = double3.Normalize(a);
        ay = double3.Normalize(ay - up * double3.Dot(ay, up));
        by = double3.Normalize(by - up * double3.Dot(by, up));
        double3 az = double3.Cross(up, ay), bz = double3.Cross(up, by), d = b - a;
        d -= up * double3.Dot(d, up);
        foreach (double3 ax in new[] { ay, az, by, bz })
        {
            double ra = ahy * Math.Abs(double3.Dot(ay, ax)) + ahz * Math.Abs(double3.Dot(az, ax));
            double rb = bhy * Math.Abs(double3.Dot(by, ax)) + bhz * Math.Abs(double3.Dot(bz, ax));
            if (Math.Abs(double3.Dot(d, ax)) > ra + rb) return false;
        }
        return true;
    }

    /// <summary>A crate's outline on the ground and up to its top, as the player will see it set down: filled faintly, edges bright.</summary>
    private static void DrawBox(Camera cam, ImDrawListPtr dl, float2 o, double3 at, double3 y, ImColor8 edge, ImColor8 fill, bool open = false)
    {
        if (_body is not Celestial c) return;
        double CrateHalfY = open ? KitHalfY : StarAntRts.CrateHalfY, CrateHalfZ = open ? KitHalfZ : StarAntRts.CrateHalfZ;
        double3 up = double3.Normalize(at);
        y = double3.Normalize(y - up * double3.Dot(y, up));
        double3 z = double3.Cross(up, y);
        double3 g = up * (c.MeanRadius + c.GetTerrainHeightFromDirCcf(up, true));
        doubleQuat ccf2Cce = _body.GetCcf2Cce();
        double3 bodyEgo = cam.GetPositionEgo(_body);
        var pts = new float2[8];
        int i = 0;
        foreach (double h in new[] { 0.02, CrateH })
            foreach (var (sy, sz) in new[] { (-1.0, -1.0), (1.0, -1.0), (1.0, 1.0), (-1.0, 1.0) })
            {
                float2 s = cam.EgoToScreen(bodyEgo + (g + up * h + y * (sy * CrateHalfY) + z * (sz * CrateHalfZ)).Transform(ccf2Cce));
                if (float.IsNaN(s.X)) return;
                pts[i++] = o + s;
            }
        dl.AddQuadFilled(pts[0], pts[1], pts[2], pts[3], fill);
        dl.AddQuadFilled(pts[4], pts[5], pts[6], pts[7], fill);
        for (int k = 0; k < 4; k++)
        {
            dl.AddLine(pts[k], pts[(k + 1) % 4], edge, 2);
            dl.AddLine(pts[4 + k], pts[4 + (k + 1) % 4], edge, 2);
            dl.AddLine(pts[k], pts[4 + k], edge, 1.5f);
        }
        // a mark from the top's middle to one long end, so a turn can be seen
        float2 end = new((pts[5].X + pts[6].X) * 0.5f, (pts[5].Y + pts[6].Y) * 0.5f), top = new((pts[4].X + pts[5].X + pts[6].X + pts[7].X) * 0.25f, (pts[4].Y + pts[5].Y + pts[6].Y + pts[7].Y) * 0.25f);
        if (open)
        {
            // the supply container: which side it opens to
            float2 side = new((pts[0].X + pts[1].X) * 0.5f, (pts[0].Y + pts[1].Y) * 0.5f);
            dl.AddLine(top, side, edge, 2);
            dl.AddText(new float2(side.X - 24, side.Y + 6), edge, "OPEN SIDE");
            return;
        }
        dl.AddLine(top, end, edge, 1.5f);
    }

    /// <summary>Right click with a crate selected: the blueprint there. No team yet: it gets one (the selected units, or the nearest free ones), which lifts it and takes it.</summary>
    private static void Place(Vehicle crate, double3 target)
    {
        string? why = Blocked(target, _ghostY, crate);
        if (why != null) { _message = "can't put it there: " + why; _messageUntil = Environment.TickCount64 / 1000.0 + 3; return; }
        StarAntCarry.Job? job = StarAntCarry.OfCrate(crate);
        if (job == null)
        {
            string msg = StarAntCarry.Start(crate, Selected.Count(v => StarAntCarry.OfAnt(v) == null) >= StarAntCarry.Need(crate) ? Selected : Units);
            job = StarAntCarry.OfCrate(crate);
            if (job == null) { _message = msg; _messageUntil = Environment.TickCount64 / 1000.0 + 4; return; }
        }
        if (job.Stage > StarAntCarry.Stage.Carry) { _message = "it is being set down: wait"; _messageUntil = Environment.TickCount64 / 1000.0 + 3; return; }
        StarAntCarry.SendPlace(job, target, _ghostY);
        foreach (Vehicle member in job.Ants) Selected.Add(member);
        _message = job.Stage == StarAntCarry.Stage.Carry ? "on its way to the blueprint" : "they pick it up, then take it to the blueprint";
        _messageUntil = Environment.TickCount64 / 1000.0 + 3;
        _markCcf = target;
        _markUntil = Environment.TickCount64 / 1000.0 + 1.5;
    }

    public static void Apply(Harmony h)
    {
        try { h.Patch(AccessTools.Method(typeof(FixedController), "OnFrame", new[] { typeof(IViewport), typeof(double) }), prefix: new HarmonyMethod(typeof(StarAntRts), nameof(CameraPrefix))); }
        catch (Exception ex) { _hookFailed = true; Log.Error("RTS: camera hook failed", ex); }
    }

    private static bool CameraPrefix(FixedController __instance)
    {
        if (!On || _body == null) return true;
        try
        {
            doubleQuat ccf2Cce = _body.GetCcf2Cce();
            double3 up = double3.Normalize(_focusCcf);
            double3 pos = _focusCcf + up * (_dist * Math.Sin(Pitch)) - _aheadCcf * (_dist * Math.Cos(Pitch));
            double3 look = double3.Normalize(_focusCcf - pos);
            double3 right = double3.Normalize(double3.Cross(look, up));
            __instance.Camera.PositionEcl = _body.GetPositionEcl() + pos.Transform(ccf2Cce);
            __instance.Camera.LocalRotation = Camera.LookAtRotation(look.Transform(ccf2Cce), double3.Cross(right, look).Transform(ccf2Cce));
            return false;
        }
        catch (Exception ex)
        {
            Log.Debug($"RTS camera: {ex.Message}");
            return true;
        }
    }

    /// <summary>Called once per frame.</summary>
    public static void Update()
    {
        if (Universe.CurrentSystem == null || _hookFailed) return;
        Vehicle? mine = Program.ControlledVehicle;
        Units.Clear();
        if (mine != null)
            foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
                if ((k is not KittenEva && StarAnt.Is(k) || k is KittenEva && Optimus.Is(k)) && !k.IsDisposed && k.Orbit.Parent == mine.Orbit.Parent && (k.Orbit.StateVectors.PositionCci - mine.Orbit.StateVectors.PositionCci).Length() < 5000)
                    Units.Add(k);
        Selected.RemoveWhere(v => v.IsDisposed);
        bool shipNear = mine != null && Ship() is Vehicle sh && sh.Orbit.Parent == mine.Orbit.Parent && (sh.Orbit.StateVectors.PositionCci - mine.Orbit.StateVectors.PositionCci).Length() < 5000;
        if (Units.Count == 0 && !shipNear && !Crates().Any(OptimusCrate.Is))
        {
            Around = Array.Empty<(Vehicle, double3, double)>();
            if (On) Switch(false);
            return;
        }
        // the teams go on whether this view is open or not
        // game time: under warp they go that much faster (11-06; on the wall clock a team went at real speed whatever the warp)
        double gameNow = KsaBridge.Now;
        double carryDt = _lastCarry > 0 ? Math.Clamp(gameNow - _lastCarry, 0, 0.1 * StarAntRail.MaxWarp) : 0;
        StarAntCarry.Update(carryDt);
        _lastCarry = gameNow;
        var around = new List<(Vehicle, double3, double)>(Units.Count + 4);
        foreach (Vehicle u in Units) around.Add((u, StarAnt.CcfOf(u), KeepUnit));
        Around = around.ToArray();
        // who was blocked plans again: one a frame
        foreach (Vehicle u in Units)
            if (StarAnt.WantsPlan(u)) { StarAnt.PlanAgain(u); break; }

        if (UI.Gui.Hidden) return;   // F2: the RTS buttons and the colony HUD hide (the teams go on, above)
        IGameViewport vp = Program.MainViewport;
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        ImGuiIOPtr io = ImGui.GetIO();
        float2 mouse = HlsCrew.FreeMouse();
        bool clickOnButton = DrawButton(dl, vp, mouse, io);
        _overButton = clickOnButton;
        if (!On)
        {
            try { Base.GameHud.DrawAlone(vp, dl, mouse); } catch (Exception ex) { Log.Debug($"tutorial: {ex.Message}"); }
            return;
        }
        Camera cam = vp.GetCamera();
        bool baseBusy = false;
        try { baseBusy = Base.BaseUi.RtsFrame(cam, vp, dl, mouse, clickOnButton); } catch (Exception ex) { Log.Debug($"base rts: {ex.Message}"); }
        double wall = Environment.TickCount64 / 1000.0, dt = Math.Min(wall - _last, 0.1);
        _last = wall;
        Move(io, mouse, vp, dt);
        if (!clickOnButton && !baseBusy) Mouse(cam, vp, mouse, dl);
        if (!io.WantCaptureKeyboard && ImGui.IsKeyPressed(ImGuiKey.R))
            foreach (Vehicle v in Selected) if (!Optimus.Is(v)) StarAnt.CycleRide(v);
        // J: the selected units become one group
        if (!io.WantCaptureKeyboard && ImGui.IsKeyPressed(ImGuiKey.J))
        {
            _message = StarAntCarry.Group(Selected.Where(v => !Optimus.Is(v)).ToHashSet());
            _messageUntil = wall + 4;
        }
        Draw(cam, vp, dl, wall);
    }

    private static bool DrawButton(ImDrawListPtr dl, IGameViewport vp, float2 mouse, ImGuiIOPtr io)
    {
        float2 p = vp.Position;
        float x0 = p.X + vp.Size.X * 0.5f - ButtonW * 0.5f, y0 = p.Y + 78, x1 = x0 + ButtonW, y1 = y0 + ButtonH;
        bool over = mouse.X >= x0 && mouse.X <= x1 && mouse.Y >= y0 && mouse.Y <= y1;
        Base.GameHud.RtsMarks.Clear();
        Base.GameHud.RtsMarks["rts"] = (new float2(x0, y0), new float2(x1, y1));
        ImColor8 back = On ? new ImColor8(255, 122, 28, over ? (byte)255 : (byte)235) : new ImColor8(26, 30, 34, over ? (byte)245 : (byte)205);
        Quad(dl, new float2(x0, y0), new float2(x1, y1), back);
        Outline(dl, new float2(x0, y0), new float2(x1, y1), On ? new ImColor8(255, 200, 150, 255) : new ImColor8(255, 122, 28, 255));
        dl.AddText(new float2(x0 + 26, y0 + 9), new ImColor8(255, 255, 255, 255), On ? "RTS   ON" : "RTS   OFF");
        if (On)
            dl.AddText(new float2(p.X + 12, p.Y + vp.Size.Y - 28), new ImColor8(255, 255, 255, 215),
                $"UNLOAD: the lift down.   Click a crate: its blueprint follows the mouse, Q/E turn it, right click to place it.   SET DOWN.   TAKE BACK, RAISE.   Left: select (box, Shift adds)   Right: go   J: group them   WASD or edges: move   Wheel: zoom   Q/E: turn   R: height      {Selected.Count} of {Units.Count} selected");
        if (over && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) Switch(!On);
        // a team or a group selected: its button, with a ship near or not
        if (On)
        {
            if (_crate is { IsDisposed: false } toLift && StarAntCarry.OfCrate(toLift) == null && SmallButton(dl, mouse, x0 + ButtonW + 8, y0 + 3, "LIFT"))
            {
                over = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                {
                    _message = StarAntCarry.Start(toLift, Selected.Count(v => StarAntCarry.OfAnt(v) == null) >= StarAntCarry.Need(toLift) ? Selected : Units);
                    _messageUntil = Environment.TickCount64 / 1000.0 + 4;
                    if (StarAntCarry.OfCrate(toLift) is { } taken) foreach (Vehicle member in taken.Ants) Selected.Add(member);
                }
            }
            // an Optimus crate selected: its robots out, one or all, and back in (user 11-06); one Optimus selected: take it by hand
            // the selected Optimus crate, or else the nearest one: always on screen (user 11-06: the buttons were missing)
            Vehicle? ocn = _crate is { IsDisposed: false } sc && OptimusCrate.Is(sc) ? sc : null;
            if (ocn == null && Program.ControlledVehicle is Vehicle me)
                ocn = Crates().Where(OptimusCrate.Is).OrderBy(c => (c.Orbit.StateVectors.PositionCci - me.Orbit.StateVectors.PositionCci).Length()).FirstOrDefault();
            if (ocn is Vehicle oc && StarAntCarry.OfCrate(oc) == null)
            {
                float ox = x0 - ButtonW - 4, oy = y1 + (Ship() != null ? 52 : 6);
                dl.AddText(new float2(ox - 120, oy + 9), new ImColor8(255, 255, 255, 230), OptimusCrate.Name(oc));
                bool o1 = SmallButton(dl, mouse, ox, oy, "OPTIMUS OUT"), oa = SmallButton(dl, mouse, ox + ButtonW + 8, oy, "ALL OUT"), oi = SmallButton(dl, mouse, ox + 2 * (ButtonW + 8), oy, "ALL IN");
                if (o1 || oa || oi) over = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && (o1 || oa || oi))
                {
                    _message = o1 ? Optimus.DeployNext(oc) : oa ? Optimus.DeployAll(oc) : Optimus.RecallAll(oc);
                    if (_message.Length == 0) _message = o1 ? "one Optimus out" : oa ? "every Optimus out, one behind the other" : "every Optimus back to its place";
                    _messageUntil = Environment.TickCount64 / 1000.0 + 4;
                }
            }
            if (Selected.Count == 1 && Selected.First() is KittenEva ok && Optimus.Is(ok))
            {
                bool c = SmallButton(dl, mouse, x0 - 3 * (ButtonW + 8), y0 + 3, "CONTROL"), bk = SmallButton(dl, mouse, x0 - 2 * (ButtonW + 8), y0 + 3, "TO ITS PLACE"),
                    ch = SmallButton(dl, mouse, x0 - (ButtonW + 8), y0 + 3, "CHARGE");
                if (c || bk || ch) over = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && Optimus.Of(ok) is Optimus.Bot ob)
                {
                    if (c) { Switch(false); Optimus.TakeControl(ok); }
                    if (bk) _message = Optimus.Recall(ob);
                    if (ch) _message = Optimus.GoCharge(ob);
                    _messageUntil = Environment.TickCount64 / 1000.0 + 4;
                }
            }
            StarAntCarry.Job? sel = Selected.Select(StarAntCarry.OfAnt).FirstOrDefault(t => t is { Stage: StarAntCarry.Stage.Carry });
            if (sel != null && SmallButton(dl, mouse, x0 + ButtonW + 8, y0 + 3, sel.Crate != null ? "SET DOWN" : "SPLIT"))
            {
                over = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) StarAntCarry.SetDown(sel);
            }
        }
        if (On && Ship() is Vehicle ship)
        {
            float bx = x0 - ButtonW * 0.5f - 4, by = y1 + 6;
            bool a = SmallButton(dl, mouse, bx, by, "UNLOAD"), b = SmallButton(dl, mouse, bx + ButtonW + 8, by, "TAKE BACK");
            if (a || b) over = true;
            if (CargoLift.CanRaise(ship) && SmallButton(dl, mouse, bx + 2 * (ButtonW + 8), by, "RAISE"))
            {
                over = true;
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) CargoLift.Raise(ship);
            }
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (a) { _message = CargoLift.Unload(ship); _messageUntil = Environment.TickCount64 / 1000.0 + 4; }
                if (b) { _message = CargoLift.Recover(ship, Selected); _messageUntil = Environment.TickCount64 / 1000.0 + 4; }
            }
            string line = (CargoLift.Ships().Count > 1 ? ship.Id + ": " : "") + (CargoLift.AutoText(ship).Length > 0 ? CargoLift.AutoText(ship) : $"lift: {CargoLift.Text(ship)}   aboard: {CargoLift.AntsAboard(ship)} StarAnts" + (CargoLift.Charging > 0 ? $"   charging on the pad: {CargoLift.Charging}" + (CargoLift.ShipBatteryFlat ? " (ship battery flat)" : "") : ""));
            dl.AddText(new float2(bx, by + 34), new ImColor8(255, 255, 255, 230), line);
        }
        if (On && _message.Length > 0 && Environment.TickCount64 / 1000.0 < _messageUntil)
            dl.AddText(new float2(x0 - 60, y1 + 62), new ImColor8(255, 184, 48, 255), _message);
        return over;
    }

    /// <summary>Who is controlled when this view is left.</summary>
    internal static void BackTo(Vehicle v) { if (On) _prevControlled = v; }

    private static void Switch(bool on)
    {
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.BaseCamera;
        if (on)
        {
            Vehicle? mine = Program.ControlledVehicle;
            if (mine == null) return;
            _prevControlled = mine;
            // the keys must not reach anything else: control on a unit, which ignores them while this is on
            // never an Optimus (a KSA kitten): controlled, it took no RTS orders (11-06 "mientras estoy en el modo RTS no se mueven")
            Vehicle first = StarAnt.Is(mine) || Units.Count == 0 ? mine : Units.FirstOrDefault(u => !Optimus.Is(u)) ?? mine;
            if (Optimus.Is(first)) first = Crates().FirstOrDefault(OptimusCrate.Is) ?? first;
            if (first != mine) Control(first);
            _body = first.Orbit.Parent;
            _focusCcf = StarAnt.CcfOf(first);
            double3 up = double3.Normalize(_focusCcf);
            // on the ground: a ship's centre is 20 m up
            if (_body is Celestial gc) _focusCcf = up * (gc.MeanRadius + gc.GetTerrainHeightFromDirCcf(up, true));
            double3 ahead = new double3(0, 1, 0).Transform(StarAnt.Body2Ccf(first));
            _aheadCcf = double3.Normalize(ahead - up * double3.Dot(ahead, up));
            _dist = Units.Count == 0 ? 60 : 30;
            _prevMode = (vp as ViewportBase)?.Mode ?? CameraMode.Orbit;
            if (_prevMode == CameraMode.Fixed) _prevMode = CameraMode.Orbit;
            On = true;
            _last = Environment.TickCount64 / 1000.0;
            try { if (vp.FixedController.CameraRotation.LengthSquared() < 1e-6) vp.FixedController.CameraRotation = new double3(1, 0, 0); } catch { }
            vp.SetCameraMode(CameraMode.Fixed);
            // the camera is posed by CameraPrefix wherever it follows: it follows a vehicle, not the Moon - following the body KSA's physics bubble
            // stopped the Optimus (KSA kittens) walking: "Landed", speed 0, until RTS off (11-06)
            if (!ReferenceEquals(cam.Following, first)) cam.SetFollow(first, cam.TidalLocking, changeControl: false, alert: false);
            Log.Info($"RTS on, {Units.Count} units");
        }
        else
        {
            On = false;
            _dragging = false;
            vp.SetCameraMode(_prevMode);
            Vehicle? back = _prevControlled != null && !_prevControlled.IsDisposed ? _prevControlled : Program.ControlledVehicle;
            if (back != null)
            {
                if (back != Program.ControlledVehicle) Control(back);
                cam.SetFollow(back, cam.TidalLocking, changeControl: false, alert: false);
            }
            Log.Info("RTS off");
        }
    }

    /// <summary>Test only (LegTest cargotest): the view on, over this cargo ship's platform.</summary>
    public static void TestView(Vehicle ship)
    {
        Units.Clear();
        Switch(true);
        if (!CargoLift.LandingSpot(ship, out double3 mid, out _, out double3 outw, out _)) return;
        double3 up = double3.Normalize(mid), back = -outw;
        _focusCcf += (mid - StarAnt.CcfOf(ship)) - up * double3.Dot(mid - StarAnt.CcfOf(ship), up);
        _aheadCcf = double3.Normalize(back - up * double3.Dot(back, up));
        _dist = 26;
    }

    private static void Control(Vehicle v) => AccessTools.Method(typeof(Universe), "ControlVehicle")?.Invoke(null, new object[] { v.Id });

    private static void Move(ImGuiIOPtr io, float2 mouse, IGameViewport vp, double dt)
    {
        double3 up = double3.Normalize(_focusCcf);
        double3 right = double3.Cross(_aheadCcf, up);
        double a = 0, s = 0, t = 0;
        if (!io.WantCaptureKeyboard)
        {
            a = (ImGui.IsKeyDown(ImGuiKey.W) ? 1 : 0) - (ImGui.IsKeyDown(ImGuiKey.S) ? 1 : 0);
            s = (ImGui.IsKeyDown(ImGuiKey.D) ? 1 : 0) - (ImGui.IsKeyDown(ImGuiKey.A) ? 1 : 0);
            t = (ImGui.IsKeyDown(ImGuiKey.E) ? 1 : 0) - (ImGui.IsKeyDown(ImGuiKey.Q) ? 1 : 0);
        }
        {
            float2 p = vp.Position;
            bool inside = mouse.X >= p.X && mouse.X <= p.X + vp.Size.X && mouse.Y >= p.Y && mouse.Y <= p.Y + vp.Size.Y;
            if (inside && !_dragging)
            {
                if (mouse.X <= p.X + EdgePx) s = -1;
                else if (mouse.X >= p.X + vp.Size.X - EdgePx) s = 1;
                if (mouse.Y <= p.Y + EdgePx) a = 1;
                else if (mouse.Y >= p.Y + vp.Size.Y - EdgePx) a = -1;
            }
            if (io.MouseWheel != 0) Zoomed = true;
            if (io.MouseWheel != 0) _dist = Math.Clamp(_dist * Math.Pow(0.87, io.MouseWheel), MinDist, MaxDist);
        }
        if (t != 0 && Base.BaseUi.Placing) t = 0;
        if (t != 0 && Placing)
        {
            // the blueprint turns, not the view
            double3 gu = double3.Normalize(_focusCcf);
            double ga = -t * GhostTurn * dt;
            _ghostY = double3.Normalize(_ghostY * Math.Cos(ga) + double3.Cross(gu, _ghostY) * Math.Sin(ga));
            t = 0;
        }
        if (t != 0)
        {
            Turned = true;
            double angle = -t * TurnSpeed * dt;
            _aheadCcf = double3.Normalize(_aheadCcf * Math.Cos(angle) + double3.Cross(up, _aheadCcf) * Math.Sin(angle));
        }
        if (a == 0 && s == 0) return;
        Moved = true;
        _focusCcf += (_aheadCcf * a + right * s) * (PanSpeed * _dist * dt);
        // keeps on the ground, whatever its shape: smoothly, the view must not jump with each bump
        double3 dir = double3.Normalize(_focusCcf);
        if (_body is Celestial c)
        {
            double r = _focusCcf.Length(), want = c.MeanRadius + c.GetTerrainHeightFromDirCcf(dir, true);
            _focusCcf = dir * (r + (want - r) * Math.Min(dt * 2, 1));
        }
        up = dir;
        _aheadCcf = double3.Normalize(_aheadCcf - up * double3.Dot(_aheadCcf, up));
    }

    private static void Mouse(Camera cam, IGameViewport vp, float2 mouse, ImDrawListPtr dl)
    {
        float2 o = vp.Position;
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) { _dragging = true; _dragFrom = mouse; }
        if (_dragging)
        {
            float2 a = new(Math.Min(_dragFrom.X, mouse.X), Math.Min(_dragFrom.Y, mouse.Y)), b = new(Math.Max(_dragFrom.X, mouse.X), Math.Max(_dragFrom.Y, mouse.Y));
            bool box = b.X - a.X > ClickPx || b.Y - a.Y > ClickPx;
            if (box)
            {
                Quad(dl, a, b, new ImColor8(90, 225, 140, 45));
                Outline(dl, a, b, new ImColor8(90, 225, 140, 255));
            }
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                _dragging = false;
                if (!ImGui.GetIO().KeyShift) { Selected.Clear(); _crate = null; }
                // a click on a crate takes the crate, and whoever is under it or carrying it: they cannot be seen to be clicked
                if (!box && CrateUnder(cam, o, mouse) is Vehicle clicked)
                {
                    SelectCrate(clicked);
                    if (StarAntCarry.OfCrate(clicked) is { } mine) foreach (Vehicle member in mine.Ants) Selected.Add(member);
                    else
                    {
                        double3 at = StarAnt.CcfOf(clicked);
                        foreach (Vehicle v in Units) if (Flat(StarAnt.CcfOf(v) - at, at) < 2.8) Selected.Add(v);
                    }
                    return;
                }
                Vehicle? nearest = null;
                float best = (float)PickPx;
                foreach (Vehicle v in Units)
                {
                    float2 s = cam.EgoToScreen(cam.GetPositionEgo(v));
                    if (float.IsNaN(s.X)) continue;
                    s = o + s;
                    if (box) { if (s.X >= a.X && s.X <= b.X && s.Y >= a.Y && s.Y <= b.Y) Selected.Add(v); }
                    else
                    {
                        float d = MathF.Sqrt((s.X - mouse.X) * (s.X - mouse.X) + (s.Y - mouse.Y) * (s.Y - mouse.Y));
                        if (d < best) { best = d; nearest = v; }
                    }
                }
                if (nearest != null) Selected.Add(nearest);
                if (!box) foreach (Vehicle crate in Crates())
                    {
                        float2 s = cam.EgoToScreen(cam.GetPositionEgo(crate));
                        if (float.IsNaN(s.X)) continue;
                        s = o + s;
                        if (StarAntCarry.OfCrate(crate) is { } job && MathF.Abs(s.X - mouse.X) < 60 && MathF.Abs(s.Y - mouse.Y) < 40) foreach (Vehicle member in job.Ants) Selected.Add(member);
                    }
                foreach (Vehicle v in Selected.ToList())
                    if (StarAntCarry.OfAnt(v) is { } team) foreach (Vehicle member in team.Ants) Selected.Add(member);
            }
        }
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right) && (Selected.Count > 0 || _crate != null) && GroundUnder(cam, o, mouse, out double3 target))
        {
            Vehicle? crateHit = CrateUnder(cam, o, mouse);
            // a crate selected: right click on the ground puts its blueprint there (user 11-06)
            if (Placing && crateHit == null)
            {
                Place(_crate!, target);
                return;
            }
            if (crateHit != null && StarAntCarry.OfCrate(crateHit) != null) crateHit = null;
            if (crateHit != null)
            {
                _message = StarAntCarry.Start(crateHit, Selected);
                _messageUntil = Environment.TickCount64 / 1000.0 + 4;
            }
            else
            {
                foreach (StarAntCarry.Job j in Selected.Select(StarAntCarry.OfAnt).Where(j => j != null).Distinct().ToList()!)
                {
                    if (j!.Stage == StarAntCarry.Stage.Carry) StarAntCarry.Send(j, target);
                    else StarAntCarry.Cancel(j);
                }
                var free = Selected.Where(v => StarAntCarry.OfAnt(v) == null).ToList();
                // right click on a building site with Optimus selected: they go and help there (user 11-10)
                var optis = free.Where(Optimus.Is).ToList();
                if (optis.Count > 0 && Base.BaseUi.SiteUnder(target) is Base.BaseWorld.Site site)
                {
                    int n = Base.BaseJobs.AssignTo(site, optis.Select(v => Optimus.Of(v)).Where(b => b != null)!);
                    _message = $"{n} Optimus sent to {site.Name}";
                    _messageUntil = Environment.TickCount64 / 1000.0 + 4;
                    free = free.Where(v => !Optimus.Is(v)).ToList();
                }
                if (free.Count > 0) Send(target, free);
                _markCcf = target;
                _markUntil = Environment.TickCount64 / 1000.0 + 1.5;
            }
        }
    }

    /// <summary>For the base (BaseUi): the ground under the mouse, the body, the view's ahead.</summary>
    public static bool GroundAt(Camera cam, float2 origin, float2 mouse, out double3 ccf) => GroundUnder(cam, origin, mouse, out ccf);
    public static IParentBody? Body => _body;
    /// <summary>The Optimus selected now (BaseUi's STOP WORK / AUTO WORK).</summary>
    public static List<Optimus.Bot> SelectedOptimus() => Selected.Where(v => !v.IsDisposed && Optimus.Is(v)).Select(v => Optimus.Of(v)).Where(b => b != null).Select(b => b!).ToList();
    public static double3 AheadCcf => _aheadCcf;

    /// <summary>The ground under the mouse: the ray from the camera against the sphere of the height there, twice, the terrain looked up where it lands.</summary>
    private static bool GroundUnder(Camera cam, float2 origin, float2 mouse, out double3 ccf)
    {
        ccf = default;
        if (_body is not Celestial c) return false;
        Ray ray = cam.ScreenToEgoRay(mouse - origin);
        doubleQuat cce2Ccf = c.GetCcf2Cce().Inverse();
        double3 from = (cam.PositionEcl - c.GetPositionEcl()).Transform(cce2Ccf), dir = double3.Normalize(ray.Direction.Transform(cce2Ccf));
        double radius = _focusCcf.Length();
        for (int i = 0; i < 3; i++)
        {
            double b = double3.Dot(from, dir), q = b * b - from.LengthSquared() + radius * radius;
            if (q < 0) return false;
            double t = -b - Math.Sqrt(q);
            if (t < 0) return false;
            ccf = from + dir * t;
            double3 hit = double3.Normalize(ccf);
            radius = c.MeanRadius + c.GetTerrainHeightFromDirCcf(hit, true);
        }
        return true;
    }

    /// <summary>A block facing where they go, centred on the point; each takes the place on its own side, so they cross as little as they can.</summary>
    public static void Send(double3 target, List<Vehicle> list)
    {
        double3 from = double3.Zero;
        foreach (Vehicle v in list) from += StarAnt.CcfOf(v);
        from /= list.Count;
        double3 up = double3.Normalize(target), go = target - from;
        go -= up * double3.Dot(go, up);
        go = go.Length() > 0.5 ? double3.Normalize(go) : _aheadCcf;
        double3 side = double3.Cross(go, up);
        int cols = (int)Math.Ceiling(Math.Sqrt(list.Count)), rows = (int)Math.Ceiling(list.Count / (double)cols);
        var sorted = list.OrderByDescending(v => double3.Dot(StarAnt.CcfOf(v), go)).ToList();
        int i = 0;
        for (int r = 0; r < rows && i < sorted.Count; r++)
        {
            var row = sorted.Skip(i).Take(cols).OrderBy(v => double3.Dot(StarAnt.CcfOf(v), side)).ToList();
            for (int k = 0; k < row.Count; k++)
            {
                double3 at = target - go * ((r - (rows - 1) * 0.5) * SpaceAlong) + side * ((k - (row.Count - 1) * 0.5) * SpaceAcross);
                if (Optimus.Is(row[k])) Optimus.Order(row[k], at);
                else StarAnt.Order(row[k], at);
            }
            i += row.Count;
        }
        _markCcf = target;
        _markUntil = Environment.TickCount64 / 1000.0 + 1.5;
        Log.Info($"RTS: {list.Count} units sent");
    }

    /// <summary>The crate the mouse is on, as it is seen: its box on the screen, top and all. The point of the ground under the mouse falls far behind a 3 m crate (11-05: every click on one was a "go there").</summary>
    private static Vehicle? CrateUnder(Camera cam, float2 o, float2 mouse)
    {
        foreach (Vehicle c in Crates())
            if (CrateRect(cam, o, c, out float2 a, out float2 b) && mouse.X >= a.X && mouse.X <= b.X && mouse.Y >= a.Y && mouse.Y <= b.Y) return c;
        return null;
    }

    private static bool CrateRect(Camera cam, float2 o, Vehicle c, out float2 a, out float2 b)
    {
        {
            double3 ego = cam.GetPositionEgo(c);
            doubleQuat a2e = c.Asmb2Ego;
            double3 com = c.CenterOfMassAsmb;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            bool ok = true;
            foreach (double h in new[] { 0.0, 3.3 })
                foreach (double y in new[] { -2.5, 2.5 })
                    foreach (double z in new[] { -1.25, 1.25 })
                    {
                        float2 s = cam.EgoToScreen(ego + (new double3(h, y, z) - com).Transform(a2e));
                        if (float.IsNaN(s.X)) { ok = false; continue; }
                        s = o + s;
                        x0 = Math.Min(x0, s.X); y0 = Math.Min(y0, s.Y); x1 = Math.Max(x1, s.X); y1 = Math.Max(y1, s.Y);
                    }
            a = new float2(x0, y0); b = new float2(x1, y1);
            return ok;
        }
    }

    private static void Draw(Camera cam, IGameViewport vp, ImDrawListPtr dl, double wall)
    {
        float2 o = vp.Position;
        if (_body is Celestial ground) try { RtsGround.Draw(cam, vp, dl, ground, _focusCcf, Placing); } catch (Exception ex) { Log.Debug($"rts ground: {ex.Message}"); }
        if (_crate is { IsDisposed: false } sel)
        {
            double3 sEgo = cam.GetPositionEgo(sel);
            doubleQuat sQ = sel.Asmb2Ego;
            double3 sCom = sel.CenterOfMassAsmb;
            float2 T(double y, double z) => o + cam.EgoToScreen(sEgo + (new double3(3.32, y, z) - sCom).Transform(sQ));
            ImColor8 g = new(90, 225, 140, 255);
            float2 ta = T(-2.5, -1.25), tb = T(2.5, -1.25), tc = T(2.5, 1.25), td = T(-2.5, 1.25);
            dl.AddLine(ta, tb, g, 2); dl.AddLine(tb, tc, g, 2); dl.AddLine(tc, td, g, 2); dl.AddLine(td, ta, g, 2);
        }
        // the blueprints already given: faint, where each crate will go
        foreach (StarAntCarry.Job j in StarAntCarry.Jobs)
            if (j.HasPlace) DrawBox(cam, dl, o, j.PlaceAt, j.PlaceY, new ImColor8(90, 225, 140, 150), new ImColor8(90, 225, 140, 28), j.Crate != null && CargoLift.IsSupply(j.Crate));
        float2 mouseNow = HlsCrew.FreeMouse();
        // the one under the mouse: green where it fits, red where it does not
        if (Placing && !_overButton && !_dragging && CrateUnder(cam, o, mouseNow) == null && GroundUnder(cam, o, mouseNow, out double3 ghostAt))
        {
            string? why = Blocked(ghostAt, _ghostY, _crate!);
            bool ok = why == null;
            DrawBox(cam, dl, o, ghostAt, _ghostY, ok ? new ImColor8(90, 225, 140, 255) : new ImColor8(235, 70, 60, 255), ok ? new ImColor8(90, 225, 140, 55) : new ImColor8(235, 70, 60, 55), CargoLift.IsSupply(_crate!));
            dl.AddText(new float2(mouseNow.X + 16, mouseNow.Y + 6), ok ? new ImColor8(90, 225, 140, 255) : new ImColor8(235, 70, 60, 255), ok ? "Right click: put it here   Q/E: turn it" : why!);
        }
        // over a crate: what a right click would do there
        if (CrateUnder(cam, o, mouseNow) is Vehicle hover)
        {
            bool taken = StarAntCarry.OfCrate(hover) != null;
            string tip = taken ? "carried: right click on the ground for its blueprint, SET DOWN to leave it here" : _crate == hover ? "move the mouse to the ground: its blueprint" : Selected.Count(v => StarAntCarry.OfAnt(v) == null) >= 4 ? "Right click: PICK UP" : "click to select it";
            dl.AddText(new float2(mouseNow.X + 16, mouseNow.Y + 6), new ImColor8(255, 184, 48, 255), tip);
            double3 ego = cam.GetPositionEgo(hover);
            doubleQuat a2e = hover.Asmb2Ego;
            double3 com = hover.CenterOfMassAsmb;
            float2 C(double y, double z) => o + cam.EgoToScreen(ego + (new double3(0.02, y, z) - com).Transform(a2e));
            ImColor8 orange = new(255, 122, 28, 255);
            float2 a = C(-2.5, -1.25), b = C(2.5, -1.25), c = C(2.5, 1.25), d = C(-2.5, 1.25);
            dl.AddLine(a, b, orange, 2); dl.AddLine(b, c, orange, 2); dl.AddLine(c, d, orange, 2); dl.AddLine(d, a, orange, 2);
        }
        ImColor8 green = new(90, 225, 140, 255), line = new(90, 225, 140, 90);
        if (_body == null) return;
        doubleQuat ccf2Cce = _body.GetCcf2Cce();
        double3 bodyEgo = cam.GetPositionEgo(_body);
        foreach (Vehicle v in Selected)
        {
            double3 ego = cam.GetPositionEgo(v);
            doubleQuat a2e = v.Asmb2Ego;
            double3 com = v.CenterOfMassAsmb;
            float2 last = default;
            bool have = false, broken = false;
            float2 first = default;
            if (Optimus.Is(v))
            {
                // an Optimus: a round ring at its feet (user 11-06), its body's assembly: feet at 0, up -Z; and a line to where it goes
                for (int k = 0; k <= 32; k++)
                {
                    double an = k * Math.PI / 16;
                    float2 s = cam.EgoToScreen(ego + (new double3(0.38 * Math.Cos(an), 0.38 * Math.Sin(an), -0.02) - com).Transform(a2e));
                    if (float.IsNaN(s.X)) { have = false; continue; }
                    s = o + s;
                    if (have) dl.AddLine(last, s, green, 2);
                    last = s;
                    have = true;
                }
                if (Optimus.Of(v)?.Goal is double3 og)
                {
                    float2 a = cam.EgoToScreen(ego), b = cam.EgoToScreen(bodyEgo + og.Transform(ccf2Cce));
                    if (!float.IsNaN(a.X) && !float.IsNaN(b.X)) dl.AddLine(o + a, o + b, line, 1);
                }
                continue;
            }
            foreach (var (y, z) in new[] { (0.82, 0.60), (0.82, -0.60), (-0.82, -0.60), (-0.82, 0.60) })
            {
                float2 s = cam.EgoToScreen(ego + (new double3(0.27, y, z) - com).Transform(a2e));
                if (float.IsNaN(s.X)) { broken = true; break; }
                s = o + s;
                if (have) dl.AddLine(last, s, green, 2);
                else first = s;
                last = s;
                have = true;
            }
            if (have && !broken) dl.AddLine(last, first, green, 2);
            if (StarAnt.OrderOf(v) is double3 goal)
            {
                float2 a = cam.EgoToScreen(ego), b = cam.EgoToScreen(bodyEgo + goal.Transform(ccf2Cce));
                if (!float.IsNaN(a.X) && !float.IsNaN(b.X)) dl.AddLine(o + a, o + b, line, 1);
            }
        }
        if (wall < _markUntil)
        {
            float2 m = cam.EgoToScreen(bodyEgo + _markCcf.Transform(ccf2Cce));
            if (!float.IsNaN(m.X))
            {
                m = o + m;
                float r = 6 + 14 * (float)(_markUntil - wall);
                ImColor8 c = new(255, 122, 28, 255);
                dl.AddLine(new float2(m.X - r, m.Y), new float2(m.X, m.Y - r * 0.6f), c, 2);
                dl.AddLine(new float2(m.X, m.Y - r * 0.6f), new float2(m.X + r, m.Y), c, 2);
                dl.AddLine(new float2(m.X + r, m.Y), new float2(m.X, m.Y + r * 0.6f), c, 2);
                dl.AddLine(new float2(m.X, m.Y + r * 0.6f), new float2(m.X - r, m.Y), c, 2);
            }
        }
    }

    private static void Quad(ImDrawListPtr dl, float2 a, float2 b, ImColor8 c) => dl.AddQuadFilled(a, new float2(b.X, a.Y), b, new float2(a.X, b.Y), c);

    private static void Outline(ImDrawListPtr dl, float2 a, float2 b, ImColor8 c)
    {
        dl.AddLine(a, new float2(b.X, a.Y), c, 1.5f);
        dl.AddLine(new float2(b.X, a.Y), b, c, 1.5f);
        dl.AddLine(b, new float2(a.X, b.Y), c, 1.5f);
        dl.AddLine(new float2(a.X, b.Y), a, c, 1.5f);
    }
}
