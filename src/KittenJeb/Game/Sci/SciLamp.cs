using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using static KittenJeb.Game.Sci.SciCatalog;

namespace KittenJeb.Game.Sci;

/// <summary>
/// The kit's two work lights (user 12-16: "luces tipo desplegables ... que podamos bajar con el ascensor ... y que la luz ilumine bien", "que la
/// animacion este guapa", "tambien focos que vayan en el suelo").
///  - the LED tower (Kind.Lamp): carried folded; unfolded it opens its legs, swings the two panels out from its back, runs the mast up tube by
///    tube to 2.6 m, turns the head to its aim and lights the LEDs row by row; folding runs it backwards, faster. High on purpose: with a low
///    light every stone throws a long shadow and the ground takes almost none of it.
///  - the flood light (Kind.Flood): a small lamp on a tubular frame, set on the ground and tilted by hand: for the ship, a work place, a crater.
/// Both run on their own battery; with a cable to a network that has power they run on that and charge. Aimed with the mouse: the beam's middle
/// goes to the point under it. Models: tools/hls/blender/sci_gear.py; its poses and these are the same numbers.
/// Thing: Deployed (the tower: standing or on its way), MastT (its unfolding, 0..1), Lit, Bright, AimYaw (from north), AimEl (down, rad), ChargeJ.
/// </summary>
internal static class SciLamp
{
    // the tower's measures (sci_gear.py)
    private const double AxisY = 0.05, Col0 = 0.10, Col1 = 0.56, Slide = 0.39, TiltUp = 0.07;
    private const double HingeR = 0.054, HingeZ = 0.43, LegLow = 0.27, StowX = 0.091, StowY = 0.125, StowZ = 0.40, PanelX = 0.161, RowStep = 0.046;
    private const int Tubes = 5;
    private const double FloodZ = 0.160;

    // the unfolding, in seconds: legs, panels, mast (the thinnest tube first), the head to its aim
    private const double Total = 7.0, LegsS = 1.4, Wings0 = 1.2, Wings1 = 2.8, Mast0 = 2.6, TubeLag = 0.45, TubeS = 1.5, Aim0 = 5.4, Aim1 = 6.9;
    private const double FoldFaster = 1.7, RowS = 0.24;

    private static readonly float3 White = new(1.0f, 0.97f, 0.92f);
    private static readonly string[] Names = { "low", "normal", "high" };

    /// <summary>A light's data: its battery (J), its charger (W), what it draws (W) and gives at each brightness (irradiance = power /
    /// distance2, LightPrePass.comp), its reach (m), the half angles where it begins to fall and ends (rad), how far it tilts up and down.</summary>
    private sealed record Spec(double Cap, double ChargeW, double[] Watts, float[] Power, float Range, float Inner, float Outer, double Up, double Down);
    private static readonly Spec Tower = new(1.5 * 3.6e6, 120, new double[] { 40, 100, 220 }, new[] { 110f, 320f, 750f }, 80f, 0.26f, 0.87f, -0.35, 1.35);
    private static readonly Spec Small = new(0.5 * 3.6e6, 60, new double[] { 15, 40, 90 }, new[] { 25f, 70f, 180f }, 45f, 0.45f, 0.95f, -1.2, 0.5);

    public static bool Is(Thing t) => t.K is Kind.Lamp or Kind.Flood;
    private static Spec Of_(Thing t) => t.K == Kind.Flood ? Small : Tower;
    public static double Cap(Thing t) => Of_(t).Cap;
    private static int B(Thing t) => Math.Clamp(t.Bright, 0, 2);

    private static double Ph(double s, double a, double b) => Math.Clamp((s - a) / (b - a), 0, 1);
    private static double Ease(double t) => t * t * (3 - 2 * t);

    /// <summary>The LED rows lit (0..3, the one lighting now flickers as it starts).</summary>
    private static double Rows(Thing t)
    {
        double n = 0;
        for (int j = 0; j < 3; j++) n += RowLit(t, j) ? 1 : 0;
        return n;
    }

    private static bool RowLit(Thing t, int j)
    {
        double s = t.LitT - j * RowS;
        if (!t.Lit || s <= 0) return false;
        return s > 0.22 || Math.Sin(s * 95 + j * 2.1 + t.Id) > -0.1;
    }

