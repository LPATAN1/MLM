using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Brutal.VulkanApi;
using HarmonyLib;
using KSA;

namespace KittenPlasma;

/// <summary>
/// KSA's volumetric raymarcher (RaymarchVolumetricTrail.comp: plume trails and explosion volumes) with a plasma
/// segment type. Explosion volumes glow with a fixed fire ramp (ember, orange, yellow-white); segments with the
/// KittenPlasma flag (4) glow in their own colour instead, brighter towards their core. The game's file is read when
/// KSA compiles it, its includes inlined and the lines added at fixed anchors; a missing anchor or a compile error
/// falls back to KSA's own shader (no plasma glow, nothing broken).
/// </summary>
internal static class PlasmaShader
{
    private const string ShaderId = "RaymarchVolumetricTrailCompute";
    public const uint FlagPlasma = 4u;

    private static string? _generated;
    private static bool _failed;
    [ThreadStatic] private static bool _bypass;
    [ThreadStatic] private static string? _savedLocalPath;

    public static string Status = "not compiled yet";
    public static bool Active;

    public static bool Install(Harmony h)
    {
        bool ok = true;
        foreach (string name in new[] { "CompileVariantWithCustomOptions", "Compile" })
        {
            var m = AccessTools.Method(typeof(ShaderReference), name);
            if (m == null) { Log.Error($"ShaderReference.{name} not found"); ok = false; continue; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(PlasmaShader), nameof(Prefix)),
                finalizer: new HarmonyMethod(typeof(PlasmaShader), nameof(Finalizer)));
        }
        return ok;
    }

    /// <summary>KSA may have compiled the raymarcher while loading data, before our patch: compile it again (its
    /// pipeline is built later, with the renderer).</summary>
    public static void RecompileIfLoaded()
    {
        try
        {
            ShaderReference? s = null;
            try { s = ModLibrary.Get<ShaderReference>(ShaderId); } catch { }
            if (s == null) { Log.Info("raymarch shader not loaded yet: it will compile with the plasma patch"); return; }
            if (!s.Shader.HasValue) { Log.Info("raymarch shader known, not compiled yet"); return; }
            if (Active) return;
            var doLoad = AccessTools.Method(typeof(ShaderReference), "DoLoad");
            doLoad?.Invoke(s, null);
            Log.Info($"raymarch shader recompiled: {Status}");
        }
        catch (Exception ex)
        {
            Log.Error("raymarch shader recompile", ex);
        }
    }

    private static void Prefix(ShaderReference __instance)
    {
        _savedLocalPath = null;
        if (_bypass || _failed || (__instance.Id ?? "") != ShaderId) return;
        try
        {
            string? gen = Generate(__instance.ModPath);
            if (gen == null) return;
            _savedLocalPath = __instance.LocalPath;
            __instance.LocalPath = gen;
        }
        catch (Exception ex)
        {
            Log.Error("shader prefix", ex);
        }
    }

    private static Exception? Finalizer(ShaderReference __instance, Exception? __exception, MethodBase __originalMethod, object[] __args, ref VkShaderModule? __result)
    {
        if (_savedLocalPath == null) return __exception;
        __instance.LocalPath = _savedLocalPath;
        _savedLocalPath = null;
        if (__exception == null)
        {
            Active = true;
            Status = "plasma raymarcher in use";
            Log.Info(Status);
            return null;
        }
        string msg = (__exception is TargetInvocationException tie ? tie.InnerException ?? tie : __exception).Message;
        Log.Error($"plasma raymarcher failed to compile, using KSA's own: {msg}");
        Status = "compile error (see KittenPlasma.log)";
        Active = false;
        _failed = true;
        _bypass = true;
        try
        {
            __result = (VkShaderModule?)__originalMethod.Invoke(__instance, __args);
            return null;
        }
        catch (TargetInvocationException ex)
        {
            return ex.InnerException ?? ex;
        }
        finally
        {
            _bypass = false;
        }
    }

    private static string? Generate(string orig)
    {
        // not ported to the raymarcher KSA 5707 rewrote, and the volumetric glow is off (Plasma.cs): KSA's own shader, no failed patch
        Status = "volumetric glow off on KSA 5707";
        return null;
#pragma warning disable CS0162
        if (_generated != null) return _generated;
        try
        {
            string src = Patch(Inline(orig, 0));
            string dir = Path.Combine(Log.Folder, "Shaders");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "RaymarchVolumetricTrail_KittenPlasma.comp");
            File.WriteAllText(path, src, new UTF8Encoding(false));
            Log.Info($"raymarch shader generated from {orig} -> {path}");
            return _generated = path;
        }
        catch (Exception ex)
        {
            Log.Error("raymarch shader not generated (KSA's own is used, no plasma glow)", ex);
            Status = "not generated: " + ex.Message;
            _failed = true;
            return null;
        }
    }

    private static readonly Regex IncludeLine = new(@"^\s*#include\s+""([^""]+)""\s*$", RegexOptions.Multiline);

    public static string Inline(string path, int depth)
    {
        if (depth > 40) throw new InvalidOperationException("include depth > 40 at " + path);
        string text = File.ReadAllText(path).Replace("\r\n", "\n");
        string dir = Path.GetDirectoryName(path) ?? ".";
        return IncludeLine.Replace(text, m =>
        {
            string inc = Path.GetFullPath(Path.Combine(dir, m.Groups[1].Value));
            return $"// ---- KittenPlasma inlined: {m.Groups[1].Value}\n" + Inline(inc, depth + 1) + "\n// ---- end " + m.Groups[1].Value;
        });
    }

    private static string AfterOnce(string s, string anchor, string add, string what)
    {
        int i = s.IndexOf(anchor, StringComparison.Ordinal);
        if (i < 0) throw new InvalidOperationException($"anchor not found ({what})");
        if (s.IndexOf(anchor, i + anchor.Length, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"anchor not unique ({what})");
        return s.Substring(0, i + anchor.Length) + add + s.Substring(i + anchor.Length);
    }

    public static string Patch(string s)
    {
        // the include line itself is gone after inlining: anchor on the end marker Inline leaves
        s = AfterOnce(s, "// ---- end SegmentData.glsl\n", @"
// ---- KittenPlasma: plasma segments glow in their own colour (flag 4)
#define KP_SEGMENT_FLAG_PLASMA 4u
float kpPlasmaWeight = 0.0;
float kpPlasmaFraction = 0.0;
", "segment data");
        s = AfterOnce(s, "    float accumulatedExplosionBlend = 0.0;\n", "    kpPlasmaWeight = 0.0;\n    kpPlasmaFraction = 0.0;\n", "density reset");
        s = AfterOnce(s, "            accumulatedEmissionIntensity += segmentEmissionIntensity * segmentWeight;\n",
            "            if ((segments[segmentBaseIndex + globalSegmentIndex].colors.w & KP_SEGMENT_FLAG_PLASMA) != 0u) kpPlasmaWeight += segmentWeight;\n",
            "segment loop");
        s = AfterOnce(s, "        explosionBlend = accumulatedExplosionBlend * inverseTotalDensityWeight;\n",
            "        kpPlasmaFraction = kpPlasmaWeight * inverseTotalDensityWeight;\n", "density average");
        s = AfterOnce(s, "        vec3 sampleEmissionColor = GetExplosionHeatColor(sampleHeat);\n", @"        // KittenPlasma: ionised air glows in the segment colour, brightest in the hot core next to the hull
        if (kpPlasmaFraction > 0.0)
            sampleEmissionColor = mix(sampleEmissionColor, sampleColor * (0.1 + 0.9 * sampleHeat * sampleHeat), kpPlasmaFraction);
", "emission colour");
        return s;
    }
}
