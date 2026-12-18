using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using KittenJeb.Util;
using KSA;
using RenderCore.Systems;

namespace KittenJeb.Game;

/// <summary>
/// KSA builds its bindless texture table with a fixed 1024 slots (Program's constructor, both 5707 and 6067) and the pool
/// cannot grow. On 6067 the atmosphere takes more per-viewport textures and KittenCam's extra views ran it out: the first
/// renderer rebuild threw "FreeListIndexPool is full" and the game quit (12-12). The shaders declare the table unbounded
/// (globalTextures[]) and BindlessTextureLibrary clamps the count to the device limits, so the size is simply raised.
/// Must run before Program is constructed: StarMap's BeforeMain hook.
/// </summary>
internal static class BindlessPool
{
    public const int Slots = 4096;
    /// <summary>Particle emitters of the whole game: KSA makes 128; one Starbase pad alone runs 110 (12-17: two pads at once).</summary>
    public const int Emitters = 320;
    public static bool EmittersRaised { get; private set; }
    private static bool _done;

    public static void Apply()
    {
        if (_done) return;
        _done = true;
        try
        {
            var h = new Harmony("KittenJeb.BindlessPool");
            int n = 0;
            foreach (ConstructorInfo c in AccessTools.GetDeclaredConstructors(typeof(Program)))
            {
                if (c.IsStatic) continue;
                h.Patch(c, transpiler: new HarmonyMethod(typeof(BindlessPool), nameof(Transpiler)));
                n++;
            }
            Log.Info($"bindless textures: table raised to {Slots} slots ({n} constructor(s) patched, before Main)");
        }
        catch (Exception ex) { Log.Error("bindless textures: patch failed", ex); }
    }

    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
    {
        ConstructorInfo? lib = AccessTools.GetDeclaredConstructors(typeof(BindlessTextureLibrary)).Find(c => !c.IsStatic);
        var list = new List<CodeInstruction>(code);
        int hits = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (lib == null || list[i].opcode != OpCodes.Newobj || !Equals(list[i].operand, lib)) continue;
            // the int argument loaded before the newobj: ldarg/ldfld renderer, ldc.i4 1024, ldloc stages
            for (int j = i - 1; j >= Math.Max(0, i - 6); j--)
            {
                if (list[j].LoadsConstant(1024))
                {
                    list[j] = new CodeInstruction(OpCodes.Ldc_I4, Slots) { labels = list[j].labels, blocks = list[j].blocks };
                    hits++;
                    break;
                }
            }
        }
        // new ParticleSystem<ParticleUpdateData, ParticleRenderData>(128, 512): every buffer is sized from the first number
        ConstructorInfo? ps = AccessTools.Constructor(typeof(KSA.Rendering.Particles.ParticleSystem<KSA.Rendering.Particles.ParticleUpdateData, KSA.Rendering.Particles.ParticleRenderData>), new[] { typeof(int), typeof(int) });
        for (int i = 2; i < list.Count; i++)
        {
            if (ps == null || list[i].opcode != OpCodes.Newobj || !Equals(list[i].operand, ps) || !list[i - 2].LoadsConstant(128)) continue;
            list[i - 2] = new CodeInstruction(OpCodes.Ldc_I4, Emitters) { labels = list[i - 2].labels, blocks = list[i - 2].blocks };
            EmittersRaised = true;
            Log.Info($"particles: {Emitters} emitters (KSA: 128)");
        }
        if (!EmittersRaised) Log.Warn("particles: KSA's emitter count not found - 128 for everything");
        if (hits == 0) Log.Warn("bindless textures: 1024 not found in Program's constructor - table left at KSA's size");
        return list;
    }
}
