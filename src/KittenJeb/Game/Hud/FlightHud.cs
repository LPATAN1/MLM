using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Core.Math;
using KittenJeb.Game.Base;
using KittenJeb.Game.Econ;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;
using static KittenJeb.Game.Base.HudKit;
using Col = KittenJeb.Game.Base.Col;
using Craft = KittenJeb.Game.Econ.Craft;

namespace KittenJeb.Game.Hud;

/// <summary>
/// Our own flight screen, always there (user 12-25: "una UI totalmente nueva que siempre esté funcionando y se quite con el F2, tipo poder intercambiar entre la
/// normal y la nuestra"): the company's money to the dollar along the top, the vehicle flown on the left, all that is in flight on the right. Its button changes to
/// KSA's own gauges and back (GaugesPrefix keeps those from being drawn; nothing of theirs is changed). Nothing is drawn at the bottom centre.
/// </summary>
internal static class FlightHud
{
    internal const float BarH = 40, CardW = 300;
    private static readonly Col Ink = new(9, 11, 14, 226), Line = new(255, 255, 255, 34), LineHi = new(255, 255, 255, 90), Hover = new(255, 255, 255, 22),
        White = new(236, 239, 242, 255), Grey = new(150, 157, 166, 255), Dim = new(112, 119, 128, 255), Blue = new(78, 160, 255, 255), Orange = new(255, 150, 40, 255);

    public static bool On => Config.Current.OwnHud;

    /// <summary>The flight cards: not on foot, not inside a cabin, not over the base (it has its own panels under the bar).</summary>
    private static bool Cards => On && !StarAntRts.On && !GroundCrew.GroundCam.On && Program.ControlledVehicle is { IsDisposed: false } and not KittenEva && Program.GetCameraMode() != CameraMode.IVA;

    /// <summary>KSA's own gauges stay away while ours are up. Read from the drawing too: only plain reads here.</summary>
    internal static bool HidesGauges { get; private set; }

    // ------------------------------------------------------------------ what it shows, read four times a second
    internal sealed class Info
    {
        public Vehicle? V;
        public string Name = "", With = "", Situation = "", Status = "", Clock = "", Doubt = "";
        public double Speed, Alt, Vertical, Ap, Pe, Incl, ToAp;
        public bool Orbital, Bound, Ground, CanLaunch, Counting, CanRecover, EnginesOn;
        public int Lit, Engines;
        public readonly List<EngineModes.Dot> Dots = new();                 // a cluster's engines, seen from below, while it flies
        public float Throttle;
        public double Booster = double.NaN, Ship = double.NaN;      // propellant left, 0..1
        public double PropT;
        public int Hold = -1;                                         // which of Holds is on
    }

    internal readonly record struct Other(Vehicle? V, string Name, string Where, bool Mine, bool Arms);

    internal static Info Now = new();
    internal static List<Other> Fly = new();
    private static double _readAt, _listAt;

    internal static readonly (string label, FlightComputerAttitudeTrackTarget to)[] Holds =
    {
        ("PRO", FlightComputerAttitudeTrackTarget.Prograde), ("RETRO", FlightComputerAttitudeTrackTarget.Retrograde), ("NORM", FlightComputerAttitudeTrackTarget.Normal),
        ("ANTI", FlightComputerAttitudeTrackTarget.AntiNormal), ("OUT", FlightComputerAttitudeTrackTarget.RadialOut), ("IN", FlightComputerAttitudeTrackTarget.RadialIn),
    };

    private static string Short(double m) => Math.Abs(m) < 10000 ? $"{m:#,0} m" : Math.Abs(m) < 1e7 ? $"{m / 1000:#,0.0} km" : $"{m / 1000:#,0} km";

    private static void Read(Vehicle v) => Now = Of(v);

