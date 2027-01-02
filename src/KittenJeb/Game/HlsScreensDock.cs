using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Modules;
using KittenJeb.Util;
using KittenJeb.Game.Payload;
using KSA;

namespace KittenJeb.Game;

/// <summary>Docking from the screens (user 11-04): the GO / NO-GO, then the docking autopilot. Bringing the solar arrays in is
/// part of the request; deploying them never is.</summary>
internal static class HlsDockFlow
{
    private static Vehicle? _v;
    private static bool _asking;
    public static string Message { get; private set; } = "";

    private static Vehicle? _chosen;

    /// <summary>Every ship in orbit with a free passive port, nearest first (the drop-down).</summary>
    public static List<Vehicle> Ships(Vehicle v)
    {
        var list = new List<Vehicle>();
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (o == v || o.IsDisposed || o.Parts == null || o is KittenEva || !FreePassive(o)) continue;
            if (KsaBridge.OnGround(o)) continue;
            list.Add(o);
        }
        list.Sort((a, b) => (a.GetPositionCci() - v.GetPositionCci()).Length().CompareTo((b.GetPositionCci() - v.GetPositionCci()).Length()));
        return list;
    }

    /// <summary>The ship chosen in the drop-down; none chosen or gone: the target, else the nearest.</summary>
    public static Vehicle? Selected(Vehicle v)
    {
        if (_chosen != null && (_chosen.IsDisposed || _chosen == v || !FreePassive(_chosen))) _chosen = null;
        if (_chosen != null) return _chosen;
        if (v.Target is Vehicle t && !t.IsDisposed && t.Parts != null && FreePassive(t)) return t;
        var all = Ships(v);
        return all.Count > 0 ? all[0] : null;
    }

    public static void Select(Vehicle v, Vehicle ship)
    {
        _chosen = ship;
        InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = v, Target = ship, TargetPart = null });
        Log.Info($"'{v.Id}': ship to meet '{ship.Id}'");
    }

    public static string ShortName(Vehicle s) => s.Id.Replace("_LEGTEST_B", "").Replace("_LEGTEST", "").Replace('_', ' ');

    public static double InclinationDeg(Vehicle s)
    {
        double3 h = double3.Normalize(double3.Cross(s.GetPositionCci(), s.GetVelocityCci()));
        return Math.Acos(Math.Clamp(double3.Dot(h, ConstellationPlanner.North(s.Orbit.Parent)), -1, 1)) * 180 / Math.PI;
    }

    /// <summary>The angle between its orbit and the Moon's: near 0, a departure for the Moon exists on every revolution.</summary>
    public static double MoonPlaneDeg(Vehicle s)
    {
        if (!Universe.CurrentSystem!.All.TryGet("Luna", out Astronomical? lm) || lm is not IOrbiter lo || lo.Parent != s.Orbit.Parent) return double.NaN;
        double3 hm = double3.Normalize(double3.Cross(lo.GetPositionCci(), lo.GetVelocityCci()));
        double3 h = double3.Normalize(double3.Cross(s.GetPositionCci(), s.GetVelocityCci()));
        return Math.Acos(Math.Clamp(double3.Dot(h, hm), -1, 1)) * 180 / Math.PI;
    }

    /// <summary>The ship to dock with: the one chosen; else the target if it has a free passive port, else the nearest within 5 km.</summary>
    public static Vehicle? Partner(Vehicle v)
    {
        if (_chosen != null && !_chosen.IsDisposed && _chosen != v && FreePassive(_chosen)) return _chosen;
        if (v.Target is Vehicle t && FreePassive(t)) return t;
        Vehicle? best = null;
        double bd = 5000;
        foreach (Vehicle o in Universe.CurrentSystem!.All.OfType<Vehicle>())
        {
            if (o == v || o.IsDisposed || o.Parts == null || o is KittenEva || !FreePassive(o)) continue;
            double d = (o.GetPositionCci() - v.GetPositionCci()).Length();
            if (d < bd) { bd = d; best = o; }
        }
        return best;
    }

    private static bool FreePassive(Vehicle o)
    {
        foreach (DockingPort d in o.Parts.DockingPorts.Modules)
            if (!d.Docked && (d.Parent.FullPart.Template?.Id ?? "").EndsWith("_F", StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>Every line real, read from the vehicles.</summary>
    public static void Checks(Vehicle v, Vehicle? t, List<(string Label, string Value, bool Go)> o, bool rendezvous = false)
    {
        o.Clear();
        double range = t != null ? (t.GetPositionCci() - v.GetPositionCci()).Length() : double.NaN;
        double speed = t != null ? (t.GetVelocityCci() - v.GetVelocityCci()).Length() : double.NaN;
        o.Add(("Passive port", t != null ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{t.Id}, {range:0} m") : "none within 5 km", t != null && range < 2000));
        o.Add(("Relative speed", t != null ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{speed:0.00} m/s") : "-", t != null && speed < 5));
        bool ground = KsaBridge.OnGround(v);
        int lit = 0;
        foreach (EngineController c in v.Parts.Own<EngineController>()) if (c.IsActive) lit++;
        o.Add(("In orbit, engines off", ground ? "on the ground" : lit > 0 ? $"{lit} lit" : "yes", !ground && lit == 0));
        bool arrays = HlsSolar.Stowed(v) && (t == null || HlsSolar.Stowed(t));
        o.Add(("Solar arrays, both ships", arrays ? "stowed" : "coming in", arrays));
        int outside = 0;
        foreach (KittenEva k in Universe.CurrentSystem!.All.OfType<KittenEva>())
            if ((k.GetPositionCci() - v.GetPositionCci()).Length() < 2000) outside++;
        bool elev = HlsElevator.Stowed(v);
        o.Add(("Elevator and crew in", !elev ? "elevator out" : outside > 0 ? $"{outside} outside" : "yes", elev && outside == 0));
        // the rendezvous flies the ship and starts the docking itself: both at once fought over it for 4 min, 120 deg off, 32 t (11-04)
        // asked by the docking autopilot itself at the 100 m hold (11-06): the rendezvous and the docking are its own, not in the way
        bool rdv = !rendezvous && RendezvousMission.Get(v) != null;
        var dk = Autopilots.For(v).DriverKind;
        bool apFree = dk == DriverKind.None || rendezvous && dk == DriverKind.Docking;
        o.Add(("Autopilot and trip", rdv ? "rendezvous flying" : HlsTrip.Active ? "trip running" : rendezvous && dk == DriverKind.Docking ? "docking, holding" : dk == DriverKind.None ? "free" : dk.ToString(),
            !rdv && !HlsTrip.Active && apFree));
        double prop = v.PropellantMass;
        o.Add(("Propellant for the RCS", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{prop / 1000:0.0} t"), prop > 5000));
    }

    /// <summary>The refuelling arms by hand (user 11-04): whether they are commanded out; null with no arms aboard.</summary>
    public static bool? ArmsOut(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if ((a.TemplateId ?? "").EndsWith("_Dock", StringComparison.Ordinal)) return a.TimeGoal > 0;
        return null;
    }

    /// <summary>Out or in. Not while docked (the pins are in the receivers) or while the docking autopilot flies; out only with the
    /// arrays stowed (the arms swing through them). Returns "" or why not.</summary>
    public static string SetArms(Vehicle v, bool open)
    {
        foreach (DockingPort d in v.Parts.DockingPorts.Modules)
            if (d.Docked) return "docked: the pins are in the receivers";
        if (Autopilots.For(v).DriverKind == DriverKind.Docking) return "the docking autopilot is flying";
        if (open && !HlsSolar.Stowed(v)) return "stow the solar arrays first";
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
            if ((a.TemplateId ?? "").EndsWith("_Dock", StringComparison.Ordinal)) a.TimeGoal = open ? a.Shared.Duration : 0;
        Log.Info($"'{v.Id}': refuelling arms {(open ? "out" : "in")} (pilot)");
        return "";
    }

    /// <summary>The meeting by the direct way (10-22: arrived 523 m from the tanker): the passive phases itself for a window, this ship
    /// lifts off to the second and reaches orbit right beside it, no waiting orbits (user 11-04). Refuses a launch that would not be
    /// direct: then it says why and does nothing.</summary>
    public static string AlignAndLaunch(Vehicle v, Vehicle t)
    {
        RendezvousLaunch.RememberPad(v);
        RendezvousLaunch.Options(v, t);                  // notes this craft as the active one, whose ascent the alignment uses
        string msg = "";
        int days = 4;
        if (RendezvousLaunch.Preparing) { msg = RendezvousLaunch.Prepared; days = 16; }
        else
        {
            Util.Config.Current.Starship.RdvPreparedT0 = 0;   // an old plan's time stopped the search at 4 days (11-04)
            // the phasing stays within 50 km of its orbit: the further off the depot is, the more turns it needs. 4 days found
            // nothing on the first try (11-04: "no estoy alineado o nose que")
            // 16 days at once: a window where the tanker needs no burn is searched over all of them (4 days first phased
            // the tanker whenever none was in the first 4, 12-13)
            foreach (int d in new[] { 16 })
            {
                days = d;
                msg = RendezvousLaunch.PrepareTanker(t, d);
                Log.Info($"ALIGN '{t.Id}' within {d} days: {msg}");
                if (RendezvousLaunch.Preparing || Util.Config.Current.Starship.RdvPreparedT0 > KsaBridge.Now) break;
            }
        }
        var opts = RendezvousLaunch.Options(v, t, days);
        string why = opts.Count == 0 ? "No window: " + RendezvousLaunch.LastWhy : !opts[0].Direct ? "Not launched, no direct window: " + msg : "";
        if (why != "") { Log.Warn($"ALIGN '{t.Id}': {why}"); return why; }
        string started = RendezvousLaunch.Start(v, t, days);
        Log.Info($"ALIGN '{t.Id}': {started}");
        return started;
    }

    public static string Request(Vehicle v)
    {
        if (HlsPoll.Open) return "another GO / NO-GO is open";
        if (HlsTrip.Active) return "a trip is running";
        if (RendezvousMission.Get(v) != null) return "the rendezvous is flying: it starts the docking itself";
        Vehicle? t = Partner(v);
        if (t == null) return "no ship with a free passive port within 5 km";
        InputEvents.ChangeTargetBuffer.Add(new InputEvents.ChangeTargetData { Vehicle = v, Target = t, TargetPart = null });
        HlsSolar.Retract(v, "docking requested");
        HlsSolar.Retract(t, "docking requested");
        HlsPoll.Ask($"DOCK WITH {t.Id}", "Every line green, then ACCEPT: this ship flies onto the passive port on the RCS", KsaBridge.Now + 240);
        Checks(v, t, HlsPoll.Items);
        _v = v;
        _asking = true;
        Message = "";
        return "";
    }

    // ---- away from the ship just undocked from, on the jets, attitude held (user 11-04)
    private static Vehicle? _rtFrom, _rtShip;
    private static DockJets? _rtJets;
    private static double _rtPlan, _rtLast;
    public const double RetreatM = 200, RetreatSpeed = 1.0;
    public static bool Retreating => _rtJets != null;

    private static Vehicle? _pendShip, _pendFrom;
    /// <summary>A docking aborted at the GO / NO-GO hold: back off to RetreatM as soon as the docking autopilot has let go.</summary>
    public static void RetreatWhenFree(Vehicle v, Vehicle from) { _pendShip = v; _pendFrom = from; }

    public static string Retreat(Vehicle v, Vehicle from)
    {
        foreach (DockingPort d in v.Parts.DockingPorts.Modules) if (d.Docked) return "still docked";
        if (Autopilots.For(v).DriverKind != DriverKind.None) return "an autopilot is flying";
        SetArms(v, false);
        _rtShip = v;
        _rtFrom = from;
        _rtJets = new DockJets(v);
        _rtPlan = double.NegativeInfinity;
        Log.Info($"'{v.Id}': retreat from '{from.Id}' to {RetreatM:0} m");
        return "";
    }

    public static void StopRetreat(string why)
    {
        if (_rtJets == null) return;
        try { _rtJets.Release(); } catch { }
        _rtJets = null;
        Log.Info($"retreat over: {why}");
    }

    private static void RetreatStep()
    {
        Vehicle? v = _rtShip, f = _rtFrom;
        if (_rtJets == null || v == null || f == null) return;
        if (v.IsDisposed || f.IsDisposed) { StopRetreat("a ship is gone"); return; }
        if (Autopilots.For(v).DriverKind != DriverKind.None) { StopRetreat("an autopilot took over"); return; }
        double now = KsaBridge.Now;
        if (now - _rtPlan < DockJets.Period) return;
        _rtPlan = now;
        double3 rel = v.GetPositionCci() - f.GetPositionCci(), vr = v.GetVelocityCci() - f.GetVelocityCci();
        double d = rel.Length();
        double speed = Math.Clamp((RetreatM - d) / 40, 0, RetreatSpeed);   // slows into the distance
        double3 dv = double3.Normalize(rel) * speed - vr;
        if (d >= RetreatM - 2 && dv.Length() < 0.03) { StopRetreat($"{d:0} m away"); return; }
        // user 11-06: undocking at x10 at most; past 10 m the pilot may go higher - then the jets rest and it coasts away
        double hz = DockJets.Horizon(now - _rtLast);
        _rtLast = now;
        if (d < 10 && Universe.GetSimulationSpeed() > 10) WarpPilot.Set(10);
        if (Universe.GetSimulationSpeed() > 10.5) { _rtJets.Pulse = new double[_rtJets.Jets.Count]; _rtJets.Fire(); return; }
        _rtJets.TakeControl(now);
        DockJets.Solve(_rtJets, null, dv, 1.0, _rtJets.RateChange(double3.Zero), double3.Zero, hz);
        _rtJets.Fire(hz);
    }

    public static void Update()
    {
        if (_pendShip != null && _pendFrom != null)
        {
            if (_pendShip.IsDisposed || _pendFrom.IsDisposed) _pendShip = null;
            else if (Autopilots.For(_pendShip).DriverKind == DriverKind.None)
            {
                string r = Retreat(_pendShip, _pendFrom);
                Message = r == "" ? "Docking aborted: backing off" : "Docking aborted; " + r;
                _pendShip = null;
            }
        }
        RetreatStep();
        if (!_asking || _v == null) return;
        if (_v.IsDisposed) { _asking = false; HlsPoll.Close(); return; }
        if (HlsPoll.Open)
        {
            Checks(_v, _v.Target as Vehicle ?? Partner(_v), HlsPoll.Items);
            if (KsaBridge.Now > HlsPoll.Deadline) HlsPoll.Reply(false);
            return;
        }
        _asking = false;
        if (HlsPoll.Result != HlsPoll.Answer.Accepted) { Message = "Docking not started"; return; }
        var ap = Autopilots.For(_v);
        Message = ap.Engage(DriverKind.Docking) ? "Docking" : ap.Docking.Status;
        Log.Info($"'{_v.Id}': docking from the screens: {Message}");
    }
}

/// <summary>The DOCK and REFUEL pages. The drawing is to scale and driven by the real clip of the refuelling arms and the real
/// distances; nothing on it is decoration (user 11-04: "los palos insertandose en los agujeros").</summary>
internal static partial class HlsScreens
{
    private static readonly List<(string Label, string Value, bool Go)> DockChecks = new();
    // measured from the models (11-04): the ships' axes docked, the arm's joint and how far bar and pin reach from it, the pin's
    // run on its clip, the receiver's mouth from the passive's axis and its depth
    private const double AxesApart = 9.275, HingeZ = 3.65, ArmReach = 1.265, PinOut0 = 1.332, PinRun = 0.655, RecvMouth = 4.09, RecvDepth = 0.94, PinY = 2.654;

    private static float ArmTime(Vehicle v)
    {
        foreach (KeyframeAnimationModule a in v.Parts.Modules.Get<KeyframeAnimationModule>())
        {
            if (!(a.TemplateId ?? "").EndsWith("_Dock", StringComparison.Ordinal)) continue;
            if (v.Parts.States.TryGetTypeList(out ModuleStateful<KeyframeAnimationModule, KeyframeAnimationModule.State, EmptyStruct, EmptyStruct>.StateList al))
                return al.GetModuleAndState(a).State.TimeCurrent;
            return a.TimeGoal;
        }
        return 0;
    }

    /// <summary>One step of the sequence: its name and a thin bar under it, in the style of the other pages.</summary>
    private static void Step(float x, float y, float w, string s, bool done, bool busy)
    {
        TextMid(x + w / 2, y + 9, 14, s, done ? WhiteC : busy ? AmberC : DarkGreyC, 0);
        Fill(x + 2, y + 21, w - 4, 3, done ? GreenC : busy ? AmberC : RuleC);
    }

    /// <summary>A line cut to the rectangle (Line alone lets a segment wholly outside the card through).</summary>
    private static void LineIn(float x1, float y1, float x2, float y2, float l, float t, float r, float b, ImColor8 c, float w)
    {
        float u0 = 0, u1 = 1, dx = x2 - x1, dy = y2 - y1;
        Span<float> p = stackalloc float[] { -dx, dx, -dy, dy };
        Span<float> q = stackalloc float[] { x1 - l, r - x1, y1 - t, b - y1 };
        for (int i = 0; i < 4; i++)
        {
            if (p[i] == 0) { if (q[i] < 0) return; continue; }
            float k = q[i] / p[i];
            if (p[i] < 0) { if (k > u1) return; if (k > u0) u0 = k; }
            else { if (k < u0) return; if (k < u1) u1 = k; }
        }
        Line(x1 + u0 * dx, y1 + u0 * dy, x1 + u1 * dx, y1 + u1 * dy, c, w);
    }

    private static double Smooth(double e0, double e1, double v)
    {
        double t = Math.Clamp((v - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static readonly float2[] EdgePts = new float2[400];

    private static double Rim(double y) => Math.Sqrt(Math.Max(4.40 * 4.40 - y * y, 0));

    /// <summary>Our ship's edge across the section (m from its axis, towards the other ship): the hull, the contact pad and the two
    /// arm mounts blended into it. Pad and mounts at their models' widths and heights.</summary>
    private static double OurHull(double y)
    {
        double h = Rim(y), a = Math.Abs(y);
        double pad = 1 - Smooth(0.98, 1.45, a);
        double mount = 1 - Smooth(0.12, 0.46, Math.Abs(a - PinY));
        return Math.Max(h + (4.866 - h) * pad, h + Math.Max(3.86 - h, 0) * mount);
    }

    /// <summary>The other ship's edge: the hull, the two receivers' plates blended into it (their face 4.09 m from its axis).</summary>
    private static double OtherHull(double y)
    {
        double h = Rim(y), b = 1 - Smooth(0.20, 0.52, Math.Abs(Math.Abs(y) - PinY));
        return h + Math.Max(RecvMouth - h, 0) * b;
    }

    private static void Quad(float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3, ImColor8 c)
    {
        Span<float2> v = stackalloc float2[] { new(x0, y0), new(x1, y1), new(x2, y2), new(x3, y3) };
        PolyFillV(v, c);
    }

    /// <summary>One ship: its edge across the view (edge: y -> z), filled to the view's far side, the edge drawn on top. A hull that
    /// ends inside the view closes on its own circle.</summary>
    private static void Silhouette(Func<double, double> edgeZ, bool below, float ox, float S, Func<double, float> vz, float vl, float vt, float vw, float vh, ImColor8 fill, ImColor8 line)
    {
        const float dx = 4;
        float far = below ? vt + vh : vt, xr = Math.Min(vl + vw, ox + 4.40f * S), xl = Math.Max(vl, ox - 4.40f * S);
        float px = xl, py = vz(edgeZ((xl - ox) / S));
        int run = 0;
        void Flush()
        {
            if (run > 1) PolyV(new ReadOnlySpan<float2>(EdgePts, 0, run), line, 1.4f);
            run = 0;
        }
        if (py >= vt && py <= vt + vh) EdgePts[run++] = new float2(px, py);
        for (float qx = xl + dx; qx < xr + dx; qx += dx)
        {
            float x1 = Math.Min(qx, xr), y1 = vz(edgeZ((x1 - ox) / S));
            // a hair over the next column: the seams between them showed as stripes (user 11-04)
            Quad(px, py, x1 + 0.7f, y1, x1 + 0.7f, far, px, far, fill);
            if (y1 >= vt && y1 <= vt + vh) EdgePts[run++] = new float2(x1, y1);
            else Flush();
            px = x1; py = y1;
        }
        Flush();
    }

    private static void Dock()
    {
        Vehicle v = _host;
        var ap = Autopilots.For(v);
        bool engaged = ap.DriverKind == DriverKind.Docking;
        bool docked = false;
        foreach (DockingPort d in v.Parts.DockingPorts.Modules) docked |= d.Docked;
        Vehicle? t = docked ? null : HlsDockFlow.Partner(v);
        bool haveOther = docked || t != null;
        double gap = docked ? 0 : engaged && double.IsFinite(ap.Docking.Distance) ? ap.Docking.Distance : t != null ? (t.GetPositionCci() - v.GetPositionCci()).Length() : double.PositiveInfinity;
        // the arms' real clip (KJHLS_TANK_Dock.glb): each arm turns out in 2.92 s, its pin runs out from 3.91 s to 5.87 s
        float at = ArmTime(v);
        double swing = Math.Clamp(at / 2.92, 0, 1), ext = Math.Clamp((at - 3.91) / 1.96, 0, 1);
        bool armsOut = swing >= 0.999, pinsOut = ext >= 0.99;
        double sinS = Math.Sin(swing * Math.PI / 2);
        double armTop = HingeZ + ArmReach * sinS;
        double zTip = HingeZ + PinOut0 * sinS + PinRun * ext;
        double zMouth = AxesApart - RecvMouth + (double.IsFinite(gap) ? gap : 0), inM = zTip - zMouth;
        string other = docked ? (StarshipControl.IsDepot(v) ? "DEPOT" : "TANKER") : t != null && StarshipControl.IsDepot(t) ? "DEPOT" : t != null ? "TANKER" : "NO SHIP";

        float x0 = 16, w = 568;
        Card(x0, 58, w, 420, "HARD CAPTURE");
        string pinS = !haveOther ? "NO PASSIVE PORT IN RANGE" : docked ? F($"SEATED, PINS {Math.Max(inM, 0) * 1000:0} MM IN") : inM >= 0 ? F($"PINS {inM * 1000:0} MM IN") : -inM >= 10 ? F($"PINS {-inM:0} M FROM RECEIVERS") : F($"PINS {-inM:0.00} M FROM RECEIVERS");
        Text(x0 + w - 14, 67, 15, pinS, docked ? GreenC : WhiteC, 1);
        // the sequence
        float sw = (w - 28) / 6, sy = 96, sx = x0 + 14;
        Step(sx, sy, sw, "TARGET", haveOther, false);
        Step(sx + sw, sy, sw, "AUTOPILOT", docked || engaged, false);
        Step(sx + 2 * sw, sy, sw, "ARMS OUT", armsOut, swing > 0 && !armsOut);
        Step(sx + 3 * sw, sy, sw, "PINS OUT", pinsOut, ext > 0 && !pinsOut);
        Step(sx + 4 * sw, sy, sw, "PINS IN", docked || inM >= 0, engaged && haveOther && !docked && inM > -2 && inM < 0);
        Step(sx + 5 * sw, sy, sw, "LATCHED", docked, false);

        // the section, to scale: both hulls, each arm and its pin, the receiver in front of each, the contact pad
        const float S = 52;
        float vl = x0 + 14, vt = 128, vw = w - 28, vh = 306, ox = vl + vw / 2, oy = vt + vh;
        if (DockLive[_screen]) DockPicture(v, t, docked, gap, vl, vt, vw, vh, 440);
        else DockDrawing();
        if (Button(vl + vw - 116, vt + vh - 38, 108, 30, DockLive[_screen] ? "DIAGRAM" : "CAMERAS", true, DockLive[_screen])) DockLive[_screen] = !DockLive[_screen];

        void DockDrawing()
        {
        const double zFloor = 3.45;
        double gs = double.IsFinite(gap) ? Math.Min(gap, 2.2) : 2.2;
        float Vz(double z) => oy - (float)((z - zFloor) * S);
        float Vy(double y) => ox + (float)(y * S);
        Fill(vl, vt, vw, vh, BgC);
        ClipTo(vl, vt, vl + vw, vt + vh);
        double zo = AxesApart + gs;                      // the other ship's axis as drawn (the gap capped)
        ImColor8 edge = LineC, bodyC = Card2C;
        // each ship one silhouette, its hardware growing out of the hull (user 11-04: no pieces, no geometric shapes)
        Silhouette(y => OurHull(y), true, ox, S, Vz, vl, vt, vw, vh, bodyC, edge);
        if (haveOther) Silhouette(y => zo - OtherHull(y), false, ox, S, Vz, vl, vt, vw, vh, bodyC, edge);
        TextMid(ox, Vz(3.82), 20, "HLS", GreyC, 0);
        if (haveOther) TextMid(ox, Vz(zo - 3.2), 20, other, GreyC, 0);
        ImColor8 pinC = docked ? GreenC : ext > 0 && !pinsOut ? AmberC : swing > 0 ? BlueC : DarkGreyC;
        ImColor8 armC = docked ? GreenC : swing > 0 ? GreyC : DarkGreyC;
        foreach (float sg in new[] { -1f, 1f })
        {
            float xp = Vy(sg * PinY);
            if (haveOther)
            {
                // the receiver's bore, opening through the silhouette's edge
                ImColor8 rc = docked ? GreenC : edge;
                double zm = zo - RecvMouth;
                float bw = 0.055f * S, mw = 0.175f * S, yM = Vz(zm) + 1, yC = Vz(zm + 0.13), yB = Vz(zm + 0.47);
                Quad(xp - mw, yM, xp + mw, yM, xp + bw, yC, xp - bw, yC, BgC);
                Fill(xp - bw, yB, bw * 2, yC - yB, BgC);
                Line(xp - mw, yM, xp - bw, yC, rc, 1.4f);
                Line(xp + mw, yM, xp + bw, yC, rc, 1.4f);
                Line(xp - bw, yC, xp - bw, yB, rc, 1.4f);
                Line(xp + bw, yC, xp + bw, yB, rc, 1.4f);
                Line(xp - bw, yB, xp + bw, yB, rc, 1.4f);
            }
            // the arm grows out of its mount and narrows into the pin: 0.17 m wide, the pin 7 cm, as the models
            float aw = 0.084f * S, ab = 0.20f * S, pw = Math.Max(0.035f * S, 1.6f);
            double zBase = 3.74;
            if (armTop > zBase)
            {
                double zNeck = Math.Min(zBase + 0.30, armTop);
                Quad(xp - ab, Vz(zBase), xp + ab, Vz(zBase), xp + aw, Vz(zNeck), xp - aw, Vz(zNeck), armC);
                if (armTop > zNeck) Fill(xp - aw, Vz(armTop), aw * 2, Vz(zNeck) - Vz(armTop), armC);
            }
            if (zTip > armTop + 0.09)
            {
                double zShoulder = armTop + 0.09, zCone = zTip - 0.07;
                Quad(xp - aw, Vz(armTop), xp + aw, Vz(armTop), xp + pw, Vz(zShoulder), xp - pw, Vz(zShoulder), pinC);
                if (zCone > zShoulder) Fill(xp - pw, Vz(zCone), pw * 2, Vz(zShoulder) - Vz(zCone), pinC);
                Tri(xp - pw, Vz(zCone), xp + pw, Vz(zCone), xp, Vz(zTip), pinC);
            }
        }
        ClipAll();
        ClipTo(x0, 58, x0 + w, 478);
        if (gap > 2.2 && haveOther && !docked) Text(vl + vw - 8, vt + 6, 13, "GAP DRAWN AT 2.2 M", GreyC, 1);
        Text(vl + 8, vt + 6, 13, F($"ARMS {at:0.0} OF 5.9 S"), GreyC);
        // the four receivers, on one line
        string[] rn = { "LOW LEFT", "LOW RIGHT", "HIGH LEFT", "HIGH RIGHT" };
        float rx = (w - 28) / 4;
        for (int k = 0; k < 4; k++)
        {
            float xk = sx + k * rx;
            Disc(xk + 10, 456, 5, docked ? GreenC : RuleC, 16);
            TextMid(xk + 22, 456, 14, rn[k], docked ? WhiteC : GreyC);
        }
        ClipAll();
        }

        // GO / NO-GO, live; docked, the state of the stack
        float xr = 596, wr = 388;
        if (docked)
        {
            Card(xr, 58, wr, 270, "STACK");
            bool sides = PropTransfer.Sides(v, out Tank[] act, out Tank[] pas, out _);
            Row(xr + 14, 96, wr - 28, "DOCKED TO", other, GreenC);
            Row(xr + 14, 130, wr - 28, "RECEIVERS", "4 OF 4", WhiteC);
            Row(xr + 14, 164, wr - 28, "HULLS APART", F($"{AxesApart - 2 * 4.40:0.00}"), WhiteC, "m");
            Row(xr + 14, 198, wr - 28, "STACK MASS", F($"{v.TotalMass / 1000:0.0}"), WhiteC, "t");
            Row(xr + 14, 232, wr - 28, "HLS PROPELLANT", sides ? F($"{PropTransfer.Mass(v, act) / 1000:0.0}") : "-", WhiteC, "t");
            Row(xr + 14, 266, wr - 28, F($"{other} PROPELLANT"), sides ? F($"{PropTransfer.Mass(v, pas) / 1000:0.0}") : "-", WhiteC, "t");
        }
        else
        {
            HlsDockFlow.Checks(v, t, DockChecks);
            int goN = 0;
            foreach (var c in DockChecks) if (c.Go) goN++;
            Card(xr, 58, wr, 270, "GO / NO-GO");
            bool allGo = goN == DockChecks.Count;
            Text(xr + wr - 14, 67, 15, F($"{goN} OF {DockChecks.Count} GO"), allGo ? GreenC : AmberC, 1);
            float y = 98;
            foreach (var (label, value, go) in DockChecks)
            {
                Disc(xr + 22, y + 13, 5, go ? GreenC : RedC, 16);
                TextMid(xr + 36, y + 13, 15, Fit(label.ToUpperInvariant(), 15, 208), WhiteC);
                TextMid(xr + wr - 14, y + 13, 15, Fit(value, 15, 124), go ? GreyC : RedC, 1);
                y += 32;
            }
        }
        Card(xr, 336, wr, 142, "APPROACH");
        double lat = engaged ? ap.Docking.Lateral : double.NaN, cl = engaged ? ap.Docking.ClosingSpeed : double.NaN, att = engaged ? ap.Docking.AttitudeError : double.NaN;
        Value(xr + 14, 372, "RANGE", docked ? "0" : double.IsFinite(gap) ? (gap < 10 ? F($"{gap:0.00}") : F($"{gap:0}")) : "-", "m", WhiteC, 20);
        Value(xr + 108, 372, "LATERAL", double.IsFinite(lat) ? F($"{lat * 1000:0}") : "-", "mm", WhiteC, 20);
        Value(xr + 202, 372, "CLOSING", double.IsFinite(cl) ? F($"{cl * 1000:0}") : "-", "mm/s", WhiteC, 20);
        Value(xr + 306, 372, "ATT", double.IsFinite(att) ? F($"{att:0.00}") : "-", "deg", WhiteC, 20);
        float by = 426, bb = (wr - 38) / 2;
        if (docked)
        {
            if (Button(xr + 14, by, bb, 42, "OPEN REFUEL")) PageOf[_screen] = 12;
            if (Critical(xr + 24 + bb, by, bb, 42, "UNDOCK", "undock"))
            {
                if (PropTransfer.Get(v) is { } j) PropTransfer.Stop(j, "undocked");
                foreach (DockingPort d in v.Parts.DockingPorts.Modules)
                    if (d.Docked)
                    {
                        InputEvents.VehicleDockingInputBuffer.Add(new InputEvents.VehicleDockingInputData { Vehicle = v, DockingPort = d, Undock = true });
                        break;
                    }
                Toast("Undocking");
            }
        }
        else if (engaged)
        {
            TextMid(xr + 14, by + 21, 14, Fit(ap.Docking.Status, 14, bb), GreyC);
            if (Critical(xr + 24 + bb, by, bb, 42, "ABORT DOCKING", "dockabort")) { ap.Disengage("aborted from the screens"); Toast("Docking aborted"); }
        }
        else
        {
            float b3 = (wr - 48) / 3;
            if (Button(xr + 14, by, b3, 42, "REQUEST DOCK", t != null && RendezvousMission.Get(v) == null && !HlsDockFlow.Retreating)) Toast(Or(HlsDockFlow.Request(v), "GO / NO-GO open"));
            bool armsCmd = HlsDockFlow.ArmsOut(v) == true;
            if (Button(xr + 24 + b3, by, b3, 42, armsCmd ? "RETRACT ARMS" : "EXTEND ARMS")) Toast(Or(HlsDockFlow.SetArms(v, !armsCmd), armsCmd ? "Arms coming in" : "Arms going out"));
            if (HlsDockFlow.Retreating)
            {
                if (Button(xr + 34 + 2 * b3, by, b3, 42, "STOP RETREAT", true, true)) { HlsDockFlow.StopRetreat("by the pilot"); Toast("Retreat stopped"); }
            }
            else if (Button(xr + 34 + 2 * b3, by, b3, 42, "RETREAT", t != null && gap < HlsDockFlow.RetreatM && RendezvousMission.Get(v) == null) && t != null)
                Toast(Or(HlsDockFlow.Retreat(v, t), F($"Retreating to {HlsDockFlow.RetreatM:0} m")));
        }
    }

    // ------------------------------------------------------------------ MEET

    private static bool _meetOpen;
    private static List<RendezvousLaunch.Option>? _meetPlan;
    private static string _meetMsg = "";

    /// <summary>Which passive ship, then how to reach it: from the mount the launch windows, in orbit the rendezvous. All of it the
    /// existing planner and autopilots (RendezvousLaunch, RendezvousMission); this page chooses and shows (user 11-04).</summary>
    private static void Meet()
    {
        Vehicle v = _host;
        var ships = HlsDockFlow.Ships(v);
        Vehicle? t = HlsDockFlow.Selected(v);
        float x0 = 16, w = 470;
        Card(x0, 58, w, 420, "SHIP TO MEET");
        // the details first, the list over them when open
        if (t != null)
        {
            var o = t.Orbit;
            double pe = (o.Periapsis - o.Parent.MeanRadius) / 1000, ap = (o.Apoapsis - o.Parent.MeanRadius) / 1000;
            Row(x0 + 14, 156, w - 28, "ORBIT", F($"{pe:0} X {ap:0}"), WhiteC, "km");
            Row(x0 + 14, 190, w - 28, "INCLINATION", F($"{HlsDockFlow.InclinationDeg(t):0.00}"), WhiteC, "deg");
            double mp = HlsDockFlow.MoonPlaneDeg(t);
            Row(x0 + 14, 224, w - 28, "OFF THE MOON'S PLANE", double.IsFinite(mp) ? F($"{mp:0.00}") : "-", double.IsFinite(mp) && mp < 1 ? GreenC : AmberC, "deg");
            Row(x0 + 14, 258, w - 28, "PROPELLANT", F($"{t.PropellantMass / 1000:0.0}"), WhiteC, "t");
            double range = (t.GetPositionCci() - v.GetPositionCci()).Length();
            var (rs, ru) = range < 10000 ? (F($"{range:0}"), "m") : (F($"{range / 1000:0.0}"), "km");
            Row(x0 + 14, 292, w - 28, "RANGE", rs, WhiteC, ru);
            double t0 = Util.Config.Current.Starship.RdvPreparedT0;
            Row(x0 + 14, 326, w - 28, "ALIGNMENT", RendezvousLaunch.Preparing ? "ALIGNING" : t0 > KsaBridge.Now ? "READY" : "NOT ALIGNED", RendezvousLaunch.Preparing ? AmberC : t0 > KsaBridge.Now ? GreenC : GreyC);
            if (RendezvousLaunch.Preparing) TextMid(x0 + 14, 372, 14, Fit(RendezvousLaunch.PrepStatus, 14, w - 28), GreyC);
            else if (t0 > KsaBridge.Now) TextMid(x0 + 14, 372, 14, F($"LAUNCH WINDOW IN {Dur(t0 - KsaBridge.Now)}"), GreyC);
        }
        else TextMid(x0 + w / 2, 240, 18, "NO SHIP WITH A FREE PASSIVE PORT IN ORBIT", GreyC, 0);
        if (t != null && Button(x0 + 14, 424, w - 28, 42, RendezvousLaunch.Preparing ? "CANCEL ALIGNMENT" : "ALIGN IT WITH THE NEXT LAUNCH", !KsaBridge.OnGround(t)))
        {
            if (RendezvousLaunch.Preparing) { RendezvousLaunch.CancelPrepare("from the screens"); Toast("Alignment cancelled"); }
            else { _meetMsg = RendezvousLaunch.PrepareTanker(t); _meetPlan = null; Toast(_meetMsg); }
        }
        // the drop-down
        ClipAll();
        ClipTo(x0, 58, x0 + w, 478);
        bool hov = Hover(x0 + 14, 98, w - 28, 44);
        Fill(x0 + 14, 98, w - 28, 44, hov ? Card2C : BgC);
        Frame(x0 + 14, 98, w - 28, 44, _meetOpen ? BlueC : LineC, _meetOpen ? 1.6f : 1);
        TextMid(x0 + 26, 120, 18, Fit(t != null ? HlsDockFlow.ShortName(t) : "NONE", 18, w - 90), WhiteC);
        float ax = x0 + w - 36;
        if (_meetOpen) Tri(ax - 8, 124, ax + 8, 124, ax, 115, WhiteC); else Tri(ax - 8, 116, ax + 8, 116, ax, 125, WhiteC);
        if (Touched(x0 + 14, 98, w - 28, 44)) _meetOpen = !_meetOpen;
        if (_meetOpen)
        {
            float y = 142;
            foreach (Vehicle s in ships)
            {
                if (y > 420) break;
                bool on = s == t, sh = Hover(x0 + 14, y, w - 28, 40);
                Fill(x0 + 14, y, w - 28, 40, sh ? RuleC : Card2C);
                if (on) Fill(x0 + 14, y, 4, 40, BlueC);
                Line(x0 + 14, y + 40, x0 + w - 14, y + 40, RuleC, 1);
                TextMid(x0 + 28, y + 20, 16, Fit(HlsDockFlow.ShortName(s), 16, 240), WhiteC);
                TextMid(x0 + w - 24, y + 20, 14, F($"{(s.Orbit.SemiMajorAxis - s.Orbit.Parent.MeanRadius) / 1000:0} KM  {s.PropellantMass / 1000:0} T"), GreyC, 1);
                if (Touched(x0 + 14, y, w - 28, 40)) { HlsDockFlow.Select(v, s); _meetOpen = false; _meetPlan = null; }
                y += 40;
            }
            if (ships.Count == 0) { Fill(x0 + 14, 142, w - 28, 40, Card2C); TextMid(x0 + 28, 162, 15, "NONE IN ORBIT", GreyC); }
        }

        // the way there
        float xr = 498, wr = 486;
        bool pad = PadLaunch.Detect(v);
        var mission = RendezvousMission.Get(v);
        var st = RendezvousLaunch.State;
        bool launching = st != RendezvousLaunch.Stage.Off && st != RendezvousLaunch.Stage.Done;
        Card(xr, 58, wr, 420, pad ? "LAUNCH TO THE MEETING" : "RENDEZVOUS");
        if (launching)
        {
            TextMid(xr + 14, 110, 22, st.ToString().ToUpperInvariant(), AmberC);
            TextMid(xr + 14, 144, 15, Fit(RendezvousLaunch.Status, 15, wr - 28), GreyC);
            if (RendezvousLaunch.Plan is { } pl) TextMid(xr + 14, 176, 14, Fit(pl.Text, 14, wr - 28), GreyC);
            if (Critical(xr + 14, 424, wr - 28, 42, "CANCEL THE LAUNCH", "meetcancel")) { RendezvousLaunch.Cancel("from the screens"); Toast("Launch cancelled"); }
        }
        else if (pad)
        {
            TextMid(xr + 14, 106, 15, "WINDOWS: WHEN THE PAD PASSES UNDER ITS ORBITAL PLANE", GreyC);
            if (Button(xr + 14, 126, wr - 28, 42, "PLAN THE WINDOWS", t != null) && t != null)
            {
                _meetPlan = RendezvousLaunch.Options(v, t);
                _meetMsg = _meetPlan.Count == 0 ? RendezvousLaunch.LastWhy : "";
            }
            float y = 186;
            if (_meetPlan != null)
            {
                int n = 0;
                foreach (var o in _meetPlan)
                {
                    if (n++ >= 4) break;
                    bool first = n == 1;
                    if (first) Fill(xr + 14, y, 4, 50, BlueC);
                    Text(xr + 28, y + 2, 17, F($"T-0 IN {Dur(Math.Max(o.T0 - KsaBridge.Now, 0))}") + (o.Direct ? "   DIRECT" : ""), first ? WhiteC : GreyC);
                    Text(xr + 28, y + 26, 14, F($"ARRIVES IN {Dur(o.ArriveS)},  PLANE {o.PlaneDv:0} M/S,  TRANSFER {o.TransferDv:0} M/S"), GreyC);
                    y += 56;
                }
            }
            if (_meetMsg != "") TextMid(xr + 14, 408, 13, Fit(_meetMsg, 13, wr - 28), AmberC);
            if (Critical(xr + 14, 424, wr - 28, 42, "ALIGN AND LAUNCH: ARRIVE BESIDE IT", "meetgo", t != null) && t != null)
            {
                _meetMsg = HlsDockFlow.AlignAndLaunch(v, t);
                Toast(_meetMsg);
            }
        }
        else if (mission != null)
        {
            TextMid(xr + 14, 110, 22, mission.Ph.ToString().ToUpperInvariant(), AmberC);
            TextMid(xr + 14, 144, 15, Fit(mission.Status, 15, wr - 28), GreyC);
            if (Critical(xr + 14, 424, wr - 28, 42, "STOP THE RENDEZVOUS", "meetstop")) { RendezvousMission.Stop(v, "from the screens"); Toast("Rendezvous stopped"); }
        }
        else
        {
            bool orbit = !KsaBridge.OnGround(v) && v.Orbit.Periapsis - v.Orbit.Parent.MeanRadius > 120_000;
            TextMid(xr + 14, 110, 18, orbit ? "IN ORBIT" : KsaBridge.OnGround(v) ? "NOT ON THE LAUNCH MOUNT" : "NOT IN ORBIT YET", orbit ? WhiteC : GreyC);
            TextMid(xr + 14, 144, 15, orbit ? "PLANE MATCH, TRANSFER, CLOSE RANGE, THEN THE DOCKING" : "NEEDS A STABLE ORBIT, ABOVE 120 KM", GreyC);
            if (_meetMsg != "") TextMid(xr + 14, 408, 13, Fit(_meetMsg, 13, wr - 28), AmberC);
            if (Critical(xr + 14, 424, wr - 28, 42, "RENDEZVOUS AND DOCK", "meetrdv", orbit && t != null) && t != null)
            {
                _meetMsg = RendezvousMission.Start(v, t);
                Toast(_meetMsg);
            }
        }
    }

    // ------------------------------------------------------------------ REFUEL

    private static bool _xferIn = true;
    private static double _xferRate = 20000;

    private static (double Lox, double LoxCap, double Ch4, double Ch4Cap) Levels(Vehicle v, Tank[] tanks)
    {
        double lo = 0, lc = 0, ch = 0, cc = 0;
        var st = v.Parts.Moles.States;
        foreach (Tank t in tanks)
            foreach (Mole m in t.Moles)
            {
                if (!(m.IsLiquid || m.IsSolid) || m.StatesIdx < 0 || m.StatesIdx >= st.Length) continue;
                string k = m.SubstancePhase.Name;
                if (k.Contains("Oxygen")) { lo += st[m.StatesIdx].Mass; lc += m.GetStoredMass(m.ContainerVolume); }
                else if (k.Contains("Methane")) { ch += st[m.StatesIdx].Mass; cc += m.GetStoredMass(m.ContainerVolume); }
            }
        return (lo, lc, ch, cc);
    }

    /// <summary>One ship's two tanks: level, percent and tonnes.</summary>
    private static void TankPair(float x, string name, (double Lox, double LoxCap, double Ch4, double Ch4Cap) l)
    {
        const float w = 74, y0 = 142, y1 = 408;
        TextMid(x + 80, 112, 20, name, WhiteC, 0);
        void Col(float cx, string s, double m, double c, ImColor8 fill, ImColor8 top)
        {
            double f = c > 0 ? Math.Clamp(m / c, 0, 1) : 0;
            Frame(cx, y0, w, y1 - y0, LineC, 1.2f);
            float lvl = y1 - (float)((y1 - y0 - 3) * f);
            Fill(cx + 3, lvl, w - 6, y1 - lvl - 3, fill);
            Line(cx + 3, lvl, cx + w - 3, lvl, top, 2.5f);
            TextMid(cx + w / 2, y0 + 16, 15, s, WhiteC, 0);
            TextMid(cx + w / 2, (y0 + y1) / 2, 26, F($"{f * 100:0}"), WhiteC, 0);
            TextMid(cx + w / 2, (y0 + y1) / 2 + 22, 12, "PERCENT", GreyC, 0);
            TextMid(cx + w / 2, y1 + 14, 15, F($"{m / 1000:0.0} t"), GreyC, 0);
        }
        Col(x, "CH4", l.Ch4, l.Ch4Cap, Ch4DC, Ch4C);
        Col(x + 86, "LOX", l.Lox, l.LoxCap, LoxDC, LoxC);
        TextMid(x + 80, 446, 16, F($"{(l.Lox + l.Ch4) / 1000:0.0} OF {(l.LoxCap + l.Ch4Cap) / 1000:0.0} T"), WhiteC, 0);
    }

    private static void Refuel()
    {
        Vehicle v = _host;
        if (!PropTransfer.Sides(v, out Tank[] act, out Tank[] pas, out _))
        {
            Card(16, 58, 968, 420, "PROPELLANT TRANSFER");
            TextMid(VW / 2, 240, 30, "NOT DOCKED", GreyC, 0);
            TextMid(VW / 2, 280, 17, "THE LINES CONNECT WITH THE PINS SEATED IN THE RECEIVERS", GreyC, 0);
            if (Button(VW / 2 - 110, 320, 220, 44, "OPEN DOCK")) PageOf[_screen] = 11;
            return;
        }
        var job = PropTransfer.Get(v);
        string otherName = StarshipControl.IsDepot(v) ? "DEPOT" : "TANKER";
        Card(16, 58, 620, 420, "PROPELLANT TRANSFER");
        var la = Levels(v, act);
        var lp = Levels(v, pas);
        TankPair(32, "HLS", la);
        TankPair(452, otherName, lp);
        // the lines between the ships, the flow moving along them while it runs
        float xa = 204, xb = 448;
        bool flowing = job != null;
        bool into = job != null ? ReferenceEquals(job.To, act) || (job.To.Length > 0 && Array.IndexOf(act, job.To[0]) >= 0) : _xferIn;
        foreach (var (yl, c) in new[] { (216f, Ch4C), (300f, LoxC) })
        {
            Line(xa, yl - 7, xb, yl - 7, LineC, 1.2f);
            Line(xa, yl + 7, xb, yl + 7, LineC, 1.2f);
            if (flowing)
            {
                float ph = (float)((Environment.TickCount64 / 1000.0 * 60) % 36);
                for (float xx = xa + ph; xx < xb - 20; xx += 36)
                {
                    float x1 = into ? xa + xb - xx : xx, x2 = into ? x1 - 18 : x1 + 18;
                    Line(x1, yl, x2, yl, c, 3);
                }
                float xm = (xa + xb) / 2, dir = into ? -1 : 1;
                Tri(xm + dir * 12, yl, xm - dir * 8, yl - 9, xm - dir * 8, yl + 9, c);
            }
            TextMid((xa + xb) / 2, yl - 20, 13, c.Equals(Ch4C) ? "METHANE LINE" : "OXYGEN LINE", GreyC, 0);
        }
        TextMid((xa + xb) / 2, 258, flowing ? 24 : 18, flowing ? F($"{job!.RateKgS / 1000:0.0} T/S") : "LINES IDLE", flowing ? GreenC : GreyC, 0);
        TextMid((xa + xb) / 2, 346, 15, flowing ? (into ? F($"{otherName} TO HLS") : F($"HLS TO {otherName}")) : "", GreyC, 0);

        // state
        float x0 = 648, w = 336;
        Card(x0, 58, w, 196, "TRANSFER");
        double moved = job != null ? PropTransfer.Mass(v, job.To) - job.RecvStart : 0;
        double left = double.NaN;
        if (job != null && job.RateKgS > 0)
        {
            double room = PropTransfer.Capacity(v, job.To) - PropTransfer.Mass(v, job.To);
            double avail = PropTransfer.Mass(v, job.From) - job.DonorFloorKg;
            left = Math.Max(Math.Min(room, avail), 0) / job.RateKgS;
        }
        Row(x0 + 14, 96, w - 28, "STATE", job != null ? "TRANSFERRING" : "READY", job != null ? GreenC : WhiteC);
        Row(x0 + 14, 130, w - 28, "MOVED", F($"{moved / 1000:0.0}"), WhiteC, "t");
        Row(x0 + 14, 164, w - 28, "TIME LEFT", double.IsFinite(left) ? Dur(left) : "-", WhiteC);
        Row(x0 + 14, 198, w - 28, "MIXTURE O/F", la.Ch4 > 0 ? F($"{la.Lox / la.Ch4:0.00}") : "-", WhiteC);
        // commands
        Card(x0, 262, w, 216, "COMMANDS");
        float bw = (w - 38) / 2, rw = (w - 48) / 3;
        if (Button(x0 + 14, 302, bw, 40, "INTO HLS", job == null, _xferIn)) _xferIn = true;
        if (Button(x0 + 24 + bw, 302, bw, 40, F($"INTO {otherName}"), job == null, !_xferIn)) _xferIn = false;
        int ri = 0;
        foreach (double r in new[] { 5000.0, 10000.0, 20000.0 })
        {
            if (Button(x0 + 14 + ri * (rw + 10), 350, rw, 40, F($"{r / 1000:0} T/S"), job == null, Math.Abs(_xferRate - r) < 1)) _xferRate = r;
            ri++;
        }
        if (job != null)
        {
            if (Button(x0 + 14, 400, w - 28, 62, "STOP TRANSFER")) { PropTransfer.Stop(job, "stopped from the screens"); Toast("Transfer stopped"); }
        }
        else if (Critical(x0 + 14, 400, w - 28, 62, "START TRANSFER", "xfer"))
        {
            // the depot keeps nothing back; a tanker keeps its way home (PropTransfer's default)
            double floor = StarshipControl.IsDepot(v) ? 0 : -1;
            PropTransfer.Start(v, _xferIn ? pas : act, _xferIn ? act : pas, _xferRate, floor);
            Toast("Transfer started");
        }
    }
}