    // ------------------------------------------------------------------ what it does
    public static void Unfold(Thing t)
    {
        t.Deployed = true;
        t.Folding = false;
        t.MastT = 0;
        t.StandT = 0;
        t.Lit = t.ChargeJ > 0 || t.Powered;
        t.LitT = 0;
        t.AimYaw = t.Yaw;                                                  // away from the kitten: it stands at the switches (the front, -Y)
        t.AimEl = Math.Atan2(Col1 + Tubes * Slide, 13.0);                  // the beam's middle on the ground 13 m away
        SciWorld.Say(t.Lit ? "Work light going up. Point it with \"Aim the light\"; a cable to a powered network keeps its battery full."
                           : "Work light going up, but its battery is empty: connect it to a powered network.");
        Log.Info($"science: work light {t.Id} unfolding, battery {t.ChargeJ / Cap(t) * 100:0} %");
    }

    /// <summary>Fold it where it stands: the mast comes down and the rest closes (it can be carried once it is done).</summary>
    public static void StartFold(Thing t)
    {
        if (_aim == t) _aim = null;
        t.Lit = false;
        t.Folding = true;
    }

    /// <summary>Folded at once, dark (taken, or at the end of the folding).</summary>
    public static void Fold(Thing t)
    {
        if (_aim == t) _aim = null;
        t.Deployed = t.Folding = t.Lit = false;
        t.MastT = t.LitT = t.StandT = 0;
    }

    public static void Switch(KittenEva k, Thing t)
    {
        if (!t.Lit && t.ChargeJ <= 0 && !t.Powered) { SciWorld.Say("The light's battery is empty. Connect it to a powered network."); return; }
        t.Lit = !t.Lit;
        t.LitT = 0;
        if (t.Lit && t.K == Kind.Flood) StartAim(k, t);
    }

    public static double DrawW(Thing t) => t.Lit && (t.K == Kind.Flood || t.Deployed) ? Of_(t).Watts[B(t)] : 0;

    /// <summary>What it asks of its network (W): the light and, with the battery not full, its charger.</summary>
    public static double LoadW(Thing t) => DrawW(t) + (t.ChargeJ < Cap(t) - 1 ? Of_(t).ChargeW : 0);

    /// <summary>The batteries, after the networks of this step (SciWorld.Simulate).</summary>
    public static void Step(double dt)
    {
        foreach (Thing t in SciWorld.Things)
        {
            if (!Is(t)) continue;
            if (t.W == Where.Ground && t.Powered) { t.ChargeJ = Math.Min(Cap(t), t.ChargeJ + Of_(t).ChargeW * dt); continue; }
            double w = DrawW(t);
            if (w <= 0) continue;
            t.ChargeJ -= w * dt;
            if (t.ChargeJ > 0) continue;
            t.ChargeJ = 0;
            t.Lit = false;
            SciWorld.Say($"{Of(t.K).Name}: out of battery.");
        }
    }

    public static string State(Thing t)
    {
        string bat = $"battery {t.ChargeJ / Cap(t) * 100:0} %";
        if (t.K == Kind.Lamp && !t.Deployed) return $"folded · {bat}";
        if (t.Folding) return "folding";
        if (t.K == Kind.Lamp && t.MastT < 1) return "unfolding";
        string s = t.Lit ? $"on, {Names[B(t)]}" : "off";
        if (t.Powered) return $"{s} · on the network · {bat}";
        return $"{s} · {bat}" + (t.Lit ? $" ({Dur.Of(t.ChargeJ / DrawW(t))} left)" : "");
    }

    public static string NextBright(Thing t) => Names[(t.Bright + 1) % 3];
    public static bool Busy(Thing t) => t.K == Kind.Lamp && t.Deployed && (t.Folding || t.MastT < 1);

    // ------------------------------------------------------------------ moving
    public static void Animate(double dt)
    {
        foreach (Thing t in SciWorld.Things)
        {
            if (!Is(t)) continue;
            if (t.K == Kind.Lamp && t.Deployed)
            {
                if (t.Folding) { t.MastT -= dt * FoldFaster / Total; t.StandT = 0; if (t.MastT <= 0) { Fold(t); continue; } }
                else if (t.MastT < 1) t.MastT = Math.Min(1, t.MastT + dt / Total);
                else t.StandT += dt;
            }
            if (!t.Lit) t.LitT = 0;
            else if (t.K == Kind.Flood || t.Deployed && t.MastT >= 1) t.LitT += dt;
        }
    }

