using System;
using System.Collections.Generic;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using KSA.Deformation;

namespace KittenJeb.Game.Rover;

/// <summary>
/// The rover's lamps (user 01-01-2027: "las luces no funcionan, ni las de atras"). What was wrong: the head lamps were 90 strong and flat along the ground, where a base's mast is 800; and KSA
/// draws a lens lit only if its part's switch has power, always white. Now every kind of lamp is a model of its own (tools/rover/pack.py), lit in its colour by itself, and throws its own light:
/// low and high beams, tail and brake, reversing, indicators, the beacon on the roof while something moves, work lamps all round, and the strips over the airlock's doors.
/// </summary>
internal static class RoverLamps
{
    public const int Off = 0, Low = 1, High = 2;
    /// <summary>Of each rover: what is switched on, and what the driving lights by itself.</summary>
    internal sealed class Set
    {
        public int Beam = Low; public bool Work, Hazard;
        public double BrakeFor, TurnFor; public int Turn; public double WasV; public bool Brake, Reverse, Beacon;
    }

    // the ranges say which lights are the rover's to the ground's list (BaseLights): no other light has them
    public const float LowRange = 42.25f, HighRange = 130.25f, NearRange = 22.25f;
    public static bool Mine(float range) => range is LowRange or HighRange or NearRange;
    /// <summary>Rovers with a beam on in this picture: the ground then takes 16 lights.</summary>
    public static int Lit;

    /// <summary>What the driving itself lights: the brakes when it slows down or stands, reversing, the side it turns to, the beacon while a big piece moves.</summary>
    internal static void Step(Set l, double v, double steer, bool crab, bool moving, double dt)
    {
        double acc = dt > 1e-4 ? (Math.Abs(v) - Math.Abs(l.WasV)) / dt : 0; l.WasV = v;
        l.BrakeFor = acc < -0.35 ? 0.35 : Math.Max(0, l.BrakeFor - dt); l.Brake = l.BrakeFor > 0 || Math.Abs(v) < 0.03;
        l.Reverse = v < -0.06;
        int side = crab || Math.Abs(steer) < 0.14 ? 0 : Math.Sign(steer);
        if (side != 0) { l.Turn = side; l.TurnFor = 0.8; } else if ((l.TurnFor -= dt) <= 0) l.Turn = 0;
        l.Beacon = moving;
    }

    public static bool Blink(double wall) => wall % 0.72 < 0.40;

    /// <summary>Colour and strength (0..1) of a group of lenses; null: not a lamp, as KSA would have it.</summary>
    internal static (float3 col, double k)? Lens(string model, Set l, RoverLock.Store air, bool cabin, bool power, double wall)
    {
        if (!model.StartsWith("KJ_ROVER_", StringComparison.Ordinal)) return null;
        bool head = l.Beam != Off, blink = Blink(wall);
        (float3, double) C(float3 c, bool on, double k = 1) => (c, on && power ? k : 0);
        string group = model["KJ_ROVER_".Length..]; if (group.EndsWith("_Model", StringComparison.Ordinal)) group = group[..^6];
        switch (group)
        {
            case "BODY_HEAD": return C(White, head, l.Beam == High ? 1 : 0.92);
            case "BODY_BROW": return C(White, l.Beam == High);
            case "BODY_TURNL": return C(Amber, blink && (l.Hazard || l.Turn > 0));
            case "BODY_TURNR": return C(Amber, blink && (l.Hazard || l.Turn < 0));
            case "BODY_TAIL": return C(Red, head || l.Brake && l.Beam != Off || l.BrakeFor > 0, l.Brake ? 1 : 0.62);
            case "BODY_REV": return C(White, l.Reverse);
            case "BODY_WORKB": case "BODY_WORKL": case "BODY_WORKR": return C(Cold, l.Work);
            case "BODY_BEACON": return C(Amber, l.Beacon || l.Hazard, 0.35 + 0.65 * Math.Pow(Math.Max(0, Math.Sin(wall * 2 * Math.PI * 1.1)), 4));
            case "BODY_PORCH": return C(Warm, head || air.Door > 0);
            case "BODY_LEDR": case "CABIN_LEDR": return C(Red, true, 0.8);
            case "BODY_LEDG": case "CABIN_LEDG": return C(Green, true, 0.8);
            case "BODY_LEDA": case "CABIN_LEDA": return C(Amber, true, 0.8);
            case "BODY_LEDC": case "CABIN_LEDC": return C(Cyan, true, 0.8);
            case "BODY_LEDW": return C(White, head, 0.8);
            case "CABIN_LEDW": return C(Warm, cabin, 0.95);
            case "CABIN_LOCKL": return C(air.Moving ? Amber : White, cabin || air.Moving, 0.95);
            // over the ways through: green, it can be opened; amber while the air moves; red, it is held shut by the pressure
            case "CABIN_SAFEC": case "CABIN_SAFEH": return C(air.Moving ? Amber : air.HatchSafe ? Green : Red, !air.Moving || blink);
            case "CABIN_SAFED": return C(air.Moving ? Amber : air.DoorSafe ? Green : Red, !air.Moving || blink);
        }
        return null;
    }

