using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using G = KittenJeb.Game.OptimusCrateGeo;

namespace KittenJeb.Game;

/// <summary>
/// The Optimus crate (docs/OPTIMUS_CRATE.md "11-06: DISEÑO DETALLADO", model tools/hls/blender/optimus_crate.py): its moving pieces posed every frame from its state, as the
/// StarAnts' wheels are. Doors (ramp out, ramp down, door out, door aside), the tower (hatches, raise, extend, panels open) whose two panels follow the Sun, pressure by hand
/// (bottles, no recycling; the air pumped back on venting, user 11-06), and its number (one model for every crate: digit pieces shown or hidden, user 11-06 "proceduralmente").
/// The poses are the model script's poses(): written in Blender's crate frame (X across, Y along, Z up) and turned into the part's (X up, Y along, Z across).
/// </summary>
internal static class OptimusCrate
{
    public sealed class State
    {
        public int Number;
        public double Doors, DoorsGoal, Tower, TowerGoal, Yaw, Tilt;
        public double PressureKpa, GasKg = GasFullKg, BankJ = BankCapJ;
        public int PressureCmd;                 // +1 pressurising, -1 venting, 0 still
        public string Message = "";
        public Part? Body;
        public readonly Dictionary<string, Part> Pieces = new();
        public bool Found;
    }

    /// <summary>The crate's own battery bank (docs/OPTIMUS_CRATE.md: over the places): 70 kWh, charged by the panels; electronics, heaters and lights draw on it.</summary>
    public const double BankCapJ = 70 * 3.6e6, IdleW = 60, InLightsW = 40, SpotW = 120, DoorLightsW = 15, SideLightsW = 80;
    public const int Seats = 14;

    /// <summary>One Optimus' line on the screens. There are no Optimus yet (the model comes later): every place shows its robot aboard, standing by, charged.</summary>
    public readonly record struct RobotLine(string Where, double Charge, double TempC, string State);

    public static RobotLine Robot(Vehicle v, int k) => Optimus.Line(v, k);

    public const double DoorsS = 20, TowerS = 60, PressurizeS = 60, VentS = 120, AirKg = 30, GasFullKg = 100, Recover = 0.9, OpenBelowKpa = 1.0, FullKpa = 101.3;
    private const double PanelAreaM2 = G.PanelLen * G.PanelWid, PanelEff = 0.30, SolarAt1Au = 1361;

    private static readonly ConditionalWeakTable<Vehicle, State> States = new();
    /// <summary>Crate numbers by vehicle id (saved with the game: StarAntSave). A new crate takes the next free one.</summary>
    public static readonly Dictionary<string, int> Numbers = new();

    private static readonly ConditionalWeakTable<Vehicle, object> IsCache = new();

    /// <summary>A vehicle with the crate's part, whatever its name (11-06: a crate made by a test was not named "... crate", nobody posed its pieces and they lay on the ground).</summary>
    public static bool Is(Vehicle v)
    {
        if (IsCache.TryGetValue(v, out object? b)) return (bool)b;
        bool yes = false;
        if (!CargoLift.IsSupply(v))              // the supply crate has this body too, but no robots (ColonyKit)
        foreach (Part p in v.Parts.Parts)
            if (p.Template.Id == G.Part) { yes = true; break; }
        IsCache.AddOrUpdate(v, yes);
        return yes;
    }

    public static State Of(Vehicle v)
    {
        State s = States.GetOrCreateValue(v);
        if (s.Number == 0 && !CargoLift.IsSupply(v))
        {
            if (!Numbers.TryGetValue(v.Id, out int n))
            {
                n = Numbers.Count == 0 ? 1 : Numbers.Values.Max() + 1;
                Numbers[v.Id] = n;
                Log.Info($"Optimus crate: '{v.Id}' is Optimus {n}");
            }
            s.Number = n;
        }
        return s;
    }

    public static string Name(Vehicle v) => $"Optimus {Of(v).Number}";