    private readonly record struct Pose(double Legs, double Wings, double[] Tube, double Up, double Aim, double Pan, double Tilt);

    private static Pose PoseOf(Thing t)
    {
        double s = t.MastT * Total;
        var tube = new double[Tubes];
        double up = 0;
        for (int k = 0; k < Tubes; k++)
        {
            double a = Mast0 + (Tubes - 1 - k) * TubeLag;
            tube[k] = Slide * Ease(Ph(s, a, a + TubeS));
            up += tube[k];
        }
        double aim = Ease(Ph(s, Aim0, Aim1));
        // a mast that stops sways a little: the head nods and settles
        double sway = t.MastT >= 1 && t.StandT < 5 ? 0.035 * Math.Exp(-1.5 * t.StandT) * Math.Sin(8.5 * t.StandT) : 0;
        double pan = Math.IEEERemainder(-(t.AimYaw + Math.PI - t.Yaw), 2 * Math.PI) * aim;
        return new Pose(Ease(Ph(s, 0, LegsS)), Ease(Ph(s, Wings0, Wings1)), tube, up, aim, pan, t.AimEl * aim + sway);
    }

    private static double4x4 T(double x, double y, double z) => double4x4.CreateTranslation(new double3(x, y, z));
    private static double4x4 Rot(double3 axis, double a) => double4x4.CreateFromQuaternion(doubleQuat.CreateFromAxisAngle(axis, a));
    private static readonly double3 X = new(1, 0, 0), Y = new(0, 1, 0), Z = new(0, 0, 1);

    /// <summary>A model 1 m long along +Y put from a to b.</summary>
    internal static double4x4 Between(double3 a, double3 b)
    {
        double3 d = b - a;
        double len = Math.Max(1e-4, d.Length());
        double3 y = d / len, x = double3.Cross(y, Z);
        if (x.Length() < 1e-5) x = X;
        x = double3.Normalize(x);
        return double4x4.CreateScale(new double3(1, len, 1)) * double4x4.CreateFromQuaternion(KittenJeb.Modules.DockJets.FromAxes(x, y, double3.Cross(x, y))) * double4x4.CreateTranslation(a);
    }

    /// <summary>The light on the ground, in its frame f (SciDraw's put).</summary>
    public static void Draw(Thing t, double4x4 f, Action<int, double4x4> put)
    {
        if (t.K == Kind.Flood)
        {
            put(SciGeo.FloodFrame, f);
            double4x4 h = Rot(X, t.AimEl) * T(0, 0, FloodZ) * f;
            put(SciGeo.FloodHead, h);
            if (RowLit(t, 0)) put(SciGeo.FloodGlow, h);
            return;
        }
        Pose p = PoseOf(t);
        put(SciGeo.LightBody, f);
        double th = (3.3 + p.Legs * 38.5) * Math.PI / 180, ln = 0.400 + p.Legs * 0.152;
        for (int k = 0; k < 3; k++)
        {
            double a = Math.PI / 2 + k * 2 * Math.PI / 3, c = Math.Cos(a), s = Math.Sin(a);
            double4x4 m = Rot(Y, -th) * Rot(Z, a) * T(HingeR * c, AxisY + HingeR * s, HingeZ);
            put(SciGeo.LightLegu, m * f);
            put(SciGeo.LightLegl, T(0, 0, -(ln - LegLow)) * m * f);
            double3 foot = double3.Transform(new double3(0, 0, -ln), m), mid = double3.Transform(new double3(0, 0, -ln * 0.52), m);
            put(SciGeo.LightPad, double4x4.CreateTranslation(foot) * f);
            put(SciGeo.LightStrut, Between(new double3(0.046 * c, AxisY + 0.046 * s, 0.14), mid) * f);
        }
        double z = 0;
        for (int k = 0; k < Tubes; k++) { z += p.Tube[k]; put(SciGeo.LightTube1 + k, T(0, AxisY, Col0 + z) * f); }
        double top = Col1 + p.Up;
        put(SciGeo.LightCoil, double4x4.CreateScale(new double3(1, 1, Math.Max(p.Up, 0.02))) * T(0, AxisY, Col1) * f);
        double4x4 pan = Rot(Z, p.Pan), turn = Rot(X, p.Tilt) * pan;
        put(SciGeo.LightYoke, pan * T(0, AxisY, top) * f);
        double3 axis = new(0, AxisY, top + TiltUp);
        put(SciGeo.LightBar, turn * double4x4.CreateTranslation(axis) * f);
        foreach (int s in new[] { -1, 1 })
        {
            // a panel: from on end at the column's back, out and up in an arc to its place on the bar
            double3 stow = new(s * StowX, AxisY + StowY, StowZ), outAt = double3.Transform(new double3(s * PanelX, 0, 0), turn) + axis;
            double3 at = stow + (outAt - stow) * p.Wings + new double3(s * 0.16, 0.06, 0.05) * Math.Sin(Math.PI * p.Wings);
            double4x4 m = Rot(Y, Math.PI / 2 * (1 - p.Wings)) * turn * double4x4.CreateTranslation(at) * f;
            put(SciGeo.LightPanel, m);
            for (int j = 0; j < 3; j++) if (RowLit(t, j)) put(SciGeo.LightRow, T(0, 0, (j - 1) * RowStep) * m);
        }
    }