    private static readonly float3 White = new(1, 0.97f, 0.90f), Cold = new(0.93f, 0.97f, 1), Warm = new(1, 0.84f, 0.62f), Red = new(1, 0.07f, 0.03f), Amber = new(1, 0.50f, 0.04f), Green = new(0.10f, 1, 0.34f), Cyan = new(0.20f, 0.86f, 1);

    // ------------------------------------------------------------------ the lenses: KSA's own models, each with its colour
    private const int NoGlow = 1 << 6, OwnColour = 1 << 7;
    internal static readonly Dictionary<PartModel, string?> Names = new(ReferenceEqualityComparer.Instance);
    private static bool _failed;

    public static void Apply(Harmony h)
    {
        try
        {
            var add = AccessTools.Method(typeof(PartModel), "AddInstance", new[] { typeof(PartModel.PerInstanceData), typeof(PerInstanceDent), typeof(IViewport), typeof(int) });
            if (add == null) { Log.Warn("rover lamps: PartModel.AddInstance not found: its lenses stay as KSA lights them"); return; }
            h.Patch(add, prefix: new HarmonyMethod(typeof(RoverLamps), nameof(LensPrefix)));
            // the usual picture does not go through AddInstance: KSA copies the vehicle's pieces straight from its batches, with the battery's own colour (full = green) on every lens
            var compose = AccessTools.Method(typeof(PartTreeRenderData), "Compose");
            if (compose == null || !Batches.Found) Log.Warn("rover lamps: KSA's batches not found: its lenses keep the battery's colour");
            else h.Patch(compose, prefix: new HarmonyMethod(typeof(RoverLamps), nameof(ComposePrefix)));
        }
        catch (Exception ex) { Log.Error("rover lamps: hook failed", ex); }
    }

    /// <summary>KSA's list of pieces of a vehicle, by model (private there): the state and the colour of each are its own arrays.</summary>
    internal static class Batches
    {
        private static readonly Type? T = AccessTools.Inner(typeof(PartTreeRenderData), "Batch");
        private static readonly System.Reflection.FieldInfo? ListF = AccessTools.Field(typeof(PartTreeRenderData), "_batches");
        private static System.Reflection.FieldInfo? F(string n) => T == null ? null : AccessTools.Field(T, n);
        private static readonly System.Reflection.FieldInfo? ModelF = F("Model"), FlagsF = F("StateBitFlags"), ColoursF = F("EmissiveColors"), CountF = F("Count");
        public static bool Found => ListF != null && ModelF?.FieldType == typeof(PartModel) && FlagsF?.FieldType == typeof(int[]) && ColoursF?.FieldType == typeof(uint[]) && CountF?.FieldType == typeof(int);

        /// <summary>Each lens of this vehicle with its own colour; what gives it: (name of the model) -> colour and strength, null if it is not a lamp.</summary>
        public static int Paint(object data, Func<string, (float3 col, double k)?> lens)
        {
            if (ListF!.GetValue(data) is not System.Collections.IEnumerable all) return 0;
            int n = 0;
            foreach (object b in all)
            {
                if (ModelF!.GetValue(b) is not PartModel m || NameOf(m) is not string name || lens(name) is not var (c, k)) continue;
                var flags = (int[])FlagsF!.GetValue(b)!; var colours = (uint[])ColoursF!.GetValue(b)!; int count = (int)CountF!.GetValue(b)!;
                for (int i = 0; i < count; i++) { flags[i] = Flags(flags[i], k); colours[i] = Pack(c, k); n++; }
            }
            return n;
        }
    }

    private static void ComposePrefix(PartTreeRenderData __instance)
    {
        if (_failed || CargoLift.Drawn is not Vehicle v || !RoverOps.Is(v)) return;                 // in the editor: as it comes
        try
        {
            RoverOps.State s = RoverOps.Of(v); bool power = RoverOps.BatteryFraction(v) > 0.01; double wall = Environment.TickCount64 / 1000.0;
            Batches.Paint(__instance, name => Lens(name, s.Light, s.Air, s.Cabin, power, wall));
        }
        catch (Exception ex) { _failed = true; Log.Error("rover lamps: colouring its lenses failed", ex); }
    }