    /// <summary>Its pieces, ready to be carried by the StarAnts: doors shut, tower in.</summary>
    public static bool Stowed(Vehicle v) { State s = Of(v); return s.Doors <= 1e-3 && s.DoorsGoal <= 1e-3 && s.Tower <= 1e-3 && s.TowerGoal <= 1e-3; }

    // ------------------------------------------------------------------ commands
    public static string SetDoors(Vehicle v, bool open)
    {
        State s = Of(v);
        if (open && s.PressureKpa > OpenBelowKpa) return $"pressurised ({s.PressureKpa:0} kPa): vent it first";
        if (open && StarAntCarry.OfCrate(v) != null) return "being carried";
        if (s.PressureCmd != 0) return "the pressure is changing";
        s.DoorsGoal = open ? 1 : 0;
        Log.Info($"{Name(v)}: doors {(open ? "opening" : "closing")}");
        return "";
    }

    public static string SetTower(Vehicle v, bool up)
    {
        State s = Of(v);
        if (up && StarAntCarry.OfCrate(v) != null) return "being carried";
        s.TowerGoal = up ? 1 : 0;
        Log.Info($"{Name(v)}: tower {(up ? "up" : "down")}");
        return "";
    }

    public static string Pressurize(Vehicle v, bool fill)
    {
        State s = Of(v);
        if (fill && (s.Doors > 1e-3 || s.DoorsGoal > 1e-3)) return "close the doors first";
        if (fill && s.GasKg < AirKg * (1 - s.PressureKpa / FullKpa) - 1e-6) return $"not enough gas in the bottles ({s.GasKg:0} kg)";
        s.PressureCmd = fill ? 1 : -1;
        Log.Info($"{Name(v)}: {(fill ? "pressurising" : "venting, the air back to the bottles")}");
        return "";
    }

    // ------------------------------------------------------------------ every frame
    private static double _last = double.NaN;

    public static void FrameUpdate()
    {
        if (Universe.CurrentSystem == null) return;
        double now = KsaBridge.Now;
        double dt = double.IsNaN(_last) ? 0 : Math.Clamp(now - _last, 0, 3600);
        _last = now;
        foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
        {
            if (v is KittenEva || v.IsDisposed) continue;
            if (CargoLift.IsSupply(v)) { State u = Of(v); if (!u.Found) Find(v, u); Pose(u); continue; }        // shut, no number
            if (!Is(v)) continue;
            try { Step(v, Of(v), dt); }
            catch (Exception ex) { Log.Debug($"Optimus crate '{v.Id}': {ex.Message}"); }
        }
    }

    private static double Toward(double x, double goal, double rate) => x + Math.Clamp(goal - x, -rate, rate);

    private static void Step(Vehicle v, State s, double dt)
    {
        if (!s.Found) Find(v, s);
        s.Doors = Toward(s.Doors, s.DoorsGoal, dt / DoorsS);
        s.Tower = Toward(s.Tower, s.TowerGoal, dt / TowerS);
        if (s.PressureCmd > 0)
        {
            double before = s.PressureKpa;
            s.PressureKpa = Math.Min(FullKpa, s.PressureKpa + FullKpa * dt / PressurizeS);
            s.GasKg = Math.Max(0, s.GasKg - AirKg * (s.PressureKpa - before) / FullKpa);
            if (s.PressureKpa >= FullKpa - 1e-6 || s.GasKg <= 0) { s.PressureCmd = 0; Log.Info($"{Name(v)}: pressurised, {s.PressureKpa:0} kPa, {s.GasKg:0} kg of gas left"); }
        }
        else if (s.PressureCmd < 0)
        {
            double before = s.PressureKpa;
            s.PressureKpa = Math.Max(0, s.PressureKpa - FullKpa * dt / VentS);
            s.GasKg = Math.Min(GasFullKg, s.GasKg + Recover * AirKg * (before - s.PressureKpa) / FullKpa);
            if (s.PressureKpa <= 1e-6) { s.PressureCmd = 0; Log.Info($"{Name(v)}: vented, {s.GasKg:0} kg of gas in the bottles"); }
        }
        // the bank: the panels in, the loads out
        s.BankJ = Math.Clamp(s.BankJ + (PanelWatts(v) + Base.CrateLink.GridW(v) - LoadW(v, s)) * dt, 0, BankCapJ);        // and the colony's grid (12-23)
        // the panels after the Sun, once the tower is up
        if (s.Tower > 0.75 && SunInCrate(v) is double3 sun)
        {
            double horiz = Math.Sqrt(sun.X * sun.X + sun.Y * sun.Y);
            if (horiz > 1e-6)
            {
                double yaw = Math.Atan2(sun.X, -sun.Y);                        // the head's -Y (the cells) to the Sun's bearing
                double tilt = Math.Clamp(Math.Atan2(sun.Z, horiz), -0.2, 1.3);  // and up to its height
                s.Yaw = AngleToward(s.Yaw, yaw, dt * 0.05);
                s.Tilt = Toward(s.Tilt, tilt, dt * 0.05);
            }
        }
        else if (s.TowerGoal < 0.5)
        {
            s.Yaw = AngleToward(s.Yaw, 0, dt * 0.2);
            s.Tilt = Toward(s.Tilt, 0, dt * 0.2);
        }
        Pose(s);
    }