    /// <summary>All its numbers now (mission control reads them too).</summary>
    internal static Info Of(Vehicle v)
    {
        var i = new Info { V = v, Name = v.Id };
        Orbit o = v.Orbit;
        IParentBody body = o.Parent;
        var planet = KsaBridge.Planet(body);
        Vec3 r = KsaBridge.V(o.StateVectors.PositionCci), vel = KsaBridge.V(o.StateVectors.VelocityCci), vs = vel - planet.SurfaceVelocity(r);
        i.Alt = Math.Max(0, v.GetRadarAltitude());
        i.Ground = KsaBridge.OnGround(v);
        i.Vertical = Vec3.Dot(vs, LocalFrame.At(r).Up);
        i.Ap = o.ApoapsisAltitude; i.Pe = o.PeriapsisAltitude;
        i.Bound = i.Ap > i.Pe - 1 && i.Ap < 1e10;
        i.Orbital = i.Pe > 0 && !i.Ground;
        i.Speed = i.Orbital ? vel.Length : vs.Length;
        i.Incl = MathUtil.Rad2Deg * Math.Acos(Math.Clamp(Vec3.Cross(r, vel).Normalized().Z, -1, 1));
        string at = ((IObjectId)body).Id == "Luna" ? "the Moon" : ((IObjectId)body).Id == "Earth" ? "the Earth" : ((IObjectId)body).Id;
        i.Situation = i.Ground ? "standing on " + at : i.Orbital ? "in orbit round " + at : "over " + at;
        (i.Lit, _) = KsaBridge.EngineStatus(v);
        i.EnginesOn = KsaBridge.EngineThrusting(v);
        if (!i.EnginesOn) i.Lit = 0;
        i.Engines = v.Parts.Own<EngineController>().Length;
        if (!i.Ground)
        {
            EngineModes.Dots(v, i.EnginesOn, i.Dots);
            if (i.Dots.Count > 0) { i.Engines = i.Dots.Count; i.Lit = i.Dots.Count(d => d.State == 2); }
        }
        i.Doubt = Poll.Flaws.Doubts(v);
        if (i.Ground && i.Doubt.Length > 0) EngineModes.Dots(v, i.EnginesOn, i.Dots);          // on the pad only when there is something to point at
        i.Throttle = v.GetManualThrottle();
        Propellant(v, i);
        var crafts = Fleet.In(v.Id);
        i.With = string.Join(" + ", crafts.OrderBy(c => c.Booster).Select(c => $"{c.Name}, {(c.Flights == 0 ? "first flight" : c.Flights == 1 ? "1 flight" : $"{c.Flights} flights")}"));
        i.CanRecover = crafts.Any(c => c.State == "arms") && MissionMenu.WhyNotIn(v).Length == 0;
        bool pad = PadLaunch.Detect(v);
        bool asked = pad && Poll.LaunchPoll.Running(v);
        i.Counting = pad && PadLaunch.Running(v) || asked;
        i.CanLaunch = pad && !i.Counting && PadLaunch.Enabled(v);
        double tm = PadLaunch.TMinus(v);
        i.Clock = i.Counting && tm > 0 ? $"T-{Math.Ceiling(tm):0} s" : crafts.SelectMany(c => c.Story).Where(l => l.What.StartsWith("flight", StringComparison.Ordinal)).Select(l => l.T).DefaultIfEmpty(double.NaN).Max() is var t0
            && !double.IsNaN(t0) && !i.Ground && Money.Now >= t0 ? "T+ " + Dur.Of(Money.Now - t0) : "";
        if (asked) i.Clock = "GO / NO GO";
        string? s = asked ? Poll.LaunchPoll.Status(v) : i.Counting ? PadLaunch.Status(v) : Autopilots.TryGet(v, out var ap) && ap?.Driver is { } d ? d.Status : HlsTrip.Active && StarshipControl.IsHls(v) ? HlsTrip.Status : Vent.Active(v) ? Vent.Status(v) : null;
        if (PayloadDeploy.IsRunning(v)) s = (Rideshare.RideOps.Column(v) != null ? "Rideshare: " : "Payload: ") + PayloadDeploy.Status(v);
        i.Status = string.IsNullOrWhiteSpace(s) ? "" : s;
        if (v.FlightComputer.AttitudeMode == FlightComputerAttitudeMode.Auto)
            for (int k = 0; k < Holds.Length; k++) if (v.FlightComputer.AttitudeTrackTarget == Holds[k].to) i.Hold = k;
        return i;
    }

    internal static void Propellant(Vehicle v, Info i, bool passive = false)
    {
        i.PropT = 0;
        var hers = PropTransfer.Hers(v, passive, out _);          // docked: one ship's only
        PartTree tree = v.Parts;
        var moles = tree.Moles.States;
        double bm = 0, bv = 0, sm = 0, sv = 0;
        foreach (Tank t in tree.Own<Tank>())
        {
            string id = t.FullPart.Template.Id;
            if (id.StartsWith("KJGSE_", StringComparison.Ordinal) || !(t.StorageVolume > 0) || hers != null && !hers(t.FullPart)) continue;
            i.PropT += t.ComputeSubstanceMass(moles) / 1000.0;
            if (id.StartsWith("KJV3_BOOSTER", StringComparison.Ordinal)) { bm += t.ComputeSubstanceVolume(moles); bv += t.StorageVolume; }
            else { sm += t.ComputeSubstanceVolume(moles); sv += t.StorageVolume; }
        }
        if (bv > 0) i.Booster = Math.Clamp(bm / bv, 0, 1);
        if (sv > 0) i.Ship = Math.Clamp(sm / sv, 0, 1);
    }