    private static string? NameOf(PartModel m)
    {
        if (!Names.TryGetValue(m, out string? name)) { string? key = m.Template?.Key; Names[m] = name = key != null && key.StartsWith("KJ_ROVER_", StringComparison.Ordinal) ? key : null; }
        return name;
    }
    private static int Flags(int was, double k) => k > 0.01 ? was & ~NoGlow | OwnColour : (was | NoGlow) & ~OwnColour;

    private static bool LensPrefix(PartModel __instance, ref PartModel.PerInstanceData __0, IViewport? __2)
    {
        if (NameOf(__instance) is not string name) return true;
        if (CargoLift.Drawn is not Vehicle v || !RoverOps.Is(v)) return true;                      // in the editor: as it comes
        if (!RoverOps.Shows(v, name, __2)) return false;
        RoverOps.State s = RoverOps.Of(v);
        if (Lens(name, s.Light, s.Air, s.Cabin, RoverOps.BatteryFraction(v) > 0.01, Environment.TickCount64 / 1000.0) is not var (c, k)) return true;
        __0.StateBitFlag = Flags(__0.StateBitFlag, k);
        __0.EmissiveColor = Pack(c, k);
        return true;
    }
    internal static uint Pack(float3 c, double k)
    {
        uint B(float x) => (uint)Math.Clamp((int)Math.Round(x * k * 255), 0, 255);
        return B(c.X) << 16 | B(c.Y) << 8 | B(c.Z);
    }

    // ------------------------------------------------------------------ the light they throw
    /// <summary>One lamp: where it is and where it looks in the rover's own frame; outer 0: all round.</summary>
    internal readonly record struct Beam(double3 At, double3 Dir, float Range, float Outer, float Inner, float3 Col, float Power, bool Shadow);

    // how strong: a base's mast gives its foot about 4 (power / distance squared, by how squarely it falls) and that looks right; these give the ground 1 to 7 from the bumper to the end of each beam
    internal static void Beams(Set l, RoverLock.Store air, bool any, double wall, List<Beam> to)
    {
        to.Clear();
        if (!any) return;
        for (int e = 1; e >= -1; e -= 2)
        {
            if (l.Beam != Off) to.Add(new(new(1.10, 2.52, 0.42 * e), new(-0.115, 1, 0.07 * e), LowRange, 0.44f, 0.10f, White, 430, e > 0));
            if (l.Beam == High) to.Add(new(new(2.92, 2.02, 0.66 * e), new(-0.085, 1, 0.05 * e), HighRange, 0.30f, 0.10f, White, 4600, e > 0));
            if (l.Beam != Off || l.BrakeFor > 0) to.Add(new(new(1.44, -2.50, 1.60 * e), new(-0.25, -1, 0), NearRange, 1.25f, 0.5f, Red, l.Brake ? 26 : 9, false));
            if (l.Reverse) to.Add(new(new(1.44, -2.50, 1.70 * e), new(-0.20, -1, 0.06 * e), NearRange, 0.85f, 0.45f, White, 210, false));
            if (l.Work) { to.Add(new(new(2.90, -2.12, 0.50 * e), new(-0.52, -1, 0.14 * e), LowRange, 0.95f, 0.35f, Cold, 150, e > 0)); to.Add(new(new(2.88, -0.50, 1.22 * e), new(-0.62, 0, e), LowRange, 1.10f, 0.40f, Cold, 150, false)); }
            if (Blink(wall) && (l.Hazard || l.Turn == e)) { to.Add(new(new(1.44, 2.20, 1.95 * e), default, NearRange, 0, 0, Amber, 9, false)); to.Add(new(new(1.44, -2.46, 1.72 * e), default, NearRange, 0, 0, Amber, 9, false)); }
        }
        if (l.Beacon || l.Hazard) { double a = wall * 2 * Math.PI * 1.1; to.Add(new(new(3.34, 1.15, -0.10), new(-0.30, Math.Cos(a), Math.Sin(a)), LowRange, 0.55f, 0.15f, Amber, 200, false)); }
        if (l.Beam != Off || air.Door > 0) to.Add(new(new(2.45, -2.22, 0), new(-1, -0.45, 0), NearRange, 1.05f, 0.5f, Warm, air.Door > 0 ? 45 : 28, false));
    }

