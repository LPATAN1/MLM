using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Brutal.Numerics;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Lighting;
using static KittenJeb.Game.Base.BaseWorld;

namespace KittenJeb.Game.Base;

/// <summary>
/// The base's lamps (user 12-24: "si la cámara está algo lejos no se muestran, en general las luces iluminan poco, y no quiero que sean brillantes a más no
/// poder sino que iluminen bien"). What was wrong, measured on the user's screenshots:
/// - the masts' light was dropped over 220 m from the camera (the RTS view goes up to 400 m);
/// - two point lights 7 m up with 28 m of range: bright at the foot, a third at 10 m, nothing at 20 m;
/// - KSA lights the GROUND with only the 8 strongest lights of the view (Planet.frag's forward list; its arrays hold 16): four masts used them all.
/// Now a mast is ONE light, set higher than its lamps (LampUp) so that the ground is lit evenly, with 80 m of range; the ground's list is 16 lights long; the
/// ground, dark as asphalt, gets GroundGain times what the white buildings get, so that these do not burn out. Powered machines have work lights over them.
/// Shadows only near the camera (KSA has 25 for the whole scene). Config.Starship.BaseLight: the player's own brightness.
/// </summary>
internal static class BaseLights
{
    private static readonly float3 Sodium = new(1.0f, 0.76f, 0.45f), White = new(1.0f, 0.95f, 0.86f);
    // a range no other light has: how the ground's list knows which lights are the base's
    private const float LampRange = 80.25f, WorkRange = 35.25f;
    private const double LampUp = 14.0, WorkUp = 10.0, FarM = 1500, ShadowM = 110;
    private const float LampPower = 800f, WorkPower = 150f, GroundGain = 2.4f;
    private const int GroundLights = 16, LampsMax = 13, LampShadows = 6, WorkShadows = 4;

    private static readonly HashSet<string> Worked = new() { "plant", "printer", "refinery_t2", "warehouse", "splitter", "mars_plant", MarsBase.MarsWorks.FarmId, "mars_sqd", "lab_process", "lab_science", "fuel_plant", "nuke_t4", "drill_t1", "drill_t2", "farm", "fridge", "robot_factory", "robot_charger" };
    private static readonly List<(double d, double3 ego)> Lamps = new(), Work = new();
    private static bool _any;

    public static void Apply(Harmony h)
    {
        try
        {
            MethodInfo? m = AccessTools.Method(typeof(ClusteredLightSystem), nameof(ClusteredLightSystem.WriteForwardLights));
            if (m == null) { Log.Warn("base lights: ClusteredLightSystem.WriteForwardLights not found: the ground keeps KSA's 8 lights"); return; }
            h.Patch(m, transpiler: new HarmonyMethod(typeof(BaseLights), nameof(MoreGroundLights)), postfix: new HarmonyMethod(typeof(BaseLights), nameof(GroundPostfix)));
        }
        catch (Exception ex) { Log.Error("base lights: hook failed", ex); }
    }

    /// <summary>KSA's 8 lights for the ground of the main view: 16 (what its arrays and shader hold) while the base is lit.</summary>
    private static IEnumerable<CodeInstruction> MoreGroundLights(IEnumerable<CodeInstruction> code)
    {
        var list = code.ToList();
        var at = list.Where(c => c.opcode == OpCodes.Ldc_I4_8).ToList();
        if (at.Count == 1) { at[0].opcode = OpCodes.Call; at[0].operand = AccessTools.Method(typeof(BaseLights), nameof(Limit)); Log.Info($"base lights: the ground takes up to {GroundLights} lights"); }
        else Log.Warn($"base lights: KSA's ground light limit not found ({at.Count}): it stays as it is");
        return list;
    }

    private static int Limit() => _any || Starfactory.NightLights.Lit > 0 || Rover.RoverLamps.Lit > 0 ? GroundLights : 8;

    /// <summary>The ground's own share of the base's lights (the main view only: in the others the buildings take theirs from the same list).</summary>
    private static void GroundPostfix(IViewport inViewport, ref UboLightingData outLightingData)
    {
        if (!_any && Starfactory.NightLights.Lit <= 0 && Rover.RoverLamps.Lit <= 0 || inViewport.LightMode != ViewportLightMode.Clustered) return;
        for (int i = 0; i < outLightingData.ForwardLightCount && i < GroundLights; i++)
            if (outLightingData.ForwardLightPositionRange[i].W is LampRange or WorkRange or Starfactory.NightLights.Reach or Rover.RoverLamps.LowRange or Rover.RoverLamps.HighRange or Rover.RoverLamps.NearRange)
            {
                float4 c = outLightingData.ForwardLightColorSpotOffset[i];
                outLightingData.ForwardLightColorSpotOffset[i] = new float4(c.X * GroundGain, c.Y * GroundGain, c.Z * GroundGain, c.W);
            }
    }

    /// <summary>How much of a light is shown, being the n-th nearest: the last ones of the ground's list fade in and out instead of popping.</summary>
    internal static double Share(double d, double first, double firstLeftOut) => d >= firstLeftOut ? 0 : Math.Clamp((firstLeftOut - d) / Math.Max(1, 0.2 * (firstLeftOut - first)), 0, 1);

    public static void Draw(Camera camera, IViewport viewport)
    {
        Lamps.Clear();
        Work.Clear();
        foreach (Site s in Sites)
        {
            bool lamp = s.Bp.Id == "lamp";
            if (!s.Complete && !MarsBase.MarsWorks.Ready(s) || s.Demolish || !lamp && !Worked.Contains(s.Bp.Id) || MiningWorld.SupplyOf(s) < 0.5 || BodyOf(s) is not Celestial body) continue;
            if (BaseDraw.SiteToEgo(camera, s, body, 0, FarM) is not double4x4 w) continue;
            double3 at = lamp ? new double3(0, 0, LampUp) : new double3(s.Bp.PadCentre.X, s.Bp.PadCentre.Y, WorkUp);
            if (s.Bp.Id == MarsBase.MarsWorks.FarmId) { foreach (double3 q in MarsBase.FuelFarmFx.Poles) { double3 e = double3.Transform(q, w); Work.Add((e.Length(), e)); } continue; }
            (lamp ? Lamps : Work).Add((new double3(w.M41, w.M42, w.M43).Length(), double3.Transform(at, w)));
        }
        _any = Lamps.Count + Work.Count > 0;
        if (!_any) return;
        float k = (float)Math.Clamp(Config.Current.Starship.BaseLight, 0, 4);
        Show(Lamps, LampsMax, LampShadows, LampRange, Sodium, LampPower * k, viewport);
        Show(Work, int.MaxValue, WorkShadows, WorkRange, White, WorkPower * k, viewport);
    }

    private static void Show(List<(double d, double3 ego)> l, int most, int shadows, float range, float3 col, float power, IViewport viewport)
    {
        l.Sort((a, b) => a.d.CompareTo(b.d));
        double cut = l.Count > most ? l[most].d : double.MaxValue;
        for (int i = 0; i < l.Count && i < most; i++)
        {
            double share = cut == double.MaxValue ? 1 : Share(l[i].d, l[0].d, cut);
            if (share <= 0) continue;
            ELightFlags f = i < shadows && l[i].d < ShadowM ? ELightFlags.CastsShadows | ELightFlags.SoftShadows : ELightFlags.None;
            Program.LightSystem.CreateLightInstance(Light.CreatePointLight(l[i].ego, range, col, (float)(power * share), f), viewport);
        }
    }
}