    private static void List()
    {
        var l = new List<Other>();
        var seen = new HashSet<string>();
        foreach (Craft c in Fleet.Crafts.Where(c => c.State is "arms" or "flight" or "pad").OrderBy(c => c.State == "arms" ? 0 : c.State == "flight" ? 1 : 2))
        {
            if (MissionMenu.World(c) is not { } v || !seen.Add(v.Id)) continue;
            l.Add(new Other(v, string.Join(" + ", Fleet.In(v.Id).OrderBy(x => x.Booster).Select(x => x.Name)), MissionMenu.Where(c), Program.ControlledVehicle == v, c.State == "arms"));
        }
        Fly = l;
    }

    // ------------------------------------------------------------------ every frame
    private static float2 _m;
    private static bool _hover, _click;
    private static bool In(float2 a, float2 b) => _hover && _m.X >= a.X && _m.X <= b.X && _m.Y >= a.Y && _m.Y <= b.Y;

    /// <summary>How far down the OUR UI button stands: the menu bar, the empty rest of its window, and a little air.</summary>
    internal static float BackY(float top, float bar) => MathF.Round(top + bar + 22);

    /// <summary>Called by MissionMenu.Draw (F2 already looked at). Gives the height the contract's card starts at, from the top of the view; NaN: where it always was.</summary>
    public static float Draw(IGameViewport vp)
    {
        HidesGauges = (Cards || On && (StarAntRts.On || GroundCrew.GroundCam.On)) && !GaugeEditorOpen();
        double wall = Environment.TickCount64 / 1000.0;
        float top = MathF.Max(0, ImGui.GetMainViewport().WorkPos.Y - vp.Position.Y);
        float2 a = vp.Position + V(0, top);
        if (!On)
        {
            // always, whatever is on the screen (user 12-30: "siempre visible, siempre que no se muestre ya nuestra UI claramente"): where the bar's own button was. Not in mission control, that is a screen of ours
            if (Control.ControlRoom.On) return float.NaN;
            // under KSA's menu bar: a window of its own over the whole width, not in WorkPos, that hid the button and took its clicks (user 01-01-2027)
            float2 k = vp.Position + V(vp.Size.X - 82 - (ShowsFps() ? 84 : 0), BackY(top, ImGui.GetFrameHeight()));
            Window("##kj_hud_back", k, V(72, 26), dl => { Rect(dl, k, k + V(72, 26), Ink); if (Button(dl, k, k + V(72, 26), "OUR UI", true)) Switch(true); });
            return float.NaN;
        }
        Window("##kj_hud_bar", a, V(vp.Size.X, BarH), dl => Bar(dl, a, vp.Size.X));
        if (!Cards || Program.ControlledVehicle is not { } v) return top + BarH + 12;
        if (wall >= _readAt || Now.V != v) { _readAt = wall + 0.25; Read(v); }
        if (wall >= _listAt) { _listAt = wall + 1; List(); }
        Info i = Now;
        float2 c = a + V(12, BarH + 12);
        float h = CardHeight(i);
        Window("##kj_hud_card", c, V(CardW, h), dl => VehicleCard(dl, c, h, i));
        float2 b = c + V(0, h + 8);
        Window("##kj_hud_ball", b, V(CardW, BallH), dl => Attitude(dl, b, v, i));
        if (Fly.Count > 1)
        {
            float fh = 36 + Math.Min(Fly.Count, 9) * 44;
            float2 f = a + V(vp.Size.X - CardW - 12, BarH + 12 + 60);          // under KSA's own frame counter
            Window("##kj_hud_fleet", f, V(CardW, fh), dl => FleetCard(dl, f, fh));
        }
        return top + BarH + 12 + h + 8 + BallH + 8;
    }

    /// <summary>The craft editor is open: nothing of ours, nothing held back.</summary>
    internal static void Rest() => HidesGauges = false;

    private static bool GaugeEditorOpen() { try { return GaugeEditor.IsEditing; } catch { return false; } }

    private static void Window(string id, float2 a, float2 size, Action<ImDrawListPtr> draw)
    {
        ImGui.SetNextWindowPos(a);
        ImGui.SetNextWindowSize(size + V(1, 1));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, V(0, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, V(1, 1));
        ImGui.Begin(id, ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove
                        | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoBringToFrontOnFocus);
        ImGui.PopStyleVar(3);
        try
        {
            _m = ImGui.GetIO().MousePos;
            _hover = ImGui.IsWindowHovered();
            _click = _hover && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
            draw(ImGui.GetWindowDrawList());
        }
        catch (Exception ex) { Log.Debug($"hud {id}: {ex.Message}"); }
        finally { ImGui.End(); }
    }