    private static readonly List<Beam> Now = new();
    public static void Frame(IViewport viewport)
    {
        if (_failed) return;
        try
        {
            int lit = 0; double wall = Environment.TickCount64 / 1000.0; Camera cam = viewport.GetCamera();
            foreach (Vehicle v in Program.VehiclesInFrame)
            {
                if (v.IsDisposed || v is KittenEva || !RoverOps.Is(v)) continue;
                double3 ego = cam.GetPositionEgo(v);
                if (!(ego.Length() < 1500)) continue;
                RoverOps.State s = RoverOps.Of(v); Beams(s.Light, s.Air, RoverOps.BatteryFraction(v) > 0.01, wall, Now);
                if (Now.Count > 0) lit++;
                doubleQuat q = v.Asmb2Ego; double3 com = v.CenterOfMassAsmb; bool near = ego.Length() < 90;
                foreach (Beam b in Now)
                {
                    double3 at = ego + (b.At - com).Transform(q);
                    Light l = b.Outer > 0 ? Light.CreateSpotLight(at, double3.Normalize(b.Dir).Transform(q), b.Range, b.Outer, b.Inner, b.Col, b.Power, b.Shadow && near ? ELightFlags.CastsShadows | ELightFlags.SoftShadows : ELightFlags.None) : Light.CreatePointLight(at, b.Range, b.Col, b.Power);
                    Program.LightSystem.CreateLightInstance(l, viewport);
                }
            }
            if (viewport.IsMain()) Lit = lit;
        }
        catch (Exception ex) { _failed = true; Lit = 0; Log.Error("rover lamps: stopped", ex); }
    }

    // ------------------------------------------------------------------ the dazzle of a lamp looked into, over the picture
    /// <summary>How much a lamp dazzles: looking along its beam all, from the side nothing.</summary>
    internal static double Dazzle(double3 eye, Beam b)
    {
        if (b.Outer <= 0 || b.Power < 20) return 0;
        double3 to = eye - b.At; double d = to.Length(); if (d < 0.6) return 0;
        double c = double3.Dot(to / d, double3.Normalize(b.Dir)), edge = Math.Cos(Math.Min(1.45, b.Outer * 1.25));
        return Math.Clamp((c - edge) / (1 - edge), 0, 1) * Math.Min(1, Math.Sqrt(b.Power / 900));
    }

    public static void Flares()
    {
        if (_failed) return;
        try
        {
            IGameViewport vp = Program.MainViewport; Camera cam = vp.GetCamera(); double wall = Environment.TickCount64 / 1000.0; ImDrawListPtr dl = default; bool have = false;
            foreach (Vehicle v in Program.VehiclesInFrame)
            {
                if (v.IsDisposed || v is KittenEva || !RoverOps.Is(v)) continue;
                double3 ego = cam.GetPositionEgo(v), com = v.CenterOfMassAsmb; double far = ego.Length(); if (!(far < 600)) continue;
                doubleQuat q = v.Asmb2Ego; double3 eye = (-ego).Transform(q.Inverse()) + com;
                if (RoverScreens.Inside(eye)) continue;
                RoverOps.State s = RoverOps.Of(v); Beams(s.Light, s.Air, RoverOps.BatteryFraction(v) > 0.01, wall, Now);
                foreach (Beam b in Now)
                {
                    double k = Dazzle(eye, b); if (k < 0.02) continue;
                    float2 p = cam.EgoToScreen(ego + (b.At - com).Transform(q)); if (float.IsNaN(p.X) || p.X < 0 || p.Y < 0 || p.X > vp.Size.X || p.Y > vp.Size.Y) continue;
                    if (!have) { dl = ImGuiHelper.GetOverlayDrawList(vp); have = true; }
                    p += vp.Position; double d = (eye - b.At).Length(); float r = (float)Math.Clamp(vp.Size.Y * (0.030 + 0.22 / (1 + d * 0.35)) * Math.Sqrt(k), 5, vp.Size.Y * 0.16);
                    byte C(float x) => (byte)Math.Clamp((int)(x * 255), 0, 255);
                    for (int i = 0; i < 7; i++) { double t = 1 - i / 7.0; dl.AddCircleFilled(p, (float)(r * t * t), new ImColor8(C(b.Col.X), C(b.Col.Y), C(b.Col.Z), (byte)(k * (7 + 5 * i))), 32); }
                }
            }
        }
        catch (Exception ex) { Log.Debug($"rover flares: {ex.Message}"); }
    }
}