    /// <summary>Its electronics, heaters and lights now (W).</summary>
    public static double LoadW(Vehicle v, State s)
    {
        bool dark = Dark(v);
        return IdleW + (s.Doors > 0.05 ? DoorLightsW : 0) + (s.Tower >= 0.999 && dark ? SpotW : 0) + (dark ? SideLightsW : 0) + InLightsW;
    }

    private static double AngleToward(double a, double goal, double rate)
    {
        double d = Math.IEEERemainder(goal - a, 2 * Math.PI);
        return a + Math.Clamp(d, -rate, rate);
    }

    /// <summary>The Sun's direction in the crate's Blender frame (X across, Y along, Z up), or null with no Sun.</summary>
    private static double3? SunInCrate(Vehicle v)
    {
        if (v.Parent is not Celestial c || Universe.CurrentSystem == null || !Universe.CurrentSystem.All.TryGet("Sol", out Astronomical? sol) || sol == null) return null;
        double3 sunCcf = c.GetPositionCceFromEcl(sol.GetPositionEcl()).Transform(c.GetCcf2Cce().Inverse()) - StarAnt.CcfOf(v);
        double3 part = double3.Normalize(sunCcf).Transform(StarAnt.Body2Ccf(v).Inverse());
        return Mt(part);
    }

    /// <summary>The Sun under 3 degrees over the horizon: the spotlight's time.</summary>
    public static bool IsDark(Vehicle v) => Dark(v);
    public static bool Dark(Vehicle v) => SunInCrate(v) is not double3 sun || sun.Z < 0.05;

    /// <summary>What the panels give now (W): both, at their angle to the Sun.</summary>
    public static double PanelWatts(Vehicle v)
    {
        State s = Of(v);
        if (s.Tower < 0.999 || SunInCrate(v) is not double3 sun) return 0;
        if (sun.Z < -0.02) return 0;
        // the cells' normal: the head's -Y, raised by the tilt, turned by the yaw
        double3 n = new(Math.Sin(s.Yaw) * Math.Cos(s.Tilt), -Math.Cos(s.Yaw) * Math.Cos(s.Tilt), Math.Sin(s.Tilt));
        double cos = Math.Max(0, double3.Dot(double3.Normalize(n), sun));
        double au = HlsPower.SunAu > 0 ? HlsPower.SunAu : 1;
        return 2 * PanelAreaM2 * PanelEff * SolarAt1Au / (au * au) * cos;
    }

    // ------------------------------------------------------------------ the pieces
    private static readonly ConditionalWeakTable<Part, Vehicle> CrateOfPart = new();