    /// <summary>The lamp's middle (CCF) and the way it looks.</summary>
    private static (double3 at, double3 dir) Beam(Thing t)
    {
        double3 local = t.K == Kind.Flood ? new double3(0, 0, FloodZ) : new double3(0, AxisY, Col1 + PoseOf(t).Up + TiltUp);
        double3 at = t.At + local.Transform(SciFrames.GroundRot(t.At, t.Yaw));
        var (n, e, up) = SciFrames.Compass(t.At);
        double yaw = t.K == Kind.Flood ? t.Yaw + Math.PI : t.AimYaw, c = Math.Cos(t.AimEl);
        return (at, (n * Math.Cos(yaw) + e * Math.Sin(yaw)) * c - up * Math.Sin(t.AimEl));
    }

    /// <summary>The real lights, once per view (BaseDraw.LightsPostfix).</summary>
    public static void Lights(Camera cam, IViewport vp)
    {
        foreach (Thing t in SciWorld.Things)
        {
            if (!Is(t) || !t.Lit || t.W != Where.Ground || t.K == Kind.Lamp && (!t.Deployed || t.MastT < 1) || SciWorld.BodyOf(t) is not Celestial b) continue;
            double k = t.K == Kind.Flood ? RowLit(t, 0) ? 1 : 0 : Rows(t) / 3;
            if (k <= 0) continue;
            Spec sp = Of_(t);
            var (at, dir) = Beam(t);
            doubleQuat q = b.GetCcf2Cce();
            double3 d = double3.Normalize(dir.Transform(q));
            double3 ego = cam.EclToEgo(b.GetPositionEcl()) + at.Transform(q) + d * 0.08;
            if (ego.Length() > 600) continue;
            Program.LightSystem.CreateLightInstance(Light.CreateSpotLight(ego, d, sp.Range, sp.Outer, sp.Inner, White, (float)(sp.Power[B(t)] * k),
                ELightFlags.CastsShadows | ELightFlags.SoftShadows), vp);
        }
    }

    // ------------------------------------------------------------------ aiming with the mouse
    private static Thing? _aim;
    private static string _kitten = "";
    private static double _yaw0, _el0;

    public static void StartAim(KittenEva k, Thing t) { _aim = t; _kitten = k.Id; _yaw0 = t.K == Kind.Flood ? t.Yaw + Math.PI : t.AimYaw; _el0 = t.AimEl; }

    private static void Point(Thing t, double yaw, double el)
    {
        if (t.K == Kind.Flood) SciWorld.TurnFront(t, yaw); else t.AimYaw = yaw;
        t.AimEl = el;
    }