    private static string Fit(string s, float w, float size) => MissionMenu.Fit(s, w, size);
    private static void Rect(ImDrawListPtr dl, float2 a, float2 b, Col c) => dl.AddRectFilled(a, b, c, 0);
    private static void Hair(ImDrawListPtr dl, float2 a, float2 b, Col c) => dl.AddRect(a, b, c, 0, ImDrawFlags.None, 1);
    private static void Right(ImDrawListPtr dl, float x, float y, Col c, string s, float size) => Txt(dl, V(x - W(s, size), y), c, s, size);

    private static bool Button(ImDrawListPtr dl, float2 a, float2 b, string s, bool on = false, bool strong = false, bool live = true, float size = 13)
    {
        bool over = live && In(a, b);
        Rect(dl, a, b, strong ? new Col(78, 160, 255, (byte)(!live ? 40 : over ? 255 : 210)) : on ? new Col(78, 160, 255, 60) : over ? Hover : new Col(255, 255, 255, 8));
        if (!strong) Hair(dl, a, b, on ? Blue : over ? LineHi : Line);
        float w = W(s, size);
        Txt(dl, V((float)Math.Round((a.X + b.X - w) / 2), (float)Math.Round((a.Y + b.Y - size) / 2) - 2), strong ? new Col(6, 14, 26, 255) : live ? White : Dim, s, size);
        return over && _click;
    }

    // ------------------------------------------------------------------ the bar
    internal static void Bar(ImDrawListPtr dl, float2 a, float width)
    {
        float2 b = a + V(width, BarH);
        Rect(dl, a, b, Ink);
        dl.AddLine(V(a.X, b.Y), b, Line, 1);
        // its buttons first: what is left is for the figures
        float x = b.X - 10 - (ShowsFps() ? 84 : 0);          // KSA writes its frames a second in that corner
        bool Tab(string s, float w, bool on)
        {
            float2 p = V(x - w, a.Y + 7), q = V(x, b.Y - 7);
            x -= w + 6;
            return Button(dl, p, q, s, on);
        }
        if (Tab("KSA UI", 72, false)) Switch(false);
        x -= 8;
        void Page(string s, float w, int tab) { if (Tab(s, w, MissionMenu.Showing(tab))) MissionMenu.Toggle(tab); }
        if (Money.On) { Page("COMPANY", 84, 3); Page("CONTRACTS", 96, 2); }
        Page("CARGO", 66, 1); Page("FLEET", 66, 4); Page("LAUNCH", 72, 0);
        if (Control.ControlRoom.Plan != null && Tab("MISSION CONTROL", 132, Control.ControlRoom.On)) { if (Control.ControlRoom.On) GroundCrew.GroundCam.Close(); else Control.ControlRoom.Enter(); }
        // the clock and its speed
        x -= 10;
        double speed = Universe.GetSimulationSpeed();
        float2 pa = V(x - 24, a.Y + 7), pb = V(x, b.Y - 7);
        if (Button(dl, pa, pb, "+")) Universe.IncreaseSimulationSpeed();
        string sp = speed == 0 ? "PAUSE" : speed < 10 && speed != Math.Floor(speed) ? $"x{speed:0.##}" : $"x{speed:#,0}";
        float sw = Math.Max(56, W(sp, 15) + 12);
        Txt(dl, V(x - 24 - sw / 2 - W(sp, 15) / 2, a.Y + 11), speed > 1 ? Blue : White, sp, 15);
        float2 ma = V(x - 48 - sw, a.Y + 7), mb = V(x - 24 - sw, b.Y - 7);
        if (Button(dl, ma, mb, "-")) Universe.DecreaseSimulationSpeed();
        x = ma.X - 14;
        long t = (long)Math.Max(0, Money.Now);
        string clock = $"Day {t / 86400 + 1:#,0}   {t / 3600 % 24:00}:{t / 60 % 60:00}:{t % 60:00}";
        Right(dl, x, a.Y + 12, Grey, clock, 14);
        x -= W(clock, 14) + 24;

        float l = a.X + 16;
        void Put(string head, string val, Col c, float size, string? tip = null)
        {
            float w = W(val, size), hw = head.Length > 0 ? W(head, 12) + 8 : 0;
            if (l + hw + w > x) return;
            if (head.Length > 0) Txt(dl, V(l, a.Y + 14), Dim, head, 12);
            Txt(dl, V(l + hw, a.Y + 20 - size / 2 - 2), c, val, size);
            l += hw + w + 26;
        }
        if (Money.On)
        {
            double usd = Money.Live;
            Put("", Money.Exact(usd), usd < 0 ? Bad : White, 20);
            double day = Money.PerDay;
            Put("", day > 0 ? $"+{Money.Exact(day)} a day" : "nothing coming in yet", day > 0 ? Good : Grey, 14);
            if (day > 0) Put("", $"+$ {day / 86400:#,0.00} a second", Good, 14);
            if (Money.S.Loan > 0) Put("LOAN", Money.Exact(Money.S.Loan), Warn, 14);
        }
        if (Money.On && Findings.Waiting >= 1) Put("RESULTS TO SEND", Money.Str(Findings.Waiting), Warn, 14);
        if (Money.Sats > 0) Put("SATELLITES", $"{Money.Sats:#,0}", White, 14);
        Put("CAUGHT", $"{Money.S.BoostersCaught + Money.S.ShipsCaught}", White, 14);
        Put("LAUNCHES", $"{Money.S.Launches}", White, 14);
    }