    private static void Find(Vehicle v, State s)
    {
        s.Found = true;
        foreach (Part p in v.Parts.Parts)
        {
            if (p.Template.Id != G.Part) continue;
            CrateOfPart.AddOrUpdate(p, v);
            foreach (Part sp in p.SubParts)
            {
                string id = sp.Id ?? "";
                if (id.StartsWith(G.Prefix, StringComparison.Ordinal)) s.Pieces[id.Substring(G.Prefix.Length)] = sp;
            }
        }
        if (s.Pieces.Count < 10) Log.Warn($"Optimus crate '{v.Id}': only {s.Pieces.Count} pieces found (an old grey crate?)");
    }

    // Blender's crate frame <-> the part's
    private static double3 Mb(double3 b) => new(b.Z, b.Y, -b.X);
    private static double3 Mt(double3 p) => new(-p.Z, p.Y, p.X);

    /// <summary>A rigid pose in Blender's frame: rotation then translation.</summary>
    private readonly struct Rt
    {
        public readonly doubleQuat R;
        public readonly double3 T;
        public Rt(doubleQuat r, double3 t) { R = r; T = t; }
        public static Rt Id => new(doubleQuat.Identity, double3.Zero);
        public static Rt Tr(double3 t) => new(doubleQuat.Identity, t);
        public static Rt Rot(double3 axis, double a) => new(doubleQuat.CreateFromAxisAngle(axis, a), double3.Zero);
        /// <summary>this ∘ b: b first, then this (Blender's "this @ b").</summary>
        public Rt Then(Rt b) => new(doubleQuat.Concatenate(b.R, R), b.T.Transform(R) + T);
    }

    private static readonly double3 X = new(1, 0, 0), Y = new(0, 1, 0), Z = new(0, 0, 1);

    private static void Set(State s, string key, Rt b)
    {
        if (!s.Pieces.TryGetValue(key, out Part? p)) return;
        doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(Mb(Mt(X).Transform(b.R)), Mb(Mt(Y).Transform(b.R)), Mb(Mt(Z).Transform(b.R)));
        p.PositionParentAsmb = Mb(b.T);
        p.Asmb2ParentAsmb = q;
    }

