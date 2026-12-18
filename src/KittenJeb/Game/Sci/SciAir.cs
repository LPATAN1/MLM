using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.UI;
using KittenJeb.Util;
using KSA;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The air and water station (user 12-16: "una maquina que lleve algo de aire y agua ... recargarlo conectandolo al aparato ... dejar la manguera
/// conectada y poder estar trabajando por los alrededores ... unos cilindros ... 3-4 dias de recarga (en horas) ... pantalla para ver el faltante").
/// It carries 96 kitten-hours of oxygen, water and CO2 cartridge (the suit's own limit is whichever runs out first, and KSA's suit has 8 h of air
/// AND 8 h of scrubber: air alone would not keep a kitten alive). Two hoses of 15 m on drums: connected, the suit is full in under a minute and is
/// kept full while the kitten works around; the hose pays out, drags on the ground behind it, winds back as it returns, and holds it at its end.
/// Aboard the HLS it is filled from the ship's tanks.
/// Thing: O2, H2O (kg), Co2 (kitten-days). KSA's side: EvaSuit (ReadLoad / Load / ComputeCapacity).
/// </summary>
internal static class SciAir
{
    public const double Days = 4.0, O2Day = LifeSupport.OXYGEN_PER_DAY, H2ODay = LifeSupport.WATER_PER_DAY;
    public const double O2Full = Days * O2Day, H2OFull = Days * H2ODay, Co2Full = Days;
    public const double HoseM = 15.0;
    private const double FillS = 40.0;                                     // an empty suit's filling
    private const int Nodes = 44;
    private const double HoseR = 0.010;

    // the model's places (sci_gear.py): the drums, the fairlead the hose leaves by, and the suit's plate (a kitten's frame)
    private const double ReelX = 0.197, ReelY = -0.105, ReelZ = 0.185;
    private static readonly double3 SuitPort = new(0.0, -0.165, 0.34);

    public sealed class Hose
    {
        public int Station, Side;
        public string Kitten = "";
        public double3[] P = new double3[Nodes];
        public double[] Floor = new double[Nodes];                         // the ground's radius under each node
        public double Out = 1.0, Turn, SimT = double.NaN;
        public SuitLoad Was;                                               // the suit before the last filling, and what was asked for then
        public double AskO2, AskH2O, AskCo2;
        public bool Asked;
        public SuitLoad Now, Cap;                                          // for the screens
        public long Frame;
    }

    private static readonly List<Hose> Hoses = new();
    public static double[] Turns(Thing t) => new[] { TurnOf(t, -1), TurnOf(t, 1) };
    private static double TurnOf(Thing t, int side) => Hoses.FirstOrDefault(h => h.Station == t.Id && h.Side == side)?.Turn ?? 0;

    public static Hose? Of(string kitten) => Hoses.FirstOrDefault(h => h.Kitten == kitten);
    public static bool InUse(Thing t) => Hoses.Any(h => h.Station == t.Id);
    public static IEnumerable<Hose> On(Thing t) => Hoses.Where(h => h.Station == t.Id);
    private static int Users(Thing t) => Hoses.Count(h => h.Station == t.Id);
    public static void Clear() => Hoses.Clear();

    public static void Fill(Thing t) { t.O2 = O2Full; t.H2O = H2OFull; t.Co2 = Co2Full; }

    /// <summary>How long it lasts (s) for the kittens on its hoses (one at least): the first of the three to run out, and which.</summary>
    public static (double s, string what) Lasts(Thing t)
    {
        double n = Math.Max(1, Users(t)), o = t.O2 / O2Day, w = t.H2O / H2ODay, c = t.Co2;
        double m = Math.Min(o, Math.Min(w, c));
        return (m / n * 86400, m == o ? "oxygen" : m == w ? "water" : "CO2 cartridge");
    }

    private static string Hours(double s) => $"{s / 3600:0} h";

    public static string State(Thing t)
    {
        var (s, _) = Lasts(t);
        int u = Users(t);
        return $"{Hours(s)} left{(u > 1 ? " for each" : "")} · air {t.O2 / O2Full * 100:0} % · water {t.H2O / H2OFull * 100:0} %" + (u > 0 ? $" · {u} hose{(u > 1 ? "s" : "")} out" : "");
    }

    // ------------------------------------------------------------------ the hoses
    public static int FreeSide(Thing t)
    {
        foreach (int s in new[] { 1, -1 }) if (!Hoses.Any(h => h.Station == t.Id && h.Side == s)) return s;
        return 0;
    }

    private static double3 Outlet(Thing t, int side) =>
        t.At + new double3(side * ReelX, ReelY - 0.10, 0.10).Transform(SciFrames.GroundRot(t.At, t.Yaw));

    public static void Connect(KittenEva k, Thing t)
    {
        if (!Universe.Rules.LifeSupport) { SciWorld.Say("Life support is off in this game's rules: the suit needs nothing."); return; }
        int side = FreeSide(t);
        if (side == 0) { SciWorld.Say("Both hoses are in use."); return; }
        if (SciWorld.BodyOf(t) is not Celestial body) return;
        var h = new Hose { Station = t.Id, Side = side, Kitten = k.Id };
        double3 a = Outlet(t, side), b = SciFrames.KittenPointCcf(k, SuitPort);
        for (int i = 0; i < Nodes; i++)
        {
            h.P[i] = a + (b - a) * (i / (Nodes - 1.0));
            h.Floor[i] = SciFrames.Ground(body, h.P[i]).Length() + HoseR;
        }
        h.Out = Math.Max(1.0, (b - a).Length() * 1.1 + 0.3);
        Hoses.Add(h);
        SciWorld.Say($"Hose connected: the suit fills in under a minute and stays full. Work up to {HoseM:0} m away, or disconnect it when it is full.");
        Log.Info($"science: '{k.Id}' on hose {(side > 0 ? "R" : "L")} of air station {t.Id}, {State(t)}");
    }

    public static void Disconnect(Hose h, string why)
    {
        Hoses.Remove(h);
        SciWorld.Say(why.Length > 0 ? $"Hose disconnected: {why}." : "Hose disconnected and wound back.");
        Log.Info($"science: '{h.Kitten}' off the air station's hose ({(why.Length > 0 ? why : "by the pilot")})");
    }

    /// <summary>The station taken, moved or gone: its hoses come off.</summary>
    public static void Drop(Thing t) { foreach (Hose h in Hoses.Where(x => x.Station == t.Id).ToList()) Hoses.Remove(h); }

    /// <summary>Where a kitten on a hose is held, for the collisions: the hose's outlet and how far it reaches (SciCollide).</summary>
    public static (double3 at, double reach)? Tether(string kitten) =>
        Of(kitten) is Hose h && SciWorld.ById(h.Station) is Thing t ? (Outlet(t, h.Side), HoseM) : null;

    // ------------------------------------------------------------------ every frame
    public static void Update(double dt)
    {
        if (Hoses.Count == 0) return;
        foreach (Hose h in Hoses.ToList())
        {
            if (SciWorld.ById(h.Station) is not Thing t || SciWorld.BodyOf(t) is not Celestial body) { Hoses.Remove(h); continue; }
            KittenEva? k = null;
            foreach (Vehicle v in Program.VehiclesInFrame) if (v is KittenEva e && !e.IsDisposed && e.Id == h.Kitten) { k = e; break; }
            if (k == null || k.Parent != body) { Disconnect(h, "the kitten is gone from here"); continue; }
            double3 a = Outlet(t, h.Side), b = SciFrames.KittenPointCcf(k, SuitPort);
            if ((b - a).Length() > HoseM + 3) { Disconnect(h, "too far from the station"); continue; }
            Move(h, body, a, b, dt);
            try { Breathe(h, t, k); } catch (Exception ex) { Log.Debug($"air station: {ex.Message}"); }
        }
    }

    /// <summary>The hose as a chain of points held at both ends: pulled, it slides; let go, it stays where it lies (the ground's friction); its
    /// drum pays out as the kitten walks off and winds in, slower, as it comes back.</summary>
    private static void Move(Hose h, Celestial body, double3 a, double3 b, double dt)
    {
        double want = Math.Clamp((b - a).Length() * 1.10 + 0.45, 1.0, HoseM + 0.6), was = h.Out;
        h.Out += Math.Clamp(want - h.Out, -0.7 * dt, 4.0 * dt);
        if ((b - a).Length() > h.Out) h.Out = (b - a).Length() * 1.01;
        h.Turn += (h.Out - was) / 0.065 * h.Side;
        double seg = h.Out / (Nodes - 1);
        h.Frame++;
        double3[] p = h.P;
        for (int i = 1; i < Nodes - 1; i++)
        {
            if ((h.Frame + i) % 4 == 0) h.Floor[i] = SciFrames.Ground(body, p[i]).Length() + HoseR;
            double r = p[i].Length(), to = Math.Max(h.Floor[i], r - 1.1 * dt);             // it falls gently, and lies on the ground
            p[i] *= to / r;
        }
        p[0] = a;
        p[^1] = b;
        for (int it = 0; it < 14; it++)
        {
            // from alternate ends, so that neither pulls more than the other; only stretch is taken out (slack stays as it lies)
            for (int n = 0; n < Nodes - 1; n++)
            {
                int i = (it & 1) == 0 ? n : Nodes - 2 - n;
                double3 d = p[i + 1] - p[i];
                double len = d.Length();
                bool fa = i == 0, fb = i + 1 == Nodes - 1;
                if (len <= seg && !(len < seg * 0.72)) continue;
                double goal = len > seg ? seg : seg * 0.72;                                // too bunched: it opens out again
                double3 c = d * ((len - goal) / Math.Max(len, 1e-6)) * (fa || fb ? 1.0 : 0.5) * (len > seg ? 1.0 : 0.3);
                if (!fa) p[i] += c;
                if (!fb) p[i + 1] -= c;
            }
        }
        for (int i = 1; i < Nodes - 1; i++)
        {
            double r = p[i].Length();
            if (r < h.Floor[i]) p[i] *= h.Floor[i] / r;
        }
    }

    /// <summary>The suit's filling. KSA's physics works on a copy of the stores and may put it back over what is written here, so the station only
    /// loses what the suit is later seen to have got: its gain since the last look, plus what the kitten used meanwhile.</summary>
    private static void Breathe(Hose h, Thing t, KittenEva k)
    {
        double now = KsaBridge.Now;
        if (double.IsNaN(h.SimT) || now < h.SimT) { h.SimT = now; h.Asked = false; }
        double dt = now - h.SimT;
        if (dt < 0.25) return;
        h.SimT = now;
        if (EvaSuit.FindSuit(k.Parts) is not Habitat suit) return;
        SuitLoad load = EvaSuit.ReadLoad(k.Parts, suit), cap = EvaSuit.ComputeCapacity(k.Parts, suit);
        double days = dt / 86400;
        if (h.Asked)
        {
            t.O2 = Math.Max(0, t.O2 - Math.Clamp(load.OxygenMass - h.Was.OxygenMass + days * O2Day, 0, h.AskO2));
            t.H2O = Math.Max(0, t.H2O - Math.Clamp(load.WaterMass - h.Was.WaterMass + days * H2ODay, 0, h.AskH2O));
            t.Co2 = Math.Max(0, t.Co2 - Math.Clamp(load.ScrubberKittenDays - h.Was.ScrubberKittenDays + days, 0, h.AskCo2));
        }
        double share = Math.Min(1, dt / FillS);
        h.AskO2 = Math.Min(t.O2, Math.Min(cap.OxygenMass * share, Math.Max(0, cap.OxygenMass - load.OxygenMass)));
        h.AskH2O = Math.Min(t.H2O, Math.Min(cap.WaterMass * share, Math.Max(0, cap.WaterMass - load.WaterMass)));
        h.AskCo2 = Math.Min(t.Co2, Math.Min(cap.ScrubberKittenDays * share, Math.Max(0, cap.ScrubberKittenDays - load.ScrubberKittenDays)));
        h.Was = load;
        h.Asked = h.AskO2 > 0 || h.AskH2O > 0 || h.AskCo2 > 0;
        if (h.Asked)
            EvaSuit.Load(k.Parts, suit, SuitLoad.FromSeconds((load.OxygenMass + h.AskO2) / O2Day * 86400, (load.ScrubberKittenDays + h.AskCo2) * 86400,
                (float)(load.WaterMass + h.AskH2O), load.Meals, load.Canisters));
        h.Now = load;
        h.Cap = cap;
    }

    /// <summary>How full the suit on a hose is (0..1): the least full of its three.</summary>
    public static double SuitFull(Hose h)
    {
        double F(double v, double c) => c > 0 ? Math.Clamp(v / c, 0, 1) : 1;
        return Math.Min(F(h.Now.OxygenMass, h.Cap.OxygenMass), Math.Min(F(h.Now.WaterMass, h.Cap.WaterMass), F(h.Now.ScrubberKittenDays, h.Cap.ScrubberKittenDays)));
    }

    // ------------------------------------------------------------------ filled aboard
    /// <summary>Filled from the ship's oxygen and water (the cartridges are baked out in the cabin's scrubber).</summary>
    public static void FillFrom(Vehicle hls, Thing t)
    {
        double o = Take(hls.Parts, ConsumerRole.Air, O2Full - t.O2), w = Take(hls.Parts, ConsumerRole.Water, H2OFull - t.H2O);
        t.O2 += o; t.H2O += w; t.Co2 = Co2Full;
        SciWorld.Say($"Air and water station filled from the ship: {o:0.0} kg of oxygen, {w:0.0} kg of water. {State(t)}.");
        Log.Info($"science: air station {t.Id} filled from '{hls.Id}': O2 {o:0.00} kg, water {w:0.00} kg");
    }

    private static double Take(PartTree tree, ConsumerRole role, double kg)
    {
        double got = 0;
        foreach (Tank tank in tree.Tanks.Modules)
        {
            if (!tank.PropellantUseEnabled || !tank.RoleAffinity.IsSet(role)) continue;
            foreach (Mole m in tank.Moles)
            {
                if (got >= kg - 1e-6) return got;
                var st = tree.Moles.GetModuleAndAllMutableStatesForInitialization(m);
                float d = (float)Math.Min(kg - got, Math.Max(0, st.State.Mass));
                st.State.Mass -= d;
                got += d;
            }
        }
        return got;
    }

    // ------------------------------------------------------------------ drawing
    /// <summary>The drums (they turn as the hoses run), in the station's frame: with it wherever it is drawn.</summary>
    public static void DrawReels(Thing t, double4x4 f, Action<int, double4x4> put)
    {
        double[] turn = Turns(t);
        for (int i = 0; i < 2; i++)
            put(SciGeo.LsReel, double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(new double3(1, 0, 0), turn[i]))
                               * double4x4.CreateTranslation(new double3(i == 0 ? -ReelX : ReelX, ReelY, ReelZ)) * f);
    }

    public static void DrawHoses(Camera cam, Celestial body, string bodyId, Action<int, double4x4> put)
    {
        foreach (Hose h in Hoses)
        {
            if (SciWorld.ById(h.Station) is not Thing t || t.Body != bodyId) continue;
            // in a frame at the station, so that the points are small numbers
            double4x4 f = SciFrames.CcfToEgo(cam, body, t.At, doubleQuat.Identity);
            if (SciFrames.Pos(f).Length() > 120) continue;
            double3 up = double3.Normalize(t.At);
            double3 Q(int i) => h.P[i] - t.At;
            for (int i = 1; i < Nodes; i++)
            {
                double3 a = Q(i - 1), b = Q(i), y = b - a;
                double len = y.Length();
                if (len < 1e-4) continue;
                y /= len;
                double3 x = double3.Cross(y, up);
                if (x.Length() < 1e-4) x = double3.Cross(y, new double3(1, 0, 0));
                x = double3.Normalize(x);
                doubleQuat q = KittenJeb.Modules.DockJets.FromAxes(x, y, double3.Cross(x, y));
                double4x4 r = double4x4.CreateFromQuaternion(q);
                put(SciGeo.LsHose, double4x4.CreateScale(new double3(1, len, 1)) * r * double4x4.CreateTranslation(a) * f);
                if (i < Nodes - 1) put(SciGeo.LsJoint, r * double4x4.CreateTranslation(b) * f);
            }
            foreach (Vehicle v in Program.VehiclesInFrame)
                if (v is KittenEva k && k.Id == h.Kitten && !k.IsDisposed) put(SciGeo.LsPlug, double4x4.CreateTranslation(SuitPort) * SciFrames.KittenToEgo(cam, k));
        }
    }

    // ------------------------------------------------------------------ the panel's lines (SciInteract.DrawHud)
    public static void Hud(Hose h)
    {
        if (SciWorld.ById(h.Station) is not Thing t) return;
        double full = SuitFull(h);
        var (s, what) = Lasts(t);
        Gui.TextColored(full > 0.97 ? Gui.Green : Gui.Yellow, full > 0.97 ? "Hose connected: suit full" : $"Hose connected: filling the suit, {full * 100:0} %");
        ImGui.SameLine();
        if (ImGui.SmallButton("DISCONNECT THE HOSE")) { Disconnect(h, ""); return; }
        Gui.TextColored(s < 8 * 3600 ? Gui.Red : Gui.Muted, $"Station: {Hours(s)} left ({what} first) · hose {h.Out:0} of {HoseM:0} m");
    }
}