    private static bool ShowsFps() { try { return GameSettings.ShowFrameStatistics(); } catch { return false; } }

    public static void Switch(bool ours) { Config.Current.OwnHud = ours; if (!ours) HidesGauges = false; Config.Save(); Log.Info($"hud: {(ours ? "our own" : "KSA's")} screen"); }

    // ------------------------------------------------------------------ the vehicle flown
    private static List<string> StatusLines(Info i) { var l = i.Status.Length > 0 ? GameHud.Wrap(i.Status, CardW - 28) : new List<string>(); return l.Count > 3 ? l.Take(3).ToList() : l; }
    private const float DotsH = 92;
    /// <summary>The engines from below, those that burn lit, those that are out crossed.</summary>
    private static void Cluster(ImDrawListPtr dl, float2 a, float w, Info i)
    {
        float y0 = i.Dots.Average(d => d.Y), z0 = i.Dots.Average(d => d.Z), far = 0.1f;
        foreach (var d in i.Dots) far = Math.Max(far, MathF.Sqrt((d.Y - y0) * (d.Y - y0) + (d.Z - z0) * (d.Z - z0)));
        float2 c = a + V(w - 42, 42);
        bool ship = i.Dots.Exists(d => d.Ring >= 3);
        float k = (ship ? 27 : 33) / far, r = i.Dots.Count > 12 ? 3.6f : 7;
        dl.AddCircle(c, 40, LineHi, 48, 1.5f);
        foreach (var d in i.Dots)
        {
            float2 p = c + V((d.Z - z0) * k, (d.Y - y0) * k);
            if (ship) r = d.Ring == 4 ? 10.5f : 6;          // the vacuum ones have the big bells
            if (d.State == 2) { dl.AddCircleFilled(p, r + 1.6f, new Col(255, 255, 255, 60), 14); dl.AddCircleFilled(p, r, White, 14); }
            else if (d.State == 1) dl.AddCircleFilled(p, r, new Col(255, 255, 255, 46), 14);
            if (d.Doubt && d.State > 0) { dl.AddCircleFilled(p, r, d.State == 2 ? Orange : new Col(255, 150, 40, 150), 14); dl.AddCircle(p, r + 2.6f, Orange, 18, 1.6f); }
            if (d.State == 0) { dl.AddLine(p - V(r, r), p + V(r, r), Warn, 1.6f); dl.AddLine(p + V(-r, r), p + V(r, -r), Warn, 1.6f); }
        }
        int dead = i.Dots.Count(d => d.State == 0);
        Txt(dl, a + V(0, 14), Dim, "BURNING", 12);
        Txt(dl, a + V(0, 28), i.Lit > 0 ? White : Grey, i.Lit > 0 ? $"{i.Lit} of {i.Dots.Count}" : "none", 20);
        if (dead > 0) Txt(dl, a + V(0, 56), Warn, $"{dead} out", 13);
        if (i.Doubt.Length > 0) Txt(dl, a + V(0, 74), Orange, Fit(i.Doubt, w - 92, 12), 12);
    }

    /// <summary>A payload aboard that could go out now, or is on its way.</summary>
    private static bool Bay(Vehicle v) => PayloadBay.Payload(v) != null && (PayloadDeploy.IsRunning(v) || PayloadDeploy.Why(v).Length == 0);

    private static int Bars(Info i) => (double.IsNaN(i.Booster) ? 0 : 1) + (double.IsNaN(i.Ship) ? 0 : 1);
    internal static float CardHeight(Info i) => 66 + 4 * 40 + 6 + Bars(i) * 28 + (i.Dots.Count > 0 ? DotsH : 0) + (StatusLines(i).Count is > 0 and var n ? n * 18 + 12 : 0) + (i.CanLaunch || i.Counting || i.CanRecover || i.V != null && Bay(i.V) ? 44 : 0) + 6;

    internal static void VehicleCard(ImDrawListPtr dl, float2 a, float h, Info i)
    {
        float2 b = a + V(CardW, h);
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        float l = a.X + 14, r = b.X - 14, y = a.Y + 10;
        Txt(dl, V(l, y), White, Fit(i.Name, r - l - W(i.Clock, 13) - 10, 20), 20);
        Right(dl, r, y + 5, i.Counting ? Warn : Grey, i.Clock, 13);
        Txt(dl, V(l, y + 28), Grey, Fit(i.With.Length > 0 && i.With.Split(',')[0] != i.Name || i.With.Contains('+') ? i.With : i.With.Length > 0 ? $"{i.With.Split(',')[^1].Trim()}, {i.Situation}" : i.Situation, r - l, 12), 12);
        y = a.Y + 60;
        dl.AddLine(V(l, y - 4), V(r, y - 4), Line, 1);
        float m = (l + r) / 2 + 8;
        void Cell(int col, int row, string head, string val, Col? c = null)
        {
            float cx = col == 0 ? l : m, cy = y + row * 40;
            Txt(dl, V(cx, cy), Dim, head, 12);
            Txt(dl, V(cx, cy + 14), c ?? White, Fit(val, (col == 0 ? m - 8 : r) - cx, 16), 16);
        }
        Cell(0, 0, i.Orbital ? "ORBITAL SPEED" : "SPEED", i.Speed < 1000 ? $"{i.Speed:0.0} m/s" : $"{i.Speed:#,0} m/s");
        Cell(1, 0, "ALTITUDE", Short(i.Alt));
        Cell(0, 1, "VERTICAL", $"{(i.Vertical > 0 ? "+" : "")}{(Math.Abs(i.Vertical) < 0.05 ? 0 : i.Vertical):#,0.0} m/s");
        Cell(1, 1, "INCLINATION", $"{i.Incl:0.0} deg");
        Cell(0, 2, "HIGHEST POINT", i.Ground ? "-" : i.Bound ? Short(i.Ap) : "leaving");
        Cell(1, 2, "LOWEST POINT", i.Ground ? "-" : i.Pe < 0 ? "in the ground" : Short(i.Pe), i.Ground || i.Pe > 0 ? White : Grey);
        Cell(0, 3, "ENGINES", $"{i.Lit} of {i.Engines}", i.Lit > 0 ? Good : White);
        Cell(1, 3, "PROPELLANT", $"{i.PropT:#,0} t");
        y += 4 * 40 + 6;
        void Fuel(string head, double f)
        {
            if (double.IsNaN(f)) return;
            Txt(dl, V(l, y), Dim, head, 12);
            Right(dl, r, y, White, $"{f * 100:0.0} %", 12);
            Rect(dl, V(l, y + 17), V(r, y + 21), new Col(255, 255, 255, 28));
            Rect(dl, V(l, y + 17), V(l + (r - l) * (float)f, y + 21), f < 0.05 ? Warn : Blue);
            y += 28;
        }
        Fuel("BOOSTER", i.Booster);
        Fuel(double.IsNaN(i.Booster) ? "TANKS" : "SHIP", i.Ship);
        if (i.Dots.Count > 0) { Cluster(dl, V(l, y), r - l, i); y += DotsH; }
        var st = StatusLines(i);
        if (st.Count > 0)
        {
            dl.AddLine(V(l, y + 2), V(r, y + 2), Line, 1);
            y += 9;
            foreach (string s in st) { Txt(dl, V(l, y), new Col(170, 196, 228, 255), s, 13); y += 18; }
            y += 3;
        }
        float2 p = V(l, b.Y - 42), q = V(r, b.Y - 12);
        if (i.V is not { } v) { if (i.CanLaunch) Button(dl, p, q, "START THE COUNTDOWN", strong: true); return; }
        if (i.Counting) { if (Button(dl, p, q, "ABORT THE LAUNCH")) { if (Poll.LaunchPoll.Running(v)) Poll.LaunchPoll.CallOff(v, false); else PadLaunch.Abort(v); _readAt = 0; } }
        else if (i.CanLaunch) { if (Button(dl, p, q, "START THE COUNTDOWN", strong: true)) { Poll.LaunchPoll.Start(v); _readAt = 0; } }
        else if (Bay(v)) { if (PayloadDeploy.IsRunning(v)) { if (Button(dl, p, q, Rideshare.RideOps.Column(v) != null ? "KEEP THE REST" : "KEEP IT ABOARD")) { PayloadDeploy.Abort(v); _readAt = 0; } } else if (Button(dl, p, q, Rideshare.RideOps.Column(v) != null ? "RELEASE THEM ALL" : "DEPLOY PAYLOAD", strong: true)) { PayloadDeploy.Start(v); _readAt = 0; } }
        else if (i.CanRecover) { if (Button(dl, p, q, "RECOVER TO THE HANGAR", strong: true)) MissionMenu.Recover(v); }
    }

    // ------------------------------------------------------------------ where it points
    internal const float BallH = 262;

    private static void Attitude(ImDrawListPtr dl, float2 a, Vehicle v, Info i)
    {
        doubleQuat inv = v.GetHelm2Cci().Inverse();
        double3 pos = v.Orbit.StateVectors.PositionCci, vel = v.Orbit.StateVectors.VelocityCci;
        double3 up = double3.Normalize(pos), east = double3.Normalize(double3.Cross(new double3(0, 0, 1), up)), north = double3.Cross(up, east);
        double3 go = i.Orbital || v.Orbit.Parent is not Celestial ? vel : KsaBridge.D(KsaBridge.V(vel) - KsaBridge.Planet(v.Orbit.Parent).SurfaceVelocity(KsaBridge.V(pos)));
        double3 B(double3 d) => d.Transform(inv);
        double3 nose = new double3(1, 0, 0).Transform(v.GetHelm2Cci());
        double pitch = Math.Asin(Math.Clamp(double3.Dot(nose, up), -1, 1)) * 180 / Math.PI, head = (Math.Atan2(double3.Dot(nose, east), double3.Dot(nose, north)) * 180 / Math.PI + 360) % 360;
        Ball(dl, a, B(up), B(north), B(east), go.Length() > 0.5 ? B(double3.Normalize(go)) : null, pitch, head);
        // the headings the flight computer can hold; again on the one that is on, or HOLD: only no turning
        float y = a.Y + BallH - 58, w = (CardW - 28 - 5 * 4) / 6f;
        for (int k = 0; k < Holds.Length; k++)
            if (Button(dl, V(a.X + 14 + k * (w + 4), y), V(a.X + 14 + k * (w + 4) + w, y + 22), Holds[k].label, i.Hold == k, size: 12)) { v.SetEnum(Holds[k].to); _readAt = 0; }
        bool man = v.FlightComputer.AttitudeMode == FlightComputerAttitudeMode.Manual;
        float hw = (CardW - 28 - 4) / 2;
        if (Button(dl, V(a.X + 14, y + 26), V(a.X + 14 + hw, y + 48), "BY HAND", man, size: 12)) { v.SetEnum(FlightComputerAttitudeMode.Manual); _readAt = 0; }
        if (Button(dl, V(a.X + 18 + hw, y + 26), V(a.X + 18 + hw * 2, y + 48), "STOP TURNING", !man && i.Hold < 0, size: 12)) { v.SetEnum(VehicleReferenceFrame.EnuBody); _readAt = 0; }
    }

    /// <summary>The ball as seen from the pilot's seat: x is the nose, y to the right, z down. up, north, east and the way it goes, in those axes.</summary>
    internal static void Ball(ImDrawListPtr dl, float2 a, double3 up, double3 north, double3 east, double3? go, double pitch, double heading)
    {
        float2 b = a + V(CardW, BallH), c = V(a.X + CardW / 2, a.Y + 102);
        const float r = 84;
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        float2 At(double3 d) => c + V((float)(d.Y * r), (float)(d.Z * r));
        dl.AddCircleFilled(c, r, new Col(44, 92, 142, 255), 64);
        // the ground: between the horizon and the rim
        double s = Math.Sqrt(up.Y * up.Y + up.Z * up.Z);
        float2 e = s > 1e-6 ? V((float)(up.Y / s), (float)(up.Z / s)) : V(0, -1), f = V(-e.Y, e.X);
        const int n = 40;
        var earth = new Col(104, 78, 54, 255);
        for (int k = 0; k < n; k++)
        {
            double t0 = Math.PI * k / n, t1 = Math.PI * (k + 1) / n;
            float2 H(double t) => c + f * (float)(Math.Cos(t) * r) + e * (float)(-up.X * Math.Sin(t) * r);
            float2 G(double t) => c + f * (float)(Math.Cos(t) * r) + e * (float)(-Math.Sin(t) * r);
            dl.AddQuadFilled(H(t0), H(t1), G(t1), G(t0), earth);
        }
        for (int el = -60; el <= 60; el += 30)
        {
            double se = Math.Sin(el * Math.PI / 180), ce = Math.Cos(el * Math.PI / 180);
            float2? last = null;
            for (int k = 0; k <= 72; k++)
            {
                double t = k * Math.PI / 36;
                double3 d = up * se + (north * Math.Cos(t) + east * Math.Sin(t)) * ce;
                float2? p = d.X > 0 ? At(d) : null;
                if (last is { } l && p is { } q) dl.AddLine(l, q, el == 0 ? new Col(255, 255, 255, 220) : new Col(255, 255, 255, 60), el == 0 ? 2 : 1);
                last = p;
            }
        }
        for (int k = 0; k < 12; k++)
        {
            double t = k * Math.PI / 6;
            double3 d = north * Math.Cos(t) + east * Math.Sin(t);
            if (d.X < 0.12) continue;
            float2 p = At(d);
            if (k % 3 == 0) { string nm = new[] { "N", "E", "S", "W" }[k / 3]; Txt(dl, p - V(W(nm, 13) / 2, 18), White, nm, 13); }
            dl.AddCircleFilled(p, k % 3 == 0 ? 2.5f : 1.5f, White, 8);
        }
        if (go is { } g)
        {
            var yel = new Col(255, 214, 74, 255);
            if (g.X > 0) { float2 p = At(g); dl.AddCircle(p, 7, yel, 20, 2); dl.AddLine(p - V(13, 0), p - V(7, 0), yel, 2); dl.AddLine(p + V(7, 0), p + V(13, 0), yel, 2); dl.AddLine(p - V(0, 13), p - V(0, 7), yel, 2); }
            else { float2 p = At(-g); dl.AddCircle(p, 7, yel, 20, 2); dl.AddLine(p - V(5, 5), p + V(5, 5), yel, 2); dl.AddLine(p + V(-5, 5), p + V(5, -5), yel, 2); }
        }
        dl.AddCircle(c, r, LineHi, 64, 1.5f);
        dl.AddLine(c - V(26, 0), c - V(9, 0), White, 2.5f); dl.AddLine(c + V(9, 0), c + V(26, 0), White, 2.5f); dl.AddCircleFilled(c, 2.5f, White, 10);
        Txt(dl, V(a.X + 12, a.Y + 8), Dim, "PITCH", 12); Txt(dl, V(a.X + 12, a.Y + 22), White, $"{pitch:0}", 16);
        Right(dl, b.X - 12, a.Y + 8, Dim, "HEADING", 12); Right(dl, b.X - 12, a.Y + 22, White, $"{Math.Round(heading) % 360:000}", 16);
    }

    // ------------------------------------------------------------------ all that is out
    internal static void FleetCard(ImDrawListPtr dl, float2 a, float h)
    {
        float2 b = a + V(CardW, h);
        Rect(dl, a, b, Ink);
        Hair(dl, a, b, Line);
        Txt(dl, V(a.X + 14, a.Y + 10), Dim, "OUT OF THE HANGAR", 12);
        Right(dl, b.X - 14, a.Y + 10, Dim, $"{Fly.Count}", 12);
        for (int k = 0; k < Fly.Count && k < 9; k++)
        {
            Other o = Fly[k];
            float2 p = V(a.X, a.Y + 34 + k * 44), q = V(b.X, p.Y + 44);
            bool over = In(p, q);
            if (o.Mine) { Rect(dl, p, q, new Col(78, 160, 255, 26)); Rect(dl, p, V(p.X + 2, q.Y), Blue); } else if (over) Rect(dl, p, q, Hover);
            dl.AddLine(V(p.X + 14, p.Y), V(q.X - 14, p.Y), new Col(255, 255, 255, 16), 1);
            Txt(dl, V(p.X + 14, p.Y + 6), White, Fit(o.Name, o.Arms ? 170 : 260, 15), 15);
            Txt(dl, V(p.X + 14, p.Y + 25), o.Arms ? Warn : Grey, Fit(o.Where, o.Arms ? 170 : 270, 12), 12);
            if (o.Arms && Button(dl, V(q.X - 100, p.Y + 10), V(q.X - 12, p.Y + 34), "RECOVER", size: 12)) { if (o.V != null) MissionMenu.Recover(o.V); _listAt = 0; }
            else if (over && _click && o.V != null && !o.Mine) { MissionMenu.GoTo(o.V); _listAt = 0; }
        }
    }

    // ------------------------------------------------------------------ KSA's gauges
    /// <summary>GaugeCanvas.OnDrawUi / Render: the burn being planned in the map and the crew's faces stay, everything else is ours to show.</summary>
    internal static bool Lets(GaugeCanvas c) => !HidesGauges || !Program.DrawUI || c == Program.BurnCanvas || c == Program.CrewPortraitsCanvas;
}