    private static double Ease(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double Phase(double t, double a, double b) => Ease((t - a) / (b - a));

    private static void Pose(State s)
    {
        double hl = G.L / 2;
        double slideR = Phase(s.Doors, 0, 0.3), dropR = Phase(s.Doors, 0.3, 0.5), plug = Phase(s.Doors, 0.5, 0.6), slideD = Phase(s.Doors, 0.6, 1.0);
        foreach (int sy in new[] { 1, -1 })
        {
            string k = sy > 0 ? "P" : "N";
            Rt end = Rt.Rot(Z, sy > 0 ? 0 : Math.PI);
            Set(s, "Door_" + k, end.Then(Rt.Tr(new double3(-slideD * (G.DoorW + 0.04), hl - G.Wall / 2 + plug * G.DoorPlug, G.ZF + G.DoorSill))));
            double zr = G.RampZ;
            double ang = Math.Asin(Math.Min(1, zr / G.RampL)) * dropR;
            Set(s, "Ramp_" + k, end.Then(Rt.Tr(new double3(0, hl - (G.RampL + 0.07) * (1 - slideR), zr))).Then(Rt.Rot(X, -ang)));
        }
        double raise = Phase(s.Tower, 0.15, 0.45), ext = Phase(s.Tower, 0.45, 0.75), unfold = Phase(s.Tower, 0.75, 1.0);
        // as doors (user 11-06): about their outer edge, up and out over the flanks (as tools/hls/blender/optimus_crate.py poses())
        double hAng = G.HatchOpen * Phase(s.Tower, 0, 0.15);
        foreach (int sx in new[] { 1, -1 })
            Set(s, "Hatch_" + (sx > 0 ? "P" : "N"), Rt.Rot(Z, sx > 0 ? 0 : Math.PI).Then(Rt.Tr(new double3(G.BayX, 0, G.ZT))).Then(Rt.Rot(Y, hAng)).Then(Rt.Tr(new double3(-G.BayX, 0, -0.05))));
        Rt baseP = Rt.Tr(G.MastHinge).Then(Rt.Rot(X, -Math.PI / 2 * (1 - raise)));
        double h = 0;
        for (int i = 0; i < 4; i++)
        {
            if (i > 0) h += ext * (G.Mast[i - 1].Len - G.MastOverlap) + G.Nest;
            Set(s, $"Mast{i}1", baseP.Then(Rt.Tr(new double3(0, 0, h))));
        }
        double top = h + G.Mast[3].Len;
        Rt head = baseP.Then(Rt.Tr(new double3(0, 0, top))).Then(Rt.Rot(Z, s.Yaw * unfold));
        Set(s, "Head1", head);
        // folded on the tower's back; each swings out about its hinge, then its arm takes it round to its side (user 11-06: always joined to the head)
        double swing = Phase(unfold, 0, 0.5), arm = Phase(unfold, 0.5, 1.0);
        for (int k = 0; k < 2; k++)
        {
            int side = k == 0 ? 1 : -1;
            // deployed: long side out to its side, width up, cells towards -Y
            doubleQuat r0 = side > 0 ? KittenJeb.Modules.DockJets.FromAxes(X, Z, -Y) : KittenJeb.Modules.DockJets.FromAxes(-X, -Z, -Y);
            double phi = (-90 + side * 90 * arm) * Math.PI / 180, rr = G.PanelArm[k];
            Set(s, $"Arm_{k}", head.Then(Rt.Tr(new double3(0, 0, G.PanelHingeUp))).Then(Rt.Rot(Z, phi)));
            Rt hinge = Rt.Tr(new double3(rr * Math.Cos(phi), rr * Math.Sin(phi), G.PanelHingeUp));
            Rt fold = Rt.Rot(Y, side * Math.PI / 2 * (1 - swing));
            Rt tilt = Rt.Rot(X, -s.Tilt * unfold);
            Set(s, $"Panel_{k}", head.Then(hinge).Then(fold).Then(tilt).Then(new Rt(r0, double3.Zero)));
        }
        // the gauges' needles: 0 kPa down-left, clockwise to full scale (101 kPa) down-right over 270 degrees
        double cw = (-135 + 270 * Math.Clamp(s.PressureKpa / FullKpa, 0, 1)) * Math.PI / 180;
        for (int k = 0; k < G.CPanels.Length; k++)
        {
            var (c, sg) = G.CPanels[k];
            double3 at = c + new double3(-sg * G.CPanelGauge.U, sg * (G.CPanelFace + 0.0145), G.CPanelGauge.V);
            Set(s, $"Needle_{k}", Rt.Tr(at).Then(Rt.Rot(Z, sg > 0 ? 0 : Math.PI)).Then(Rt.Rot(Y, -cw)));
        }
        // the number: the digits it has shown, the others inside the wall
        string digits = s.Number == 0 ? "" : s.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (digits.Length > 2) digits = digits.Substring(digits.Length - 2);
        for (int slot = 0; slot < G.Slots.Length; slot++)
        {
            var (at, rotZ, normal) = G.Slots[slot];
            int place = slot % 2;
            int show = place < digits.Length ? digits[place] - '0' : -1;
            for (int d = 0; d < 10; d++)
                Set(s, $"Dig{slot}_{d}", Rt.Tr(d == show ? at : at - normal * 0.03).Then(Rt.Rot(Z, rotZ)));
        }
    }

    // ------------------------------------------------------------------ its lights (tools/hls/build_cargo.py crate_lights): on by its state
    public static void Apply(HarmonyLib.Harmony h)
    {
        try { h.Patch(HarmonyLib.AccessTools.Method(typeof(LightModule), nameof(LightModule.UpdateRenderData)), prefix: new HarmonyLib.HarmonyMethod(typeof(OptimusCrate), nameof(LightPrefix))); }
        catch (Exception ex) { Log.Error("Optimus crate: light hook failed", ex); }
    }

    private static bool LightPrefix(LightModule __instance, IViewport viewport)
    {
        string id = __instance.TemplateId ?? "";
        if (!id.StartsWith(G.Prefix, StringComparison.Ordinal)) return true;
        try
        {
            if (!CrateOfPart.TryGetValue(__instance.Parent, out Vehicle? v) || v.IsDisposed || CargoLift.IsSupply(v)) return false;          // (the container has no lamps)
            State s = Of(v);
            if (s.BankJ <= 0) return false;
            if (id.Contains("_InLight", StringComparison.Ordinal)) return CameraInside(v, viewport);      // no shadows in KSA: only seen from inside, or they light the crate from within
            if (id.Contains("_RedLight", StringComparison.Ordinal)) return s.PressureKpa < 50;            // the cabin without air: seen through the windows (user 11-06)
            if (id.Contains("_DoorLight", StringComparison.Ordinal)) return s.Doors > 0.05;
            if (id.Contains("_Spot", StringComparison.Ordinal)) return s.Tower >= 0.999 && Dark(v);
            if (id.Contains("_SideLight", StringComparison.Ordinal)) return Dark(v);
            if (id.Contains("_Bounce", StringComparison.Ordinal)) return Bounce(__instance, v, id);
        }
        catch { return false; }
        return true;
    }

    private static readonly Dictionary<LightModule.TemplateData, float> BounceBase = new();

    /// <summary>The ground's light back onto a face in shadow: by day, on the faces turned away from the Sun, as strong as the Sun is high (the ground lit more steeply
    /// throws back more). Its template is shared by every crate: set right before KSA reads it for this one.</summary>
    private static bool Bounce(LightModule light, Vehicle v, string id)
    {
        if (SunInCrate(v) is not double3 sun || sun.Z <= 0.02) return false;
        double3 n = id.EndsWith("XP", StringComparison.Ordinal) ? new double3(1, 0, 0) : id.EndsWith("XN", StringComparison.Ordinal) ? new double3(-1, 0, 0)
            : id.EndsWith("YP", StringComparison.Ordinal) ? new double3(0, 1, 0) : new double3(0, -1, 0);
        double facing = double3.Dot(new double3(sun.X, sun.Y, 0), n);
        if (facing > 0.15) return false;                                   // this face has the Sun
        var t = light.Template;
        if (!BounceBase.TryGetValue(t, out float b)) { b = t.Intensity.Value; BounceBase[t] = b; }
        double k = Math.Clamp(sun.Z * 2.0, 0.25, 1.0) * Math.Clamp(0.5 - facing, 0.3, 1.0);
        t.Intensity.Value = (float)(b * k);
        return true;
    }

    private static bool CameraInside(Vehicle v, IViewport viewport)
    {
        Camera cam = viewport.GetCamera();
        double3 egoV = cam.GetPositionEgo(v);
        if (egoV.Length() > 10) return false;
        double3 b = Mt(v.CenterOfMassAsmb - egoV.Transform(v.Asmb2Ego.Inverse()));
        return Math.Abs(b.X) < G.W / 2 && Math.Abs(b.Y) < G.L / 2 && b.Z > G.ZF - 0.1 && b.Z < G.ZT;
    }

    // ------------------------------------------------------------------ the controls (Starship tab)
    private static string _msg = "";

    public static void DrawControls(Vehicle? mine)
    {
        if (mine == null || Universe.CurrentSystem == null) return;
        var near = new List<Vehicle>();
        foreach (Vehicle k in Universe.CurrentSystem.All.OfType<Vehicle>())
            if (k is not KittenEva && !k.IsDisposed && Is(k) && k.Orbit.Parent == mine.Orbit.Parent && (k.Orbit.StateVectors.PositionCci - mine.Orbit.StateVectors.PositionCci).Length() < 3000)
                near.Add(k);
        near.Sort((a, b) => Of(a).Number.CompareTo(Of(b).Number));
        if (near.Count == 0) return;
        ImGui.SeparatorText("Optimus crates");
        foreach (Vehicle c in near)
        {
            State s = Of(c);
            ImGui.PushID(c.Id);
            string doors = s.Doors <= 1e-3 ? "shut" : s.Doors >= 0.999 ? "open" : $"{s.Doors * 100:0} %";
            string tower = s.Tower <= 1e-3 ? "in" : s.Tower >= 0.999 ? "up" : $"{s.Tower * 100:0} %";
            Gui.Row(Name(c), $"doors {doors}, tower {tower}, {s.PressureKpa:0} kPa, gas {s.GasKg:0} kg, panels {PanelWatts(c) / 1000:0.0} kW, battery {s.BankJ / BankCapJ * 100:0} %", Gui.Cyan);
            if (ImGui.Button(s.DoorsGoal > 0.5 ? "CLOSE DOORS" : "OPEN DOORS", new float2(130, 26))) _msg = SetDoors(c, s.DoorsGoal < 0.5);
            ImGui.SameLine();
            if (ImGui.Button(s.TowerGoal > 0.5 ? "TOWER DOWN" : "TOWER UP", new float2(130, 26))) _msg = SetTower(c, s.TowerGoal < 0.5);
            ImGui.SameLine();
            if (ImGui.Button("PRESSURIZE", new float2(110, 26))) _msg = Pressurize(c, true);
            ImGui.SameLine();
            if (ImGui.Button("VENT", new float2(70, 26))) _msg = Pressurize(c, false);
            bool off = Base.CrateLink.Unplugged.Contains(c.Id);
            if (ImGui.Button(off ? "PLUG INTO THE GRID" : "UNPLUG (TO MOVE IT)", new float2(180, 26)))
            {
                _msg = off ? Base.CrateLink.PlugIn(c) : Base.CrateLink.Unplug(c);
                if (_msg.Length == 0) _msg = "nothing is joined to it: it can be moved";
            }
            Optimus.DrawControls(c);
            ImGui.PopID();
        }
        if (_msg.Length > 0) ImGui.TextDisabled(_msg);
    }

    // ------------------------------------------------------------------ saved with the game (StarAntSave)
    public sealed class Saved
    {
        public string Id { get; set; } = "";
        public int Number { get; set; }
        public double Doors { get; set; }
        public double DoorsGoal { get; set; }
        public double Tower { get; set; }
        public double TowerGoal { get; set; }
        public double Yaw { get; set; }
        public double Tilt { get; set; }
        public double Pressure { get; set; }
        public double Gas { get; set; } = GasFullKg;
        public double Bank { get; set; } = BankCapJ;
        public int PressureCmd { get; set; }
    }

    public static List<Saved> SaveAll()
    {
        var list = new List<Saved>();
        foreach (var (id, n) in Numbers) list.Add(new Saved { Id = id, Number = n });
        if (Universe.CurrentSystem != null)
            foreach (Vehicle v in Universe.CurrentSystem.All.OfType<Vehicle>())
            {
                if (v is KittenEva || v.IsDisposed || !Is(v)) continue;
                State s = Of(v);
                Saved row = list.First(r => r.Id == v.Id);
                row.Doors = s.Doors; row.DoorsGoal = s.DoorsGoal; row.Tower = s.Tower; row.TowerGoal = s.TowerGoal; row.Yaw = s.Yaw; row.Tilt = s.Tilt;
                row.Pressure = s.PressureKpa; row.Gas = s.GasKg; row.PressureCmd = s.PressureCmd; row.Bank = s.BankJ;
            }
        return list;
    }

    public static void LoadAll(List<Saved> rows, Func<string, Vehicle?> byId)
    {
        Numbers.Clear();
        foreach (Saved r in rows)
        {
            Numbers[r.Id] = r.Number;
            if (byId(r.Id) is not Vehicle v) continue;
            State s = States.GetOrCreateValue(v);
            s.Number = r.Number; s.Doors = r.Doors; s.DoorsGoal = r.DoorsGoal; s.Tower = r.Tower; s.TowerGoal = r.TowerGoal; s.Yaw = r.Yaw; s.Tilt = r.Tilt;
            s.PressureKpa = r.Pressure; s.GasKg = r.Gas; s.PressureCmd = r.PressureCmd; s.BankJ = r.Bank;
        }
    }

    public static void ResetForLoad() { Numbers.Clear(); _last = double.NaN; }
}