    /// <summary>True while a light is being aimed (the rings wait).</summary>
    public static bool UpdateAim(KittenEva k)
    {
        if (_aim is not Thing t) return false;
        if (k.Id != _kitten || t.W != Where.Ground || t.K == Kind.Lamp && (!t.Deployed || t.Folding) || SciWorld.BodyOf(t) is not Celestial body) { _aim = null; return false; }
        IGameViewport vp = Program.MainViewport;
        Camera cam = vp.GetCamera();
        float2 mouse = ImGui.GetMousePos();
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { Point(t, _yaw0, _el0); _aim = null; return true; }
        doubleQuat cce2Ccf = body.GetCcf2Cce().Inverse();
        double3 from = (cam.PositionEcl - body.GetPositionEcl()).Transform(cce2Ccf);
        double3 dir = double3.Normalize(cam.ScreenToEgoRay(mouse - vp.Position).Direction.Transform(cce2Ccf));
        // the ground under the mouse; looking over the horizon, a point far along the look
        double3 up = double3.Normalize(t.At), on = t.At, p = from + dir * 60;
        for (int i = 0; i < 4; i++)
        {
            double den = double3.Dot(dir, up), far = den < -1e-3 ? double3.Dot(on - from, up) / den : -1;
            if (far <= 0 || far > 120) break;
            on = SciFrames.Ground(body, from + dir * far);
            p = on;
        }
        double3 v = p - Beam(t).at;
        if (v.Length() > 0.5)
        {
            Spec sp = Of_(t);
            Point(t, SciFrames.YawOf(t.At, v), Math.Clamp(Math.Asin(Math.Clamp(-double3.Dot(v, up) / v.Length(), -1, 1)), sp.Up, sp.Down));
        }
        ImDrawListPtr dl = ImGuiHelper.GetOverlayDrawList(vp);
        const string line = "the light follows the mouse · click: leave it there · Esc: as it was";
        float2 s = mouse + new float2(18, 14);
        dl.AddRectFilled(s - new float2(6, 4), s + new float2(7.4f * line.Length + 10, 20), new ImColor8(10, 14, 20, 210));
        dl.AddText(s, new ImColor8(255, 240, 200, 255), line);
        if (!ImGui.GetIO().WantCaptureMouse && ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _aim = null;
        return true;
    }

    // ------------------------------------------------------------------ the kit's own
    /// <summary>The work gear of a ship's kit, what is missing of it: in its own cabinet (SciStow.AddGear); what has no room there on the cart, then on the deck.</summary>
    public static void Give(Vehicle hls, Func<Kind, int, Thing> make, Func<Vehicle, List<Thing>, int> onDeck)
    {
        SciStow.AddGear(hls);
        bool Has(Kind k) => SciWorld.Things.Any(t => t.K == k && t.Host == hls.Id);
        bool air = !Has(Kind.Air), lamp = !Has(Kind.Lamp), flood = !Has(Kind.Flood);
        Thing? cart = SciWorld.Things.FirstOrDefault(c => c.K == Kind.Cart && c.Host == hls.Id && c.W == Where.Deck);
        var rest = new List<Thing>();
        var no = new Dictionary<Kind, int>();
        int on = 0, all = 0, stowed = 0;
        foreach (Kind kind in new[] { Kind.Air, Kind.Lamp, Kind.Lamp, Kind.Flood, Kind.Flood, Kind.Flood, Kind.Flood, Kind.Lamp, Kind.Lamp })
        {
            if (kind == Kind.Air && !air || kind == Kind.Lamp && !lamp || kind == Kind.Flood && !flood) continue;
            no[kind] = no.GetValueOrDefault(kind) + 1;
            Thing t = make(kind, no[kind]);
            t.Bright = 1;
            if (kind == Kind.Air) SciAir.Fill(t);
            else { t.ChargeJ = Cap(t); t.AimEl = kind == Kind.Flood ? -0.10 : 0; }
            all++;
            if (SciStow.Store(t, hls)) stowed++;
            else if (cart != null && SciWorld.PutOnCart(t, cart)) on++; else rest.Add(t);
        }
        int placed = rest.Count > 0 ? onDeck(hls, rest) : 0;
        Log.Info($"science: work gear in '{hls.Id}': {all} things, {stowed} in the cabinets, {on} on the cart, {placed} on the deck, {rest.Count - placed} waiting for room");
    }
}
