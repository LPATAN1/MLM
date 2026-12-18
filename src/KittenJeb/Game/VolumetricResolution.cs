using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using KSA.Rendering.Particles;

namespace KittenJeb.Game;

/// <summary>
/// KSA ray-marches Volumetric particles (smoke, steam, the pad's exhaust clouds) in a compute pass at a QUARTER of the
/// screen resolution on each axis (ScreenspaceParticleRenderer.DOWNSCALE = 4: 1 pixel in 16) and upscales the result.
/// Big clouds came out pixelated with dark fringes and did not blend with what is around them (user 10-09). The
/// shaders read their sizes from the textures, so only the C# division changes: Starship.VolumetricParticleDownscale
/// (2 = half resolution per axis, 4 = KSA's own). The renderer is rebuilt once so the new size takes effect.
/// </summary>
internal static class VolumetricResolution
{
    private static int _factor = 4;
    private static bool _rebuildRequested;

    public static void Apply(Harmony harmony)
    {
        try
        {
            _factor = Math.Clamp(Config.Current.Starship.VolumetricParticleDownscale, 1, 4);
            if (_factor == 4) return;
            Type t = typeof(ScreenspaceParticleRenderer<ParticleUpdateData, ParticleRenderData>);
            MethodInfo? m = AccessTools.Method(t, "CreateResources");
            if (m == null) { Log.Warn("volumetric resolution: target not found"); return; }
            harmony.Patch(m, transpiler: new HarmonyMethod(typeof(VolumetricResolution), nameof(Transpiler)));
            Log.Info($"volumetric resolution: volumetric particles at 1/{_factor} resolution per axis (KSA: 1/4)");
        }
        catch (Exception ex)
        {
            Log.Error("volumetric resolution: hooking failed", ex);
        }
    }

    /// <summary>"extent.Width / 4", "extent.Height / 4" -> "/ factor".</summary>
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var list = new List<CodeInstruction>(instructions);
        int n = 0;
        for (int i = 0; i + 1 < list.Count; i++)
        {
            if (list[i].opcode == OpCodes.Ldc_I4_4 && (list[i + 1].opcode == OpCodes.Div || list[i + 1].opcode == OpCodes.Div_Un))
            {
                list[i] = new CodeInstruction(OpCodes.Ldsfld, AccessTools.Field(typeof(VolumetricResolution), nameof(_factor))).MoveLabelsFrom(list[i]);
                n++;
            }
        }
        if (n != 2) Log.Warn($"volumetric resolution: expected 2 divisions by 4, found {n}");
        return list;
    }

    /// <summary>Main thread, once in flight: KSA built the renderer before the mod loaded - rebuild it at the new size.</summary>
    public static void RebuildOnce()
    {
        if (_rebuildRequested || _factor == 4) return;
        _rebuildRequested = true;
        try
        {
            if (Program.Instance.ParticleSystem.VolumetricRenderer is ScreenspaceParticleRenderer<ParticleUpdateData, ParticleRenderData> r)
            {
                Program.RendererRebuildNeeded = true;
                Log.Info("volumetric resolution: renderer rebuild requested");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"volumetric resolution: rebuild failed: {ex.Message}");
        }
    }
}
